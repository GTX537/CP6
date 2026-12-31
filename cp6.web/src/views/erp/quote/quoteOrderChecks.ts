import type { SalesDraftDate, SalesDraftEvidence, SalesDraftView } from '@/api/erp/salesOrderDraft'
import type { QuoteReceipt, Reference, Sources } from './formalQuoteContract'
import { id, same } from './formalQuoteChecks'
import { validEvidence, type Acceptance, type EvidenceRead } from './quoteAcceptance'

type Unit = Sources['lines'][number]['unit']
type Fact = Acceptance['fact']
type HistoryFact = Omit<Fact, 'status'> & { status: 'PROVEN' | 'UNPROVEN' }
export type IntentLine = { lineId: string; unit: string; requestedQuantity: string }
export type OrderIntent = {
  quoteId: string; versionNo: number; orderIntentId: string; revision: number
  state: 'PREPARED' | 'COMMITTED' | 'CANCELLED'; eTag: string; clientIntentRef: string; lines: IntentLine[]
  released?: boolean | null
}
export type AllocatedLine = {
  lineId: string; requestedQuantity: string; unitPrice: string; net: string; tax: string; gross: string
  roundingAdjustment: string; ranges: { from: string; to: string; net: string; tax: string }[]
}
export type OrderPreview = {
  planId: string; salesOrganization: string; currency: string; allocationSetRevision: number; lines: AllocatedLine[]
  requiresRevalidation: true; controlTag: string; validUntil: string; factDigest: string
}
export type QuoteSalesLine = { orderLineId: string; allocation: AllocatedLine; unit: Unit }
export type QuoteOrder = {
  orderId: string; number: string; salesCommandId: string; receiptId: string; planId: string; allocationId: string
  allocationSetRevision: number; allocationDigest: string; useId: string; useReceiptHash: string; sourceDigest: string
  factSnapshotDigest: string
  source: {
    quoteId: string; versionNo: number; sealDigest: string; orderIntentId: string; salesOrganization: string
    sourceHandoff?: string | null; customer: Reference; currency: string; currencyPolicy: Reference; taxPolicy: Reference
    mapping?: { accountId: string; revision: string; semanticHash: string; renewalId?: string | null } | null
    engineeringBasisDigest: string; lines: QuoteSalesLine[]
    acceptanceFact: { decisionId: string; decisionDigest: string; current: Fact; predecessors: HistoryFact[]
      effectiveEvidence: EvidenceRead['evidence'] }
  }
}
export type OrderAction = 'PREPARE_INTENT' | 'CANCEL_INTENT' | 'ORDER_SOURCE_PREVIEW' | 'ORDER_SOURCE_REQUEST'
export type OrderReply = {
  commandKey: string; action: OrderAction; intent: OrderIntent; preview?: OrderPreview | null; order?: QuoteOrder | null
}
export type OrderBody = { clientIntentRef: string; lines: IntentLine[] } | { reason: string }
  | { orderIntentId: string; salesOrganization: string; mappingRenewalId?: string | null; expectedPlanId?: string | null }
  | { orderIntentId: string; planId: string }
export interface OrderCommand {
  identityStamp: string; root: string; version: number; action: OrderAction; key: string; sent: true
  status: 'UNKNOWN' | 'RETRY'; controlTag: string; intentTag?: string; body: OrderBody; intent?: OrderIntent
  preview?: OrderPreview; fact?: Fact; seal: string; renewal?: string
}

export const eqId = (a: unknown, b: unknown) => !!id(a) && id(a) === id(b)
export const present = (v: unknown, ...keys: string[]) => !!v && typeof v === 'object' && keys.every(k => {
  const x = Object.hasOwn(v, k) ? Reflect.get(v, k) : null
  return x != null && (typeof x !== 'string' || !!x.trim()) && (typeof x !== 'number' || Number.isFinite(x))
})
export const text = (v: unknown, limit = 128): v is string => typeof v === 'string' && v.length > 0 &&
  v.length <= limit && v === v.trim() && !/[\u0000-\u001f\u007f-\u009f]/.test(v)
