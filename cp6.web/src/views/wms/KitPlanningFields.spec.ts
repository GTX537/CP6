import { expect, it, vi } from 'vitest'
import { matches, sameBody } from './kitPlanRecovery'
import { assemblySource, matchesMaterials, matchesPreview, validStock, validTargets } from './kitPlanResponses'
import { sample, type Sample } from './kitPlanningWire/sample'

vi.mock('@/api/http', () => ({ default: {} }))

// 只排除重新采集的编号和时刻。两者仍须分别有效，不能用空值代替。
const renewed = ['stock.manifest.cutId', 'stock.manifest.observedAt', 'plan.cut.cutId', 'plan.cut.observedAt']
function leaves(value: unknown, path: string): string[] {
  if (!value || typeof value !== 'object') return [path]
  return Object.entries(value).flatMap(([k, v]) => leaves(v, path + '.' + k))
}
function change(target: object, path: string, replace: (v: unknown) => unknown) {
  const parts = path.split('.')
  const k = parts.pop()!
  const parent = parts.reduce((o, field) => Reflect.get(o, field), target)
  const value = replace(Reflect.get(parent, k))
  if (value === undefined) Reflect.deleteProperty(parent, k)
  else Reflect.set(parent, k, value)
}
function different(value: unknown) {
  if (typeof value === 'boolean') return !value
  if (typeof value === 'number') return value + 1
  if (typeof value === 'string') {
    if (/^[0-9a-f-]{36}$/.test(value)) return crypto.randomUUID()
    if (/^[0-9a-f]{64}$/.test(value)) return value.replace(/^./, c => c === 'a' ? 'b' : 'a')
    if (/^\d+$/.test(value)) return String(BigInt(value) + 1n)
    return value + 'X'
  }
  return '不应有值'
}
function accepted(s: Sample) {
  const { definition, recipe } = s.record.snapshot
  const source = s.selection.direction === 'DISASSEMBLE' ? assemblySource(s.record) : undefined
  return matchesMaterials(definition, recipe) && validStock(s.stock, s.selection, recipe, s.options, source) &&
    matchesPreview(s.plan, s.original.command, s.stock, recipe, s.options, source)
}

const wire = sample('two')
const fields = ['stock', 'plan', 'row', 'write', 'lookup'] as const
function responses(s: Sample) {
  return { stock: s.stock, plan: s.plan, row: s.row, write: s.original, lookup: s.original }
}
const paths = fields.flatMap(k => leaves(responses(wire)[k], k))
it('原样允许，重取切点只允许更换编号和观察时刻', () => {
  expect(accepted(wire)).toBe(true)
  expect(matches(wire.original.command, wire.original)).toBe(true)
  expect(validTargets([wire.row])).toBe(true)
  for (const path of renewed) {
    expect(paths).toContain(path)
    const s = sample('two')
    change(s, path, () => path.endsWith('cutId') ? crypto.randomUUID() : '2026-12-22T17:56:59.123Z')
    expect(accepted(s)).toBe(true)
    change(s, path, () => undefined)
    expect(accepted(s)).toBe(false)
  }
})

// 首次签发的摘要、列表原值和区间上限没有第二份等值原件，破坏其格式或取值域。
// 其余引用替换为另一有效标识、版本或摘要，避免只检出类型错误。
it.each(paths.filter(path => !renewed.includes(path)))('逐叶拒绝 %s', path => {
  const s = sample('two')
  const onlyFormat = /^(row\.reference\.(id|version|digest)|row\.(sku|name)|plan\.instruction\.digest|plan\.outputs\.\d+\.lot|(write|lookup)\.result\.(inputDigest|reference\.digest)|stock\.ranges\.\d+\.(from|to))$/
  change(responses(s), path, onlyFormat.test(path) ? () => '' : different)
  if (path.startsWith('row.')) expect(validTargets([s.row])).toBe(false)
  else if (path.startsWith('write.') || path.startsWith('lookup.')) expect(matches(wire.original.command, s.original)).toBe(false)
  else expect(accepted(s)).toBe(false)
})

const branches = (['exempt', 'reverse'] as const).flatMap(name => {
  const s = sample(name)
  return leaves({ ...responses(s), selection: s.selection, recipe: s.record.snapshot.recipe }, '')
    .filter(path => /\.(predecessor|applicabilityRef)\./.test(path))
    .map(path => [name, path.slice(1)] as const)
})
it.each(branches)('非空分支逐叶拒绝 %s %s', (name, path) => {
  const s = sample(name), command = structuredClone(s.original.command)
  expect(accepted(s)).toBe(true)
  expect(matches(command, s.original)).toBe(true)
  change({ ...responses(s), selection: s.selection, recipe: s.record.snapshot.recipe }, path, different)
  if (path.startsWith('write.') || path.startsWith('lookup.')) expect(matches(command, s.original)).toBe(false)
  else expect(accepted(s)).toBe(false)
})

