<template>
  <section class="measurement" aria-labelledby="measure-title">
    <h3 id="measure-title">{{ t('title') }}</h3>
    <p>{{ t('scope') }}</p>
    <form @submit.prevent="prepare">
      <label>{{ t('book') }}
        <select v-model="ledger" required :disabled="locked">
          <option value="">{{ t('choose') }}</option>
          <option v-for="b in books" :key="b.id" :value="b.id">{{ b.legalEntityKey }} · {{ b.ledgerKey }}</option>
        </select>
      </label>
      <label>{{ t('work') }}<input v-model.trim="work" required :disabled="locked" /></label>
      <button :disabled="busy || locked || !uuid(ledger) || !uuid(work)">{{ t('prepare') }}</button>
    </form>
    <p v-if="notice" role="status" aria-live="polite">{{ t(notice) }}</p>
    <template v-if="prepared && plan">
      <template v-if="!pending || pending.retry">
      <h4>{{ effect ? t('history') : registered ? t('waiting') : t('preview') }} · {{ t(plan.method) }} · {{ plan.item }}</h4>
      <p>{{ t('occurred') }} {{ prepared.occurredAt }} · {{ t('known') }} {{ prepared.knowledgeAt }}</p>
      <p>{{ t('version') }} {{ prepared.sourceRevision }} · {{ t('pool') }} {{ plan.poolVersion }} ·
        {{ plan.quantity }} {{ plan.uom }} · {{ plan.currency }}</p>
      <template v-if="plan.poolAfter">
        <div class="scroll">
          <table>
            <caption>{{ t('layers') }}</caption>
            <thead><tr><th>{{ t('origin') }}</th><th>{{ t('before') }}</th><th>{{ t('take') }}</th>
              <th>{{ t('after') }}</th><th>{{ t('raw') }}</th><th>{{ t('residue') }}</th><th>{{ t('final') }}</th></tr></thead>
            <tbody><tr v-for="u in plan.uses" :key="u.layerId">
              <td>{{ u.layerId }} · {{ u.layerVersion }} <b v-if="u.provisional">{{ t('provisional') }}</b></td>
              <td>{{ u.beforeQty }}</td><td>{{ u.takeQty }}</td><td>{{ u.afterQty }}</td>
              <td>{{ u.cost.raw }}</td><td>{{ u.cost.residue }}</td><td>{{ u.cost.final }}</td>
            </tr></tbody>
          </table>
          <table>
            <caption>{{ t('lines') }}</caption>
            <thead><tr><th>{{ t('kind') }}</th><th>{{ t('origin') }}</th><th>{{ t('raw') }}</th>
              <th>{{ t('rounded') }}</th><th>{{ t('residue') }}</th><th>{{ t('final') }}</th></tr></thead>
            <tbody><tr v-for="l in plan.lines" :key="l.kind + l.layerId">
              <td>{{ t(l.kind) }}</td><td>{{ l.layerId }}</td><td>{{ l.amount.raw }}</td>
              <td>{{ l.amount.roundedBefore }}</td><td>{{ l.amount.residue }}</td><td>{{ l.amount.final }}</td>
            </tr></tbody>
          </table>
        </div>
        <p>{{ t('INVENTORY') }} {{ plan.total }} · {{ t('VARIANCE') }} {{ plan.variance }} · {{ t('extra') }} {{ plan.extra }}
          · <strong>{{ t('total') }} {{ plan.grandTotal }} {{ plan.currency }}</strong></p>
        <p>{{ t('balance') }} {{ plan.poolAfter.afterQty }} {{ plan.uom }} · {{ plan.poolAfter.afterUnroundedValue }} {{ plan.currency }}
          <span v-if="plan.poolAfter.state === 'EMPTY'">{{ t('empty') }}</span>
          <span v-else>{{ t('average') }} {{ plan.poolAfter.exactAverageNumerator }}/{{ plan.poolAfter.exactAverageDenominator }}
            ≈ {{ plan.poolAfter.displayAverage18 }}</span>
        </p>
      </template>
      </template>
      <p v-if="command">{{ t('command') }} {{ command.binding.commandId }}</p>
      <p v-if="effect">{{ t('effect') }} {{ effect }} · {{ t('receipt') }} {{ receipt }}</p>
      <p v-if="current">{{ t('current') }} {{ current.revision }} · {{ t('pool') }} {{ current.pool }}</p>
      <div class="actions">
        <button v-if="prepared.request && !pending && !effect && !broken" data-action="measure" :disabled="busy" @click="write">{{ t('submit') }}</button>
        <button v-if="prepared.registration && !registered && !pending && !broken" data-action="register" :disabled="busy" @click="write">{{ t('register') }}</button>
        <button v-if="pending?.retry" data-action="retry" :disabled="busy || broken" @click="write">{{ t('retry') }}</button>
        <button v-if="pending?.retry" data-action="discard" :disabled="busy || broken" @click="reset">{{ t('discard') }}</button>
        <button v-if="pending || effect || registered" data-action="recover" :disabled="busy" @click="recover">{{ t('recover') }}</button>
      </div>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import type { InventoryBook } from '@/api/fin/inventoryReceipt'
