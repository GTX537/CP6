<template>
  <section v-if="visible" class="offer" :aria-label="t('正式报价来源')">
    <h4>{{ t('正式报价来源') }}</h4>
    <template v-if="pending">
      <p>{{ t('原操作编号') }} <code>{{ pending.key }}</code></p>
      <button type="button" data-offer-recover :disabled="busy" @click="recover">{{ t('查回原操作') }}</button>
      <button v-if="pending.status === 'RETRY'" type="button" data-offer-retry :disabled="busy" @click="retry">
        {{ t('按原编号重试') }}
      </button>
      <button v-if="pending.status === 'RETRY'" type="button" :disabled="busy" @click="finishRetry">
        {{ t('核对回滚并结束') }}
      </button>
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
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import http from '@/api/http'
import type { QuoteBody, QuoteReceipt, QuoteReply } from './formalQuoteContract'
import { id, revisionOf, same, validBody } from './formalQuoteChecks'

type Copy = { parent: string; version: number; offerKey: string; baseCd: string; staffCd: string }
type Input = { action: 'SAVE' | 'COPY' | 'SEAL'; quoteId: string; reason: string; body?: QuoteBody | null
  context?: string | null; copy?: Copy | null; approvalId?: string | null; corrections?: null }
type Selection = { quoteId: string; ifMatch: string; kind: string; handoffId?: string | null; intakeId?: string | null
  customer: string; offerKey: string; context: string; expiresAt: string }
type Control = { quoteId: string; revision: number; versionNo: number; status: string
  digest: string; net: string; currency: string; eTag: string }
type Result = { commandKey: string; ifMatch: string; request: Input; outcome: string; eTag: string
  revision: number; versionNo: number; control?: Control | null }
type Intent = { stamp: string; root: string; key: string; tag: string; input: Input; version: number
  status: 'UNKNOWN' | 'RETRY'; sent: boolean }
type Check = { knowledge: string; noEffectProven: boolean; result?: Result | null; reason?: string | null }
const props = defineProps<{ head: QuoteReceipt; draft: QuoteBody }>()
const emit = defineEmits<{ applied: [root: string] }>()
const { t } = useI18n()
const kind = ref('')
const handoff = ref('')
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
const stamp = identityStamp() || ''
const slot = () => 'cp6.quote.offer.v1/' + encodeURIComponent(stamp) + '/' + root()
let generation = 0
let alive = true
const current = (seq: number) => alive && visible.value && seq === generation && stamp === identityStamp()
const string = (s: unknown): s is string => typeof s === 'string' && !!s.trim()
const fields = (v: object, ...names: string[]) => !!v && names.every(k =>
  Object.hasOwn(v, k) && Reflect.get(v, k) != null && Reflect.get(v, k) !== '')
