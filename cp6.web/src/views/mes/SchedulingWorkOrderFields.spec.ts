import { expect, it } from 'vitest'
import type { WorkOrderCandidate } from '@/api/mes/scheduling'
import samples from './SchedulingWorkOrder.samples.json'
import { sameCandidate, validCapture } from './schedulingWorkOrder'

// 隔离模拟资料。WorkOrderCandidateV1 由 PrepareWorkOrders 生成并按 SchedulingValuesV1.Json 序列化。
// 空窗口样本只保存相对 normal 改变的顶层字段，两者共用同一捕获。
const normal = samples.normal as WorkOrderCandidate
const blank = { ...normal, ...samples.blank } as WorkOrderCandidate
const ids = normal.capture.roots.map(r => r.rootId)
const accepts = (reply: WorkOrderCandidate) => sameCandidate(normal.input, reply, normal.capture)

it.each([normal, blank])('接受服务端完整回执 $commandId，空值允许省略', reply => {
  expect(validCapture(reply.capture, ids)).toBe(true)
  expect(sameCandidate(reply.input, reply, reply.capture)).toBe(true)
  const omitted = JSON.parse(JSON.stringify(reply, (_, value) => value === null ? undefined : value))
  expect(sameCandidate(reply.input, omitted, reply.capture)).toBe(true)
})

it('按值比较大小写不同的标识和带微秒偏移时间，不能截成毫秒', () => {
  const input = structuredClone(normal.input)
  input.roots[0]!.rootId = input.roots[0]!.rootId.toUpperCase()
  const slot = input.roots[0]!.changes[0]!.interval
  slot.start = '2026-12-24T09:00:00.123456+08:00'
  const reply = structuredClone(normal)
  reply.capture.roots[0]!.operations[0]!.occurrenceId = reply.capture.roots[0]!.operations[0]!.occurrenceId.toUpperCase()
  reply.queues[0]!.positions[0]!.occurrenceKey = reply.queues[0]!.positions[0]!.occurrenceKey.toUpperCase()
  expect(sameCandidate(input, reply, normal.capture)).toBe(true)
  slot.start = '2026-12-24T09:00:00.123457+08:00'
  expect(sameCandidate(input, reply, normal.capture)).toBe(false)
})

function leaves(value: unknown, path = ''): string[] {
  if (value === null || typeof value !== 'object') return [path]
  if (Array.isArray(value) && !value.length) return [path]
  return Object.entries(value).flatMap(([field, nested]) => leaves(nested, path ? path + '.' + field : field))
}

it.each(leaves(normal))('逐字段损坏服务端回执 %s 时拒绝', path => {
  const reply = structuredClone(normal)
  const parts = path.split('.')
  const field = parts.pop()!
  const parent = parts.reduce((node: any, part) => node[part], reply)
  const original = parent[field]
  parent[field] = typeof original === 'boolean' ? !original : typeof original === 'number' ? NaN : ''
  expect(accepts(reply)).toBe(false)
  if (original != null) {
    delete parent[field]
    expect(accepts(reply)).toBe(false)
    parent[field] = null
    expect(accepts(reply)).toBe(false)
  }
})

const alterations: [string, (r: any) => void][] = [
  ['捕获摘要替换', r => { r.capture.digest = 'c'.repeat(64) }],
  ['捕获有效数据换量', r => { r.capture.roots[0].quantity = '11' }],
  ['同时删掉未改工序及队列位置', r => {
    r.capture.roots[0].operations.pop()
    r.groups[0].items.pop()
    r.queues[0].positions.pop()
    r.groups[0].envelope = r.groups[0].items[0].proposedInterval
  }],
  ['手工改期被替换', r => { r.groups[0].items[0].proposedInterval = r.input.window }],
  ['手工改成保留', r => { r.groups[0].items[0].basis = 'UNCHANGED' }],
  ['无估算依据', r => { r.groups[0].items[1].basis = 'NONE' }],
  ['缩短包络', r => { r.groups[0].envelope.end = r.groups[0].items[0].proposedInterval.end }],
  ['包络逆序', r => { r.groups[0].envelope.start = r.groups[0].envelope.end }],
  ['排名重复', r => { r.groups[0].items[1].rank = 1 }],
  ['排名越界', r => { r.groups[0].items[1].rank = 4 }],
  ['冻结时间早于捕获', r => { r.frozenAt = '2025-01-01T00:00:00Z' }],
  ['缺门', r => { r.groups[0].gates.pop() }],
  ['缺原因', r => { delete r.groups[0].items[0].reasons }],
  ['缺执行锁原因', r => { r.groups[1].items[0].reasons.splice(2, 1) }],
  ['缺队列', r => { delete r.queues }],
  ['空队列', r => { r.queues = [] }],
  ['资源换版本', r => { r.queues[0].resource.version = '2' }],
  ['资源换标识', r => { r.queues[0].resource.id = crypto.randomUUID() }],
  ['位置颠倒并重编号', r => { r.queues[0].positions.reverse().forEach((p: any, i: number) => { p.ordinal = i + 1 }) }],
  ['位置重复', r => { r.queues[0].positions[1].occurrenceKey = r.queues[0].positions[0].occurrenceKey }],
  ['执行锁变为等待', r => { r.queues[1].positions[0].state = 'WAITING' }],
  ['队列可写', r => { r.queues[0].completeForWrite = true }],
  ['缺资源引用', r => { r.queues[0].resource = null }],
  ['禁止应用标志继承', r => { delete r.eligible; Object.setPrototypeOf(r, { eligible: false }) }]
]
it.each(alterations)('不采纳%s', (_, change) => {
  const reply = structuredClone(normal)
  change(reply)
  expect(accepts(reply)).toBe(false)
})

