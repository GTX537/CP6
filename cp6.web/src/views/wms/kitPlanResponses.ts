import type { KitCommand, KitCut, KitDefinition, KitItem, KitOptions, KitPick, KitPlace, KitPlan, KitRecord, KitRef, KitRoot, KitSelection,
  KitStock, KitSummary, KitUnit } from '@/api/wms/kitPlanning'
import { absent, amount, has, inventory, kitBaseline, sameId, sameRef, sameWire, stockTextId, text, unitOwner,
  uuid, validCommand, validDigest, validRef } from './kitPlanRecovery'
import { stockCutId } from './stockSourceCutPage'

type Recipe = KitRecord['snapshot']['recipe']
type Range = KitStock['ranges'][number]
const compositionOwner = 'Main.Wms.KitComposition.v1'
const instructionOwner = 'Main.Wms.KitInstruction.v1'
const planLot = (lot: unknown) => typeof lot === 'string' && /^K[0-9a-f]{24}$/.test(lot)
const uniqueIds = (ids: string[]) => ids.every(uuid) && new Set(ids.map(stockCutId)).size === ids.length
function samePools(actual: string[], expected: string[]) {
  return Array.isArray(actual) && Array.isArray(expected) && actual.length > 0 && actual.length === expected.length &&
    uniqueIds(actual) && uniqueIds(expected) && expected.every(id => actual.some(pool => sameId(id, pool)))
}

const actions: Record<KitSummary['kind'], Record<string, string[]>> = {
  DEFINITION: { DRAFT: ['REVISE', 'ACTIVATE'], ACTIVE: ['REVISE', 'RETIRE'], RETIRED: ['REVISE'] },
  ORDER: { DRAFT: ['EDIT', 'PREPARE', 'CANCEL'], PREPARED: ['APPROVE', 'CANCEL'], APPROVED: ['CANCEL'], CANCELLED: [] },
}
export function validTargets(rows: KitSummary[]) {
  return Array.isArray(rows) && rows.every(row => {
    if (!has(row, 'reference', 'kind', 'sku', 'name', 'state', 'actions') ||
      !validRef(row.reference) || !text(row.sku) || !text(row.name) || !Object.hasOwn(actions, row.kind) ||
      !Object.hasOwn(actions[row.kind], row.state) || !Array.isArray(row.actions)) return false
    const allowed = actions[row.kind][row.state]!
    return row.actions.every(action => allowed.includes(action)) && new Set(row.actions).size === row.actions.length &&
      (row.kind === 'DEFINITION' ? absent(row, 'direction') && absent(row, 'quantity') :
        has(row, 'direction', 'quantity') && (row.direction === 'ASSEMBLE' || row.direction === 'DISASSEMBLE') && !!amount(row.quantity))
  }) && uniqueIds(rows.map(row => row.reference.id))
}

function validCode(code: KitItem['purpose']) {
  return has(code, 'id', 'version') && stockTextId(code.id) !== null && text(code.version)
}
// 库存来源、货主和批次策略由各自原件指定归属，允许文本标识和版本。跨响应仍逐字核对归属和版本。
function evidence(ref: KitRef | null | undefined) {
  return !!ref && has(ref, 'owner', 'id', 'version', 'digest') && text(ref.owner) &&
    stockTextId(ref.id) !== null && text(ref.version) && validDigest(ref.digest)
}
function validPlace(p: KitPlace) {
  return has(p, 'id', 'warehouseId', 'siteId', 'warehouse', 'location') && uuid(p.id) && uuid(p.warehouseId) &&
    uuid(p.siteId) && text(p.warehouse) && text(p.location)
}
function samePlace(a: KitPlace, b: KitPlace) {
  return validPlace(a) && validPlace(b) && sameId(a.id, b.id) && sameId(a.warehouseId, b.warehouseId) &&
    sameId(a.siteId, b.siteId) && a.warehouse === b.warehouse && a.location === b.location
}
function validCut(cut: KitCut, selection: KitSelection, recipe: Recipe) {
  if (!has(cut, 'cutId', 'anchorPoolId', 'coverage', 'contentDigest', 'poolIds', 'requestedUse', 'evaluation', 'schema',
    'digestDomain', 'observedAt', 'nativeFrontier', 'factCount', 'pageSize') || !uuid(cut.cutId) ||
    cut.coverage !== 'COMPLETE' || !validDigest(cut.contentDigest) || !samePools(cut.poolIds, selection.poolIds) ||
    !sameId(cut.anchorPoolId, cut.poolIds[0]) || cut.evaluation !== 'CURRENT' || cut.schema !== 'WMS-STOCK-QUERY-1' ||
    cut.digestDomain !== 'STK-SOURCE-CUT/1' || !absent(cut, 'previousCutId') || !absent(cut, 'effectiveAt') || !absent(cut, 'reason') ||
    !text(cut.observedAt) || !Number.isFinite(Date.parse(cut.observedAt)) || cut.pageSize !== 200 ||
    !Number.isSafeInteger(cut.factCount) || cut.factCount < 1 || !Array.isArray(cut.nativeFrontier) ||
    !cut.nativeFrontier.every(f => has(f, 'poolId') && (absent(f, 'sequence')
      ? absent(f, 'movementId') && absent(f, 'rowVersion')
      : has(f, 'movementId', 'rowVersion') && text(f.sequence) && uuid(f.movementId) && text(f.rowVersion))) ||
    !samePools(cut.nativeFrontier.map(f => f.poolId), cut.poolIds)) return false
  const use = cut.requestedUse
  return has(use, 'action', 'purposeRef', 'demandRef', 'technicalRequirementRef') && use.action === 'CONSUME' &&
    sameWire(use.purposeRef, recipe.output.item.purpose) && sameRef(use.technicalRequirementRef, recipe.baseline, kitBaseline) &&
    validRef(use.demandRef) && sameId(use.demandRef.id, selection.orderId) && use.demandRef.version === selection.definition.version
}