const validId = (a: unknown, b: unknown) => !!id(a) && id(a) === id(b)
function validInput(input: Input) {
  if (!fields(input, 'action', 'quoteId', 'reason') || !id(input.quoteId) || !string(input.reason) || input.corrections != null) return false
  if (input.action === 'SEAL') return fields(input, 'approvalId') && !!id(input.approvalId) && !input.copy && !input.body && !input.context
  if (input.action === 'SAVE') return fields(input, 'body', 'context') && string(input.context) && validBody(input.body!)
    && !!input.body!.customer && !input.copy && !input.approvalId
  const c = input.copy
  return input.action === 'COPY' && !!c && fields(c, 'parent', 'version', 'offerKey', 'baseCd', 'staffCd')
    && !!id(c.parent) && id(c.parent) !== id(input.quoteId) && Number.isSafeInteger(c.version) && c.version > 0
    && string(c.offerKey) && string(c.baseCd) && string(c.staffCd) && !input.body && !input.context && !input.approvalId
}
function validIntent(i: Intent) {
  return fields(i, 'key', 'input', 'stamp', 'tag', 'root', 'status', 'version', 'sent') && string(i.stamp) && i.stamp === stamp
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
watch([kind, handoff, offer, baseCd, staffCd, () => props.draft], invalidate, { deep: true, flush: 'sync' })
function read() {
  const raw = localStorage.getItem(slot())
  if (!raw) return undefined
  const record = JSON.parse(raw) as Intent
  if (!validIntent(record)) throw Error()
  return record
}
function sync() {
  invalidate()
  if (stamp !== identityStamp()) { visible.value = false; pending.value = undefined; return }
  try { pending.value = read() } catch { message.value = '本机记录不可用，请恢复浏览器存储并核对原编号' }
}
watch(() => props.head.eTag, sync, { flush: 'sync' })
function changed(e: StorageEvent) { if (!e.key || e.key === slot() || stamp !== identityStamp()) sync() }
onMounted(() => { sync(); window.addEventListener(AUTH_EVENT, sync); window.addEventListener('storage', changed) })
onBeforeUnmount(() => { alive = false; generation++; window.removeEventListener(AUTH_EVENT, sync); window.removeEventListener('storage', changed) })
const headers = () => ({ 'If-Match': props.head.eTag })
async function lookup() {
  const seq = ++generation
  selected.value = undefined
  const h = kind.value === 'INTAKE' ? id(handoff.value) : null
  if (kind.value === 'INTAKE' && !h) { message.value = '请填写有效的交接标识'; return }
  busy.value = true
  try {
    const { data } = await http.post<never, QuoteReply<Selection>>(api + '/' + root() + '/lookups',
      { kind: kind.value, handoffId: h, body: clone(props.draft) }, { headers: headers() })
    if (!current(seq)) return
    if (!fields(data, 'quoteId', 'ifMatch', 'kind', 'customer', 'offerKey', 'context', 'expiresAt') ||
      !validId(data.quoteId, root()) || data.ifMatch !== props.head.eTag || data.kind !== kind.value ||
      !validId(data.customer, props.draft.customer?.id) || data.offerKey !== props.draft.offerKey ||
      !string(data.context) || !(Date.parse(data.expiresAt) > Date.now()) ||
      (h ? !validId(data.handoffId, h) || !string(data.intakeId) : data.handoffId != null || data.intakeId != null)) throw Error()
    selected.value = data
    message.value = ''
  } catch { if (current(seq)) message.value = '未能核对来源，请重新读取当前稿和客户' }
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
const refused: Record<string, string> = {
  SOURCE_OFFER_CLAIM_REQUIRED: '请先核对来源并认领要约，再送审封存',
  SOURCE_OFFER_CONFLICT: '要约号已被认领，请更换号码后重新预览',
  SOURCE_BINDING_CONFLICT: '客户或来源不符，请重新核对原报价',
  QUOTE_STALE: '报价已修改，请重新读取当前版',
  QUOTE_CONTEXT_STALE: '选择已过期，请重新核对来源',
  COMMAND_KEY_REUSED: '编号已用于其他请求，请核对原操作',
  QUOTE_SOURCE_UNAVAILABLE: '来源暂不可用，请稍后按原编号核对',
  RESOURCE_NOT_FOUND: '报价不可用，请核对当前权限',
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
  if (!matches(i, data)) { message.value = '返回内容与原稿不符，请保留编号继续查回'; return }
  if (clear(i)) { message.value = '已核对原操作'; emit('applied', data.request.quoteId) }
}
async function recover() {
  const i = pending.value && clone(pending.value)
  if (!i || busy.value) return
  const seq = ++generation
  busy.value = true
  try {
    const { data } = await http.get<never, QuoteReply<Result>>(api + '/commands/' + i.key)
    if (!current(seq)) return
    if (!matches(i, data)) { message.value = '返回内容与原稿不符，请保留编号继续查回'; return }
    message.value = '已查到原操作，等待其他窗口释放页面锁后清除编号'
    await locked(async () => accept(i, data))
  } catch { if (current(seq)) message.value = '未能确认原操作，请保留编号，恢复读取权限后再查回' }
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
      else if (['NOT_OBSERVED', 'REJECTED'].includes(data.knowledge) && data.noEffectProven === false && data.result == null) {
        if (clear(i)) { invalidate(); message.value = '已结束本次回滚操作，可以修改草稿' }
      } else message.value = '尚未核实登记情况，请稍后查回'
    } catch { if (current(seq)) message.value = '核对请求失败，请保留编号再查回' }
  })
}
async function submit(input: Input, prior?: Intent) {
  if (busy.value || !validInput(input) || !current(generation)) return
  const seq = ++generation
  const tag = props.head.eTag
  busy.value = true
  try {
    await locked(async () => {
      if (!same(read(), prior)) { sync(); return }
      try {
        const { data } = await http.get<never, QuoteReply<QuoteReceipt>>('/quotations/formal/' + root())
        if (!current(seq)) return
        if (!validId(root(), data.quoteId) || data.eTag !== tag || props.head.eTag !== tag || prior && prior.tag !== tag ||
          data.phase !== props.head.phase || data.versionNo !== props.head.versionNo ||
          input.action === 'SEAL' && !validId(data.applicationId, input.approvalId)) {
          message.value = '当前报价已变更，请重新读取后办理'
          return
        }
      } catch { if (current(seq)) message.value = '当前版本查询失败，请重新读取后办理'; return }
      if (!same(read(), prior)) { sync(); return }
      const i: Intent = { key: prior?.key ?? crypto.randomUUID(), tag, stamp, root: root(), version: props.head.versionNo,
        input: clone(input), status: 'UNKNOWN', sent: true }
      if (!validIntent(i)) return
      persist(i)
      const config = { headers: { 'If-Match': tag, 'Idempotency-Key': i.key } }
      try {
        const answer = input.action === 'SAVE'
          ? await http.put<never, QuoteReply<Result>>(api + '/' + root() + '/draft', clone(input), config)
          : await http.post<never, QuoteReply<Result>>(api + (input.action === 'COPY' ? '/copies' : '/' + root() + '/versions'), clone(input), config)
        if (current(seq)) accept(i, answer.data)
      } catch (error) {
        if (!current(seq) || !same(read(), i)) return
        const response = (error as { response?: { status: number; data?: { code?: string | number; message?: string }
          headers?: Record<string, string> } }).response
        const status = response?.status ?? 0
        const code = String(response?.data?.message ?? response?.data?.code ?? '')
        if (response?.headers?.['cache-control']?.includes('no-store')) {
          if (['TECHNICAL_RETRY', 'LOCK_BUSY', 'TEMPORARILY_PAUSED', 'LOCK_PLAN_UNPROVEN'].includes(code)) {
            persist({ ...i, status: 'RETRY' })
            message.value = '本次未提交，可按原编号重试或核对后结束'
            return
          }
          if (!prior && ([400, 403, 404, 412, 422].includes(status) ||
            status === 409 && ['SOURCE_OFFER_CONFLICT', 'SOURCE_BINDING_CONFLICT', 'SOURCE_OFFER_CLAIM_REQUIRED',
              'QUOTE_PHASE_CONFLICT', 'QUOTE_ROOT_EXISTS', 'QUOTE_NOT_EDITABLE'].includes(code))) {
            if (clear(i)) message.value = refused[code] ?? '未写入，请核对来源和当前权限后再办理'
            return
          }
        }
        message.value = refused[code] ?? '结果未确认，请保留编号查回原操作'
      }
    })
  } finally { if (current(seq)) busy.value = false }
}
function save() {
  if (selected.value) void submit({ action: 'SAVE', quoteId: root(), reason: '保存来源',
    context: selected.value.context, body: clone(props.draft) })
}
function seal() { void submit({ action: 'SEAL', quoteId: root(), reason: '封存报价', approvalId: props.head.applicationId }) }
function retry() { if (pending.value?.status === 'RETRY') void submit(clone(pending.value.input), clone(pending.value)) }
</script>

<style scoped>
.offer { display: flex; flex-wrap: wrap; align-items: center; gap: .6rem; padding: .75rem 0; border-top: 1px solid var(--el-border-color); }
.offer h4, .offer p { flex-basis: 100%; margin: 0; }
.offer code { overflow-wrap: anywhere; }
.offer input, .offer select, .offer button { padding: .35rem .55rem; font: inherit; }
</style>
