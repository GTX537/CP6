import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import Planning from './KitPlanning.vue'
import { kitPlanning, states, type KitCommand, type KitOriginal } from '@/api/wms/kitPlanning'
import { kitBaseline, kitOwner, pendingRecord } from './kitPlanRecovery'
import { kitPlanMessages } from './kitPlanMessages'

const language = vi.hoisted(() => ({ value: 'zh-CN' }))
vi.mock('@/api/wms/kitPlanning', async original => ({
  ...await original<typeof import('@/api/wms/kitPlanning')>(),
  kitPlanning: { list: vi.fn(), options: vi.fn(), read: vi.fn(), select: vi.fn(), preview: vi.fn(), command: vi.fn(), original: vi.fn() },
}))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => true }) }))
vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('@/i18n', () => ({ default: { global: { locale: language, t: (s: string) => s } } }))

// 只模拟传输与专业输入。按实际合同提供切点用途、站点、单位和原始产品，逐项替换待验字段。
const api = vi.mocked(kitPlanning)
const id = () => crypto.randomUUID()
const ref = (owner = kitOwner, objectId: string = id(), version = '1') => ({ owner, id: objectId, version, digest: 'a'.repeat(64) })
const unit = { reference: ref('Main.Erp.UomProfile.v1'), profile: { code: 'EA', name: '件', numerator: '1', denominator: '1',
  mode: 'BASE', baseRef: null, dimensionKey: 'COUNT', enabled: true, quantityScale: 8, packMultiple: null } }
const box = { reference: ref('Main.Erp.UomProfile.v1'), profile: { ...unit.profile, code: 'BOX', name: '箱',
  mode: 'RATIO', baseRef: unit.reference, numerator: '10', packMultiple: '1' } }
const site = ref('Main.Space.PhysicalSiteIdentity.v1'), baseline = ref(kitBaseline), def = ref(kitOwner, id(), '2')
const place = { id: id(), siteId: site.id, warehouseId: id(), warehouse: '模拟仓', location: '模拟位' }
const destination = { ...place, id: id(), location: '模拟输出位' }
const pool = { id: id(), product: '模拟原料', lot: 'K' + 'a'.repeat(24), warehouse: place.warehouse, location: place.location }
const root = id(), input = id(), output = id(), actor = id()
const purpose = { id: 'PRODUCTION', version: '1' }
const owner = { kind: 'SELF', reference: ref('Main.Wms.InventoryIdentity.v1') }
const stockUnit = { id: 'EA', version: '1' }, precision = { id: 'EXACT', version: '1' }
const item = (name: string) => ({ name, engineering: ref('Main.Plm.EngineeringProduct.v1'), specification: ref('Main.Quality.Specification.v1'),
  catalogue: ref('Main.Wms.InventoryIdentity.v1'), product: ref('Main.Erp.ProductIdentity.v1'), purpose, profile: 'PART', base: unit,
  mapping: ref('Main.Plm.EngineeringMapping.v1'), technical: { kind: 'KNOWN', revisionRef: baseline, applicabilityRef: null },
  owner, stockUnit, precision })
const recipe = { site, baseline, purpose: 'PRODUCTION', output: { occurrenceId: output, item: item('模拟套件'), unit, quantity: '1' },
  inputs: [{ occurrenceId: input, item: item('模拟原料'), unit, quantity: '2' }] }
const row = { reference: def, kind: 'DEFINITION' as const, sku: 'SIMULATED', name: '模拟套件', state: 'ACTIVE', direction: null, quantity: null, actions: [] }
const record = { reference: def, snapshot: { kind: 'DEFINITION', state: 'ACTIVE', definition: { sku: row.sku, name: row.name, baseline,
  product: recipe.output.item.catalogue, components: recipe.inputs.map(x => x.item.catalogue), substitutions: [] }, recipe, order: null, plan: null } }
const cut = (target: string) => ({ cutId: id(), coverage: 'COMPLETE', contentDigest: 'b'.repeat(64), poolIds: [pool.id],
  anchorPoolId: pool.id, previousCutId: null, evaluation: 'CURRENT', effectiveAt: null, schema: 'WMS-STOCK-QUERY-1',
  digestDomain: 'STK-SOURCE-CUT/1', observedAt: new Date().toISOString(), reason: null, factCount: 8, pageSize: 200,
  nativeFrontier: [{ poolId: pool.id, sequence: '1', movementId: actor, rowVersion: '1' }],
  requestedUse: { demandRef: ref(kitOwner, target, def.version), technicalRequirementRef: baseline, action: 'CONSUME', purposeRef: purpose } })
