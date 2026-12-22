import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import http from '@/api/http'
import type { QuotationDto } from '@/types/erp/quotation'

export type LegacyQuote = Partial<QuotationDto>
type Action = 'CREATE' | 'COPY' | 'SAVE' | 'SUBMIT' | 'RECEIVE' | 'APPLY' | 'SEAL' | 'WITHDRAW' | 'REVISE'
type Reference = { owner: string; id: string; version: string; digest: string; purpose: string }
interface QuoteLine {
  lineId: string; displaySequence: number; itemName1: string; itemName2?: string | null
  quantity: string | null; unit: string | null; unitPrice: string | null; printTotal: boolean
  priceSource?: string | null; priceReason?: string | null; zeroPriceReason?: string | null
  product?: Omit<Reference, 'purpose'> | null; productType?: string; priceRef?: Reference | null
  estimate?: unknown; lineTerms?: string | null
}
interface QuoteBody {
  title: string; legalEntityKey: string; baseCd: string; staffCd: string; offerKey: string
  manualOriginReason: string; mode: string; currency?: string | null; requiredDate?: string | null
  customer?: Reference | null; validUntilUtc?: string | null; engineeringLineId?: string | null
  lines: QuoteLine[]; terms: Record<string, unknown>
}
interface Command {
  quoteId: string; operationId: string; action: Action; reason: string; ifMatch?: string
  body?: QuoteBody; legacyNo?: string; context?: string; submissionId?: string; decisionId?: string
  engineering?: { policy: Reference; finding: Reference }; copyFrom?: string; copyVersion?: number
}
export interface QuoteIntent { identityStamp: string; status: 'UNKNOWN' | 'RETRY'; command: Command }
interface Amounts { net: string; tax: string; gross: string; lines: (Pick<Amounts, 'net' | 'tax' | 'gross'> & { lineId: string })[] }
interface Candidate { label: string; body: QuoteBody }
interface SourceReply { quoteId: string; eTag: string; request: QuoteBody }
interface Sources {
  customer: Reference; customerKey: string; customerDisplay: string; currency: Reference; currencyCode: string
  base: Reference; staff: Reference; tax: Reference; taxRate: string; policy: { reference: Reference }
  fx?: { rateVersion: Reference; root: string; quoteCurrency: string; rate: string }
  lines: { lineId: string; product: QuoteLine['product']; productType: string; unit: { reference: Reference; unitKey: string }
    price?: { reference: Reference; proof: Reference; bpId: string; product: QuoteLine['product']
      unit: string; unitPrice: string; currency: string } }[]
}
interface Summary {
  quoteId: string; revision: number; versionNo: number; title: string; phase: string
  evidenceMode: 'DEMO' | 'REAL'; currency?: string; redactedFields: string[]
  net: string | null; tax: string | null; gross: string | null
}
interface Selection extends SourceReply {
  context: string; expiresAt: string; totals: Amounts
  subject: { bodyDigest: string; quoteId: string; lineId: string; customerKey: string; offerKey: string; legalEntityKey: string
    quantity: number; unit: string; requiredDate: string; product: QuoteLine['product']; productType: string
    mode: string; hasEstimate: boolean }; sources: Sources
}
export interface QuoteReceipt {
  quoteId: string; operationId: string; action: Action; intentDigest: string; revision: number
  eTag: string; versionNo: number; phase: string; evidenceMode: 'DEMO' | 'REAL'; body: QuoteBody
  totals?: Amounts; versionDigest?: string; decision?: string; decisionId?: string; submissionId?: string
  disclosures?: { lineId: string; disclosure: { digest: string } }[]
  conditions?: { conditionId: string; text: string }[]
  request?: Command; sources?: Sources; outcome: string; applicationId?: string; copiedFrom?: string; copiedVersion?: number
  legacy?: LegacyQuote; legacyFields?: unknown
}
const storage = 'cp6.qtn.intent.v1'
const base = '/quotations/formal'
const id = (value: unknown) => typeof value === 'string'
  && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
  && value !== '00000000-0000-0000-0000-000000000000' ? value.toLowerCase() : null
