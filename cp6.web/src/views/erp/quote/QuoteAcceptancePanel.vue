<template>
  <p v-if="blocked" role="alert">{{ t(storageError) }}</p>
  <section v-else-if="visible" class="acceptance" :aria-label="t('客户整版接受')">
    <header>
      <h4>{{ t('客户整版接受') }} · {{ t('版本') }} {{ head.versionNo }}</h4>
      <div class="actions">
        <button type="button" data-accept-current :disabled="busy" @click="refresh">{{ t('核对当前状态') }}</button>
        <button type="button" data-accept-history :disabled="busy" @click="history">{{ t('查看接受历史') }}</button>
      </div>
    </header>
    <p v-if="head.phase !== 'SEALED'">
      {{ t('仅办理当前已签发版本') }} {{ head.versionNo }}{{ t('，后继工作稿不在本次接受范围内。') }}
    </p>
    <p v-if="currentRead?.knowledge === 'KNOWN'" data-accept-known>
      {{ t('当前接受有效') }} · {{ t('事实修订') }} {{ currentRead.fact?.revision }} · {{ currentRead.observedAt }}
    </p>
    <p v-else>{{ t('当前接受状态未确认') }}</p>
    <p v-if="historical" data-accept-record>
      {{ t('历史决定') }} <code>{{ historical.decisionId }}</code> · {{ t('登记时间') }} {{ historical.recordedAt }}
      · {{ t('客户答复时间') }} {{ historical.request.evidence.occurredAt }}
    </p>
    <p v-if="result" data-accept-result>
      {{ t('已登记整版接受') }} · {{ t('版本') }} {{ result.versionNo }} · {{ t('决定编号') }}
      <code>{{ result.decisionId }}</code> · {{ t('登记时间') }} {{ result.recordedAt }}
    </p>
    <template v-if="pending">
      <p>{{ t('原操作编号') }} <code>{{ pending.key }}</code> · {{ t('版本') }} {{ pending.version }}</p>
      <div class="actions">
        <button type="button" data-accept-recover :disabled="busy" @click="recover">{{ t('查回接受结果') }}</button>
        <button type="button" data-accept-check :disabled="busy" @click="inspect">{{ t('核对原请求') }}</button>
        <button v-if="retryable" type="button" data-accept-retry :disabled="busy" @click="resolve('retry')">
          {{ t('按原编号重试') }}
        </button>
        <button v-if="terminal" type="button" data-accept-end :disabled="busy" @click="resolve('end')">
          {{ t('再次核对并结束原请求') }}
        </button>
      </div>
    </template>
    <template v-else-if="head.versionNo > 0 && !result && currentRead?.knowledge !== 'KNOWN'">
      <p>{{ t('仅登记客户对已签发整版报价的答复，不创建订单，不占用数量。') }}</p>
      <div class="actions">
        <label>{{ t('客户证据编号') }}
          <input v-model.trim="evidenceId" data-evidence-id maxlength="36" :disabled="busy" autocomplete="off">
        </label>
        <button type="button" data-evidence-query :disabled="busy || !id(evidenceId)" @click="lookup">
          {{ t('查询客户证据') }}
        </button>
      </div>
      <template v-if="read">
        <dl>
          <dt>{{ t('签发文件') }}</dt><dd>{{ read.evidence.basis.document.offerKey }} · {{ read.evidence.basis.document.documentId }}</dd>
          <dt>{{ t('客户代表') }}</dt><dd>{{ read.evidence.customerActor }}</dd>
          <dt>{{ t('答复时间') }}</dt><dd>{{ read.evidence.occurredAt }}</dd>
          <dt>{{ t('整版净额') }}</dt><dd>{{ read.evidence.basis.document.net }} {{ read.evidence.basis.document.currency }}</dd>
        </dl>
        <div class="actions">
          <label>{{ t('关系续证编号（有受理来源且原证明已过期时填写）') }}
            <input v-model.trim="renewal" data-renewal-id maxlength="36" :disabled="busy" autocomplete="off">
          </label>
          <button type="button" data-accept-preview :disabled="busy || (!!renewal && !id(renewal))" @click="preview">
            {{ t('预览整版接受') }}
          </button>
        </div>
      </template>
      <div v-if="plan" class="confirmation">
        <p>{{ t('请核对客户答复与整版文件，部分接受或修改条件需重新协商。') }}</p>
        <p>{{ t('预览有效至') }} {{ plan.expiresAt }}</p>
        <button type="button" data-accept-submit :disabled="busy" @click="submit">{{ t('确认登记整版接受') }}</button>
      </div>
    </template>
    <p v-if="message" role="status">{{ t(message) }}</p>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT } from '@/auth/identity'
