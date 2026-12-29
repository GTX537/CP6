<template>
  <p v-if="blocked" role="status">{{ t('请恢复浏览器存储并刷新页面，原编号将保留') }}</p>
  <p v-else-if="!owner" role="status">{{ t('无法核实报价操作身份，请重新读取报价') }}</p>
  <section v-else-if="visible" class="offer" :aria-label="t('正式报价来源')">
    <h4>{{ t('正式报价来源') }}</h4>
    <label v-if="!pending && !legacyBlocked && (editable && kind === 'INTAKE' || head.phase === 'APPROVED')">
      {{ t('关系续证编号（仅受理来源，原证明过期时请先续证再填写）') }}
      <input v-model.trim="renewal" data-offer-renewal :disabled="busy">
    </label>
    <QuoteMappingRenewal v-if="!pending && !legacyBlocked && (editable && kind === 'INTAKE' || head.phase === 'APPROVED')"
      :head="head" :body="editable ? draft : head.body" :disabled="busy" :selected="renewal"
      :stage="editable ? 'SAVE' : 'SEAL'" :target="(editable ? id(handoff) : id(head.applicationId)) ?? ''"
      @select="renewal = $event" />
    <template v-if="pending">
      <p>{{ t('原操作编号') }} <code>{{ pending.key }}</code></p>
      <button type="button" data-offer-recover :disabled="busy" @click="recover">{{ t('查回原操作') }}</button>
      <button v-if="pending.status === 'UNKNOWN'" type="button" data-offer-resend :disabled="busy" @click="resend">
        {{ t('按原编号重发') }}
      </button>
      <button v-if="pending.status === 'RETRY'" type="button" data-offer-retry :disabled="busy" @click="retry">
        {{ t('按原编号重试') }}
      </button>
      <button v-if="pending.status === 'RETRY'" type="button" :disabled="busy" @click="finishRetry">
        {{ t('核对回滚并结束') }}
      </button>
    </template>
    <template v-else-if="legacyBlocked">
      <p role="status">{{ t('有未能核实的旧记录，请先核对原操作，确认前不能另起编号') }}</p>
      <label><input v-model="confirmed" type="checkbox" data-legacy-confirm>{{ t('本人已查清旧操作，可以结束本次核对') }}</label>
      <button type="button" data-legacy-end :disabled="!confirmed || busy" @click="endLegacy">{{ t('结束本次核对') }}</button>
    </template>
    <template v-else-if="editable">
      <label>{{ t('来源类型') }}
        <select v-model="kind" data-offer-kind :disabled="busy">
          <option value="">{{ t('请选择') }}</option>
          <option value="INTAKE">{{ t('已受理的客户需求') }}</option>
          <option value="MANUAL">{{ t('直接报价') }}</option>
        </select>
      </label>
      <label v-if="kind === 'INTAKE'">{{ t('交接标识') }} <input v-model="handoff" data-offer-id :disabled="busy"></label>
      <button type="button" data-offer-lookup :disabled="busy || !kind || !draft.customer" @click="lookup">
        {{ t('核对来源和客户') }}
      </button>
      <template v-if="selected">
        <span>{{ selected.intakeId ?? t('直接报价') }} · {{ t('要约号') }} {{ selected.offerKey }}</span>
        <button type="button" data-offer-save :disabled="busy" @click="save">{{ t('保存并认领要约') }}</button>
      </template>
    </template>
    <template v-else-if="head.phase === 'SEALED'">
      <label>{{ t('新要约号') }} <input v-model="offer" data-offer-number :disabled="busy" maxlength="128"></label>
      <label>{{ t('目标据点') }} <input v-model="baseCd" :disabled="busy" maxlength="10"></label>
      <label>{{ t('业务员') }} <input v-model="staffCd" :disabled="busy" maxlength="20"></label>
      <button type="button" data-offer-preview :disabled="busy || !offer || !baseCd || !staffCd" @click="preview">
        {{ t('预览另号复制') }}
      </button>
      <template v-if="copy">
        <span>{{ t('保留调查内容，复制后须重新选价和审批') }}</span>
        <button type="button" data-offer-copy :disabled="busy" @click="submit(copy)">{{ t('复制并认领新要约') }}</button>
      </template>
    </template>
    <button v-else-if="head.phase === 'APPROVED'" type="button" data-offer-seal :disabled="busy" @click="seal">
      {{ t('封存已核对来源的报价') }}
    </button>
    <p v-if="message" role="status">{{ t(message) }}</p>
    <QuoteDocumentPreview v-if="head.phase === 'SEALED'" :head="head" />
    <QuoteDocumentPreview v-for="version in previous" :key="version" :head="head" :historical-version="version" />
  </section>
  <QuoteVersionDocument v-if="visible && head.versionNo > 0" :quote-id="head.quoteId" :max-version="head.versionNo" />
  <QuoteAcceptancePanel v-if="visible && head.evidenceMode === 'REAL' && head.versionNo > 0" :head="head"
    @negotiated="emit('applied', head.quoteId, head.body.offerKey)" />
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT } from '@/auth/identity'
import { issuePrefix, previewPrefix, previousPreviews, quoteOwner, useQuoteIdentity } from './quoteDocument'
import http from '@/api/http'
import QuoteDocumentPreview from './QuoteDocumentPreview.vue'
import QuoteVersionDocument from './QuoteVersionDocument.vue'
import QuoteAcceptancePanel from './QuoteAcceptancePanel.vue'
import QuoteMappingRenewal from './QuoteMappingRenewal.vue'
import type { QuoteBody, QuoteReceipt, QuoteReply } from './formalQuoteContract'
import { id, revisionOf, same, validBody } from './formalQuoteChecks'

