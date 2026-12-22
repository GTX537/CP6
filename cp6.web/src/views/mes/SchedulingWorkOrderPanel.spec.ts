import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import View from './SchedulingBoardPanel.vue'
import { sameCandidate } from './schedulingWorkOrder'
import samples from './SchedulingWorkOrder.samples.json'

const api = vi.hoisted(() => ({ workOrderCapture: vi.fn(), freezeCandidate: vi.fn(), workOrderCandidate: vi.fn(), context: vi.fn() }))
vi.mock('@/api/mes/scheduling', () => ({ schedulingApi: api }))
vi.mock('@/api/mes/schedulingBoard', () => ({ schedulingBoardApi: api }))
vi.mock('vue-router', () => ({ onBeforeRouteLeave: vi.fn() }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ has: () => true }) }))

const rootId = 'f22f4a81-10f5-4003-8e6e-645db13922f8'
const snapshotRef = { owner: 'Main.Mes.WorkOrderSnapshot.v1', id: crypto.randomUUID(), version: '1', digest: 'a'.repeat(64) }
const occurrenceId = crypto.randomUUID()
const { siteRef, asOf, expiresAt, digest } = samples.normal.capture
const root = { rootId, snapshotRef, siteRef, workOrderNo: '工单甲', priority: 'NORMAL', quantity: '2', unit: '件',
  operations: [{ occurrenceId, executionState: 'UNKNOWN', processCode: 'P', name: '成形', routeSortOrder: 1, resources: [], dependsOn: [],
    resourceChanged: false, resourceWindows: [], plannedReason: 'UNPLANNED',
    actualReason: 'EXECUTION_UNKNOWN', actualInterval: null, plannedInterval: null }] }
const capture = { captureId: crypto.randomUUID(), siteRef, asOf, expiresAt, digest, roots: [root] }
const result = (input: any) => ({ ...samples.normal, input, capture, commandId: input.commandId,
  groups: [{ rootId, snapshotRef, priority: 'NORMAL', envelope: null, gates: ['WO_DOMAINS_UNPROVEN', 'APPLY_NOT_ADOPTED', 'ROOT_ENVELOPE_UNRESOLVED'],
    items: [{ occurrenceId, basis: 'NONE', rank: 1, reasons: ['UNKNOWN_CONSTRAINT', 'RESOURCE_CLAIM_UNPROVEN', 'EXECUTION_UNKNOWN', 'UNASSIGNED'], proposedInterval: null }] }], queues: [] })
let view: VueWrapper
async function render() {
  view = mount(View, { global: { stubs: { SchedulingTimePanel: true } } })
  await flushPromises()
}
const field = (label: string) => view.get(`[aria-label="${label}"]`)
async function click(text: string) {
  const button = view.findAll('button').find(b => b.text() === text)
  expect(button, text).toBeDefined()
  await button!.trigger('click')
  await flushPromises()
}
async function load() {
  await field('真实工单标识').setValue(rootId.toUpperCase())
  await click('读取工单快照')
}
async function freeze() {
  await load()
  await field('候选理由').setValue('交期调整')
  await click('冻结排程候选')
}
beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  sessionStorage.clear()
  localStorage.setItem(AUTH_EPOCH, 'first')
  api.context.mockResolvedValue({ sites: [] })
  api.workOrderCapture.mockResolvedValue(structuredClone(capture))
  api.freezeCandidate.mockImplementation(async input => result(input))
})
afterEach(() => view.unmount())

it('输入重复或无效标识时在请求前给出提示', async () => {
  await render()
  await field('真实工单标识').setValue(rootId + '，' + rootId.toUpperCase())
  expect(view.text()).toContain('请输入不重复的工单 UUID')
  await field('真实工单标识').setValue('工单显示号')
  expect(view.text()).toContain('请输入不重复的工单 UUID')
  expect(api.workOrderCapture).not.toHaveBeenCalled()
})

