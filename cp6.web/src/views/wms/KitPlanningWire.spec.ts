import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { kitPlanning, type KitPlan, type KitStock } from '@/api/wms/kitPlanning'
import Planning from './KitPlanning.vue'
import { kitOwner, pendingRecord } from './kitPlanRecovery'
import { sample, type Sample } from './kitPlanningWire/sample'

vi.mock('@/api/wms/kitPlanning', async original => ({
  ...await original<typeof import('@/api/wms/kitPlanning')>(),
  kitPlanning: { list: vi.fn(), options: vi.fn(), read: vi.fn(), select: vi.fn(), preview: vi.fn(), command: vi.fn(), original: vi.fn() },
}))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => true }) }))
vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('@/i18n', () => ({ default: { global: { t: (s: string) => s } } }))

const api = vi.mocked(kitPlanning)
const id = () => crypto.randomUUID()
const confirm = '确认新建组套订单'
let view: ReturnType<typeof mount>
const button = (name: string) => view.findAll('button').find(b => b.text() === name)!
const disabled = (name: string) => button(name).element.matches(':disabled')
async function click(name: string) { await button(name).trigger('click'); await flushPromises() }
async function render() { view = mount(Planning); await flushPromises() }
beforeEach(() => { sessionStorage.clear(); localStorage.clear() })
afterEach(() => { view?.unmount(); vi.restoreAllMocks(); vi.resetAllMocks() })

async function select(s: Sample) {
  const c = s.original.command, order = c.order!
  api.list.mockResolvedValue([s.row]); api.read.mockResolvedValue(s.record)
  api.options.mockResolvedValue(s.options); api.select.mockResolvedValue(s.stock)
  api.preview.mockResolvedValue(s.plan); api.command.mockResolvedValue(s.original)
  await render()
  const generated = vi.spyOn(crypto, 'randomUUID')
  generated.mockReturnValueOnce(c.objectId as ReturnType<typeof id>)
  await click('新建组套')
  await view.get('input[inputmode=decimal]').setValue(order.quantity)
  const selects = view.findAll('select')
  await selects[0]!.setValue(order.unit.id)
  await selects[1]!.setValue(order.destinationId)
  await selects[2]!.setValue(s.selection.poolIds)
  await view.get('[data-test=reason]').setValue(c.reason)
  await click('读取可用份额')
  expect(api.select.mock.calls).toEqual([[s.selection]])
  generated.mockReturnValueOnce(c.operationId as ReturnType<typeof id>)
}

async function preview(s: Sample) {
  await select(s)
  expect(view.findAll('.range')).toHaveLength(s.stock.ranges.length)
  await click('预览组成')
  expect(api.preview.mock.calls).toEqual([[s.original.command]])
}

it.each(['one', 'two', 'adjacent'] as const)('真实序列化同源预览，确认只发一次 %s', async name => {
  const s = sample(name)
  expect(s.plan.cut.cutId).not.toBe(s.stock.manifest.cutId)
  expect(s.plan.cut.contentDigest).toBe(s.stock.manifest.contentDigest)
  expect(s.stock.ranges).toHaveLength(name === 'one' ? 1 : 2)
  expect(new Set(s.stock.ranges.map(r => r.occurrenceId)).size).toBe(1)
  expect(new Set(s.stock.ranges.map(r => r.root.rootId)).size).toBe(name === 'two' ? 2 : 1)
  await preview(s)
  expect(view.text()).toContain('组成计划 ·')
  expect(disabled(confirm)).toBe(false)
  await click(confirm)
  expect(api.command.mock.calls).toEqual([[s.original.command]])
  expect(pendingRecord()).toBeNull()
  expect(view.text()).toContain('已保存')
})

const badPlans: Record<string, (p: KitPlan) => void> = {
  错误订单: p => { p.instruction.id = id() },
  错误指令归属: p => { p.instruction.owner = kitOwner },
  切点属于别单: p => { p.cut.requestedUse.demandRef.id = id() },
  来源基线替换: p => { p.cut.requestedUse.technicalRequirementRef.id = id() },
  库存摘要不同: p => { p.cut.contentDigest = 'f'.repeat(64) },
  切点缺失: p => { Reflect.deleteProperty(p, 'cut') },
  来源根被替换: p => { p.inputs[0]!.pick.rootId = p.inputs[0]!.root.rootId = id() },
  投入份额缺失: p => { Reflect.deleteProperty(p.inputs[0]!.pick, 'from') },
  目标仓位被替换: p => { p.outputs[0]!.place.id = id(); p.outputs[0]!.place.location = '其他位' },
  重复产出发生: p => {
    const line = p.outputs[0]!
    p.outputs.push({ ...line, occurrenceId: line.occurrenceId.toUpperCase(), lot: '模拟重复输出' })
  },
  产出发生缺失: p => { Reflect.deleteProperty(p.outputs[0]!, 'occurrenceId') },
  同根投入来源摘要替换: p => { p.inputs[0]!.root.source.digest = 'e'.repeat(64) },
  组套产出技术版本指向另一基线: p => { p.outputs[0]!.item.technical.revisionRef!.id = id() },
}
it.each(Object.entries(badPlans))('真实序列化预览拒绝%s', async (_, change) => {
  const s = sample()
  change(s.plan)
  await preview(s)
  expect(view.text()).not.toContain('组成计划 ·')
  expect(disabled(confirm)).toBe(true)
  expect(api.command).not.toHaveBeenCalled()
})

