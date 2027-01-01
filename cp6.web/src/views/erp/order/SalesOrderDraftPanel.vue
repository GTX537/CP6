<template>
  <el-card v-if="!recoveryOnly || records.length || notice || store.storageFailed" shadow="never" class="sales-draft" :header="t('title')">
    <p v-if="store.storageFailed" role="alert">{{ t('storageError') }}</p>
    <button v-if="quoteOrder && !store.view && !busy" type="button" data-reload-sales
      @click="reloadQuote(quoteOrder.orderId)">{{ t('reloadQuote') }}</button>
    <form v-if="!quoteHead" class="actions" @submit.prevent="openDraft">
        <label>{{ t('orderId') }} <input v-model="lookupId" /></label>
        <button type="submit" :disabled="!isSalesDraftId(lookupId)">{{ t('open') }}</button>
        <button v-if="store.view" type="button" @click="clear">{{ t('clear') }}</button>
    </form>
    <details v-if="!quoteHead">
      <summary>{{ t('manualTitle') }}</summary>
      <p>{{ t('manualHelp') }}</p>
      <form data-original-query class="actions" @submit.prevent="manualQuery">
        <label>{{ t('manualAction') }}
          <select v-model="originalAction" data-original-action :disabled="busy">
            <option v-for="(label, action) in actionLabels" :key="action" :value="action">{{ t(label) }}</option>
          </select>
        </label>
        <label>{{ t('manualKey') }} <input v-model.trim="originalKey" data-original-key maxlength="36" :disabled="busy" autocomplete="off" /></label>
        <button type="submit" :disabled="busy || !isSalesDraftId(originalKey)">{{ t('manualQuery') }}</button>
      </form>
    </details>
    <fieldset v-if="!recoveryOnly" :disabled="busy || !!store.pending || store.storageFailed">
      <form v-if="!store.view && canCreate && !quoteOrder" class="actions" @submit.prevent="create">
        <label>{{ t('organization') }} <input v-model="organization" maxlength="10" required /></label>
        <label>{{ t('sourceKey') }} <input v-model="sourceIntent" maxlength="256" required /></label>
        <label>{{ t('reason') }} <input v-model="reason" maxlength="1000" required /></label>
        <button type="submit">{{ t('create') }}</button>
      </form>
      <template v-if="store.view && store.draft">
        <p class="actions">
          <strong>{{ store.view.orderNumber }}</strong>
          <span v-if="store.view.editingVersion">{{ t('editing', { version: store.view.editingVersion }) }}</span>
          <span>{{ store.view.effectiveVersion ? t('effective', { version: store.view.effectiveVersion }) : t('noEffective') }}</span>
        </p>
        <div v-if="store.view.missingConditions.length" class="conditions" role="status">
          <strong>{{ t('incomplete') }}</strong>
          <ul>
            <li v-for="condition in store.view.missingConditions" :key="condition.conditionId">
              {{ conditionText(condition.conditionId) }}
            </li>
          </ul>
        </div>
        <div v-if="canEdit || quoted" class="editor">
          <label v-if="canEdit">{{ t('note') }}
            <textarea :value="store.draft.notes ?? ''" maxlength="2000" @input="editNotes" />
          </label>
          <QuoteSchedules v-if="quoted && canEdit" :key="store.view.etag" :view="store.view" :body="store.draft" @change="store.revise" />
          <div v-if="canEdit && !quoted" class="actions">
            <label>{{ t('sourceEvidenceId') }} <input v-model="evidenceId" name="evidence-id" maxlength="36" /></label>
            <label>{{ t('sourceEvidenceVersion') }} <input v-model="evidenceVersion" name="evidence-version" maxlength="20" /></label>
            <label>{{ t('sourceEvidenceDigest') }} <input v-model="evidenceDigest" name="evidence-digest" maxlength="64" /></label>
            <button type="button" :disabled="!canAddEvidence" @click="addEvidence">{{ t('addEvidence') }}</button>
          </div>
          <ul v-if="canEdit && !quoted && store.draft.supplementalSourceEvidence?.length" class="lines">
            <li v-for="(reference, index) in store.draft.supplementalSourceEvidence" :key="index" class="actions">
              <span>{{ reference.evidenceId }} · {{ reference.evidenceVersion }}</span>
              <button type="button" @click="removeEvidence(index)">{{ t('removeEvidence') }}</button>
            </li>
          </ul>
          <ul v-if="store.draft.lines.length" class="lines">
            <li v-for="line in store.draft.lines" :key="line.orderLineId ?? line.displaySequence">
              <div class="actions">
                <span>{{ line.displaySequence }} · {{ t(line.lineKind === 'GOODS' ? 'goods' : 'service') }}</span>
                <span v-if="line.item">{{ line.item.evidenceId }}</span>
                <span v-if="line.quantity">{{ t('quantity') }} {{ line.quantity.value }}</span>
                <span v-if="line.priceTerms">{{ t('unitPrice') }} {{ line.priceTerms.unitPrice }}</span>
                <span v-if="quoted">{{ t('sourceLine') }} {{ line.sourceLine?.evidenceId }}
                  · {{ t('tax') }} {{ amounts.get(line.orderLineId)?.tax }} · {{ t('gross') }} {{ amounts.get(line.orderLineId)?.gross }}</span>
                <button v-else type="button" @click="removeLine(line.displaySequence)">{{ t('removeLine') }}</button>
              </div>
              <div v-for="(share, index) in shares(line.orderLineId)" :key="share.scheduleId ?? index" class="actions share">
                <span>{{ share.requiredDate?.date ?? share.requiredDate?.instantUtc }}</span>
                <span>{{ t('quantity') }} {{ share.quantity.value }}</span>
                <button v-if="canEdit" type="button" @click="removeShare(share)">{{ t('removeSchedule') }}</button>
              </div>
            </li>
          </ul>
          <div v-if="canEdit" class="actions">
            <button v-if="!quoted" type="button" :disabled="store.draft.lines.length >= 200" @click="addLine">{{ t('addLine') }}</button>
            <button type="button" @click="save">{{ t('save') }}</button>
          </div>
          <div v-if="!quoted && store.view.editingVersion" class="editor">
            <div class="actions">
              <label>{{ t('importFile') }} <input type="file" accept=".csv,.xlsx" @change="fileChanged" /></label>
              <a :href="csvTemplate" download="sales-draft-lines.csv">{{ t('importTemplate') }}</a>
              <button type="button" :disabled="!file" @click="preview">{{ t('preview') }}</button>
              <button v-if="store.preview" type="button" :disabled="store.preview.errors.length > 0" @click="confirmImport">
                {{ t('confirmImport') }}
              </button>
            </div>
            <section v-if="store.preview" role="status">
              <p>{{ t('previewRows', { count: store.preview.rowCount }) }}</p>
              <ul>
                <li v-for="(issue, index) in store.preview.errors" :key="index">
                  {{ t('rowIssue', { row: issue.row, field: issue.field }) }} · {{ errorText(issue.code) }}
                </li>
              </ul>
            </section>
          </div>
        </div>
        <form v-if="canDiscard && store.view.editingVersion" class="actions" @submit.prevent="discard">
          <p v-if="quoted">{{ t('wholeExplanation') }}</p>
          <label>{{ t('reason') }} <input v-model="discardReason" data-discard-reason maxlength="1000" required /></label>
          <button type="submit" data-discard :disabled="!discardReason.trim()">{{ t(quoted ? 'wholeDiscard' : 'discard') }}</button>
        </form>
      </template>
    </fieldset>
    <div v-for="record in records" :key="record.commandKey" role="status" class="actions">
      <strong>{{ t('originalOperation', { action: t(record.quoted && record.operation === 'ORD_DRAFT_CANCEL'
        ? 'wholeDiscard' : actionLabels[record.operation]) }) }}</strong>
      {{ t(record.retryConfirmed ? store.retryKey === record.commandKey ? 'rolledBack' : 'rolledBackChanged' : 'unknown') }}
      <span v-if="record.targetId">{{ t('orderId') }} {{ record.targetId }}</span>
      <span>{{ t('manualKey') }} {{ record.commandKey }}</span>
      <button v-if="record.retryConfirmed && record === store.pending && store.retryKey === record.commandKey && writable(record.operation)"
        type="button" :disabled="busy" @click="retry(record)">{{ t('retry') }}</button>
      <button v-if="record.retryConfirmed" type="button" :disabled="busy" @click="releaseRetry(record)">{{ t('modify') }}</button>
      <button v-else type="button" :disabled="busy" @click="recover(record)">{{ t('recover') }}</button>
    </div>
    <p v-if="notice" role="status">{{ notice }}</p>
  </el-card>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { salesOrderDraft, type SalesDraftCommand, type SalesDraftOperation, type SalesDraftSchedule, type SalesDraftView } from '@/api/erp/salesOrderDraft'
