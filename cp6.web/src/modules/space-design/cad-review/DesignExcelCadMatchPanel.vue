<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import DesignImportPreview from './DesignImportPreview.vue'
import { sameId } from './importReview'
import { designExcelCadMatchApi, type MatchPage } from '@/api/space/designExcelCadMatch'
import type {
  ISpaceExcelCadApplyDto,
  ISpaceExcelCadRackMatchV1,
} from '../../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

const props = defineProps<{
  versionId: string
  jobId: string
  currentContentRevision?: number
  currentFloorRevision?: number
  clientInstanceId?: string
  leaseId?: string
}>()

const emit = defineEmits<{
  locate: [row: ISpaceExcelCadRackMatchV1]
  applied: [confirmation: ISpaceExcelCadApplyDto]
  close: []
}>()

const result = ref<MatchPage | null>(null)
const activeJob = ref(props.jobId)
let requestSequence = 0
function readStamp() {
  try { return identityStamp() } catch { return undefined }
}
function clearPage() {
  ++requestSequence
  ++matchPollGeneration
  ++confirmationPollGeneration
  result.value = null
  confirmation.value = null
  confirming.value = false
  loading.value = false
  applyJobId.value = ''
  confirmationError.value = ''
  error.value = ''
}
function onIdentityChange() {
  clearPage()
  error.value = '身份已变化，请重新打开匹配作业。'
}
window.addEventListener(AUTH_EVENT, onIdentityChange)
const loading = ref(false)
const error = ref('')
const confirming = ref(false)
const confirmationError = ref('')
const confirmation = ref<ISpaceExcelCadApplyDto | null>(null)
const applyJobId = ref('')
const emittedApplyJobId = ref('')
const disposition = ref('')
const rackCode = ref('')
const sourceRef = ref('')
const onlyLocatable = ref(false)
const currentCursor = ref<string>()
const previousCursors = ref<Array<string | undefined>>([])
let matchPollGeneration = 0
let confirmationPollGeneration = 0

const rows = computed(() => result.value?.rows ?? [])
const summary = computed(() => result.value?.summary)
const terminal = computed(() => [
  'Succeeded',
  'Failed',
  'Cancelled',
  'DeadLetter',
].includes(result.value?.jobStatus ?? ''))
const stale = computed(() =>
  result.value?.importPreview?.isCurrent === false || props.currentContentRevision !== undefined
  && result.value?.expectedContentRevision !== undefined
  && props.currentContentRevision !== result.value.expectedContentRevision,
)
const canConfirm = computed(() => result.value?.canConfirm === true
  && !stale.value && !result.value.importPreview?.successorJobId
  && (!result.value.importPreview || result.value.importPreview.providerStatus === 'QUALIFIED')
  && props.currentFloorRevision !== undefined
  && Boolean(props.clientInstanceId)
  && Boolean(props.leaseId))

watch(
  () => [props.versionId, props.jobId, props.currentContentRevision],
  () => {
    activeJob.value = props.jobId
    void resetAndLoad()
  },
  { immediate: true, flush: 'sync' },
)

onBeforeUnmount(() => {
  window.removeEventListener(AUTH_EVENT, onIdentityChange)
  clearPage()
})

async function openJob(job: string) {
  activeJob.value = job
  await resetAndLoad()
}

async function resetAndLoad(): Promise<void> {
  clearPage()
  const generation = matchPollGeneration
  emittedApplyJobId.value = ''
  currentCursor.value = undefined
  previousCursors.value = []
  await loadPage()
  for (let attempt = 0; attempt < 450
    && generation === matchPollGeneration
    && !terminal.value
    && !error.value; attempt += 1) {
    await delay(2_000)
    if (generation !== matchPollGeneration) return
    await loadPage()
  }
  if (generation === matchPollGeneration && !terminal.value && !error.value) {
    error.value = '等待权威匹配超时；后台任务仍可通过“应用筛选 / 刷新”继续恢复。'
  }
}

async function confirmMatch(): Promise<void> {
  const match = result.value
  if (!canConfirm.value || !match?.artifactId || !match.artifactPayloadSha256
      || match.expectedContentRevision === undefined
      || props.currentFloorRevision === undefined
      || !props.clientInstanceId
      || !props.leaseId) return
  const generation = matchPollGeneration
  const stamp = readStamp()
  if (!stamp) { confirmationError.value = '无法核实当前身份，请恢复浏览器存储后重试。'; return }
  confirming.value = true
  confirmationError.value = ''
  try {
    const accepted = await designExcelCadMatchApi.confirm(
      props.versionId,
      activeJob.value,
      {
        confirmed: true,
        artifactId: match.artifactId,
        artifactPayloadSha256: match.artifactPayloadSha256,
        expectedContentRevision: match.expectedContentRevision,
        clientInstanceId: props.clientInstanceId,
        leaseId: props.leaseId,
        expectedFloorRevision: props.currentFloorRevision,
      },
      `excel-cad-apply:${activeJob.value}:${match.artifactPayloadSha256}`,
    )
    if (generation !== matchPollGeneration || stamp !== readStamp()) return
    if (!sameId(accepted.matchJobId, activeJob.value) || !accepted.applyJobId?.trim()) throw new Error()
    applyJobId.value = accepted.applyJobId ?? ''
    if (applyJobId.value) await monitorConfirmation()
  } catch {
    if (generation === matchPollGeneration && stamp === readStamp())
      confirmationError.value = '写入结果未核实，请先刷新原作业。'
  } finally {
    if (generation === matchPollGeneration) confirming.value = false
  }
}

