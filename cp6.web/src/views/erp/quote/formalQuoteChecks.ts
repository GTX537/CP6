import type {
  Action, Amounts, Candidate, Candidates, Command, Estimate, Money, QuoteBasis, QuoteBody,
  QuoteReceipt, Reference, Selection, Sources, Summary,
} from './formalQuoteContract'

export const id = (value: unknown) => typeof value === 'string'
  && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
  && value !== '00000000-0000-0000-0000-000000000000' ? value.toLowerCase() : null
const sameId = (left: unknown, right: unknown) => !!id(left) && id(left) === id(right)
const text = (v: unknown): v is string => typeof v === 'string' && !!v.trim()
const digest = (v: unknown) => text(v) && /^[a-f0-9]{64}$/.test(v)
const has = (v: object, ...fields: string[]) => !!v && fields.every(k => Object.hasOwn(v, k) && Reflect.get(v, k) != null)
const required = (v: object, ...fields: string[]) => has(v, ...fields) && fields.every(k => text(Reflect.get(v, k)))
const integer = (v: unknown, min = 1, max = Number.MAX_SAFE_INTEGER): v is number =>
  typeof v === 'number' && Number.isSafeInteger(v) && v >= min && v <= max
const date = (v: unknown) => text(v) && /^\d{4}-\d\d-\d\d$/.test(v) && Number.isFinite(Date.parse(v))
  && new Date(v).toISOString().slice(0, 10) === v
const instant = (v: unknown) => text(v) && date(v.slice(0, 10))
  && /T\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|[+-]\d\d:\d\d)$/.test(v) && Number.isFinite(Date.parse(v))
const utc = (v: string) => v.replace(/(?:Z|\+00:00)$/, '').replace(/(\.\d*?)0+$/, '$1').replace(/\.$/, '')
const modes = ['DEMO', 'REAL']
const decisions = ['APPROVED', 'REJECTED', 'WITHDRAWN']
const phases: Record<Action, string[]> = {
  CREATE: ['DRAFT'], COPY: ['DRAFT'], SAVE: ['DRAFT'], REVISE: ['DRAFT'], SUBMIT: ['REVIEW'],
  WITHDRAW: ['WITHDRAW_PENDING'], RECEIVE: ['DECIDED'], APPLY: decisions, SEAL: ['SEALED'],
}

// 必填值先分别验明。只有合同可空的字段允许缺省与 null 等价。
export function same(left: unknown, right: unknown, field = ''): boolean {
  if (left == null || right == null) return left == null && right == null
  if (typeof left === 'number') return Number.isFinite(left) && left === right
  if (typeof left === 'string' && typeof right === 'string') {
    if (field === 'offerKey') return left === right
    if (field !== 'conditionId' && /^(id|root|parent|copyFrom|copiedFrom|correctionKey)$|Id$/.test(field)) return sameId(left, right)
    if (field === 'validUntilUtc') return utc(left) === utc(right)
    return left.normalize() === right.normalize()
  }
  if (Array.isArray(left) || Array.isArray(right))
    return Array.isArray(left) && Array.isArray(right) && left.length === right.length && left.every((x, i) => same(x, right[i]))
  if (typeof left !== 'object' || typeof right !== 'object') return left === right
  return [...new Set([...Object.keys(left), ...Object.keys(right)])].every(k =>
    same(Object.hasOwn(left, k) ? Reflect.get(left, k) : null, Object.hasOwn(right, k) ? Reflect.get(right, k) : null, k))
}

function reference(v: unknown, owner: string, purpose = 'QUOTE_READ') {
  if (!v || typeof v !== 'object' || !required(v, 'owner', 'id', 'version', 'digest')) return false
  const ref = v as Reference
  return ref.owner === owner && !!id(ref.id) && digest(ref.digest)
    && (!purpose || required(ref, 'purpose') && ref.purpose === purpose)
}