import { isSalesDraftId, matchesSalesDraftReceipt, matchesSalesLocator, nextSalesDraftRevision, salesLock, salesScopeIndex,
  salesPrefix, useSalesOrderDraftStore, type Pending } from '@/stores/salesOrderDraft'
import type { QuoteReceipt } from '../quote/formalQuoteContract'
import { quoteOwner } from '../quote/quoteDocument'
import { eqId, validQuoteDraft, type QuoteOrder } from '../quote/quoteOrderChecks'
import { noStore } from '../quote/quoteDownload'
import QuoteSchedules from './QuoteSchedules.vue'
import { salesDraftMessages } from './salesDraftMessages'

const props = defineProps<{ canCreate: boolean; canEdit: boolean; canDiscard: boolean; quoteOrder?: QuoteOrder; quoteHead?: QuoteReceipt }>()
const emit = defineEmits<{ discarded: [] }>()
const { t, te } = useI18n({ useScope: 'local', messages: salesDraftMessages, fallbackLocale: 'zh-CN' })
const store = useSalesOrderDraftStore()
const quoted = computed(() => store.view?.sourceKind === 'QTN')
const amounts = computed(() => new Map<string | null, NonNullable<SalesDraftView['quoteLines']>[number]['allocation']>(
  store.view?.quoteLines?.map(l => [l.orderLineId, l.allocation])))