async function monitorConfirmation(): Promise<void> {
  const generation = ++confirmationPollGeneration
  for (let attempt = 0; attempt < 450 && generation === confirmationPollGeneration; attempt += 1) {
    await refreshConfirmation()
    const status = confirmation.value?.jobStatus ?? ''
    if (['Succeeded', 'Failed', 'Cancelled', 'DeadLetter'].includes(status)
      || confirmationError.value) return
    await delay(2_000)
  }
  if (generation === confirmationPollGeneration) {
    confirmationError.value = '等待 Apply 超时；请使用“刷新写入状态”继续恢复。'
  }
}

async function refreshConfirmation(): Promise<void> {
  if (!applyJobId.value) return
  const generation = confirmationPollGeneration
  const stamp = readStamp()
  confirmationError.value = ''
  try {
    const loaded = await designExcelCadMatchApi.getConfirmation(
      props.versionId,
      activeJob.value,
      applyJobId.value,
    )
    if (generation !== confirmationPollGeneration || stamp !== readStamp()) return
    if (!sameId(loaded.matchJobId, activeJob.value) || !sameId(loaded.applyJobId, applyJobId.value))
      throw new Error()
    confirmation.value = loaded
    if (loaded.jobStatus === 'Succeeded'
      && loaded.applyJobId
      && emittedApplyJobId.value !== loaded.applyJobId) {
      emittedApplyJobId.value = loaded.applyJobId
      emit('applied', loaded)
    }
  } catch {
    if (generation === confirmationPollGeneration && stamp === readStamp())
      confirmationError.value = '确认任务状态加载失败，请稍后刷新。'
  }
}

async function loadPage(cursor = currentCursor.value): Promise<void> {
  if (!props.versionId || !activeJob.value) return
  const sequence = ++requestSequence
  const stamp = readStamp()
  const current = () => sequence === requestSequence && stamp === readStamp()
  loading.value = true
  error.value = ''
  try {
    const loaded = await designExcelCadMatchApi.get(
      props.versionId,
      activeJob.value,
      {
        disposition: disposition.value || undefined,
        rackCode: rackCode.value.trim() || undefined,
        sourceRef: sourceRef.value.trim() || undefined,
        onlyLocatable: onlyLocatable.value,
        limit: 50,
        cursor,
      },
    )
    if (!current()) return
    if (!sameId(loaded.jobId, activeJob.value) || !sameId(loaded.modelVersionId, props.versionId) ||
        (loaded.jobStatus === 'Succeeded' && (!loaded.artifactPayloadSha256 ||
          !loaded.artifactId || !Number.isSafeInteger(loaded.expectedContentRevision) ||
          !Array.isArray(loaded.rows) || loaded.rows.length !== loaded.returnedRowCount)))
      throw new Error()
    result.value = loaded
    currentCursor.value = cursor
  } catch {
    if (!current()) return
    result.value = null
    error.value = '权威匹配结果加载失败，请检查权限或稍后重试。'
  } finally {
    if (current()) loading.value = false
  }
}

async function nextPage(): Promise<void> {
  const cursor = result.value?.nextCursor
  if (!cursor) return
  previousCursors.value.push(currentCursor.value)
  await loadPage(cursor)
}

async function previousPage(): Promise<void> {
  if (previousCursors.value.length === 0) return
  await loadPage(previousCursors.value.pop())
}

function locate(row: ISpaceExcelCadRackMatchV1): void {
  if (stale.value || !row.location?.canFocusCanvas) return
  emit('locate', row)
}

function dispositionType(value?: string) {
  switch (value) {
    case 'Conflict':
    case 'Error':
      return 'danger'
    case 'Unmatched':
      return 'warning'
    case 'New':
    case 'Update':
      return 'primary'
    default:
      return 'success'
  }
}

function shortHash(value?: string): string {
  return value ? `${value.slice(0, 10)}…${value.slice(-8)}` : '—'
}

function delay(milliseconds: number): Promise<void> {
  return new Promise(resolve => window.setTimeout(resolve, milliseconds))
}
</script>