// 金额和数量统一按百万分之一解析，限服务端规范精度。页面不反推单价、税额或舍入。
function decimal(v: unknown, digits = 6, width = 18): v is string {
  if (!text(v) || v.length > 25 || !/^(0|[1-9]\d*)(\.\d{0,5}[1-9])?$/.test(v)) return false
  const [whole, fraction = ''] = v.split('.')
  return whole!.length <= width && fraction.length <= digits
}
function units(v: string) {
  const [whole, fraction = ''] = v.split('.')
  return BigInt(whole + fraction.padEnd(6, '0'))
}
function money(v: Partial<Money> | Summary, digits: number): v is Money {
  return has(v, 'net', 'tax', 'gross') && decimal(v.net, digits, 15) && decimal(v.tax, digits, 15)
    && decimal(v.gross, digits, 15) && units(v.net) + units(v.tax) === units(v.gross)
}
function validTotals(totals: Amounts, body: QuoteBody, sources: Sources) {
  if (!money(totals, sources.minorDigits) || !has(totals, 'lines') || !Array.isArray(totals.lines)
    || totals.lines.length !== body.lines.length) return false
  const remaining = new Set(body.lines.map(line => id(line.lineId)))
  let net = 0n, tax = 0n, gross = 0n
  for (const row of totals.lines) {
    if (!required(row, 'lineId') || !remaining.delete(id(row.lineId)) || !money(row, sources.minorDigits)) return false
    net += units(row.net)
    tax += units(row.tax)
    gross += units(row.gross)
  }
  return remaining.size === 0 && net === units(totals.net) && tax === units(totals.tax)
    && gross === units(totals.gross) && (sources.taxKind !== 'EXEMPT' || tax === 0n)
}
export function validSummary(v: Summary, root: string, head?: QuoteReceipt) {
  if (!required(v, 'quoteId', 'title', 'phase', 'evidenceMode') || !sameId(v.quoteId, root)
    || !has(v, 'revision', 'versionNo', 'redactedFields') || !integer(v.revision) || !integer(v.versionNo, 0)
    || !Object.values(phases).flat().includes(v.phase) || !modes.includes(v.evidenceMode)
    || !Array.isArray(v.redactedFields) || !v.redactedFields.every(x => ['unitPrice', 'net', 'tax', 'gross'].includes(x))
    || v.currency != null && !text(v.currency) || v.phase === 'SEALED' && !v.versionNo) return false
  if (head && sameId(head.quoteId, root) && head.revision === v.revision) {
    if (v.evidenceMode !== head.evidenceMode || v.versionNo !== head.versionNo || v.phase !== head.phase
      || v.title !== head.body.title || !same(v.currency, head.body.currency)) return false
    if (!v.redactedFields.length && head.totals && (v.net !== head.totals.net
      || v.tax !== head.totals.tax || v.gross !== head.totals.gross)) return false
  }
  if (v.redactedFields.length) return true
  return v.phase === 'SEALED' ? required(v, 'currency') && money(v, 4) : v.net == null && v.tax == null && v.gross == null
}

function validEstimate(e: Estimate) {
  return has(e, 'version', 'controlRevision', 'slot', 'acceptedAssumptions', 'disclosureDigest', 'sourceSetDigest')
    && has(e.version, 'estimateId', 'versionNo', 'digest') && !!id(e.version.estimateId)
    && integer(e.version.versionNo) && digest(e.version.digest) && integer(e.controlRevision) && integer(e.slot, 1, 8)
    && digest(e.disclosureDigest) && digest(e.sourceSetDigest) && Array.isArray(e.acceptedAssumptions)
    && e.acceptedAssumptions.every(a => has(a, 'bindingId', 'digest') && !!id(a.bindingId) && digest(a.digest))
}
const notes = (v: unknown, count: number) => Array.isArray(v) && v.length === count
  && v.every(item => item == null || typeof item === 'string')
function optional(v: object, fields: string[], check: (value: unknown) => boolean) {
  return fields.every(field => {
    const value = Reflect.get(v, field)
    return value == null || check(value)
  })
}
const stringValue = (value: unknown) => typeof value === 'string'
export function validBody(body: QuoteBody) {
  if (!required(body, 'title', 'legalEntityKey', 'baseCd', 'staffCd', 'offerKey', 'manualOriginReason', 'mode')
    || !['STANDARD_FORMAL', 'CONDITIONAL_FORMAL'].includes(body.mode) || !has(body, 'terms', 'lines')
    || !Array.isArray(body.lines) || body.lines.length > 200 || !has(body.terms, 'qtnNotes', 'calcNotes', 'memo', 'printTotal')
    || !notes(body.terms.qtnNotes, 15) || !notes(body.terms.calcNotes, 8) || !notes(body.terms.memo, 3)
    || !optional(body.terms, ['projectNoParent', 'projectNoChild', 'projectNoMaterial', 'contactPerson', 'deliveryLocation',
      'deliveryDeadline', 'freight', 'paymentCondition', 'orderType', 'dimensionPrint'], stringValue)
    || typeof body.terms.printTotal !== 'boolean' || body.requiredDate != null && !date(body.requiredDate)
    || body.validUntilUtc != null && (!instant(body.validUntilUtc) || !/(Z|\+00:00)$/.test(body.validUntilUtc))
    || body.currency != null && !text(body.currency) || body.customer != null && !reference(body.customer, 'Main.BP')) return false
  const ids = new Set<string>()
  const sequences = new Set<number>()
  for (const line of body.lines) {
    if (!required(line, 'lineId', 'itemName1') || !has(line, 'displaySequence', 'printTotal')) return false
    const key = id(line.lineId)
    if (!key || ids.has(key) || !integer(line.displaySequence, 1, 200) || sequences.has(line.displaySequence)
      || !optional(line, ['itemName2', 'lineTerms', 'priceReason', 'zeroPriceReason'], stringValue)
      || !optional(line, ['productType', 'unit'], text)
      || typeof line.printTotal !== 'boolean' || line.quantity != null && (!decimal(line.quantity) || line.quantity === '0')
      || line.unitPrice != null && (!decimal(line.unitPrice) || line.unitPrice === '0' && !text(line.zeroPriceReason))
      || line.product != null && !reference(line.product, 'Main.Erp.ProductIdentity.v1', '')
      || line.priceRef != null && !reference(line.priceRef, 'Main.Price')
      || line.estimate != null && !validEstimate(line.estimate)
      || line.priceSource != null && !['OWNER_PRICE', 'MANUAL_PROPOSED', 'ESTIMATE_PROPOSED'].includes(line.priceSource)
      || line.priceSource === 'OWNER_PRICE' && (!line.priceRef || !line.product || line.unitPrice == null)) return false
    ids.add(key)
    sequences.add(line.displaySequence)
  }
  return body.engineeringLineId == null || ids.has(id(body.engineeringLineId) ?? '')
}