const recoveryOnly = computed(() => !!props.quoteHead && !props.quoteOrder)
const records = computed(() => store.records.filter(c => props.quoteOrder ? eqId(c.targetId, props.quoteOrder.orderId)
  : !props.quoteHead || eqId(c.quoteId, props.quoteHead.quoteId)))
const lookupId = ref('')
const originalKey = ref('')
const originalAction = ref<SalesDraftOperation>('ORD_DRAFT_SAVE')
const actionLabels = { ORD_DRAFT_SAVE: 'save', ORD_DRAFT_CANCEL: 'discard', ORD_DRAFT_CREATE: 'create',
  ORD_DRAFT_IMPORT_CONFIRM: 'confirmImport' } as const
const organization = ref('')
const sourceIntent = ref('')
const reason = ref('')
const discardReason = ref('')
const evidenceId = ref('')
const evidenceVersion = ref('')
const evidenceDigest = ref('')
const sourceFileOwner = 'Main.File.Content.v1'
const canAddEvidence = computed(() => {
  const current = store.draft?.supplementalSourceEvidence ?? []
  return current.length < 200 && isSalesDraftId(evidenceId.value) && /^[1-9][0-9]*$/.test(evidenceVersion.value)
    && /^[0-9a-f]{64}$/.test(evidenceDigest.value)
    && !current.some(reference => reference.evidenceId.toLowerCase() === evidenceId.value.toLowerCase()
      && reference.evidenceVersion === evidenceVersion.value)
})
const file = shallowRef<File>()
const busy = ref(false)
const notice = ref('')
const csvTemplate = 'data:text/csv;charset=utf-8,' + encodeURIComponent(
  'rowKey,lineKind,item,quantity,priceTerms,scheduleQuantity,requiredDate,supplyTarget,sourceLine\r\n',
)
let request = 0
let checking: { current: number; record: Pending } | undefined

function clearEvidenceInput() {
  evidenceId.value = evidenceVersion.value = evidenceDigest.value = ''
}