export const hash = (v: unknown) => typeof v === 'string' && /^[a-f0-9]{64}$/.test(v)
export const instant = (v: unknown): v is string => text(v) && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d{1,7})?(Z|\+00:00)$/.test(v) &&
  Number.isFinite(Date.parse(v)) && new Date(v).toISOString().slice(0, 10) === v.slice(0, 10)
const positive = (v: number) => Number.isSafeInteger(v) && v > 0
const decimal = (v: unknown): v is string => typeof v === 'string' && /^(0|[1-9]\d{0,17})(\.\d{0,5}[1-9])?$/.test(v)
export const quantity = (v: unknown) => decimal(v) && v !== '0'
const signed = (v: unknown) => decimal(v) || typeof v === 'string' && v.startsWith('-') && quantity(v.slice(1))
const list = <T>(v: T[]) => Array.isArray(v) && v.length > 0 && v.length <= 200
function unique<T>(v: T[], select: (x: T) => string) {
  return list(v) && new Set(v.map(x => id(select(x)))).size === v.length
}
function reference(r: Reference, owner: string, purpose = 'QUOTE_READ') {
  return present(r, 'id', 'owner', 'purpose', 'version', 'digest') && r.owner === owner && r.purpose === purpose &&
    !!id(r.id) && text(r.version) && hash(r.digest)
}
function unit(u: Unit) {
  return present(u, 'reference', 'unitKey', 'dimension', 'quantityScale') && reference(u.reference, 'Main.UOM') &&
    text(u.unitKey) && text(u.dimension) && Number.isInteger(u.quantityScale) && u.quantityScale >= 0 && u.quantityScale <= 6
}
function validLines(lines: IntentLine[]) {
  return list(lines) && lines.every(l => present(l, 'lineId', 'unit', 'requestedQuantity') && !!id(l.lineId) &&
    text(l.unit) && quantity(l.requestedQuantity)) && unique(lines, l => l.lineId)
}
function sameLines(a: IntentLine[], b: IntentLine[]) {
  if (!validLines(a) || !validLines(b) || a.length !== b.length) return false
  const rows = new Map(a.map(l => [id(l.lineId), l]))
  return b.every(l => same(l, rows.get(id(l.lineId))))
}
export function validOrderIntent(i: OrderIntent) {
  return present(i, 'quoteId', 'versionNo', 'orderIntentId', 'revision', 'state', 'eTag', 'clientIntentRef', 'lines') &&
    !!id(i.quoteId) && positive(i.versionNo) && !!id(i.orderIntentId) && text(i.clientIntentRef) && validLines(i.lines) &&
    (i.state === 'PREPARED' ? i.revision === 1 : ['CANCELLED', 'COMMITTED'].includes(i.state) && i.revision === 2) &&
    i.eTag === '"QTN-INTENT:' + id(i.orderIntentId) + ':' + i.revision + '"' &&
    (i.released == null || i.state === 'COMMITTED' && typeof i.released === 'boolean')
}
export function sameIntent(a: OrderIntent, b: OrderIntent) {
  return validOrderIntent(a) && validOrderIntent(b) && eqId(a.quoteId, b.quoteId) && a.versionNo === b.versionNo &&
    eqId(a.orderIntentId, b.orderIntentId) && a.clientIntentRef === b.clientIntentRef && sameLines(a.lines, b.lines)
}
function allocation(a: AllocatedLine) {
  if (!present(a, 'lineId', 'requestedQuantity', 'unitPrice', 'net', 'tax', 'gross', 'roundingAdjustment', 'ranges') ||
    !id(a.lineId) || !quantity(a.requestedQuantity) || ![a.unitPrice, a.net, a.tax, a.gross].every(decimal) ||
    !signed(a.roundingAdjustment) || !list(a.ranges)) return false
  // 只检查区间次序和边界格式，价税、尾差与可用量一律采信服务端计算。
  const coordinate = (s: string) => s.split('.')[0]!.padStart(18, '0') + (s.split('.')[1] ?? '').padEnd(6, '0')
  let end = ''
  return a.ranges.every(r => {
    if (!present(r, 'from', 'to', 'net', 'tax') || ![r.from, r.to, r.net, r.tax].every(decimal) ||
        coordinate(r.from) < end || coordinate(r.from) >= coordinate(r.to)) return false
    end = coordinate(r.to)
    return true
  })
}
function fact(v: HistoryFact) {
  return present(v, 'decisionId', 'revision', 'status', 'evidence', 'digest') && !!id(v.decisionId) && positive(v.revision) &&
    (v.status === 'PROVEN' || v.status === 'UNPROVEN' && v.revision > 1) && hash(v.digest) &&
    reference(v.evidence, 'CustomerEvidenceOwner', 'ACCEPT')
}
function control(c: OrderCommand) {
  if (!text(c.controlTag)) return false
  const prefix = '"QTN-CONTROL:' + id(c.root) + ':' + c.version + ':'
  const suffix = c.controlTag.slice(prefix.length, -1)
  return c.controlTag.startsWith(prefix) && c.controlTag.endsWith('"') &&
    /^[1-9]\d*$/.test(suffix) && positive(Number(suffix))
}
function validPreview(p: OrderPreview, c: OrderCommand, head?: QuoteReceipt) {
  if (!present(p, 'planId', 'salesOrganization', 'currency', 'allocationSetRevision', 'lines', 'controlTag',
    'validUntil', 'factDigest', 'requiresRevalidation') || !id(p.planId) || !text(p.salesOrganization, 10) ||
    !text(p.currency, 3) || !/^[A-Z]{3}$/.test(p.currency) || !positive(p.allocationSetRevision) || !instant(p.validUntil) ||
    p.requiresRevalidation !== true || !hash(p.factDigest) || p.factDigest !== c.fact?.digest ||
    p.controlTag !== c.controlTag || !list(p.lines) || !p.lines.every(allocation) || !unique(p.lines, l => l.lineId) ||
    !c.intent || p.lines.length !== c.intent.lines.length || head && head.body.currency !== p.currency) return false
  const rows = new Map(c.intent.lines.map(l => [id(l.lineId), l]))
  const sealed = new Map(head?.body.lines.map(l => [id(l.lineId), l]))
  return p.lines.every(l => {
    const row = rows.get(id(l.lineId)), basis = sealed.get(id(l.lineId))
    return !!row && row.requestedQuantity === l.requestedQuantity &&
      (!head || !!basis && basis.unit === row.unit && basis.unitPrice === l.unitPrice)
  })
}
export function validOrderCommand(c: OrderCommand, head?: QuoteReceipt) {
  if (!present(c, 'identityStamp', 'root', 'version', 'action', 'key', 'body', 'sent', 'status', 'controlTag', 'seal') ||
    !text(c.identityStamp, 512) || !id(c.root) || !id(c.key) || !positive(c.version) || !control(c) ||
    !hash(c.seal) || c.sent !== true || !['UNKNOWN', 'RETRY'].includes(c.status) || typeof c.body !== 'object' ||
    head && (!eqId(c.root, head.quoteId) || c.version !== head.versionNo || c.seal !== head.versionDigest)) return false
  const b = c.body
  if (c.action === 'PREPARE_INTENT') {
    if (!('lines' in b) || !present(b, 'clientIntentRef', 'lines') || !text(b.clientIntentRef) ||
        !validLines(b.lines) || c.intent || c.intentTag || Object.keys(b).length !== 2) return false
    const units = new Map(head?.body.lines.map(line => [id(line.lineId), line.unit]))
    return b.lines.every(line => Object.keys(line).length === 3 && (!head || units.get(id(line.lineId)) === line.unit))
  }
  const i = c.intent
  if (!i || !validOrderIntent(i) || i.state !== 'PREPARED' || !eqId(i.quoteId, c.root) || i.versionNo !== c.version) return false
  if (c.action === 'CANCEL_INTENT') return 'reason' in b && present(b, 'reason') && text(b.reason, 1000) &&
    c.intentTag === i.eTag && Object.keys(b).length === 1
  if (!('orderIntentId' in b) || !present(b, 'orderIntentId') || !eqId(b.orderIntentId, i.orderIntentId) ||
      !c.fact || !fact(c.fact) || c.fact.status !== 'PROVEN') return false
  if (c.action === 'ORDER_SOURCE_PREVIEW') return 'salesOrganization' in b && present(b, 'salesOrganization') &&
    Object.keys(b).every(k => ['orderIntentId', 'salesOrganization', 'expectedPlanId', 'mappingRenewalId'].includes(k)) &&
    text(b.salesOrganization, 10) && !c.intentTag && (b.mappingRenewalId == null || !!id(b.mappingRenewalId)) &&
    (b.expectedPlanId == null || !!id(b.expectedPlanId))
  return c.action === 'ORDER_SOURCE_REQUEST' && 'planId' in b && present(b, 'planId') && Object.keys(b).length === 2 &&
    c.intentTag === i.eTag && !!c.preview && validPreview(c.preview, c, head) && eqId(b.planId, c.preview.planId) &&
    (!c.renewal || !!id(c.renewal))
}