const sourceRoot = (rootId: string, occurrenceId: string) => {
  const material = occurrenceId === output ? recipe.output.item : recipe.inputs[0]!.item
  return { rootId, source: ref('SIMULATED-SOURCE', rootId), originalId: rootId, originalOwner: 'SIMULATED', lineKey: '模拟行',
    dimensions: { siteId: site.id, productRef: material.product, technicalIdentity: material.technical, owner,
      originPurposeRef: purpose, baseUomRef: stockUnit, precisionPolicyRef: precision, serialRef: null, handlingUnitRef: null,
      lot: { kind: 'TRACKED', lotId: '模拟批', lotCode: pool.lot, policyRef: null } } }
}
const range = (rootId: string, from: string, to: string, occurrenceId = input) => ({
  occurrenceId, poolId: pool.id, root: sourceRoot(rootId, occurrenceId), place, from, to,
})
function reply(c: KitCommand): KitOriginal {
  return { command: structuredClone(c), result: { operationId: c.operationId, objectId: c.objectId, action: c.action,
    state: states[c.action], reference: ref(kitOwner, c.objectId, c.expected ? String(BigInt(c.expected.version) + 1n) : '1'),
    effect: 'NO_QUANTITY_EFFECT', inputDigest: 'c'.repeat(64) } }
}
const confirm = '确认新建组套订单'
let view: ReturnType<typeof mount>
const button = (label: string) => view.findAll('button').find(b => b.text() === label)!
const disabled = (label: string) => button(label).element.matches(':disabled')
async function click(label: string) { await button(label).trigger('click'); await flushPromises() }
async function render() { view = mount(Planning); await flushPromises() }

beforeEach(() => {
  sessionStorage.clear(); localStorage.clear(); language.value = 'zh-CN'
  api.list.mockResolvedValue([row]); api.read.mockResolvedValue(structuredClone(record))
  api.options.mockResolvedValue({ products: [], units: [unit, box], locations: [place, destination], pools: [pool], departments: [], allowsUnbound: true })
  api.command.mockImplementation(async c => reply(c))
})
afterEach(() => { view?.unmount(); vi.resetAllMocks() })

type Change = (value: any) => void
async function form(stock?: Change, preview?: Change, variant: 'single' | 'box' | 'reverse' | 'edit' = 'single') {
  const reverse = variant === 'reverse', edit = variant === 'edit'
  const conversion = variant === 'box' ? box : unit
  const kit = variant === 'box' ? '10' : '1'
  const parts = variant === 'box' ? [range(root, '2', '14'), range(id(), '0', '8')] :
    reverse ? [range(root, '0', '1', output)] : [range(root, '0', '2')]
  if (reverse || edit) {
    const reference = ref(kitOwner, id(), '4'), state = reverse ? 'APPROVED' : 'DRAFT'
    api.list.mockResolvedValue([{ ...row, kind: 'ORDER', state, reference, direction: 'ASSEMBLE', quantity: '1', actions: edit ? ['EDIT'] : [] }])
    api.read.mockResolvedValue({ reference, composition: reverse ? ref('Main.Wms.KitComposition.v1', reference.id) : null,
      snapshot: { ...structuredClone(record.snapshot), state, kind: 'ORDER',
        plan: reverse ? { instruction: ref('Main.Wms.KitInstruction.v1', reference.id, '2'), kitBaseQuantity: '1',
          recipeBasisQuantity: '1', dispatch: 'NEVER_SENT', capacity: 'NOT_RESERVED', useGate: 'RECHECK_AT_EXECUTION',
          conversion: unit, cutActor: actor, cut: cut(reference.id), inputs: [],
          outputs: [{ occurrenceId: output, place, item: recipe.output.item, baseQuantity: '1', lot: pool.lot }] } : null,
        order: { definition: def, direction: 'ASSEMBLE',
        quantity: '1', unit: unit.reference, destinationId: destination.id, predecessor: null, picks: [], stockDigest: 'b'.repeat(64) } } })
  }
  api.select.mockImplementation(async c => {
    const value = structuredClone({ actorId: actor, manifest: cut(c.orderId), ranges: parts })
    stock?.(value)
    return value
  })
  api.preview.mockImplementation(async c => {
    const result = structuredClone({
      instruction: ref('Main.Wms.KitInstruction.v1', c.objectId, edit ? '5' : '1'), kitBaseQuantity: kit, recipeBasisQuantity: '1',
      dispatch: 'NEVER_SENT', capacity: 'NOT_RESERVED', useGate: 'RECHECK_AT_EXECUTION', conversion, cutActor: actor, cut: cut(c.objectId),
      inputs: c.order!.picks.map(pick => ({ pick: { ...pick }, root: sourceRoot(pick.rootId, pick.occurrenceId), place,
        quantity: String(Number(pick.to) - Number(pick.from)) })).reverse(),
      outputs: (reverse ? recipe.inputs : [recipe.output]).map(line => ({ occurrenceId: line.occurrenceId, place: destination,
        item: line.item, baseQuantity: reverse ? '2' : kit, lot: 'K' + 'b'.repeat(24) })),
    })
    preview?.(result)
    return result
  })
  await render()
  if (reverse) { await click('查看'); await click('按原组成新建拆套') }
  else await click(edit ? '修改草稿' : '新建组套')
  await view.get('input[inputmode=decimal]').setValue('1')
  const [units, places, pools] = view.findAll('select')
  await units!.setValue(conversion.reference.id)
  await places!.setValue(destination.id)
  await pools!.setValue([pool.id])
  await view.get('[data-test=reason]').setValue('模拟核对')
  await click('读取可用份额')
  expect(api.select).toHaveBeenCalledTimes(1)
}

