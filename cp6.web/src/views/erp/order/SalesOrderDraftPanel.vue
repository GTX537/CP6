<template>
  <el-card shadow="never" class="sales-draft" :header="t('title')">
    <fieldset :disabled="busy || !!store.pending">
      <form class="actions" @submit.prevent="openDraft">
        <label>{{ t('orderId') }} <input v-model="lookupId" /></label>
        <button type="submit" :disabled="!isSalesDraftId(lookupId)">{{ t('open') }}</button>
        <button v-if="store.view" type="button" @click="clear">{{ t('clear') }}</button>
      </form>
      <form v-if="!store.view && canCreate" class="actions" @submit.prevent="create">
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
        <div v-if="canEdit" class="editor">
          <label>{{ t('note') }}
            <textarea :value="store.draft.notes ?? ''" maxlength="2000" @input="editNotes" />
          </label>
          <div class="actions">
            <label>{{ t('sourceEvidenceId') }} <input v-model="evidenceId" name="evidence-id" maxlength="36" /></label>
            <label>{{ t('sourceEvidenceVersion') }} <input v-model="evidenceVersion" name="evidence-version" maxlength="20" /></label>
            <label>{{ t('sourceEvidenceDigest') }} <input v-model="evidenceDigest" name="evidence-digest" maxlength="64" /></label>
            <button type="button" :disabled="!canAddEvidence" @click="addEvidence">{{ t('addEvidence') }}</button>
          </div>
          <ul v-if="store.draft.supplementalSourceEvidence?.length" class="lines">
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
                <button type="button" @click="removeLine(line.displaySequence)">{{ t('removeLine') }}</button>
              </div>
              <div v-for="share in shares(line.orderLineId)" :key="share.scheduleId" class="actions share">
                <span>{{ share.requiredDate?.date ?? share.requiredDate?.instantUtc }}</span>
                <span>{{ t('quantity') }} {{ share.quantity.value }}</span>
                <button type="button" @click="removeShare(share.scheduleId)">{{ t('removeSchedule') }}</button>
              </div>
            </li>
          </ul>
          <div class="actions">
            <button type="button" :disabled="store.draft.lines.length >= 200" @click="addLine">{{ t('addLine') }}</button>
            <button type="button" @click="save">{{ t('save') }}</button>
          </div>
          <div v-if="store.view.editingVersion" class="editor">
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
          <label>{{ t('reason') }} <input v-model="discardReason" maxlength="1000" required /></label>
          <button type="submit">{{ t('discard') }}</button>
        </form>
      </template>
    </fieldset>
    <div v-if="store.pending" role="status" class="actions">
      {{ t(store.pending.retryConfirmed ? 'rolledBack' : 'unknown') }}
      <button v-if="store.pending.retryConfirmed" type="button" :disabled="busy" @click="retry">{{ t('retry') }}</button>
      <button v-if="store.pending.retryConfirmed" type="button" :disabled="busy" @click="releaseRetry">{{ t('modify') }}</button>
      <button v-else type="button" :disabled="busy" @click="recover">{{ t('recover') }}</button>
    </div>
    <p v-if="notice" role="status">{{ notice }}</p>
  </el-card>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { salesOrderDraft, type SalesDraftOperation } from '@/api/erp/salesOrderDraft'
import { isSalesDraftId, matchesSalesDraftReceipt, nextSalesDraftRevision, useSalesOrderDraftStore } from '@/stores/salesOrderDraft'
import { salesDraftMessages } from './salesDraftMessages'

const props = defineProps<{ canCreate: boolean; canEdit: boolean; canDiscard: boolean }>()
const { t, te } = useI18n({ useScope: 'local', messages: salesDraftMessages, fallbackLocale: 'zh-CN' })
const store = useSalesOrderDraftStore()
const lookupId = ref('')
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

function clearEvidenceInput() {
  evidenceId.value = evidenceVersion.value = evidenceDigest.value = ''
}

function identityChanged() {
  if (store.stamp === identityStamp()) return
  request++
  store.syncIdentity()
  lookupId.value = organization.value = sourceIntent.value = reason.value = discardReason.value = notice.value = ''
  clearEvidenceInput()
  file.value = undefined
  busy.value = false
}
store.syncIdentity()
window.addEventListener(AUTH_EVENT, identityChanged)
window.addEventListener('storage', identityChanged)
onBeforeUnmount(() => {
  request++
  store.replace()
  window.removeEventListener(AUTH_EVENT, identityChanged)
  window.removeEventListener('storage', identityChanged)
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
  store.replace()
  lookupId.value = notice.value = discardReason.value = ''
  clearEvidenceInput()
  file.value = undefined
}
function releaseRetry() {
  if (store.pending?.retryConfirmed) store.clearPending(store.pending)
}
function openDraft() {
  if (isSalesDraftId(lookupId.value)) void load(lookupId.value)
}
async function load(id: string) {
  store.replace()
  file.value = undefined
  discardReason.value = ''
  clearEvidenceInput()
  const current = ++request
  const stamp = store.stamp
  const isCurrent = () => current === request && stamp === identityStamp()
  busy.value = true
  try {
    const result = await salesOrderDraft.read(id)
    if (isCurrent() && isSalesDraftId(result.orderId) && result.orderId.toLowerCase() === id.toLowerCase()) {
      store.replace(result)
      lookupId.value = result.orderId
    }
  } catch (error) {
    if (isCurrent()) notice.value = errorText(errorCode(error))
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
function removeShare(id: string) {
  if (store.draft) store.revise({ ...store.draft, schedules: store.draft.schedules.filter(schedule => schedule.scheduleId !== id) })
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
function submit(operation: SalesDraftOperation, body: object) {
  if (busy.value || store.pending) return
  const create = operation === 'ORD_DRAFT_CREATE'
  const targetId = create ? null : store.view?.orderId ?? null
  const etag = create ? null : store.view?.etag ?? null
  const targetVersion = create ? '1' : nextSalesDraftRevision(etag, targetId)
  if (!targetVersion) return
  try {
    const command = store.stage({ operation, commandKey: crypto.randomUUID(), targetVersion,
      targetId, etag, body: JSON.stringify(body) })
    void run(command, false)
  } catch {
    notice.value = t('otherError')
  }
}
function retry() {
  if (!store.pending?.retryConfirmed) return
  const pending = store.setRetry(store.pending, false)
  if (pending) void run(pending, false)
}
function recover() {
  if (store.pending && !store.pending.retryConfirmed) void run(store.pending, true)
}
async function run(command: NonNullable<typeof store.pending>, original: boolean) {
  const current = ++request, generation = store.generation
  const isCurrent = () => current === request && generation === store.generation && store.pending === command &&
    command.stamp === identityStamp()
  busy.value = true
  notice.value = ''
  try {
    const reply = await (original ? salesOrderDraft.original(command) : salesOrderDraft.send(command))
    if (!isCurrent() || !matchesSalesDraftReceipt(command, reply)) return
    if (!store.clearPending(command)) return
    notice.value = t(reply.canOpen ? 'saved' : 'discarded')
    if (reply.canOpen) await load(reply.targetId)
    else store.replace()
  } catch (error) {
    if (!isCurrent() || original) return
    const code = errorCode(error)
    if (code === 'TECHNICAL_RETRY') store.setRetry(command, true)
    else if (definitiveRejection(error)) {
      store.clearPending(command)
      notice.value = errorText(code)
    }
  } finally {
    if (current === request) busy.value = false
  }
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
