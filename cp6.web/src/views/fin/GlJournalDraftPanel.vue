<template>
  <el-card shadow="never" class="gl-drafts">
    <el-select :model-value="selectedLedger" :placeholder="t('选择账套')" @change="chooseLedger">
      <el-option v-for="choice in choices" :key="choice.ledgerId" :value="choice.ledgerId"
        :label="choice.legalEntityKey + ' / ' + choice.ledgerKey" />
    </el-select>
    <el-button v-if="selectedLedger && canDraft" :disabled="busy || blocked" @click="openNew">{{ t('新建草稿') }}</el-button>
    <el-button v-if="pending && !pending.knownRollback" :disabled="busy" @click="recover">{{ t('查询原结果') }}</el-button>
    <el-button v-if="pending" :disabled="busy" @click="write(pending)">{{ t('按原键重试') }}</el-button>
    <el-button v-if="selectedLedger" :disabled="busy" @click="toggleSources">
      {{ t(showSources ? '账套凭证草稿' : '来源收件') }}
    </el-button>
    <el-alert v-if="message" :title="t(message)" type="warning" :closable="false" show-icon />

    <el-table v-if="selectedLedger && !showSources" :data="rows" v-loading="loading" size="small" @row-click="openExisting">
      <el-table-column prop="voucherDate" :label="t('记账日期')" width="130" />
      <el-table-column prop="description" :label="t('摘要')" />
      <el-table-column prop="currency" :label="t('币种')" width="90" />
      <el-table-column prop="revision" :label="t('修订版本')" width="90" />
    </el-table>
    <el-table v-if="selectedLedger && showSources" :data="sources" v-loading="loading" size="small" @row-click="openSourceApproval">
      <el-table-column prop="sourceDocNo" :label="t('来源单号')" />
      <el-table-column prop="sourceOwner" :label="t('来源')" />
      <el-table-column prop="businessDate" :label="t('业务日期')" width="130" />
      <el-table-column prop="sourceVersion" :label="t('来源版本')" width="100" />
      <el-table-column :label="t('会计状态')">
        <template #default="{ row }">{{ t(row.state === 'NO_ACCOUNTING_EFFECT' ? '无会计效果' : '待处理') }}</template>
      </el-table-column>
    </el-table>

    <section v-if="showSources && sourceLegs.length" :aria-label="t('自动凭证审批')">
      <el-select v-model="sourceJournal" :placeholder="t('选择过账腿')">
        <el-option v-for="leg in sourceLegs" :key="leg.journalId" :label="leg.legKey" :value="leg.journalId" />
      </el-select>
      <GlJournalApprovalPanel v-if="sourceTarget" :ledger="selectedLedger" :target="sourceTarget" :dirty="false" />
    </section>

    <el-dialog v-model="visible" :title="t('账套凭证草稿')" :close-on-click-modal="false" @close="closeDraft">
      <el-form v-if="draft" label-width="92px" :disabled="blocked || busy || !maySave">
        <el-form-item :label="t('记账日期')">
          <el-date-picker v-model="draft.voucherDate" type="date" value-format="YYYY-MM-DD" @change="changeDate" />
        </el-form-item>
        <el-form-item :label="t('币种')"><span>{{ draft.currency }}</span></el-form-item>
        <el-form-item :label="t('摘要')"><el-input v-model="draft.description" maxlength="500" @input="edited" /></el-form-item>
        <div v-for="line in draft.lines" :key="line.lineId" class="gl-line">
          <el-select :model-value="line.account?.locator ?? ''" :placeholder="t('科目')" clearable
            :aria-label="t('科目')" @visible-change="(opened: boolean) => { if (opened) void loadAccounts() }"
            @change="(value: string | undefined) => selectAccount(line, value)">
            <el-option v-if="line.account?.kind === 'KEEP' && line.account.locator"
              :value="line.account.locator" :label="accountLabel(line.lineId)" />
            <el-option v-for="choice in accountChoices" :key="choice.locator" :value="choice.locator"
              :label="choice.code + ' ' + choice.name" />
          </el-select>
          <el-select v-model="line.side" :aria-label="t('借贷方向')" @change="edited">
            <el-option value="DEBIT" :label="t('借方')" />
            <el-option value="CREDIT" :label="t('贷方')" />
          </el-select>
          <el-input v-model="line.originalAmount" inputmode="decimal" :aria-label="t('原币金额')" @input="edited" />
          <el-input v-model="line.rate" inputmode="decimal" :aria-label="t('汇率')" :placeholder="t('汇率')" @input="edited" />
          <el-input v-model="line.memo" :placeholder="t('分录摘要')" maxlength="500" @input="edited" />
          <el-button :disabled="draft.lines.length <= 1" @click="removeLine(line.lineId)">{{ t('删除') }}</el-button>
        </div>
        <el-button :disabled="draft.lines.length >= 500" @click="addLine">{{ t('增加分录') }}</el-button>
      </el-form>
      <GlJournalApprovalPanel v-if="detail && visible && selectedLedger" :ledger="selectedLedger" :target="detail"
        :dirty="JSON.stringify(draft) !== JSON.stringify(detail.draft)" />
      <el-alert v-if="message" :title="t(message)" type="warning" :closable="false" />
      <template #footer>
        <el-button @click="visible = false">{{ t('关闭') }}</el-button>
        <el-button v-if="maySave" type="primary" :disabled="blocked || busy" @click="save">{{ t('保存草稿') }}</el-button>
      </template>
    </el-dialog>
  </el-card>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import http from '@/api/http'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import GlJournalApprovalPanel from './GlJournalApprovalPanel.vue'
