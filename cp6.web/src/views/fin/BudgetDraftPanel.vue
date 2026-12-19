<template>
  <section class="draft-panel">
    <div v-if="message" role="status">{{ message }}</div>
    <div class="controls">
      <label>{{ t('账套') }}
        <select v-model="ledger" @change="selectLedger()">
          <option value="" disabled>{{ t('请选择') }}</option>
          <option v-for="choice in ledgers" :key="choice.id" :value="choice.id">
            {{ choice.legalEntityKey }} / {{ choice.ledgerKey }}（{{ choice.currency }}）
          </option>
        </select>
      </label>
      <button v-if="pending" type="button" :disabled="busy" @click="recover">{{ t('查询原结果') }}</button>
      <button v-if="pending?.rolledBack" type="button" :disabled="busy" @click="retry">{{ t('重试原命令') }}</button>
    </div>
    <template v-if="ledger">
      <form class="controls" @submit.prevent="createRoot">
        <label>{{ t('预算方案') }}
          <select v-model="rootId" @change="selectRoot()">
            <option value="" disabled>{{ t('请选择') }}</option>
            <option v-for="row in roots" :key="row.id" :value="row.id">{{ row.fiscalYear }} · {{ row.name }}</option>
          </select>
        </label>
        <label>{{ t('财年') }} <input v-model.number="year" type="number" min="1" max="9998" required></label>
        <label>{{ t('新方案名称') }} <input v-model="rootName" maxlength="100" required></label>
        <button v-permission="'fin-budget:add'" type="submit" :disabled="locked">{{ t('新建方案') }}</button>
      </form>
      <form v-if="rootId" class="controls" @submit.prevent="createVersion">
        <label>{{ t('版本') }}
          <select v-model="versionId" @change="selectVersion">
            <option value="" disabled>{{ t('请选择') }}</option>
            <option v-for="row in versions" :key="row.id" :value="row.id">{{ row.versionNo }} · {{ row.name }} · {{ t(row.state) }}</option>
          </select>
        </label>
        <label>{{ t('新版本名称') }} <input v-model="versionName" maxlength="100" required></label>
        <label>{{ t('默认控制方式') }}
          <select v-model="defaultMode">
            <option value="NONE">{{ t('无控制') }}</option><option value="WARN">{{ t('预警') }}</option>
            <option value="BLOCK">{{ t('阻止') }}</option>
          </select>
        </label>
        <label>{{ t('默认控制口径') }}
          <select v-model="defaultBasis"><option value="YTD">{{ t('累计') }}</option><option value="PERIOD">{{ t('当期') }}</option></select>
        </label>
        <label>{{ t('复制批准版') }}
          <select v-model="approvedId">
            <option value="">{{ t('空白草稿') }}</option>
            <option v-for="row in approved" :key="row.id" :value="row.id">{{ row.versionNo }} · {{ row.name }}</option>
          </select>
        </label>
        <button v-permission="'fin-budget:add'" type="submit" :disabled="locked">{{ t('新建草稿') }}</button>
      </form>
      <BudgetActualCopyPanel v-if="activeRoot" :key="ledger + '/' + rootId" :ledger="ledger" :root="activeRoot"
        :locked="locked" :name="versionName" @attach="createFromActual" @replaced="replaceBudgetInput(ledger)" />

      <template v-if="detail">
        <fieldset v-if="review" class="controls">
          <legend>{{ t('预算审批与生效') }}</legend>
          <span>{{ t('审批状态') }}：{{ t(budgetMessage(review.approval)) }}</span>
          <span>{{ t('应用回执') }}：{{ t(budgetMessage(review.application)) }}</span>
          <span v-if="review.submissionId && review.active === review.submissionId">{{ t('当前生效版') }}</span>
          <span v-else-if="review.appliedAt">{{ t('应用时间') }}：{{ review.appliedAt }}</span>
          <button type="button" :disabled="busy" @click="selectVersion">{{ t('刷新状态') }}</button>
          <label>{{ t('审批说明') }}<input v-model.trim="reason" maxlength="500" :disabled="locked"></label>
          <button v-if="isDraft" v-permission="'fin-budget:submit'" type="button"
            :disabled="locked || !reason" @click="reviewCommand('submit')">{{ t('冻结送审') }}</button>
          <button v-if="review.submissionId && ['PENDING_REVIEW', 'APPROVED'].includes(review.approval) && review.application !== 'APPLIED'"
            v-permission="'fin-budget:review-withdraw'" type="button" :disabled="locked || !reason"
            @click="reviewCommand('withdraw')">{{ t('撤回送审') }}</button>
          <button v-if="review.decisionId && !['APPLIED', 'STALE'].includes(review.application)"
            v-permission="'fin-budget:activate'" type="button" :disabled="locked || !reason"
            @click="reviewCommand('activate')">{{ t(review.approval === 'APPROVED' ? '独立激活' : '记录决定回执') }}</button>
          <button v-if="['REJECTED', 'WITHDRAWN'].includes(review.approval)" v-permission="'fin-budget:edit'" type="button"
            :disabled="locked" @click="reopen">{{ t('修订为新草稿') }}</button>
        </fieldset>
        <table>
          <thead><tr><th>{{ t('预算行') }}</th><th>{{ t('年度金额') }}</th><th>{{ t('期间金额') }}</th><th>{{ t('操作') }}</th></tr></thead>
          <tbody>
            <tr v-for="line in detail.lines" :key="line.id">
              <td>{{ label(line.bucket.account.id, masters.accounts) }} / {{ line.bucket.center ? label(line.bucket.center.id, masters.centers) : t('全部中心') }}</td>
              <td>{{ line.annualAmount }}</td>
              <td>{{ line.periodAmounts.map(period => period.value).join(' / ') }}</td>
              <td v-if="isDraft">
                <button v-permission="'fin-budget:edit'" type="button" :disabled="locked" @click="editLine(line)">{{ t('编辑') }}</button>
                <button v-permission="'fin-budget:edit'" type="button" :disabled="locked" @click="removeLine(line)">{{ t('废弃') }}</button>
              </td>
              <td v-else>{{ t('只读') }}</td>
            </tr>
          </tbody>
        </table>

        <form v-if="isDraft" class="controls" @submit.prevent="saveLine">
          <label>{{ t('科目') }}
            <select v-model="accountId" required>
              <option value="" disabled>{{ t('请选择') }}</option>
              <option v-for="choice in masters.accounts" :key="choice.reference.id" :value="choice.reference.id">{{ choice.code }} · {{ choice.name }}</option>
            </select>
          </label>
          <label>{{ t('成本中心') }}
            <select v-model="centerId" required>
              <option value="" disabled>{{ t('请选择') }}</option>
              <option value="ALL">{{ t('全部中心') }}</option>
              <option v-for="choice in masters.centers" :key="choice.reference.id" :value="choice.reference.id">{{ choice.code }} · {{ choice.name }}</option>
            </select>
          </label>
          <label>{{ t('分解方式') }}
            <select v-model="spread">
              <option value="EVEN">{{ t('均分') }}</option><option value="SEASONAL">{{ t('权重') }}</option>
              <option value="MANUAL">{{ t('手工') }}</option>
            </select>
          </label>
          <label v-if="spread !== 'MANUAL'">{{ t('年度金额') }} <input v-model.trim="annual" inputmode="decimal" required></label>
          <div v-if="spread !== 'EVEN'" class="periods">
            <label v-for="(period, index) in detail.calendar.periods" :key="period.id">
              {{ period.number }} · {{ spread === 'SEASONAL' ? t('权重') : t('金额') }}
              <input v-model.trim="periodInput[index]" inputmode="decimal" required>
            </label>
          </div>
          <label>{{ t('备注') }} <input v-model="memo" maxlength="500"></label>
          <label>{{ t('本行控制方式') }}
            <select v-model="controlMode">
              <option value="">{{ t('继承版本') }}</option><option value="NONE">{{ t('无控制') }}</option>
              <option value="WARN">{{ t('预警') }}</option><option value="BLOCK">{{ t('阻止') }}</option>
            </select>
          </label>
          <label>{{ t('本行控制口径') }}
            <select v-model="controlBasis">
              <option value="">{{ t('继承版本') }}</option><option value="YTD">{{ t('累计') }}</option>
              <option value="PERIOD">{{ t('当期') }}</option>
            </select>
          </label>
          <button v-permission="'fin-budget:edit'" type="submit" :disabled="locked">{{ t('保存预算行') }}</button>
          <button v-if="editing" type="button" :disabled="locked" @click="resetLine">{{ t('取消编辑') }}</button>
        </form>

        <template v-if="isDraft">
          <form class="controls" @submit.prevent="previewImport">
            <button v-permission="'fin-budget:import'" type="button" :disabled="busy" @click="downloadTemplate">{{ t('下载导入模板') }}</button>
            <label>{{ t('受控文件编号') }} <input v-model.trim="fileId" required></label>
            <label>{{ t('导入方式') }}
              <select v-model="mode">
                <option value="INSERT_ONLY">{{ t('只新增') }}</option>
                <option value="UPSERT_EXACT">{{ t('按完整预算桶更新') }}</option>
              </select>
            </label>
            <button v-permission="'fin-budget:import'" type="submit" :disabled="locked">{{ t('预览导入') }}</button>
          </form>
          <div v-if="preview" class="preview">
            <p>{{ t('全版合计') }} {{ preview.totalBefore }} → {{ preview.totalAfter }} {{ detail.calendar.currency }}</p>
            <table>
              <thead><tr><th>{{ t('文件行') }}</th><th>{{ t('操作') }}</th><th>{{ t('年度金额') }}</th><th>{{ t('期间差异') }}</th></tr></thead>
              <tbody>
                <tr v-for="row in preview.rows" :key="row.rowNumber">
                  <td>{{ row.rowNumber }}</td>
                  <td>{{ t(budgetMessage(row.issue || row.action)) }}</td>
                  <td>{{ row.before?.annualAmount ?? '—' }} → {{ row.after?.annualAmount ?? '—' }}</td>
                  <td>
                    <span v-for="(after, index) in row.after?.periodAmounts ?? []" :key="after.periodId" class="period-diff">
                      {{ detail.calendar.periods.find(period => period.id === after.periodId)?.number }}:
                      {{ row.before?.periodAmounts[index]?.value ?? '—' }} → {{ after.value }}
                    </span>
                  </td>
                </tr>
              </tbody>
            </table>
            <button v-if="preview.ready" v-permission="'fin-budget:import'" type="button" :disabled="locked" @click="confirmImport">{{ t('确认应用预览') }}</button>
          </div>
        </template>
      </template>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { fileContentApi } from '@/api/pub/fileContent'
