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
const reverseConfirm = '确认新建拆套订单'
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
  const reverse = order.direction === 'DISASSEMBLE'
  if (reverse) {
    await click('查看')
    expect(view.text()).toContain('计划批号 ' + s.record.snapshot.plan!.outputs[0]!.lot)
  }
  const generated = vi.spyOn(crypto, 'randomUUID')
  generated.mockReturnValueOnce(c.objectId as ReturnType<typeof id>)
  await click(reverse ? '按原组成新建拆套' : '新建组套')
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

function onlyLookup(s: Sample) {
  const c = s.original.command
  expect(pendingRecord()?.state).toBe('UNKNOWN')
  expect(pendingRecord()?.command).toEqual(c)
  expect(view.text()).toContain(c.operationId)
  expect(view.text()).not.toContain('已保存')
  expect(view.find('[role=status]').exists()).toBe(false)
  expect(view.get('[role=alert]').text()).toContain('仅查原键')
  expect(view.findAll('button').filter(b => !b.element.matches(':disabled')).map(b => b.text())).toEqual(['查原键'])
  expect(api.command.mock.calls).toEqual([[c]])
}

it.each(['one', 'two', 'adjacent', 'exempt', 'reverse'] as const)('补充复核 %s 缺项直返与错单查回均保留原键，最后同键恢复', async name => {
  const s = sample(name), c = s.original.command
  expect(s.stock.manifest.cutId).not.toBe(s.plan.cut.cutId)
  if (name === 'exempt' || name === 'reverse') {
    expect(s.record.snapshot.recipe.inputs[0]!.item.technical.kind).toBe('NOT_APPLICABLE')
    expect(s.plan.conversion.profile.packMultiple).toBeNull()
  }
  if (name === 'reverse') {
    expect(s.record.composition!.id).toBe(s.record.reference.id)
    expect(s.record.snapshot.plan!.instruction.id).toBe(s.record.reference.id)
    expect(s.record.snapshot.plan!.outputs[0]!.lot).toBe(s.stock.ranges[0]!.root.dimensions.lot.lotCode)
    expect(s.plan.outputs[0]!.item.technical.kind).toBe('NOT_APPLICABLE')
  }
  await preview(s)
  const label = name === 'reverse' ? reverseConfirm : confirm
  expect(view.text()).toContain('计划批号 ' + s.plan.outputs[0]!.lot)
  expect(disabled(label)).toBe(false)
  const missing = structuredClone(s.original), wrong = structuredClone(s.original)
  Reflect.deleteProperty(missing.result.reference, 'digest')
  wrong.command.order!.picks[0]!.rootId = id()
  api.command.mockResolvedValueOnce(missing)
  api.original.mockResolvedValueOnce(wrong).mockResolvedValueOnce(s.original)
  await click(label)
  onlyLookup(s)
  await click('查原键')
  onlyLookup(s)
  await click('查原键')
  expect(api.original.mock.calls).toEqual([[c.operationId], [c.operationId]])
  expect(api.command.mock.calls).toEqual([[c]])
  expect(pendingRecord()).toBeNull()
  expect(view.get('[role=status]').text()).toContain('已保存')
  expect(view.find('[role=alert]').exists()).toBe(false)
})

it.each(['exempt', 'reverse'] as const)('补充复核 %s 完整直接回执一次提交即清原键', async name => {
  const s = sample(name)
  await preview(s)
  const label = name === 'reverse' ? reverseConfirm : confirm
  expect(view.text()).toContain('计划批号 ' + s.plan.outputs[0]!.lot)
  expect(disabled(label)).toBe(false)
  await click(label)
  expect(api.command.mock.calls).toEqual([[s.original.command]])
  expect(api.original).not.toHaveBeenCalled()
  expect(pendingRecord()).toBeNull()
  expect(view.get('[role=status]').text()).toContain(label.slice(2) + '已保存')
})

it('补充复核 原组成属于别单，打开时不采用且不能带错前驱选料', async () => {
  const s = sample('reverse')
  s.record.composition!.id = id()
  api.list.mockResolvedValue([s.row])
  api.read.mockResolvedValue(s.record)
  await render()
  await click('查看')
  expect(button('按原组成新建拆套')).toBeUndefined()
  expect(view.text()).not.toContain('计划批号')
  expect(view.get('[role=alert]').text()).toContain('重新读取')
  expect(api.select).not.toHaveBeenCalled()
  expect(api.preview).not.toHaveBeenCalled()
  expect(api.command).not.toHaveBeenCalled()
})

it('补充复核 原单批号不符，即使池、份额和预览投入一致也拒绝', async () => {
  const s = sample('reverse'), lot = s.record.snapshot.plan!.outputs[0]!.lot
  const other = lot.slice(0, -1) + (lot.endsWith('a') ? 'b' : 'a')
  s.options.pools[0]!.lot = s.stock.ranges[0]!.root.dimensions.lot.lotCode = s.plan.inputs[0]!.root.dimensions.lot.lotCode = other
  await select(s)
  expect(view.findAll('.range')).toHaveLength(0)
  expect(disabled('预览组成')).toBe(true)
  expect(disabled(reverseConfirm)).toBe(true)
  expect(view.get('[role=alert]').text()).toContain('份额与原单不符，请重新读取')
  expect(api.preview).not.toHaveBeenCalled()
  expect(api.command).not.toHaveBeenCalled()
})