import type { GlApprovalTarget } from './glJournalApproval'
import {
  beginGlDraft, clearGlDraftAuthority, finishGlDraft, glUuid, isCurrentGlDraft, matchesGlDraftResult,
  pendingGlDraft, replaceGlDraft, setGlDraftRollback, type GlDraftContent, type GlDraftLine, type PendingGlDraft,
} from './glJournalDraft'

type Ledger = { ledgerId: string; ledgerKey: string; legalEntityKey: string; currency: string; businessDate: string }
type Row = { journalId: string; revision: number; voucherDate: string; description: string; currency: string }
type AccountView = { lineId: string; state: string; code: string | null; name: string | null }
type AccountChoice = { locator: string; code: string; name: string }
type Detail = { journalId: string; eventId: string; revision: number; draft: GlDraftContent; accounts: AccountView[] }
type Options = { choices: Ledger[]; canDraft: boolean; canRevise: boolean }
type Failure = { response?: { status?: number; data?: { message?: string } } }
type Source = { receiptId: string; eventId: string; sourceDocNo: string; sourceOwner: string; businessDate: string;
  sourceVersion: string; state: string }

type SourcePlan = { eventId: string; revision: number; readiness: string;
  legs: { legKey: string; journalId: string; applicability: string }[] }

const { t } = useI18n()
const root = '/fin/gl/v1'
const choices = ref<Ledger[]>([])
const selectedLedger = ref('')
const rows = ref<Row[]>([])
const sources = ref<Source[]>([])
const showSources = ref(false)
const sourceLegs = ref<(GlApprovalTarget & { legKey: string })[]>([])
const sourceJournal = ref('')
const sourceTarget = computed(() => sourceLegs.value.find(leg => leg.journalId === sourceJournal.value))
const draft = ref<GlDraftContent>()
const detail = ref<Detail | null>(null)
const canDraft = ref(false)
const canRevise = ref(false)
const visible = ref(false)
const busy = ref(false)
const loading = ref(false)
const message = ref('')
const accountChoices = ref<AccountChoice[]>([])
const pending = computed(() => pendingGlDraft(selectedLedger.value))
const blocked = computed(() => !!pending.value && !pending.value.knownRollback)
const maySave = computed(() => detail.value ? canRevise.value : canDraft.value)
let request = 0
let accountRequest = 0
let draftLedger = ''

function headers(ledgerId: string) { return { 'X-Finance-Ledger': ledgerId } }
function ticket() { return { id: ++request, stamp: identityStamp(), ledger: selectedLedger.value, sources: showSources.value } }
function active(current: ReturnType<typeof ticket>) {
  return current.id === request && current.stamp === identityStamp() && current.ledger === selectedLedger.value
    && current.sources === showSources.value
}
function fail(error: unknown, fallback: string) {
  message.value = (error as Failure).response?.data?.message ?? fallback
}

async function loadOptions() {
  const current = ticket()
  try {
    const options = await http.get<unknown, Options>(root + '/options')
    if (!active(current)) return
    choices.value = options.choices
    canDraft.value = options.canDraft
    canRevise.value = options.canRevise
  } catch (error) {
    if (active(current)) fail(error, 'GL_QUERY_UNAVAILABLE')
  }
}

async function loadRows() {
  if (!selectedLedger.value) return
  const current = ticket()
  loading.value = true
  try {
    if (current.sources) {
      const list = await http.get<unknown, Source[]>(root + '/sources', { headers: headers(current.ledger) })
      if (active(current)) sources.value = list
    } else {
      const list = await http.get<unknown, Row[]>(root + '/journals', { headers: headers(current.ledger) })
      if (active(current)) rows.value = list
    }
  } catch (error) {
    if (active(current)) {
      rows.value = []
      sources.value = []
      fail(error, 'GL_QUERY_UNAVAILABLE')
    }
  } finally {
    if (active(current)) loading.value = false
  }
}