import {
  budgetDraftApi as api, type BudgetCalendar, type BudgetDetail, type BudgetImportPreview,
  type BudgetLedger, type BudgetLine, type BudgetMasterChoice, type BudgetMasterChoices,
  type BudgetReview, type BudgetRoot, type BudgetRoute, type BudgetSpread, type BudgetVersion,
} from '@/api/fin/budgetDraft'
import { glUuid } from './glJournalDraft'
import BudgetActualCopyPanel from './BudgetActualCopyPanel.vue'
import { budgetMessage } from './budgetDraftMessages'
import {
  beginBudgetCommand, finishBudgetCommand, forgetBudgetAuthority, isCurrentBudget, markBudgetRollback,
  matchesBudgetReceipt, pendingBudget, replaceBudgetInput, retryBudgetCommand, type BudgetIntent,
} from './budgetDraftRecovery'

const { t } = useI18n()
const ledger = ref('')
const ledgers = ref<BudgetLedger[]>([])
const roots = ref<BudgetRoot[]>([])
const rootId = ref('')
const versions = ref<BudgetVersion[]>([])
const versionId = ref('')
const detail = ref<BudgetDetail>()
const review = ref<BudgetReview>()
const reason = ref('')
const masters = ref<BudgetMasterChoices>({ accounts: [], centers: [] })
const year = ref(new Date().getFullYear())
const rootName = ref('')
const versionName = ref('')
const defaultMode = ref('NONE')
const defaultBasis = ref('YTD')
const approvedId = ref('')
const editing = ref<BudgetLine>()
const accountId = ref('')
const centerId = ref('')
const spread = ref<BudgetSpread['kind']>('EVEN')
const annual = ref('')
const periodInput = ref<string[]>([])
const memo = ref('')
const controlMode = ref('')
const controlBasis = ref('')
const fileId = ref('')
const mode = ref('INSERT_ONLY')
const preview = ref<BudgetImportPreview>()
const message = ref('')
const busy = ref(false)
const pending = computed(() => pendingBudget(ledger.value))
const locked = computed(() => busy.value || !!pending.value)
const approved = computed(() => versions.value.filter(row => row.state === 'APPROVED'))
const activeRoot = computed(() => roots.value.find(row => row.id === rootId.value))
const isDraft = computed(() => detail.value?.version.state === 'DRAFT')
let generation = 0

