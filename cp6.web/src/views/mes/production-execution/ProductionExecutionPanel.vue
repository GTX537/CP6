<template>
  <section v-if="context || pending || message" class="execution" aria-label="工序执行">
    <header>
      <strong>{{ t('工序执行') }}</strong>
      <button type="button" :disabled="busy || !allowed" @click="load()">{{ t('刷新工序') }}</button>
    </header>
    <p v-if="message" role="status">{{ t(message) }}</p>
    <p v-if="confirmed && context" data-exec-original>
      {{ t('原命令结果') }} · {{ t(states[confirmed.state]!) }} · {{ t('版本') }} {{ confirmed.revision }}
      · {{ t('已报良品') }} {{ confirmed.good }} · {{ t('缺陷') }} {{ confirmed.defect }}
    </p>
    <p v-if="context?.suspended" data-exec-suspended role="status">{{ t('工单当前已暂停，恢复前不能开工、报工或结束工序。') }}</p>
    <div v-if="pending && can(pending.command.intent)" class="recovery">
      <span>{{ t('原命令') }} {{ pending.command.operationId }}</span>
      <template v-if="canResubmit(pending)">
        <button data-exec-retry :disabled="busy" @click="send(pending.command, false)">{{ t('按原正文重试') }}</button>
        <button data-exec-discard :disabled="busy" @click="discard">{{ t('放弃请求并重读工序') }}</button>
      </template>
      <button data-exec-recover :disabled="busy" @click="send(pending.command, true)">{{ t(canResubmit(pending) ? '核对原键' : '查回原结果') }}</button>
    </div>
    <article v-for="row in context?.operations" :key="row.occurrenceId">
      <div><b>{{ row.processCode }} · {{ row.name }}</b>
        <small>{{ t(states[row.state]!) }} · {{ t('版本') }} {{ row.revision }}</small>
      </div>
      <div>{{ t('已报良品') }} {{ row.good }}　{{ t('缺陷') }} {{ row.defect }}</div>
      <div v-if="row.intent && !context?.suspended && !pending && can(row.intent)" class="observation">
        <span>{{ row.intent.occurredAt }}</span>
        <span v-if="row.intent.action === 'REPORT'">
          {{ t(row.intent.mode === 'CUMULATIVE' ? '现场累计' : '本次增量') }}
          {{ t('良品') }} {{ row.intent.good }}　{{ t('缺陷') }} {{ row.intent.defect }}
        </span>
        <button data-exec-action class="primary" :disabled="busy" @click="submit(row.intent)">
          {{ t(actions[row.intent.action]!) }}
        </button>
      </div>
      <small v-else-if="row.state !== 'ENDED' && !context?.suspended && !pending">{{ t('暂无可确认的现场依据') }}</small>
    </article>
    <p v-if="context">{{ t('完成工序只记录执行事实，入库另行办理。') }}</p>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { canResubmit, clearExecution, readExecution, stageExecution, type ExecutionDraft } from '@/auth/productionExecutionRecovery'
import { executionApi, matchesExecution, currentContext, reflectsReceipt, type ExecutionCommand, type ExecutionContext,
  type ExecutionIntent, type ExecutionReceipt } from '@/api/mes/productionExecution'