// 重新捕获会生成新的 cutId 和 observedAt，分别验值。其余内容全部比较，池编号按 UUID 集合对齐。
function cutContent({ cutId, observedAt, poolIds, ...rest }: KitCut) {
  return { ...rest, poolIds: poolIds.map(stockCutId).sort() }
}

// 半开区间按 Root 独立核重，允许相邻和同一发生多根。数量全程按合同的八位小数比较。
function disjoint(parts: { rootId: string; from: string; to: string }[]) {
  const ends = new Map<string, bigint>()
  const spans = parts.map(p => ({ root: stockCutId(p.rootId), from: amount(p.from), to: amount(p.to) }))
  spans.sort((a, b) => (a.from ?? 0n) < (b.from ?? 0n) ? -1 : (a.from === b.from ? 0 : 1))
  for (const { root, from, to } of spans) {
    if (!root || from === undefined || to === undefined || to <= from || from < (ends.get(root) ?? 0n)) return false
    ends.set(root, to)
  }
  return true
}

// 冻结定义按库存身份选料，工程发生的顺序可以与选择顺序不同。
export function matchesMaterials(definition: KitDefinition, recipe: Recipe) {
  if (!has(definition, 'baseline', 'product', 'components') || !has(recipe, 'baseline', 'output', 'inputs') ||
    !sameRef(definition.baseline, recipe.baseline, kitBaseline) ||
    !sameRef(definition.product, recipe.output?.item?.catalogue, inventory) ||
    !Array.isArray(definition.components) || !Array.isArray(recipe.inputs) ||
    definition.components.length !== recipe.inputs.length) return false
  const remaining = [...definition.components]
  for (const line of recipe.inputs) {
    const index = remaining.findIndex(ref => sameRef(ref, line?.item?.catalogue, inventory))
    if (index < 0) return false
    remaining.splice(index, 1)
  }
  return true
}

// 冻结、批准各推进一版订单，沿用最后一版草稿的指令。组成单独签发第一版，三类摘要互不求等。
export function assemblySource(record?: KitRecord) {
  if (!record || !has(record, 'reference', 'snapshot', 'composition') || !validRef(record.reference) ||
    !validRef(record.composition, compositionOwner) || record.composition.version !== '1' ||
    !sameId(record.reference.id, record.composition.id)) return
  const { snapshot } = record
  if (!has(snapshot, 'kind', 'state', 'order', 'plan', 'recipe') || snapshot.kind !== 'ORDER' || snapshot.state !== 'APPROVED') return
  const { order, plan, recipe } = snapshot
  if (!order || !has(order, 'direction', 'definition') || order.direction !== 'ASSEMBLE' || !absent(order, 'predecessor') ||
    !validRef(order.definition) || !plan || !has(plan, 'instruction', 'outputs') || !validRef(plan.instruction, instructionOwner) ||
    !sameId(record.reference.id, plan.instruction.id) || BigInt(plan.instruction.version) + 2n !== BigInt(record.reference.version) ||
    !Array.isArray(plan.outputs) || plan.outputs.length !== 1 || !has(recipe, 'output') || !has(recipe.output, 'occurrenceId')) return
  const output = plan.outputs[0]
  if (!output || !has(output, 'occurrenceId', 'lot') || !sameId(output.occurrenceId, recipe.output.occurrenceId) || !planLot(output.lot)) return
  return { reference: { ...record.reference }, instruction: { ...plan.instruction }, composition: { ...record.composition },
    definition: { ...order.definition }, occurrenceId: output.occurrenceId, lot: output.lot }
}
type AssemblySource = ReturnType<typeof assemblySource>