<template>
  <section class="match-panel" data-test="excel-cad-match-panel">
    <header class="panel-header">
      <div>
        <h2>Excel–CAD 权威匹配</h2>
        <p>任务 {{ activeJob }} · {{ result?.jobStatus ?? '加载中' }}</p>
      </div>
      <el-button text aria-label="关闭权威匹配面板" @click="emit('close')">
        关闭
      </el-button>
    </header>

    <el-alert
      v-if="stale"
      data-test="match-stale"
      type="error"
      :closable="false"
      title="当前 Draft 已发生变化；结果仍可审阅，但不能用于后续确认。"
    />
    <el-alert
      v-else-if="error"
      data-test="match-error"
      type="error"
      :closable="false"
      :title="error"
    />
    <el-alert
      v-else-if="result && !terminal"
      data-test="match-pending"
      type="info"
      :closable="false"
      title="服务端正在生成权威匹配产物，工作台会自动刷新进度。"
    />
    <el-alert
      v-if="result && ['Failed', 'DeadLetter', 'Cancelled'].includes(result.jobStatus ?? '')"
      data-test="match-failure"
      type="error"
      :closable="false"
      :title="result.lastErrorSummary?.trim() || '匹配作业未完成，请核对来源后重新匹配。'"
      :description="result.lastErrorCode"
    />
    <el-alert
      v-else-if="result?.jobStatus === 'Succeeded' && !result.importPreview && !result.canConfirm"
      data-test="match-legacy"
      type="warning"
      :closable="false"
      title="旧预览缺少版本化来源。请重新匹配后再审核。"
    />

    <div class="summary-grid" data-test="match-summary">
      <span>总行数 <strong>{{ summary?.excelRackRowCount ?? 0 }}</strong></span>
      <span>新增 <strong>{{ summary?.newCount ?? 0 }}</strong></span>
      <span>更新 <strong>{{ summary?.updateCount ?? 0 }}</strong></span>
      <span>不变 <strong>{{ summary?.unchangedCount ?? 0 }}</strong></span>
      <span>未匹配 <strong>{{ summary?.unmatchedCount ?? 0 }}</strong></span>
      <span>冲突/错误
        <strong>{{ (summary?.conflictCount ?? 0) + (summary?.errorCount ?? 0) }}</strong>
      </span>
    </div>

    <div class="authority">
      <el-tag :type="canConfirm ? 'success' : 'warning'">
        {{ canConfirm ? '满足后续确认条件' : '当前仅可审阅' }}
      </el-tag>
      <span>产物 {{ shortHash(result?.artifactPayloadSha256) }}</span>
      <span>文件 {{ shortHash(result?.fileSha256) }}</span>
    </div>

    <DesignImportPreview
      v-if="result?.importPreview && !error"
      :key="activeJob"
      :page="result"
      :proof="result.importPreview"
      :read-only="stale || loading"
      @open="openJob"
      @refresh="resetAndLoad"
    />
    <el-button v-if="activeJob !== jobId" @click="openJob(jobId)">返回原预览</el-button>

    <div class="confirmation" data-test="match-confirmation">
      <el-button
        type="primary"
        :disabled="!canConfirm"
        :loading="confirming"
        data-test="confirm-match"
        @click="confirmMatch"
      >确认写入当前 Draft</el-button>
      <el-button
        v-if="applyJobId"
        :disabled="confirming"
        data-test="refresh-confirmation"
        @click="refreshConfirmation"
      >刷新写入状态</el-button>
      <span v-if="confirmation">
        Apply {{ confirmation.jobStatus }} · 批次
        {{ shortHash(confirmation.commandBatchId) }}
      </span>
      <el-alert
        v-if="confirmation?.jobStatus === 'Succeeded'"
        type="success"
        :closable="false"
        data-test="confirmation-succeeded"
        title="权威匹配已原子写入 Draft；重复确认不会重复创建货架。"
      />
      <el-alert
        v-else-if="confirmationError"
        type="error"
        :closable="false"
        data-test="confirmation-error"
        :title="confirmationError"
      />
    </div>

    <div class="filters">
      <el-select v-model="disposition" aria-label="匹配结果">
        <el-option label="全部结果" value="" />
        <el-option label="新增" value="New" />
        <el-option label="更新" value="Update" />
        <el-option label="不变" value="Unchanged" />
        <el-option label="未匹配" value="Unmatched" />
        <el-option label="冲突" value="Conflict" />
        <el-option label="错误" value="Error" />
      </el-select>
      <el-input v-model="rackCode" clearable placeholder="货架编码" />
      <el-input v-model="sourceRef" clearable placeholder="CAD SourceRef" />
      <el-checkbox v-model="onlyLocatable">仅可定位</el-checkbox>
      <el-button :loading="loading" @click="resetAndLoad">应用筛选 / 刷新</el-button>
    </div>

    <div v-loading="loading" class="rows">
      <div v-if="!loading && rows.length === 0" class="empty">
        当前筛选没有匹配行
      </div>
      <button
        v-for="row in rows"
        :key="row.excelRowId"
        type="button"
        class="match-row"
        :disabled="stale || !row.location?.canFocusCanvas"
        data-test="match-row"
        @click="locate(row)"
      >
        <span class="row-title">
          <el-tag size="small" :type="dispositionType(row.disposition)">
            {{ row.disposition }}
          </el-tag>
          <strong>{{ row.values?.rackCode || '未命名货架' }}</strong>
        </span>
        <span>Excel {{ row.sourceSheet }} / 第 {{ row.rowNumber }} 行</span>
        <span>CAD {{ row.matchedSourceRef || '未匹配' }}</span>
        <span>坐标（毫米） X {{ row.values?.xMillimeters ?? '未知' }}
          · Y {{ row.values?.yMillimeters ?? '未知' }} · Z {{ row.values?.zMillimeters ?? '未知' }}</span>
        <span v-if="row.keyEvidence?.length">候选 {{ row.keyEvidence.map(k => k.candidateId).join('、') }}</span>
        <span v-if="row.differenceFields?.length">
          差异：{{ row.differenceFields.join('、') }}
        </span>
        <span v-if="row.errorCodes?.length" class="row-error">
          {{ row.errorCodes.join('、') }}
        </span>
      </button>
    </div>

    <footer class="pagination">
      <span>共 {{ result?.totalRowCount ?? 0 }} 行</span>
      <el-button
        size="small"
        :disabled="previousCursors.length === 0 || loading"
        @click="previousPage"
      >上一页</el-button>
      <el-button
        size="small"
        :disabled="!result?.nextCursor || loading"
        @click="nextPage"
      >下一页</el-button>
    </footer>
  </section>