function identityChanged() {
  if (store.stamp === stampNow()) return
  request++
  store.syncIdentity()
  originalKey.value = ''
  originalAction.value = 'ORD_DRAFT_SAVE'
  lookupId.value = organization.value = sourceIntent.value = reason.value = discardReason.value = notice.value = ''
  clearEvidenceInput()
  file.value = undefined
  busy.value = false
}
store.syncIdentity(props.quoteHead ? quoteOwner(props.quoteHead) : undefined)
function writable(operation: SalesDraftOperation) {
  return !recoveryOnly.value && (operation === 'ORD_DRAFT_CREATE' ? props.canCreate :
    operation === 'ORD_DRAFT_CANCEL' ? props.canDiscard : props.canEdit)
}
watch(() => [props.canEdit, props.canDiscard, props.canCreate], ([edit, discard], [wasEdit, wasDiscard]) => {
  if (store.retryCommand && !writable(store.retryCommand.operation)) store.invalidateEditing()
  if (store.view && (edit && !wasEdit || discard && !wasDiscard)) void load(store.view.orderId, true)
}, { flush: 'sync' })
function stampNow() {
  try { return identityStamp() } catch { return '' }
}
function storageChanged(event: StorageEvent) {
  identityChanged()
  const targetId = store.view?.orderId ?? props.quoteOrder?.orderId ?? null
  if (!event.key || store.scopes.some(scope => event.key?.startsWith(salesLock(scope, targetId) + '/'))) {
    request++
    busy.value = false
    const target = store.view?.orderId ?? props.quoteOrder?.orderId
    store.replace()
    store.reload(target)
    if (target) lookupId.value = target
    notice.value = t('otherWindow')
  } else if (event.key === salesScopeIndex || store.scopes.some(scope => event.key?.startsWith(salesPrefix(scope)))) {
    store.reload()
    // 另一窗口已结束正在查询的原号，立即解除等待，不清空当前编辑的其他订单。
    const query = checking?.current === request ? checking.record : undefined
    if (query && !store.records.some(c => c.commandKey === query.commandKey && c.owner === query.owner &&
        c.operation === query.operation && !c.retryConfirmed)) {
      request++
      busy.value = false
    }
  }
}
window.addEventListener(AUTH_EVENT, identityChanged)
window.addEventListener('storage', storageChanged)
onMounted(async () => {
  const stamp = store.stamp
  if (props.quoteOrder) await load(props.quoteOrder.orderId)
  if (disposed || stamp !== stampNow()) return
  const record = records.value.find(c => !c.retryConfirmed && (!store.view || eqId(c.targetId, store.view.orderId)))
  if (record && !busy.value) await recover(record)
})
let disposed = false
onBeforeUnmount(() => {
  disposed = true
  request++
  store.replace()
  window.removeEventListener(AUTH_EVENT, identityChanged)
  window.removeEventListener('storage', storageChanged)
})

