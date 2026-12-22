<template>
  <section aria-label="真实工单候选" class="snapshot">
    <h3>工单快照与排程候选</h3>
    <p>候选仅供核对，不改变正式计划、机器或队列，不授予开工权。</p>
    <p v-if="message" role="alert">{{ message }}</p>
    <template v-if="pending">
      <p>提交结果待核对。原命令 {{ pending.input.commandId }}</p>
      <button :disabled="busy || !can('preview.read')" @click="recover">查询原候选</button>
    </template>
    <template v-else>
      <label>工单标识<input v-model="selection" aria-label="真实工单标识" placeholder="同一工厂的工单 UUID，以逗号分隔" :disabled="writing" @input="clearCapture" /></label>
      <button :disabled="busy || !validSelection || !can('query')" @click="load">读取工单快照</button>
      <p v-if="selection.trim() && !validSelection" role="alert">请输入不重复的工单 UUID，最多 100 单。</p>
      <template v-if="capture">
        <p>工厂 {{ capture.siteRef.id }} · 捕获 {{ capture.captureId }} · 有效至 {{ capture.expiresAt }}</p>
        <p>实际时间取自已提交的报工记录。缺少工厂时区的计划保留现场时间。不同单位的产量分别显示。</p>
        <fieldset :disabled="writing" @input="invalidate">
          <legend>工单与工序</legend>
          <article v-for="r in capture.roots" :key="r.rootId">
            <h4>{{ r.workOrderNo }} · {{ r.quantity }} {{ r.unit }}</h4>
            <p>快照 {{ r.snapshotRef.id }} · 版本 {{ r.snapshotRef.version }}</p>
            <label>优先级<select v-model="priority[r.rootId]" @change="invalidate">
              <option value="NORMAL">普通</option><option value="URGENT">紧急</option><option value="EXPEDITE">特急</option>
            </select></label>
            <div v-for="op in r.operations" :key="op.occurrenceId" class="operation">
              <strong>{{ op.routeSortOrder }} · {{ op.processCode }} {{ op.name }}</strong> · {{ op.occurrenceId }}
              <p>计划{{ op.plannedInterval ? range(op.plannedInterval) : axis(op.plannedStartLocal, op.plannedEndLocal, '未排') }} · 实际{{ actual(op) }}
                · 良品 {{ op.goodQty ?? '未知' }} {{ r.unit }} · 不良 {{ op.defectQty ?? '未知' }} {{ r.unit }}</p>
              <p>资源需求 {{ op.resources.map(x => x.id).join('、') || '未指定' }} · 前序 {{ op.dependsOn.join('、') || '无' }}</p>
              <p v-for="w in op.resourceWindows" :key="w.resource.kind + '/' + w.resource.id">
                {{ w.resource.kind }} · {{ w.resource.id }} · 版本 {{ w.resource.version }} · 启用时段
                {{ w.active == null ? '未知' : w.active.map(t => t.start + ' 至 ' + (t.end ?? '未设结束')).join('、') || '无' }}
              </p>
              <template v-if="op.executionState === 'UNKNOWN'">
                <label>建议开始<input v-model="times[key(r, op)]!.start" placeholder="含时区，选填" /></label>
                <label>建议结束<input v-model="times[key(r, op)]!.end" placeholder="含时区，选填" /></label>
              </template>
              <span v-else>执行状态已锁定</span>
            </div>
          </article>
          <p>按优先级、交期、路线和标识排列。可填建议窗口和估算分钟数，未填时不推定工时或可用产能。</p>
          <label>窗口开始<input v-model="start" placeholder="含时区，选填" /></label>
          <label>窗口结束<input v-model="end" placeholder="含时区，选填" /></label>
          <label>估算分钟数<input v-model.number="minutes" type="number" min="1" max="10080" /></label>
          <label>理由<input v-model.trim="reason" aria-label="候选理由" maxlength="500" /></label>
          <button :disabled="busy || !reason || !canFreeze" @click="freeze">冻结排程候选</button>
        </fieldset>
      </template>
    </template>
    <section v-if="result" aria-label="冻结结果">
      <h4>候选已冻结 · 不可应用</h4>
      <p>命令 {{ result.commandId }} · 清单摘要 {{ result.manifestDigest }}</p>
      <article v-for="group in result.groups" :key="group.rootId">
        <strong>工单 {{ group.rootId }} · {{ range(group.envelope) }}</strong>
        <p>{{ group.gates.map(explain).join('、') }}</p>
        <p v-for="item in group.items" :key="item.occurrenceId">
          第 {{ item.rank }} 位 · {{ item.occurrenceId }} · {{ range(item.proposedInterval) }}
          · {{ explain(item.basis) }} · {{ item.reasons.map(explain).join('、') }}
        </p>
      </article>
      <h4>资源建议队列</h4>
      <p v-if="!result.queues.length">无可列入队列的资源需求。</p>
      <div v-for="q in result.queues" :key="q.resource.id">
        {{ q.resource.kind }} · {{ q.resource.id }}
        <ol><li v-for="p in q.positions" :key="p.occurrenceKey">{{ p.occurrenceKey }} · {{ explain(p.state) }}</li></ol>
      </div>
    </section>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { usePermissionStore } from '@/stores/permission'