</template>

<style scoped>
.match-panel {
  box-sizing: border-box;
  width: 420px;
  padding: 14px;
  overflow: auto;
  color: var(--space-studio-text, #101828);
  background: var(--space-studio-panel, #fff);
  border-left: 1px solid var(--space-studio-border, #dfe4ea);
}

.panel-header,
.pagination,
.row-title {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.panel-header h2 {
  margin: 0;
  font-size: 16px;
}

.panel-header p,
.authority,
.pagination {
  color: var(--space-studio-muted, #667085);
  font-size: 14px;
}

.panel-header p {
  margin: 4px 0 0;
}

.summary-grid {
  display: grid;
  grid-template-columns: repeat(3, 1fr);
  gap: 8px;
  margin: 12px 0;
}

.summary-grid span {
  padding: 8px;
  background: var(--space-studio-panel-raised, #f8fafc);
  border-radius: 6px;
}

.authority {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-bottom: 12px;
}

.confirmation {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-bottom: 12px;
  color: var(--space-studio-muted, #475467);
  font-size: 16px;
  line-height: 1.45;
}

.confirmation :deep(.el-alert) {
  width: 100%;
}

.filters {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 8px;
}

.rows {
  min-height: 120px;
  margin: 12px 0;
}

.match-row {
  display: grid;
  width: 100%;
  min-height: 44px;
  padding: 10px;
  margin-bottom: 8px;
  text-align: left;
  background: var(--space-studio-panel-raised, #f8fafc);
  border: 1px solid var(--space-studio-border, #e2e8f0);
  border-radius: 6px;
  cursor: pointer;
  color: var(--space-studio-text, #475467);
  font-size: 16px;
  line-height: 1.45;
  gap: 4px;
}

.match-row:hover {
  border-color: #3b82f6;
}

.match-row:disabled {
  cursor: not-allowed;
  opacity: 0.7;
}

.match-row:focus-visible {
  outline: 3px solid var(--space-studio-focus, #0e7490);
  outline-offset: 2px;
}

.row-title {
  justify-content: flex-start;
}

.row-error {
  color: #b42318;
}

.empty {
  padding: 28px 8px;
  color: var(--space-studio-muted, #64748b);
  text-align: center;
}

.match-panel :deep(.el-button),
.match-panel :deep(.el-input__wrapper),
.match-panel :deep(.el-select__wrapper),
.match-panel :deep(.el-checkbox) { min-height: 44px; }
.match-panel :deep(.el-button:focus-visible),
.match-panel :deep(.el-input__wrapper:focus-within),
.match-panel :deep(.el-select__wrapper:focus-within) { outline: 3px solid var(--space-studio-focus, #0e7490); outline-offset: 2px; }

@media (max-width: 900px) {
  .match-panel {
    width: 100%;
    max-height: 50vh;
    border-top: 1px solid var(--space-studio-border, #dfe4ea);
    border-left: 0;
  }
}
</style>