const badStocks: Record<string, (s: KitStock) => void> = {
  别单需求: s => { s.manifest.requestedUse.demandRef.id = id() },
  错误基线: s => { s.manifest.requestedUse.technicalRequirementRef.id = id() },
  错误库存池集合: s => { s.manifest.poolIds = [id()] },
  需求版本不同: s => { s.manifest.requestedUse.demandRef.version = '9' },
  份额所属池不在请求内: s => { s.ranges[0]!.poolId = id() },
  份额所属发生不在配方内: s => { s.ranges[0]!.occurrenceId = id() },
  第二根产品换为产出品: s => { s.ranges[1]!.root.dimensions.productRef.id = sample('two').record.snapshot.recipe.output.item.product.id },
}
it.each(Object.entries(badStocks))('真实序列化库存整批拒绝%s', async (_, change) => {
  const s = sample('two')
  change(s.stock)
  await select(s)
  expect(view.findAll('.range')).toHaveLength(0)
  expect(disabled('预览组成')).toBe(true)
  expect(api.preview).not.toHaveBeenCalled()
})

it('目标大小写变体不能重复出现', async () => {
  const { row } = sample()
  api.list.mockResolvedValue([row, { ...row, reference: { ...row.reference, id: row.reference.id.toUpperCase() } }])
  await render()
  expect(view.findAll('tbody tr')).toHaveLength(0)
})
it('在途锁定切换，重新挂载后迟到的详情不能覆盖下一张', async () => {
  const first = sample(), next = sample('two')
  next.row.name = next.record.snapshot.definition.name = '模拟第二张'
  api.list.mockResolvedValue([first.row, next.row])
  let finish!: (record: Sample['record']) => void
  api.read.mockImplementationOnce(() => new Promise(resolve => { finish = resolve })).mockResolvedValueOnce(next.record)
  await render(); await click('查看')
  window.dispatchEvent(new Event('storage'))
  expect(disabled('查看')).toBe(true)
  view.unmount(); await render()
  await view.findAll('tbody tr')[1]!.get('button').trigger('click'); await flushPromises()
  finish(first.record); await flushPromises()
  expect(view.get('article h3').text()).toContain(next.row.name)
})
it('除不尽的确定拒绝说明数量原因及下一步', async () => {
  await select(sample())
  api.preview.mockRejectedValueOnce({ response: { status: 422, data: { code: 422, message: 'KIT_RECIPE_NOT_EXACT' } } })
  await click('预览组成')
  expect(view.get('[role=alert]').text()).toContain('请调整数量后重新预览')
  expect(disabled(confirm)).toBe(true)
  expect(pendingRecord()).toBeNull()
})
it.each(['明确异体', '断线错单', '冲突查无后刷新'])('%s时不重发、不误报成功', async kind => {
  const s = sample(), sent = structuredClone(s.original.command)
  await preview(s)
  api.command.mockRejectedValueOnce(kind === '断线错单' ? Error('模拟失联') :
    { response: { status: 409, data: { message: 'KIT_COMMAND_CONFLICT' } } })
  await click(confirm)
  if (kind === '冲突查无后刷新') api.original.mockRejectedValue({ response: { status: 404, data: { message: 'RESOURCE_NOT_FOUND' } } })
  else {
    if (kind === '明确异体') s.original.command.reason = '模拟已提交原文'
    else s.original.result.objectId = s.original.result.reference.id = id()
    api.original.mockResolvedValue(s.original)
  }
  await click('查原键')
  if (kind === '冲突查无后刷新') { view.unmount(); await render() }
  expect(api.command.mock.calls).toEqual([[sent]])
  expect(api.original.mock.calls).toEqual(Array(kind === '冲突查无后刷新' ? 2 : 1).fill([sent.operationId]))
  expect(view.text()).not.toContain('已保存')
  if (kind === '明确异体') {
    expect(view.text()).not.toContain('提交结果待核实')
    expect(view.text()).toContain('本次提交未被接受')
  } else {
    expect(pendingRecord()?.command).toEqual(sent)
    expect(pendingRecord()?.state).toBe('UNKNOWN')
    expect(button('已核对，退出并重新开始')).toBeUndefined()
    expect(disabled('查询计划')).toBe(true)
    expect(view.text()).not.toContain('本次提交未被接受')
  }
})