it.each(['reference', 'composition', 'snapshot.plan.instruction'])('拆套原单 %s 的归属、标识、版本和摘要均必需', path => {
  for (const field of ['owner', 'id', 'version', 'digest']) {
    for (const value of [undefined, null, '', field === 'digest' ? '无效摘要' : '9']) {
      const s = sample('reverse')
      change(s.record, path + '.' + field, () => value)
      expect(assemblySource(s.record), field).toBeUndefined()
    }
  }
})
it('拆套按原单 UUID 值核对，三类摘要各自有效，冻结和批准不推进指令版本', () => {
  const s = sample('reverse'), plan = s.record.snapshot.plan!
  s.record.composition!.id = s.record.composition!.id.toUpperCase()
  plan.instruction.id = plan.instruction.id.toUpperCase()
  s.record.reference.version = '5'
  plan.instruction.version = '3'
  expect(accepted(s)).toBe(true)
  plan.instruction.id = s.original.command.objectId
  expect(accepted(s)).toBe(false)
})
it.each(['无产出', '多产出', '发生错位', '缺批号', '批号错形', '缺指令', '非组套', '未批准'])('拆套拒绝原单%s', kind => {
  const s = sample('reverse'), snapshot = s.record.snapshot, plan = snapshot.plan!, output = plan.outputs[0]!
  if (kind === '无产出') plan.outputs = []
  if (kind === '多产出') plan.outputs.push(structuredClone(output))
  if (kind === '发生错位') output.occurrenceId = crypto.randomUUID()
  if (kind === '缺批号') Reflect.deleteProperty(output, 'lot')
  if (kind === '批号错形') output.lot = 'K1'
  if (kind === '缺指令') Reflect.deleteProperty(plan, 'instruction')
  if (kind === '非组套') snapshot.order!.direction = 'DISASSEMBLE'
  if (kind === '未批准') snapshot.state = 'PREPARED'
  expect(assemblySource(s.record)).toBeUndefined()
})
it.each(['K' + 'a'.repeat(23), 'K' + '0'.repeat(25), 'K' + 'A'.repeat(24), 'K' + 'g'.repeat(24),
  'k' + '1'.repeat(24), 'K' + 'f'.repeat(24) + '\n'])('计划批号只接受 K 加 24 位小写十六进制，拒绝 %j', lot => {
  const s = sample('reverse')
  s.plan.outputs[0]!.lot = lot
  expect(accepted(s)).toBe(false)
})
it('拆套缺少原单或池和整根同时改成无批号追踪，选料和预览均拒绝', () => {
  const s = sample('reverse'), recipe = s.record.snapshot.recipe
  const source = assemblySource(s.record)
  expect(source).toBeDefined()
  expect(validStock(s.stock, s.selection, recipe, s.options)).toBe(false)
  expect(matchesPreview(s.plan, s.original.command, s.stock, recipe, s.options)).toBe(false)
  s.options.pools[0]!.lot = ''
  s.stock.ranges[0]!.root.dimensions.lot = s.plan.inputs[0]!.root.dimensions.lot = { kind: 'NOT_TRACKED' }
  expect(validStock(s.stock, s.selection, recipe, s.options, source)).toBe(false)
  expect(matchesPreview(s.plan, s.original.command, s.stock, recipe, s.options, source)).toBe(false)
})