it('报工时间独立显示，只有开工证据时不补完工，不开放改期', async () => {
  api.workOrderCapture.mockResolvedValueOnce({ ...capture, roots: [{ ...root, operations: [{
    ...root.operations[0], executionState: 'STARTED', actualStart: '2026-11-01T05:10:00Z',
    executionGeneration: crypto.randomUUID(), executionOperationId: crypto.randomUUID(), executionRevision: '2',
    actualEnd: null, actualReason: 'EXECUTION_END_UNKNOWN', goodQty: '1.00000001', defectQty: '0'
  }] }] })
  await render()
  await load()
  expect(view.text()).toContain('2026-11-01T05:10:00Z')
  expect(view.text()).toContain('完工时间未知')
  expect(view.text()).toContain('1.00000001 件')
  const operation = view.get('[aria-label="真实工单候选"] .operation')
  expect(operation.text()).toContain('执行状态已锁定')
  expect(operation.find('input').exists()).toBe(false)
})
it('同一发生项不可冒充两个成员，缺失或继承的回显字段不接收', async () => {
  await render()
  await freeze()
  const intent = api.freezeCandidate.mock.calls[0]![0]
  const copy = structuredClone(result(intent))
  copy.capture.roots[0]!.operations.push(copy.capture.roots[0]!.operations[0]!)
  copy.groups[0]!.items.push({ ...copy.groups[0]!.items[0]!, occurrenceId: crypto.randomUUID() })
  expect(sameCandidate(intent, copy as any, capture as any)).toBe(false)
  for (const name of ['window', 'estimateMinutes', 'reason']) {
    const a = structuredClone(intent), b = structuredClone(intent)
    for (const item of [a, b]) {
      Object.setPrototypeOf(item, { [name]: item[name] })
      delete item[name]
    }
    expect(sameCandidate(a, result(b) as any, capture as any)).toBe(false)
  }
})
it('暂时冲突只查原键，过期明确提示重读且不自动重发', async () => {
  await render()
  api.freezeCandidate.mockRejectedValueOnce({ response: { status: 409, data: { message: 'LOCK_BUSY' } } })
  await freeze()
  expect(view.text()).toContain('查询原候选')
  const saved = api.freezeCandidate.mock.calls[0]![0]
  api.workOrderCandidate.mockResolvedValueOnce(result(saved))
  await click('查询原候选')
  expect(view.text()).toContain('候选已冻结')
  api.freezeCandidate.mockRejectedValueOnce({ response: { status: 409, data: { message: 'SCHED_CAPTURE_EXPIRED' } } })
  await field('候选理由').setValue('重新确认')
  await click('冻结排程候选')
  expect(view.text()).toContain('捕获已过期')
  expect(view.text()).not.toContain('查询原候选')
  expect(api.freezeCandidate).toHaveBeenCalledTimes(2)
})
it('从看板按准确身份读取，独立显示未知实际和不可应用的完整候选', async () => {
  await render()
  await freeze()
  expect(api.workOrderCapture).toHaveBeenCalledWith([rootId])
  expect(view.text()).toContain('工单甲')
  expect(view.text()).toContain('实际未知')
  expect(view.text()).toContain('候选已冻结')
  expect(view.text()).toContain('不授予开工权')
  expect(view.text()).not.toContain('确认应用')
})
it('写请求未返回即刷新只能按原键查询，换身份废弃旧响应', async () => {
  let finish!: (r: unknown) => void
  api.freezeCandidate.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  await render()
  await freeze()
  const input = api.freezeCandidate.mock.calls[0]![0]
  view.unmount()
  await render()
  expect(view.text()).not.toContain('冻结排程候选')
  api.workOrderCandidate.mockResolvedValueOnce(result(input))
  await click('查询原候选')
  expect(api.workOrderCandidate).toHaveBeenCalledWith(input.commandId)
  expect(api.freezeCandidate).toHaveBeenCalledTimes(1)
  expect(view.text()).toContain('候选已冻结')
  localStorage.setItem(AUTH_EPOCH, 'other')
  window.dispatchEvent(new Event(AUTH_EVENT))
  finish(result(input))
  await flushPromises()
  expect(view.text()).not.toContain('候选已冻结')
})
it('读取中切换工单丢弃迟到成功，确认回滚可同键重试，修改理由换键', async () => {
  let finish!: (r: unknown) => void
  api.workOrderCapture.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
  await render()
  await load()
  await field('真实工单标识').setValue(crypto.randomUUID())
  finish(capture)
  await flushPromises()
  expect(view.text()).not.toContain('工单甲')
  api.freezeCandidate.mockRejectedValue({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
  await freeze()
  await click('冻结排程候选')
  expect(api.freezeCandidate.mock.calls[0]![0]).toEqual(api.freezeCandidate.mock.calls[1]![0])
  await field('候选理由').setValue('重新安排')
  await click('冻结排程候选')
  expect(api.freezeCandidate.mock.calls[2]![0].commandId).not.toBe(api.freezeCandidate.mock.calls[0]![0].commandId)
})
it.each(['双侧缺失', '单侧缺失', '错误所有者', '空摘要', '空版本'])('回执引用%s时不能认定已冻结', async variant => {
  await render()
  api.freezeCandidate.mockImplementationOnce(async input => {
    const receipt = structuredClone(result(input))
    const ref = receipt.input.roots[0].snapshotRef
    if (variant === '双侧缺失') delete input.roots[0].snapshotRef.digest
    if (variant.includes('缺失')) delete ref.digest
    if (variant === '错误所有者') ref.owner = 'MES'
    if (variant === '空摘要') ref.digest = ''
    if (variant === '空版本') ref.version = null
    return receipt
  })
  await freeze()
  expect(view.text()).toContain('查询原候选')
  expect(view.text()).not.toContain('候选已冻结')
})

it.each(['重复发生', '前序缺失', '工厂错配', '数量异常', '缺单位', '缺资源', '资源窗口错配', '开工可编辑', '虚构完工区间'])(
  '读取时整份拒绝%s，不建立编辑索引', async variant => {
    const data: any = structuredClone(samples.normal.capture)
    const [first, second] = data.roots
    const [op, next] = first.operations, started = second.operations[0]
    if (variant === '重复发生') next.occurrenceId = op.occurrenceId.toUpperCase()
    if (variant === '前序缺失') next.dependsOn = [started.occurrenceId]
    if (variant === '工厂错配') second.siteRef.id = crypto.randomUUID()
    if (variant === '数量异常') first.quantity = '1e9'
    if (variant === '缺单位') delete first.unit
    if (variant === '缺资源') delete op.resources
    if (variant === '资源窗口错配') op.resourceWindows[0].resource.id = crypto.randomUUID()
    if (variant === '开工可编辑') started.executionState = 'UNKNOWN'
    if (variant === '虚构完工区间') started.actualInterval = samples.normal.input.window
    api.workOrderCapture.mockResolvedValueOnce(data)
    await render()
    await field('真实工单标识').setValue([first.rootId, second.rootId].join(','))
    await click('读取工单快照')
    expect(view.text()).not.toContain('冻结排程候选')
    expect(view.find('.operation').exists()).toBe(false)
    expect(api.freezeCandidate).not.toHaveBeenCalled()
  })

it('提交和刷新查回均先核全原捕获和结果，缺字段或同时缩组只保留原键', async () => {
  const { normal, blank } = samples
  api.workOrderCapture.mockResolvedValueOnce(structuredClone(normal.capture))
  const reply = (input: any): any => structuredClone({ ...normal, ...blank, commandId: input.commandId, input })
  api.freezeCandidate.mockImplementationOnce(async input => {
    const broken = reply(input)
    delete broken.queues
    return broken
  })
  await render()
  await field('真实工单标识').setValue(normal.capture.roots.map(r => r.rootId).join(','))
  await click('读取工单快照')
  expect(view.findAll('.operation')).toHaveLength(3)
  await field('候选理由').setValue(blank.input.reason)
  await click('冻结排程候选')
  const storage = 'cp6.scheduling.work-order.unknown.v1'
  const saved = sessionStorage.getItem(storage)!
  expect(JSON.parse(saved).capture).toEqual(normal.capture)
  const input = api.freezeCandidate.mock.calls[0]![0]
  const smaller = reply(input)
  smaller.capture.roots[0].operations.pop()
  smaller.groups[0].items.pop()
  smaller.queues[0].positions.pop()
  const incomplete = reply(input)
  delete incomplete.groups[0].items[0].reasons
  for (const broken of [smaller, incomplete]) {
    view.unmount()
    await render()
    api.workOrderCandidate.mockResolvedValueOnce(broken)
    await click('查询原候选')
    expect(view.text()).not.toContain('候选已冻结')
    expect(view.text()).not.toContain('冻结排程候选')
    expect(sessionStorage.getItem(storage)).toBe(saved)
  }
  api.workOrderCandidate.mockResolvedValueOnce(reply(input))
  await click('查询原候选')
  expect(view.text()).toContain('候选已冻结')
  expect(sessionStorage.getItem(storage)).toBeNull()
  expect(api.freezeCandidate).toHaveBeenCalledOnce()
})

it('确认回滚后优先级、工序、窗口、估算、重读和更换工单逐次作废草稿键', async () => {
  await render()
  api.freezeCandidate.mockRejectedValue({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
  await freeze()
  const panel = () => view.get('[aria-label="真实工单候选"]')
  const send = async () => { await click('冻结排程候选') }
  const from = '2026-12-24T01:00:00Z', to = '2026-12-24T02:00:00Z'
  await panel().get('select').setValue('URGENT')
  await send()
  await panel().get('.operation input').setValue(from)
  await panel().findAll('.operation input')[1]!.setValue(to)
  await send()
  const windowFields = panel().findAll('fieldset > label input[placeholder]')
  await windowFields[0]!.setValue(from)
  await windowFields[1]!.setValue(to)
  await send()
  await panel().get('input[type="number"]').setValue('15')
  await send()
  await click('读取工单快照')
  await field('候选理由').setValue('交期调整')
  await send()
  await field('真实工单标识').setValue(crypto.randomUUID())
  await freeze()
  const keys = api.freezeCandidate.mock.calls.map(([input]) => input.commandId)
  expect(keys).toHaveLength(7)
  expect(new Set(keys).size).toBe(7)
})
