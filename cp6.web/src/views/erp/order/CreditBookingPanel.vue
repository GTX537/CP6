<template>
  <section v-if="readable && (number && canOpen || pending || recovered)" class="credit-booking" aria-label="交易信用">
    <strong>交易信用</strong>
    <p v-if="recovered" role="status">已查回 {{ recovered }} 的原结果，请重新读取订单后再操作。</p>
    <p v-if="pending" role="status">
      {{ pending.number }} · {{ pending.retry ? '已确认未提交' : '原命令结果待确认' }} · {{ pending.command }}
      <button v-if="pending.retry" data-credit="retry" :disabled="busy" @click="send(pending)">按原键重试</button>
      <button v-else data-credit="recover" :disabled="busy" @click="recover">查询原结果</button>
      <button v-if="pending.retry" :disabled="busy" @click="discard">放弃本次重试并改稿</button>
    </p>
    <template v-else>
      <button v-if="number && canOpen" :disabled="busy" @click="start">读取信用选项</button>
      <template v-if="options">
        <label>账套
          <select v-model="context" :disabled="busy">
            <option value="">请选择</option>
            <option v-for="book in options.books" :key="book.context" :value="book.context">
              {{ book.legalEntityKey }} / {{ book.ledgerKey }}
            </option>
          </select>
        </label>
        <label>动作
          <select v-model="action" :disabled="busy">
            <option value="ORDER_CREATE">创建</option><option value="ORDER_CONFIRM">确认</option>
            <option value="ORDER_RELEASE">释放订单</option><option value="SHIP_AUTHORIZE">授权发运</option>
          </select>
        </label>
        <button :disabled="busy || !context" @click="load">核对订单与额度</button>
        <div v-if="view">
          <p>{{ observation }} · 目标 {{ target }} · 本次增量 {{ delta }}</p>
          <button v-if="can('credit-evaluate')" :disabled="busy" @click="evaluate">确认仅评估</button>
        </div>
        <div v-if="outcome">
          <p>评估结果 {{ outcome }}。仅供信用核对，不产生销售或发运许可。</p>
          <label v-if="outcome === 'HOLD'">申请理由 <input v-model.trim="reason" maxlength="500" /></label>
          <button v-if="outcome === 'HOLD' && can('credit-exception-request')" :disabled="busy || !reason"
            @click="write('/exceptions', { evaluationRef, reason })">确认申请特批</button>
          <button v-if="can('credit-reserve') && (outcome === 'PASS' || outcome === 'HOLD' && state === 'APPROVED')"
            :disabled="busy || !!reservation" @click="reserve">确认预留额度</button>
        </div>
        <div v-if="context">
          <label>预留或特批编号 <input v-model.trim="lookup" :disabled="busy" /></label>
          <button :disabled="busy || !uuid(lookup)" @click="readObject('reservations')">查询预留</button>
          <button :disabled="busy || !uuid(lookup)" @click="readObject('exceptions')">查询特批</button>
        </div>
        <div v-if="exception && state === 'REQUESTED' && can('credit-exception-decide')">
          <label>金额上限 <input v-model.trim="maximum" inputmode="decimal" /></label>
          <label>币种 <input v-model.trim="currency" maxlength="3" /></label>
          <label>有效期至（UTC） <input v-model.trim="until" placeholder="YYYY-MM-DDTHH:mm:ss.sssZ" /></label>
          <label>决定依据（财务原件引用 JSON） <input v-model.trim="evidence" /></label>
          <label>决定理由 <input v-model.trim="reason" maxlength="500" /></label>
          <button :disabled="busy" @click="decide('APPROVED')">确认批准</button>
          <button :disabled="busy" @click="decide('REJECTED')">确认拒绝</button>
        </div>
      </template>
      <p v-if="state" role="status">{{ state }} · {{ lookup }}
        <span v-if="reservation">本次增量 {{ text(reservation, 'delta') }}，到期 {{ text(reservation, 'expiresAt') }}</span>
        <span v-if="exception">已使用 {{ field(exception, 'used') }} 次</span>
        <button v-if="context && state === 'RESERVED' && can('credit-reserve')" :disabled="busy"
          @click="write('/reservations/' + lookup + '/release', {}, text(reservation, 'eTag'))">确认释放预留</button>
        <button v-if="context && state === 'APPROVED' && can('credit-exception-decide')" :disabled="busy"
          @click="write('/exceptions/' + lookup + '/revoke', {}, text(exception, 'eTag'))">确认撤销特批</button>
      </p>
    </template>
    <p v-if="notice" role="alert">{{ notice }}</p>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { readOrderCreditExposure } from '@/api/fin/creditExposure'