const text = (value: unknown): value is string => typeof value === 'string' && !!value.trim()
const own = (value: object, name: string) => Object.hasOwn(value, name) && text(Reflect.get(value, name))
const clone = <Value>(value: Value): Value => JSON.parse(JSON.stringify(value))
const actions: Action[] = ['CREATE', 'COPY', 'SAVE', 'SUBMIT', 'RECEIVE', 'APPLY', 'SEAL', 'WITHDRAW', 'REVISE']

function validCommand(command: Command) {
  return !!command && ['operationId', 'quoteId', 'action', 'reason'].every(name => own(command, name))
    && !!id(command.operationId) && !!id(command.quoteId) && actions.includes(command.action)
    && (command.action === 'CREATE' || own(command, 'ifMatch'))
}

const digest = (value: unknown) => text(value) && /^[a-f0-9]{64}$/.test(value)
const amount = (value: unknown) => text(value) && /^(0|[1-9]\d*)(\.\d+)?$/.test(value)
const sameId = (left: unknown, right: unknown) => !!id(left) && id(left) === id(right)
function reference(value: unknown, owner: string, purpose = 'QUOTE_READ') {
  if (!value || typeof value !== 'object' || !['owner', 'id', 'version', 'digest'].every(key => own(value, key))) return false
  const ref = value as Reference
  return ref.owner === owner && !!id(ref.id) && digest(ref.digest)
    && (!purpose || own(ref, 'purpose') && ref.purpose === purpose)
}

// 只对可选字段容许服务端补 null。必填字段在两侧分别核实，标识按 UUID 值比较。
function same(left: unknown, right: unknown, field = ''): boolean {
  if (left == null || right == null) return left == null && right == null
  if (typeof left === 'number') return Number.isFinite(left) && left === right
  if (typeof left === 'string' && typeof right === 'string') {
    if (/^(id|copyFrom)$|Id$/.test(field)) return sameId(left, right)
    if (field === 'validUntilUtc') return Number.isFinite(Date.parse(left)) && Date.parse(left) === Date.parse(right)
    return left.normalize() === right.normalize()
  }
  if (Array.isArray(left) || Array.isArray(right))
    return Array.isArray(left) && Array.isArray(right) && left.length === right.length && left.every((x, i) => same(x, right[i]))
  if (typeof left !== 'object' || typeof right !== 'object') return left === right
  return [...new Set([...Object.keys(left), ...Object.keys(right)])].every(key =>
    same(Object.hasOwn(left, key) ? Reflect.get(left, key) : null, Object.hasOwn(right, key) ? Reflect.get(right, key) : null, key))
}

function validBody(body: QuoteBody) {
  return !!body && ['title', 'legalEntityKey', 'baseCd', 'staffCd', 'offerKey', 'manualOriginReason', 'mode']
    .every(key => own(body, key)) && !!body.terms && typeof body.terms === 'object' && !Array.isArray(body.terms)
    && ['STANDARD_FORMAL', 'CONDITIONAL_FORMAL'].includes(body.mode)
    && (body.customer == null || reference(body.customer, 'Main.BP'))
    && Array.isArray(body.lines) && new Set(body.lines.map(line => id(line?.lineId))).size === body.lines.length
    && body.lines.every(line => !!line && !!id(line.lineId) && own(line, 'itemName1') && Number.isSafeInteger(line.displaySequence)
      && line.displaySequence > 0 && typeof line.printTotal === 'boolean'
      && (line.product == null || reference(line.product, 'Main.Erp.ProductIdentity.v1', ''))
      && (line.priceRef == null || reference(line.priceRef, 'Main.Price'))
      && (line.priceSource !== 'OWNER_PRICE' || !!line.priceRef && !!line.product && amount(line.unitPrice)))
    && (body.engineeringLineId == null || body.lines.some(line => sameId(line.lineId, body.engineeringLineId)))
}