const props = defineProps<{ no: string }>()
const emit = defineEmits<{ managed: [value: boolean] }>()
const { t } = useI18n()
const permission = usePermissionStore()
const states: Record<string, string> = { READY: '待开工', RUNNING: '执行中', ENDED: '已结束' }
const actions: Record<string, string> = { START: '确认现场开工', REPORT: '确认报工', COMPLETE: '确认工序结束' }
const reasons: Record<string, string> = {
  WORK_ORDER_EXECUTION_SUSPENDED: '工单已暂停，请待恢复后重试。',
  TECHNICAL_RETRY: '本次已回滚，可按原正文重试。',
  EXEC_INVALID: '执行请求不完整，请重新读取工序。',
  INVALID_QUANTITY: '数量格式不正确，请核对现场原件。',
  PHYSICAL_OVERLAP: '物理范围与已报份额重叠，请核对现场分段。',
  MEASUREMENT_BUDGET_EXCEEDED: '超出计量额度，请核对工序许可和数量。',
  EXEC_PREDECESSOR_REQUIRED: '前置工序尚未结束，请核对工艺顺序。',
  EXEC_SHORT_DISPOSITION_REQUIRED: '剩余数量尚未处置，暂不能结束工序。',
  REPORT_CLASS_CHANGED: '原报工分类已变化，请走更正流程。',
  REPORT_DECREASE_REQUIRES_CORRECTION: '累计量减少，请走更正流程。',
  EXEC_DUPLICATE_OBSERVATION: '原份额已经登记，请刷新核对。',
  EXEC_METER_UNPROVEN: '计量限制缺失、重复或不匹配，请核对许可后重试。',
  EXEC_UNIT_ALREADY_STARTED: '该物理域已登记首次投入，请核对原开工记录。',
  EXEC_RELEASE_CHANGED: '下达依据已变化，请重新读取工序。',
  EXEC_WORK_CHANGED: '工单或工序内容已变化，请重新读取。',
  EXEC_ENGINEERING_UNPROVEN: '工程依据尚未核实，请核对制造快照后重试。',
  EXEC_RESOURCE_UNPROVEN: '设备运行依据不足，请核对运行和停机记录。',
  EXEC_MATERIAL_UNPROVEN: '材料责任未核实，请核对工序用料。',
  EXEC_EVIDENCE_CHANGED: '现场依据已更新，请重新读取。',
  EXEC_STATE_CHANGED: '执行状态已变化，请刷新工序。',
  EXEC_BINDING_CHANGED: '执行代次或计量域不符，请核对绑定。',
  EXEC_MANIFEST_MISMATCH: '报数与现场分段不符，请核对现场原件。',
  ACTUAL_EVIDENCE_UNPROVEN: '缺少已确认的现场依据，请核实后重试。',
  ORIGINAL_OPERATION_INPUT_CONFLICT: '原命令已绑定其他正文，请查回原结果并核对。',
}
const allowed = computed(() => permission.loaded && permission.has('mes-production-result:query') &&
  permission.has('mes-work-order:query'))
