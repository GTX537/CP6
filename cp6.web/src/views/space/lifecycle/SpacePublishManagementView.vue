<template>
  <CpPageShell :title="tr('space.publishManagement.title', '版本发布管理')">
    <template #actions>
      <router-link to="/space/location-publish" class="legacy-link">
        {{ tr('space.publishManagement.locationTools', '库位发布工具') }}
      </router-link>
      <el-button :loading="scopeLoading" @click="refreshScope">
        {{ tr('space.common.refresh', '刷新') }}
      </el-button>
    </template>

    <section class="hero-panel">
      <div>
        <div class="eyebrow">SPACE CONTROL PLANE</div>
        <h2>{{ tr('space.publishManagement.hero', '从验证到上线，一条可追溯的发布链') }}</h2>
        <p>{{ tr('space.publishManagement.heroHint', '先确认模型差异与 WMS 影响，再附上外部审批凭据并启动发布。') }}</p>
      </div>
      <div class="scope-controls">
        <label>
          <span>{{ tr('space.publishManagement.site', '站点') }}</span>
          <el-select v-model="siteId" filterable :placeholder="tr('space.publishManagement.selectSite', '选择站点')">
            <el-option v-for="site in sites" :key="site.id" :value="site.id!" :label="`${site.siteCode} · ${site.siteName}`" />
          </el-select>
        </label>
        <label>
          <span>{{ tr('space.publishManagement.candidate', '待发布版本') }}</span>
          <el-select v-model="candidateId" filterable :disabled="!siteId" :placeholder="tr('space.publishManagement.selectCandidate', '选择 Ready 版本')">
            <el-option
              v-for="version in candidates"
              :key="version.id"
              :value="version.id!"
              :label="`v${version.versionNo} · ${version.name}`"
            />
          </el-select>
        </label>
      </div>
      <div v-if="model" class="environment-strip">
        <div><span>{{ tr('space.publishManagement.current', '当前线上') }}</span><strong>{{ publishedVersionLabel }}</strong></div>
        <div><span>{{ tr('space.publishManagement.mode', '模型模式') }}</span><strong>{{ model.mode || '—' }}</strong></div>
        <div><span>{{ tr('space.publishManagement.cutover', '切换状态') }}</span><strong>{{ model.cutoverState || '—' }}</strong></div>
      </div>
    </section>

    <SpacePublicationFreeze v-if="!initialScopePending" :site-id="siteId" :model="model" :versions="versions" />

    <CpEmpty v-if="!siteId" :text="tr('space.publishManagement.emptySite', '先选择站点，再开始发布检查。')" />

    <template v-else>
      <section class="stage-panel" aria-live="polite">
        <el-steps :active="activeStage" finish-status="success" align-center>
          <el-step :title="tr('space.publishManagement.stage.validate', '验证')" :description="validationStageText" />
          <el-step :title="tr('space.publishManagement.stage.preview', '差异预览')" :description="previewStageText" />
          <el-step :title="tr('space.publishManagement.stage.approval', '审批凭据')" :description="approvalStageText" />
          <el-step :title="tr('space.publishManagement.stage.progress', '发布进度')" :description="attemptStageText" />
        </el-steps>
      </section>

      <div class="work-grid">
        <main class="work-main">
          <section class="work-card validation-card">
            <header class="card-head">
              <div>
                <span class="step-kicker">01 / VALIDATE</span>
                <h3>{{ tr('space.publishManagement.validationTitle', '发布前验证') }}</h3>
              </div>
              <el-button
                v-permission="'space:model:validate'"
                type="primary"
                :disabled="!candidateId"
                :loading="validationLoading"
                @click="startValidation"
              >
                {{ validation ? tr('space.publishManagement.revalidate', '重新验证') : tr('space.publishManagement.validate', '开始验证') }}
              </el-button>
            </header>
            <CpEmpty v-if="!candidateId" :text="tr('space.publishManagement.pickCandidate', '请选择一个 Ready 版本。')" />
            <div v-else-if="validation" class="validation-body">
              <div class="metric-row">
                <div class="metric"><span>{{ tr('space.publishManagement.status', '状态') }}</span><CpTag :tone="statusTone(validation.status)">{{ statusLabel(validation.status) }}</CpTag></div>
                <div class="metric"><span>{{ tr('space.publishManagement.blocking', '阻断') }}</span><strong class="danger-num">{{ validation.blockingCount || 0 }}</strong></div>
                <div class="metric"><span>{{ tr('space.publishManagement.warning', '警告') }}</span><strong>{{ validation.warningCount || 0 }}</strong></div>
                <div class="metric"><span>{{ tr('space.publishManagement.info', '提示') }}</span><strong>{{ validation.infoCount || 0 }}</strong></div>
              </div>
              <el-alert v-if="validation.failureSummary" type="error" :closable="false" show-icon :title="validation.failureCode || tr('space.publishManagement.validationFailed', '验证失败')" :description="validation.failureSummary" />
              <el-table v-if="validation.issues?.length" :data="validation.issues" size="small" max-height="280">
                <el-table-column prop="severity" :label="tr('space.publishManagement.severity', '级别')" width="90" />
                <el-table-column prop="code" :label="tr('space.publishManagement.code', '代码')" width="180" />
                <el-table-column prop="messageArgsJson" :label="tr('space.publishManagement.evidence', '问题证据')" min-width="260" show-overflow-tooltip />
                <el-table-column prop="suggestedActionCode" :label="tr('space.publishManagement.recovery', '建议动作')" min-width="180" />
              </el-table>
            </div>
            <CpEmpty v-else :text="tr('space.publishManagement.notValidated', '尚未验证。验证通过后才能生成发布差异。')" />
          </section>

          <section class="work-card preview-card">
            <header class="card-head">
              <div>
                <span class="step-kicker">02 / PREVIEW</span>
                <h3>{{ tr('space.publishManagement.previewTitle', '差异与 WMS 影响') }}</h3>
              </div>
              <el-button :disabled="validation?.status !== 'Passed'" :loading="previewLoading" @click="loadPreview(false)">
                {{ tr('space.publishManagement.refreshPreview', '生成差异') }}
              </el-button>
            </header>
            <template v-if="preview">
              <div class="preview-summary">
                <div><span>{{ tr('space.publishManagement.changes', '变更') }}</span><strong>{{ preview.changeCount || 0 }}</strong></div>
                <div><span>{{ tr('space.publishManagement.wmsWrites', 'WMS 写入') }}</span><strong>{{ wmsWriteCount }}</strong></div>
                <div><span>{{ tr('space.publishManagement.runtimeOnly', '仅运行时') }}</span><strong>{{ preview.wmsImpact?.runtimeOnlyCount || 0 }}</strong></div>
                <div :class="{ blocked: (preview.wmsImpact?.blockingCount || 0) > 0 }"><span>{{ tr('space.publishManagement.blockers', '阻断影响') }}</span><strong>{{ preview.wmsImpact?.blockingCount || 0 }}</strong></div>
              </div>
              <div class="filter-bar">
                <el-select v-model="previewFilters.objectType" clearable :placeholder="tr('space.publishManagement.objectType', '对象类型')">
                  <el-option v-for="item in objectTypes" :key="item" :label="item" :value="item" />
                </el-select>
                <el-select v-model="previewFilters.action" clearable :placeholder="tr('space.publishManagement.action', '动作')">
                  <el-option v-for="item in actions" :key="item" :label="item" :value="item" />
                </el-select>
                <el-select v-model="previewFilters.impactCode" clearable :placeholder="tr('space.publishManagement.impact', '影响')">
                  <el-option v-for="item in impactCodes" :key="item" :label="item" :value="item" />
                </el-select>
                <el-checkbox v-model="previewFilters.includeNoOp">{{ tr('space.publishManagement.includeNoOp', '显示无变化') }}</el-checkbox>
                <el-button @click="loadPreview(false)">{{ tr('space.common.filter', '筛选') }}</el-button>
              </div>
              <el-table :data="previewItems" size="small" max-height="390" stripe>
                <el-table-column prop="sequenceNo" label="#" width="64" />
                <el-table-column prop="objectType" :label="tr('space.publishManagement.objectType', '对象类型')" width="130" />
                <el-table-column :label="tr('space.publishManagement.change', '变更')" min-width="220">
                  <template #default="{ row }">
                    <div class="change-cell"><CpTag :tone="actionTone(row.action)">{{ row.action }}</CpTag><span class="mono">{{ row.beforeCode || '∅' }} → {{ row.afterCode || '∅' }}</span></div>
                  </template>
                </el-table-column>
                <el-table-column prop="impactCode" :label="tr('space.publishManagement.impact', '影响')" min-width="160">
                  <template #default="{ row }"><span :class="{ 'blocking-text': row.blocking }">{{ row.impactCode }}</span></template>
                </el-table-column>
                <el-table-column prop="logicalId" :label="tr('space.publishManagement.logicalId', '逻辑 ID')" min-width="230" show-overflow-tooltip />
              </el-table>
              <div class="preview-foot">
                <span class="hash">Plan {{ shortHash(preview.planHash) }} · Adapter {{ preview.adapterId }}</span>
                <el-button v-if="preview.nextCursor" :loading="previewLoading" @click="loadPreview(true)">{{ tr('space.common.loadMore', '加载更多') }}</el-button>
              </div>
            </template>
            <CpEmpty v-else :text="tr('space.publishManagement.noPreview', '验证通过后生成差异，确认将写入 WMS 和运行时的内容。')" />
          </section>

          <section class="work-card approval-card">
            <header class="card-head">
              <div>
                <span class="step-kicker">03 / APPROVAL</span>
                <h3>{{ tr('space.publishManagement.approvalTitle', '外部审批凭据') }}</h3>
              </div>
              <CpTag :tone="approvalConfirmed ? 'ok' : 'warn'">{{ approvalConfirmed ? tr('space.publishManagement.confirmed', '已确认') : tr('space.publishManagement.pending', '待确认') }}</CpTag>
            </header>
            <p class="muted-copy">{{ tr('space.publishManagement.approvalHint', '系统记录审批单号，但不代替你所在组织的审批流程。请在审批完成后继续。') }}</p>
            <el-input v-model="approvalReference" maxlength="500" show-word-limit :placeholder="tr('space.publishManagement.approvalPlaceholder', '审批单、变更单或工单编号（可选）')" />
            <el-alert
              v-if="hasValidationWarnings"
              type="warning"
              :closable="false"
              show-icon
              :title="tr('space.publishManagement.warningConfirmTitle', `发布前必须逐项确认 ${preview?.validationWarningCount || 0} 个 Warning`)"
            />
            <el-checkbox
              v-if="hasValidationWarnings"
              v-model="warningsConfirmed"
              class="warning-check"
              data-test="confirm-publish-warnings"
            >
              {{ tr('space.publishManagement.warningConfirm', '我已逐项复核发布预览中的全部 Warning，并确认接受这些风险。') }}
            </el-checkbox>
            <el-checkbox v-model="approvalConfirmed" class="risk-check">
              {{ tr('space.publishManagement.riskConfirm', '我已核对阻断项、WMS 影响和当前线上版本，并确认可以发布。') }}
            </el-checkbox>
            <el-button
              v-permission="'space:model:publish'"
              type="primary"
              size="large"
              :loading="attemptLoading"
              :disabled="!canPublish"
              @click="startPublish"
            >
              {{ tr('space.publishManagement.startPublish', '启动生产发布') }}
            </el-button>
          </section>

          <section v-if="attempt" class="work-card progress-card">
            <header class="card-head">
              <div>
                <span class="step-kicker">04 / EXECUTION</span>
                <h3>{{ tr('space.publishManagement.progressTitle', '发布进度') }}</h3>
              </div>
              <CpTag :tone="statusTone(attempt.status)">{{ statusLabel(attempt.status) }}</CpTag>
            </header>
            <div class="progress-overview">
              <div class="progress-orb" :class="statusTone(attempt.status)"><span>{{ attempt.currentStep || 'Requested' }}</span></div>
              <div class="progress-copy">
                <strong>{{ attempt.summary || tr('space.publishManagement.progressing', '发布任务正在处理') }}</strong>
                <span>{{ tr('space.publishManagement.jobAttempts', '任务尝试') }} {{ attempt.jobAttemptCount || 0 }} / {{ attempt.jobMaxAttempts || 0 }}</span>
                <span v-if="attempt.nextAttemptAtUtc">{{ tr('space.publishManagement.nextRetry', '下次自动重试') }} {{ formatDate(attempt.nextAttemptAtUtc) }}</span>
              </div>
              <el-button v-if="canRetryAttempt" v-permission="'space:model:publish'" type="warning" @click="retryVisible = true">
                {{ tr('space.publishManagement.manualRetry', '人工重试') }}
              </el-button>
            </div>
            <el-alert
              v-if="attempt.lastErrorCode || attempt.openReconciliationIssueCount"
              :type="attempt.openReconciliationIssueCount ? 'warning' : 'error'"
              :closable="false"
              show-icon
              :title="attempt.lastErrorCode || tr('space.publishManagement.reconciliation', '需要人工核对')"
              :description="`${attempt.summary || ''}${attempt.openReconciliationIssueCount ? ` · ${attempt.openReconciliationIssueCount} 个未解决核对项` : ''}`"
            />
            <div v-if="attempt.batches?.length" class="batch-grid">
              <div v-for="batch in attempt.batches" :key="batch.id" class="batch-item">
                <span>#{{ batch.batchNo }} · {{ batch.status }}</span>
                <strong>{{ batch.receipts?.length || 0 }} {{ tr('space.publishManagement.receipts', '回执') }}</strong>
              </div>
            </div>
            <el-timeline v-if="attempt.auditEvents?.length" class="audit-line">
              <el-timeline-item v-for="event in attempt.auditEvents" :key="event.id" :timestamp="formatDate(event.occurredAtUtc)" placement="top">
                <strong>{{ event.eventType }} · {{ event.step }}</strong>
                <p>{{ event.summary }}</p>
              </el-timeline-item>
            </el-timeline>
          </section>
        </main>

        <aside class="work-aside">
          <section class="side-card">
            <header><h3>{{ tr('space.publishManagement.activity', '最近发布活动') }}</h3><CpTag tone="info">{{ activities.length }}</CpTag></header>
            <div v-if="activities.length" class="activity-list">
              <button v-for="item in activities" :key="item.id" type="button" class="activity-item" @click="openAttempt(item.id)">
                <span><strong>v{{ item.targetVersionNo }} · {{ item.targetVersionName }}</strong><small>{{ formatDate(item.startedAtUtc) }}</small></span>
                <CpTag :tone="statusTone(item.status)">{{ statusLabel(item.status) }}</CpTag>
              </button>
            </div>
            <CpEmpty v-else :text="tr('space.publishManagement.noActivity', '这个站点还没有发布记录。')" />
          </section>

          <section class="side-card rollback-card">
            <header><h3>{{ tr('space.publishManagement.rollback', '历史版本回退') }}</h3><span class="rollback-mark">↶</span></header>
            <p>{{ tr('space.publishManagement.rollbackHint', '回退会从历史快照创建一个新的生产版本，经过验证后再发布，不会覆盖历史记录。') }}</p>
            <el-button v-permission="'space:model:rollback'" :disabled="!historicalVersions.length || !model?.currentPublishedVersionId" @click="rollbackVisible = true">
              {{ tr('space.publishManagement.openRollback', '选择历史版本') }}
            </el-button>
            <div v-if="republish" class="republish-state" aria-live="polite">
              <CpTag :tone="statusTone(republish.status)">{{ statusLabel(republish.status) }}</CpTag>
              <span>{{ tr('space.publishManagement.newVersion', '新版本') }} v{{ republish.targetVersionNo || '—' }}</span>
            </div>
          </section>
        </aside>
      </div>
    </template>

    <el-dialog v-model="retryVisible" :title="tr('space.publishManagement.retryTitle', '人工重试发布')" width="520px">
      <el-form label-position="top">
        <el-form-item :label="tr('space.publishManagement.retryReason', '重试原因')" required>
          <el-input v-model="retryForm.reason" type="textarea" :rows="3" maxlength="1000" />
        </el-form-item>
        <el-form-item :label="tr('space.publishManagement.resolution', '已采取的处理措施（可选）')">
          <el-input v-model="retryForm.resolution" type="textarea" :rows="3" maxlength="4000" />
        </el-form-item>
      </el-form>
      <template #footer><el-button @click="retryVisible = false">{{ tr('space.common.cancel', '取消') }}</el-button><el-button type="primary" :loading="retryLoading" :disabled="!retryForm.reason.trim()" @click="retryPublish">{{ tr('space.publishManagement.confirmRetry', '确认重试') }}</el-button></template>
    </el-dialog>

    <el-dialog v-model="rollbackVisible" :title="tr('space.publishManagement.rollbackTitle', '启动历史版本回退')" width="580px">
      <el-alert type="warning" :closable="false" show-icon :title="tr('space.publishManagement.rollbackWarning', '这会创建并发布一个新版本；当前线上版本不会被直接修改。')" />
      <el-form label-position="top" class="dialog-form">
        <el-form-item :label="tr('space.publishManagement.historyVersion', '历史版本')" required>
          <el-select v-model="rollbackForm.historicalVersionId" filterable style="width:100%">
            <el-option v-for="version in historicalVersions" :key="version.id" :value="version.id!" :label="`v${version.versionNo} · ${version.name}`" />
          </el-select>
        </el-form-item>
        <el-form-item :label="tr('space.publishManagement.reason', '回退原因')" required><el-input v-model="rollbackForm.reason" type="textarea" :rows="3" maxlength="1000" /></el-form-item>
        <el-form-item :label="tr('space.publishManagement.approvalReference', '审批凭据（可选）')"><el-input v-model="rollbackForm.approvalReference" maxlength="500" /></el-form-item>
        <el-form-item :label="tr('space.publishManagement.newVersionName', '新版本名称（可选）')"><el-input v-model="rollbackForm.newVersionName" maxlength="200" /></el-form-item>
        <el-checkbox v-model="rollbackForm.confirmed">{{ tr('space.publishManagement.rollbackConfirm', '我确认以上历史版本将基于当前线上版本执行安全回退。') }}</el-checkbox>
      </el-form>
      <template #footer><el-button @click="rollbackVisible = false">{{ tr('space.common.cancel', '取消') }}</el-button><el-button type="danger" :loading="rollbackLoading" :disabled="!canRollback" @click="startRollback">{{ tr('space.publishManagement.confirmRollback', '启动回退') }}</el-button></template>
    </el-dialog>
  </CpPageShell>