function validSources(s: Sources, body: QuoteBody) {
  if (!has(s, 'base', 'staff', 'customer', 'currency', 'priceDigits', 'minorDigits', 'tax', 'taxKind', 'taxRate',
    'policy', 'lines', 'validUntil') || !required(s, 'customerDisplay', 'customerKey', 'currencyCode')
    || !reference(s.customer, 'Main.BP') || !same(s.customer, body.customer)
    || !reference(s.currency, 'Main.Currency') || s.currencyCode !== body.currency || !instant(s.validUntil)
    || !reference(s.base, 'Main.Base') || !reference(s.staff, 'Main.Staff') || !reference(s.tax, 'Main.Tax')
    || !integer(s.priceDigits, 0, 6) || !integer(s.minorDigits, 0, 4) || !decimal(s.taxRate) || units(s.taxRate) > 100000000n
    || s.taxKind !== (s.taxRate === '0' ? 'EXEMPT' : 'ONE_RATE_EXCLUSIVE')
    || !has(s.policy, 'reference', 'minimumApprovers', 'allowManualPrice', 'allowNoEstimate', 'allowZeroPrice')
    || !reference(s.policy.reference, 'Main.ReviewPolicy') || !integer(s.policy.minimumApprovers)
    || ![s.policy.allowManualPrice, s.policy.allowNoEstimate, s.policy.allowZeroPrice].every(v => typeof v === 'boolean')
    || !Array.isArray(s.lines) || !body.lines.length || s.lines.length !== body.lines.length
    || !body.engineeringLineId || !body.requiredDate || !body.validUntilUtc) return false
  const fx = s.fx
  if (fx != null && (!required(fx, 'root', 'rate', 'baseCurrency', 'quoteCurrency', 'businessDate') || !id(fx.root)
    || !reference(fx.rateVersion, 'FIN-FX-01', 'RATE_VERSION') || fx.quoteCurrency !== body.currency
    || fx.baseCurrency === fx.quoteCurrency || !date(fx.businessDate) || !/^\d+(\.\d+)?$/.test(fx.rate) || !/[1-9]/.test(fx.rate))) return false
  const rows = new Map(s.lines.map(r => [id(r?.lineId), r]))
  return body.lines.every(line => {
    const row = rows.get(id(line.lineId))
    if (!row || !has(row, 'lineId', 'product', 'productType', 'unit') || !reference(row.product, 'Main.Erp.ProductIdentity.v1', '')
      || !same(row.product, line.product) || !text(row.productType) || row.productType !== line.productType
      || !required(row.unit, 'unitKey', 'dimension') || !has(row.unit, 'reference', 'quantityScale')
      || !reference(row.unit.reference, 'Main.UOM') || row.unit.unitKey !== line.unit || !integer(row.unit.quantityScale, 0, 6)
      || !decimal(line.quantity, row.unit.quantityScale) || !decimal(line.unitPrice, s.priceDigits)
      || !line.estimate && !s.policy.allowNoEstimate || line.unitPrice === '0' && !s.policy.allowZeroPrice) return false
    const price = row.price
    if (line.priceSource !== 'OWNER_PRICE') return price == null && line.priceRef == null
      && (line.priceSource === 'MANUAL_PROPOSED' && s.policy.allowManualPrice && text(line.priceReason)
        || line.priceSource === 'ESTIMATE_PROPOSED' && !!line.estimate)
    return !!price && has(price, 'reference', 'proof', 'product', 'bpId', 'unit', 'currency', 'unitPrice', 'minimumQuantity', 'validFrom')
      && reference(price.reference, 'Main.Price') && same(price.reference, line.priceRef)
      && reference(price.proof, 'Main.Price') && sameId(price.bpId, s.customer.id) && same(price.product, line.product)
      && price.unit === line.unit && price.currency === body.currency && price.unitPrice === line.unitPrice
      && decimal(price.minimumQuantity, row.unit.quantityScale) && units(price.minimumQuantity) <= units(line.quantity)
      && (price.maximumQuantity == null || decimal(price.maximumQuantity, row.unit.quantityScale)
        && units(price.maximumQuantity) >= units(line.quantity))
      && instant(price.validFrom) && (price.validUntil == null || instant(price.validUntil)
        && Date.parse(price.validUntil) >= Date.parse(price.validFrom))
  })
}