type Copy = { parent: string; version: number; offerKey: string; baseCd: string; staffCd: string }
type Input = { action: 'SAVE' | 'COPY' | 'SEAL'; quoteId: string; reason: string; body?: QuoteBody | null
  mappingRenewalId?: string | null; context?: string | null; copy?: Copy | null; approvalId?: string | null; corrections?: null }
type Selection = { mappingRenewalId?: string | null; quoteId: string; ifMatch: string; kind: string; handoffId?: string | null; intakeId?: string | null
  customer: string; offerKey: string; context: string; expiresAt: string }
type Control = { quoteId: string; revision: number; versionNo: number; status: string
  digest: string; net: string; currency: string; eTag: string }
type Result = { commandKey: string; ifMatch: string; request: Input; outcome: string; eTag: string
  revision: number; versionNo: number; control?: Control | null }
type Intent = { stamp: string; root: string; key: string; tag: string; input: Input; version: number
  status: 'UNKNOWN' | 'RETRY'; sent: boolean }
type Check = { knowledge: string; noEffectProven: boolean; result?: Result | null; reason?: string | null }
const props = defineProps<{ head: QuoteReceipt; draft: QuoteBody }>()
const emit = defineEmits<{ applied: [root: string, offerKey: string] }>()
const { t } = useI18n()
const kind = ref('')
const handoff = ref('')
const renewal = ref('')
const proof = () => renewal.value ? { mappingRenewalId: id(renewal.value) } : {}
const offer = ref('')
const baseCd = ref(props.head.body.baseCd)
const staffCd = ref(props.head.body.staffCd)
const selected = ref<Selection>()
const copy = ref<Input>()
const pending = ref<Intent>()
const busy = ref(false)
const visible = ref(true)
const message = ref('')
const editable = computed(() => ['DRAFT', 'WITHDRAWN', 'REJECTED'].includes(props.head.phase))
const api = '/main/v1/quotations'
const clone = <T,>(value: T): T => JSON.parse(JSON.stringify(value))
const root = () => id(props.head.quoteId) ?? ''
const { blocked, identityStamp } = useQuoteIdentity()
const stamp = identityStamp() || ''
const owner = computed(() => quoteOwner(props.head))
const previous = ref<number[]>([])
const slot = () => 'cp6.quote.offer.v2/' + owner.value + '/' + root()
const legacyPrefix = 'cp6.quote.offer.v1/'
const legacySlot = () => legacyPrefix + encodeURIComponent(stamp) + '/' + root()
const legacyBlocked = ref(false)
const confirmed = ref(false)
let reviewed = ''
let generation = 0
let alive = true
const current = (seq: number) => alive && visible.value && !!owner.value && seq === generation && stamp === identityStamp()
const string = (s: unknown): s is string => typeof s === 'string' && !!s.trim()
const fields = (v: object, ...names: string[]) => !!v && names.every(k =>
  Object.hasOwn(v, k) && Reflect.get(v, k) != null && Reflect.get(v, k) !== '')