import i18n from '@/i18n'
import { tOr } from '@/i18n/tOr'
import { schedulingApi as api, type WorkOrderCapture, type ScheduleWorkOrder, type WorkOrderScheduleOperation,
  type SchedInterval, type WorkOrderIntent, type WorkOrderCandidate } from '@/api/mes/scheduling'
import { sameCandidate, sameSnapshot, workOrderId } from './schedulingWorkOrder'

const messages: Record<string, string> = {
  RESOURCE_WINDOW_UNKNOWN: '资源启用时段未知', RESOURCE_WINDOW_VIOLATED: '超出资源启用时段',
  SITE_ZONE_UNKNOWN: '工厂时区未知', UNCHANGED: '保留原计划',
  EXECUTION_END_UNKNOWN: '完工时间未知', EXECUTION_TIME_UNRESOLVED: '实际时段无法核实',
  RESOURCE_VERSION_CONFLICT: '同一资源有不同版本，需重新核对', RESOURCE_VERSION_CHANGED: '资源资料已更新',
  LOCKED_IN_EXECUTION: '执行中，锁定并重评', WAITING: '建议等待', RESOURCE_BUSY_UNKNOWN: '执行占用结束时间未知',
  WO_DOMAINS_UNPROVEN: '工单五域未核实', APPLY_NOT_ADOPTED: '正式应用尚未接入', ROOT_ENVELOPE_UNRESOLVED: '整单时段未确定',
  RESOURCE_INTERVAL_CONFLICT: '资源时段重叠', ROUTE_PREDECESSOR_VIOLATED: '前序未完成或时间冲突', OUTSIDE_WINDOW: '超出建议窗口',
  UNASSIGNED: '未指定资源', UNKNOWN_CONSTRAINT: '班次或维护约束未知', RESOURCE_CLAIM_UNPROVEN: '未核实资源占用许可',
  EXECUTION_UNKNOWN: '执行资料未知', EXECUTION_LOCKED: '执行状态已锁定', WINDOW_EXHAUSTED: '窗口不足',
  PREDECESSOR_UNKNOWN: '前序时段未知', MANUAL: '手工建议', NONE: '未估算', EXPLICIT_ESTIMATE: '用户估算',
  SCHED_COMMAND_CONFLICT: '此命令已绑定其他正文，本次未冻结。请重新读取工单并核对草稿。', SCHED_CAPTURE_EXPIRED: '捕获已过期，请重新读取工单。',
  SCHED_CAPTURE_STALE: '工单资料已变化，请重新读取工单。', TECHNICAL_RETRY: '本次已回滚，可按原命令重试。',
  RESOURCE_NOT_FOUND: '工单、快照或候选不可见，请核对标识和当前权限。', SCHED_DURATION_INVALID: '请核对估算时长和建议窗口。',
  SCHED_INTERVAL_INVALID: '请确认时间包含时区且结束晚于开始。', SCHED_ROOT_SELECTION_INVALID: '请选同一工厂的完整工单，最多 100 单、500 项。'
}
const explain = (code: string) => tOr(i18n.global, 'mes.scheduling.' + code, messages[code] ?? '请核对当前输入及读取权限。')
const range = (slot: SchedInterval | null) => slot ? slot.start + ' 至 ' + slot.end : '时段未确定'
function actual(op: WorkOrderScheduleOperation) {
  if (op.actualInterval) return range(op.actualInterval)
  if (op.actualStart) return op.actualStart + ' · ' + explain(op.actualReason ?? 'EXECUTION_END_UNKNOWN')
  return '未知（' + explain(op.actualReason ?? 'EXECUTION_UNKNOWN') + '）'
}
const axis = (from: string | null, to: string | null, empty: string) => from || to ? (from ?? '未知') + ' 至 ' + (to ?? '未知') + '（现场时间）' : empty
const key = (root: ScheduleWorkOrder, op: WorkOrderScheduleOperation) => root.rootId + '/' + op.occurrenceId
const permissions = usePermissionStore()
const can = (action: string) => authenticationCanRead() && permissions.has('mes-planning-board:' + action)
const canFreeze = computed(() => ['query', 'plan.prepare', 'arrange.preview', 'preview.read', 'queue.read'].every(can))
const selection = ref(''), reason = ref(''), start = ref(''), end = ref(''), minutes = ref<number | ''>('')
const selectedIds = computed(() => selection.value.trim().split(/[，,\s]+/).map(workOrderId))
const validSelection = computed(() => selectedIds.value.length <= 100 && !selectedIds.value.includes('')
  && new Set(selectedIds.value).size === selectedIds.value.length)
