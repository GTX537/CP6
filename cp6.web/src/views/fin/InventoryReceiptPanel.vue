<template>
  <section class="inventory" aria-labelledby="inventory-title">
    <header>
      <h3 id="inventory-title">{{ t('title') }}</h3>
      <small>{{ t('boundary') }}</small>
    </header>
    <form @submit.prevent="prepare">
      <label>{{ t('book') }}
        <select v-model="ledger" :disabled="locked" required>
          <option value="">{{ t('choose') }}</option>
          <option v-for="b in books" :key="b.id" :value="b.id">{{ b.legalEntityKey }} · {{ b.ledgerKey }}</option>
        </select>
      </label>
      <label>{{ t('receipt') }}<input v-model.trim="receipt" name="receipt" :disabled="locked" required /></label>
      <label>{{ t('part') }}<input v-model.trim="part" name="part" :disabled="locked" required /></label>
      <button :disabled="locked || busy || !uuid(receipt) || !uuid(part) || !uuid(ledger)">{{ t('prepare') }}</button>
    </form>
    <dl v-if="row">
      <div><dt>{{ t('item') }}</dt><dd>{{ row.item }} · {{ row.quantity }} {{ row.uom }}</dd></div>
      <div><dt>{{ t('root') }}</dt><dd>{{ row.stockRoot }}</dd></div>
      <div><dt>{{ t('movement') }}</dt><dd>{{ row.movementId }}</dd></div>
      <div><dt>{{ t('occurred') }}</dt><dd>{{ row.occurredAt }}</dd></div>
      <div><dt>{{ t('known') }}</dt><dd>{{ row.knowledgeAt }}</dd></div>
      <div v-if="row.request?.sourceAmount"><dt>{{ t('raw') }}</dt>
        <dd>{{ row.request.sourceAmount.amount }} {{ row.request.sourceAmount.currency }}</dd></div>
      <div v-if="row.effectId"><dt>{{ t('effect') }}</dt><dd>{{ row.effectId }}</dd></div>
    </dl>
    <p v-if="notice" role="status" aria-live="polite">{{ t(notice) }}</p>
    <p v-if="resultText" class="result">{{ resultText }}</p>
    <p v-if="saved || last">{{ t('original') }} {{ (saved?.prepared ?? last)?.request?.binding.commandId }}</p>
    <div class="actions">
      <button v-if="row?.request && (!saved || saved.retry)" data-action="write" :disabled="busy" @click="write">
        {{ t(saved?.retry ? 'retry' : row.operation === 'INV-C01' ? 'register' : 'value') }}
      </button>
      <button v-if="saved || last" :disabled="busy" @click="recover">{{ t('recover') }}</button>
      <button v-if="saved?.retry" :disabled="busy" @click="clearDraft">{{ t('discard') }}</button>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { inventoryReceipt as api, type InventoryBook, type InventoryPreparation } from '@/api/fin/inventoryReceipt'
import { field, forget, matchOriginal, matchReceipt, readRecovery, remember, text, uuid, validIntent, type Recovery } from './inventoryReceiptRecovery'