it('两侧同缺、错 Owner、缺原捕获都不能确认', () => {
  for (const field of ['owner', 'version', 'digest', 'id']) {
    const copy: any = structuredClone(normal)
    delete copy.capture.roots[0].siteRef[field]
    delete copy.capture.siteRef[field]
    expect(sameCandidate(copy.input, copy, copy.capture)).toBe(false)
  }
  const changed = structuredClone(normal)
  changed.capture.roots[0]!.operations[0]!.resources[0]!.owner = 'MES'
  expect(validCapture(changed.capture, ids)).toBe(false)
  expect(sameCandidate(normal.input, normal, undefined)).toBe(false)
})

it('允许现场单端计划、未知资源窗口和真实完工，拒绝相互矛盾的时间和产量', () => {
  const data = structuredClone(normal.capture)
  const op = data.roots[1]!.operations[0]!
  op.plannedReason = 'SITE_ZONE_UNKNOWN'
  op.plannedStartLocal = '2026-12-20T12:30:00'
  op.resourceWindows![0]!.active = null
  op.executionState = 'COMPLETED'
  op.actualEnd = '2026-12-21T06:30:00Z'
  op.actualInterval = { start: op.actualStart!, end: op.actualEnd }
  op.actualReason = null
  expect(validCapture(data, ids)).toBe(true)
  const acceptsChange = (change: Partial<typeof op>) => {
    const copy = structuredClone(data)
    Object.assign(copy.roots[1]!.operations[0]!, change)
    return validCapture(copy, ids)
  }
  expect(acceptsChange({ plannedReason: 'UNPLANNED' })).toBe(false)
  expect(acceptsChange({ plannedEndLocal: '2026-12-20T12:00:00' })).toBe(false)
  expect(acceptsChange({ actualEnd: '2026-12-21T06:30:00.000001Z' })).toBe(false)
  expect(acceptsChange({ executionGeneration: null })).toBe(false)
  expect(acceptsChange({ goodQty: '0.000000001' })).toBe(false)
  expect(acceptsChange({ defectQty: null })).toBe(false)
  expect(acceptsChange({ executionState: 'UNKNOWN' })).toBe(false)
  expect(acceptsChange({ actualEnd: op.actualStart, actualInterval: null, actualReason: 'EXECUTION_TIME_UNRESOLVED' })).toBe(true)
})

it('空窗口与无改期样本中已完工项不能再占队列，缺报工数量不填零', () => {
  const reply = structuredClone(blank)
  const op = reply.capture.roots[1]!.operations[0]!
  op.executionState = 'COMPLETED'
  op.goodQty = op.defectQty = null
  op.actualEnd = '2026-12-21T06:30:00Z'
  op.actualInterval = { start: op.actualStart!, end: op.actualEnd }
  op.actualReason = null
  reply.groups[1]!.items[0]!.reasons = ['UNKNOWN_CONSTRAINT', 'RESOURCE_CLAIM_UNPROVEN', 'EXECUTION_LOCKED']
  expect(sameCandidate(reply.input, reply, reply.capture)).toBe(false)
  reply.queues.pop()
  expect(sameCandidate(reply.input, reply, reply.capture)).toBe(true)
})
