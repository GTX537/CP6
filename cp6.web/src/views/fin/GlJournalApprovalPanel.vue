<template>
  <section class="gl-approval" :aria-label="t('凭证审批')">
    <el-table v-if="status" :data="[status]" size="small">
      <el-table-column :label="t('审批状态')">
        <template #default="{ row }">{{ t(labels[row.approvalState] ?? row.approvalState) }}</template>
      </el-table-column>
      <el-table-column :label="t('业务状态')">
        <template #default="{ row }">{{ t(labels[row.businessState] ?? row.businessState) }}</template>
      </el-table-column>
      <el-table-column :label="t('应用回执')">
        <template #default="{ row }">{{ row.application ? t(labels[row.application] ?? row.application) : '—' }}</template>
      </el-table-column>
    </el-table>
    <el-alert v-if="notice" :title="t(labels[notice] ?? notice)" type="warning" :closable="false" />
    <div class="gl-approval-actions">
      <el-button :disabled="busy" @click="load">{{ t('刷新审批状态') }}</el-button>
      <template v-if="pending">
        <el-button :disabled="busy" @click="recover(pending)">{{ t('查询原结果') }}</el-button>
        <el-button :disabled="busy || pending.target.revision !== target.revision" @click="send(pending)">{{ t('按原键重试') }}</el-button>
      </template>
      <template v-if="(!pending || pending.knownRollback) && (status?.canSubmit || status?.canWithdraw || status?.canApply)">
        <el-input :model-value="reason" maxlength="500" :aria-label="t('审批说明')" :placeholder="t('审批说明')" @input="editReason" />
        <el-button v-if="status?.canSubmit" type="primary" :disabled="busy || !reason.trim() || dirty" @click="start('submit')">
          {{ t('提交审批') }}
        </el-button>
        <el-button v-if="status?.canWithdraw" :disabled="busy || !reason.trim() || dirty" @click="start('withdraw')">
          {{ t('撤回送审') }}
        </el-button>
      </template>
      <el-button v-if="(!pending || pending.knownRollback) && status?.canApply && status.application !== 'APPLIED'"
        :disabled="busy || dirty || !reason.trim()"
        @click="start('apply-decision')">{{ t('应用审批决定') }}</el-button>
    </div>
  </section>
</template>