const times = ref<Record<string, SchedInterval>>({}), priority = ref<Record<string, string>>({})
const message = ref(''), busy = ref(false), writing = ref(false)
const capture = ref<WorkOrderCapture>(), result = ref<WorkOrderCandidate>()
type Pending = { stamp: string; input: WorkOrderIntent }
const storage = 'cp6.scheduling.work-order.unknown.v1'
const pending = ref<Pending>()
let retryKey = '', sequence = 0, live = true
const valid = (seq: number, stamp: string) => live && seq === sequence && stamp === identityStamp()
function invalidate() {
  retryKey = ''
  result.value = undefined
  message.value = ''
}
function clearCapture() {
  sequence++
  invalidate()
  capture.value = undefined
  times.value = {}
  priority.value = {}
  reason.value = start.value = end.value = minutes.value = ''
  busy.value = writing.value = false
}
function restore() {
  clearCapture()
  selection.value = ''
  pending.value = undefined
  const raw = sessionStorage.getItem(storage)
  if (!raw) return
  try {
    const saved: Pending = JSON.parse(raw)
    if (saved?.stamp === identityStamp() && workOrderId(saved.input?.commandId)) pending.value = saved
    else sessionStorage.removeItem(storage)
  } catch { message.value = '无法读取原命令，请核对本次会话。' }
}
function errorCode(e: unknown) {
  const response = (e as { response?: { status?: number; data?: { message?: string } } })?.response
  return { status: response?.status, code: response?.data?.message ?? '' }
}
async function load() {
  clearCapture()
  if (!validSelection.value || !can('query')) return
  const ids = selectedIds.value
  const seq = sequence, stamp = identityStamp()
  busy.value = true
  try {
    const data = await api.workOrderCapture(ids)
    if (!valid(seq, stamp)) return
    if (!workOrderId(data.captureId) || data.roots.length !== ids.length ||
      ids.some(id => data.roots.filter(r => workOrderId(r.rootId) === id).length !== 1)) throw new Error()
    for (const root of data.roots) {
      if (!sameSnapshot(root.snapshotRef, root.snapshotRef) || !root.operations.length) throw new Error()
      priority.value[root.rootId] = root.priority
      for (const op of root.operations) times.value[key(root, op)] = { start: '', end: '' }
    }
    capture.value = data
  } catch (e) { if (valid(seq, stamp)) message.value = explain(errorCode(e).code) }
  finally { if (valid(seq, stamp)) busy.value = false }
}
function accept(saved: Pending, reply: WorkOrderCandidate) {
  if (!sameCandidate(saved.input, reply)) { message.value = '回执与原命令不符，请继续核对原键。'; return }
  sessionStorage.removeItem(storage)
  pending.value = undefined
  result.value = reply
  message.value = ''
  retryKey = ''
}
async function freeze() {
  if (!capture.value || busy.value || pending.value || !canFreeze.value) return
  if (Object.values(times.value).some(t => !!t.start !== !!t.end) || !!start.value !== !!end.value || (minutes.value !== '' && !start.value)) {
    message.value = '请成对填写起止时间，估算时长需要建议窗口。'
    return
  }
  const input: WorkOrderIntent = {
    commandId: retryKey || crypto.randomUUID(), captureId: capture.value.captureId, reason: reason.value,
    window: start.value ? { start: start.value, end: end.value } : null,
    estimateMinutes: minutes.value === '' ? null : minutes.value,
    roots: capture.value.roots.map(r => ({
      rootId: r.rootId, snapshotRef: { ...r.snapshotRef }, priority: priority.value[r.rootId]!,
      changes: r.operations.flatMap(op => {
        const interval = times.value[key(r, op)]!
        return interval.start ? [{ occurrenceId: op.occurrenceId, interval: { ...interval } }] : []
      })
    }))
  }
  const stamp = identityStamp(), seq = ++sequence
  const raw = JSON.stringify({ input, stamp })
  try { sessionStorage.setItem(storage, raw) }
  catch { message.value = '无法保存原命令，本次未发送。'; return }
  pending.value = JSON.parse(raw)
  busy.value = writing.value = true
  result.value = undefined
  message.value = ''
  try {
    const reply = await api.freezeCandidate(input)
    if (valid(seq, stamp)) accept(JSON.parse(raw), reply)
  } catch (e) {
    if (!valid(seq, stamp)) return
    const { status, code } = errorCode(e)
    if (status === 409 && ['SCHED_COMMAND_CONFLICT', 'SCHED_CAPTURE_STALE', 'SCHED_CAPTURE_EXPIRED'].includes(code)) {
      sessionStorage.removeItem(storage)
      pending.value = undefined
      clearCapture()
    } else if (code === 'TECHNICAL_RETRY' || status === 400 || status === 422) {
      sessionStorage.removeItem(storage)
      retryKey = input.commandId
      pending.value = undefined
    }
    message.value = pending.value ? '尚未确认结果，请查询原候选。' : explain(code)
  } finally { if (valid(seq, stamp)) busy.value = writing.value = false }
}
async function recover() {
  const saved = pending.value
  if (!saved || busy.value || saved.stamp !== identityStamp()) return
  const seq = ++sequence
  busy.value = true
  try {
    const reply = await api.workOrderCandidate(saved.input.commandId)
    if (valid(seq, saved.stamp)) accept(saved, reply)
  } catch (e) { if (valid(seq, saved.stamp)) message.value = explain(errorCode(e).code) }
  finally { if (valid(seq, saved.stamp)) busy.value = false }
}
onMounted(() => { restore(); window.addEventListener(AUTH_EVENT, restore) })
onBeforeUnmount(() => { live = false; window.removeEventListener(AUTH_EVENT, restore) })
</script>

<style scoped>
.snapshot { margin-block: 1.5rem; overflow-wrap: anywhere; }
.snapshot fieldset { margin-block: 1rem; min-width: 0; }
.snapshot label { display: inline-flex; gap: .4rem; margin: .4rem .8rem .4rem 0; align-items: center; }
.snapshot input { width: 18rem; max-width: 55vw; }
.operation { padding-block: .8rem; border-top: 1px solid var(--el-border-color); }
.snapshot p { margin-block: .4rem; }
</style>