it.each(['single', 'box', 'reverse', 'edit'] as const)('同源预览可确认，重取切点、重排投入和大小写均不影响结果 %s', async variant => {
  await form(undefined, p => {
    p.inputs[0].pick.rootId = p.inputs[0].pick.rootId.toUpperCase()
    p.outputs[0].occurrenceId = p.outputs[0].occurrenceId.toUpperCase()
    p.cut.requestedUse.demandRef.id = p.cut.requestedUse.demandRef.id.toUpperCase()
  }, variant)
  await click('预览组成')
  const submit = variant === 'edit' ? '确认修改草稿' : variant === 'reverse' ? '确认新建拆套订单' : confirm
  expect(disabled(submit)).toBe(false)
  await click(submit)
  expect(api.command).toHaveBeenCalledTimes(1)
  const c = api.command.mock.calls[0]![0]
  expect(c).toEqual(api.preview.mock.calls[0]![0])
  expect(c.order!.direction).toBe(variant === 'reverse' ? 'DISASSEMBLE' : 'ASSEMBLE')
  expect(c.order!.picks).toHaveLength(variant === 'box' ? 2 : 1)
  expect(c.order!.picks[0]!.rootId).toBe(root)
  expect(pendingRecord()).toBeNull()
  expect(view.text()).toContain('已保存')
})

const planErrors: Record<string, Change> = {
  错误订单: p => { p.instruction.id = id() },
  错误指令归属: p => { p.instruction.owner = kitOwner },
  错误指令版本: p => { p.instruction.version = '8' },
  切点属于别单: p => { p.cut.requestedUse.demandRef.id = id() },
  来源基线替换: p => { p.cut.requestedUse.technicalRequirementRef.id = id() },
  库存摘要不同: p => { p.cut.contentDigest = 'd'.repeat(64) },
  切点缺失: p => { delete p.cut },
  来源根被替换: p => { p.inputs[0].pick.rootId = p.inputs[0].root.rootId = id() },
  投入份额缺失: p => { delete p.inputs[0].pick.from },
  目标仓位被替换: p => { p.outputs[0].place.id = id(); p.outputs[0].place.location = '模拟其他位' },
  重复产出发生: p => { p.outputs.push({ ...p.outputs[0], occurrenceId: output.toUpperCase() }) },
  产出发生缺失: p => { delete p.outputs[0].occurrenceId },
  错误操作者: p => { p.cutActor = id() },
  缺操作者: p => { delete p.cutActor },
  需求摘要不同: p => { p.cut.requestedUse.demandRef.digest = 'e'.repeat(64) },
  用途不同: p => { p.cut.requestedUse.action = 'MOVE' },
  缺覆盖: p => { delete p.cut.coverage },
  已发指令: p => { p.dispatch = 'SENT' },
  缺执行复核: p => { delete p.useGate },
  预占容量: p => { p.capacity = 'RESERVED' },
  转换单位错版: p => { p.conversion.reference.version = '66' },
  转换比例不同: p => { p.conversion.profile.numerator = '10' },
  转换精度非有限数: p => { p.conversion.profile.quantityScale = NaN },
  转换单位缺包装倍数: p => { delete p.conversion.profile.packMultiple },
  订单基本量不同: p => { p.kitBaseQuantity = '2' },
  配方基数不同: p => { p.recipeBasisQuantity = '2' },
  来源位置不同: p => { p.inputs[0].place.location = '别处' },
  投入池不同: p => { p.inputs[0].pick.poolId = id() },
  投入发生不同: p => { p.inputs[0].pick.occurrenceId = output },
  根与区间不同: p => { p.inputs[0].root.rootId = id() },
  投入终点不同: p => { p.inputs[0].pick.to = '2.00000001' },
  投入数量不同: p => { p.inputs[0].quantity = '1' },
  产出数量不同: p => { p.outputs[0].baseQuantity = '2' },
  产出产品被替换: p => { p.outputs[0].item.product.id = id() },
  产出工程错归属: p => { p.outputs[0].item.engineering.owner = kitOwner },
  产出规格空摘要: p => { p.outputs[0].item.specification.digest = '' },
  产出批号缺失: p => { delete p.outputs[0].lot },
}
it.each(Object.entries(planErrors))('预览应拦截%s', async (name, change) => {
  // 包装倍数可空，缺失反例须选择明确指定倍数的单位。
  await form(undefined, change, name === '转换单位缺包装倍数' ? 'box' : 'single'); await click('预览组成')
  expect(api.preview).toHaveBeenCalledTimes(1)
  if (!disabled(confirm)) await click(confirm)
  expect(api.command).not.toHaveBeenCalled()
  expect(view.text()).not.toContain('组成计划 ·')
  expect(disabled(confirm)).toBe(true)
})