async function chooseLedger(value: string) {
  request++
  closeDraft()
  selectedLedger.value = value
  busy.value = false
  visible.value = false
  rows.value = []
  sources.value = []
  clearSourceApproval()
  message.value = ''
  await loadRows()
  if (pending.value && !pending.value.knownRollback) await recover()
}

function toggleSources() {
  closeDraft()
  clearSourceApproval()
  visible.value = false
  showSources.value = !showSources.value
  message.value = ''
  void loadRows()
}

function clearSourceApproval() {
  sourceJournal.value = ''
  sourceLegs.value = []
}

async function openSourceApproval(row: Source) {
  const eventId = glUuid(row.eventId)
  if (!eventId) return
  clearSourceApproval()
  const current = ticket()
  try {
    const result = await http.get<unknown, SourcePlan>(`${root}/events/${eventId}`, { headers: headers(current.ledger) })
    if (!active(current) || glUuid(result.eventId) !== eventId || result.readiness !== 'READY'
      || !Number.isSafeInteger(result.revision) || result.revision < 1) return
    sourceLegs.value = result.legs.flatMap(leg => {
      const journalId = glUuid(leg.journalId)
      return leg.applicability === 'APPLICABLE' && journalId
        ? [{ eventId, journalId, revision: result.revision, legKey: leg.legKey }] : []
    })
    if (sourceLegs.value.length === 1) sourceJournal.value = sourceLegs.value[0]!.journalId
  } catch (error) {
    if (active(current)) fail(error, 'GL_QUERY_UNAVAILABLE')
  }
}

function line(side: GlDraftLine['side']): GlDraftLine {
  return { lineId: crypto.randomUUID(), side, originalAmount: '0', rate: null, memo: null }
}

function openNew() {
  const selected = choices.value.find(choice => choice.ledgerId === selectedLedger.value)
  if (!selected || !replaceGlDraft(selected.ledgerId)) return
  closeDraft()
  request++
  detail.value = null
  message.value = ''
  draftLedger = selected.ledgerId
  draft.value = { voucherDate: selected.businessDate, currency: selected.currency, description: '',
    lines: [line('DEBIT'), line('CREDIT')] }
  visible.value = true
}

async function openExisting(row: Row) {
  if (!replaceGlDraft(selectedLedger.value) || !glUuid(row.journalId)) return
  closeDraft()
  const current = ticket()
  try {
    const result = await http.get<unknown, Detail>(root + '/journals/' + row.journalId, { headers: headers(current.ledger) })
    if (!active(current) || glUuid(result.journalId) !== glUuid(row.journalId)) return
    draftLedger = current.ledger
    detail.value = result
    draft.value = JSON.parse(JSON.stringify(result.draft)) as GlDraftContent
    message.value = ''
    visible.value = true
  } catch (error) {
    if (active(current)) fail(error, 'GL_QUERY_UNAVAILABLE')
  }
}

function closeDraft() {
  accountRequest++
  accountChoices.value = []
  if (draftLedger) replaceGlDraft(draftLedger)
  draftLedger = ''
  draft.value = undefined
  detail.value = null
}

function edited() {
  if (replaceGlDraft(selectedLedger.value)) message.value = ''
}

function changeDate() {
  edited()
  accountChoices.value = []
  accountRequest++
  if (!draft.value) return
  for (const item of draft.value.lines) {
    if (item.account?.kind === 'SELECT') item.account = detail.value?.draft.lines.find(line => line.lineId === item.lineId)?.account ?? null
  }
}

async function loadAccounts() {
  const id = ++accountRequest
  const date = draft.value?.voucherDate
  const ledger = selectedLedger.value
  const stamp = identityStamp()
  if (!date || !ledger) return
  try {
    const items = await http.get<unknown, AccountChoice[]>(root + '/master-selections', {
      headers: headers(ledger), params: { date },
    })
    if (id === accountRequest && stamp === identityStamp() && ledger === selectedLedger.value && date === draft.value?.voucherDate)
      accountChoices.value = items
  } catch (error) {
    if (id === accountRequest && stamp === identityStamp() && ledger === selectedLedger.value && date === draft.value?.voucherDate)
      fail(error, 'GL_ACCOUNT_SELECTION_UNAVAILABLE')
  }
}

function selectAccount(item: GlDraftLine, value: string | undefined) {
  if (!replaceGlDraft(selectedLedger.value)) return
  if (item.account?.kind === 'KEEP' && item.account.locator === value) return
  item.account = value ? { kind: 'SELECT', locator: value } : { kind: 'CLEAR', locator: null }
}

function accountLabel(id: string) {
  const account = detail.value?.accounts.find(item => item.lineId === id)
  return account?.code && account.name ? account.code + ' ' + account.name : t('科目受限')
}

function addLine() {
  if (draft.value && replaceGlDraft(selectedLedger.value)) draft.value.lines.push(line('DEBIT'))
}