function validRoot(root: KitRoot, item: KitItem, siteId: string, poolLot: string, source: AssemblySource) {
  if (!has(root, 'rootId', 'dimensions', 'source', 'originalId', 'originalOwner', 'lineKey') ||
    !uuid(root.rootId) || !evidence(root.source) || !uuid(root.originalId) || !text(root.originalOwner) || !text(root.lineKey)) return false
  const d = root.dimensions
  if (!has(d, 'siteId', 'productRef', 'technicalIdentity', 'owner', 'originPurposeRef', 'baseUomRef', 'precisionPolicyRef', 'lot') ||
    !sameId(d.siteId, siteId) || !sameWire(d.productRef, item.product) || !sameWire(d.technicalIdentity, item.technical) ||
    !sameWire(d.owner, item.owner) || !sameWire(d.originPurposeRef, item.purpose) || !sameWire(d.baseUomRef, item.stockUnit) ||
    !sameWire(d.precisionPolicyRef, item.precision) || !absent(d, 'serialRef') || !absent(d, 'handlingUnitRef')) return false
  const lot = d.lot
  if (source && (lot?.kind !== 'TRACKED' || lot.lotCode !== source.lot)) return false
  return has(lot, 'kind') && (lot.kind === 'TRACKED'
    ? has(lot, 'lotId', 'lotCode') && text(lot.lotId) && text(lot.lotCode) && lot.lotCode === poolLot && absent(lot, 'policyRef')
    : lot.kind === 'NOT_TRACKED' && poolLot === '' && absent(lot, 'lotId') && absent(lot, 'lotCode') &&
      (absent(lot, 'policyRef') || evidence(lot.policyRef)))
}

export function validStock(stock: KitStock, selection: KitSelection, recipe: Recipe, options: KitOptions, source?: AssemblySource) {
  if (!has(stock, 'actorId', 'manifest', 'ranges') || !uuid(stock.actorId) || !Array.isArray(stock.ranges) ||
    !has(selection, 'orderId', 'definition', 'direction', 'predecessor', 'poolIds') || !validRef(selection.definition) ||
    !(selection.direction === 'ASSEMBLE' ? selection.predecessor === null && !source :
      selection.direction === 'DISASSEMBLE' && source && sameRef(selection.predecessor, source.composition, compositionOwner) &&
      sameRef(selection.definition, source.definition) && sameId(source.occurrenceId, recipe?.output?.occurrenceId)) ||
    !has(recipe, 'site', 'baseline', 'purpose', 'output', 'inputs') || recipe.purpose !== 'PRODUCTION' ||
    !validRef(recipe.site, 'Main.Space.PhysicalSiteIdentity.v1') || !Array.isArray(recipe.inputs) || !recipe.inputs.length ||
    !has(recipe.output, 'item') || !has(recipe.output.item, 'purpose') || !validCut(stock.manifest, selection, recipe)) return false
  const lines = [recipe.output, ...recipe.inputs]
  if (!lines.every(line => has(line, 'occurrenceId', 'item') && validItem(line.item)) ||
    !uniqueIds(lines.map(line => line.occurrenceId)) ||
    !sameRef(recipe.output.item.technical.revisionRef, recipe.baseline, kitBaseline)) return false
  const allowed = selection.direction === 'ASSEMBLE' ? recipe.inputs : [recipe.output]
  const roots = new Map<string, KitRoot>()
  return stock.ranges.every(r => {
    if (!has(r, 'occurrenceId', 'poolId', 'place', 'root', 'from', 'to') || !selection.poolIds.some(id => sameId(id, r.poolId)) ||
      !validPlace(r.place) || !sameId(r.place.siteId, recipe.site.id)) return false
    const line = allowed.find(line => sameId(line.occurrenceId, r.occurrenceId))
    const pool = options.pools.find(p => sameId(p.id, r.poolId))
    if (!line || !pool || !has(pool, 'id', 'warehouse', 'location', 'lot') || pool.warehouse !== r.place.warehouse ||
      pool.location !== r.place.location || !options.locations.some(p => samePlace(p, r.place)) ||
      !validRoot(r.root, line.item, recipe.site.id, pool.lot, source)) return false
    const id = stockCutId(r.root.rootId)!
    const prior = roots.get(id)
    if (prior && !sameWire(prior, r.root)) return false
    roots.set(id, r.root)
    return true
  }) && disjoint(stock.ranges.map(r => ({ rootId: r.root.rootId, from: r.from, to: r.to })))
}

