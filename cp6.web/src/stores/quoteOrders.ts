import { computed, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import { AUTH_EVENT } from '@/auth/identity'
import http from '@/api/http'
import { usePermissionStore } from '@/stores/permission'
import { id, same, validReceipt } from '@/views/erp/quote/formalQuoteChecks'
import { quoteOwner, useQuoteIdentity } from '@/views/erp/quote/quoteDocument'
import { validControl, validCurrent, type AcceptanceCurrent, type QuoteControl } from '@/views/erp/quote/quoteAcceptance'
import { noStore, transformResponse } from '@/views/erp/quote/quoteDownload'
import type { QuoteReceipt, QuoteReply } from '@/views/erp/quote/formalQuoteContract'
import { eqId, matchesOrder, sameIntent, validOrder, validOrderCommand, validOrderIntent,
  type IntentLine, type OrderAction, type OrderBody, type OrderCommand, type OrderIntent, type OrderPreview,
  type OrderReply, type QuoteOrder } from '@/views/erp/quote/quoteOrderChecks'

const storageError = '本机存储不可用或原件不完整，请恢复存储后重新打开，未确认前不要换号'
const lockError = '浏览器锁不可用，请在支持页面锁的安全浏览器重开后查原号'
const unknown = '未核实提交结果，请按原号查回。仍未查到时，请平台核提交、报价核分配、销售核原单'
const stale = '报价、意图或计划已变化，请刷新意图，重新预览并确认整份计划'
const released = '已作废，请用新意图重做'
const conflict = '原编号与已登记内容冲突，请原经办人查回原请求并交负责人核对'
const hints: Record<string, string> = {
  QUOTE_ORDER_CREATED_BY_OTHER: '其他经办人已建单，请刷新意图核对作废状态并联系原经办人，不要换号重建',
  QUOTE_INTENT_CONFLICT: '该业务引用已用于不同的版本或行，请核对原意图。新业务另取引用',
  QUOTE_INTENT_NOT_PREPARED: '意图已办，请刷新意图，核对原单或另取新引用',
  QUOTE_ORDER_SOURCE_CONFLICT: '该意图已建单，请原经办人按原编号查询，不要重新建单',
  QUOTE_ALLOCATION_EXCEEDED: '剩余数量不足，请销售核对已占用区间，重新准备或预览',
  QUOTE_EXPIRED: '报价已到期，请报价经办人重新协商并取得客户接受',
  QUOTE_MAPPING_EXPIRED: '客户关系已过期，请客户档案负责人续证，再由有客户决定权限的经办人选择新证明',
  QUOTE_MAPPING_RENEWAL_EXPIRED: '所选续证已到期，请客户档案负责人更新证明并重新预览',
  QUOTE_COMMAND_INVALID: '请核对业务引用、组织和原编号。只有受理报价可带续证',
  QUOTE_NOT_ACCEPTED: '本版尚未接受，请报价经办人核对客户决定',
  QUOTE_PREVIEW_ALLOCATION_CHANGED: stale, QUOTE_SALES_CREATION_CHANGED: stale,
  QUOTE_PREVIEW_RENEWAL_CHANGED: stale, CUSTOMER_EVIDENCE_CHANGED: stale, QUOTE_STALE: stale,
  PRECONDITION_REQUIRED: '缺少版本标签，请重新读取意图和报价控制，再预览确认',
}
const unavailable = '当前无法读取，请原经办人核实身份、组织和读权后查原号'
const retry = '本次已证回滚，可按原号原文重试或修改后另办'
const rootPath = '/main/v1/quotations/'
const config = { transformResponse, handleErrorLocally: true }
const original = async (key: string) => (await http.get<never, QuoteReply<OrderReply>>(rootPath + 'commands/' + key, config)).data
function route(c: OrderCommand) {
  const base = rootPath + c.root
  if (c.action === 'CANCEL_INTENT') return base + '/order-intents/' + c.intent!.orderIntentId + '/cancel'
  const version = base + '/versions/' + c.version
  return version + (c.action === 'PREPARE_INTENT' ? '/order-intents' :
    c.action === 'ORDER_SOURCE_PREVIEW' ? '/order-source-preview' : '/order-source-requests')
}
function lostRead(error: unknown) {
  const status = (error as { response?: { status?: number } })?.response?.status
  return status === 401 || status === 403 || status === 404
}
export function orderFailure(error: unknown, c: OrderCommand, priorUnknown: boolean) {
  const r = (error as { response?: { status: number; headers?: Record<string, unknown>
    data?: { code?: string; commandKey?: string; noEffectProven?: boolean } } })?.response
  const keep = (message = unknown) => ({ resolution: 'KEEP', message } as const)
  if (!r || !noStore(r.headers?.['cache-control']) || !r.data || !Object.hasOwn(r.data, 'code')) return keep()
  if ([401, 403, 404].includes(r.status)) return keep(unavailable)
  const code = r.data.code
  if (!code || typeof code !== 'string' || r.data.commandKey != null && !eqId(r.data.commandKey, c.key)) return keep()
  if (code === 'COMMAND_KEY_REUSED') return keep(conflict)
  if (priorUnknown || ['OPERATIONS_OUTCOME_UNKNOWN', 'LOCK_BUSY', 'TEMPORARILY_PAUSED'].includes(code)) return keep()
  if (r.status === 503 && r.data.noEffectProven === true && eqId(r.data.commandKey, c.key))
    return { resolution: 'RETRY', message: retry } as const
  if (r.headers?.['retry-after'] || ['LOCK_BUSY', 'TEMPORARILY_PAUSED', 'TECHNICAL_RETRY'].includes(code)) return keep()
  if (![400, 409, 412, 422, 428].includes(r.status)) return keep()
  if ((r.status === 409 || r.status === 422) && !hints[code] && r.data.noEffectProven !== true) return keep()
  return { resolution: 'REFUSED', message: hints[code] ?? (r.status === 412 ? stale : '请报价经办人核对来源和数量，再取新预览') } as const
}

export function useQuoteOrders(getHead: () => QuoteReceipt) {
  const rights = usePermissionStore()
  const { identityStamp, blocked } = useQuoteIdentity()
  const login = identityStamp()
  const owner = quoteOwner(getHead())
  const root = id(getHead().quoteId)!
  const base = rootPath + root
  const prefix = 'cp6.quote.orders.v1/' + owner + '/' + root + '/'
  const pendingPrefix = prefix + 'pending/'
  const historyPrefix = prefix + 'order/'
  const revisionKey = prefix + 'revision'
  const visible = ref(true), busy = ref(false), message = ref(''), needsRead = ref(false)
  const reference = ref(''), organization = ref(''), renewal = ref(''), reason = ref(''), lookup = ref('')
  const quantities = ref<Record<string, string>>({})
  const intent = shallowRef<OrderIntent>(), preview = shallowRef<OrderPreview>(), order = shallowRef<QuoteOrder>()
  const confirmed = ref(false), showSales = ref(false)
  // 确定回滚的原号可以保留，但发送资格只属于当前未改动的编辑上下文。
  const retryKey = ref('')
  const pending = shallowRef<OrderCommand[]>([])
  const history = shallowRef<{ key: string; intent: string; version: number }[]>([])
  const can = (action: string) => rights.has('erp-quotation:' + action)
  const canRead = computed(() => can('order-source.read') && !!root && !!owner && visible.value && !blocked.value)
  const canPrepare = computed(() => can('order-source.prepare') && can('command.read'))
  const canPreview = computed(() => canPrepare.value && can('order-source.preview') && rights.has('erp-order:add'))
  const canRenew = computed(() => can('customer.decide'))
  const lines = computed<IntentLine[]>(() => (getHead().body.lines ?? []).flatMap(l => {
    const value = quantities.value[l.lineId]
    return value && l.unit ? [{ lineId: l.lineId, requestedQuantity: value, unit: l.unit }] : []
  }))
  let seq = 0
  const active = (n: number) => n === seq && visible.value && !!login && login === identityStamp() &&
    quoteOwner(getHead()) === owner && id(getHead().quoteId) === root && !blocked.value
  function clearPlan() {
    preview.value = undefined
    confirmed.value = false
  }
  function replace(i?: OrderIntent) {
    retryKey.value = ''
    clearPlan()
    intent.value = i
    showSales.value = false
    order.value = undefined
    reason.value = organization.value = renewal.value = ''
    lookup.value = i?.orderIntentId ?? ''
  }
  function reset() {
    seq++
    busy.value = false
    replace()
    message.value = reference.value = ''
    quantities.value = Object.fromEntries((getHead().body.lines ?? []).map(l => [l.lineId, l.quantity ?? '']))
  }
  function hide() {
    reset()
    quantities.value = {}
    pending.value = []
    history.value = []
    visible.value = false
  }
  function identityChanged() { if (login !== identityStamp() || !login || quoteOwner(getHead()) !== owner) hide() }
  function withdraw() {
    replace()
    reference.value = ''
    quantities.value = {}
    needsRead.value = true
    message.value = unavailable
  }
  const slot = (c: OrderCommand) => pendingPrefix + c.key
  function load() {
    const records: OrderCommand[] = [], prior: typeof history.value = []
    for (let i = 0; i < localStorage.length; i++) {
      const address = localStorage.key(i)
      if (address?.startsWith(pendingPrefix)) {
        const c: OrderCommand = JSON.parse(localStorage.getItem(address)!)
        if (!validOrderCommand(c) || c.identityStamp !== owner || c.root !== root || slot(c) !== address) throw Error(storageError)
        records.push(c)
      } else if (address?.startsWith(historyPrefix)) {
        const v = JSON.parse(localStorage.getItem(address)!)
        if (v && id(v.key) && id(v.intent) && address === historyPrefix + v.intent && Number.isSafeInteger(v.version))
          prior.push(v)
      }
    }
    pending.value = records
    history.value = prior
    return records
  }
  function save(c: OrderCommand) {
    const raw = JSON.stringify(c)
    localStorage.setItem(slot(c), raw)
    if (localStorage.getItem(slot(c)) !== raw) throw Error(storageError)
    load()
  }
  function matchesSlot(c: OrderCommand) { return localStorage.getItem(slot(c)) === JSON.stringify(c) }
  function remove(c: OrderCommand) {
    if (!matchesSlot(c)) return false
    localStorage.setItem(revisionKey, c.key)
    localStorage.removeItem(slot(c))
    load()
    return true
  }
  function changed(e: StorageEvent) {
    identityChanged()
    if (!visible.value || e.key != null && !e.key.startsWith(prefix)) return
    seq++
    busy.value = false
    replace()
    try { load(); message.value = '另一窗口已办理，请查原号或刷新意图' }
    catch { message.value = storageError }
  }
  async function run(work: (n: number) => Promise<void>) {
    if (busy.value || !canRead.value || !active(seq)) return
    const n = ++seq
    busy.value = true
    message.value = ''
    try { await work(n) }
    catch (e) {
      if (!active(n)) return
      if (lostRead(e)) { withdraw(); return }
      message.value = e instanceof DOMException ? storageError :
        e instanceof Error && [lockError, storageError, stale, unknown, unavailable, released].includes(e.message)
          ? e.message : '查询失败，请检查连接和当前权限后再次查回'
    } finally { if (n === seq) busy.value = false }
  }
  async function locked(work: () => Promise<void>, read = false) {
    if (!navigator.locks) throw Error(lockError)
    if (read) await navigator.locks.request(prefix, { ifAvailable: true }, async l => { if (l) await work() })
    else await navigator.locks.request(prefix, work)
  }
  async function readIntent(target: string) {
    if (!id(target)) throw Error(stale)
    const r = (await http.get<never, QuoteReply<OrderIntent>>(base + '/order-intents/' + id(target), config)).data
    if (!validOrderIntent(r) || !eqId(r.orderIntentId, target) || !eqId(r.quoteId, root) ||
        r.state === 'COMMITTED' && typeof r.released !== 'boolean') throw Error(unknown)
    return r
  }
  function applyIntent(i: OrderIntent) {
    replace(i)
    message.value = i.released ? released : i.state === 'COMMITTED' ? '已经建单，请原经办人查原号，不要重复提交' :
      i.state === 'CANCELLED' ? '已撤销准备，新的业务请另取引用' : '已准备，尚未占量。请选择销售组织并预览'
  }
  function refresh() {
    const target = lookup.value
    return run(async n => {
      replace()
      lookup.value = target
      const latest = await readIntent(target)
      if (active(n) && target === lookup.value) applyIntent(latest)
    })
  }
  async function sealFor(version: number, force = false) {
    const head = getHead()
    if (!force && head.phase === 'SEALED' && version === head.versionNo) return head
    const v = (await http.get<never, QuoteReply<QuoteReceipt>>('/quotations/formal/' + root + '?version=' + version, config)).data
    if (!validReceipt(v, root) || v.phase !== 'SEALED' || v.versionNo !== version || quoteOwner(v) !== owner || v.request != null)
      throw Error(stale)
    return v
  }
  function reopen() {
    if (!needsRead.value) return reset()
    return run(async n => {
      const head = getHead()
      const fresh = await sealFor(head.versionNo, true)
      if (!active(n)) return
      if (fresh.versionDigest !== head.versionDigest || fresh.eTag !== head.eTag) throw Error(stale)
      await status(fresh, false)
      if (!active(n)) return
      needsRead.value = false
      reset()
      load()
    })
  }
  async function status(head: QuoteReceipt, cancel: boolean) {
    const body = { versionNo: head.versionNo }
    if (cancel) {
      const result = (await http.post<never, QuoteReply<QuoteControl>>(base + '/history/query?includeControl=true', body, config)).data
      if (!validControl(result, head)) throw Error(stale)
      return { controlTag: result.eTag, fact: undefined }
    }
    const result = (await http.post<never, QuoteReply<AcceptanceCurrent>>(base + '/readiness/query', body, config)).data
    if (!validCurrent(result, head) || result.knowledge !== 'KNOWN' || !result.fact || !result.controlTag) throw Error(stale)
    return { controlTag: result.controlTag, fact: result.fact }
  }
  async function display(c: OrderCommand, r: OrderReply, n: number, direct: boolean) {
    const seal = await sealFor(c.version, needsRead.value)
    if (!active(n) || !matchesSlot(c) || !matchesOrder(c, r, seal)) throw Error(unknown)
    if (r.order || r.intent.state === 'COMMITTED') {
      const latest = await readIntent(r.intent.orderIntentId)
      if (!active(n) || !matchesSlot(c) || !sameIntent(r.intent, latest) || latest.state !== 'COMMITTED') throw Error(unknown)
      applyIntent(latest)
      if (!latest.released && r.order) { order.value = r.order; message.value = '销售草稿已创建，请核对交期和收货资料' }
    } else if (r.preview && direct && c.version === getHead().versionNo) {
      clearPlan()
      intent.value = r.intent
      lookup.value = r.intent.orderIntentId
      preview.value = r.preview
      message.value = '预览尚未占量，请核对全部原行和金额'
    } else {
      applyIntent(r.intent)
      if (r.preview) message.value = '已查回历史预览，请重新预览后再确认'
    }
    if (needsRead.value && seal.versionNo === getHead().versionNo && seal.eTag === getHead().eTag &&
        seal.versionDigest === getHead().versionDigest) needsRead.value = false
    const finish = async () => {
      if (!active(n) || !matchesSlot(c)) return
      if (r.order) localStorage.setItem(historyPrefix + r.intent.orderIntentId,
        JSON.stringify({ key: r.commandKey, intent: r.intent.orderIntentId, version: c.version }))
      remove(c)
    }
    if (direct) await finish()
    else await locked(finish, true)
  }
  function recover(c: OrderCommand) {
    return run(async n => {
      if (!matchesSlot(c)) { load(); return }
      const result = await original(c.key)
      if (active(n)) await display(c, result, n, false)
    })
  }
  function readHistory(item: typeof history.value[number]) {
    return run(async n => {
      replace()
      const r = await original(item.key)
      const seal = await sealFor(item.version)
      if (!active(n)) return
      if (!r || !eqId(item.key, r.commandKey) || r.action !== 'ORDER_SOURCE_REQUEST' || !r.order ||
          !validOrder(r.order, seal) || !validOrderIntent(r.intent) || r.intent.state !== 'COMMITTED' ||
          !eqId(item.intent, r.intent.orderIntentId) || !eqId(item.intent, r.order.source.orderIntentId)) throw Error(unknown)
      const latest = await readIntent(item.intent)
      if (!active(n) || !sameIntent(latest, r.intent) || latest.state !== 'COMMITTED') throw Error(unknown)
      applyIntent(latest)
      if (!latest.released) { order.value = r.order; message.value = '已按原号核实销售草稿' }
    })
  }
  async function send(c: OrderCommand, n: number, previous?: OrderCommand) {
    const headers = { 'If-Match': c.controlTag, 'Idempotency-Key': c.key,
      ...(c.intentTag ? { 'X-Intent-If-Match': c.intentTag } : {}) }
    save(c)
    if (!active(n) || !matchesSlot(c)) return
    let reply: OrderReply
    try { reply = (await http.post<never, QuoteReply<OrderReply>>(route(c), c.body, { ...config, headers })).data }
    catch (e) {
      if (!active(n) || !matchesSlot(c)) return
      if (lostRead(e)) { withdraw(); return }
      const failure = orderFailure(e, c, previous?.status === 'UNKNOWN')
      message.value = failure.message
      if (failure.resolution === 'RETRY') {
        save({ ...c, status: 'RETRY' })
        retryKey.value = c.key
      }
      if (failure.resolution === 'REFUSED') {
        remove(c)
        clearPlan()
        if (c.intent && failure.message === hints.QUOTE_ORDER_CREATED_BY_OTHER) {
          const latest = await readIntent(c.intent.orderIntentId)
          if (active(n)) applyIntent(latest)
        }
      }
      return
    }
    if (active(n) && matchesSlot(c)) await display(c, reply, n, true)
  }
  function submit(action: OrderAction, body: OrderBody, retrying?: OrderCommand) {
    const i = intent.value, p = preview.value
    const create = action === 'ORDER_SOURCE_REQUEST', cancel = action === 'CANCEL_INTENT'
    const allowed = () => !needsRead.value && canPrepare.value &&
      (!(create || action === 'ORDER_SOURCE_PREVIEW') || canPreview.value) && (!renewal.value || canRenew.value) &&
      (!retrying || retryKey.value === retrying.key)
    if (!allowed() || create && (!confirmed.value || !p)) return
    return run(async n => {
      const before = localStorage.getItem(revisionKey)
      await locked(async () => {
        if (!active(n) || !allowed()) return
        if (localStorage.getItem(revisionKey) !== before) { load(); clearPlan(); throw Error(stale) }
        const records = load()
        if (retrying && (!matchesSlot(retrying) || retrying.status !== 'RETRY')) return
        if (records.some(c => c.key !== retrying?.key && ('clientIntentRef' in body ?
            'clientIntentRef' in c.body && c.body.clientIntentRef === body.clientIntentRef :
            !!i && eqId(c.intent?.orderIntentId, i.orderIntentId)))) { message.value = unknown; return }
        const version = i?.versionNo ?? getHead().versionNo
        const head = await sealFor(version)
        const fresh = await status(head, cancel).catch(error => {
          if (active(n)) clearPlan()
          throw error
        })
        if (!active(n)) return
        if (i) {
          const latest = await readIntent(i.orderIntentId)
          if (!active(n)) return
          if (!sameIntent(i, latest)) throw Error(unknown)
          if (latest.state !== 'PREPARED') { applyIntent(latest); return }
        }
        if (create && (!p || !confirmed.value || preview.value !== p || Date.parse(p.validUntil) <= Date.now() ||
            fresh.controlTag !== p.controlTag || fresh.fact?.digest !== p.factDigest)) { clearPlan(); throw Error(stale) }
        const c: OrderCommand = retrying ? { ...retrying, status: 'UNKNOWN' } : {
          action, root, version, key: crypto.randomUUID(), body, controlTag: fresh.controlTag,
          status: 'UNKNOWN', sent: true, identityStamp: owner, seal: head.versionDigest!,
          ...(i ? { intent: i } : {}), ...(create || cancel ? { intentTag: i?.eTag } : {}),
          ...(create || action === 'ORDER_SOURCE_PREVIEW' ? { fact: fresh.fact } : {}),
          ...(create ? { preview: p, renewal: id(renewal.value) ?? undefined } : {}),
        }
        if (!validOrderCommand(c, head) || c.controlTag !== fresh.controlTag || c.fact && !same(c.fact, fresh.fact) ||
            retrying && (!matchesSlot(retrying) || retrying.intent && (!i || !sameIntent(retrying.intent, i)))) throw Error(stale)
        if (active(n) && allowed()) await send(c, n, retrying)
      })
    })
  }
  function prepare() { return submit('PREPARE_INTENT', { clientIntentRef: reference.value, lines: lines.value }) }
  function plan() {
    const i = intent.value
    if (!i || i.state !== 'PREPARED' || renewal.value && !id(renewal.value)) return
    clearPlan()
    return submit('ORDER_SOURCE_PREVIEW', { orderIntentId: i.orderIntentId, salesOrganization: organization.value,
      ...(renewal.value ? { mappingRenewalId: id(renewal.value) } : {}) })
  }
  function create() {
    if (intent.value && preview.value) return submit('ORDER_SOURCE_REQUEST',
      { orderIntentId: intent.value.orderIntentId, planId: preview.value.planId })
  }
  function cancel() { if (intent.value?.state === 'PREPARED') return submit('CANCEL_INTENT', { reason: reason.value }) }
  function repeat(c: OrderCommand) {
    if (retryKey.value !== c.key || c.status !== 'RETRY' || c.version !== getHead().versionNo || c.action === 'ORDER_SOURCE_REQUEST' &&
        (!confirmed.value || !same(c.preview, preview.value))) return
    return submit(c.action, c.body, c)
  }
  function modify(c: OrderCommand) {
    return run(n => locked(async () => {
      if (active(n) && c.status === 'RETRY' && matchesSlot(c)) {
        remove(c)
        clearPlan()
        message.value = '原请求已证回滚，请重新核对并办理'
      }
    }))
  }
  watch([organization, renewal], clearPlan, { flush: 'sync' })
  watch([reference, quantities, organization, renewal, reason, lookup, confirmed], () => {
    if (retryKey.value) message.value = ''
    retryKey.value = ''
  }, { deep: true, flush: 'sync' })
  watch(() => getHead().eTag, reset, { flush: 'sync' })
  watch(() => quoteOwner(getHead()), identityChanged, { flush: 'sync' })
  watch(canRead, allowed => {
    if (!allowed && visible.value) { seq++; busy.value = false; withdraw() }
  }, { flush: 'sync' })
  watch([canPrepare, canPreview, canRenew], () => { retryKey.value = ''; clearPlan() }, { flush: 'sync' })
  onMounted(() => {
    reset()
    identityChanged()
    window.addEventListener(AUTH_EVENT, identityChanged)
    window.addEventListener('storage', changed)
    if (!canRead.value) return
    try {
      const first = load().find(c => c.status === 'UNKNOWN')
      if (first) void recover(first)
    } catch { message.value = storageError }
  })
  onBeforeUnmount(() => {
    hide()
    window.removeEventListener(AUTH_EVENT, identityChanged)
    window.removeEventListener('storage', changed)
  })
  return { rights, visible, blocked, busy, message, reference, organization, renewal, reason, lookup, quantities, lines,
    intent, preview, order, confirmed, showSales, retryKey, pending, history, canRead, canPrepare, canPreview, canRenew,
    prepare, plan, create, cancel, refresh, recover, readHistory, repeat, modify, reset, needsRead, reopen }
}