function removeLine(id: string) {
  if (draft.value && replaceGlDraft(selectedLedger.value))
    draft.value.lines = draft.value.lines.filter(item => item.lineId !== id)
}

function save() {
  if (!draft.value || !selectedLedger.value || !authenticationCanRead() || !maySave.value || busy.value || blocked.value) return
  if (!draft.value.voucherDate || draft.value.lines.some(item => !/^(0|[1-9][0-9]{0,19})(\.[0-9]{1,8})?$/.test(item.originalAmount))) {
    message.value = 'GL_DRAFT_LINE_INVALID'
    return
  }
  try { return write(beginGlDraft(selectedLedger.value, detail.value, draft.value)) }
  catch { message.value = '无法保存原操作，请检查浏览器存储' }
}

async function accept(record: PendingGlDraft, result: unknown, current: ReturnType<typeof ticket>) {
  if (!matchesGlDraftResult(record, result) || !isCurrentGlDraft(record) || !active(current)) return false
  finishGlDraft(record)
  message.value = ''
  visible.value = false
  busy.value = false
  await loadRows()
  return true
}

async function write(record: PendingGlDraft) {
  if (!isCurrentGlDraft(record) || record.ledgerId !== selectedLedger.value || !authenticationCanRead() || busy.value) return
  try {
    if (!setGlDraftRollback(record, false)) {
      message.value = '无法保存原操作，请检查浏览器存储'
      return
    }
  } catch {
    message.value = '无法保存原操作，请检查浏览器存储'
    return
  }
  const current = ticket()
  const url = record.target ? root + '/journals/' + record.target.journalId + '/revisions' : root + '/journals'
  busy.value = true
  try {
    const result = await http.post<unknown, unknown>(url, record.command, { headers: headers(record.ledgerId) })
    if (!await accept(record, result, current) && active(current)) message.value = 'GL_OUTCOME_UNKNOWN'
  } catch (error) {
    if (!active(current) || !isCurrentGlDraft(record)) return
    const status = (error as Failure).response?.status
    const code = (error as Failure).response?.data?.message
    if (code === 'TECHNICAL_RETRY' || status === 400 || status === 412 || status === 422) {
      try { setGlDraftRollback(record, true) }
      catch {
        message.value = '无法保存原操作，请检查浏览器存储'
        return
      }
      fail(error, 'GL_DRAFT_INVALID')
    } else if (status === 403 || status === 404) {
      closeDraft()
      visible.value = false
      fail(error, 'GL_ACTION_DENIED')
    } else {
      message.value = 'GL_OUTCOME_UNKNOWN'
    }
  } finally {
    if (active(current)) busy.value = false
  }
}

async function recover() {
  const record = pending.value
  if (!record || busy.value) return
  const current = ticket()
  busy.value = true
  try {
    const result = await http.get<unknown, unknown>(root + '/commands/' + record.command.commandId, {
      headers: headers(record.ledgerId),
    })
    if (!await accept(record, result, current) && active(current)) message.value = 'GL_OUTCOME_UNKNOWN'
  } catch (error) {
    if (!active(current)) return
    if ((error as Failure).response?.status === 404) message.value = 'GL_OUTCOME_UNKNOWN'
    else fail(error, 'GL_QUERY_UNAVAILABLE')
  } finally {
    if (active(current)) busy.value = false
  }
}

function authorityChanged() {
  request++
  accountRequest++
  accountChoices.value = []
  clearGlDraftAuthority()
  choices.value = []
  rows.value = []
  sources.value = []
  clearSourceApproval()
  showSources.value = false
  selectedLedger.value = ''
  visible.value = false
  draftLedger = ''
  draft.value = undefined
  detail.value = null
  busy.value = false
  loading.value = false
  if (authenticationCanRead()) void loadOptions()
}

onMounted(() => {
  window.addEventListener(AUTH_EVENT, authorityChanged)
  window.addEventListener('cp6-workspace-authority-changed', authorityChanged)
  void loadOptions()
})
onUnmounted(() => {
  request++
  accountRequest++
  window.removeEventListener(AUTH_EVENT, authorityChanged)
  window.removeEventListener('cp6-workspace-authority-changed', authorityChanged)
})
</script>

<style scoped>
.gl-drafts { margin-bottom: 16px; }
.gl-drafts :deep(.el-alert) { margin-top: 12px; }
.gl-drafts :deep(.el-table) { margin-top: 12px; }
.gl-line { display: grid; grid-template-columns: minmax(130px, 2fr) minmax(80px, 1fr) minmax(120px, 2fr) minmax(85px, 1fr) minmax(100px, 2fr) auto; gap: 8px; margin-bottom: 8px; }
.gl-drafts section { margin-top: 12px; }
</style>