function validUnit(unit: KitUnit) {
  if (!has(unit, 'reference', 'profile') || !validRef(unit.reference, unitOwner)) return false
  const p = unit.profile
  const ratio = (v: string) => typeof v === 'string' && /^[1-9]\d{0,1023}$/.test(v)
  return has(p, 'code', 'name', 'mode', 'dimensionKey', 'enabled', 'numerator', 'denominator', 'quantityScale') &&
    Number.isInteger(p.quantityScale) && p.quantityScale >= 0 && p.quantityScale <= 1024 && (absent(p, 'packMultiple') || text(p.packMultiple)) &&
    text(p.code) && text(p.name) && p.dimensionKey === 'COUNT' && p.enabled === true &&
    (p.mode === 'BASE' ? absent(p, 'baseRef') && p.numerator === '1' && p.denominator === '1' :
      p.mode === 'RATIO' && has(p, 'baseRef') && validRef(p.baseRef, unitOwner) && ratio(p.numerator) && ratio(p.denominator))
}
function sameUnit(a: KitUnit, b: KitUnit) {
  return validUnit(a) && validUnit(b) && sameWire(a, b)
}
function inBase(value: string, unit: KitUnit, base: KitUnit) {
  const n = amount(value)
  if (!n || !validUnit(unit) || !validUnit(base) || base.profile.mode !== 'BASE') return
  if (unit.profile.mode === 'BASE') return sameUnit(unit, base) ? n : undefined
  if (!sameRef(unit.profile.baseRef, base.reference, unitOwner)) return
  const scaled = n * BigInt(unit.profile.numerator), divisor = BigInt(unit.profile.denominator)
  if (scaled % divisor === 0n) return scaled / divisor
}

function validItem(item: KitItem) {
  if (!has(item, 'name', 'profile', 'engineering', 'specification', 'product', 'catalogue', 'mapping', 'base',
    'purpose', 'stockUnit', 'precision', 'owner', 'technical') || !text(item.name) || !['KIT', 'PART', 'DISCRETE'].includes(item.profile) ||
    !validRef(item.engineering, 'Main.Plm.EngineeringProduct.v1') || !validRef(item.specification, 'Main.Quality.Specification.v1') ||
    !validRef(item.catalogue, inventory) || !validRef(item.mapping, 'Main.Plm.EngineeringMapping.v1') ||
    !validRef(item.product, 'Main.Erp.ProductIdentity.v1') || !validUnit(item.base) || item.base.profile.mode !== 'BASE' ||
    !validCode(item.purpose) || !validCode(item.stockUnit) || !validCode(item.precision) ||
    !has(item.owner, 'kind', 'reference') || !['SELF', 'CUSTOMER'].includes(item.owner.kind) || !evidence(item.owner.reference)) return false
  const tech = item.technical
  return has(tech, 'kind') && (tech.kind === 'KNOWN'
    ? has(tech, 'revisionRef') && validRef(tech.revisionRef, kitBaseline) && absent(tech, 'applicabilityRef')
    : tech.kind === 'NOT_APPLICABLE' && absent(tech, 'revisionRef') && has(tech, 'applicabilityRef') &&
      sameRef(tech.applicabilityRef, item.catalogue, inventory))
}

function matchesPick(p: KitPick, expected: KitPick) {
  return has(p, 'occurrenceId', 'poolId', 'rootId', 'from', 'to') && sameId(p.occurrenceId, expected.occurrenceId) &&
    sameId(p.poolId, expected.poolId) && sameId(p.rootId, expected.rootId) &&
    amount(p.from) === amount(expected.from) && amount(p.to) === amount(expected.to)
}
function covers(r: Range, p: KitPick) {
  return sameId(r.root.rootId, p.rootId) && sameId(r.poolId, p.poolId) && sameId(r.occurrenceId, p.occurrenceId) &&
    amount(r.from)! <= amount(p.from)! && amount(r.to)! >= amount(p.to)!
}