</template>

<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, reactive, ref, watch, type Ref } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { AuthenticationRecoveryRequired } from '@/auth/browserAuthentication'
import { AuthenticationChangedError } from '@/auth/identity'
import SpacePublicationFreeze from './SpacePublicationFreeze.vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import CpPageShell from '@/components/templates/CpPageShell.vue'
import CpEmpty from '@/components/base/CpEmpty.vue'
import CpTag, { type Tone } from '@/components/base/CpTag.vue'
import { useTOr } from '@/i18n/tOr'
import { siteApi } from '@/api/space/site'
import { publishManagementApi, type SpacePublishAttemptSummary } from '@/api/space/publishManagement'
import type { SiteVO } from '@/types/space/scene'
import type {
  ISpaceHistoricalRepublishDto,
  ISpaceModelDto,
  ISpacePublishAttemptDto,
  ISpacePublishPreviewDto,
  ISpacePublishPreviewItemDto,
  ISpaceValidationRunDto,
  ISpaceVersionDto,
} from '../../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

const tr = useTOr()
const { t } = useI18n()
const route = useRoute()
const requestedSiteId = String(route.query.siteId ?? '')
const requestedVersionId = String(route.query.versionId ?? '')
const requestedAction = String(route.query.action ?? '')
// 深链首次填入站点和模型会重置草稿。等范围就绪再挂载，避免清掉刷新时按原编号查回的结果。
const initialScopePending = ref(!!requestedSiteId)
const sites = ref<SiteVO[]>([])
const siteId = ref('')
const candidateId = ref('')
const model = ref<ISpaceModelDto>()
const versions = ref<ISpaceVersionDto[]>([])
const activities = ref<SpacePublishAttemptSummary[]>([])
const validation = ref<ISpaceValidationRunDto>()
const preview = ref<ISpacePublishPreviewDto>()
const previewItems = ref<ISpacePublishPreviewItemDto[]>([])
const attempt = ref<ISpacePublishAttemptDto>()
const republish = ref<ISpaceHistoricalRepublishDto>()
const scopeLoading = ref(false)
const validationLoading = ref(false)
const previewLoading = ref(false)
const attemptLoading = ref(false)
const retryLoading = ref(false)
const rollbackLoading = ref(false)
const approvalReference = ref('')
const approvalConfirmed = ref(false)
const warningsConfirmed = ref(false)
const retryVisible = ref(false)
const rollbackVisible = ref(false)
const retryForm = reactive({ reason: '', resolution: '' })
const rollbackForm = reactive({ historicalVersionId: '', reason: '', approvalReference: '', newVersionName: '', confirmed: false })
const previewFilters = reactive({ objectType: '', action: '', impactCode: '', includeNoOp: false })
const objectTypes = ['Floor', 'Zone', 'Aisle', 'Rack', 'Location']
const actions = ['Create', 'UpdateMaster', 'UpdateGeometryOnly', 'Disable', 'Restore', 'NoOp']
const impactCodes = ['WmsCreate', 'WmsUpdate', 'WmsDisable', 'WmsRestore', 'WmsNoOp', 'RuntimeOnly', 'Blocking']
const siteRequests = latestRequest()
const scopeRequests = latestRequest()
const validationRequests = latestRequest()
const previewRequests = latestRequest()
const attemptRequests = latestRequest()
const republishRequests = latestRequest()
let publishKey = ''
let retryKey = ''
let rollbackKey = ''
let requestedWorkflowHandled = false