it.each(['owner', 'id', 'version', 'digest'])('引用 %s 单侧、双侧缺失或空值均不能通过', field => {
  for (const missing of [undefined, null, '']) {
    for (const [left, right] of [
      ['stock.ranges.0.root.source', 'plan.inputs.0.root.source'],
      ['stock.ranges.0.root.dimensions.productRef', 'record.snapshot.recipe.inputs.0.item.product'],
      ['record.snapshot.recipe.output.item.mapping', 'plan.outputs.0.item.mapping'],
      ['record.snapshot.recipe.output.item.technical.revisionRef', 'plan.outputs.0.item.technical.revisionRef'],
    ]) {
      const s = sample()
      change(s, left + '.' + field, () => missing)
      expect(accepted(s)).toBe(false)
      change(s, right + '.' + field, () => missing)
      expect(accepted(s)).toBe(false)
    }
  }
})
it('冻结基线独立核验，配方和产出一起改到另一版本也拒绝', () => {
  const s = sample()
  const item = s.record.snapshot.recipe.output.item
  item.technical.revisionRef!.version = s.plan.outputs[0]!.item.technical.revisionRef!.version = '99'
  expect(accepted(s)).toBe(false)
})
it('相邻段同根却指向不同原件时整批丢弃', () => {
  const s = sample('adjacent')
  s.stock.ranges[1]!.root.source.version = '9'
  expect(validStock(s.stock, s.selection, s.record.snapshot.recipe, s.options)).toBe(false)
})
it('不漏比新增字段，业务码与行键按原文，旧库存 UUID 按值', () => {
  const s = sample()
  const root = s.plan.inputs[0]!.root
  root.source.id = root.source.id.toUpperCase()
  root.dimensions.productRef.id = root.dimensions.productRef.id.toUpperCase().replaceAll('-', '')
  s.stock.ranges[0]!.root.dimensions.productRef.id = root.dimensions.productRef.id
  root.dimensions.owner.reference.id = root.dimensions.owner.reference.id.toUpperCase()
  s.plan.outputs[0]!.item.mapping.id = s.plan.outputs[0]!.item.mapping.id.toUpperCase()
  expect(accepted(s)).toBe(true)
  for (const node of [root, root.dimensions, root.source, s.plan.outputs[0]!.item, s.plan.outputs[0]!.item.technical]) {
    Reflect.set(node, 'newField', '不同')
    expect(accepted(s)).toBe(false)
    Reflect.deleteProperty(node, 'newField')
  }
  root.lineKey = root.lineKey.toLowerCase()
  expect(accepted(s)).toBe(false)
})
it('库存各维度有一项与原组件相异就不能选用，即使预览也回显错误维度', () => {
  const { stock } = sample()
  const prefix = 'stock.ranges.0.root.dimensions'
  const dimensions = leaves(stock.ranges[0]!.root.dimensions, prefix)
  for (const path of dimensions) {
    const s = sample()
    change(s, path, different)
    s.plan.inputs[0]!.root = structuredClone(s.stock.ranges[0]!.root)
    expect(validStock(s.stock, s.selection, s.record.snapshot.recipe, s.options), path).toBe(false)
  }
})
it('冻结配方和回显的映射同时换为错归属也拒绝', () => {
  const s = sample()
  s.plan.outputs[0]!.item.mapping.owner = s.record.snapshot.recipe.output.item.mapping.owner = 'Main.Wms.KitPlan.v1'
  expect(accepted(s)).toBe(false)
})
it('定义成品与组件均须匹配原目录引用', () => {
  for (const path of ['product', 'components.0']) {
    for (const field of ['owner', 'id', 'version', 'digest']) {
      const s = sample()
      change(s.record.snapshot.definition, path + '.' + field, different)
      expect(accepted(s)).toBe(false)
    }
  }
})
it('空分支可省略，未追踪批号及空精度包装不产生伪差异', () => {
  const s = sample()
  for (const key of leaves(s.plan, 'plan')) change(s, key, v => v === null ? undefined : v)
  expect(accepted(s)).toBe(true)
  const c = structuredClone(s.original.command)
  for (const key of leaves(c, 'command')) change({ command: c }, key, v => v === null ? undefined : v)
  expect(sameBody(c, s.original.command)).toBe(true)
  expect(matches(c, s.original)).toBe(true)
})

it('拆套分别核对原组件的已知修订和不适用依据，允许空分支省略', () => {
  const s = sample()
  const { recipe, definition } = s.record.snapshot
  const { output, inputs } = recipe
  const known = inputs[0]!, exempt = structuredClone(known)
  known.item.technical.revisionRef!.id = crypto.randomUUID()
  exempt.occurrenceId = crypto.randomUUID()
  exempt.item.product.id = crypto.randomUUID()
  exempt.item.catalogue.id = crypto.randomUUID()
  exempt.item.engineering.id = crypto.randomUUID()
  exempt.item.technical = { kind: 'NOT_APPLICABLE', applicabilityRef: structuredClone(exempt.item.catalogue) }
  inputs.push(exempt)
  definition.components.push(exempt.item.catalogue)
  const order = s.original.command.order!
  const lot = s.plan.outputs[0]!.lot
  s.record.composition = { ...s.row.reference, owner: 'Main.Wms.KitComposition.v1', version: '1' }
  s.record.reference.version = '3'
  Object.assign(s.record.snapshot, { kind: 'ORDER', state: 'APPROVED', order: structuredClone(order), plan: structuredClone(s.plan) })
  s.record.snapshot.plan!.instruction.id = s.record.reference.id
  order.direction = s.selection.direction = 'DISASSEMBLE'
  order.predecessor = s.selection.predecessor = s.record.composition
  const range = s.stock.ranges[0]!, line = s.plan.inputs[0]!
  range.occurrenceId = line.pick.occurrenceId = order.picks[0]!.occurrenceId = output.occurrenceId
  range.to = line.pick.to = order.picks[0]!.to = line.quantity = '1'
  const dims = range.root.dimensions
  dims.productRef = output.item.product
  dims.technicalIdentity = output.item.technical
  dims.baseUomRef = output.item.stockUnit
  dims.lot = { kind: 'TRACKED', lotId: 'K1', lotCode: lot }
  s.options.pools[0]!.lot = lot
  line.root = structuredClone(range.root)
  s.plan.outputs = inputs.map(input => ({ occurrenceId: input.occurrenceId, place: s.plan.outputs[0]!.place,
    item: structuredClone(input.item), baseQuantity: input.quantity, lot: 'K' + input.occurrenceId.replaceAll('-', '').slice(0, 24) }))
  const [a, b] = s.plan.outputs
  b!.item.technical.revisionRef = null
  expect(accepted(s)).toBe(true)
  a!.item.technical.revisionRef = recipe.baseline
  expect(accepted(s)).toBe(false)
  a!.item.technical = known.item.technical
  b!.item.technical.applicabilityRef!.digest = 'e'.repeat(64)
  expect(accepted(s)).toBe(false)
  b!.item.technical.applicabilityRef = exempt.item.catalogue
  b!.item.technical.revisionRef = recipe.baseline
  expect(accepted(s)).toBe(false)
})
