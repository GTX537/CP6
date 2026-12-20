<template>
  <section class="inventory" aria-labelledby="inventory-title">
    <header>
      <h3 id="inventory-title">{{ t('title') }}</h3>
      <small>{{ t('boundary') }}</small>
    </header>
    <form @submit.prevent="prepare()">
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
      <div><dt>{{ t('item') }}</dt><dd>{{ row.item }}</dd></div>
      <div v-if="row.portion"><dt>{{ t('sourceQty') }}</dt><dd>{{ row.portion.sourceQuantity.value }} {{ row.portion.sourceQuantity.uom }}</dd></div>
      <div><dt>{{ t('baseQty') }}</dt><dd>{{ row.quantity }} {{ row.uom }}</dd></div>
      <div v-if="row.portion"><dt>{{ t('ratio') }}</dt><dd>{{ ratio(row.portion) }}</dd></div>
      <div v-if="row.ownership"><dt>{{ t('currentOwner') }}</dt><dd>{{ title(row.ownership) }}</dd></div>
      <div><dt>{{ t('root') }}</dt><dd>{{ row.stockRoot }}</dd></div>
      <div><dt>{{ t('movement') }}</dt><dd>{{ row.movementId }}</dd></div>
      <div><dt>{{ t('occurred') }}</dt><dd>{{ row.occurredAt }}</dd></div>
      <div><dt>{{ t('known') }}</dt><dd>{{ row.knowledgeAt }}</dd></div>
      <div v-if="priceKind"><dt>{{ t('priceBasis') }}</dt><dd>{{ t(priceKind) }}</dd></div>
      <div v-if="row.request?.sourceAmount"><dt>{{ t('raw') }}</dt>
        <dd>{{ row.request.sourceAmount.amount }} {{ row.request.sourceAmount.currency }}</dd></div>
      <div v-if="row.effectId"><dt>{{ t('effect') }}</dt><dd>{{ row.effectId }}</dd></div>
    </dl>
    <p v-if="notice" role="status" aria-live="polite">{{ t(notice) }}</p>
    <p v-if="row?.state === 'PENDING' && !row.request && !row.effectId">{{ t('recheck') }}</p>
    <p v-if="row?.effectId && row.state === 'CORRECTION_PENDING' && notice !== 'CORRECTION_PENDING'">
      {{ t('CORRECTION_PENDING') }}
    </p>
    <section v-if="history" class="history">
      <h4>{{ t(history.operation === 'INV-C02' ? 'valueHistory' : 'registrationHistory') }}</h4>
      <dl>
        <div><dt>{{ t('original') }}</dt><dd>{{ history.request.binding.commandId }}</dd></div>
        <div v-if="history.outcome.work"><dt>{{ t('work') }}</dt><dd>{{ history.outcome.work.workId }}</dd></div>
        <div v-if="history.outcome.receipt"><dt>{{ t('receiptNo') }}</dt><dd>{{ history.outcome.receipt.receiptId }}</dd></div>
        <div v-if="history.outcome.result?.resultId"><dt>{{ t('resultNo') }}</dt><dd>{{ history.outcome.result.resultId }}</dd></div>
        <div><dt>{{ t('originalCut') }}</dt><dd>{{ history.request.binding.createdAt }}</dd></div>
        <div><dt>{{ t('originalOwner') }}</dt><dd>{{ title(history.request.ownership) }}</dd></div>
        <div><dt>{{ t('sourceQty') }}</dt><dd>{{ history.request.portion.sourceQuantity.value }} {{ history.request.portion.sourceQuantity.uom }}</dd></div>
        <div><dt>{{ t('baseQty') }}</dt><dd>{{ history.request.portion.baseQuantity.value }} {{ history.request.portion.baseQuantity.uom }}</dd></div>
        <div><dt>{{ t('ratio') }}</dt><dd>{{ ratio(history.request.portion) }}</dd></div>
        <template v-if="valueLine && history.grniCandidate">
          <div><dt>{{ t('unitPrice') }}</dt><dd>{{ valueLine.unitValue.amount }} {{ valueLine.unitValue.currency }}</dd></div>
          <div><dt>{{ t('raw') }}</dt><dd>{{ valueLine.rawAmount }} {{ valueLine.roundedAmount.currency }}</dd></div>
          <div><dt>{{ t('total') }}</dt><dd>{{ valueLine.roundedAmount.amount }} {{ valueLine.roundedAmount.currency }}</dd></div>
          <div><dt>{{ t('grni') }}</dt><dd>{{ history.grniCandidate.amount.amount }} {{ history.grniCandidate.amount.currency }}</dd></div>
          <div><dt>{{ t('layer') }}</dt><dd>{{ history.grniCandidate.layerId }}</dd></div>
        </template>
      </dl>
    </section>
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
import { field, forget, forgetLocator, locateEffect, matchHistory, matchOriginal, matchReceipt, matchWaiting,
  readLocator, readRecovery, remember, text, uuid, validIntent, type Recovery } from './inventoryReceiptRecovery'