function validTotals(totals: Amounts, body: QuoteBody) {
  const valid = (x: Pick<Amounts, 'net' | 'tax' | 'gross'>) => !!x && [x.net, x.tax, x.gross].every(amount)
  return valid(totals) && Array.isArray(totals.lines) && totals.lines.length === body.lines.length
    && body.lines.every(line => totals.lines.some(row => valid(row) && sameId(row.lineId, line.lineId)))
}

function validSources(s: Sources, body: QuoteBody) {
  return !!s && reference(s.customer, 'Main.BP') && same(s.customer, body.customer) && own(s, 'customerDisplay')
    && own(s, 'customerKey') && reference(s.currency, 'Main.Currency') && own(s, 'currencyCode') && s.currencyCode === body.currency
    && reference(s.base, 'Main.Base') && reference(s.staff, 'Main.Staff') && reference(s.tax, 'Main.Tax') && amount(s.taxRate)
    && reference(s.policy?.reference, 'Main.ReviewPolicy')
    && (s.fx == null || !!id(s.fx.root) && reference(s.fx.rateVersion, 'FIN-FX-01', 'RATE_VERSION')
      && s.fx.quoteCurrency === body.currency && amount(s.fx.rate))
    && Array.isArray(s.lines) && s.lines.length === body.lines.length && body.lines.every(line => {
      const source = s.lines.find(row => sameId(row?.lineId, line.lineId))
      if (!source || !reference(source.product, 'Main.Erp.ProductIdentity.v1', '') || !same(source.product, line.product) ||
        !own(source, 'productType') || source.productType !== line.productType || !reference(source.unit?.reference, 'Main.UOM') ||
        !own(source.unit, 'unitKey') || source.unit.unitKey !== line.unit || !amount(line.quantity) || !amount(line.unitPrice)) return false
      const price = source.price
      if (line.priceSource !== 'OWNER_PRICE')
        return price == null && line.priceRef == null && (line.priceSource === 'MANUAL_PROPOSED' && text(line.priceReason)
          || line.priceSource === 'ESTIMATE_PROPOSED' && !!line.estimate)
      return !!price && reference(price.reference, 'Main.Price') && same(price.reference, line.priceRef)
        && reference(price.proof, 'Main.Price') && sameId(price.bpId, s.customer.id) && same(price.product, line.product)
        && price.unit === line.unit && price.currency === body.currency && price.unitPrice === line.unitPrice
    })
}

function replyFor(reply: SourceReply, head: QuoteReceipt, body: QuoteBody) {
  return !!reply && sameId(reply.quoteId, head.quoteId) && own(reply, 'eTag') && reply.eTag === head.eTag
    && validBody(body) && validBody(reply.request) && same(reply.request, body)
}

function candidateFor(candidate: Candidate, body: QuoteBody) {
  if (!candidate || !own(candidate, 'label') || !validBody(candidate.body)) return false
  const fixed = (value: QuoteBody) => ({
    title: value.title, legalEntityKey: value.legalEntityKey, baseCd: value.baseCd, staffCd: value.staffCd,
    manualOriginReason: value.manualOriginReason, offerKey: value.offerKey, mode: value.mode,
    requiredDate: value.requiredDate, validUntilUtc: value.validUntilUtc, terms: value.terms,
    engineeringLineId: value.engineeringLineId, lines: value.lines.map(line => ({
      lineId: line.lineId, displaySequence: line.displaySequence, itemName1: line.itemName1, itemName2: line.itemName2,
      quantity: line.quantity, printTotal: line.printTotal, lineTerms: line.lineTerms,
    })),
  })
  return same(fixed(candidate.body), fixed(body))
}