const candidates = computed(() => versions.value.filter(
  v => ['Draft', 'Ready'].includes(v.status || '') &&
    (v.purpose || 'Production') === 'Production',
))
const historicalVersions = computed(() => versions.value.filter(v => v.status === 'Superseded' && (v.purpose || 'Production') === 'Production'))
const publishedVersion = computed(() => versions.value.find(v => v.id === model.value?.currentPublishedVersionId))
const publishedVersionLabel = computed(() => publishedVersion.value ? `v${publishedVersion.value.versionNo} · ${publishedVersion.value.name}` : tr('space.publishManagement.none', '尚未发布'))
const wmsWriteCount = computed(() => {
  const impact = preview.value?.wmsImpact
  return (impact?.wmsCreateCount || 0) + (impact?.wmsUpdateCount || 0) + (impact?.wmsDisableCount || 0) + (impact?.wmsRestoreCount || 0)
})
const hasValidationWarnings = computed(() =>
  (preview.value?.validationWarningCount || 0) > 0,
)
const warningAcknowledgementReady = computed(() =>
  !hasValidationWarnings.value || Boolean(
    warningsConfirmed.value && preview.value?.warningAcknowledgementHash,
  ),
)
const canPublish = computed(() => Boolean(
  candidateId.value && validation.value?.status === 'Passed' && preview.value?.publishable &&
  preview.value?.planHash && warningAcknowledgementReady.value &&
  approvalConfirmed.value && !attemptLoading.value,
))
const canRetryAttempt = computed(() => ['FailedNoEffect', 'ManualIntervention', 'ReconciliationRequired'].includes(attempt.value?.status || ''))
const canRollback = computed(() => Boolean(rollbackForm.historicalVersionId && rollbackForm.reason.trim() && rollbackForm.confirmed && model.value?.currentPublishedVersionId))
const activeStage = computed(() => attempt.value ? 4 : approvalConfirmed.value && preview.value ? 3 : preview.value ? 2 : validation.value?.status === 'Passed' ? 1 : 0)
const validationStageText = computed(() => validation.value ? statusLabel(validation.value.status) : tr('space.publishManagement.notStarted', '未开始'))
const previewStageText = computed(() => preview.value ? `${preview.value.changeCount || 0} ${tr('space.publishManagement.items', '项变更')}` : tr('space.publishManagement.pending', '待处理'))
const approvalStageText = computed(() => approvalConfirmed.value ? tr('space.publishManagement.confirmed', '已确认') : tr('space.publishManagement.pending', '待确认'))
const attemptStageText = computed(() => attempt.value ? statusLabel(attempt.value.status) : tr('space.publishManagement.pending', '待处理'))