function replyFor(reply: Candidates | Selection, head: QuoteReceipt, body: QuoteBody) {
  return required(reply, 'quoteId', 'eTag') && sameId(reply.quoteId, head.quoteId) && reply.eTag === head.eTag
    && has(reply, 'request') && validBody(body) && validBody(reply.request) && same(reply.request, body)
}

// 商业候选只允许替换选源字段，保留原稿的行次、条款和工程引用。
function fixedBody(value: QuoteBody) {
  const { customer, currency, lines, ...body } = value
  return { ...body, lines: lines.map(({ product, productType, unit, unitPrice, priceSource, priceRef,
    estimate, priceReason, zeroPriceReason, ...line }) => line) }
}
function candidateFor(candidate: Candidate, body: QuoteBody) {
  return required(candidate, 'label') && has(candidate, 'body') && validBody(candidate.body)
    && same(fixedBody(candidate.body), fixedBody(body))
}
export function validCandidates(v: Candidates, head: QuoteReceipt, body: QuoteBody) {
  return replyFor(v, head, body) && has(v, 'items') && Array.isArray(v.items) && v.items.length <= 100
    && v.items.every(item => candidateFor(item, body))
}
export function validSelection(v: Selection, head: QuoteReceipt, body: QuoteBody) {
  if (!replyFor(v, head, body) || !required(v, 'context', 'expiresAt') || !instant(v.expiresAt)
    || Date.parse(v.expiresAt) <= Date.now() || !has(v, 'sources', 'totals', 'subject')
    || !validSources(v.sources, body) || !validTotals(v.totals, body, v.sources)) return false
  const saved = head.sources
  if (saved && sameId(saved.tax.id, v.sources.tax.id) && saved.tax.version === v.sources.tax.version
    && (!same(saved.tax, v.sources.tax) || saved.taxKind !== v.sources.taxKind || saved.taxRate !== v.sources.taxRate)) return false
  const s = v.subject
  const line = body.lines.find(item => sameId(item.lineId, body.engineeringLineId))
  return !!line && required(s, 'tenantId', 'environmentId', 'quoteId', 'lineId', 'customerKey', 'offerKey', 'legalEntityKey',
    'bodyDigest', 'unit', 'requiredDate', 'productType', 'mode') && has(s, 'quantity', 'product', 'hasEstimate')
    && !!id(s.tenantId) && !!id(s.environmentId) && sameId(s.quoteId, head.quoteId) && sameId(s.lineId, line.lineId)
    && digest(s.bodyDigest) && s.customerKey === v.sources.customerKey && s.offerKey === body.offerKey
    && s.legalEntityKey === body.legalEntityKey && s.unit === line.unit && Number.isFinite(s.quantity)
    && String(s.quantity) === line.quantity && s.requiredDate === body.requiredDate
    && same(s.product, line.product) && s.productType === line.productType && s.mode === body.mode
    && s.hasEstimate === body.lines.some(item => item.estimate != null)
}