function validSelection(value: Selection, head: QuoteReceipt, body: QuoteBody) {
  if (!replyFor(value, head, body) || !own(value, 'context') || !(Date.parse(value.expiresAt) > Date.now()) ||
    !validSources(value.sources, body) || !validTotals(value.totals, body)) return false
  const subject = value.subject
  const line = body.lines.find(item => sameId(item.lineId, body.engineeringLineId))
  return !!line && !!subject && sameId(subject.quoteId, head.quoteId) && sameId(subject.lineId, line.lineId)
    && digest(subject.bodyDigest) && subject.customerKey === value.sources.customerKey && subject.offerKey === body.offerKey
    && subject.legalEntityKey === body.legalEntityKey && subject.unit === line.unit && Number.isFinite(subject.quantity)
    && subject.quantity === Number(line.quantity) && own(subject, 'requiredDate') && subject.requiredDate === body.requiredDate
    && same(subject.product, line.product) && subject.productType === line.productType && subject.mode === body.mode
    && subject.hasEstimate === body.lines.some(item => item.estimate != null)
}

function validReceipt(value: QuoteReceipt, root: string) {
  return !!value && ['quoteId', 'operationId', 'action', 'intentDigest', 'eTag', 'phase', 'evidenceMode']
    .every(name => own(value, name)) && !!id(root) && id(value.quoteId) === id(root) && !!id(value.operationId)
    && actions.includes(value.action) && /^[a-f0-9]{64}$/.test(value.intentDigest)
    && Object.hasOwn(value, 'revision') && Number.isSafeInteger(value.revision) && value.revision > 0
    && Object.hasOwn(value, 'versionNo') && Number.isSafeInteger(value.versionNo) && value.versionNo >= 0
    && new RegExp(`^"QTN1:${id(root)}:${value.revision}:[a-f0-9]{64}"$`).test(value.eTag)
    && ['DEMO', 'REAL'].includes(value.evidenceMode) && validBody(value.body)
    && (value.sources == null || validSources(value.sources, value.body))
    && (value.totals == null || validTotals(value.totals, value.body))
    && (value.phase !== 'SEALED' || value.versionNo > 0 && digest(value.versionDigest) && !!value.totals && !!value.sources)
    && ({ CREATE: ['DRAFT'], COPY: ['DRAFT'], SAVE: ['DRAFT'], REVISE: ['DRAFT'], SUBMIT: ['REVIEW'],
      WITHDRAW: ['WITHDRAW_PENDING'], RECEIVE: ['DECIDED'], APPLY: ['APPROVED', 'REJECTED', 'WITHDRAWN'],
      SEAL: ['SEALED'] })[value.action].includes(value.phase)
}

export function matchesQuote(intent: QuoteIntent, value: QuoteReceipt) {
  const command = intent?.command
  if (!intent || !own(intent, 'identityStamp') || intent.identityStamp !== identityStamp()
    || !validCommand(command) || !validReceipt(value, command.quoteId) || !sameId(value.operationId, command.operationId)
    || value.action !== command.action || !value.request || !validCommand(value.request) || !same(command, value.request)
    || !(value.outcome === 'COMMITTED' || value.action === 'SEAL' && value.outcome === 'NO_CHANGE')) return false
  const action = command.action
  if (action === 'CREATE' || action === 'COPY') {
    if (value.revision !== 1 || value.versionNo !== 0) return false
  } else {
    const tag = command.ifMatch?.match(/^"QTN1:([\da-f-]+):(\d+):[a-f0-9]{64}"$/i)
    if (!tag || !sameId(tag[1], command.quoteId) || Number(tag[2]) + 1 !== value.revision) return false
  }
  if (action === 'CREATE' || action === 'SAVE')
    return !!command.body && validBody(command.body) && !!value.request.body && validBody(value.request.body)
      && same(value.body, command.body) && (action !== 'CREATE' || (value.legacy?.qtnNo ?? null) === (command.legacyNo ?? null))
  if (action === 'COPY') return sameId(value.copiedFrom, command.copyFrom) && Number.isSafeInteger(command.copyVersion)
    && command.copyVersion! > 0 && value.copiedVersion === command.copyVersion
  if (action === 'SUBMIT') return !!id(value.submissionId) && reference(command.engineering?.policy, 'PLM.QuotePolicy')
    && reference(command.engineering?.finding, 'ENG.QUOTE') && sameId(command.engineering?.finding.id, command.quoteId)
  if (action === 'RECEIVE' || action === 'APPLY') return sameId(value.submissionId, command.submissionId)
    && sameId(value.decisionId, command.decisionId) && !!value.decision && ['APPROVED', 'REJECTED', 'WITHDRAWN'].includes(value.decision)
    && (action !== 'APPLY' || value.phase === value.decision && sameId(value.applicationId, command.operationId))
  return true
}