const validId = (a: unknown, b: unknown) => !!id(a) && id(a) === id(b)
function validInput(input: Input) {
  if (!fields(input, 'action', 'quoteId', 'reason') || !id(input.quoteId) || !string(input.reason) || input.corrections != null) return false
  if (input.mappingRenewalId != null && (input.action === 'COPY' || !id(input.mappingRenewalId))) return false
  if (input.action === 'SEAL') return fields(input, 'approvalId') && !!id(input.approvalId) && !input.copy && !input.body && !input.context
  if (input.action === 'SAVE') return fields(input, 'body', 'context') && string(input.context) && validBody(input.body!)
    && !!input.body!.customer && !input.copy && !input.approvalId
  const c = input.copy
  return input.action === 'COPY' && !!c && fields(c, 'parent', 'version', 'offerKey', 'baseCd', 'staffCd')
    && !!id(c.parent) && id(c.parent) !== id(input.quoteId) && Number.isSafeInteger(c.version) && c.version > 0
    && string(c.offerKey) && string(c.baseCd) && string(c.staffCd) && !input.body && !input.context && !input.approvalId
}
function validIntent(i: Intent) {
  return fields(i, 'key', 'input', 'stamp', 'tag', 'root', 'status', 'version', 'sent') && string(i.stamp) && i.stamp === owner.value
    && !!id(i.key) && validId(i.root, root()) && !!revisionOf(i.tag, i.root) && validInput(i.input)
    && validId(i.input.copy?.parent ?? i.input.quoteId, i.root) && Number.isSafeInteger(i.version) && i.version >= 0
    && ['UNKNOWN', 'RETRY'].includes(i.status) && i.sent === true
}
function matches(i: Intent, v: Result) {
  if (!validIntent(i) || !fields(v, 'commandKey', 'ifMatch', 'request', 'outcome', 'eTag', 'revision', 'versionNo')
    || !validId(i.key, v.commandKey) || !validInput(v.request) || !same(i.input, v.request) || i.tag !== v.ifMatch
    || revisionOf(v.eTag, i.input.quoteId) !== v.revision || !Number.isSafeInteger(v.versionNo)
    || v.outcome !== 'COMMITTED' && !(v.outcome === 'NO_CHANGE' && i.input.action === 'SEAL')) return false
  if (i.input.action === 'COPY') return v.revision === 1 && v.versionNo === 0 && v.control == null
  if (v.revision !== revisionOf(i.tag, i.root)! + 1) return false
  if (i.input.action === 'SAVE') return v.control == null && v.versionNo === i.version
  const c = v.control
  return !!c && fields(c, 'quoteId', 'versionNo', 'revision', 'status', 'digest', 'net', 'currency', 'eTag')
    && validId(c.quoteId, i.root) && c.versionNo === v.versionNo && c.versionNo === i.version + 1 && c.revision === 1
    && c.status === 'DRAFT' && /^[a-f0-9]{64}$/.test(c.digest) && /^[A-Z]{3}$/.test(c.currency)
    && /^(0|[1-9]\d{0,14})(\.\d{1,4})?$/.test(c.net) && c.eTag === '"QTN-CONTROL:' + i.root + ':' + c.versionNo + ':1"'
}
function invalidate() { generation++; selected.value = undefined; copy.value = undefined; busy.value = false; message.value = '' }
watch([kind, handoff, root, owner, () => props.head.phase], () => { renewal.value = '' }, { flush: 'sync' })
watch([kind, handoff, renewal, offer, baseCd, staffCd, () => props.draft], invalidate, { deep: true, flush: 'sync' })
function read() {
  const raw = localStorage.getItem(slot())
  if (!raw) return undefined
  const record = JSON.parse(raw) as Intent
  if (!validIntent(record)) throw Error()
  return record
}
// 只看其他会话的地址。不读取它们的原号、标签或正文，也不替其他人清档。
function legacyAddresses() {
  const found: string[] = []
  for (let index = 0; index < localStorage.length; index++) {
    const key = localStorage.key(index)
    if (key?.startsWith(legacyPrefix) && key.endsWith('/' + root())) found.push(key)
  }
  return found.length ? JSON.stringify([slot(), ...found.sort()]) : ''
}
function unresolved() {
  const keys = legacyAddresses()
  return !!keys && keys !== reviewed
}
async function migrate() {
  const seq = generation
  await locked(async () => {
    await navigator.locks.request(legacySlot(), async () => {
      if (!current(seq) || !stamp) return
      const raw = localStorage.getItem(legacySlot())
      if (!raw) return
      const old = JSON.parse(raw) as Intent
      if (old?.stamp !== stamp) return
      const next = { ...old, stamp: owner.value }
      if (!validIntent(next)) return
      const saved = read()
      if (saved && !same(saved, next)) return
      if (!saved) persist(next)
      if (same(read(), next) && localStorage.getItem(legacySlot()) === raw) localStorage.removeItem(legacySlot())
      legacyBlocked.value = unresolved()
    })
  })
}
async function endLegacy() {
  if (!confirmed.value) return
  await locked(async () => {
    if (!confirmed.value || read()) { sync(); return }
    reviewed = legacyAddresses()
    legacyBlocked.value = confirmed.value = false
  })
}
function sync() {
  invalidate()
  legacyBlocked.value = confirmed.value = false
  reviewed = ''
  pending.value = undefined
  previous.value = []
  if (stamp !== identityStamp() || blocked.value) { visible.value = false; return }
  if (!owner.value || !root()) return
  try {
    previous.value = previousPreviews(props.head, owner.value)
    pending.value = read()
    legacyBlocked.value = unresolved()
    if (legacyBlocked.value && stamp && localStorage.getItem(legacySlot())) void migrate()
  } catch { message.value = '本机记录不可用，请恢复浏览器存储并核对原编号' }
}
watch([root, owner, () => props.head.eTag, () => props.head.phase, () => props.head.versionNo], sync, { flush: 'sync' })
function changed(e: StorageEvent) {
  if (!e.key || e.key === slot() || e.key.startsWith(legacyPrefix) && e.key.endsWith('/' + root()) || stamp !== identityStamp()) sync()
  else if (e.key.startsWith(previewPrefix(owner.value, root())) || e.key.startsWith(issuePrefix(owner.value, root()))) {
    try { previous.value = previousPreviews(props.head, owner.value) }
    catch { message.value = '本机记录不可用，请恢复浏览器存储并核对原编号' }
  }
}
onMounted(() => { sync(); window.addEventListener(AUTH_EVENT, sync); window.addEventListener('storage', changed) })
onBeforeUnmount(() => { alive = false; generation++; window.removeEventListener(AUTH_EVENT, sync); window.removeEventListener('storage', changed) })
const headers = () => ({ 'If-Match': props.head.eTag })
async function lookup() {
  const seq = ++generation
  selected.value = undefined
  const h = kind.value === 'INTAKE' ? id(handoff.value) : null
  if (renewal.value && !id(renewal.value)) { message.value = '请填写有效的关系续证编号'; return }
  if (kind.value === 'INTAKE' && !h) { message.value = '请填写有效的交接标识'; return }
  busy.value = true
  try {
    const { data } = await http.post<never, QuoteReply<Selection>>(api + '/' + root() + '/lookups',
      { kind: kind.value, handoffId: h, ...proof(), body: clone(props.draft) }, { headers: headers() })
    if (!current(seq)) return
    if (!fields(data, 'quoteId', 'ifMatch', 'kind', 'customer', 'offerKey', 'context', 'expiresAt') ||
      !validId(data.quoteId, root()) || data.ifMatch !== props.head.eTag || data.kind !== kind.value ||
      (renewal.value ? !validId(renewal.value, data.mappingRenewalId) : data.mappingRenewalId != null) ||
      !validId(data.customer, props.draft.customer?.id) || data.offerKey !== props.draft.offerKey ||
      !string(data.context) || !(Date.parse(data.expiresAt) > Date.now()) ||
      (h ? !validId(data.handoffId, h) || !string(data.intakeId) : data.handoffId != null || data.intakeId != null)) throw Error()
    selected.value = data
    message.value = ''
  } catch (error) {
    const r = (error as { response?: Rejection })?.response
    if (current(seq)) message.value = h && r?.headers?.['cache-control']?.includes('no-store') &&
      r.data?.code === 'OWNER_PARTICIPANT_UNPROVEN' ? '请核对客户关系，证明已过期时请先续证再填写续证编号' : '未能核对来源，请重新读取当前稿和客户'
  }
  finally { if (current(seq)) busy.value = false }
}
async function preview() {
  const seq = ++generation
  const input: Input = { action: 'COPY', reason: '另立要约', quoteId: crypto.randomUUID(),
    copy: { parent: root(), version: props.head.versionNo, offerKey: offer.value, baseCd: baseCd.value, staffCd: staffCd.value } }
  copy.value = undefined
  busy.value = true
  try {
    const { data } = await http.post<never, QuoteReply<Input>>(api + '/copies/preview', clone(input), { headers: headers() })
    if (!current(seq)) return
    if (!validInput(data) || !same(input, data)) throw Error()
    copy.value = input
    message.value = ''
  } catch { if (current(seq)) message.value = '无法复制，请重新核对来源、要约号和目标据点' }
  finally { if (current(seq)) busy.value = false }
}
const businessConflicts: Record<string, string> = {
  SOURCE_OFFER_CLAIM_REQUIRED: '请先核对来源并认领要约，再送审封存',
  SOURCE_OFFER_CONFLICT: '要约号已被认领，请更换号码后重新预览',
  SOURCE_BINDING_CONFLICT: '客户或来源不符，请重新核对原报价',
  QUOTE_PHASE_CONFLICT: '报价阶段已变更，请重新读取当前版',
  QUOTE_ROOT_EXISTS: '报价已存在，请重新读取后再复制',
  QUOTE_NOT_EDITABLE: '本稿已不可编辑，请重新读取当前版',
  QUOTE_APPLICATION_REQUIRED: '请先应用审批决定，再核对封存',
  QUOTE_DECISION_MISMATCH: '审批决定与本稿不符，请重新核对审批',
  QUOTE_PREDECESSOR_UNPROVEN: '前一版尚未核实，请核对原版后再封存',
  QUOTE_WITHDRAWAL_REQUIRED: '旧版已经签发，即使过期也须先由公司撤回，再封存新版',
  ACCEPTANCE_TERMINATION_UNPROVEN: '旧版客户承诺尚未证实终结。请核实客户撤销依据，不能仅凭到期或证据未确认替代',
  QUOTE_SOURCE_IN_USE: '旧版仍有订单在使用。请核实来源释放情况，不能自动取消订单或释放配额',
  QUOTE_ADOPTIONS_UNPROVEN: '无法确认旧版的完整采用清单，请核实订单来源后再封存',
  QTN_SAME_VERSION_CONTENT_CONFLICT: '同版报价金额不一致，请核对原版和消息',
  EST_CORRECTION_MISMATCH: '估算更正与原件不符，请重新核对估算',
  INCOMPLETE: '报价消息链不完整，请补齐原件后再办理',
  CONFLICT: '发布原件冲突，请核对原消息后再办理',
}
const refused: Record<string, string> = {
  ...businessConflicts,
  QUOTE_STALE: '报价已修改，请重新读取当前版',
  QUOTE_CONTEXT_STALE: '选择已过期，请重新核对来源',
  QUOTE_SOURCE_STALE: '来源已变更，请改稿后重新选择来源并送审',
  QUOTE_SOURCES_REQUIRED: '报价依据已过期或不完整，请改稿后重新选择来源并送审',
  QUOTE_OWNER_PRICE_MISMATCH: '所选价格已不适用，请改稿后重新选择来源并送审',
  QUOTE_RATE_CHANGED: '汇率依据已变更，请改稿后重新选择来源并送审',
  QUOTE_ENGINEERING_CHANGED: '工程依据已失效，请改稿并重新送审',
  QUOTE_COMMAND_INVALID: '请求内容无效，请核对报价后再办理',
  PRECONDITION_BODY_MISMATCH: '请求与版本不符，请重新读取报价',
  QUOTE_INVALID: '报价内容无效，请检查草稿',
}
const retryHints: Record<string, string> = {
  QUOTE_SOURCE_UNAVAILABLE: '来源暂不可用，本次未提交，可按原编号重试或核对后结束',
  OWNER_PARTICIPANT_UNPROVEN: '请核对客户映射和来源资格，本次未提交，可按原编号重试或核对后结束。证明过期请先续证，再选用续证编号',
  AUTHORITY_FENCE_UNAVAILABLE: '请核对服务和写入权限，本次未提交，可按原编号重试或核对后结束',
  BP_SCOPE_READ_ONLY: '当前伙伴范围只读，本次未提交，可按原编号重试或核对后结束',
  RESOURCE_NOT_FOUND: '请核对报价和当前权限，本次未提交，可按原编号重试或核对后结束',
}
type Rejection = { status: number; headers?: Record<string, string>
  data?: { code?: string | number; message?: string; commandKey?: string; noEffectProven?: boolean } }