function errorText(code?: string) {
  const key = `errors.${code ?? ''}`
  return te(key, 'zh-CN') ? t(key) : t('otherError')
}
function errorCode(error: unknown) {
  return (error as { response?: { data?: { message?: string } } } | null)?.response?.data?.message
}
function conditionText(code: string) {
  const parts = /^lines\/(\d+)\/(.+)$/.exec(code)
  const key = `conditions.${parts?.[2] ?? code}`
  const label = te(key, 'zh-CN') ? t(key) : code
  return parts ? t('lineIssue', { line: parts[1], condition: label }) : label
}
function shares(lineId: string | null) {
  return store.draft?.schedules.filter(schedule => schedule.orderLineId === lineId) ?? []
}
function clear() {
  request++
  busy.value = false
  store.replace()
  lookupId.value = notice.value = discardReason.value = ''
  clearEvidenceInput()
  file.value = undefined
}
function openDraft() {
  if (!isSalesDraftId(lookupId.value)) return
  notice.value = ''
  void load(lookupId.value)
}
function reloadQuote(orderId: string) {
  if (busy.value || !eqId(orderId, props.quoteOrder?.orderId)) return
  notice.value = ''
  return load(orderId)
}
async function load(id: string, revalidate = false) {
  if (!revalidate) {
    store.replace()
    file.value = undefined
    discardReason.value = ''
    clearEvidenceInput()
  } else store.invalidateEditing()
  const current = ++request
  const stamp = store.stamp
  const isCurrent = () => current === request && stamp === stampNow() && (!props.quoteOrder || eqId(props.quoteOrder.orderId, id))
  busy.value = true
  try {
    const result = await salesOrderDraft.read(id)
    if (isCurrent() && validView(result, id)) {
      if (!revalidate || store.view?.etag !== result.etag) store.replace(result)
      lookupId.value = result.orderId
    } else if (isCurrent()) {
      if (revalidate) clear()
      notice.value = t('invalidReply')
    }
  } catch (error) {
    if (isCurrent()) {
      if (revalidate) clear()
      notice.value = lostRead(error) ? t('unavailable') : errorText(errorCode(error))
    }
  } finally {
    if (isCurrent()) busy.value = false
  }
}
function editNotes(event: Event) {
  if (store.draft) store.revise({ ...store.draft, notes: (event.target as HTMLTextAreaElement).value || null })
}
function addEvidence() {
  const draft = store.draft
  if (!draft || !canAddEvidence.value) return
  store.revise({ ...draft, supplementalSourceEvidence: [...(draft.supplementalSourceEvidence ?? []), {
    owner: sourceFileOwner, contractId: sourceFileOwner, contractVersion: '1', evidenceId: evidenceId.value,
    evidenceVersion: evidenceVersion.value, contentDigest: evidenceDigest.value,
  }] })
  clearEvidenceInput()
}
function removeEvidence(index: number) {
  const draft = store.draft
  if (!draft?.supplementalSourceEvidence) return
  store.revise({ ...draft, supplementalSourceEvidence: draft.supplementalSourceEvidence.filter((_, position) => position !== index) })
}
function addLine() {
  const present = store.draft
  if (!present) return
  const used = new Set(present.lines.map(line => line.displaySequence))
  let sequence = 1
  while (used.has(sequence)) sequence++
  if (sequence > 200) return
  store.revise({ ...present, lines: [...present.lines, {
    orderLineId: null, displaySequence: sequence, lineKind: 'GOODS', item: null, quantity: null, priceTerms: null, sourceLine: null,
  }] })
}
function removeLine(sequence: number) {
  const present = store.draft
  if (!present) return
  const remove = present.lines.find(line => line.displaySequence === sequence)
  store.revise({ ...present, lines: present.lines.filter(line => line !== remove),
    schedules: present.schedules.filter(schedule => schedule.orderLineId !== remove?.orderLineId) })
}
function removeShare(share: SalesDraftSchedule) {
  if (store.draft) store.revise({ ...store.draft, schedules: store.draft.schedules.filter(schedule => schedule !== share) })
}
function fileChanged(event: Event) {
  store.invalidateEditing()
  file.value = (event.target as HTMLInputElement).files?.[0]
}
async function preview() {
  const view = store.view, input = file.value
  if (!input || !view?.editingVersion || !props.canEdit) return
  store.invalidateEditing()
  notice.value = ''
  const current = ++request, generation = store.generation, stamp = store.stamp
  const isCurrent = () => current === request && generation === store.generation && stamp === identityStamp()
  busy.value = true
  try {
    const reply = await salesOrderDraft.preview(view.orderId, view.etag, input)
    if (!isCurrent() || !isSalesDraftId(reply.previewId) || !isSalesDraftId(reply.orderId) ||
      reply.orderId.toLowerCase() !== view.orderId.toLowerCase() || reply.editingVersion !== view.editingVersion ||
      !/^[0-9a-f]{64}$/.test(reply.originalDigest) || !Array.isArray(reply.errors)) return
    store.preview = reply
  } catch (error) {
    if (isCurrent()) notice.value = errorText(errorCode(error))
  } finally {
    if (current === request) busy.value = false
  }
}
function create() {
  if (!props.canCreate) return
  submit('ORD_DRAFT_CREATE', { sourceKind: 'DIRECT_EVIDENCED', sourceIntentKey: sourceIntent.value,
    sourceEvidence: [], referenceOrder: null, salesOrganization: organization.value, reason: reason.value })
}
function save() {
  if (props.canEdit && store.draft) submit('ORD_DRAFT_SAVE', store.draft)
}
function discard() {
  if (props.canDiscard) submit('ORD_DRAFT_CANCEL', { reason: discardReason.value })
}
function confirmImport() {
  const result = store.preview
  const view = store.view
  if (!props.canEdit || result?.errors.length !== 0 || !view || result.editingVersion !== view.editingVersion) return
  submit('ORD_DRAFT_IMPORT_CONFIRM', { previewId: result.previewId, originalDigest: result.originalDigest })
}
function validView(result: SalesDraftView, id: string) {
  if (!result || !eqId(result.orderId, id) || !nextSalesDraftRevision(result.etag, id)) return false
  if (!props.quoteOrder && result.sourceKind !== 'QTN') return true
  return validQuoteDraft(result, props.quoteOrder) && String(BigInt(nextSalesDraftRevision(result.etag, id)!) - 1n) === result.editingVersion
}
async function exclusive(target: string | null, work: () => Promise<void>, read = false) {
  if (!navigator.locks) { notice.value = t('lockError'); return }
  // 同一订单在独立页与报价页共用写锁，即使其中一页只知道本次登录周期。
  const key = target ? 'cp6.sales.order/' + target.toLowerCase() : salesLock(store.owner, null)
  if (read) await navigator.locks.request(key, { ifAvailable: true }, async lock => {
    if (lock) await work()
    else notice.value = t('verifiedBusy')
  })
  else await navigator.locks.request(key, work)
}
async function releaseRetry(record: Pending) {
  if (!record.retryConfirmed) return
  const stamp = store.stamp, current = request
  try { await exclusive(record.targetId, async () => {
    if (current === request && stamp === stampNow()) store.clearPending(record)
  }) }
  catch { notice.value = t('storageError') }
}
function submit(operation: SalesDraftOperation, body: object) {
  if (busy.value || store.pending || store.storageFailed || !writable(operation)) return
  const create = operation === 'ORD_DRAFT_CREATE'
  const targetId = create ? null : store.view?.orderId ?? null
  const etag = create ? null : store.view?.etag ?? null
  const targetVersion = create ? '1' : nextSalesDraftRevision(etag, targetId)
  if (!targetVersion || props.quoteOrder && !eqId(targetId, props.quoteOrder.orderId)) return
  void run({ operation, commandKey: crypto.randomUUID(), targetVersion, targetId, etag,
    body: JSON.stringify(body), quoted: quoted.value }, 'new')
}
function retry(record: Pending) {
  if (record.retryConfirmed && record === store.pending && store.retryKey === record.commandKey &&
      writable(record.operation) && store.retryCommand) return run(store.retryCommand, 'retry', record)
}
function recover(record: Pending) {
  if (!record.retryConfirmed) return run(record, 'read')
}
// 独立销售页没有可跨登录验证的主体。手输原号只查询本人当前可读的回执，不猜测或清除其他周期的记录。
async function manualQuery() {
  if (props.quoteHead || busy.value || !isSalesDraftId(originalKey.value)) return
  const locator = { operation: originalAction.value, commandKey: originalKey.value }
  const current = ++request, stamp = store.stamp, generation = store.generation
  const active = () => current === request && generation === store.generation && !!stamp && stamp === stampNow() &&
    originalKey.value === locator.commandKey && originalAction.value === locator.operation
  if (!active()) return
  busy.value = true
  notice.value = ''
  try {
    const result = await salesOrderDraft.original(locator)
    if (!active()) return
    notice.value = matchesSalesLocator(locator, result)
      ? t('manualResult', { id: result.targetId, version: result.targetVersion }) : t('invalidReply')
  } catch (error) {
    if (active()) notice.value = t(lostRead(error) ? 'unavailable' : 'queryError')
  } finally { if (current === request) busy.value = false }
}
async function run(input: SalesDraftCommand | Pending, mode: 'new' | 'retry' | 'read', prior?: Pending) {
  if (busy.value) return
  const current = ++request, generation = store.generation, stamp = store.stamp
  const active = () => current === request && generation === store.generation && stamp === stampNow() && stamp !== '' &&
    (!props.quoteHead || quoteOwner(props.quoteHead) === store.owner) &&
    (!props.quoteOrder || eqId(input.targetId, props.quoteOrder.orderId))
  const sameEditor = () => !recoveryOnly.value && (input.targetId == null
    ? !store.view : eqId(input.targetId, store.view?.orderId ?? props.quoteOrder?.orderId))
  function withdraw() {
    if (sameEditor()) {
      store.replace()
      file.value = undefined
      discardReason.value = ''
      clearEvidenceInput()
    }
    notice.value = t('unavailable')
  }
  busy.value = true
  notice.value = ''
  const execute = async () => {
    if (!active()) return
    let command: Pending
    if ('sent' in input) {
      command = input
      checking = { current, record: command }
    } else {
      if (!writable(input.operation) || !sameEditor()) return
      if (input.targetId) {
        const fresh = await salesOrderDraft.read(input.targetId)
        if (!active() || !writable(input.operation)) return
        if (!validView(fresh, input.targetId)) { withdraw(); return }
        if (fresh.etag !== input.etag || fresh.sourceKind !== store.view?.sourceKind) {
          store.invalidateEditing()
          notice.value = t('otherWindow')
          return
        }
      }
      if (mode === 'retry') {
        const next = prior && store.beginRetry(prior)
        if (!next) return
        command = next
      } else command = store.stage(input, props.quoteHead?.quoteId)
    }
    const matches = () => {
      if (!active()) return false
      if (store.stored(command)) return true
      // 旧请求可能比存储事件先返回。只刷新列表，不让迟到答复改变当前编辑器。
      store.reload()
      return false
    }
    if (!matches()) return
    try {
      const reply = await ('sent' in input ? salesOrderDraft.original(command) : salesOrderDraft.send(input))
      if (!matches()) return
      if (!matchesSalesDraftReceipt(command, reply)) { notice.value = t('invalidReply'); return }
      const finish = async () => {
        if (!matches() || !store.clearPending(command)) return
        if (!sameEditor()) {
          notice.value = recoveryOnly.value && command.quoted && !reply.canOpen ? t('wholeDone') : t('otherResult', { id: reply.targetId })
          return
        }
        notice.value = t(reply.canOpen ? 'saved' : command.quoted ? 'wholeDone' : 'discarded')
        if (reply.canOpen) await load(reply.targetId)
        else {
          store.replace()
          if (command.quoted) emit('discarded')
        }
      }
      if (mode === 'read') await exclusive(command.targetId, finish, true)
      else await finish()
    } catch (error) {
      if (!matches()) return
      const response = (error as { response?: { headers?: Record<string, unknown>; status?: number
        data?: { commandKey?: unknown } } })?.response
      const code = errorCode(error)
      if (lostRead(error)) { withdraw(); return }
      if ('sent' in input || !noStore(response?.headers?.['cache-control']) ||
          response?.data && Object.hasOwn(response.data, 'commandKey') && response.data.commandKey !== input.commandKey ||
          !code || ['ORDER_DRAFT_KEY_REUSED', 'LOCK_BUSY', 'TEMPORARILY_PAUSED', 'ORDER_DRAFT_OUTCOME_UNKNOWN',
            'OPERATIONS_OUTCOME_UNKNOWN'].includes(code)) {
        notice.value = t('unknown')
        return
      }
      if (code === 'TECHNICAL_RETRY' && response?.status === 503) {
        store.confirmRetry(command, input)
        if (!writable(input.operation)) store.invalidateEditing()
      } else if (definitiveRejection(error) && (code.startsWith('ORDER_DRAFT_') ||
        code === 'UOM_PACK_MULTIPLE_VIOLATION' && response?.status === 422 && input.operation === 'ORD_DRAFT_SAVE' ||
        ['UOM_PRECISION_EXCEEDED', 'ALLOCATION_RELEASE_UNPROVEN'].includes(code))) {
        store.clearPending(command)
        notice.value = errorText(code)
      } else notice.value = t('unknown')
    }
  }
  try {
    if (mode === 'read') await execute()
    else await exclusive(input.targetId, execute)
  } catch (error) {
    if (!active()) return
    if (lostRead(error)) withdraw()
    else if (error instanceof DOMException || store.storageFailed) notice.value = t('storageError')
    else notice.value = t(mode === 'new' && store.pending ? 'otherWindow' : 'queryError')
  } finally {
    if (checking?.current === current) checking = undefined
    if (current === request) busy.value = false
  }
}
function lostRead(error: unknown) {
  const status = (error as { response?: { status?: number } })?.response?.status
  return status === 401 || status === 403 || status === 404
}
</script>

<style scoped>
.sales-draft { margin-block: 12px; }
fieldset { display: grid; gap: 12px; border: 0; margin: 0; padding: 0; min-width: 0; }
.actions { display: flex; gap: 8px 12px; align-items: center; flex-wrap: wrap; }
.editor { display: grid; gap: 10px; }
.conditions ul { margin-block: 6px 0; columns: 2 14rem; }
.lines { margin: 0; padding-inline-start: 1.2rem; }
.lines li + li, .share { margin-block-start: 6px; }
.share { padding-inline-start: 16px; }
label, input, textarea { font: inherit; }
textarea { width: 100%; min-height: 3.5rem; }
button { padding: 4px 8px; }
</style>