function validDisclosures(v: QuoteReceipt) {
  const rows = new Map(v.body.lines.filter(line => line.estimate).map(line => [id(line.lineId), line.estimate!]))
  if (!has(v, 'disclosures') || !Array.isArray(v.disclosures) || rows.size !== v.disclosures.length) return false
  for (const row of v.disclosures) {
    if (!has(row, 'lineId', 'version', 'disclosure', 'evidence', 'relation', 'detail')) return false
    const key = id(row.lineId)
    const original = rows.get(key)
    const { disclosure, evidence, relation, detail } = row
    if (!original || !same(original.version, row.version) || !required(disclosure, 'digest')
      || disclosure.digest !== original.disclosureDigest || !required(evidence, 'owner', 'id', 'digest')
      || evidence.owner !== 'Main.EST' || !sameId(evidence.id, original.version.estimateId) || !digest(evidence.digest)
      || !reference(relation, 'Main.QTN', 'QTN_EST_RELATION') || !sameId(relation.id, v.quoteId)
      || !reference(detail, 'Main.QTN', 'QTN_EST_DETAIL') || !sameId(detail.id, row.lineId)
      || relation.version !== String(v.versionNo) || detail.version !== relation.version
      || !has(disclosure, 'declaredMaterialIdentityIds', 'excludedMaterialIds', 'manualUsageLineIds', 'unresolvedFields')
      || ![disclosure.declaredMaterialIdentityIds, disclosure.excludedMaterialIds, disclosure.manualUsageLineIds]
        .every(ids => Array.isArray(ids) && ids.every(id))
      || !Array.isArray(disclosure.unresolvedFields) || !disclosure.unresolvedFields.every(x =>
        required(x, 'path', 'reason') && (x.ownerToClarify == null || text(x.ownerToClarify)))) return false
    rows.delete(key)
  }
  return rows.size === 0
}

function validLegacyTypes(legacy: NonNullable<QuoteBasis['legacy']>) {
  const flags = (x: { estimateCheckFlg: number; masterConfirmFlg: number }) =>
    has(x, 'estimateCheckFlg', 'masterConfirmFlg') && Number.isSafeInteger(x.estimateCheckFlg)
      && Number.isSafeInteger(x.masterConfirmFlg) && optional(x, ['estimateCheckDate', 'masterConfirmDate'], stringValue)
  return flags(legacy) && optional(legacy, [
    'refQtnNo', 'customerName', 'projectNoParent', 'projectNoChild', 'projectNoMaterial', 'fscMgmtNo', 'fscChecklistDate',
    'contactPerson', 'deliveryLocation', 'deliveryDeadline', 'freight', 'paymentCondition', 'validityPeriod', 'currencyCd',
    'validUntilUtc', 'orderType', 'orderDeliveryDate', 'customerAcceptedAtUtc', 'customerAcceptanceReference',
    'customerAcceptedBy', 'dimensionPrint', 'qtnIssueDate', 'calcIssueDate', 'memo1', 'memo2', 'memo3',
    'rowVersion', 'createDate', 'modifyDate',
  ], stringValue) && optional(legacy, ['totalAmount'], Number.isFinite)
    && legacy.calcs.every(x => required(x, 'qtnCalcNo') && flags(x)
      && optional(x, ['qtnCalcDate', 'customerProductName1', 'customerProductName2', 'unit', 'qtnDiv'], stringValue)
      && optional(x, ['estimateQty', 'confirmedUnitPrice', 'amount'], Number.isFinite))
    && legacy.details.every(x => has(x, 'detailNo', 'printTotalFlg') && typeof x.printTotalFlg === 'boolean'
      && optional(x, ['itemName1', 'itemName2', 'unit', 'qtnCalcNo'], stringValue)
      && optional(x, ['quantity', 'unitPrice', 'amount'], Number.isFinite))
}

function validLineage(v: QuoteBasis) {
  if (v.copiedFrom != null || v.copiedVersion != null) {
    // 单读只有父版和实际业务要约号。旧 COPY 的派生号在匹配原命令时校验。
    const offer = v.body.offerKey
    if (!id(v.copiedFrom) || sameId(v.copiedFrom, v.quoteId) || !integer(v.copiedVersion) || v.legacy != null
      || offer.length > 128 || offer.trim() !== offer || /\p{Cc}/u.test(offer)) return false
  }
  const legacy = v.legacy, extra = v.legacyFields
  if (legacy == null || extra == null) return legacy == null && extra == null
  if (!required(legacy, 'qtnNo', 'baseCd', 'staffCd', 'customerCd') || !required(extra, 'qtnNo')
    || extra.qtnNo !== legacy.qtnNo || legacy.baseCd !== v.body.baseCd || !integer(extra.qtnNoMain, 0)
    || !integer(extra.qtnNoBranch, 0) || extra.acceptedContentSha256 != null && !digest(extra.acceptedContentSha256)
    || !notes(legacy.qtnNotes, 15) || !notes(legacy.calcNotes, 8) || typeof legacy.printTotalFlg !== 'boolean'
    || !Array.isArray(legacy.calcs) || !Array.isArray(legacy.details) || !Array.isArray(extra.calcs) || !Array.isArray(extra.details)
    || legacy.calcs.length !== extra.calcs.length || legacy.details.length !== extra.details.length
    || !validLegacyTypes(legacy)) return false
  const calcs = new Set(legacy.calcs.map(x => x?.qtnCalcNo))
  const details = new Map(legacy.details.map(x => [x?.detailNo, x]))
  return calcs.size === legacy.calcs.length && details.size === legacy.details.length
    && extra.calcs.every(x => required(x, 'qtnNo', 'qtnCalcNo') && x.qtnNo === legacy.qtnNo && calcs.delete(x.qtnCalcNo)
      && (x.fscManagementNo == null || typeof x.fscManagementNo === 'string'))
    && extra.details.every(x => {
      if (!required(x, 'qtnNo') || x.qtnNo !== legacy.qtnNo || !integer(x.detailNo, 0)) return false
      const line = details.get(x.detailNo)
      return !!line && details.delete(x.detailNo) && same(line.qtnCalcNo, x.qtnCalcNo)
    })
}