function can(i: ExecutionIntent) {
  return allowed.value && permission.has('mes-work-order:start') && permission.has('mes-production-result:' + i.action.toLowerCase())
}
const context = ref<ExecutionContext>()
const pending = ref<ExecutionDraft | null>(null)
const busy = ref(false)
const message = ref('')
let serial = 0
const storageError = '原请求无法安全保存或读取，请核实后再操作。'
const unknown = '执行结果尚未确认，请按原键查询。'
const confirmed = ref<ExecutionReceipt>()
function pendingMessage(draft: ExecutionDraft) {
  if (draft.state === 'CONFLICT') return reasons.ORIGINAL_OPERATION_INPUT_CONFLICT!
  if (draft.state === 'ROLLBACK') return reasons.TECHNICAL_RETRY!
  if (draft.state === 'REJECTED' && draft.reason && Object.hasOwn(reasons, draft.reason)) return reasons[draft.reason]!
  return unknown
}
function outcome(status: number | undefined, code: string): ExecutionDraft['state'] {
  if (code === 'TECHNICAL_RETRY') return status === 503 ? 'ROLLBACK' : 'UNKNOWN'
  if (code === 'ORIGINAL_OPERATION_INPUT_CONFLICT') return status === 409 ? 'CONFLICT' : 'UNKNOWN'
  const expected = code === 'EXEC_INVALID' || code === 'INVALID_QUANTITY' ? 400 : 409
  return status === expected && Object.hasOwn(reasons, code) ? 'REJECTED' : 'UNKNOWN'
}
function capture() {
  const n = ++serial, stamp = identityStamp(), no = props.no
  return () => n === serial && no === props.no && stamp === identityStamp() && allowed.value && authenticationCanRead()
}
async function load(note = '') {
  const current = capture()
  busy.value = false
  context.value = undefined
  pending.value = null
  message.value = note
  if (!current() || !props.no) { emit('managed', false); return }
  try { pending.value = readExecution(props.no) }
  catch { message.value = storageError; emit('managed', true); return }
  if (pending.value) {
    if (!can(pending.value.command.intent)) {
      message.value = '当前无权读取此工序结果。'
      emit('managed', true)
      return
    }
    message.value = pendingMessage(pending.value)
    emit('managed', true)
    return
  }
  busy.value = true
  try {
    const view = await executionApi.context(props.no)
    if (!current()) return
    emit('managed', true)
    if (!currentContext(props.no, view)) { message.value = '工序回执不完整，请重新读取。'; return }
    if (confirmed.value && !reflectsReceipt(view, confirmed.value)) {
      message.value = '工序执行已确认，当前读取未反映该结果，请刷新工序。'
      return
    }
    context.value = view
  } catch (error) {
    if (!current()) return
    const response = (error as { response?: { status?: number; data?: { message?: string } } })?.response
    if (response?.status === 404 && !note) { emit('managed', false); return }
    emit('managed', true)
    message.value = note || reasons[response?.data?.message ?? ''] || '暂时无法核对工序执行依据。'
  } finally { if (current()) busy.value = false }
}
function submit(intent: ExecutionIntent) {
  if (busy.value || pending.value || !can(intent) || context.value?.suspended ||
    !context.value?.operations.some(row => row.intent === intent)) return
  void send({ operationId: crypto.randomUUID(), intent }, false)
}
async function send(command: ExecutionCommand, recover: boolean) {
  if (busy.value || !can(command.intent) || command.intent.workOrderNo !== props.no || !authenticationCanRead()) return
  const current = capture()
  busy.value = true
  if (!recover) {
    try { pending.value = stageExecution(command, 'UNKNOWN') }
    catch { busy.value = false; message.value = storageError; context.value = undefined; return }
  }
  try {
    const r = recover ? await executionApi.original(command.intent.rootId, command.operationId) : await executionApi.record(command)
    if (!current() || !can(command.intent) || pending.value?.command.operationId !== command.operationId) return
    if (!matchesExecution(command, r)) { message.value = unknown; return }
    confirmed.value = r
    clearExecution(command, true)
    await load('工序执行已确认。')
  } catch (error) {
    if (!current() || !can(command.intent) || pending.value?.command.operationId !== command.operationId) return
    const response = (error as { response?: { status?: number; data?: { code?: number; message?: string } } })?.response
    const code = response?.data?.message
    // 查回失败不能改变原决定。仅写请求的已知状态码和原因组合能解除未决保护。
    if (recover) { message.value = pendingMessage(pending.value); return }
    if (!response || response.status !== response.data?.code || typeof code !== 'string') { message.value = unknown; return }
    const state = outcome(response.status, code)
    if (state === 'UNKNOWN') { message.value = unknown; return }
    try { pending.value = stageExecution(command, state, code) }
    catch { message.value = storageError; return }
    message.value = reasons[code]!
  } finally { if (current()) busy.value = false }
}
function discard() {
  if (!pending.value || busy.value || !canResubmit(pending.value)) return
  try { clearExecution(pending.value.command, false) } catch { message.value = storageError; return }
  void load()
}
function reset() { confirmed.value = undefined; void load() }
watch(() => [props.no, allowed.value, ...['start', 'report', 'complete'].map(a => permission.has('mes-production-result:' + a)),
  permission.has('mes-work-order:start')], reset, { flush: 'sync' })
onMounted(() => { window.addEventListener(AUTH_EVENT, reset); reset() })
onBeforeUnmount(() => { serial++; window.removeEventListener(AUTH_EVENT, reset) })
</script>

<style scoped>
.execution { margin-top: 12px; padding: 18px; border: 1px solid var(--el-border-color); border-radius: 6px; background: var(--el-bg-color); }
header, article, .observation, .recovery { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 12px; }
article { border-top: 1px solid var(--el-border-color-lighter); padding: 16px 0; margin-top: 12px; }
small { display: block; margin-top: 4px; color: var(--el-text-color-secondary); }
button { color: var(--el-color-primary); border: 1px solid currentColor; border-radius: 4px; background: transparent; padding: 7px 12px; cursor: pointer; }
button.primary { background: var(--el-color-primary); color: white; }
button:disabled { opacity: .55; cursor: wait; }
p { margin-bottom: 0; font-size: 14px; }
.recovery { margin-top: 14px; overflow-wrap: anywhere; }
</style>