import { inventoryMeasurement as api, type Measurement } from '@/api/fin/inventoryMeasurement'
import { field, text, uuid } from './inventoryReceiptRecovery'
import { matchesMeasurement, matchesWaiting, validMeasurement, restoreMeasurement, rememberMeasurement,
  forgetMeasurement, type PendingMeasurement } from './inventoryMeasurementRecovery'

const zh = {
  title: '库存层计量', scope: '按专业来源核对本次计量。确认后更新价值层余额，发货、资金和总账状态另行核实。',
  book: '核算账套', choose: '请选择账套', work: '计量业务号', prepare: '核对计量依据', preview: '本次试算', history: '原计量结果',
  occurred: '业务发生', known: '当时切点', version: '原依据版本', pool: '池版本', current: '当前依据版本',
  FIFO: '先进先出', MOVING_AVERAGE: '移动平均', STANDARD: '标准成本', SPECIFIC_IDENTIFICATION: '个别计价',
  layers: '逐层消耗', origin: '价值层', before: '原余量', take: '本次用量', after: '剩余量', raw: '未舍入额', rounded: '舍入额',
  residue: '尾差', final: '确认额', lines: '计价和费用明细', kind: '项目', INVENTORY: '库存价值', VARIANCE: '标准差异',
  FREIGHT: '运费', TAX: '税费', OTHER: '其他费用', extra: '费用合计', total: '总计', balance: '计量后池余额',
  empty: '（空池，无均价）', average: '均价', command: '原命令', effect: '计量效果', receipt: '操作回执',
  submit: '确认计量', recover: '查询原结果', retry: '按原请求重试', discard: '放弃回滚草稿', provisional: '暂估',
  applied: '已确认库存层计量。', provisionalDone: '已按批准金额暂估，请在到期前办理更正。',
  correction: '原计量保留，当前依据已变化，等待更正。', conflict: '原命令与本次请求不同，请查询原结果。',
  unknown: '提交结果未知，只能按原命令查询。', storage: '恢复记录不可用，请保留本页并检查浏览器存储。',
  denied: '未找到可读取的原件，请核对账套、业务号和权限。', retryable: '本次已回滚，可按原请求重试或改稿。',
  stale: '依据或余额已变化，本次未写入，请重新核对。', failed: '计量依据暂时无法核实，请稍后重新核对。',
  MISSING_LAYERS: '可用价值层不足，政策禁止本次计量。', PENDING_MISSING_LAYERS: '可用价值层不足，尚未登记。登记待证不会消耗库存。',
  register: '登记待证', waiting: '待证记录', registered: '已登记待证，未消耗库存。补齐后请重新核对计量依据。',
  continued: '待证工作已完成计量，请重新核对业务号查看计量结果。', changed: '待证依据已变化，请核实原件，等待更正。',
  FUTURE_LAYER: '当前池包含晚于本次发生时点的入库，请核实原发生顺序。',
  INV_GATE_PERIOD_NOT_OPEN: '发生日不在开放期间内，请核实日历。', INV_GATE_ZERO_DENOMINATOR: '分摊权重无效，请核对专业依据。',
  INV_GATE_LAYER_NOT_CURRENT: '原价值层已变化，请核对权属和价格。', INV_GATE_POLICY_UNPROVEN: '计价政策尚未获有效批准。',
  INV_GATE_STANDARD_UNPROVEN: '缺少发生时有效的标准成本或差异政策。', INV_GATE_PROVISIONAL_UNPROVEN: '暂估依据无效、到期或超限。',
  INV_GATE_ALLOCATION_INVALID: '指定层、版本或份额不完整，请重新核对。', INV_GATE_ALLOCATION_OVERLAP: '指定份额重叠或已使用。',
  INV_GATE_FX_INVALID: '请核实汇率原件、版本和有效期。', INV_GATE_BALANCE_UNKNOWN: '余额与层原件不一致，请核对原消耗记录。',
}
const { t } = useI18n({ useScope: 'local', locale: 'zh-CN', inheritLocale: false, messages: { 'zh-CN': zh } })
const books = ref<InventoryBook[]>([]), ledger = ref(''), work = ref(''), notice = ref('')
const pending = ref<PendingMeasurement | null>(null), prepared = ref<Measurement>()
const effect = ref(''), receipt = ref(''), current = ref<{ revision: number; pool: number }>()
const busy = ref(false), broken = ref(false)
const plan = computed(() => prepared.value?.plan)
const command = computed(() => prepared.value?.request ?? prepared.value?.registration)
const registered = ref(false)
const locked = computed(() => broken.value || !!pending.value && !pending.value.retry)
let generation = 0, session = 0, restoring = false, alive = true
function ticket() {
  const seq = ++generation, stamp = identityStamp(), book = uuid(ledger.value), key = uuid(work.value)
  busy.value = true
  return () => alive && seq === generation && stamp === identityStamp() && book === uuid(ledger.value) && key === uuid(work.value)
}
function invalidate() {
  generation++
  busy.value = false
  prepared.value = current.value = undefined
  registered.value = false
  receipt.value = effect.value = notice.value = ''
}
function storageError() { broken.value = true; notice.value = 'storage' }
function reset() {
  if (locked.value || restoring) return
  if (pending.value) {
    try { forgetMeasurement() } catch { storageError(); return }
  }
  pending.value = null
  invalidate()
}
watch([ledger, work], reset, { flush: 'sync' })
function target(p: Measurement) {
  return uuid(p.workId) === uuid(work.value) && uuid(p.ledgerId) === uuid(ledger.value)
}
function accept(p: Measurement, reply: unknown) {
  if (p.registration) {
    if (!target(p) || !matchesWaiting(p, reply)) { notice.value = 'unknown'; return }
    prepared.value = p
    registered.value = true
    const status = text(field(reply, 'current'), 'status')
    notice.value = status === 'CORRECTION_PENDING' ? 'changed' :
      ['APPLIED', 'PROVISIONAL'].includes(status) ? 'continued' : 'registered'
    try { forgetMeasurement(); pending.value = null } catch { storageError() }
    return
  }
  const result = field(reply, 'result'), ack = field(reply, 'receipt')
  if (!target(p) || !matchesMeasurement(p, reply) || effect.value && uuid(text(result, 'effectId')) !== effect.value ||
    receipt.value && uuid(text(ack, 'receiptId')) !== receipt.value) {
    notice.value = 'unknown'
    return
  }
  prepared.value = p
  effect.value = uuid(text(result, 'effectId'))
  receipt.value = uuid(text(ack, 'receiptId'))
  const now = field(reply, 'current'), revision = field(now, 'currentRevision'), pool = field(now, 'poolRevision')
  if (typeof revision === 'number' && Number.isSafeInteger(revision) && revision > 0 &&
      typeof pool === 'number' && Number.isSafeInteger(pool) && pool > 0) current.value = { revision, pool }
  notice.value = text(now, 'status') === 'CORRECTION_PENDING' ? 'correction' :
    p.plan.state === 'PROVISIONAL' ? 'provisionalDone' : 'applied'
  try { forgetMeasurement(); pending.value = null } catch { storageError() }
}
function errorCode(e: unknown) { return text(field(field(e, 'response'), 'data'), 'message') }
async function prepare() {
  if (busy.value || locked.value || !uuid(ledger.value) || !uuid(work.value)) return
  reset()
  if (broken.value) return
  const active = ticket()
  try {
    const reply = await api.prepare(uuid(ledger.value), uuid(work.value))
    if (!active()) return
    const p = field(reply, 'prepared')
    if (!validMeasurement(p) || !target(p)) { notice.value = 'failed'; return }
    if (['TERMINAL', 'PENDING'].includes(text(reply, 'kind'))) { accept(p, reply); return }
    if (text(reply, 'kind') !== 'PREPARED') { notice.value = 'failed'; return }
    prepared.value = p
    if (!p.request) notice.value = p.plan.reason && Object.hasOwn(zh, p.plan.reason) ? p.plan.reason : 'failed'
  } catch (e) {
    if (active()) notice.value = Object.hasOwn(zh, errorCode(e)) ? errorCode(e) : 'denied'
  } finally { if (active()) busy.value = false }
}
async function write() {
  const p = prepared.value
  if (locked.value || busy.value || effect.value || registered.value || !validMeasurement(p) || !target(p)) return
  const body = p.request ?? p.registration
  if (!body) return
  const active = ticket()
  try {
    try { pending.value = rememberMeasurement(p, false) } catch { storageError(); return }
    const reply = await api.write(body)
    if (active()) accept(p, reply)
  } catch (e) {
    if (!active()) return
    const code = errorCode(e), status = field(field(e, 'response'), 'status')
    try {
      if (code === 'TECHNICAL_RETRY' && status === 503) {
        pending.value = rememberMeasurement(p, true)
        notice.value = 'retryable'
      } else if (status === 409 && code.startsWith('INV_GATE_') || status === 400 && code === 'INV_REQUEST_INVALID') {
        forgetMeasurement()
        pending.value = null
        invalidate()
        notice.value = Object.hasOwn(zh, code) ? code : 'stale'
      } else if (status === 409 && code === 'BUSINESS_EFFECT_CONFLICT') {
        forgetMeasurement()
        pending.value = null
        invalidate()
        await prepare()
      } else notice.value = code === 'COMMAND_BINDING_CONFLICT' ? 'conflict' : 'unknown'
    } catch { storageError() }
  } finally { if (active()) busy.value = false }
}
async function recover() {
  const p = pending.value?.prepared ?? prepared.value
  const body = p?.request ?? p?.registration
  if (!p || !body || busy.value || !target(p)) return
  const active = ticket()
  try {
    const { scope, commandId } = body.binding
    const reply = await api.original({ scope, commandId })
    if (active()) accept(p, reply)
  } catch (e) {
    if (active()) {
      if (field(field(e, 'response'), 'status') === 404 && !pending.value) {
        invalidate()
        notice.value = 'denied'
      } else notice.value = 'unknown'
    }
  }
  finally { if (active()) busy.value = false }
}
async function init() {
  const id = ++session, stamp = identityStamp()
  invalidate()
  restoring = true
  ledger.value = work.value = ''
  books.value = []
  broken.value = false
  pending.value = null
  try {
    const saved = restoreMeasurement()
    if (saved) {
      ledger.value = uuid(saved.prepared.ledgerId)
      work.value = uuid(saved.prepared.workId)
      pending.value = saved
      prepared.value = saved.prepared
      notice.value = saved.retry ? 'retryable' : 'unknown'
    }
  } catch { storageError() } finally { restoring = false }
  const valid = () => alive && id === session && stamp === identityStamp()
  try {
    const options = await api.books()
    if (valid()) books.value = options
  } catch { if (valid() && !notice.value) notice.value = 'denied' }
}
onMounted(() => { window.addEventListener(AUTH_EVENT, init); void init() })
onUnmounted(() => { alive = false; generation++; window.removeEventListener(AUTH_EVENT, init) })
</script>

<style scoped>
.measurement { padding: 16px; border: 1px solid var(--el-border-color); margin-bottom: 16px; overflow-wrap: anywhere; }
.measurement h3, .measurement h4 { margin: 0 0 8px; }
form, .actions { display: flex; gap: 12px; flex-wrap: wrap; align-items: end; }
label { display: grid; gap: 6px; }
input, select, button { padding: 7px 10px; font: inherit; border: 1px solid var(--el-border-color); border-radius: 4px; }
input { width: min(320px, 70vw); }
button { cursor: pointer; }
button:disabled { opacity: .55; cursor: default; }
.scroll { overflow-x: auto; }
table { border-collapse: collapse; width: 100%; font-variant-numeric: tabular-nums; }
caption { text-align: left; font-weight: 600; margin-top: 12px; }
td, th { text-align: right; padding: 7px; border-bottom: 1px solid var(--el-border-color); white-space: nowrap; }
td:first-child, th:first-child { text-align: left; }
</style>