function newKey(prefix: string) {
  return `${prefix}-${crypto.randomUUID()}`
}

function shortHash(value?: string) {
  return value ? `${value.slice(0, 10)}…${value.slice(-6)}` : '—'
}

function formatDate(value?: Date | string) {
  if (!value) return '—'
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? String(value) : date.toLocaleString()
}

function statusLabel(status?: string) {
  const labels: Record<string, string> = {
    Queued: '排队中', Running: '执行中', Passed: '已通过', Blocked: '已阻断', Failed: '失败',
    Requested: '已请求', Preflighting: '预检中', ApplyingWms: '写入 WMS', VerifyingWms: '核对 WMS',
    ActivatingRuntime: '激活运行时', Completed: '已完成', FailedNoEffect: '失败（未生效）', WaitingRetry: '等待重试',
    ReconciliationRequired: '需要核对', ManualIntervention: '需要人工处理', SnapshotCloned: '快照已创建',
    ValidationPassed: '验证通过', ValidationBlocked: '验证阻断', PublishQueued: '发布已排队',
  }
  return labels[status || ''] || status || '—'
}

function statusTone(status?: string): Tone {
  if (['Passed', 'Completed', 'ValidationPassed'].includes(status || '')) return 'ok'
  if (['Failed', 'FailedNoEffect', 'Blocked', 'ValidationBlocked'].includes(status || '')) return 'danger'
  if (['WaitingRetry', 'ReconciliationRequired', 'ManualIntervention'].includes(status || '')) return 'warn'
  if (['Queued', 'Running', 'Requested', 'Preflighting', 'ApplyingWms', 'VerifyingWms', 'ActivatingRuntime', 'PublishQueued', 'SnapshotCloned'].includes(status || '')) return 'info'
  return 'muted'
}