function initial(legacy: LegacyQuote): QuoteBody {
  const lines = (legacy.details ?? []).map((detail, index) => ({
    lineId: crypto.randomUUID(), displaySequence: index + 1, itemName1: detail.itemName1 ?? '',
    itemName2: detail.itemName2, quantity: detail.quantity?.toString() ?? null, unit: detail.unit ?? null,
    unitPrice: null, printTotal: detail.printTotalFlg,
  }))
  return {
    title: legacy.qtnNo ?? '新报价', legalEntityKey: '', baseCd: legacy.baseCd ?? '', staffCd: legacy.staffCd ?? '',
    manualOriginReason: '', offerKey: crypto.randomUUID(), mode: 'STANDARD_FORMAL', lines,
    engineeringLineId: lines[0]?.lineId, terms: {
      projectNoParent: legacy.projectNoParent, projectNoChild: legacy.projectNoChild,
      projectNoMaterial: legacy.projectNoMaterial, contactPerson: legacy.contactPerson,
      deliveryLocation: legacy.deliveryLocation, deliveryDeadline: legacy.deliveryDeadline,
      freight: legacy.freight, paymentCondition: legacy.paymentCondition, dimensionPrint: legacy.dimensionPrint,
      qtnNotes: legacy.qtnNotes ?? Array(15).fill(null), calcNotes: legacy.calcNotes ?? Array(8).fill(null),
      memo: [legacy.memo1 ?? null, legacy.memo2 ?? null, legacy.memo3 ?? null], printTotal: legacy.printTotalFlg ?? true,
    },
  }
}

function refusal(error: unknown) {
  const response = (error as { response?: { status?: number; data?: { code?: string } } })?.response
  return { code: response?.data?.code ?? '', status: response?.status ?? 0 }
}

const errors: Record<string, string> = {
  QUOTE_SOURCE_STALE: '来源已变更，请重新核对并送审',
  QUOTE_CONTEXT_STALE: '选择已失效，请重新核对来源',
  QUOTE_STALE: '报价已更新，请重新读取',
  QUOTE_SOURCE_UNAVAILABLE: '报价来源未配置，请联系业务管理员',
  QUOTE_OWNER_PRICE_MISMATCH: '价格、数量或适用日期不符，请重新选价',
  QUOTE_SOURCES_REQUIRED: '缺少当前报价依据，可以保留草稿',
  QUOTE_REVIEW_SEPARATION: '草稿编辑人不能批准本报价',
  QUOTE_ENGINEERING_CHANGED: '工程依据已失效，请改稿并重新送审',
  QUOTE_ESTIMATE_MISMATCH: '估算版本或档位已变更，请重新选择',
  EST_CONTROL_STALE: '估算已变更，请重新选择并送审',
  QUOTE_RATE_CHANGED: '汇率已变更，请重新核对并送审',
  ORIGINAL_OPERATION_INPUT_CONFLICT: '原键与请求不符，请核对原操作',
  OBJECT_FORBIDDEN: '报价不可用',
}