function saleLine(line: QuoteSalesLine) {
  return present(line, 'orderLineId', 'allocation', 'unit') && !!id(line.orderLineId) && allocation(line.allocation) && unit(line.unit)
}
export function validOrder(o: QuoteOrder, head?: QuoteReceipt) {
  if (!present(o, 'orderId', 'number', 'salesCommandId', 'receiptId', 'planId', 'allocationId', 'allocationSetRevision',
    'allocationDigest', 'useId', 'useReceiptHash', 'sourceDigest', 'factSnapshotDigest', 'source') ||
    ![o.orderId, o.salesCommandId, o.receiptId, o.planId, o.allocationId, o.useId].every(id) ||
    ![o.allocationDigest, o.useReceiptHash, o.sourceDigest, o.factSnapshotDigest].every(hash) ||
    !text(o.number) || !positive(o.allocationSetRevision)) return false
  const s = o.source
  if (!present(s, 'quoteId', 'versionNo', 'sealDigest', 'orderIntentId', 'salesOrganization', 'customer', 'currency',
    'currencyPolicy', 'taxPolicy', 'engineeringBasisDigest', 'acceptanceFact', 'lines') || !id(s.quoteId) ||
    !positive(s.versionNo) || !hash(s.sealDigest) || !id(s.orderIntentId) || !text(s.salesOrganization, 10) ||
    !text(s.currency, 3) || !hash(s.engineeringBasisDigest) || !reference(s.customer, 'Main.BP') ||
    !reference(s.currencyPolicy, 'Main.Currency') || !reference(s.taxPolicy, 'Main.Tax') ||
    !list(s.lines) || !s.lines.every(saleLine) || !unique(s.lines, l => l.orderLineId) || !unique(s.lines, l => l.allocation.lineId)) return false
  const m = s.mapping
  if (s.sourceHandoff != null && !text(s.sourceHandoff, 512) || m != null &&
      (!present(m, 'accountId', 'revision', 'semanticHash') || !id(m.accountId) || !text(m.revision) ||
      !hash(m.semanticHash) || m.renewalId != null && !id(m.renewalId))) return false
  const f = s.acceptanceFact
  if (!present(f, 'decisionId', 'decisionDigest', 'current', 'predecessors', 'effectiveEvidence') || !hash(f.decisionDigest) ||
    !fact(f.current) || f.current.status !== 'PROVEN' || !eqId(f.decisionId, f.current.decisionId) ||
    !Array.isArray(f.predecessors) || f.predecessors.length !== f.current.revision - 1 ||
    !f.predecessors.every((v, i) => fact(v) && eqId(v.decisionId, f.decisionId) && v.revision === i + 1) ||
    !validEvidence(f.effectiveEvidence, s.quoteId, s.versionNo) || !same(f.effectiveEvidence.reference, f.current.evidence) ||
    !eqId(f.effectiveEvidence.basis.customer, s.customer.id) || f.effectiveEvidence.basis.document.currency !== s.currency) return false
  if (!head) return true
  const units = new Map(head.sources?.lines.map(l => [id(l.lineId), l.unit]))
  return eqId(s.quoteId, head.quoteId) && s.versionNo === head.versionNo && head.versionDigest === s.sealDigest &&
    s.currency === head.body.currency && same(s.customer, head.sources?.customer) &&
    same(s.currencyPolicy, head.sources?.currency) && same(s.taxPolicy, head.sources?.tax) &&
    f.effectiveEvidence.basis.legal === head.body.legalEntityKey && f.effectiveEvidence.basis.document.offerKey === head.body.offerKey &&
    f.effectiveEvidence.basis.document.net === head.totals?.net && s.lines.every(l => same(l.unit, units.get(id(l.allocation.lineId))))
}
export function matchesOrder(c: OrderCommand, r: OrderReply, head?: QuoteReceipt) {
  if (!validOrderCommand(c, head) || !present(r, 'commandKey', 'action', 'intent') ||
    !eqId(c.key, r.commandKey) || r.action !== c.action || !validOrderIntent(r.intent) ||
    !eqId(c.root, r.intent.quoteId) || c.version !== r.intent.versionNo || r.intent.released != null) return false
  const b = c.body
  if ('lines' in b) return !r.order && !r.preview && r.intent.clientIntentRef === b.clientIntentRef && sameLines(b.lines, r.intent.lines)
  if (!c.intent || !sameIntent(c.intent, r.intent)) return false
  if ('reason' in b) return !r.order && !r.preview && r.intent.state === 'CANCELLED'
  if ('salesOrganization' in b) return !r.order && !!r.preview && r.intent.state === 'PREPARED' &&
    validPreview(r.preview, c, head) && r.preview.salesOrganization === b.salesOrganization
  const o = r.order, p = c.preview
  if (!p || !o || !validOrder(o, head) || r.preview || r.intent.state !== 'COMMITTED') return false
  const s = o.source
  return eqId(o.planId, p.planId) && o.allocationSetRevision === p.allocationSetRevision + 1 &&
    eqId(s.orderIntentId, r.intent.orderIntentId) && eqId(s.quoteId, c.root) && s.versionNo === c.version &&
    s.sealDigest === c.seal && s.salesOrganization === p.salesOrganization && s.currency === p.currency &&
    (!c.renewal || eqId(c.renewal, s.mapping?.renewalId)) && same(s.acceptanceFact.current, c.fact) &&
    same(s.lines.map(l => l.allocation), p.lines)
}

