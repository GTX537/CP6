import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import View from './SchedulingBoardPanel.vue'
import { sameCandidate } from './schedulingWorkOrder'

const api = vi.hoisted(() => ({ workOrderCapture: vi.fn(), freezeCandidate: vi.fn(), workOrderCandidate: vi.fn(), context: vi.fn() }))
vi.mock('@/api/mes/scheduling', () => ({ schedulingApi: api }))
vi.mock('@/api/mes/schedulingBoard', () => ({ schedulingBoardApi: api }))
vi.mock('vue-router', () => ({ onBeforeRouteLeave: vi.fn() }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ has: () => true }) }))

const rootId = 'f22f4a81-10f5-4003-8e6e-645db13922f8'
const snapshotRef = { owner: 'Main.Mes.WorkOrderSnapshot.v1', id: crypto.randomUUID(), version: '1', digest: 'a'.repeat(64) }
const occurrenceId = crypto.randomUUID()
const root = { rootId, snapshotRef, workOrderNo: '工单甲', priority: 'NORMAL', quantity: '2', unit: '件',
  operations: [{ occurrenceId, executionState: 'UNKNOWN', processCode: 'P', name: '成形', routeSortOrder: 1, resources: [], dependsOn: [],
    actualReason: 'EXECUTION_UNKNOWN', actualInterval: null, plannedInterval: null }] }
const capture = { captureId: crypto.randomUUID(), siteRef: { id: crypto.randomUUID() }, roots: [root] }
const result = (input: any) => ({ input, capture, commandId: input.commandId, eligible: false, canStart: false,
  manifestDigest: 'b'.repeat(64), groups: [{ rootId, snapshotRef, priority: 'NORMAL', gates: [], items: [{ occurrenceId, basis: 'NONE', rank: 1, reasons: ['UNKNOWN_CONSTRAINT'], proposedInterval: null }] }], queues: [] })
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
  expect(sameCandidate(intent, copy as any)).toBe(false)
  for (const name of ['window', 'estimateMinutes', 'reason']) {
    const a = structuredClone(intent), b = structuredClone(intent)
    for (const item of [a, b]) {
      Object.setPrototypeOf(item, { [name]: item[name] })
      delete item[name]
    }
    expect(sameCandidate(a, result(b) as any)).toBe(false)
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