it('补充复核 首发计划批号格式错误不展示也不能确认', async () => {
  const s = sample('exempt')
  s.plan.outputs[0]!.lot = '待补批号'
  await preview(s)
  expect(view.text()).not.toContain('计划批号')
  expect(disabled(confirm)).toBe(true)
  expect(view.get('[role=alert]').text()).toContain('重新读取')
  expect(api.command).not.toHaveBeenCalled()
})

it.each(['组成摘要', '指令摘要', '批号', '原组成缺失'])('进入拆套时重读发现%s变化，不能使用原来的入口', async kind => {
  const s = sample('reverse'), next = structuredClone(s.record)
  if (kind === '组成摘要') next.composition!.digest = 'a'.repeat(64)
  if (kind === '指令摘要') next.snapshot.plan!.instruction.digest = 'b'.repeat(64)
  if (kind === '批号') next.snapshot.plan!.outputs[0]!.lot = 'K' + '0'.repeat(24)
  if (kind === '原组成缺失') next.composition = null
  api.list.mockResolvedValue([s.row])
  api.read.mockResolvedValueOnce(s.record).mockResolvedValueOnce(next)
  await render()
  await click('查看')
  await click('按原组成新建拆套')
  expect(view.get('[role=alert]').text()).toContain('重新读取')
  expect(button('读取可用份额')).toBeUndefined()
  expect(api.options).not.toHaveBeenCalled()
  expect(api.select).not.toHaveBeenCalled()
})

it('拆套选料前再次检查原单，错误前驱不得发出请求且旧预览作废', async () => {
  const s = sample('reverse')
  await preview(s)
  expect(disabled(reverseConfirm)).toBe(false)
  s.record.composition!.id = id()
  await click('读取可用份额')
  expect(api.select).toHaveBeenCalledTimes(1)
  expect(view.findAll('.range')).toHaveLength(0)
  expect(disabled(reverseConfirm)).toBe(true)
  expect(view.text()).not.toContain('组成计划 ·')
  expect(view.get('[role=alert]').text()).toContain('重新读取')
})

it.each(['选料后段', '预览投入', '预览产出'])('拆套%s批号错时拒绝整批并清掉上次预览', async kind => {
  const s = sample('reverse')
  await preview(s)
  expect(disabled(reverseConfirm)).toBe(false)
  if (kind === '选料后段') {
    const stock = structuredClone(s.stock), second = structuredClone(stock.ranges[0]!)
    stock.ranges[0]!.to = second.from = '0.5'
    second.root.rootId = id()
    second.root.dimensions.lot.lotCode = 'K' + '0'.repeat(24)
    stock.ranges.push(second)
    api.select.mockResolvedValueOnce(stock)
    await click('读取可用份额')
    expect(view.findAll('.range')).toHaveLength(0)
    expect(disabled('预览组成')).toBe(true)
  } else {
    const next = structuredClone(s.plan)
    if (kind === '预览投入') next.inputs[0]!.root.dimensions.lot.lotCode = 'K' + '0'.repeat(24)
    else next.outputs[0]!.lot = 'K1'
    api.preview.mockResolvedValueOnce(next)
    await click('预览组成')
  }
  expect(view.get('[role=alert]').text()).toContain('重新读取')
  expect(view.text()).not.toContain('组成计划 ·')
  expect(disabled(reverseConfirm)).toBe(true)
  expect(api.command).not.toHaveBeenCalled()
})

it.each([true, false])('修改拆套草稿按前驱重读组套原单，组成一致为 %s', async valid => {
  const s = sample('reverse'), prior = s.record, c = s.original.command
  const reference = s.original.result.reference
  const draft = { ...prior, reference, composition: null, snapshot: { ...prior.snapshot, state: 'DRAFT', order: c.order, plan: s.plan } }
  api.list.mockResolvedValue([{ ...s.row, reference, state: 'DRAFT', direction: 'DISASSEMBLE', actions: ['EDIT'] }])
  if (!valid) prior.composition!.id = id()
  api.read.mockResolvedValueOnce(draft).mockResolvedValueOnce(prior)
  api.options.mockResolvedValue(s.options)
  api.select.mockResolvedValue(s.stock)
  await render()
  await click('修改草稿')
  expect(api.read.mock.calls).toEqual([[reference.id, reference.version], [c.order!.predecessor!.id]])
  if (!valid) {
    expect(api.options).not.toHaveBeenCalled()
    expect(view.get('[role=alert]').text()).toContain('重新读取')
    expect(button('读取可用份额')).toBeUndefined()
    return
  }
  await view.get('[data-test=reason]').setValue(c.reason)
  await click('读取可用份额')
  expect(api.select.mock.calls).toEqual([[s.selection]])
  api.preview.mockResolvedValue({ ...s.plan, instruction: { ...s.plan.instruction, version: '2' } })
  await click('预览组成')
  expect(disabled('确认修改草稿')).toBe(false)
})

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