function validStage(v: QuoteBasis) {
  if (!required(v, 'quoteId', 'eTag', 'phase', 'evidenceMode') || !id(v.quoteId) || !modes.includes(v.evidenceMode)
    || !has(v, 'body', 'versionNo') || !integer(v.versionNo, 0) || !validBody(v.body) || !validLineage(v)
    || v.sources != null && !validSources(v.sources, v.body)) return false
  const undecided = v.decision == null && v.decisionId == null && v.applicationId == null
  if (v.phase === 'DRAFT') return v.submissionId == null && undecided
  if (!has(v, 'sources', 'submissionId') || !id(v.submissionId)) return false
  if (v.phase === 'REVIEW' || v.phase === 'WITHDRAW_PENDING') return undecided
  if (!required(v, 'decisionId', 'decision') || !id(v.decisionId) || !decisions.includes(v.decision!)) return false
  if (v.phase === 'DECIDED') return v.applicationId == null
  return required(v, 'applicationId') && !!id(v.applicationId)
    && (v.phase === 'SEALED' ? v.decision === 'APPROVED' && v.versionNo > 0 : v.phase === v.decision)
}

export function revisionOf(tag: unknown, root: unknown) {
  const match = text(tag) && tag.match(/^"QTN1:([a-f0-9-]+):([1-9]\d*):[a-f0-9]{64}"$/)
  if (!match || !sameId(match[1], root) || !integer(Number(match[2]))) return null
  return Number(match[2])
}

// 工程政策只允许一项后续条件。LOAD_TEST 属于当前载荷试验，不能替代后续条件。
function validConditions({ body, conditions }: QuoteReceipt) {
  if (body.mode === 'STANDARD_FORMAL') return conditions == null || Array.isArray(conditions) && conditions.length === 0
  if (body.mode !== 'CONDITIONAL_FORMAL' || !Array.isArray(conditions) || conditions.length !== 1) return false
  const c = conditions[0]
  return !!c && required(c, 'conditionId', 'kind', 'text', 'owner', 'requiredBefore') && c.owner === 'ENG.REV'
    && c.conditionId.length <= 128 && c.conditionId.toUpperCase() !== 'LOAD_TEST' && !/[\p{Cc}\p{Cs}]/u.test(c.conditionId)
    && c.text.length <= 2048 && !/[\p{Cc}\p{Cs}]/u.test(c.text.replace(/[\r\n\t]/g, ''))
    && ['ORDER_CONFIRM', 'MANUFACTURING'].includes(c.requiredBefore)
    && ['APPLICABILITY', 'BEFORE_EXECUTION', 'CONTINUING_OBSERVATION'].includes(c.kind)
}

export function validReceipt(v: QuoteReceipt, root: string) {
  if (!required(v, 'operationId', 'action', 'intentDigest', 'outcome') || !id(v.operationId) || !sameId(v.quoteId, root)
    || !Object.hasOwn(phases, v.action) || !phases[v.action].includes(v.phase) || !digest(v.intentDigest)
    || !(v.outcome === 'COMMITTED' || v.action === 'SEAL' && v.outcome === 'NO_CHANGE')
    || !has(v, 'revision') || !integer(v.revision) || revisionOf(v.eTag, root) !== v.revision || !validStage(v)
    || v.action === 'APPLY' && !sameId(v.applicationId, v.operationId)
    || (v.action === 'CREATE' || v.action === 'COPY') && (v.versionNo !== 0 || v.revision !== 1 || v.sources != null
      || (v.action === 'COPY') !== (v.copiedFrom != null))
    || v.action === 'REVISE' && v.sources != null) return false
  if (v.phase !== 'SEALED') return v.totals == null && v.versionDigest == null && v.disclosures == null && v.conditions == null
  return has(v, 'versionDigest', 'totals') && digest(v.versionDigest) && validTotals(v.totals!, v.body, v.sources!)
    && validDisclosures(v) && validConditions(v)
}