function rolledBack(error: unknown, i: Intent) {
  const response = (error as { response?: Rejection } | null)?.response
  const data = response?.data
  const cache = response?.headers?.['cache-control']
  if (!response || !Number.isInteger(response.status) || response.status < 400 || response.status > 599 ||
    !string(cache) || !cache.split(',').some(v => v.trim().toLowerCase() === 'no-store') ||
    !data || !fields(data, 'code', 'commandKey', 'noEffectProven') || data.noEffectProven !== true ||
    !validId(i.key, data.commandKey)) return
  const status = response.status
  const code = status === 404 ? data.code === 404 && data.message === 'RESOURCE_NOT_FOUND' && data.message : data.code
  if (!string(code)) return
  return { code, business: [400, 412, 422].includes(status) || status === 409 && Object.hasOwn(businessConflicts, code) }
}
async function locked(work: () => Promise<void>) {
  if (!navigator.locks) { message.value = '页面锁不可用，请在支持页面锁的安全浏览器中办理'; return }
  const seq = generation
  await navigator.locks.request(slot(), async () => {
    if (!current(seq)) return
    try { await work() }
    catch { if (current(seq)) message.value = '本机记录不可用，请恢复浏览器存储并核对原编号' }
  })
}
function persist(i: Intent) {
  localStorage.setItem(slot(), JSON.stringify(i))
  pending.value = i
}
function clear(i: Intent) {
  if (!same(read(), i)) { sync(); return false }
  localStorage.removeItem(slot())
  pending.value = undefined
  return true
}
function accept(i: Intent, data: Result) {
  if (!matches(i, data)) {
    if (i.status === 'RETRY' && same(read(), i)) persist({ ...i, status: 'UNKNOWN' })
    message.value = '返回内容与原稿不符，请保留编号继续查回'
    return
  }
  if (clear(i)) {
    message.value = '已核对原操作'
    emit('applied', i.input.quoteId, i.input.copy?.offerKey ?? i.input.body?.offerKey ?? props.head.body.offerKey)
  }
}
async function recover() {
  const i = pending.value && clone(pending.value)
  if (!i || busy.value) return
  const seq = ++generation
  busy.value = true
  try {
    const { data } = await http.get<never, QuoteReply<Result>>(api + '/commands/' + i.key)
    if (!current(seq)) return
    message.value = matches(i, data) ? '已查到原操作，等待其他窗口释放页面锁后清除编号' : '返回内容与原稿不符，请保留编号继续查回'
    await locked(async () => accept(i, data))
  } catch { if (current(seq)) message.value = '未能确认原操作，请保留编号，核对读取权限后再查回' }
  finally { if (current(seq)) busy.value = false }
}
async function finishRetry() {
  const i = pending.value && clone(pending.value)
  if (!i || i.status !== 'RETRY') return
  await locked(async () => {
    const seq = ++generation
    if (!same(read(), i)) { sync(); return }
    try {
      const { data } = await http.post<never, QuoteReply<Check>>(api + '/commands/' + i.key + '/check', clone(i.input),
        { headers: { 'If-Match': i.tag } })
      if (!current(seq)) return
      if (data.knowledge === 'REGISTERED' && data.result) accept(i, data.result)
      else if (data.noEffectProven === false && data.result == null &&
        (data.knowledge === 'NOT_OBSERVED' && data.reason == null || data.knowledge === 'REJECTED' && string(data.reason))) {
        if (clear(i)) { invalidate(); message.value = '已结束本次回滚操作，可以修改草稿' }
      } else message.value = '尚未核实登记情况，请稍后查回'
    } catch { if (current(seq)) message.value = '核对请求失败，请保留编号再查回' }
  })
}
async function resend() {
  const i = pending.value && clone(pending.value)
  if (!i || i.status !== 'UNKNOWN' || busy.value || !current(generation) || !validIntent(i)) return
  const seq = ++generation
  busy.value = true
  try {
    await locked(async () => {
      if (!same(read(), i)) { sync(); return }
      // 查回失败不能证明原请求未到。只按本次点击重发存档，让服务端在原号锁内判定。
      let original: QuoteReply<Result>
      try { original = await http.get<never, QuoteReply<Result>>(api + '/commands/' + i.key) }
      catch {
        if (!current(seq)) return
        if (!same(read(), i)) { sync(); return }
        await send(i, seq)
        return
      }
      if (!current(seq)) return
      if (!same(read(), i)) { sync(); return }
      accept(i, original.data)
    })
  } finally { if (current(seq)) busy.value = false }
}
async function submit(input: Input, prior?: Intent) {
  if (busy.value || !validInput(input) || !current(generation)) return
  const seq = ++generation
  const tag = props.head.eTag
  busy.value = true
  try {
    await locked(async () => {
      if (!same(read(), prior) || !prior && unresolved()) { sync(); return }
      try {
        const { data } = await http.get<never, QuoteReply<QuoteReceipt>>('/quotations/formal/' + root())
        if (!current(seq)) return
        if (quoteOwner(data) !== owner.value || !validId(root(), data.quoteId) || data.eTag !== tag || props.head.eTag !== tag || prior && prior.tag !== tag ||
          data.phase !== props.head.phase || data.versionNo !== props.head.versionNo ||
          !string(data.body?.offerKey) || data.body.offerKey !== props.head.body.offerKey ||
          input.body && input.body.offerKey !== data.body.offerKey ||
          input.action === 'SEAL' && !validId(data.applicationId, input.approvalId)) {
          message.value = '当前报价已变更，请重新读取后办理'
          return
        }
      } catch { if (current(seq)) message.value = '当前版本查询失败，请重新读取后办理'; return }
      if (!same(read(), prior) || !prior && unresolved()) { sync(); return }
      const i: Intent = { key: prior?.key ?? crypto.randomUUID(), tag, stamp: owner.value, root: root(), version: props.head.versionNo,
        input: clone(input), status: 'UNKNOWN', sent: true }
      if (!validIntent(i)) return
      persist(i)
      await send(i, seq)
    })
  } finally { if (current(seq)) busy.value = false }
}
async function send(i: Intent, seq: number) {
  const config = { headers: { 'If-Match': i.tag, 'Idempotency-Key': i.key } }
  const input = clone(i.input)
  try {
    const answer = input.action === 'SAVE'
      ? await http.put<never, QuoteReply<Result>>(api + '/' + i.root + '/draft', input, config)
      : await http.post<never, QuoteReply<Result>>(api + (input.action === 'COPY' ? '/copies' : '/' + i.root + '/versions'), input, config)
    if (current(seq) && same(read(), i)) accept(i, answer.data)
  } catch (error) {
    if (!current(seq) || !same(read(), i)) return
    const refusal = rolledBack(error, i)
    if (!refusal) {
      message.value = '结果未确认，请查回原操作或按原编号重发'
      return
    }
    const { code, business } = refusal
    if (!business) {
      persist({ ...i, status: 'RETRY' })
      message.value = Object.hasOwn(retryHints, code) ? retryHints[code]! : '本次未提交，可按原编号重试或核对后结束'
    } else if (clear(i)) {
      invalidate()
      message.value = Object.hasOwn(refused, code) ? refused[code]! : '未写入，请核对报价内容后再办理'
    }
  }
}
function save() {
  if (selected.value) void submit({ action: 'SAVE', quoteId: root(), reason: '保存来源',
    ...proof(), context: selected.value.context, body: clone(props.draft) })
}
function seal() {
  if (renewal.value && !id(renewal.value)) { message.value = '请填写有效的关系续证编号'; return }
  void submit({ action: 'SEAL', quoteId: root(), reason: '封存报价', approvalId: props.head.applicationId, ...proof() })
}
function retry() { if (pending.value?.status === 'RETRY') void submit(clone(pending.value.input), clone(pending.value)) }
</script>

<style scoped>
.offer { display: flex; flex-wrap: wrap; align-items: center; gap: .6rem; padding: .75rem 0; border-top: 1px solid var(--el-border-color); }
.offer h4, .offer p { flex-basis: 100%; margin: 0; }
.offer code { overflow-wrap: anywhere; }
.offer input, .offer select, .offer button { padding: .35rem .55rem; font: inherit; }
</style>