function label(id: string, values: BudgetMasterChoice[]) {
  return values.find(choice => choice.reference.id === id)?.code ?? id
}

function ticket() { return { generation: ++generation, stamp: identityStamp(), ledger: ledger.value, root: rootId.value, version: versionId.value } }
function current(value: ReturnType<typeof ticket>) {
  return value.generation === generation && value.stamp === identityStamp() && value.ledger === ledger.value
    && value.root === rootId.value && value.version === versionId.value && authenticationCanRead()
}

type Failure = { response?: { status?: number; data?: { message?: string } } }
function errorCode(error: unknown) { return (error as Failure)?.response?.data?.message }
async function run<T>(perform: (value: ReturnType<typeof ticket>) => Promise<T>, apply: (result: T) => void | Promise<void>) {
  const value = ticket()
  busy.value = true
  message.value = ''
  try {
    const result = await perform(value)
    if (current(value)) await apply(result)
  } catch (error) {
    if (current(value)) message.value = t(budgetMessage(errorCode(error) ?? 'BUDGET_QUERY_UNAVAILABLE'))
  } finally {
    if (generation === value.generation) busy.value = false
  }
}

function resetLine() {
  editing.value = undefined
  accountId.value = ''
  centerId.value = ''
  spread.value = 'EVEN'
  annual.value = ''
  periodInput.value = (detail.value?.calendar.periods ?? []).map(() => '')
  memo.value = ''
  controlMode.value = ''
  controlBasis.value = ''
}

