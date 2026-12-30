<template>
  <div v-if="visible" class="mapping-renewal">
    <template v-if="pending">
      <span>{{ t('续证请求编号') }} <code>{{ pending.commandId }}</code></span>
      <span v-if="verified">{{ t('已核实的续证编号') }} <code>{{ verified }}</code></span>
      <button type="button" data-renewal-recover :disabled="busy || disabled" @click="recover">{{ t('查回续证') }}</button>
      <button v-if="!conflict" type="button" data-renewal-retry :disabled="busy || disabled" @click="retry">
        {{ t('核对并按原编号重试续证') }}
      </button>
    </template>
    <template v-else>
      <label>{{ t('受理单的 CRM 账户编号') }}
        <input v-model.trim="account" data-renewal-account maxlength="36" autocomplete="off" :disabled="busy || disabled">
      </label>
      <button type="button" data-renewal-start :disabled="busy || disabled || !id(account) || !target || !customer" @click="start">
        {{ t('办理关系续证') }}
      </button>
    </template>
    <span role="status">{{ t(message || '仅受理报价需要续证。没有权限时请有伙伴映射权限的经办人办理并提供编号。') }}</span>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import http from '@/api/http'
import { AUTH_EVENT } from '@/auth/identity'
import { id, same, revisionOf } from './formalQuoteChecks'
import type { QuoteBody, QuoteReceipt, QuoteReply } from './formalQuoteContract'
import { quoteOwner, useQuoteIdentity } from './quoteDocument'
import { noStore, transformResponse } from './quoteDownload'
import { matchesRenewal, renewalInput, validRenewal, type MappingRead, type PendingRenewal, type RenewalReceipt } from './quoteMappingRenewal'

const props = defineProps<{ head: QuoteReceipt; body: QuoteBody; target: string; stage: string; disabled: boolean; selected: string }>()
const emit = defineEmits<{ select: [proof: string] }>()
const { t } = useI18n()
const { identityStamp, blocked } = useQuoteIdentity()
const stamp = identityStamp()
const root = () => id(props.head.quoteId) ?? ''
const owner = () => quoteOwner(props.head)
const customer = computed(() => id(props.body.customer?.id))
const slot = () => 'cp6.quote.renewal.v1/' + owner() + '/' + root() + '/' + props.stage
const api = '/main/v1/bp/mapping-renewals'
const account = ref('')
const visible = ref(false)
const busy = ref(false)
const pending = ref<PendingRenewal>()
const verified = ref('')
const conflict = ref(false)
const message = ref('')
const storageError = '本机记录不可用，请恢复浏览器存储并刷新后核对续证原号'
const unknown = '续证结果未确认，请保留原编号并查回'
const denied = '请核对账户和范围，或请有伙伴映射权限的经办人办理续证'
const lockError = '页面锁不可用，请在支持页面锁的安全浏览器中重试'
let sequence = 0
let alive = true
const active = (seq: number) => alive && visible.value && seq === sequence && stamp === identityStamp() && !blocked.value

function load() {
  const raw = localStorage.getItem(slot())
  if (raw == null) return
  const i = JSON.parse(raw) as PendingRenewal
  if (!validRenewal(i) || i.owner !== owner() || id(i.root) !== root() || !revisionOf(i.tag, i.root)) throw Error(storageError)
  return i
}
function sync() {
  sequence++
  busy.value = conflict.value = false
  verified.value = account.value = message.value = ''
  pending.value = undefined
  visible.value = !!stamp && stamp === identityStamp() && !!owner() && !!root()
  if (!visible.value) return
  try { pending.value = load() } catch { message.value = storageError }
}
function changed(event: StorageEvent) {
  if (!event.key || event.key === slot() || identityStamp() !== stamp) sync()
}
watch([root, owner, () => props.head.eTag, () => props.stage, () => props.target,
  () => props.body], sync, { deep: true, flush: 'sync' })
watch(() => props.selected, () => { if (busy.value) sync() }, { flush: 'sync' })
onMounted(() => { sync(); window.addEventListener(AUTH_EVENT, sync); window.addEventListener('storage', changed) })
onBeforeUnmount(() => {
  alive = false
  window.removeEventListener(AUTH_EVENT, sync)
  window.removeEventListener('storage', changed)
})