const zh = {
  title: '采购收货价值', boundary: '每次核对一条实收行。确认价值只生成原价值层和暂估候选，凭证另行处理。',
  book: '核算账套', choose: '选择账套', receipt: '采购收货编号', part: '实收行编号', prepare: '核对来源',
  item: '物料', movement: '库存流水', root: '库存根', occurred: '实际发生时间', known: '证据截止时间',
  sourceQty: '源数量', baseQty: '基本数量', ratio: '换算比例（源单位转基本单位）', currentOwner: '当前权属',
  originalOwner: '当时权属', originalCut: '原证据截止时间', buyer: '买方承担风险', unproven: '尚未证实', disputed: '权属冲突',
  registrationHistory: '原登记记录', valueHistory: '原计价结果', receiptNo: '原回执编号', resultNo: '原结果编号',
  work: '待证工作编号', unitPrice: '批准单价', total: '确认金额', grni: 'GRNI 暂估候选', layer: '原价值层编号',
  recheck: '请在依据补齐或生效后再次核对来源，继续办理原实收行。',
  priceBasis: '计价依据', LEGAL_ZERO_WITH_EVIDENCE: '有据合法零', APPROVED_PROVISIONAL_VALUE: '批准暂估，须按期更正',
  raw: '原币未舍入金额', effect: '价值效果编号', register: '登记来源', value: '确认收货价值', original: '原命令',
  recover: '查询原结果', retry: '按原请求重试', discard: '放弃已回滚的草稿', registered: '来源已登记，请再次核对来源并确认计价条件。',
  applied: '收货价值已确认', pending: '仍在等待依据，请查询原结果。', denied: '未找到可读取的原件，请核对编号、账套和权限。',
  unknown: '提交结果未知，只能按原命令查询。', retryable: '本次写入已回滚，可以按原请求重试或修改草稿。',
  stale: '来源或期间已变化，本次未写入。请重新核对来源。', conflict: '原命令与请求不一致，请查询原结果。',
  rejected: '原命令已记录范围冲突，未产生价值效果。请核对当前身份和账套。',
  storage: '恢复记录不可用，已停止提交。请保留本页并检查浏览器存储。', failed: '暂时无法核对，请检查权限后重试。',
  OWNERSHIP_UNPROVEN: '权属证据不足，暂不确认库存资产。', OWNERSHIP_CONFLICT: '权属依据冲突，等待核实。',
  MISSING_VALUE_BLOCKED: '当前政策禁止缺价计量，请核实批准价格。',
  PENDING_MISSING_VALUE: '缺少已批准的逐行价格，等待补齐。', POLICY_UNPROVEN: '计价政策未经证实，等待批准。',
  SOURCE_HEAD_STALE: '来源版本已过期，请核实新版本。', CORRECTION_PENDING: '历史价值已保留，当前来源有变化，等待更正。',
  PROVISIONAL: '已按批准金额暂估，请在到期前办理更正。', READY: '来源已核对，请确认本行。', APPLIED: '本行已计价。', INV_GATE_PERIOD_NOT_OPEN: '发生日不在开放期间内，请核实日历。',
}
const { t } = useI18n({ useScope: 'local', locale: 'zh-CN', inheritLocale: false, messages: { 'zh-CN': zh } })
const ledger = ref(''), receipt = ref(''), part = ref('')
const row = ref<InventoryPreparation>(), last = ref<InventoryPreparation>()
const history = computed(() => row.value?.history)
const priceKind = computed(() => {
  const basis = field(row.value?.request ?? history.value?.request, 'basis')
  const kind = text(field(field(basis, 'methodBasis'), 'missingValue'), 'kind')
  return ['LEGAL_ZERO_WITH_EVIDENCE', 'APPROVED_PROVISIONAL_VALUE'].includes(kind) ? kind : ''
})
const valueLine = computed(() => history.value?.outcome.result?.lines?.[0])
function ratio(portion: InventoryPreparation['portion']) {
  const { numerator, denominator } = portion.conversion.ratio
  return numerator + ' / ' + denominator
}
function title(ownership: InventoryPreparation['ownership']) {
  if (ownership.assetRecognitionState === 'CONFLICT') return t('disputed')
  if (ownership.assetRecognitionState !== 'RECOGNIZED' || ownership.riskOfLoss !== 'BUYER') return t('unproven')
  return [ownership.legalOwner, t('buyer')].join(' · ')
}
const saved = ref<Recovery | null>(null), books = ref<InventoryBook[]>([])
const busy = ref(false), broken = ref(false), notice = ref(''), resultText = ref('')
const locked = computed(() => broken.value || !!saved.value && !saved.value.retry && !saved.value.waiting)
let generation = 0
let alive = true
let restoring = false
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
watch([ledger, receipt, part], () => {
  if (restoring || locked.value) return
  clearDraft()
  try { forgetLocator() } catch { broken.value = true; notice.value = 'storage' }
}, { flush: 'sync' })
function target(x: InventoryPreparation) {
  return !!uuid(x.partId) && uuid(x.partId) === uuid(part.value) && uuid(x.receiptId) === uuid(receipt.value) &&
    uuid(x.ledgerId) === uuid(ledger.value)
}
function status(reason: string | null, fallback: string) {
  return reason && Object.hasOwn(zh, reason) ? reason : fallback
}
async function prepare(expectedEffect?: string) {
  if (busy.value || locked.value || !uuid(ledger.value) || !uuid(receipt.value) || !uuid(part.value)) return
  clearDraft()
  const current = ticket()
  try {
    const prepared = await api.prepare(uuid(ledger.value), uuid(receipt.value), uuid(part.value))
    if (!current()) return
    if (!target(prepared) || prepared.request && !validIntent(prepared) ||
        expectedEffect && uuid(prepared.effectId) !== expectedEffect ||
        prepared.effectId && (!uuid(prepared.effectId) || prepared.request || prepared.operation) ||
        !prepared.effectId && [prepared.state, prepared.reason].includes('CORRECTION_PENDING') ||
        !matchHistory(prepared)) { notice.value = 'failed'; return }
    if (prepared.effectId && prepared.history) {
      locateEffect(prepared, prepared.effectId)
      const pending = readRecovery()
      if (pending?.waiting && target(pending.prepared)) forget()
    }
    row.value = prepared
    notice.value = status(prepared.reason, status(prepared.state, 'pending'))
  } catch (e) {
    if (current()) notice.value = status(text(field(field(e, 'response'), 'data'), 'message'), 'denied')
  } finally { if (current()) busy.value = false }
}
function accept(prep: InventoryPreparation, reply: unknown) {
  if (!matchOriginal(prep, reply)) {
    notice.value = text(reply, 'kind') === 'PENDING' ? 'pending' : 'unknown'
    if (matchWaiting(prep, reply)) {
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
  const basis = field(field(prep.request, 'basis'), 'methodBasis')
  notice.value = prep.operation === 'INV-C01' ? 'registered' :
    text(field(basis, 'missingValue'), 'kind') === 'APPROVED_PROVISIONAL_VALUE' ? 'PROVISIONAL' : 'applied'
  if (prep.operation === 'INV-C02') locateEffect(prep, text(result, 'effectId'))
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
  restoring = true
  saved.value = null
  books.value = []
  ledger.value = receipt.value = part.value = ''
  const stamp = identityStamp()
  try {
    const record = readRecovery()
    const locator = !record || record.waiting ? readLocator() : undefined
    if (locator) {
      ledger.value = locator.ledgerId
      receipt.value = locator.receiptId
      part.value = locator.partId
      void prepare(locator.effectId)
    } else if (record) {
      const p = record.prepared
      ledger.value = p.ledgerId
      receipt.value = p.receiptId
      part.value = p.partId
      saved.value = record
      if (record.retry) { row.value = p; notice.value = 'retryable' }
      else { notice.value = 'unknown'; void recover() }
    }
  } catch { broken.value = true; notice.value = 'storage'; return }
  finally { restoring = false }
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
.history { border-top: 1px solid var(--el-border-color); margin-top: 16px }
.history h4 { margin: 14px 0 0 }
</style>