// 服务端按根排序，不能按下标配对，也不能按发生去重。每段只能使用一次。
function matchInputs(plan: KitPlan, picks: KitPick[], ranges: Range[], required: Map<string, bigint>) {
  if (!Array.isArray(plan.inputs) || plan.inputs.length !== picks.length || !disjoint(picks)) return false
  const left = [...picks]
  for (const line of plan.inputs) {
    if (!has(line, 'pick', 'root', 'quantity', 'place') || !has(line.root, 'rootId')) return false
    const index = left.findIndex(p => matchesPick(line.pick, p))
    if (index < 0) return false
    const pick = left.splice(index, 1)[0]!
    const range = ranges.find(r => covers(r, pick))
    const occurrence = stockCutId(pick.occurrenceId)!
    const remaining = required.get(occurrence)
    const n = amount(pick.to)! - amount(pick.from)!
    if (!range || !sameId(line.root.rootId, pick.rootId) || !sameWire(line.root, range.root) || !samePlace(line.place, range.place) ||
      amount(line.quantity) !== n || remaining === undefined || n > remaining) return false
    required.set(occurrence, remaining - n)
  }
  return [...required.values()].every(value => value === 0n)
}

export function matchesPreview(plan: KitPlan, command: KitCommand, stock: KitStock, recipe: Recipe, options: KitOptions, source?: AssemblySource) {
  if (!validCommand(command) || !command.order || !has(plan, 'instruction', 'kitBaseQuantity', 'recipeBasisQuantity',
    'conversion', 'cutActor', 'cut', 'inputs', 'outputs', 'dispatch', 'capacity', 'useGate') ||
    !validRef(plan.instruction, instructionOwner) || !sameId(plan.instruction.id, command.objectId) ||
    plan.instruction.version !== (command.expected ? String(BigInt(command.expected.version) + 1n) : '1') ||
    plan.dispatch !== 'NEVER_SENT' || plan.capacity !== 'NOT_RESERVED' || plan.useGate !== 'RECHECK_AT_EXECUTION') return false
  const order = command.order
  const poolIds = [...new Set(order.picks.map(p => stockCutId(p.poolId)!))]
  const selection = { orderId: command.objectId, definition: order.definition, direction: order.direction, predecessor: order.predecessor, poolIds }
  // 先按原单、发生和库存池重核每段，再由 matchInputs 将每条预览投入与该段整根配对。
  if (!validStock(stock, selection, recipe, options, source) || !sameId(plan.cutActor, stock.actorId) ||
    !validCut(plan.cut, selection, recipe) || !sameWire(cutContent(plan.cut), cutContent(stock.manifest)) ||
    plan.cut.contentDigest !== order.stockDigest || stock.manifest.contentDigest !== order.stockDigest) return false
  const unit = options.units.find(u => sameRef(u.reference, order.unit, unitOwner))
  const dest = options.locations.find(p => sameId(p.id, order.destinationId))
  if (!unit || !sameUnit(plan.conversion, unit) || !dest || !sameId(dest.siteId, recipe.site.id)) return false

  const output = recipe.output
  if (!has(output, 'quantity', 'unit') || !has(output.item, 'base')) return false
  const kit = inBase(order.quantity, unit, output.item.base)
  const basis = inBase(output.quantity, output.unit, output.item.base)
  if (!kit || kit % 100000000n || !basis || amount(plan.kitBaseQuantity) !== kit || amount(plan.recipeBasisQuantity) !== basis) return false
  const amounts = new Map([[stockCutId(output.occurrenceId)!, kit]])
  for (const line of recipe.inputs) {
    if (!has(line, 'item', 'quantity', 'unit') || !has(line.item, 'base')) return false
    const perBasis = inBase(line.quantity, line.unit, line.item.base)
    if (!perBasis || kit * perBasis % basis !== 0n) return false
    amounts.set(stockCutId(line.occurrenceId)!, kit * perBasis / basis)
  }
  const assemble = order.direction === 'ASSEMBLE'
  const required = new Map((assemble ? recipe.inputs : [output]).map(line => {
    const occurrence = stockCutId(line.occurrenceId)!
    return [occurrence, amounts.get(occurrence)!]
  }))
  if (!matchInputs(plan, order.picks, stock.ranges, required)) return false
  const expected = assemble ? [output] : recipe.inputs
  return Array.isArray(plan.outputs) && plan.outputs.length === expected.length && plan.outputs.every(line => {
    if (!has(line, 'occurrenceId', 'item', 'baseQuantity', 'place', 'lot') || !planLot(line.lot)) return false
    const source = expected.find(x => sameId(x.occurrenceId, line.occurrenceId))
    return source && validItem(line.item) && sameWire(line.item, source.item) && samePlace(line.place, dest) &&
      amount(line.baseQuantity) === amounts.get(stockCutId(source.occurrenceId)!)
  }) && uniqueIds(plan.outputs.map(line => line.occurrenceId))
}