function offerOf(v: Pick<QuoteReceipt, 'quoteId' | 'copiedFrom' | 'body'>) {
  return v.copiedFrom && sameId(v.body.offerKey, v.quoteId) ? id(v.quoteId)! : v.body.offerKey
}

// 同一封存版可由不同操作键查回，NO_CHANGE 只改变回执外层。普通读取也不回显命令。
function sealedState({ operationId, intentDigest, outcome, request, ...state }: QuoteReceipt) {
  return { ...state, body: { ...state.body, offerKey: offerOf(state) } }
}

function quoteRoot(v: QuoteReceipt) {
  const { quoteId, evidenceMode, copiedFrom, copiedVersion, legacy, legacyFields, body } = v
  return { quoteId, evidenceMode, copiedFrom, copiedVersion, legacy, legacyFields,
    legalEntityKey: body.legalEntityKey, baseCd: body.baseCd, offerKey: offerOf(v) }
}

export function sameQuoteRoot(left: QuoteReceipt, right: QuoteReceipt) {
  return same(quoteRoot(left), quoteRoot(right))
}

// 两侧均已通过 validReceipt。后继草稿沿用上一封存版号，只有同版封存原件才可整体比对。
export function historyFor(head: QuoteReceipt, past: QuoteReceipt, version: number) {
  if (past.phase !== 'SEALED' || past.versionNo !== version || !sameQuoteRoot(head, past)) return
  if (head.phase !== 'SEALED' || head.versionNo !== version) return past
  // 等价 UUID 拼写、可空字段省略等不产生展示差异。
  if (same(sealedState(head), sealedState(past))) return head
}

export function validCommand(c: Command) {
  return required(c, 'operationId', 'quoteId', 'action', 'reason') && !!id(c.operationId) && !!id(c.quoteId)
    && Object.hasOwn(phases, c.action) && (c.action === 'CREATE' ? c.ifMatch == null : required(c, 'ifMatch'))
}

function commandFields(c: Command) {
  if (!validCommand(c)) return false
  const a = c.action
  if (a === 'CREATE' || a === 'SAVE') {
    if (!has(c, 'body') || !validBody(c.body!)) return false
  } else if (c.body != null) return false
  if (c.legacyNo != null && (a !== 'CREATE' || !text(c.legacyNo)) || c.context != null && (a !== 'SAVE' || !text(c.context))) return false
  if (a === 'COPY') {
    if (!has(c, 'copyFrom', 'copyVersion') || !id(c.copyFrom) || sameId(c.copyFrom, c.quoteId) || !integer(c.copyVersion)) return false
  } else if (c.copyFrom != null || c.copyVersion != null) return false
  if (a === 'SUBMIT') {
    if (!has(c, 'engineering') || !has(c.engineering!, 'policy', 'finding')
      || !reference(c.engineering?.policy, 'PLM.QuotePolicy') || !reference(c.engineering?.finding, 'ENG.QUOTE')
      || !sameId(c.engineering?.finding.id, c.quoteId)) return false
  } else if (c.engineering != null) return false
  if (a === 'RECEIVE' || a === 'APPLY') {
    if (!required(c, 'submissionId', 'decisionId') || !id(c.submissionId) || !id(c.decisionId)) return false
  } else if (c.submissionId != null || c.decisionId != null) return false
  return c.corrections == null || a === 'SEAL' && Array.isArray(c.corrections) && integer(c.corrections.length, 1, 200)
    && c.corrections.every(x => required(x, 'referenceId', 'originalDigest', 'correctionKey', 'reason')
      && !!id(x.referenceId) && !!id(x.correctionKey) && digest(x.originalDigest))
}

export function freezeBasis(head: QuoteReceipt, selectedSources?: Sources): QuoteBasis {
  const { quoteId, eTag, phase, evidenceMode, versionNo, body, sources, submissionId, decisionId,
    decision, applicationId, copiedFrom, copiedVersion, legacy, legacyFields } = head
  return JSON.parse(JSON.stringify({ quoteId, eTag, phase, evidenceMode, versionNo, body, sources, submissionId,
    decisionId, decision, applicationId, copiedFrom, copiedVersion, legacy, legacyFields, selectedSources }))
}