import { booking, evaluationBody, field, matchReceipt, pendingKey, prefix, readPending, text, uuid,
  type CreditIntent, type Options } from '@/api/fin/creditBooking'

const props = defineProps<{ number?: string; draftRevision: number }>()
const permissions = usePermissionStore()
const { t, te } = useI18n({ useScope: 'local', fallbackLocale: 'zh-CN', messages: { 'zh-CN': {
  CREDIT_LIMIT_EXCEEDED: '信用额度不足，请核对订单金额和当前敞口。',
  EXCEPTION_REQUIRED: '需要特批，请先提交申请。', EXCEPTION_INVALID: '特批不可用，请核对主体、上限和有效期。',
  EXCEPTION_CONFLICT: '特批已有新决定，请重新查询。', CREDIT_WRITER_INACTIVE: '当前账套尚未启用信用预留。',
  EXPOSURE_UNKNOWN: '敞口依据不完整，不能预留。', CREDIT_WRITE_DENIED: '当前身份没有此操作权限。',
  RESERVATION_TERMINAL: '该预留已经结束，请查询当前状态。', RESERVATION_CONFLICT: '该交期已有预留，请查询原预留。',
  COMMAND_KEY_REUSED: '原键与请求内容冲突，请核对原结果。', TECHNICAL_RETRY: '事务已回滚，可以按原键重试。',
  changed: '依据已变化，请重新核对订单与额度。', pending: '结果待确认，请查询原命令。',
  refused: '本次未提交，请核对权限、订单及业务依据。', invalid: '请检查特批金额、有效期和原件引用。',
  unknown: '当前信用来源未证实或不可读，请稍后重新核对。',
} } })
const readable = computed(() => ['query', 'credit-exposure-read', 'credit-result-read'].every(k => permissions.has('fin-cost:' + k)))
const canOpen = computed(() => permissions.has('fin-cost:credit-options-read'))
const options = ref<Options>()
const can = (code: string) => permissions.has('fin-cost:' + code) && options.value?.actions.includes(code)
const pending = ref(readPending()), recovered = ref('')
const busy = ref(false), notice = ref(''), context = ref(''), action = ref('ORDER_CONFIRM')
const reason = ref(''), maximum = ref(''), currency = ref(''), until = ref(''), evidence = ref('')
const view = shallowRef<unknown>(), evaluationRef = shallowRef<unknown>(), outcome = ref('')
const observation = ref(''), reservation = shallowRef<unknown>(), exception = shallowRef<unknown>(), lookup = ref('')
const state = computed(() => text(reservation.value ?? exception.value, 'state'))
const target = computed(() => text(field(view.value, 'subject'), 'targetCommittedPolicyAmount'))
const delta = computed(() => text(field(view.value, 'subject'), 'exposureDeltaPolicyAmount'))
let serial = 0, stamp = identityStamp()
function clear() {
  serial++; busy.value = false; notice.value = ''; recovered.value = ''; view.value = evaluationRef.value = undefined
  exception.value = reservation.value = undefined
  outcome.value = lookup.value = reason.value = maximum.value = currency.value = until.value = evidence.value = ''
}
function reset() {
  options.value = undefined; context.value = ''; clear(); pending.value = readPending()
}
watch(() => [props.number, props.draftRevision, readable.value, canOpen.value], reset, { flush: 'sync' })
watch([context, action], clear, { flush: 'sync' })
watch(lookup, () => { serial++; busy.value = false; exception.value = reservation.value = undefined }, { flush: 'sync' })
function identityChanged() {
  if (stamp === identityStamp()) return
  stamp = identityStamp(); reset()
}
window.addEventListener(AUTH_EVENT, identityChanged)
window.addEventListener('storage', identityChanged)
onBeforeUnmount(() => {
  serial++; window.removeEventListener(AUTH_EVENT, identityChanged); window.removeEventListener('storage', identityChanged)
})
function begin() {
  const ticket = ++serial
  busy.value = true; notice.value = ''
  return () => ticket === serial && stamp === identityStamp() && readable.value
}
async function start() {
  reset()
  if (!props.number || pending.value) return
  const current = begin()
  try {
    const result = await booking.options(props.number)
    if (!current()) return
    if (result.number !== props.number || !uuid(result.orderId) || !result.books.length) throw Error()
    options.value = result
    if (result.books.length === 1) context.value = result.books[0]!.context
  } catch { if (current()) notice.value = t('unknown') } finally { if (current()) busy.value = false }
}
async function load() {
  clear()
  const o = options.value, book = o?.books.find(b => b.context === context.value)
  if (!o || !book) return
  const current = begin()
  try {
    const exposure = await readOrderCreditExposure(context.value, book.legalEntityKey, o.customer, new AbortController().signal, action.value)
    if (!current()) return
    if (typeof exposure === 'string') throw Error()
    const v = await booking.order(context.value, o.orderId, action.value)
    if (!current()) return
    const subject = field(v, 'subject')
    if (uuid(field(field(subject, 'orderRef'), 'id')) !== uuid(o.orderId) || field(subject, 'action') !== action.value
      || field(v, 'sourceCompleteness') !== 'COMPLETE') throw Error()
    const policy = await booking.policy(context.value, action.value)
    if (!current()) return
    if (!text(field(policy, 'policyRef'), 'digest') || text(field(policy, 'policyRef'), 'digest') !== text(field(v, 'policyRef'), 'digest')) throw Error()
    observation.value = `应收 ${exposure.arBooked}，未开票 ${exposure.unbilled}，预留 ${exposure.reserved} ${exposure.currency}，截至 ${exposure.sourceAsOf}`
    view.value = v
  } catch { if (current()) notice.value = t('unknown') } finally { if (current()) busy.value = false }
}
async function evaluate() {
  const current = begin()
  try {
    const body = await evaluationBody(view.value, crypto.randomUUID())
    if (current()) { busy.value = false; await write('/evaluations', body) }
  } catch { if (current()) { busy.value = false; notice.value = t('unknown') } }
}
function reserve() {
  return write('/reservations', { evaluationRef: evaluationRef.value, exceptionId: uuid(field(exception.value, 'id')) ?? null, supersedes: null })
}
function decide(decision: string) {
  let evidenceRef: unknown
  try { evidenceRef = JSON.parse(evidence.value) } catch { notice.value = t('invalid'); return }
  return write('/exceptions/' + lookup.value + '/decisions', { decision, maximum: { amount: maximum.value, currency: currency.value },
    validTo: until.value, evidenceRef, reason: reason.value }, text(exception.value, 'eTag'))
}
async function readObject(kind: 'exceptions' | 'reservations') {
  const id = uuid(lookup.value)
  if (!id || !options.value) return
  exception.value = reservation.value = undefined
  const current = begin()
  try {
    const row = await booking.read(context.value, '/' + kind + '/' + id)
    if (!current()) return
    const subject = field(row, 'subject')
    if (uuid(field(row, 'id')) !== id || !text(row, 'eTag') || !text(row, 'state') || !text(row, 'revision')
      || field(subject, 'action') !== action.value || uuid(field(field(subject, 'orderRef'), 'id')) !== uuid(options.value.orderId)) throw Error()
    lookup.value = id
    if (kind === 'reservations') reservation.value = row
    else exception.value = row
  } catch { if (current()) notice.value = t('unknown') } finally { if (current()) busy.value = false }
}
function write(path: string, fields: Record<string, unknown>, tag?: string) {
  if (!options.value || !props.number || busy.value || pending.value || sessionStorage.getItem(pendingKey)) return
  const command = text(fields, 'commandId') ?? crypto.randomUUID()
  return send({ command, stamp, number: props.number, order: options.value.orderId, context: context.value, action: action.value,
    route: prefix + path, body: JSON.stringify({ ...fields, commandId: command }), tag: tag ?? null, retry: false })
}
function discard() {
  if (!pending.value?.retry || busy.value) return
  sessionStorage.removeItem(pendingKey); reset()
}
function recover() { if (pending.value) return send(pending.value, true) }
async function send(input: CreditIntent, query = false) {
  if (busy.value || input.stamp !== identityStamp() || !readable.value) return
  const p = { ...input, retry: false }
  const current = begin()
  try {
    sessionStorage.setItem(pendingKey, JSON.stringify(p))
    pending.value = p
    const response = query ? await booking.recover(p) : await booking.post(p)
    if (!current() || pending.value?.command !== p.command) return
    const result = query && field(response, 'kind') === 'EVALUATION' ? field(response, 'value') : response
    if (!matchReceipt(p, result)) { notice.value = t('pending'); return }
    sessionStorage.removeItem(pendingKey); pending.value = undefined
    if (props.number && props.number !== p.number) { reset(); return }
    if (!options.value) recovered.value = p.number + ' · ' + (text(result, 'status') ?? '')
    const res = field(result, 'reservation'), ex = field(result, 'exception')
    lookup.value = uuid(field(res ?? ex, 'id')) ?? ''
    reservation.value = res; exception.value = ex
    if (p.route.endsWith('/evaluations')) {
      evaluationRef.value = field(result, 'evaluationRef')
      outcome.value = text(field(field(result, 'evaluation'), 'evaluation'), 'outcome') ?? ''
      if (recovered.value) recovered.value = p.number + ' · ' + outcome.value + ' · ' + text(evaluationRef.value, 'id')
    }
  } catch (error) {
    if (!current()) return
    const response = field(error, 'response'), status = field(response, 'status'), code = text(field(response, 'data'), 'code')
    if (query || !code || typeof status !== 'number' || status >= 500 && code !== 'TECHNICAL_RETRY') {
      notice.value = t('pending'); return
    }
    if (code === 'TECHNICAL_RETRY' || status === 409 && ['CREDIT_WRITER_INACTIVE', 'LOCK_ORDER_VIOLATION',
      'CREDIT_ORIGINAL_PENDING', 'RESERVATION_CONFLICT', 'CREDIT_RETRY_ORIGINAL_LOOKUP'].includes(code)) {
      pending.value = { ...p, retry: true }; sessionStorage.setItem(pendingKey, JSON.stringify(pending.value))
    } else if (code !== 'COMMAND_KEY_REUSED' && [400, 403, 404, 409, 412, 422, 428].includes(status)) {
      sessionStorage.removeItem(pendingKey); pending.value = undefined; clear()
    }
    notice.value = t(te(code, 'zh-CN') ? code : status === 412 ? 'changed' : 'refused')
  } finally { if (current()) busy.value = false }
}
</script>

<style scoped>
.credit-booking { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; padding-block: 10px; }
.credit-booking p { margin: 0; }
.credit-booking button, .credit-booking select, .credit-booking input { margin-inline: 4px; padding: 4px 8px; }
.credit-booking [role="alert"] { color: var(--el-color-danger); }
</style>