const zh = {
  title: '采购收货价值', boundary: '每次核对一条实收行。确认价值只生成原价值层和暂估候选，凭证另行处理。',
  book: '核算账套', choose: '选择账套', receipt: '采购收货编号', part: '实收行编号', prepare: '核对来源',
  item: '物料与数量', movement: '库存流水', root: '库存根', occurred: '实际发生时间', known: '证据截止时间',
  raw: '原币未舍入金额', effect: '价值效果编号', register: '登记来源', value: '确认收货价值', original: '原命令',
  recover: '查询原结果', retry: '按原请求重试', discard: '放弃已回滚的草稿', registered: '来源已登记，请再次核对来源并确认计价条件。',
  applied: '收货价值已确认', pending: '仍在等待依据，请查询原结果。', denied: '未找到可读取的原件，请核对编号、账套和权限。',
  unknown: '提交结果未知，只能按原命令查询。', retryable: '本次写入已回滚，可以按原请求重试或修改草稿。',
  stale: '来源或期间已变化，本次未写入。请重新核对来源。', conflict: '原命令与请求不一致，请查询原结果。',
  rejected: '原命令已记录范围冲突，未产生价值效果。请核对当前身份和账套。',
  storage: '恢复记录不可用，已停止提交。请保留本页并检查浏览器存储。', failed: '暂时无法核对，请检查权限后重试。',
  OWNERSHIP_UNPROVEN: '权属证据不足，暂不确认库存资产。', OWNERSHIP_CONFLICT: '权属依据冲突，等待核实。',
  PENDING_MISSING_VALUE: '缺少已批准的逐行价格，等待补齐。', POLICY_UNPROVEN: '计价政策未经证实，等待批准。',
  SOURCE_HEAD_STALE: '来源版本已过期，请核实新版本。', CORRECTION_PENDING: '历史价值已保留，当前来源有变化，等待更正。',
  READY: '来源已核对，请确认本行。', APPLIED: '本行已计价。', INV_GATE_PERIOD_NOT_OPEN: '发生日不在开放期间内，请核实日历。',
}
const { t } = useI18n({ useScope: 'local', locale: 'zh-CN', inheritLocale: false, messages: { 'zh-CN': zh } })
const ledger = ref(''), receipt = ref(''), part = ref('')
const row = ref<InventoryPreparation>(), last = ref<InventoryPreparation>()
const saved = ref<Recovery | null>(null), books = ref<InventoryBook[]>([])
const busy = ref(false), broken = ref(false), notice = ref(''), resultText = ref('')
const locked = computed(() => broken.value || !!saved.value && !saved.value.retry && !saved.value.waiting)
let generation = 0
let alive = true
function ticket() {
  const id = ++generation, stamp = identityStamp()
  busy.value = true
  return () => alive && id === generation && identityStamp() === stamp
}
function invalidate() {
  generation++
  busy.value = false
  row.value = last.value = undefined
  resultText.value = notice.value = ''
}
function clearDraft() {
  if (locked.value) return
  if (saved.value?.retry) forget()
  saved.value = null
  invalidate()
}
watch([ledger, receipt, part], clearDraft, { flush: 'sync' })
function target(x: InventoryPreparation) {
  return !!uuid(x.partId) && uuid(x.partId) === uuid(part.value) && uuid(x.receiptId) === uuid(receipt.value) &&
    uuid(x.ledgerId) === uuid(ledger.value)
}
function status(reason: string | null, fallback: string) {
  return reason && Object.hasOwn(zh, reason) ? reason : fallback
}
async function prepare() {
  if (busy.value || locked.value || !uuid(ledger.value) || !uuid(receipt.value) || !uuid(part.value)) return
  clearDraft()
  const current = ticket()
  try {
    const prepared = await api.prepare(uuid(ledger.value), uuid(receipt.value), uuid(part.value))
    if (!current()) return
    if (!target(prepared) || prepared.request && !validIntent(prepared)) { notice.value = 'failed'; return }
    row.value = prepared
    notice.value = status(prepared.reason, status(prepared.state, 'pending'))
  } catch (e) {
    if (current()) notice.value = status(text(field(field(e, 'response'), 'data'), 'message'), 'denied')
  } finally { if (current()) busy.value = false }
}
function accept(prep: InventoryPreparation, reply: unknown) {
  if (!matchOriginal(prep, reply)) {
    notice.value = text(reply, 'kind') === 'PENDING' ? 'pending' : 'unknown'
    const work = field(reply, 'work')
    const epoch = field(work, 'writerEpoch')
    if (text(reply, 'kind') === 'PENDING' && validIntent(prep) &&
        uuid(text(work, 'originalCommandId')) === uuid(prep.request!.binding.commandId) &&
        text(work, 'kind') === prep.operation && uuid(text(work, 'workId')) && text(work, 'checkpoint') &&
        typeof epoch === 'number' && Number.isSafeInteger(epoch) && epoch > 0 &&
        text(work, 'state') === 'WAITING_DEPENDENCY') {
      // 待定已有可查工作。保留原请求，允许核对后继证据，不自动重发。
      saved.value = remember(prep, false, true)
      row.value = undefined
      notice.value = status(prep.reason, 'pending')
    }
    return
  }
  const result = field(reply, 'result')
  const lines = field(result, 'lines')
  const money = field(Array.isArray(lines) ? lines[0] : null, 'roundedAmount')
  resultText.value = prep.operation === 'INV-C01' ? text(field(result, 'sourceFactRef'), 'id') :
    [text(result, 'effectId'), text(money, 'amount'), text(money, 'currency')].join(' · ')
  notice.value = prep.operation === 'INV-C01' ? 'registered' : 'applied'
  finish(prep)
}
function finish(prep: InventoryPreparation) {
  forget()
  saved.value = null
  row.value = undefined
  last.value = prep
}
async function write() {
  const prep = row.value
  if (busy.value || locked.value || !validIntent(prep) || !target(prep)) return
  const current = ticket()
  try {
    try { saved.value = remember(prep, false) }
    catch { broken.value = true; notice.value = 'storage'; return }
    const reply = await api.write(prep)
    if (current()) accept(prep, reply)
  } catch (e) {
    if (!current()) return
    const response = field(e, 'response'), data = field(response, 'data')
    const code = text(field(data, 'problem'), 'code') || text(data, 'message')
    if (code === 'TECHNICAL_RETRY' && field(response, 'status') === 503) {
      saved.value = remember(prep, true)
      notice.value = 'retryable'
    } else if (code.startsWith('INV_GATE_') || code === 'INV_REQUEST_INVALID') {
      forget()
      saved.value = null
      invalidate()
      notice.value = status(code, 'stale')
    } else if (code === 'SCOPE_CONFLICT' && text(data, 'kind') === 'FAILED_NO_EFFECT') {
      notice.value = 'rejected'
      finish(prep)
    } else notice.value = ['COMMAND_BINDING_CONFLICT', 'BUSINESS_EFFECT_CONFLICT'].includes(code) ? 'conflict' : 'unknown'
  } finally { if (current()) busy.value = false }
}
async function recover() {
  const prep = saved.value?.prepared ?? last.value
  if (!validIntent(prep) || !target(prep) || busy.value) return
  const current = ticket()
  const { commandId, scope } = prep.request!.binding
  const query = { commandId, scope }
  try {
    const answer = await api.query(query)
    if (!current()) return
    const receipt = field(answer, 'receipt')
    if (text(answer, 'bindingDigest') !== prep.bindingDigest) { notice.value = 'unknown'; return }
    if (text(answer, 'status') === 'PENDING') {
      accept(prep, { kind: 'PENDING', work: field(answer, 'work') })
      return
    }
    if (text(answer, 'status') === 'FAILED_NO_EFFECT' && matchReceipt(prep, receipt) &&
        text(field(answer, 'problem'), 'code') === 'SCOPE_CONFLICT') {
      notice.value = 'rejected'
      finish(prep)
      return
    }
    if (text(answer, 'status') !== 'COMMITTED' || !matchReceipt(prep, receipt)) { notice.value = 'unknown'; return }
    const original = await api.original(query)
    if (!current()) return
    if (text(field(original, 'receipt'), 'receiptId') !== text(receipt, 'receiptId') ||
        text(field(original, 'receipt'), 'resultDigest') !== text(receipt, 'resultDigest')) { notice.value = 'unknown'; return }
    accept(prep, original)
  } catch { if (current()) notice.value = 'unknown' }
  finally { if (current()) busy.value = false }
}
function init() {
  invalidate()
  saved.value = null
  books.value = []
  ledger.value = receipt.value = part.value = ''
  const stamp = identityStamp()
  try {
    const record = readRecovery()
    if (record) {
      const p = record.prepared
      ledger.value = p.ledgerId
      receipt.value = p.receiptId
      part.value = p.partId
      saved.value = record
      if (record.retry) { row.value = p; notice.value = 'retryable' }
      else { notice.value = 'unknown'; void recover() }
    }
  } catch { broken.value = true; notice.value = 'storage'; return }
  void api.books().then(value => { if (alive && stamp === identityStamp()) books.value = value })
    .catch(() => { if (alive && stamp === identityStamp() && !notice.value) notice.value = 'denied' })
}
onMounted(() => { window.addEventListener(AUTH_EVENT, init); init() })
onUnmounted(() => { alive = false; generation++; window.removeEventListener(AUTH_EVENT, init) })
</script>

<style scoped>
.inventory { padding: 18px; margin: 12px 0; background: var(--el-bg-color); border: 1px solid var(--el-border-color); border-radius: 6px }
h3 { margin: 0 0 6px; font-size: 16px }
small, dt { color: var(--el-text-color-secondary) }
form, .actions { display: flex; flex-wrap: wrap; align-items: end; gap: 12px; margin-top: 14px }
label { display: grid; gap: 5px; flex: 1 1 240px; font-size: 13px }
input, select, button { min-width: 0; font: inherit; padding: 8px; border: 1px solid var(--el-border-color); border-radius: 4px; color: inherit; background: var(--el-bg-color) }
button { color: white; background: var(--el-color-primary); cursor: pointer; padding-inline: 14px }
button:disabled { opacity: .55; cursor: default }
dl { display: grid; grid-template-columns: repeat(auto-fit,minmax(min(100%,260px),1fr)); gap: 12px; font-size: 13px }
dd { margin: 4px 0; font-variant-numeric: tabular-nums }
dd, p { overflow-wrap: anywhere }
.result { font-family: monospace; font-size: 14px }
</style>