function actionTone(action?: string): Tone {
  if (action === 'Create' || action === 'Restore') return 'ok'
  if (action === 'Disable') return 'danger'
  if (action === 'NoOp') return 'muted'
  return 'info'
}

function errorText(value: unknown) {
  if (typeof value !== 'string' || !value.trim()) return ''
  const raw = value.trim()
  const text = t(raw)
  // 找不到译文的业务码继续回退，普通说明文字仍可直接显示。
  return text === raw && /^[A-Z][A-Z0-9]*([_-][A-Z0-9]+)+$/.test(raw) ? '' : text
}

function errorDetail(error: unknown) {
  const { config, response } = (error ?? {}) as {
    config?: { method?: string; handleErrorLocally?: boolean; _retried?: boolean }
    response?: { status?: number; data?: Record<string, unknown> }
  }
  const data = response?.data
  const dialog = response?.status === 409 || response?.status === 422
  const title = errorText(data?.title)
  const code = data?.code ? String(data.code) : ''
  return {
    status: response?.status,
    handled: config && (!config.handleErrorLocally || config._retried ||
      (response?.status === 401 && config.method === 'get')),
    title: title || tr('space.publishManagement.requestFailed', '操作未完成'),
    detail: errorText(data?.detail) || errorText(data?.message) ||
      (dialog ? tr('space.publishManagement.tryAgain', '请刷新状态后重试。') : tr(code, '') || title || t('请求失败')),
    code,
    recovery: data?.recoveryAction ? String(data.recoveryAction) : '',
  }
}