export function evidence(r: SalesDraftEvidence, owner: string, contract = owner) {
  return present(r, 'owner', 'contractId', 'contractVersion', 'evidenceId', 'evidenceVersion', 'contentDigest') &&
    r.owner === owner && r.contractId === contract && r.contractVersion === '1' && !!id(r.evidenceId) &&
    text(r.evidenceVersion) && hash(r.contentDigest)
}
function quoteRef(r: SalesDraftEvidence, ref: Reference) {
  return evidence(r, ref.owner, 'QTN/1') && eqId(r.evidenceId, ref.id) &&
    r.evidenceVersion === ref.version && r.contentDigest === ref.digest
}
function sameEvidence(a: SalesDraftEvidence | null, b: SalesDraftEvidence) {
  return !!a && evidence(a, b.owner, b.contractId) && a.contractVersion === b.contractVersion &&
    eqId(a.evidenceId, b.evidenceId) && a.evidenceVersion === b.evidenceVersion && a.contentDigest === b.contentDigest
}
function date(d: SalesDraftDate | null) {
  return d == null || present(d, 'kind', 'node', 'timeZone', 'calendar') && text(d.node) && text(d.timeZone) &&
    evidence(d.calendar, 'Main.File.Content.v1') && (d.kind === 'DATE' && !!d.date && /^\d{4}-\d\d-\d\d$/.test(d.date) &&
    d.instantUtc == null || d.kind === 'INSTANT' && instant(d.instantUtc) && d.date == null)
}
export function validQuoteDraft(v: SalesDraftView | unknown, order?: QuoteOrder) {
  const d = v as SalesDraftView
  if (!present(d, 'orderId', 'orderNumber', 'lifecycle', 'etag', 'editingVersion', 'draft', 'salesOrganization',
      'sourceKind', 'missingConditions', 'asOf', 'quoteLines') || !id(d.orderId) || !text(d.orderNumber) ||
      !text(d.salesOrganization, 10) || d.sourceKind !== 'QTN' || d.lifecycle !== 'DRAFT' || !instant(d.asOf) ||
      d.effective != null || d.effectiveVersion != null || !d.draft || !d.quoteLines || !list(d.quoteLines) ||
      !d.quoteLines.every(saleLine) || !unique(d.quoteLines, l => l.orderLineId) || !unique(d.quoteLines, l => l.allocation.lineId) ||
      !Array.isArray(d.missingConditions) || !d.missingConditions.every(x => present(x, 'conditionId', 'ownerContract',
        'requiredness', 'evidenceState', 'requiredBefore', 'blockedActions') && Array.isArray(x.blockedActions))) return false
  if (order && (!validOrder(order) || !eqId(d.orderId, order.orderId) || d.orderNumber !== order.number ||
      d.salesOrganization !== order.source.salesOrganization || !same(d.quoteLines, order.source.lines))) return false
  const body = d.draft, lines = new Map(d.quoteLines.map(l => [id(l.orderLineId), l]))
  if (!present(body, 'editingVersion', 'soldTo', 'currency', 'lines', 'schedules') ||
      body.editingVersion !== d.editingVersion || !body.soldTo || !body.currency ||
      !evidence(body.soldTo, 'Main.BP', 'QTN/1') || !evidence(body.currency, 'Main.Currency', 'QTN/1') ||
      order && (!quoteRef(body.soldTo, order.source.customer) || !quoteRef(body.currency, order.source.currencyPolicy)) ||
      body.shipTo != null && !evidence(body.shipTo, 'Main.File.Content.v1') ||
      !list(body.lines) || body.lines.length !== lines.size || !Array.isArray(body.schedules) || body.schedules.length > 200) return false
  const seen = new Set<string>()
  for (const line of body.lines) {
    if (!present(line, 'orderLineId', 'displaySequence', 'lineKind', 'item', 'sourceLine', 'quantity', 'priceTerms')) return false
    const key = id(line.orderLineId), row = lines.get(key), price = line.priceTerms, q = line.quantity
    if (!key || !row || seen.has(key) || !positive(line.displaySequence) || line.lineKind !== 'GOODS' ||
        !line.sourceLine || !evidence(line.sourceLine, 'Main.QTN', 'QTN-LINE/1') ||
        !eqId(line.sourceLine.evidenceId, row.allocation.lineId) ||
        order && line.sourceLine.evidenceVersion !== String(order.source.versionNo) ||
        !line.item || !evidence(line.item, 'Main.Erp.ProductIdentity.v1', 'QTN/1') ||
        !q || !present(q, 'value', 'uom') || q.value !== row.allocation.requestedQuantity || !quoteRef(q.uom, row.unit.reference) ||
        !price || !present(price, 'unitPrice', 'priceUom', 'priceBasisQty', 'currency', 'taxTreatment', 'discounts', 'roundingPolicy') ||
        price.unitPrice !== row.allocation.unitPrice || price.priceBasisQty !== '1' || !sameEvidence(price.priceUom, q.uom) ||
        !sameEvidence(price.currency, body.currency) || !sameEvidence(price.roundingPolicy, body.currency) || !price.taxTreatment ||
        !evidence(price.taxTreatment, 'Main.Tax', 'QTN/1') || order && !quoteRef(price.taxTreatment, order.source.taxPolicy) ||
        !Array.isArray(price.discounts) || price.discounts.length) return false
    seen.add(key)
  }
  const schedules = new Set<string>()
  return body.schedules.every(s => {
    if (!present(s, 'scheduleId', 'orderLineId', 'quantity') || !id(s.scheduleId) || !lines.has(id(s.orderLineId)) ||
        !present(s.quantity, 'value', 'uom') || !text(s.quantity.value, 25) ||
        !/^(0|[1-9]\d{0,17})(\.\d{1,6})?$/.test(s.quantity.value) || !/[1-9]/.test(s.quantity.value) ||
        !evidence(s.quantity.uom, 'Main.Erp.UomProfile.v1') ||
        !date(s.requiredDate) || !date(s.promisedDate) || schedules.has(id(s.scheduleId)!)) return false
    schedules.add(id(s.scheduleId)!)
    return true
  })
}
