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
interface Amounts { net: string; tax: string; gross: string }
interface Candidate { label: string; body: QuoteBody }
interface Summary {
  quoteId: string; revision: number; versionNo: number; title: string; phase: string
  evidenceMode: 'DEMO' | 'REAL'; currency?: string; redactedFields: string[]
  net: string | null; tax: string | null; gross: string | null
}
interface Selection {
  context: string; expiresAt: string; totals: Amounts
  subject: { bodyDigest: string; quoteId: string; lineId: string }; sources: { customerDisplay: string }
}
export interface QuoteReceipt {
  quoteId: string; operationId: string; action: Action; intentDigest: string; revision: number
  eTag: string; versionNo: number; phase: string; evidenceMode: 'DEMO' | 'REAL'; body: QuoteBody
  totals?: Amounts; versionDigest?: string; decision?: string; decisionId?: string; submissionId?: string
  disclosures?: { lineId: string; disclosure: { digest: string } }[]
  conditions?: { conditionId: string; text: string }[]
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

function validReceipt(value: QuoteReceipt, root: string) {
  return !!value && ['quoteId', 'operationId', 'action', 'intentDigest', 'eTag', 'phase', 'evidenceMode']
    .every(name => own(value, name)) && !!id(root) && id(value.quoteId) === id(root) && !!id(value.operationId)
    && actions.includes(value.action) && /^[a-f0-9]{64}$/.test(value.intentDigest)
    && Object.hasOwn(value, 'revision') && Number.isSafeInteger(value.revision) && value.revision > 0
    && Object.hasOwn(value, 'versionNo') && Number.isSafeInteger(value.versionNo) && value.versionNo >= 0
    && value.eTag.startsWith(`"QTN1:${id(root)}:${value.revision}:`) && /:[a-f0-9]{64}"$/.test(value.eTag)
    && Object.hasOwn(value, 'body') && Array.isArray(value.body?.lines)
}

export function matchesQuote(intent: QuoteIntent, value: QuoteReceipt) {
  const command = intent?.command
  return !!intent && own(intent, 'identityStamp') && intent.identityStamp === identityStamp()
    && validCommand(command) && validReceipt(value, command.quoteId)
    && id(value.operationId) === id(command.operationId) && value.action === command.action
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

  function persist(value?: QuoteIntent) {
    if (value) sessionStorage.setItem(storage, JSON.stringify(value))
    else sessionStorage.removeItem(storage)
    pending.value = value
  }
  function invalidate() {
    sequence++
    busy.value = false
    selected.value = undefined
    candidates.value = []
    if (pending.value?.status === 'RETRY') persist()
  }
  function reset(next = '') {
    invalidate()
    head.value = undefined
    summary.value = undefined
    previous.value = undefined
    message.value = ''
    decisionId.value = ''
    engineering.value = { policy: '', finding: '' }
    root.value = next
    draft.value = initial(legacy())
  }
  function changeIdentity() {
    if (stamp === identityStamp()) return
    stamp = identityStamp()
    persist()
    reset()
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

  async function readSummary() {
    if (!id(root.value) || locked.value) return
    reset(root.value)
    const request = ++sequence
    busy.value = true
    try {
      const { data } = await http.get<never, { data: Summary }>(`${base}/${id(root.value)}/summary`)
      if (!current(request)) return
      if (!data || !own(data, 'quoteId') || id(data.quoteId) !== id(root.value) ||
        !own(data, 'title') || !own(data, 'phase') || !Number.isSafeInteger(data.revision) ||
        !Object.hasOwn(data, 'redactedFields') || !Array.isArray(data.redactedFields)) throw Error()
      summary.value = data.redactedFields.length ? { ...data, net: null, tax: null, gross: null } : data
    } catch {
      if (current(request)) message.value = '报价不可用'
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
      else if (result.data.versionNo === version && result.data.phase === 'SEALED') previous.value = result.data
      else throw Error()
    } catch (error) {
      if (current(request)) {
        reset(root.value)
        message.value = errors[refusal(error).code] ?? '报价不可用'
      }
    } finally { if (current(request)) busy.value = false }
  }

  async function lookup() {
    if (!head.value || locked.value) return
    invalidate()
    const request = ++sequence
    busy.value = true
    message.value = ''
    try {
      const result = await http.post<never, { data: Candidate[] }>(`${base}/${root.value}/candidates`, clone(draft.value),
        { headers: { 'If-Match': head.value.eTag } })
      if (!current(request)) return
      candidates.value = result.data.filter(item => text(item?.label) && Array.isArray(item.body?.lines))
      if (!candidates.value.length) message.value = '没有符合当前条件的候选'
    } catch (error) {
      if (current(request)) message.value = errors[refusal(error).code] ?? '无法读取报价来源'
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
      if (!value || !own(value, 'context') || !id(value.subject?.quoteId) || id(value.subject.quoteId) !== id(root.value)
        || !id(value.subject.lineId) || id(value.subject.lineId) !== id(draft.value.engineeringLineId)
        || !text(value.subject.bodyDigest) || !Number.isFinite(Date.parse(value.expiresAt))) throw Error()
      selected.value = value
    } catch (error) {
      if (current(request)) message.value = errors[refusal(error).code] ?? '来源核对失败，请检查准确版本'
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
      if (!recover && ['TECHNICAL_RETRY', 'LOCK_BUSY', 'TEMPORARILY_PAUSED'].includes(code)) {
        persist({ identityStamp: stamp, command, status: 'RETRY' })
        message.value = '本次已回滚，可用原键重试或修改草稿'
      } else if (!recover && ([400, 403, 404, 412, 422].includes(status) ||
        status === 409 && ['ORIGINAL_OPERATION_INPUT_CONFLICT', 'QUOTE_PHASE_CONFLICT', 'QUOTE_ROOT_EXISTS'].includes(code))) {
        persist()
        if (status === 403 || status === 404) reset()
        message.value = errors[code] ?? '未写入，请检查草稿和当前资格'
      } else {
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

  onMounted(() => {
    window.addEventListener(AUTH_EVENT, changeIdentity)
    window.addEventListener('storage', changeIdentity)
    const stored = sessionStorage.getItem(storage)
    if (!stored) return
    try {
      const intent = JSON.parse(stored) as QuoteIntent
      if (intent.identityStamp !== stamp) { persist(); return }
      if (!validCommand(intent.command) || !['UNKNOWN', 'RETRY'].includes(intent.status)) throw Error()
      pending.value = intent
      if (intent.status === 'UNKNOWN') void send(intent, true)
    } catch { message.value = '恢复记录无效，请核实原操作' }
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