// 复制重发报价号和行号，清掉客户、有效期和行选择。工程引用随原行重映射。
function copiedBody(old: QuoteBody, next: QuoteBody, quoteId: string) {
  if (!sameId(next.offerKey, quoteId) || next.lines.length !== old.lines.length) return false
  const oldIds = new Set(old.lines.map(x => id(x.lineId)))
  if (next.lines.some(x => oldIds.has(id(x.lineId)))) return false
  const index = old.lines.findIndex(x => sameId(x.lineId, old.engineeringLineId))
  const lines = old.lines.map((line, i) => ({ ...line, lineId: next.lines[i]!.lineId,
    product: null, priceSource: null, priceRef: null, estimate: null, unitPrice: null, priceReason: null, zeroPriceReason: null }))
  return same({ ...next, offerKey: id(next.offerKey) }, { ...old, lines, offerKey: id(quoteId), customer: null, validUntilUtc: null,
    engineeringLineId: next.lines[index]?.lineId })
}

// 回执须能单独证明其请求和状态合法，不能靠原稿填补缺项。
export function matchesCommand(c: Command, v: QuoteReceipt) {
  if (!commandFields(c) || !validReceipt(v, c.quoteId) || !sameId(v.operationId, c.operationId) || v.action !== c.action
    || !has(v, 'request') || !commandFields(v.request!) || !same(c, v.request)) return false
  if (c.action === 'CREATE') return same(c.body, v.body) && same(c.legacyNo, v.legacy?.qtnNo)
    && (!v.legacy || v.legacy.staffCd === v.body.staffCd)
  if (c.action === 'COPY') return sameId(v.body.offerKey, c.quoteId) && sameId(v.copiedFrom, c.copyFrom) && v.copiedVersion === c.copyVersion
    && !!revisionOf(c.ifMatch, c.copyFrom)
  const revision = revisionOf(c.ifMatch, c.quoteId)
  if (!revision || revision + 1 !== v.revision) return false
  if (c.action === 'SAVE') return same(c.body, v.body) && (c.context != null) === (v.sources != null)
  if (c.action === 'RECEIVE' || c.action === 'APPLY')
    return sameId(v.submissionId, c.submissionId) && sameId(v.decisionId, c.decisionId)
  return true
}

// 只替换动作明确允许写入的字段。整份原稿与结果投影使用同一个比较入口。
export function matchesBasis(c: Command, before: QuoteBasis, v: QuoteReceipt) {
  if (!validStage(before) || before.eTag !== c.ifMatch || before.evidenceMode !== v.evidenceMode
    || !revisionOf(before.eTag, before.quoteId)) return false
  if (c.action === 'COPY') return before.phase === 'SEALED' && sameId(before.quoteId, c.copyFrom)
    && before.versionNo === c.copyVersion && copiedBody(before.body, v.body, c.quoteId)
  if (!sameId(before.quoteId, c.quoteId)) return false
  const { selectedSources, ...fixed } = before
  const expected: QuoteBasis = { ...fixed, eTag: v.eTag, phase: v.phase }
  switch (c.action) {
    case 'SAVE':
      if (!['DRAFT', 'REJECTED', 'WITHDRAWN'].includes(before.phase) || !c.body
        || c.body.legalEntityKey !== before.body.legalEntityKey || c.body.baseCd !== before.body.baseCd
        || c.body.offerKey !== before.body.offerKey || (c.context != null) !== (selectedSources != null)
        || selectedSources != null && !validSources(selectedSources, c.body)) return false
      expected.body = c.body
      expected.sources = selectedSources
      expected.submissionId = expected.decisionId = expected.decision = expected.applicationId = null
      break
    case 'REVISE':
      if (before.phase !== 'SEALED' && !(before.phase === 'APPROVED'
        || before.phase === 'DECIDED' && before.decision === 'APPROVED')) return false
      expected.sources = null
      expected.submissionId = expected.decisionId = expected.decision = expected.applicationId = null
      break
    case 'SUBMIT': {
      const line = before.body.lines.find(x => sameId(x.lineId, before.body.engineeringLineId))
      if (before.phase !== 'DRAFT' || !before.sources || !sameId(line?.product?.id, c.engineering?.policy.id)) return false
      expected.submissionId = v.submissionId
      break
    }
    case 'WITHDRAW':
      if (before.phase !== 'REVIEW') return false
      break
    case 'RECEIVE':
      if (!['REVIEW', 'WITHDRAW_PENDING'].includes(before.phase)) return false
      expected.decisionId = c.decisionId
      expected.decision = v.decision
      break
    case 'APPLY':
      if (before.phase !== 'DECIDED') return false
      expected.applicationId = c.operationId
      break
    case 'SEAL':
      if (before.phase !== 'APPROVED') return false
      expected.versionNo = before.versionNo + 1
      break
    default: return false
  }
  return same(expected, freezeBasis(v))
}