function resetVersion() {
  review.value = undefined
  reason.value = ''
  detail.value = undefined
  masters.value = { accounts: [], centers: [] }
  preview.value = undefined
  fileId.value = ''
  resetLine()
}

async function selectLedger(preferredRoot = '') {
  roots.value = []
  rootId.value = ''
  versions.value = []
  versionId.value = ''
  approvedId.value = ''
  resetVersion()
  if (!ledger.value) return
  const selected = ledger.value
  await run(value => api.roots(value.ledger), async rows => {
    roots.value = rows
    if (preferredRoot && rows.some(row => row.id === preferredRoot)) {
      rootId.value = preferredRoot
      await selectRoot()
    }
  })
  if (selected === ledger.value && pending.value && !pending.value.rolledBack) await recover()
}

async function selectRoot(preferredVersion = '') {
  versions.value = []
  versionId.value = ''
  approvedId.value = ''
  resetVersion()
  if (rootId.value) await run(value => api.versions(value.ledger, value.root), async rows => {
    versions.value = rows
    if (preferredVersion && rows.some(row => row.id === preferredVersion)) {
      versionId.value = preferredVersion
      await selectVersion()
    }
  })
}

async function selectVersion() {
  resetVersion()
  if (versionId.value) await run(async value => {
    const selected = await api.detail(value.ledger, value.version)
    return { selected, choices: await api.masters(value.ledger), status: await api.review(value.ledger, value.version) }
  }, ({ selected, choices, status }) => {
    if (!glUuid(versionId.value) || glUuid(selected.version.id) !== glUuid(versionId.value) ||
        glUuid(selected.version.rootId) !== glUuid(rootId.value) || !status?.rv || status.rv !== selected.version.rv ||
        glUuid(status.versionId) !== glUuid(versionId.value)) {
      message.value = t(budgetMessage('BUDGET_VERSION_STALE'))
      return
    }
    review.value = status
    detail.value = selected
    masters.value = choices
    resetLine()
  })
}

async function reopen() {
  const version = detail.value?.version
  if (!version || locked.value) return
  await submit('version-revisions', '/versions/' + version.id + '/revisions', { expectedRv: version.rv, name: version.name })
}

async function reviewCommand(route: 'submit' | 'withdraw' | 'activate') {
  const status = review.value
  if (!status || locked.value || !reason.value || status.rv !== detail.value?.version.rv) return
  const body = { expectedRv: status.rv, reason: reason.value }
  if (route !== 'submit' && !glUuid(status.submissionId)) return
  if (route === 'activate' && (!glUuid(status.decisionId) || !(status.replaces === null || glUuid(status.replaces)))) return
  await submit(route, '/versions/' + versionId.value + '/' + route, route === 'submit' ? body :
    route === 'withdraw' ? { ...body, submissionId: status.submissionId } :
      { ...body, submissionId: status.submissionId, decisionId: status.decisionId, replaces: status.replaces })
}