async function showError(error: unknown) {
  // 认证恢复失败由共享层提示并跳转。写入的 401 不会重放，仍由当前页面处理。
  if (error instanceof AuthenticationRecoveryRequired || error instanceof AuthenticationChangedError) return
  const info = errorDetail(error)
  if (info.status === 409 || info.status === 422) {
    await ElMessageBox.alert(`${info.detail}${info.recovery ? `\n\n建议：${info.recovery}` : ''}`, info.code || info.title, { type: info.status === 409 ? 'warning' : 'error' })
  } else if (!info.handled) {
    ElMessage.error(info.detail)
  }
}

type IsCurrent = () => boolean
type RequestTask = (current: IsCurrent) => Promise<void>

// 同一处展示只接收最后一次请求。切换范围时同步作废回调，包括错误、等待状态和轮询。
function latestRequest() {
  let generation = 0
  let timer: number | undefined
  let loading: Ref<boolean> | undefined

  function cancel() {
    generation++
    window.clearTimeout(timer)
    timer = undefined
    if (loading) loading.value = false
    loading = undefined
  }

  function snapshot() {
    const seq = generation
    return () => seq === generation
  }

  async function run(task: RequestTask, busy?: Ref<boolean>) {
    cancel()
    const current = snapshot()
    loading = busy
    if (busy) busy.value = true
    try {
      await task(current)
    } catch (error) {
      if (current()) await showError(error)
    } finally {
      if (current() && busy) busy.value = false
    }
  }

  function poll(task: RequestTask) {
    const current = snapshot()
    timer = window.setTimeout(() => { if (current()) void run(task) }, 1800)
  }

  onBeforeUnmount(cancel)
  return { cancel, run, poll, snapshot }
}

function refreshScope() {
  const site = siteId.value
  if (!site) return
  return scopeRequests.run(async current => {
    try {
      const [nextModel, versionPage, activityPage] = await Promise.all([
        publishManagementApi.getModel(site),
        publishManagementApi.getVersions(site, undefined, 100),
        publishManagementApi.getActivities(site, undefined, 20),
      ])
      if (!current()) return
      model.value = nextModel
      versions.value = versionPage.items || []
      activities.value = activityPage.items || []
      if (!candidates.value.some(v => v.id === candidateId.value)) {
        candidateId.value = candidates.value.some(v => v.id === requestedVersionId)
          ? requestedVersionId
          : candidates.value[0]?.id || ''
      }
    } finally {
      if (current()) initialScopePending.value = false
    }
    await nextTick()
    if (
      current() && (!requestedSiteId || site === requestedSiteId) &&
      !requestedWorkflowHandled &&
      candidateId.value === requestedVersionId &&
      ['validate', 'publish'].includes(requestedAction)
    ) {
      requestedWorkflowHandled = true
      await startValidation()
    }
  }, scopeLoading)
}

function startValidation() {
  if (!candidateId.value) return
  previewRequests.cancel()
  validation.value = undefined
  preview.value = undefined
  previewItems.value = []
  approvalConfirmed.value = false
  warningsConfirmed.value = false
  publishKey = ''
  return validationRequests.run(async current => {
    const response = await publishManagementApi.createValidation(candidateId.value)
    if (!current()) return
    validation.value = response.validation
    if (validation.value?.id) await pollValidation(validation.value.id, current)
  }, validationLoading)
}

async function pollValidation(id: string, current: IsCurrent) {
  const next = await publishManagementApi.getValidation(id)
  if (!current()) return
  validation.value = next
  if (next.status === 'Passed') {
    await loadPreview(false)
  } else if (['Queued', 'Running'].includes(next.status || '')) {
    validationRequests.poll(check => pollValidation(id, check))
  }
}

function loadPreview(append: boolean) {
  if (!candidateId.value || validation.value?.status !== 'Passed') return
  return previewRequests.run(async current => {
    const next = await publishManagementApi.getPreview(candidateId.value, {
      objectType: previewFilters.objectType || undefined,
      action: previewFilters.action || undefined,
      impactCode: previewFilters.impactCode || undefined,
      includeNoOp: previewFilters.includeNoOp,
      limit: 100,
      cursor: append ? preview.value?.nextCursor : undefined,
    })
    if (!current()) return
    previewItems.value = append ? [...previewItems.value, ...(next.items || [])] : (next.items || [])
    if (append && preview.value) preview.value.nextCursor = next.nextCursor
    else preview.value = next
    publishKey = ''
    approvalConfirmed.value = false
    warningsConfirmed.value = false
  }, previewLoading)
}

function startPublish() {
  const { validationRunId, planHash, warningAcknowledgementHash } = preview.value ?? {}
  if (!canPublish.value || !validationRunId || !planHash) return
  if (!publishKey) publishKey = newKey('space-publish')
  return attemptRequests.run(async current => {
    const response = await publishManagementApi.createAttempt(candidateId.value, {
      expectedPublishedVersionId: model.value?.currentPublishedVersionId,
      validationRunId, planHash,
      approvalReference: approvalReference.value.trim() || undefined,
      warningAcknowledgementHash: hasValidationWarnings.value ? warningAcknowledgementHash : undefined,
    }, publishKey)
    if (!current()) return
    attempt.value = response.attempt
    if (attempt.value?.id) {
      ElMessage.success(tr('space.publishManagement.publishQueued', '发布已进入队列。'))
      await pollAttempt(attempt.value.id, current)
    }
  }, attemptLoading)
}

function openAttempt(id: string) {
  return attemptRequests.run(current => pollAttempt(id, current, false))
}

function isActiveAttempt(status?: string) {
  return ['Requested', 'Preflighting', 'ApplyingWms', 'VerifyingWms', 'ActivatingRuntime', 'WaitingRetry'].includes(status || '')
}