const stockErrors: Record<string, Change> = {
  别单需求: s => { s.manifest.requestedUse.demandRef.id = id() },
  错误基线: s => { s.manifest.requestedUse.technicalRequirementRef.id = id() },
  错误库存池集合: s => { s.manifest.poolIds = [id()] },
  需求版本不同: s => { s.manifest.requestedUse.demandRef.version = '9' },
  份额所属池不在请求内: s => { s.ranges[0].poolId = id() },
  份额所属发生不在配方内: s => { s.ranges[0].occurrenceId = id() },
  投入方向颠倒: s => { s.ranges[0].occurrenceId = output },
  缺摘要: s => { delete s.manifest.contentDigest },
  空摘要: s => { s.manifest.contentDigest = '' },
  需求无归属: s => { s.manifest.requestedUse.demandRef.owner = null },
  技术基线错归属: s => { s.manifest.requestedUse.technicalRequirementRef.owner = kitOwner },
  非消耗: s => { s.manifest.requestedUse.action = 'MOVE' },
  用途版本错: s => { s.manifest.requestedUse.purposeRef.version = '9' },
  缺用途: s => { delete s.manifest.requestedUse.purposeRef },
  缺切点编号: s => { delete s.manifest.cutId },
  份额缺位置: s => { delete s.ranges[0].place },
  份额缺根: s => { delete s.ranges[0].root.rootId },
  缺起点: s => { delete s.ranges[0].from },
  非有限终点: s => { s.ranges[0].to = Infinity },
  空区间: s => { s.ranges[0].from = '2' },
  后段残缺: s => { s.ranges.push({ ...s.ranges[0], root: null }) },
  同根重叠: s => { s.ranges.push(range(root.toUpperCase(), '1.99999999', '3')) },
}
it.each(Object.entries(stockErrors))('库存应拦截%s', async (_, change) => {
  await form(change)
  if (!disabled('预览组成')) await click('预览组成')
  expect(api.preview).not.toHaveBeenCalled()
  expect(view.text()).not.toContain(root)
  expect(disabled('预览组成')).toBe(true)
})

it('同页目标按 UUID 判重，整页拒绝', async () => {
  api.list.mockResolvedValue([row, { ...row, reference: { ...def, id: def.id.toUpperCase(), version: '3' } }])
  await render()
  expect(view.findAll('tbody tr')).toHaveLength(0)
  expect(view.find('[role=alert]').exists()).toBe(true)
})
it('卸载后迟到的旧版详情不覆盖新目标', async () => {
  const other = { ...row, reference: ref(), sku: 'SIMULATED-2', name: '模拟第二张' }
  api.list.mockResolvedValue([row, other])
  let finish!: (s: typeof record) => void
  api.read.mockImplementationOnce(() => new Promise(r => { finish = r })).mockResolvedValueOnce({ ...record, reference: other.reference,
    snapshot: { ...record.snapshot, definition: { ...record.snapshot.definition, sku: other.sku, name: other.name } } })
  await render(); await click('查看')
  expect(disabled('查看')).toBe(true)
  view.unmount(); await render()
  await view.findAll('tbody tr')[1]!.get('button').trigger('click'); await flushPromises()
  finish(record); await flushPromises()
  expect(view.get('article h3').text()).toContain('模拟第二张')
})

