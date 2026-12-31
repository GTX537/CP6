import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import http from '@/api/http'
import type {
  Action, Candidate, Candidates, Command, LegacyQuote, QuoteBody, QuoteIntent, QuoteReceipt, QuoteReply, Selection, Summary,
} from './formalQuoteContract'
import {
  freezeBasis, historyFor, id, matchesBasis, matchesCommand, sameQuoteRoot, validCandidates, validCommand, validReceipt, validSelection, validSummary,
} from './formalQuoteChecks'

export type { LegacyQuote, QuoteIntent, QuoteReceipt } from './formalQuoteContract'

const storage = 'cp6.qtn.intent.v1'
const base = '/quotations/formal'
const clone = <Value>(value: Value): Value => JSON.parse(JSON.stringify(value))

export function matchesQuote(intent: QuoteIntent, value: QuoteReceipt) {
  return !!intent && Object.hasOwn(intent, 'identityStamp') && !!intent.identityStamp && intent.identityStamp === identityStamp()
    && Object.hasOwn(intent, 'command') && matchesCommand(intent.command, value)
    && (intent.command.action === 'CREATE' || !!intent.basis && matchesBasis(intent.command, intent.basis, value))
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
  const response = (error as { response?: { status?: number; data?: { code?: string | number; message?: string } } })?.response
  return { code: typeof response?.data?.code === 'string' ? response.data.code : '', status: response?.status ?? 0 }
}