async function pollAttempt(id: string, current: IsCurrent, refreshOnFinish = true) {
  const next = await publishManagementApi.getAttempt(id)
  if (!current()) return
  attempt.value = next
  if (isActiveAttempt(next.status)) {
    attemptRequests.poll(check => pollAttempt(id, check))
  } else if (refreshOnFinish) {
    await refreshScope()
  }
}

function retryPublish() {
  const id = attempt.value?.id
  if (!id || !retryForm.reason.trim()) return
  if (!retryKey) retryKey = newKey('space-publish-retry')
  const key = retryKey
  const { reason, resolution } = retryForm
  return attemptRequests.run(async current => {
    const response = await publishManagementApi.retryAttempt(id, {
      reason: reason.trim(), resolution: resolution.trim() || undefined,
    }, key)
    // 打开其他活动只改变详情的归属，已受理的重试仍须结清原编号和未改动的表单。
    if (retryKey === key) {
      retryKey = ''
      if (retryForm.reason === reason && retryForm.resolution === resolution) {
        retryForm.reason = ''
        retryForm.resolution = ''
      }
    }
    if (!current()) return
    attempt.value = response.attempt
    retryVisible.value = false
    ElMessage.success(tr('space.publishManagement.retryQueued', '重试已进入队列。'))
    if (attempt.value?.id) await pollAttempt(attempt.value.id, current)
  }, retryLoading)
}

function startRollback() {
  const expectedPublishedVersionId = model.value?.currentPublishedVersionId
  if (!canRollback.value || !expectedPublishedVersionId) return
  const sameAttempt = attemptRequests.snapshot()
  if (!rollbackKey) rollbackKey = newKey('space-republish')
  return republishRequests.run(async current => {
    const response = await publishManagementApi.startRepublish(rollbackForm.historicalVersionId, {
      expectedPublishedVersionId,
      reason: rollbackForm.reason.trim(),
      approvalReference: rollbackForm.approvalReference.trim() || undefined,
      newVersionName: rollbackForm.newVersionName.trim() || undefined,
    }, rollbackKey)
    if (!current()) return
    republish.value = response.republish
    rollbackVisible.value = false
    ElMessage.success(tr('space.publishManagement.rollbackQueued', '安全回退已进入队列。'))
    if (republish.value?.id) await pollRepublish(republish.value.id, current, sameAttempt)
  }, rollbackLoading)
}

async function pollRepublish(id: string, current: IsCurrent, sameAttempt: IsCurrent) {
  const next = await publishManagementApi.getRepublish(id)
  if (!current()) return
  republish.value = next
  if (next.publishAttemptId) {
    if (sameAttempt()) await openAttempt(next.publishAttemptId)
    if (current()) await refreshScope()
    return
  }
  if (next.status !== 'ValidationBlocked' && !['Failed', 'Cancelled', 'DeadLetter'].includes(next.jobStatus || '')) {
    republishRequests.poll(check => pollRepublish(id, check, sameAttempt))
  }
}

function resetCandidate() {
  validationRequests.cancel()
  previewRequests.cancel()
  attemptRequests.cancel()
  retryVisible.value = false
  retryForm.reason = ''; retryForm.resolution = ''; retryKey = ''
  validation.value = undefined; preview.value = undefined; previewItems.value = []; attempt.value = undefined
  approvalReference.value = ''; approvalConfirmed.value = false; warningsConfirmed.value = false; publishKey = ''
}

onBeforeUnmount(() => { retryKey = '' })
watch(candidateId, resetCandidate, { flush: 'sync' })
watch(siteId, () => {
  siteRequests.cancel()
  scopeRequests.cancel()
  republishRequests.cancel()
  if (candidateId.value) candidateId.value = ''
  else resetCandidate()
  model.value = undefined; versions.value = []; activities.value = []; republish.value = undefined
  rollbackVisible.value = false
  rollbackKey = ''
  Object.assign(rollbackForm, { historicalVersionId: '', reason: '', approvalReference: '', newVersionName: '', confirmed: false })
  if (siteId.value) void refreshScope()
  else initialScopePending.value = false
}, { flush: 'sync' })

void siteRequests.run(async current => {
  try {
    const response = await siteApi.list()
    if (!current()) return
    sites.value = response.data || []
    if (requestedSiteId && sites.value.some(site => site.id === requestedSiteId)) siteId.value = requestedSiteId
  } finally {
    if (current()) initialScopePending.value = false
  }
})
</script>