<script setup lang="ts">
import { onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import http from '@/api/http'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { glUuid } from './glJournalDraft'
import { clearApproval, markApprovalRollback, matchesApprovalResult, matchesApprovalStatus, pendingApproval,
  rememberApproval, type GlApprovalIntent, type GlApprovalStatus, type GlApprovalTarget } from './glJournalApproval'

const { t } = useI18n()
const props = defineProps<{ ledger: string; target: GlApprovalTarget; dirty: boolean }>()
const status = ref<GlApprovalStatus>()
const pending = ref<GlApprovalIntent | null>(null)
const reason = ref('')
const busy = ref(false)
const notice = ref('')
const root = '/fin/gl/v1'
const labels: Record<string, string> = {
  NOT_SUBMITTED: '待送审', DISPATCH_PENDING: '待投递', AWAITING_DECISION: '待审批', PENDING_REVIEW: '待复核',
  APPROVED: '审批通过', REJECTED: '已驳回', WITHDRAWN: '已撤回', STALE: '已失效', DRAFT: '草稿',
  WITHDRAW_PENDING: '撤回待投递', GL_APPROVAL_WITHDRAW_CONFLICT: '凭证已应用或已撤回', GL_APPROVAL_WITHDRAW_DENIED: '仅送审人可撤回',
  APPLIED: '已应用', BLOCKED: '应用受阻', CONFLICT: '决定冲突', GL_DRAFT_UNBALANCED: '借贷金额不平衡',
  GL_DRAFT_INCOMPLETE: '请补齐有效科目、金额和汇率', GL_DRAFT_STALE: '凭证修订已变化，请重新打开',
  GL_APPROVAL_ALREADY_SUBMITTED: '该修订已送审', GL_APPROVAL_POLICY_UNAVAILABLE: '当前账套暂无有效审批政策',
  GL_APPROVAL_BINDING_UNAVAILABLE: '当前账套暂无有效 OA 绑定', GL_ACTION_DENIED: '当前没有此操作权限',
  GL_APPROVAL_POLICY_STALE: '原审批政策已变更，应用受阻',
  GL_QUERY_UNAVAILABLE: '审批状态暂不可用', GL_OUTCOME_UNKNOWN: '结果待确认，请查询原结果或按原键重试',
  TECHNICAL_RETRY: '本次已回滚，可以按原键重试',
}
let generation = 0

function request() {
  return { generation: ++generation, stamp: identityStamp(), ledger: props.ledger, target: { ...props.target } }
}

function current(req: ReturnType<typeof request>) {
  const ledger = glUuid(req.ledger)
  const journal = glUuid(req.target.journalId)
  const event = glUuid(req.target.eventId)
  return !!ledger && !!journal && !!event && req.generation === generation && req.stamp === identityStamp()
    && ledger === glUuid(props.ledger) && journal === glUuid(props.target.journalId)
    && event === glUuid(props.target.eventId) && req.target.revision === props.target.revision
}

function options(ledger: string) { return { headers: { 'X-Finance-Ledger': ledger } } }
function readPending() { pending.value = pendingApproval(props.ledger, props.target) }

async function load() {
  const req = request()
  try {
    const value: unknown = await http.get(`${root}/journals/${req.target.journalId}/approval`, {
      ...options(req.ledger), params: { revision: req.target.revision },
    })
    if (current(req) && matchesApprovalStatus(req.target, value)) status.value = value
  } catch {
    if (current(req)) { status.value = undefined; notice.value = 'GL_QUERY_UNAVAILABLE' }
  }
}

function start(action: GlApprovalIntent['action']) {
  if (!status.value || props.dirty || busy.value || !reason.value.trim()) return
  const previous = pending.value
  if (previous && !previous.knownRollback) return
  const command: GlApprovalIntent['command'] = {
    commandId: crypto.randomUUID(), expectedRevision: props.target.revision, reason: reason.value.trim(),
  }
  if (action !== 'apply-decision') {
    if (!(action === 'submit' ? status.value.canSubmit : status.value.canWithdraw)) return
    if (action === 'withdraw') {
      const submission = glUuid(status.value.submissionId)
      if (!submission) return
      command.submissionId = submission
    }
  } else {
    const submission = glUuid(status.value.submissionId)
    const decision = glUuid(status.value.decisionId)
    if (!status.value.canApply || !submission || !decision) return
    command.submissionId = submission
    command.decisionId = decision
    command.expectedRowVersion = status.value.rowVersion
  }
  if (previous?.action === action && previous.command.reason === command.reason) { void send(previous); return }
  const record: GlApprovalIntent = { stamp: identityStamp(), ledger: props.ledger, target: { ...props.target }, action,
    command, knownRollback: false }
  rememberApproval(record)
  readPending()
  void send(record)
}

function editReason(value: string) {
  if (pending.value?.knownRollback && value.trim() !== pending.value.command.reason) {
    clearApproval(pending.value)
    readPending()
  }
  reason.value = value
}

async function send(record: GlApprovalIntent) { await perform(record, true) }
async function recover(record: GlApprovalIntent) { await perform(record, false) }

async function perform(record: GlApprovalIntent, write: boolean) {
  if (busy.value || record.stamp !== identityStamp() || glUuid(record.ledger) !== glUuid(props.ledger)
    || glUuid(record.target.journalId) !== glUuid(props.target.journalId) || glUuid(record.target.eventId) !== glUuid(props.target.eventId)
    || write && record.target.revision !== props.target.revision) return
  if (write && record.knownRollback) {
    const saved = pendingApproval(record.ledger, record.target)
    if (!saved?.knownRollback || saved.command.commandId !== record.command.commandId) return
    record = { ...saved, knownRollback: false }
    rememberApproval(record)
    readPending()
  }
  const req = request()
  busy.value = true
  try {
    const value: unknown = write
      ? await http.post(`${root}/journals/${record.target.journalId}/${record.action}`,
        record.command, options(record.ledger))
      : await http.get(`${root}/commands/${record.command.commandId}`, options(record.ledger))
    if (!current(req)) return
    if (!matchesApprovalResult(record, value)) { notice.value = 'GL_OUTCOME_UNKNOWN'; return }
    clearApproval(record)
    readPending()
    reason.value = ''
    notice.value = ''
  } catch (error) {
    if (!current(req)) return
    const code = (error as { response?: { data?: { message?: string } } }).response?.data?.message
    if (write && code === 'TECHNICAL_RETRY') markApprovalRollback(record)
    else if (write && definitiveRejection(error)) clearApproval(record)
    readPending()
    notice.value = write && (code === 'TECHNICAL_RETRY' || definitiveRejection(error)) ? code ?? 'GL_QUERY_UNAVAILABLE' : 'GL_OUTCOME_UNKNOWN'
  } finally {
    if (current(req)) busy.value = false
  }
  if (current(req)) await load()
}

function reset() {
  generation++
  status.value = undefined
  notice.value = ''
  reason.value = ''
  busy.value = false
  readPending()
  void initialize()
}

async function initialize() {
  const record = pending.value
  if (record && !record.knownRollback) await recover(record)
  else await load()
}

watch(() => [props.ledger, props.target.journalId, props.target.revision], reset)
onMounted(() => { window.addEventListener(AUTH_EVENT, reset); reset() })
onUnmounted(() => { generation++; window.removeEventListener(AUTH_EVENT, reset) })
</script>

<style scoped>
.gl-approval { margin-top: 16px; }
.gl-approval-actions { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 8px; }
.gl-approval-actions :deep(.el-input) { max-width: 280px; }
</style>