import http from '@/api/http'
import { historyFor, id, same, validReceipt } from './formalQuoteChecks'
import type { QuoteReceipt, QuoteReply } from './formalQuoteContract'
import { quoteOwner, useQuoteIdentity, validPublic, type PublicDocument } from './quoteDocument'
import { noStore, transformResponse } from './quoteDownload'
import {
  matchesAttempt, matchesReceipt, validCurrent, validHistory, validPending, validPlan, validRead,
  type Acceptance, type AcceptanceCheck, type AcceptanceCurrent, type AcceptancePlan, type EvidenceRead, type PendingAcceptance,
} from './quoteAcceptance'

const props = defineProps<{ head: QuoteReceipt }>()
const { t } = useI18n()
const { identityStamp, blocked } = useQuoteIdentity()
const login = identityStamp()
const owner = computed(() => quoteOwner(props.head))
const root = () => id(props.head.quoteId) ?? ''
const slot = () => 'cp6.quote.acceptance.v1/' + owner.value + '/' + root()
const base = () => '/main/v1/quotations/' + root()
const version = (n = props.head.versionNo) => base() + '/versions/' + n
const submitPath = (i: PendingAcceptance) => version(i.version) + '/customer-decisions'
const config = (i: PendingAcceptance) => ({ headers: { 'If-Match': i.tag, 'Idempotency-Key': i.key }, transformResponse })
const clone = <T,>(v: T): T => JSON.parse(JSON.stringify(v))
const visible = ref(false)
const busy = ref(false)
const evidenceId = ref('')
const renewal = ref('')
const read = ref<EvidenceRead>()
const plan = ref<AcceptancePlan>()
const pending = ref<PendingAcceptance>()
const result = ref<Acceptance>()
const historical = ref<Acceptance>()
const currentRead = ref<AcceptanceCurrent>()
const message = ref('')
const retryable = ref(false)
const terminal = ref(false)
const storageError = '本机存档不可用，请恢复浏览器存储并刷新后核对原编号'
const lockError = '无法取得页面锁，请在支持页面锁的安全浏览器中稍后再试'
const verifyError = '核对失败，请保留原编号并稍后查回'
const uncertain = '接受结果未确认，请按原编号查回'
const reasons: Record<string, string> = {
  QUOTE_EXPIRED: '报价已过期，不能再登记接受',
  QUOTE_NOT_ISSUED: '请先核对该版报价的正式签发情况',
  QUOTE_REISSUE_REQUIRED: '无法证明原签发内容，请重新签发',
  QUOTE_ALREADY_ACCEPTED: '已登记过接受，请核对当前状态',
  QUOTE_STALE: '报价版本已改变，请重新读取',
  QUOTE_SOURCE_STALE: '报价来源已变化，请重新核对',
  ACCEPTANCE_PLAN_CHANGED: '接受预览已变化，请重新核对证据',
  ACCEPTANCE_PLAN_EXPIRED: '接受预览已过期，请再次核对后结束原请求',
  ACCEPTANCE_PLAN_SUPERSEDED: '报价已有后继版本或决定，请再次核对后结束原请求',
  CUSTOMER_EVIDENCE_UNAVAILABLE: '客户证据来源暂不可用，请稍后再查',
  CUSTOMER_EVIDENCE_CHANGED: '客户证据已变化，请重新查询',
  ACCEPTANCE_EVIDENCE_REQUIRED: '请提供有权代表客户的真实答复',
  EVIDENCE_DOCUMENT_MISMATCH: '客户证据与正式文件不一致，请核对签发版本',
  PARTIAL_ACCEPTANCE_REQUIRES_NEW_VERSION: '部分接受或改变条件需协商新版',
  OWNER_PARTICIPANT_UNPROVEN: '请核对当前客户关系，原证明已过期时请明确选择续证',
  QUOTE_RATE_CHANGED: '原汇率版本已不适用，请重新核对报价',
  BP_FROZEN: '客户已冻结，暂不能登记接受',
  COMMAND_KEY_REUSED: '编号已用于其他请求，请核对原件',
  TECHNICAL_RETRY: '本次未提交，请核对后按原编号重试',
  RESOURCE_NOT_FOUND: '请核对报价、客户证据和当前权限',
}
let sequence = 0
let alive = true
const active = (seq: number) => alive && visible.value && !!login && login === identityStamp() && seq === sequence
function invalidate() {
  sequence++
  busy.value = retryable.value = terminal.value = false
  message.value = ''
  plan.value = undefined
}
function conceal() {
  historical.value = result.value = currentRead.value = read.value = plan.value = undefined
  retryable.value = terminal.value = false
}
function load() {
  const value = localStorage.getItem(slot())
  if (value == null) return
  const i = JSON.parse(value) as PendingAcceptance
  if (!validPending(i, props.head)) throw Error(storageError)
  return i
}
function sync() {
  invalidate()
  conceal()
  evidenceId.value = renewal.value = ''
  pending.value = undefined
  visible.value = !!owner.value && !!root() && !!login && login === identityStamp()
  if (visible.value) {
    try { pending.value = load() } catch { blocked.value = true; visible.value = false }
  }
}
function unchanged(i?: PendingAcceptance) {
  const saved = load()
  if (!saved && !i || saved && i && validPending(i, props.head) && same(i, saved)) return true
  sync()
  return false
}
function storageChanged(event: StorageEvent) {
  if (!event.key || event.key === slot() || login !== identityStamp()) sync()
}
watch(evidenceId, () => { invalidate(); read.value = undefined }, { flush: 'sync' })
watch(renewal, invalidate, { flush: 'sync' })
watch([root, owner, () => props.head.versionNo, () => props.head.eTag, () => props.head.phase], sync, { flush: 'sync' })
onMounted(() => { sync(); window.addEventListener(AUTH_EVENT, sync); window.addEventListener('storage', storageChanged) })
onBeforeUnmount(() => {
  alive = false
  sequence++
  window.removeEventListener(AUTH_EVENT, sync)
  window.removeEventListener('storage', storageChanged)
})
function failure(error: unknown) {
  const r = (error as { response?: { status: number; headers?: Record<string, unknown>
    data?: { code?: string | number; message?: string; commandKey?: string; noEffectProven?: boolean } } })?.response
  if (!r?.data || !noStore(r.headers?.['cache-control']) || !Object.hasOwn(r.data, 'code')) return
  const code = r.status === 404 && r.data.code === 404 && r.data.message === 'RESOURCE_NOT_FOUND' ? r.data.message : r.data.code
  if (typeof code === 'string' && code.trim()) return { code, status: r.status, data: r.data }
}
function explain(error: unknown, fallback: string) {
  const f = failure(error)
  const status = (error as { response?: { status?: number } })?.response?.status
  if (status === 404 || status === 403 || status === 401) conceal()
  message.value = f && Object.hasOwn(reasons, f.code) ? reasons[f.code]! : fallback
}
async function run(work: (seq: number) => Promise<void>) {
  if (busy.value || !active(sequence)) return
  const seq = ++sequence
  busy.value = true
  message.value = ''
  try { await work(seq) }
  catch (error) {
    if (!active(seq)) return
    if (error instanceof DOMException || error instanceof SyntaxError || error instanceof Error && error.message === storageError) {
      blocked.value = true
      conceal()
    } else explain(error, pending.value ? verifyError : '查询失败，请稍后重新核对')
  } finally { if (active(seq)) busy.value = false }
}
async function locked(seq: number, work: () => Promise<void>) {
  if (!navigator.locks) { message.value = lockError; return }
  let entered = false
  try {
    await navigator.locks.request(slot(), async () => {
      if (!active(seq)) return
      entered = true
      await work()
    })
  } catch (error) {
    if (entered) throw error
    if (active(seq)) message.value = lockError
  }
}
async function fetchEvidence(seq: number) {
  const selected = id(evidenceId.value)
  if (!selected) return
  const n = props.head.versionNo
  let seal = props.head
  if (seal.phase !== 'SEALED') {
    // 工作稿沿用上一封存版号，客户、币种和合计必须取该版原件。
    const { data } = await http.get<never, QuoteReply<QuoteReceipt>>(
      '/quotations/formal/' + root() + '?version=' + n, { transformResponse })
    if (!active(seq) || !unchanged()) return
    if (!validReceipt(data, root()) || data.request != null || quoteOwner(data) !== owner.value ||
        !historyFor(seal, data, n) || data.revision >= seal.revision) throw Error()
    seal = data
  }
  const doc = (await http.get<never, QuoteReply<PublicDocument>>(version() + '/document', { transformResponse })).data
  if (!active(seq) || !unchanged()) return
  if (!validPublic(doc, root(), n)) throw Error()
  const v = (await http.post<never, QuoteReply<EvidenceRead>>(base() + '/customer-evidence/query',
    { versionNo: n, evidenceId: selected }, { transformResponse })).data
  if (!active(seq) || !unchanged()) return
  if (!validRead(v, seal, doc, selected)) throw Error()
  return v
}
function lookup() {
  return run(async seq => {
    read.value = plan.value = undefined
    const v = await fetchEvidence(seq)
    if (active(seq) && v) read.value = v
  })
}
function preview() {
  const v = read.value
  if (!v || pending.value || renewal.value && !id(renewal.value)) return
  return run(async seq => {
    plan.value = undefined
    const p = (await http.post<never, QuoteReply<AcceptancePlan>>(version() + '/customer-decision-preview',
      { read: v, mappingRenewalId: id(renewal.value) }, { headers: { 'If-Match': v.controlTag }, transformResponse })).data
    if (!active(seq) || !unchanged()) return
    if (validPlan(p, props.head, v, renewal.value)) plan.value = p
    else message.value = '预览与已选证据不符，请重新核对'
  })
}
function clear(i: PendingAcceptance) {
  if (!unchanged(i)) return
  localStorage.removeItem(slot())
  pending.value = undefined
  retryable.value = terminal.value = false
}
function receive(i: PendingAcceptance, r: Acceptance) {
  if (!matchesReceipt(i, r, props.head)) { message.value = uncertain; return false }
  result.value = r
  read.value = plan.value = currentRead.value = undefined
  retryable.value = terminal.value = false
  return true
}
async function send(i: PendingAcceptance, seq: number, first: boolean) {
  retryable.value = terminal.value = false
  let reply: QuoteReply<Acceptance>
  try { reply = await http.post<never, QuoteReply<Acceptance>>(submitPath(i), i.input, config(i)) }
  catch (error) {
    if (!active(seq) || !unchanged(i)) return
    const f = failure(error)
    explain(error, uncertain)
    if (first && f && [400, 409, 412, 422].includes(f.status) && f.code !== 'COMMAND_KEY_REUSED' &&
        f.data.noEffectProven === true && Object.hasOwn(f.data, 'commandKey') && id(f.data.commandKey) === id(i.key)) {
      clear(i)
      read.value = plan.value = undefined
      if (!Object.hasOwn(reasons, f.code)) message.value = '本次未登记，请重新核对客户证据'
    }
    return
  }
  if (active(seq) && unchanged(i) && receive(i, reply.data)) clear(i)
}
function submit() {
  const p = plan.value
  const v = read.value
  if (!p || !v || pending.value || !validPlan(p, props.head, v, renewal.value)) return
  return run(seq => locked(seq, async () => {
    if (!unchanged()) return
    const fresh = await fetchEvidence(seq)
    if (!active(seq) || !unchanged()) return
    // 每次查证的票据和期限独立签发。其余原文必须仍与已经预览的目标一致。
    if (!fresh || p !== plan.value || !same(fresh.evidence, v.evidence) || fresh.controlTag !== p.controlTag) {
      read.value = plan.value = undefined
      message.value = '客户证据或报价已变化，请重新查询'
      return
    }
    const i: PendingAcceptance = { root: root(), version: p.versionNo, key: crypto.randomUUID(), tag: p.controlTag,
      input: clone(p.request), sent: true, status: 'UNKNOWN', stamp: owner.value }
    if (!validPending(i, props.head)) throw Error()
    localStorage.setItem(slot(), JSON.stringify(i))
    pending.value = i
    read.value = plan.value = undefined
    await send(i, seq, true)
  }))
}
async function check(i: PendingAcceptance, seq: number, mode: 'read' | 'retry' | 'end') {
  const v = (await http.post<never, QuoteReply<AcceptanceCheck>>(submitPath(i) + '/check', i.input, config(i))).data
  if (!active(seq) || !unchanged(i)) return
  retryable.value = terminal.value = false
  if (v && Object.hasOwn(v, 'knowledge') && v.knowledge === 'REGISTERED' &&
      Object.hasOwn(v, 'result') && v.result && v.reason == null && v.attempt == null && receive(i, v.result)) {
    if (mode === 'read') await locked(seq, async () => clear(i))
    else clear(i)
    return
  }
  if (!v?.attempt || !Object.hasOwn(v, 'attempt') || !Object.hasOwn(v, 'knowledge') || v.result != null ||
      !matchesAttempt(i, v.attempt, props.head)) { message.value = verifyError; return }
  if (v.knowledge === 'NOT_OBSERVED' && v.reason == null) {
    retryable.value = true
    if (mode === 'retry' && props.head.versionNo === i.version) {
      await send(i, seq, false)
      return
    }
    message.value = '尚未查到登记，可按原编号和原内容重试'
    return
  }
  if (!Object.hasOwn(v, 'reason') || !v.reason ||
      !(v.knowledge === 'CONFLICT' && v.reason === 'COMMAND_KEY_REUSED' ||
        v.knowledge === 'REJECTED' && v.reason !== 'COMMAND_KEY_REUSED')) { message.value = verifyError; return }
  terminal.value = ['ACCEPTANCE_PLAN_EXPIRED', 'ACCEPTANCE_PLAN_SUPERSEDED', 'COMMAND_KEY_REUSED'].includes(v.reason)
  if (mode === 'end' && terminal.value) {
    clear(i)
    message.value = '已再次确认原请求不能生效，本次核对已结束'
    return
  }
  message.value = Object.hasOwn(reasons, v.reason) ? reasons[v.reason]! : verifyError
}
function recover() {
  const i = pending.value
  if (!i) return
  return run(async seq => {
    retryable.value = terminal.value = false
    let r: Acceptance
    try { r = (await http.get<never, QuoteReply<Acceptance>>('/main/v1/quotations/commands/' + i.key, { transformResponse })).data }
    catch (error) {
      if (!active(seq) || !unchanged(i)) return
      if (failure(error)?.code !== 'RESOURCE_NOT_FOUND') { explain(error, verifyError); return }
      conceal()
      await check(i, seq, 'read')
      return
    }
    if (active(seq) && unchanged(i) && receive(i, r)) await locked(seq, async () => clear(i))
  })
}
function inspect() {
  const i = pending.value
  if (!i) return
  return run(async seq => {
    retryable.value = terminal.value = false
    if (unchanged(i)) await check(i, seq, 'read')
  })
}
function resolve(mode: 'retry' | 'end') {
  const i = pending.value
  if (!i || !(mode === 'retry' ? retryable.value : terminal.value)) return
  return run(seq => locked(seq, async () => {
    if (unchanged(i)) await check(i, seq, mode)
  }))
}
function history() {
  return run(async seq => {
    historical.value = undefined
    const n = props.head.versionNo
    const doc = (await http.get<never, QuoteReply<PublicDocument>>(version(n) + '/document', { transformResponse })).data
    if (!active(seq) || !unchanged(pending.value)) return
    if (!validPublic(doc, root(), n)) throw Error()
    const items = (await http.post<never, QuoteReply<Acceptance[]>>(base() + '/history/query?includeDecisions=true',
      { versionNo: n }, { transformResponse })).data
    if (!active(seq) || !unchanged(pending.value)) return
    if (Array.isArray(items) && items.length === 0) { message.value = '本版尚无接受记录'; return }
    if (!Array.isArray(items) || items.length !== 1 || !items[0] || !validHistory(items[0], props.head, doc) ||
        result.value && result.value.versionNo === n && !same(result.value, items[0]) ||
        currentRead.value?.knowledge === 'KNOWN' && !same(currentRead.value.fact, items[0].fact)) {
      message.value = '历史原件未确认，请重新核对'
      return
    }
    historical.value = items[0]
  })
}
function refresh() {
  return run(async seq => {
    currentRead.value = undefined
    const v = (await http.post<never, QuoteReply<AcceptanceCurrent>>(base() + '/readiness/query',
      { versionNo: props.head.versionNo }, { transformResponse })).data
    if (!active(seq) || !unchanged(pending.value)) return
    if (!validCurrent(v, props.head, result.value ?? historical.value)) { message.value = '状态未确认，请重新核对'; return }
    if (v.knowledge === 'KNOWN') read.value = plan.value = undefined
    currentRead.value = v
  })
}
</script>

<style scoped>
.acceptance { display: grid; gap: .75rem; padding: 1rem 0; border-top: 1px solid var(--el-border-color); }
header, .actions { display: flex; flex-wrap: wrap; align-items: end; gap: .65rem; }
header { align-items: center; justify-content: space-between; }
h4, p, dl, dd { margin: 0; }
dl { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: .4rem 1rem; }
dt { color: var(--el-text-color-secondary); }
dd, code { overflow-wrap: anywhere; }
label { display: grid; gap: .25rem; max-width: 100%; }
input, button { padding: .4rem .6rem; font: inherit; }
input { width: min(26rem, 100%); box-sizing: border-box; min-width: 0; }
button:not(:disabled) { cursor: pointer; }
.confirmation { display: grid; justify-items: start; gap: .45rem; padding: .85rem; background: var(--el-fill-color-light); }
</style>