<style scoped>
.legacy-link { color:var(--cp-brand-deep); font-weight:700; text-decoration:none; padding:9px 12px; border-radius:8px; }
.legacy-link:hover { background:var(--cp-brand-bg); }
.hero-panel { position:relative; overflow:hidden; display:grid; grid-template-columns:minmax(260px,1.15fr) minmax(320px,.85fr); gap:24px; padding:28px; border:1px solid var(--cp-line); border-radius:18px; color:#fff; background:linear-gradient(128deg,#11263c 0%,#174d65 60%,#1b6a73 100%); box-shadow:0 16px 40px rgba(17,38,60,.16); }
.hero-panel::after { content:""; position:absolute; right:-80px; top:-110px; width:300px; height:300px; border:1px solid rgba(255,255,255,.16); border-radius:50%; box-shadow:0 0 0 45px rgba(255,255,255,.04),0 0 0 90px rgba(255,255,255,.025); }
.hero-panel h2 { margin:5px 0 8px; font-size:26px; line-height:1.25; }
.hero-panel p { margin:0; max-width:620px; color:rgba(255,255,255,.76); line-height:1.7; }
.eyebrow,.step-kicker { color:#67d9c8; font-size:11px; font-weight:900; letter-spacing:.14em; }
.scope-controls { display:grid; grid-template-columns:1fr 1fr; gap:12px; align-self:center; position:relative; z-index:1; }
.scope-controls label { display:grid; gap:7px; color:rgba(255,255,255,.75); font-size:12px; font-weight:800; }
.scope-controls :deep(.el-select__wrapper) { min-height:44px; }
.environment-strip { grid-column:1/-1; display:flex; gap:34px; padding-top:17px; border-top:1px solid rgba(255,255,255,.15); position:relative; z-index:1; }
.environment-strip div { display:grid; gap:3px; }
.environment-strip span { color:rgba(255,255,255,.6); font-size:11px; }
.environment-strip strong { font-size:13px; }
.stage-panel,.work-card,.side-card { background:var(--cp-surface); border:1px solid var(--cp-line); border-radius:14px; }
.stage-panel { padding:22px 18px 16px; }
.work-grid { display:grid; grid-template-columns:minmax(0,1fr) 330px; gap:16px; align-items:start; }
.work-main,.work-aside { display:flex; flex-direction:column; gap:16px; min-width:0; }
.work-card,.side-card { padding:20px; box-shadow:0 8px 24px rgba(24,44,68,.05); }
.card-head,.side-card header { display:flex; align-items:center; justify-content:space-between; gap:16px; margin-bottom:16px; }
.card-head h3,.side-card h3 { margin:3px 0 0; color:var(--cp-ink); font-size:17px; }
.metric-row,.preview-summary { display:grid; grid-template-columns:repeat(4,1fr); gap:10px; }
.metric,.preview-summary>div { display:grid; gap:5px; padding:14px; border-radius:10px; background:var(--cp-line-soft); }
.metric span,.preview-summary span { color:var(--cp-muted); font-size:11px; font-weight:700; }
.metric strong,.preview-summary strong { color:var(--cp-ink); font-size:22px; }
.danger-num,.preview-summary .blocked strong,.blocking-text { color:var(--cp-danger)!important; }
.validation-body { display:grid; gap:14px; }
.filter-bar { display:grid; grid-template-columns:repeat(3,minmax(130px,1fr)) auto auto; align-items:center; gap:8px; margin:14px 0 10px; }
.change-cell { display:flex; align-items:center; gap:9px; }
.mono,.hash { font-family:ui-monospace,SFMono-Regular,Consolas,monospace; font-size:12px; }
.preview-foot { display:flex; justify-content:space-between; align-items:center; gap:12px; margin-top:12px; color:var(--cp-muted); }
.muted-copy,.rollback-card p { color:var(--cp-muted); line-height:1.7; font-size:13px; }
.risk-check { display:flex; margin:14px 0 18px; white-space:normal; height:auto; }
.progress-overview { display:flex; align-items:center; gap:16px; margin-bottom:16px; }
.progress-orb { display:grid; place-items:center; width:86px; height:86px; flex:0 0 auto; border-radius:50%; background:var(--cp-info-bg); color:var(--cp-info); border:6px solid color-mix(in srgb,currentColor 20%,transparent); text-align:center; font-size:11px; font-weight:900; }
.progress-orb.ok { color:var(--cp-ok); background:var(--cp-ok-bg); }.progress-orb.warn { color:var(--cp-warn); background:var(--cp-warn-bg); }.progress-orb.danger { color:var(--cp-danger); background:var(--cp-danger-bg); }
.progress-copy { display:grid; gap:5px; flex:1; }.progress-copy span { color:var(--cp-muted); font-size:12px; }
.batch-grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(180px,1fr)); gap:8px; margin:14px 0; }
.batch-item { display:flex; justify-content:space-between; padding:10px; background:var(--cp-line-soft); border-radius:8px; font-size:12px; }
.audit-line { margin-top:20px; }.audit-line p { margin:4px 0 0; color:var(--cp-muted); }
.activity-list { display:grid; gap:7px; }
.activity-item { width:100%; min-height:58px; display:flex; align-items:center; justify-content:space-between; gap:8px; padding:10px; border:1px solid transparent; border-radius:9px; background:var(--cp-line-soft); color:var(--cp-ink); text-align:left; cursor:pointer; }
.activity-item:hover { border-color:var(--cp-brand); background:var(--cp-brand-bg); }.activity-item>span { display:grid; gap:4px; min-width:0; }.activity-item strong { white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }.activity-item small { color:var(--cp-muted); }
.rollback-card { background:linear-gradient(160deg,var(--cp-surface),var(--cp-warn-bg)); }.rollback-mark { color:var(--cp-warn); font-size:28px; font-weight:800; }
.republish-state { display:flex; align-items:center; gap:8px; margin-top:12px; color:var(--cp-muted); font-size:12px; }.dialog-form { margin-top:16px; }
@media (max-width:1100px) { .work-grid { grid-template-columns:1fr; }.work-aside { display:grid; grid-template-columns:1fr 1fr; }.hero-panel { grid-template-columns:1fr; } }
@media (max-width:760px) { .hero-panel { padding:20px; }.scope-controls,.metric-row,.preview-summary,.work-aside { grid-template-columns:1fr 1fr; }.filter-bar { grid-template-columns:1fr 1fr; }.environment-strip { flex-wrap:wrap; gap:18px; }.stage-panel { padding:18px 6px 12px; }.stage-panel :deep(.el-step__title) { font-size:11px; line-height:1.3; }.stage-panel :deep(.el-step__description) { display:none; }.progress-overview { align-items:flex-start; flex-wrap:wrap; }.card-head { align-items:flex-start; }.preview-foot { align-items:flex-start; flex-direction:column; } }
@media (max-width:520px) { .scope-controls,.metric-row,.preview-summary,.work-aside,.filter-bar { grid-template-columns:1fr; }.hero-panel h2 { font-size:22px; } }
</style>