it('同一发生同根相邻两段可用，改原因即使预览失效', async () => {
  await form(s => { s.ranges = [range(root, '0', '1'), range(root.toUpperCase(), '1', '2')] })
  await click('预览组成')
  expect(disabled(confirm)).toBe(false)
  await view.get('[data-test=reason]').setValue('改稿')
  expect(disabled(confirm)).toBe(true)
  expect(view.text()).not.toContain('组成计划 ·')
})
it('第二根被第一根重复代替，不能用两条投入的数量蒙混过关', async () => {
  await form(undefined, p => { p.inputs[1] = p.inputs[0] }, 'box')
  await click('预览组成')
  expect(disabled(confirm)).toBe(true)
})
it('拆套产出不能套用组套方向', async () => {
  await form(undefined, p => { p.outputs[0].occurrenceId = output }, 'reverse')
  await click('预览组成')
  expect(disabled('确认新建拆套订单')).toBe(true)
})
it.each(Object.entries(kitPlanMessages))('拆套表单和选料不符提示采用当前语言 %s', async (locale, copy) => {
  language.value = locale
  await form(s => { s.ranges[0].root.dimensions.lot.lotCode = 'K' + '0'.repeat(24) }, undefined, 'reverse')
  expect(view.findAll('legend').at(-1)!.text()).toBe(copy.disassemble)
  expect(view.get('[data-test=confirm]').text()).toContain(copy.disassemble)
  expect(view.get('[role=alert]').text()).toBe(copy.stockMismatch)
  expect(disabled('预览组成')).toBe(true)
})
it('单位引用两侧同缺仍拦截', async () => {
  const broken = structuredClone(record)
  delete (broken.snapshot.recipe.output.item.base.reference as any).digest
  api.read.mockResolvedValue(broken)
  await form(undefined, p => { delete p.outputs[0].item.base.reference.digest })
  await click('预览组成')
  expect(disabled(confirm)).toBe(true)
})
it('重新预览收到残缺返回时清除上一次预览', async () => {
  await form(); await click('预览组成')
  expect(disabled(confirm)).toBe(false)
  api.preview.mockResolvedValueOnce({ ...await api.preview.mock.results[0]!.value, cut: null })
  await click('预览组成')
  expect(disabled(confirm)).toBe(true)
  expect(view.text()).not.toContain('组成计划 ·')
})
it.each([['zh-CN', '当前成套数量按这个单位不能精确换算，请调整数量后重新预览。'], ['ja', '換算'], ['en', 'quantity'],
  ['zh-TW', '換算'], ['ko', '수량']])('除不尽的确定拒绝说明数量原因和下一步 %s', async (locale, hint) => {
  language.value = locale!
  await form()
  api.preview.mockRejectedValueOnce({ response: { status: 422, data: { code: 422, message: 'KIT_RECIPE_NOT_EXACT' } } })
  await click('预览组成')
  expect(view.get('[role=alert]').text()).toContain(hint!)
  expect(disabled(confirm)).toBe(true)
  expect(pendingRecord()).toBeNull()
})