async function run(work: (seq: number) => Promise<void>) {
  if (busy.value || props.disabled || !active(sequence)) return
  const seq = ++sequence
  busy.value = true
  message.value = verified.value = ''
  try { await work(seq) }
  catch (error) {
    if (active(seq)) message.value = error instanceof DOMException || error instanceof SyntaxError ||
      error instanceof Error && error.message === storageError ? storageError : unknown
  } finally { if (active(seq)) busy.value = false }
}
async function locked(seq: number, expected: PendingRenewal | undefined, work: () => Promise<void>) {
  if (!navigator.locks) { message.value = lockError; return }
  let entered = false
  try {
    await navigator.locks.request(slot(), async () => {
      entered = true
      if (!active(seq)) return
      if (!same(load(), expected)) { sync(); return }
      await work()
    })
  } catch (error) {
    if (entered) throw error
    if (active(seq)) message.value = lockError
  }
}
function clear(i: PendingRenewal) {
  if (!same(load(), i)) { sync(); return false }
  localStorage.removeItem(slot())
  pending.value = undefined
  return true
}
function accept(i: PendingRenewal, r: RenewalReceipt) {
  if (!matchesRenewal(i, r)) { message.value = unknown; return }
  if (!clear(i)) return
  if (Date.parse(r.expiresAt) <= Date.now()) { message.value = '查回的证明已过期，请重新办理续证'; return }
  if (i.target !== props.target || i.tag !== props.head.eTag || id(r.bpId) !== customer.value ||
    r.legalEntityKey !== props.body.legalEntityKey || props.disabled) {
    message.value = '原续证已查回，当前步骤已变化，请核对后重新选证'
    return
  }
  emit('select', id(r.proofId)!)
  message.value = '续证编号已带入，请核对后继续办理'
}
function rejection(error: unknown) {
  const r = (error as { response?: { headers?: Record<string, unknown>; status: number; data?: { code?: string } } })?.response
  if (r && noStore(r.headers?.['cache-control']) && r.data && Object.hasOwn(r.data, 'code') && typeof r.data.code === 'string')
    return { status: r.status, code: r.data.code }
}
async function send(seq: number, i: PendingRenewal, first: boolean) {
  let result: RenewalReceipt
  try {
    result = await http.post<never, RenewalReceipt>(api, i.input, { headers: { 'Idempotency-Key': i.commandId }, transformResponse })
  } catch (error) {
    if (!active(seq) || !same(load(), i)) return
    const failure = rejection(error)
    if (!failure) { message.value = unknown; return }
    const { status, code } = failure
    if (status === 409 && code === 'COMMAND_IDEMPOTENCY_CONFLICT') {
      conflict.value = true
      message.value = '续证原号对应其他内容，请查回原件核对'
      return
    }
    if (status === 503 && code === 'TECHNICAL_RETRY') { message.value = '本次已回滚，可按原编号重试续证'; return }
    const hint = status === 404 && code === 'BUSINESS_PARTNER_NOT_FOUND' ? denied
      : status === 409 && code === 'ACCOUNT_ORIGINAL_REPLAYED' ? '请等待来源提供新的账户证明，再办理续证'
        : status === 503 && code === 'OWNER_PARTICIPANT_UNPROVEN' ? '请核对客户关系、账户来源和签认状态后重新办理'
          : status === 400 && ['FIELD_INVALID', 'UNKNOWN_FIELD', 'FIELD_REQUIRED'].includes(code) ? '请核对账户和客户关系后重新办理' : ''
    if (hint && first && clear(i)) message.value = hint
    else message.value = hint ? hint + '。' + unknown : unknown
    return
  }
  if (active(seq)) accept(i, result)
}
function start() {
  const a = id(account.value), bp = customer.value, legal = props.body.legalEntityKey
  if (!a || !bp || !legal || !props.target || pending.value) return
  return run(seq => locked(seq, undefined, async () => {
    const tag = props.head.eTag
    let current: QuoteReceipt
    let mapping: MappingRead
    try {
      current = (await http.get<never, QuoteReply<QuoteReceipt>>('/quotations/formal/' + root())).data
      if (!active(seq)) return
      if (!current || quoteOwner(current) !== owner() || id(current.quoteId) !== root() || current.eTag !== tag ||
        current.phase !== props.head.phase || current.versionNo !== props.head.versionNo ||
        current.body?.legalEntityKey !== legal || current.body.offerKey !== props.body.offerKey) {
        message.value = '报价已变化，请重新读取后办理续证'
        return
      }
      mapping = await http.get<never, MappingRead>('/main/v1/bp/mapping?' +
        new URLSearchParams({ legalEntityKey: legal, accountId: a }), { transformResponse })
    } catch (error) {
      if (active(seq)) message.value = [401, 403, 404].includes(rejection(error)?.status ?? 0)
        ? denied : '未能读取报价或账户关系，请重新核对后办理'
      return
    }
    if (!active(seq) || props.disabled || load() || id(account.value) !== a) return
    const input = renewalInput(mapping, legal, a, bp)
    if (!input) { message.value = '账户与当前报价客户的关系未核实，请核对受理单和伙伴映射'; return }
    const i: PendingRenewal = { owner: owner(), root: root(), tag, target: props.target,
      commandId: crypto.randomUUID(), input, status: 'UNKNOWN' }
    if (!validRenewal(i) || !revisionOf(tag, i.root)) { message.value = '请重新读取当前报价'; return }
    localStorage.setItem(slot(), JSON.stringify(i))
    pending.value = i
    await send(seq, i, true)
  }))
}
async function lookup(seq: number, i: PendingRenewal, resend: boolean) {
  let result: RenewalReceipt
  try {
    result = await http.get<never, RenewalReceipt>(api + '/' + i.commandId + '?' +
      new URLSearchParams({ legalEntityKey: i.input.legalEntityKey }), { transformResponse })
  } catch (error) {
    if (!active(seq)) return
    const failure = rejection(error)
    if (failure?.status === 404 && failure.code === 'BUSINESS_PARTNER_NOT_FOUND') {
      if (resend && same(load(), i)) return send(seq, i, false)
      message.value = denied + '。' + unknown
    } else message.value = unknown
    return
  }
  if (!active(seq) || !same(load(), i)) return
  if (resend) accept(i, result)
  else {
    if (!matchesRenewal(i, result)) { message.value = unknown; return }
    verified.value = id(result.proofId)!
    message.value = '已核实原续证，等待页面锁释放后带入'
    await locked(seq, i, async () => accept(i, result))
  }
}
function recover() {
  const i = pending.value
  if (i) return run(seq => lookup(seq, i, false))
}
function retry() {
  const i = pending.value
  if (i && !conflict.value) return run(seq => locked(seq, i, () => lookup(seq, i, true)))
}
</script>

<style scoped>
.mapping-renewal { display: flex; flex-wrap: wrap; align-items: center; gap: .5rem; flex-basis: 100%; }
.mapping-renewal code { overflow-wrap: anywhere; }
.mapping-renewal input, .mapping-renewal button { padding: .35rem .55rem; font: inherit; }
</style>