export function quoteDiff(before: unknown, after: unknown) {
  const changes: { path: string; before: string; after: string }[] = []
  const display = (value: unknown) => value == null ? '—' : String(value)
  function entries(value: unknown): Record<string, unknown> {
    if (Array.isArray(value) && value.every(item => id(item?.lineId)))
      return Object.fromEntries(value.map(item => [id(item.lineId), item]))
    return value && typeof value === 'object' ? value as Record<string, unknown> : {}
  }
  function visit(left: unknown, right: unknown, path: string) {
    if (left === right) return
    if (left && typeof left === 'object' || right && typeof right === 'object') {
      const prior = entries(left)
      const next = entries(right)
      for (const field of new Set([...Object.keys(prior), ...Object.keys(next)])) {
        visit(prior[field], next[field], path ? path + '.' + field : field)
      }
    } else changes.push({ path, before: display(left), after: display(right) })
  }
  visit(before, after, '')
  return changes
}

export function useFormalQuote(legacy: () => LegacyQuote) {
  const root = ref('')
  const draft = ref<QuoteBody>(initial(legacy()))
  const head = ref<QuoteReceipt>()
  const summary = ref<Summary>()
  const previous = ref<QuoteReceipt>()
  const selected = ref<Selection>()
  const candidates = ref<Candidate[]>([])
  const pending = ref<QuoteIntent>()
  const busy = ref(false)
  const message = ref('')
  const decisionId = ref('')
  const engineering = ref({ policy: '', finding: '' })
  const locked = computed(() => busy.value || pending.value?.status === 'UNKNOWN')
  let sequence = 0
  let stamp = identityStamp()
  let alive = true
  const slot = () => legacy().qtnNo ? storage + ':' + legacy().qtnNo : storage

  function persist(value?: QuoteIntent) {
    if (value) sessionStorage.setItem(slot(), JSON.stringify(value))
    else sessionStorage.removeItem(slot())
    pending.value = value
  }
  function invalidate() {
    sequence++
    busy.value = false
    selected.value = undefined
    candidates.value = []
    if (pending.value?.status === 'RETRY') persist()
  }
  function reset(next = '', hide = false) {
    invalidate()
    head.value = undefined
    summary.value = undefined
    previous.value = undefined
    message.value = ''
    decisionId.value = ''
    engineering.value = { policy: '', finding: '' }
    root.value = next
    draft.value = initial(hide ? {} : legacy())
  }
  function readFailure(error: unknown, fallback: string, clear = false) {
    const { code, status } = refusal(error)
    const denied = [401, 403, 404].includes(status) || code === 'OBJECT_FORBIDDEN'
    if (denied || clear) reset('', true)
    message.value = denied ? '报价不可用' : errors[code] ?? fallback
  }
  function changeIdentity() {
    if (stamp === identityStamp()) return
    stamp = identityStamp()
    for (let index = sessionStorage.length - 1; index >= 0; index--) {
      const key = sessionStorage.key(index)
      if (key && (key === storage || key.startsWith(storage + ':'))) sessionStorage.removeItem(key)
    }
    pending.value = undefined
    reset('', true)
  }
  function current(request: number) {
    return alive && stamp === identityStamp() && request === sequence
  }
  function show(value: QuoteReceipt) {
    reset(id(value.quoteId)!)
    head.value = value
    draft.value = clone(value.body)
    decisionId.value = value.decisionId ?? ''
  }
  watch(draft, invalidate, { deep: true, flush: 'sync' })
  watch([engineering, decisionId], () => {
    if (pending.value?.status === 'RETRY') persist()
  }, { deep: true, flush: 'sync' })
  watch(() => legacy().qtnNo, () => {
    pending.value = undefined
    reset()
    restore()
  }, { flush: 'sync' })

  async function readSummary() {
    if (!id(root.value) || locked.value) return
    reset(root.value)
    const request = ++sequence
    busy.value = true
    try {
      const { data } = await http.get<never, { data: Summary }>(`${base}/${id(root.value)}/summary`)
      if (!current(request)) return
      if (!data || !own(data, 'quoteId') || id(data.quoteId) !== id(root.value) ||
        !own(data, 'title') || !own(data, 'phase') || !Number.isSafeInteger(data.revision) || data.revision < 1 ||
        !Number.isSafeInteger(data.versionNo) || data.versionNo < 0 || !['DEMO', 'REAL'].includes(data.evidenceMode) ||
        !Object.hasOwn(data, 'redactedFields') || !Array.isArray(data.redactedFields)) throw Error()
      summary.value = data.redactedFields.length ? { ...data, net: null, tax: null, gross: null } : data
    } catch (error) {
      if (current(request)) readFailure(error, '报价不可用', true)
    } finally { if (current(request)) busy.value = false }
  }

  async function load(version?: number) {
    if (!id(root.value) || locked.value) return
    const request = ++sequence
    busy.value = true
    message.value = ''
    if (version === undefined) head.value = undefined
    summary.value = undefined
    previous.value = undefined
    try {
      const path = `${base}/${id(root.value)}` + (version === undefined ? '' : `?version=${version}`)
      const result = await http.get<never, { data: QuoteReceipt }>(path)
      if (!current(request)) return
      if (!validReceipt(result.data, root.value)) throw Error()
      if (version === undefined) show(result.data)
      else if (result.data.versionNo === version && result.data.phase === 'SEALED' && head.value
        && result.data.evidenceMode === head.value.evidenceMode && result.data.body.offerKey === head.value.body.offerKey
        && result.data.body.legalEntityKey === head.value.body.legalEntityKey && result.data.body.baseCd === head.value.body.baseCd)
        previous.value = result.data
      else throw Error()
    } catch (error) {
      if (current(request)) readFailure(error, '报价不可用', true)
    } finally { if (current(request)) busy.value = false }
  }

  async function lookup() {
    if (!head.value || locked.value) return
    invalidate()
    const request = ++sequence
    busy.value = true
    message.value = ''
    try {
      const result = await http.post<never, { data: SourceReply & { items: Candidate[] } }>(`${base}/${root.value}/candidates`, clone(draft.value),
        { headers: { 'If-Match': head.value.eTag } })
      if (!current(request)) return
      if (!replyFor(result.data, head.value, draft.value) || !Array.isArray(result.data.items)
        || !result.data.items.every(item => candidateFor(item, draft.value))) throw Error()
      candidates.value = result.data.items
      if (!candidates.value.length) message.value = '没有符合当前条件的候选'
    } catch (error) {
      if (current(request)) readFailure(error, '无法读取报价来源')
    } finally { if (current(request)) busy.value = false }
  }
  function choose(candidate: Candidate) {
    if (!locked.value && candidates.value.includes(candidate)) draft.value = clone(candidate.body)
  }

  async function select() {
    if (!head.value || locked.value) return
    const request = ++sequence
    busy.value = true
    message.value = ''
    selected.value = undefined
    try {
      const result = await http.post<never, { data: Selection }>(`${base}/${root.value}/selection`, clone(draft.value),
        { headers: { 'If-Match': head.value.eTag } })
      if (!current(request)) return
      const value = result.data
      if (!validSelection(value, head.value, draft.value)) throw Error()
      selected.value = value
    } catch (error) {
      if (current(request)) readFailure(error, '来源核对失败，请检查准确版本')
    } finally { if (current(request)) busy.value = false }
  }

  async function send(intent: QuoteIntent, recover = false) {
    if (busy.value || stamp !== identityStamp() || intent.identityStamp !== stamp || !validCommand(intent.command)) return
    const request = ++sequence
    const command = clone(intent.command)
    const endpoint = ['CREATE', 'COPY'].includes(command.action) ? 'drafts'
      : ['SAVE', 'SUBMIT', 'REVISE', 'WITHDRAW'].includes(command.action) ? 'changes' : 'reviews'
    busy.value = true
    message.value = ''
    try {
      persist({ identityStamp: stamp, command, status: 'UNKNOWN' })
      const response = recover
        ? await http.get<never, { data: QuoteReceipt }>(`${base}/operations/${command.operationId}`)
        : await http.post<never, { data: QuoteReceipt }>(`${base}/${endpoint}`, command,
          { headers: command.ifMatch ? { 'If-Match': command.ifMatch } : {} })
      if (!current(request)) return
      if (!matchesQuote(intent, response.data)) throw Error()
      persist()
      show(response.data)
      message.value = '已读取本次操作的原结果'
    } catch (error) {
      if (!current(request)) return
      const { code, status } = refusal(error)
      if (!recover && (status === 503 && code === 'QUOTE_SOURCE_UNAVAILABLE' ||
        ['TECHNICAL_RETRY', 'LOCK_BUSY', 'TEMPORARILY_PAUSED'].includes(code))) {
        persist({ identityStamp: stamp, command, status: 'RETRY' })
        message.value = errors[code] ?? '本次已回滚，可用原键重试或修改草稿'
      } else if (!recover && ([400, 403, 404, 412, 422].includes(status) ||
        status === 409 && ['ORIGINAL_OPERATION_INPUT_CONFLICT', 'QUOTE_PHASE_CONFLICT', 'QUOTE_ROOT_EXISTS'].includes(code))) {
        persist()
        readFailure(error, '未写入，请检查草稿和当前资格')
      } else {
        if ([401, 403, 404].includes(status)) reset('', true)
        message.value = '操作结果尚未确认，只能按原键查询'
      }
    } finally { if (current(request)) busy.value = false }
  }

  function write(action: Action) {
    if (locked.value || pending.value || stamp !== identityStamp()) return
    const currentHead = head.value
    const command: Command = {
      quoteId: action === 'CREATE' || action === 'COPY' ? crypto.randomUUID() : root.value,
      operationId: crypto.randomUUID(), action, reason: draft.value.manualOriginReason || '报价操作',
      ifMatch: currentHead?.eTag,
    }
    if (action === 'CREATE' || action === 'SAVE') command.body = clone(draft.value)
    if (action === 'CREATE') command.legacyNo = legacy().qtnNo
    if (action === 'SAVE') command.context = selected.value?.context
    if (action === 'COPY') {
      command.copyFrom = root.value
      command.copyVersion = currentHead?.versionNo
    }
    if (action === 'SUBMIT') {
      try {
        command.engineering = { policy: JSON.parse(engineering.value.policy), finding: JSON.parse(engineering.value.finding) }
      } catch { message.value = '请填写准确的工程政策和裁定引用'; return }
    }
    if (action === 'RECEIVE' || action === 'APPLY') {
      command.submissionId = currentHead?.submissionId
      command.decisionId = decisionId.value
    }
    return send({ identityStamp: stamp, status: 'UNKNOWN', command })
  }

  function restore() {
    const stored = sessionStorage.getItem(slot())
    if (!stored) return
    try {
      const intent = JSON.parse(stored) as QuoteIntent
      if (intent.identityStamp !== stamp) { persist(); return }
      if (intent.command?.legacyNo && intent.command.legacyNo !== legacy().qtnNo) return
      if (!validCommand(intent.command) || !['UNKNOWN', 'RETRY'].includes(intent.status)) throw Error()
      pending.value = intent
      if (intent.status === 'UNKNOWN') void send(intent, true)
    } catch { message.value = '恢复记录无效，请核实原操作' }
  }
  onMounted(() => {
    window.addEventListener(AUTH_EVENT, changeIdentity)
    window.addEventListener('storage', changeIdentity)
    restore()
  })
  onBeforeUnmount(() => {
    alive = false
    sequence++
    window.removeEventListener(AUTH_EVENT, changeIdentity)
    window.removeEventListener('storage', changeIdentity)
  })
  return { root, draft, head, previous, selected, pending, busy, locked, message, decisionId, engineering,
    reset, load, select, send, write, candidates, lookup, choose, summary, readSummary }
}