async function rejected(conflict: boolean) {
  await form(); await click('预览组成')
  api.command.mockRejectedValueOnce(conflict
    ? { response: { status: 409, data: { code: 409, message: 'KIT_COMMAND_CONFLICT' } } } : Error('模拟断线'))
  await click(confirm)
  expect(api.command).toHaveBeenCalledTimes(1)
  return api.command.mock.calls[0]![0]
}
it.each([false, true])('明确异体冲突核对原文后可退出重开，刷新为 %s', async refresh => {
  const c = await rejected(true)
  expect(view.text()).toContain('原键已用于其他正文')
  const other = { ...c, reason: '模拟已提交的不同原文' }
  api.original.mockResolvedValue(reply(other))
  if (refresh) { view.unmount(); await render() } else await click('查原键')
  expect(api.original).toHaveBeenCalledWith(c.operationId)
  expect(view.get('[role=alert]').text()).toContain('本次提交未被接受，编号已用于另一份内容')
  expect(view.text()).not.toContain('提交结果待核实')
  expect(view.text()).not.toContain('已保存')
  expect(view.text()).toContain(c.reason)
  expect(view.text()).toContain(other.reason)
  expect(button('同键重试')).toBeUndefined()
  expect(button('查原键')).toBeUndefined()
  expect(disabled('查询计划')).toBe(true)
  await click('已核对，退出并重新开始')
  expect(pendingRecord()).toBeNull()
  expect(disabled('查询计划')).toBe(false)
  expect(view.find('[data-test=confirm]').exists()).toBe(false)
  expect(api.command).toHaveBeenCalledTimes(1)
  expect(api.original).toHaveBeenCalledTimes(1)
  await click('新建组套')
  expect(view.get<HTMLInputElement>('[data-test=reason]').element.value).toBe('')
})
it.each(['断线后错单', '断线后异体', '冲突后错键', '冲突后残缺', '冲突后原文引用错归属', '冲突后同体'])('%s仍保护原键，不重发', async kind => {
  const c = await rejected(kind.startsWith('冲突'))
  const result = reply(kind === '冲突后同体' ? c : { ...c, reason: '不同正文' })
  if (kind === '断线后错单') result.result.objectId = result.result.reference.id = id()
  if (kind === '冲突后错键') result.result.operationId = result.command.operationId = id()
  if (kind === '冲突后残缺') delete (result.result as any).state
  if (kind === '冲突后原文引用错归属') result.command.order!.definition.owner = kitBaseline
  api.original.mockResolvedValue(result)
  await click('查原键')
  expect(pendingRecord()?.command).toEqual(c)
  expect(pendingRecord()?.state).toBe('UNKNOWN')
  expect(api.command).toHaveBeenCalledTimes(1)
  expect(api.original).toHaveBeenCalledTimes(1)
  expect(view.text()).not.toContain('已保存')
  expect(button('已核对，退出并重新开始')).toBeUndefined()
  expect(disabled('查询计划')).toBe(true)
})

it('只有完整空批次才提示没有可用份额', async () => {
  await form(s => { s.ranges = [] })
  expect(view.text()).toContain('没有符合本配方和当前用途的可用份额')
  expect(disabled(confirm)).toBe(true)
})
it('份额在途修改数量后，迟到的旧份额不能恢复预览', async () => {
  await form()
  const old = await api.select.mock.results[0]!.value
  let finish!: (s: typeof old) => void
  api.select.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  await click('读取可用份额')
  await view.get('input[inputmode=decimal]').setValue('2')
  finish(old); await flushPromises()
  expect(view.text()).not.toContain(root)
  expect(disabled('预览组成')).toBe(true)
})
it.each([true, false])('预览在途改稿时忽略旧的成功或拒绝 %s', async success => {
  await form(); await click('预览组成')
  const previous = await api.preview.mock.results[0]!.value
  let finish!: () => void
  api.preview.mockImplementationOnce(() => new Promise((resolve, reject) => {
    finish = () => success ? resolve(previous) : reject({ response: { status: 422, data: { message: 'KIT_RECIPE_NOT_EXACT' } } })
  }))
  await click('预览组成')
  await view.get('[data-test=reason]').setValue('改变草稿')
  finish(); await flushPromises()
  expect(disabled(confirm)).toBe(true)
  expect(view.text()).not.toContain('组成计划 ·')
  expect(view.find('[role=alert]').exists()).toBe(false)
})
it('起止同时越过原可用段，即使长度和回显一致也不采用', async () => {
  await form()
  const inputs = view.findAll('.range input[inputmode=decimal]')
  await inputs[0]!.setValue('1')
  await inputs[1]!.setValue('3')
  await click('预览组成')
  expect(disabled(confirm)).toBe(true)
  expect(view.text()).not.toContain('组成计划 ·')
})
it('两段在原可用范围内相交，即使总量相符也拒绝', async () => {
  await form(s => { s.ranges = [range(root, '0', '1'), range(root.toUpperCase(), '1', '2')] })
  const inputs = view.findAll('.range input[inputmode=decimal]')
  await inputs[2]!.setValue('0')
  await inputs[3]!.setValue('1')
  await click('预览组成')
  expect(disabled(confirm)).toBe(true)
})
it('返回完整但无效的第二个目标，不能保留首行', async () => {
  api.list.mockResolvedValue([row, { ...row, reference: ref(), actions: ['APPROVE'] }])
  await render()
  expect(view.findAll('tbody tr')).toHaveLength(0)
})