async function createRoot() {
  if (locked.value) return
  const name = rootName.value.trim()
  const selectedYear = year.value
  await run(value => api.calendar(value.ledger, selectedYear), async (calendar: BudgetCalendar) => {
    if (rootName.value.trim() !== name || year.value !== selectedYear) return
    await submit('roots', '/budgets', { name, calendarId: calendar.calendarId, fiscalYear: calendar.fiscalYear, expectedCalendarDigest: calendar.digest })
  })
}

async function createVersion() {
  const source = approved.value.find(row => row.id === approvedId.value)
  const approvedSource = source ? { versionId: source.id, revision: source.revision } : null
  await submit('versions', '/budgets/' + rootId.value + '/versions', { name: versionName.value.trim(), approvedSource,
    defaultControlMode: defaultMode.value, defaultControlBasis: defaultBasis.value })
}

async function createFromActual(mappingId: string) {
  if (locked.value || !versionName.value.trim() || !glUuid(mappingId)) return
  await submit('versions', '/budgets/' + rootId.value + '/versions', { name: versionName.value.trim(), mappingId,
    defaultControlMode: defaultMode.value, defaultControlBasis: defaultBasis.value })
}

function editLine(line: BudgetLine) {
  editing.value = line
  accountId.value = line.bucket.account.id
  centerId.value = line.bucket.center?.id ?? 'ALL'
  spread.value = line.spreadInput.kind
  annual.value = 'annualAmount' in line.spreadInput ? line.spreadInput.annualAmount : ''
  periodInput.value = line.spreadInput.kind === 'SEASONAL' ? line.spreadInput.periodWeights.map(item => item.value)
    : line.spreadInput.kind === 'MANUAL' ? line.spreadInput.periodAmounts.map(item => item.value)
      : line.periodAmounts.map(() => '')
  memo.value = line.memo ?? ''
  controlMode.value = line.controlMode ?? ''
  controlBasis.value = line.controlBasis ?? ''
}

async function saveLine() {
  if (locked.value || !detail.value) return
  const account = masters.value.accounts.find(item => item.reference.id === accountId.value)?.reference
  const center = masters.value.centers.find(item => item.reference.id === centerId.value)?.reference
  if (!account || (!center && centerId.value !== 'ALL')) return
  const list = detail.value.calendar.periods.map((period, index) => ({ periodId: period.id, value: periodInput.value[index] ?? '' }))
  const spreadInput: BudgetSpread = spread.value === 'EVEN' ? { kind: 'EVEN', annualAmount: annual.value }
    : spread.value === 'SEASONAL' ? { kind: 'SEASONAL', annualAmount: annual.value, periodWeights: list }
      : { kind: 'MANUAL', periodAmounts: list }
  const currentLine = editing.value
  const costObject = currentLine?.bucket.costObject
  await submit('lines', '/versions/' + versionId.value + '/lines' + (currentLine ? '/' + currentLine.id : ''),
    { expectedRv: detail.value.version.rv,
      line: { account, center: center ? { kind: 'EXACT', reference: center } : { kind: 'ALL' },
        costObject: costObject ? { kind: 'EXACT', reference: costObject } : { kind: 'ALL' }, spreadInput, memo: memo.value,
        controlMode: controlMode.value || null, controlBasis: controlBasis.value || null } },
    currentLine ? 'PUT' : 'POST')
}

async function removeLine(line: BudgetLine) {
  if (!detail.value) return
  await submit('line-discard', '/versions/' + versionId.value + '/lines/' + line.id + '/discard',
    { expectedRv: detail.value.version.rv })
}

async function downloadTemplate() {
  await run(value => api.template(value.ledger, value.version), blob => {
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = '预算导入模板.xlsx'
    link.click()
    setTimeout(() => URL.revokeObjectURL(url), 0)
  })
}

async function previewImport() {
  const expected = detail.value?.version.rv
  const file = glUuid(fileId.value)
  if (!file || !expected || locked.value) return
  const strategy = mode.value
  preview.value = undefined
  await run(async value => {
    const exact = await fileContentApi.read(file)
    if (!current(value) || !exact.data) return
    return api.preview(value.ledger, value.version, exact.data.contentRef, strategy, expected)
  }, original => {
    if (original && glUuid(original.versionId) === glUuid(versionId.value) && glUuid(original.previewId)
      && original.expectedRv === expected) preview.value = original
  })
}