const errors: Record<string, string> = {
  SNAPSHOT_SCHEMA_INVALID: '审批快照不合要求，请报价负责人核对来源原件和 256 KiB 上限。不要删减必要凭据。',
  QUOTE_SOURCE_STALE: '来源已变更，请重新核对并送审',
  QUOTE_CONTEXT_STALE: '选择已失效，请重新核对来源',
  QUOTE_NOT_EDITABLE: '本稿已不可编辑，请重新读取当前版',
  QUOTE_PHASE_CONFLICT: '报价阶段已变更，请重新读取当前版',
  QUOTE_ROOT_EXISTS: '报价已存在，请重新读取当前版',
  QUOTE_DECISION_MISMATCH: '审批决定与本稿不符，请重新读取并核对决定',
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

const sourceActions: Partial<Record<Action, string>> = {
  SAVE: '此稿已登记来源，请先核对来源和客户，再用“保存并认领要约”',
  COPY: '此稿已登记来源，请用“预览另号复制”核对新要约号',
  SEAL: '此稿已登记来源，请用“封存已核对来源的报价”',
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
    const original = head.value
    reset(root.value)
    const request = ++sequence
    busy.value = true
    try {
      const { data } = await http.get<never, QuoteReply<Summary>>(`${base}/${id(root.value)}/summary`)
      if (!current(request)) return
      if (!validSummary(data, root.value, original)) throw Error()
      summary.value = data.redactedFields.length ? { ...data, net: null, tax: null, gross: null } : data
    } catch (error) {
      if (current(request)) readFailure(error, '报价内容不一致，请重新读取', true)
    } finally { if (current(request)) busy.value = false }
  }

  async function load(version?: number, expectedOffer?: string) {
    if (!id(root.value) || locked.value) return
    const original = head.value
    const request = ++sequence
    busy.value = true
    message.value = ''
    if (version === undefined) head.value = undefined
    summary.value = undefined
    previous.value = undefined
    try {
      const path = `${base}/${id(root.value)}` + (version === undefined ? '' : `?version=${version}`)
      const result = await http.get<never, QuoteReply<QuoteReceipt>>(path)
      if (!current(request)) return
      if (!validReceipt(result.data, root.value) || result.data.request != null
        || expectedOffer != null && result.data.body.offerKey !== expectedOffer
        || version === undefined && original && !sameQuoteRoot(original, result.data)) throw Error()
      if (version === undefined) show(result.data)
      else {
        const historical = head.value && historyFor(head.value, result.data, version)
        if (!historical) throw Error()
        previous.value = historical
      }
    } catch (error) {
      if (current(request)) readFailure(error, '报价内容不一致，请重新读取', true)
    } finally { if (current(request)) busy.value = false }
  }

  async function lookup() {
    if (!head.value || locked.value) return
    invalidate()
    const request = ++sequence
    busy.value = true
    message.value = ''
    try {
      const result = await http.post<never, QuoteReply<Candidates>>(`${base}/${root.value}/candidates`, clone(draft.value),
        { headers: { 'If-Match': head.value.eTag } })
      if (!current(request)) return
      if (!validCandidates(result.data, head.value, draft.value)) throw Error()
      candidates.value = result.data.items
      if (!candidates.value.length) message.value = '没有符合当前条件的候选'
    } catch (error) {
      if (current(request)) readFailure(error, '报价来源不一致，请重新读取')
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
      const result = await http.post<never, QuoteReply<Selection>>(`${base}/${root.value}/selection`, clone(draft.value),
        { headers: { 'If-Match': head.value.eTag } })
      if (!current(request)) return
      const value = result.data
      if (!validSelection(value, head.value, draft.value)) throw Error()
      selected.value = value
    } catch (error) {
      if (current(request)) readFailure(error, '来源或金额核对失败，请重新读取')
    } finally { if (current(request)) busy.value = false }
  }

  async function send(intent: QuoteIntent, recover = false) {
    if (busy.value || stamp !== identityStamp() || intent.identityStamp !== stamp || !validCommand(intent.command)) return
    const request = ++sequence
    const frozen = clone(intent)
    const command = frozen.command
    const endpoint = ['CREATE', 'COPY'].includes(command.action) ? 'drafts'
      : ['SAVE', 'SUBMIT', 'REVISE', 'WITHDRAW'].includes(command.action) ? 'changes' : 'reviews'
    busy.value = true
    message.value = ''
    try {
      persist({ ...frozen, status: 'UNKNOWN' })
      const response = recover
        ? await http.get<never, QuoteReply<QuoteReceipt>>(`${base}/operations/${command.operationId}`)
        : await http.post<never, QuoteReply<QuoteReceipt>>(`${base}/${endpoint}`, command,
          { headers: command.ifMatch ? { 'If-Match': command.ifMatch } : {} })
      if (!current(request)) return
      if (!matchesQuote(frozen, response.data)) {
        message.value = '返回结果与原稿不符，只能按原键重新读取'
        return
      }
      persist()
      show(response.data)
      message.value = '已读取本次操作的原结果'
    } catch (error) {
      if (!current(request)) return
      const { code, status } = refusal(error)
      const sourceAction = sourceActions[command.action]
      if (!recover && status === 409 && code === 'SOURCE_OFFER_CLAIM_REQUIRED' && sourceAction) {
        persist()
        message.value = sourceAction
      } else if (!recover && (status === 503 && code === 'QUOTE_SOURCE_UNAVAILABLE' ||
        ['TECHNICAL_RETRY', 'LOCK_BUSY', 'TEMPORARILY_PAUSED'].includes(code))) {
        persist({ ...frozen, status: 'RETRY' })
        message.value = errors[code] ?? '本次已回滚，可用原键重试或修改草稿'
      } else if (!recover && ([400, 403, 404, 412, 422].includes(status) ||
        status === 409 && ['ORIGINAL_OPERATION_INPUT_CONFLICT', 'QUOTE_PHASE_CONFLICT', 'QUOTE_ROOT_EXISTS',
          'QUOTE_NOT_EDITABLE', 'QUOTE_DECISION_MISMATCH'].includes(code))) {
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
    const basis = currentHead ? freezeBasis(currentHead, action === 'SAVE' ? selected.value?.sources : undefined) : undefined
    return send({ identityStamp: stamp, status: 'UNKNOWN', command, basis })
  }

  function restore() {
    const stored = sessionStorage.getItem(slot())
    if (!stored) return
    try {
      const intent = JSON.parse(stored) as QuoteIntent
      if (intent.identityStamp !== stamp) { persist(); return }
      if (intent.command?.legacyNo && intent.command.legacyNo !== legacy().qtnNo) return
      if (!validCommand(intent.command) || !['UNKNOWN', 'RETRY'].includes(intent.status)) throw Error()
      // 旧记录没有发出时的原稿，不能从返回值反向补齐，也不能重发未知命令。
      if (intent.command.action !== 'CREATE' && !intent.basis) intent.status = 'UNKNOWN'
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