async function confirmImport() {
  const original = preview.value
  if (locked.value || !original?.ready || !detail.value || !original.expectedRv || original.expectedRv !== detail.value.version.rv
      || glUuid(original.versionId) !== glUuid(versionId.value)) return
  await submit('imports', '/versions/' + versionId.value + '/imports',
    { previewId: original.previewId, expectedRv: original.expectedRv })
}

async function submit(route: BudgetRoute, path: string, body: object, method: 'POST' | 'PUT' = 'POST') {
  const target = body as { expectedRv?: string; previewId?: string; mappingId?: string }
  const record = beginBudgetCommand({ ledger: ledger.value, route, method, path, rootId: route === 'roots' ? null : rootId.value,
    versionId: route === 'roots' || route === 'versions' ? null : versionId.value, previewId: target.previewId ?? target.mappingId ?? null,
    expectedRevision: target.expectedRv ? detail.value?.version.revision ?? null : null,
    needsPreview: route === 'imports' || !!target.mappingId }, body)
  if (record) await send(record)
}

async function send(record: BudgetIntent, lookup = false) {
  await run(async () => {
    try {
      return lookup ? await api.recover(record.ledger, record.route, record.command.commandId)
        : await api.command(record.ledger, record.method, record.path, record.command)
    } catch (error) {
      return { failed: true as const, error }
    }
  }, async result => {
    if (!isCurrentBudget(record)) return
    if ('failed' in result) {
      const code = errorCode(result.error)
      const status = (result.error as Failure)?.response?.status
      if (!lookup && code === 'TECHNICAL_RETRY') markBudgetRollback(record)
      else if (!lookup && status && [400, 403, 404, 409, 412, 422, 428].includes(status)) finishBudgetCommand(record)
      message.value = t(budgetMessage(code ?? 'BUDGET_RESULT_PENDING'))
      return
    }
    if (!matchesBudgetReceipt(record, result)) {
      message.value = t(budgetMessage('BUDGET_RESULT_PENDING'))
      return
    }
    finishBudgetCommand(record)
    if (record.route === 'roots') await selectLedger(result.rootId)
    else if (record.route === 'versions' && (!rootId.value || rootId.value === result.rootId)) {
      rootId.value = result.rootId
      await selectRoot(result.versionId ?? '')
    } else if (versionId.value === result.versionId) await selectVersion()
    if (record.stamp === identityStamp() && record.ledger === ledger.value && authenticationCanRead())
      message.value = t(result.outcome === 'COMMITTED' ? '保存成功' : budgetMessage(result.outcome))
  })
}

const recover = async () => { if (pending.value) await send(pending.value, true) }
const retry = async () => {
  const record = pending.value && retryBudgetCommand(pending.value)
  if (record) await send(record)
}

watch([rootName, year, versionName, approvedId, defaultMode, defaultBasis, accountId, centerId, spread, annual, periodInput, memo,
  controlMode, controlBasis, editing, reason],
  () => replaceBudgetInput(ledger.value), { deep: true, flush: 'sync' })
watch([fileId, mode], () => {
  preview.value = undefined
  replaceBudgetInput(ledger.value)
  if (busy.value) { generation++; busy.value = false }
}, { flush: 'sync' })
watch([ledger, rootId, versionId], (_, previous) => { replaceBudgetInput(previous[0]); generation++ }, { flush: 'sync' })

function authorityChanged() {
  generation++
  busy.value = false
  forgetBudgetAuthority()
  ledger.value = ''
  ledgers.value = []
  void selectLedger()
  if (authenticationCanRead()) void run(() => api.options(), items => { ledgers.value = items })
}
onMounted(() => {
  window.addEventListener(AUTH_EVENT, authorityChanged)
  authorityChanged()
})
onUnmounted(() => {
  generation++
  window.removeEventListener(AUTH_EVENT, authorityChanged)
})
</script>

<style scoped>
.draft-panel { display: grid; gap: 1rem; }
.controls, .periods { display: flex; flex-wrap: wrap; align-items: end; gap: .75rem; }
.controls label, .periods label { display: grid; gap: .25rem; }
input, select, button { padding: .4rem .55rem; border: 1px solid var(--el-border-color); border-radius: 4px; }
button { cursor: pointer; }
button:disabled { cursor: default; opacity: .55; }
table { border-collapse: collapse; width: 100%; }
th, td { border-bottom: 1px solid var(--el-border-color-light); padding: .5rem; text-align: left; }
.period-diff { display: inline-block; margin: 0 .5rem .25rem 0; }
</style>
