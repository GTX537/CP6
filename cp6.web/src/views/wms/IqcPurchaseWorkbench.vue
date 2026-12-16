<template>
  <div class="iqc-workbench" v-loading="loading">
    <el-alert v-if="message" :title="message" type="warning" :closable="false" />
    <section v-if="attempt" class="iqc-toolbar">
      <span>{{ t('wms.iqc.operationKey', '原请求键') }} {{ attempt.key }}</span>
      <el-button v-if="attempt.recovery === 'UNKNOWN'" :loading="busy" @click="recover">{{ t('wms.iqc.lookup', '查询原结果') }}</el-button>
      <template v-else>
        <el-button :loading="busy" @click="retry">{{ t('wms.iqc.retry', '按原键重试') }}</el-button>
        <el-button :disabled="busy" @click="clearConfirmed">{{ t('wms.iqc.revise', '修改后重新提交') }}</el-button>
      </template>
    </section>

    <section v-if="!task" class="iqc-workbench">
      <form class="iqc-toolbar" @submit.prevent="openHistoricalTask">
        <label>{{ t('wms.iqc.taskKey', '历史任务编号') }}<el-input v-model="historyKey" :disabled="locked" /></label>
        <el-button native-type="submit" :disabled="!iqcId(historyKey) || locked">{{ t('wms.iqc.openHistory', '读取历史任务') }}</el-button>
      </form>
      <form class="iqc-toolbar" @submit.prevent="search(false)">
        <label>{{ t('wms.iqc.site', '站点') }}
          <el-select v-model="site" :disabled="locked" @change="search(false)">
            <el-option v-for="option in sites" :key="option" :value="option" />
          </el-select>
        </label>
        <label>{{ t('wms.iqc.supplier', '供应商') }}<el-input v-model="supplier" :disabled="locked" /></label>
        <label>{{ t('wms.iqc.item', '物料') }}<el-input v-model="item" :disabled="locked" /></label>
        <el-button native-type="submit" type="primary" :disabled="!site || locked">{{ t('wms.iqc.search', '搜索已实收来源') }}</el-button>
      </form>
      <el-table :data="leaves" :empty-text="t('wms.iqc.empty', '当前范围内无可读的已实收来源')">
        <el-table-column prop="part.item" :label="t('wms.iqc.item', '物料')" />
        <el-table-column prop="supplier" :label="t('wms.iqc.supplier', '供应商')" />
        <el-table-column :label="t('wms.iqc.received', '实收数量')">
          <template #default="{ row }">{{ row.amount.originalPhysicalQuantity }} {{ row.amount.coordinateUnit.id }}</template>
        </el-table-column>
        <el-table-column prop="receiptId" :label="t('wms.iqc.receipt', '原收货编号')" min-width="220" />
        <el-table-column width="105">
          <template #default="{ row }">
            <el-button link type="primary" :disabled="locked" @click="select(row)">{{ t('wms.iqc.select', '查看原件') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
      <el-button v-if="cursor" :disabled="locked" @click="search(true)">{{ t('wms.iqc.next', '下一页') }}</el-button>
      <section v-if="selected" class="iqc-toolbar">
        <strong>{{ selected.part.item }}</strong>
        <span>{{ t('wms.iqc.leaf', '原收货叶') }} {{ selected.part.id }}</span>
        <span>{{ selected.part.quantity }} {{ selected.part.unit.id }}</span>
        <span v-for="range in selected.scope.effective" :key="range.from">{{ range.from }}–{{ range.to }}</span>
        <el-button type="primary" :disabled="locked" @click="register">{{ t('wms.iqc.create', '建立检验义务') }}</el-button>
      </section>
    </section>

    <section v-else class="iqc-workbench">
      <div class="iqc-toolbar">
        <el-button :disabled="locked" @click="goBack">{{ t('wms.iqc.back', '返回收货来源') }}</el-button>
        <strong>{{ task.quantity }} {{ task.unit.id }}</strong>
        <el-tag>{{ label(task.executionState) }}</el-tag>
        <span v-if="task.assignee">{{ t('wms.iqc.assignee', '检验员') }} {{ task.assignee }}</span>
        <span>{{ t('wms.iqc.verifiedSlots', '已复核槽') }} {{ task.snapshot.verifiedSlots }} / {{ task.snapshot.totalSlots }}</span>
        <el-tag>{{ label(task.snapshot.state) }}</el-tag>
        <el-button v-if="task.executionState === 'CREATED' || task.executionState === 'ASSIGNED'" :disabled="locked" @click="edit('ASSIGN')">{{ t('wms.iqc.assign', '分派检验员') }}</el-button>
        <el-button v-if="task.executionState === 'ASSIGNED'" :disabled="locked" @click="edit('START')">{{ t('wms.iqc.start', '开始执行') }}</el-button>
        <el-button v-if="executing && task.executionState !== 'DISPOSITION_RECORDED'" :disabled="locked" @click="submitSnapshot">{{ t('wms.iqc.submit', '提交完整观察快照') }}</el-button>
        <el-button v-if="!['CANCELLED', 'DISPOSITION_RECORDED'].includes(task.executionState)" :disabled="locked" @click="edit('CANCEL')">{{ t('wms.iqc.cancelExecution', '取消本次执行') }}</el-button>
        <span v-if="task.submission">{{ t('wms.iqc.submitted', '已提交') }} {{ task.submission.verifiedSlots }} / {{ task.submission.totalSlots }}</span>
      </div>
      <IqcDispositionPanel :task="task" :locked="locked" @error="presentError"
        @submit="(action, body, tag) => task && begin(action, task.receiptId, task.partId, body, tag)" />
      <form v-if="editingExecution" class="iqc-toolbar" @submit.prevent="saveExecution">
        <label v-if="editing === 'ASSIGN'">{{ t('wms.iqc.assigneeId', '检验员编号') }}
          <el-input v-model="assigneeDraft" :disabled="locked" />
        </label>
        <label>{{ t('wms.iqc.reason', '理由') }}<el-input v-model="reason" type="textarea" maxlength="2000" :disabled="locked" /></label>
        <el-button type="primary" native-type="submit" :disabled="locked || !reason.trim() || (editing === 'ASSIGN' && !iqcId(assigneeDraft))">{{ t('wms.iqc.save', '提交') }}</el-button>
        <el-button :disabled="locked" @click="resetDraft">{{ t('wms.iqc.cancel', '取消') }}</el-button>
      </form>
      <el-table :data="task.snapshot.slotEntries" max-height="460" row-key="slot.id" highlight-current-row
        @row-click="chooseSlot">
        <el-table-column prop="slot.memberId" :label="t('wms.iqc.member', '样本成员')" />
        <el-table-column prop="slot.requirementId" :label="t('wms.iqc.requirement', '检验要求')" />
        <el-table-column prop="slot.point" :label="t('wms.iqc.point', '测点')" />
        <el-table-column :label="t('wms.iqc.slot', '永久槽')">
          <template #default="{ row }">{{ row.slot.episodeId ? t('wms.iqc.retest', '复测') : 'BASE' }} {{ row.slot.replicate }}</template>
        </el-table-column>
        <el-table-column :label="t('wms.iqc.reading', '当前观察')">
          <template #default="{ row }">{{ row.head ? label(row.head.evaluation) : t('wms.iqc.unobserved', '未测') }}</template>
        </el-table-column>
        <el-table-column :label="t('wms.iqc.review', '复核')">
          <template #default="{ row }">{{ row.currentReview ? label(row.currentReview.disposition) : t('wms.iqc.pendingReview', '待复核') }}</template>
        </el-table-column>
      </el-table>

      <section v-if="slot && rule" class="iqc-workbench">
        <div v-if="executing" class="iqc-toolbar">
          <strong>{{ slot.slot.memberId }} · {{ slot.slot.requirementId }} · {{ slot.slot.point }}</strong>
          <el-button v-if="!slot.sample" :disabled="locked" @click="edit('SAMPLE')">{{ t('wms.iqc.sample', '记录实际采样') }}</el-button>
          <el-button v-if="slot.sample" :disabled="locked" @click="edit('MEASURE')">
            {{ slot.head ? t('wms.iqc.correct', '更正测量') : t('wms.iqc.measure', '录入测量') }}
          </el-button>
          <el-button v-if="slot.head" :disabled="locked" @click="edit('REVIEW')">{{ t('wms.iqc.review', '复核') }}</el-button>
          <el-button v-if="slot.head && !slot.slot.episodeId && rule.retest" :disabled="locked" @click="edit('EPISODE')">{{ t('wms.iqc.episode', '开启已批准复测') }}</el-button>
          <el-button v-if="slot.slot.episodeId" :disabled="locked" @click="edit('RULING')">{{ t('wms.iqc.ruling', '记录专业裁决') }}</el-button>
        </div>
        <el-table v-if="slot.history.length" :data="slot.history">
          <el-table-column prop="reference.version" :label="t('wms.iqc.ref.version', '版本')" />
          <el-table-column prop="original.value" :label="t('wms.iqc.value', '原测量值')" />
          <el-table-column :label="t('wms.iqc.evaluation', '评价')">
            <template #default="{ row }">{{ label(row.evaluation) }}</template>
          </el-table-column>
          <el-table-column prop="original.observedAt" :label="t('wms.iqc.observedAt', '测量时点')" />
        </el-table>
        <form v-if="editing && !editingExecution" class="iqc-workbench" @submit.prevent="saveEdit">
          <fieldset :disabled="locked" class="iqc-form">
            <label v-if="editing === 'SAMPLE' || editing === 'MEASURE'">{{ t('wms.iqc.time', '现场时点') }}
              <input v-model="occurred" type="datetime-local" step="1" required />
            </label>
            <IqcReferenceFields v-if="editing === 'SAMPLE' || editing === 'MEASURE'" v-model="scan" :label="t('wms.iqc.scan', '扫描证据')" />
            <IqcReferenceFields v-if="editing === 'SAMPLE'" v-model="place" :label="t('wms.iqc.place', '位置证据')" />
            <label v-if="editing === 'SAMPLE'">{{ t('wms.iqc.seal', '封样标识') }}<el-input v-model="seal" /></label>
            <template v-if="editing === 'MEASURE'">
              <IqcReferenceFields v-model="equipment" :label="t('wms.iqc.equipment', '设备与资质原件')" />
              <label>{{ t('wms.iqc.value', '原测量值') }}
                <el-select v-if="rule.valueKind === 'CATEGORICAL_SET'" v-model="value">
                  <el-option v-for="code in rule.observationCodes" :key="code" :value="code" />
                </el-select>
                <el-input v-else v-model="value" inputmode="decimal" />
                <span v-if="rule.unit">{{ rule.unit.id }}</span>
              </label>
              <IqcReferenceFields v-for="(condition, index) in conditions" :key="index" :model-value="condition"
                @update:model-value="conditions[index] = $event" :label="t('wms.iqc.condition', '环境证据')" />
              <el-button native-type="button" @click="conditions.push(emptyRef())">{{ t('wms.iqc.addCondition', '添加环境证据') }}</el-button>
            </template>
            <label v-if="editing === 'REVIEW'">{{ t('wms.iqc.review', '复核') }}
              <el-select v-model="disposition">
                <el-option value="VERIFIED" :label="label('VERIFIED')" />
                <el-option value="RETURN" :label="label('RETURN')" />
              </el-select>
            </label>
            <label v-if="editing === 'REVIEW' || (editing === 'MEASURE' && slot.head)">{{ t('wms.iqc.reason', '理由') }}
              <el-input v-model="reason" type="textarea" maxlength="2000" />
            </label>
            <IqcReferenceFields v-if="editing === 'EPISODE' || editing === 'RULING'" v-model="approval" :label="t('wms.iqc.approval', '独立内容批准原件')" />
            <IqcReferenceFields v-if="editing === 'RULING'" v-model="invalidity" :label="t('wms.iqc.invalidity', '失效证据（如适用）')" />
            <div class="iqc-toolbar">
              <el-button native-type="submit" type="primary" :disabled="locked">{{ t('wms.iqc.save', '提交') }}</el-button>
              <el-button :disabled="locked" @click="resetDraft">{{ t('wms.iqc.cancel', '取消') }}</el-button>
            </div>
          </fieldset>
        </form>
      </section>
    </section>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { iqcPurchase, type IqcAction, type IqcLeaf, type IqcRef, type IqcSlotEntry, type IqcTask } from '@/api/wms/iqcPurchase'
import IqcReferenceFields from './IqcReferenceFields.vue'
import IqcDispositionPanel from './IqcDispositionPanel.vue'
import { afterIqcFailure, iqcId, matchIqcReceipt, readIqcAttempt, sameIqcId, writeIqcAttempt, type IqcAttempt } from './iqcPurchaseRecovery'

const { t } = useI18n()
const sites = ref<string[]>([]), site = ref(''), supplier = ref(''), item = ref('')
const historyKey = ref('')
const leaves = ref<IqcLeaf[]>([]), cursor = ref<string | null>(null), selected = ref<IqcLeaf>()
const task = ref<IqcTask>(), slotId = ref(''), message = ref('')
const busy = ref(false), loading = ref(false), attempt = ref<IqcAttempt | null>(readIqcAttempt())
const locked = computed(() => busy.value || attempt.value !== null)
const slot = computed(() => task.value?.snapshot.slotEntries.find(s => sameIqcId(s.slot.id, slotId.value)))
const rule = computed(() => task.value?.program.requirements.find(r => r.requirementId === slot.value?.slot.requirementId))
const editing = ref<IqcAction>(), value = ref(''), reason = ref(''), seal = ref(''), occurred = ref(''), disposition = ref('VERIFIED')
const assigneeDraft = ref('')
const executing = computed(() => ['IN_PROGRESS', 'AWAITING_REVIEW', 'DISPOSITION_RECORDED'].includes(task.value?.executionState ?? ''))
const editingExecution = computed(() => editing.value === 'ASSIGN' || editing.value === 'START' || editing.value === 'CANCEL')
const emptyRef = (): IqcRef => ({ owner: '', id: '', version: '', digest: '' })
const scan = ref(emptyRef()), place = ref(emptyRef()), equipment = ref(emptyRef()), approval = ref(emptyRef()), invalidity = ref(emptyRef())
const conditions = ref<IqcRef[]>([])
let stamp = identityStamp(), serial = 0, alive = true

function label(value: string) {
  const labels: Record<string, string> = { INCOMPLETE: '证据未齐', INCONCLUSIVE: '待裁决', REVIEWED: '观察已复核',
    RETURN: '退回', VERIFIED: '已核实', PASS: '符合', FAIL: '不符合', UNKNOWN: '未证',
    CREATED: '已建立', ASSIGNED: '已分派', IN_PROGRESS: '执行中', AWAITING_REVIEW: '待复核',
    DISPOSITION_RECORDED: '已记录专业决定', CANCELLED: '执行已取消' }
  return t(`wms.iqc.state.${value}`, labels[value] ?? value)
}

function presentError(error: unknown) {
  const response = (error as { response?: { status?: number; data?: { code?: string } } } | null)?.response
  const code = response?.data?.code
  const labels: Record<string, string> = {
    NOT_FOUND_OR_NOT_VISIBLE: '当前主体无法读取该原件。',
    IQC_SOURCE_SCOPE_CHANGED: '收货范围已变更，请重新选择来源。',
    IQC_TASK_HEAD_CHANGED: '任务已变更，请重新读取后再提交。',
    IQC_PROGRAM_CHANGED: '检验依据已变更，请核对当前资质。',
    IQC_TASK_BASIS_CHANGED: '原检验依据已失效，请核对收货范围与计划。',
    IQC_TASK_STATE_CHANGED: '执行状态已变更，请重新读取任务。',
    IQC_TASK_NOT_EXECUTING: '请先由已分派检验员开始执行。',
    IQC_ASSIGNEE_NOT_QUALIFIED: '检验员的站点或方法资质不符合当前计划。',
    IQC_OUTCOME_UNKNOWN: '提交结果未证，请按原键查询。',
    TECHNICAL_RETRY: '本次已回滚，可以按原键重试。',
    SEGREGATION_VIOLATION: '采集和复核须由独立人员完成。',
    SLOT_ALREADY_OBSERVED: '该槽已有首次观察，请使用更正。',
    IQC_QUALIFICATION_CHANGED: '方法、设备或校准依据已变更，请核对原件。',
    IQC_OBSERVATION_SET_CHANGED: '观察集已更新，请重新读取完整快照。',
    IQC_PROFESSIONAL_PROGRAM_NOT_READY: '原检验计划所需的专业观察程序尚未就绪。',
    IQC_COMMAND_CONFLICT: '原请求键已绑定其他命令。',
    IQC_RESULT_INCOMPLETE: '仍有未核实或待裁决的观察，请补全后重新提交。',
    IQC_DISPOSITION_CHANGED: '处置版本已变化，请重新读取后核对分区。',
    IQC_CONTENT_APPROVAL_REQUIRED: '未取得当前独立批准，请重新送审。',
    IQC_WITHDRAWAL_REQUIRED: '已有专业决定，请提交独立撤回申请。',
    CONTENT_APPROVAL_STALE: '原审批依据已变化，请重读当前观察及处置。',
    IQC_PARTITION_UNPROVEN: '处置与已核实的测量结果不一致，请逐段核对。',
    RANGE_GAP: '分区有遗漏，请补全有效范围。',
    RANGE_OVERLAP: '分区重叠，请核对起止坐标。',
    CROSSES_VOID: '分区跨过已作废范围，请分段填写。',
    RANGE_OUTSIDE_SCOPE: '分区超出原范围，请重新核对。',
  }
  message.value = code ? t(`wms.iqc.error.${code}`, labels[code] ?? `操作未完成（${code}）。`)
    : t('wms.iqc.error.unavailable', '暂时无法取得响应，请核对原请求结果。')
  return response
}

function resetDraft() {
  editing.value = undefined
  value.value = reason.value = seal.value = occurred.value = assigneeDraft.value = ''
  disposition.value = 'VERIFIED'
  scan.value = emptyRef()
  place.value = emptyRef()
  equipment.value = emptyRef()
  approval.value = emptyRef()
  invalidity.value = emptyRef()
  conditions.value = []
}

function clearConfirmed() {
  if (attempt.value?.recovery !== 'TECHNICAL_RETRY' || busy.value) return
  const saved = readIqcAttempt()
  if (saved?.recovery !== 'TECHNICAL_RETRY' || !sameIqcId(saved.key, attempt.value.key)) {
    attempt.value = saved
    return
  }
  attempt.value = null
  writeIqcAttempt(null)
  message.value = ''
}

function current(id: number, identity: string) { return alive && id === serial && identity === identityStamp() }

async function loadSites() {
  const id = ++serial, identity = stamp
  try {
    const options = await iqcPurchase.sites()
    if (!current(id, identity)) return
    sites.value = options
    site.value = options[0] ?? ''
    if (site.value && !locked.value) await search(false)
  } catch (error) { if (current(id, identity)) presentError(error) }
}

async function search(more: boolean) {
  if (!site.value || locked.value) return
  selected.value = undefined
  resetDraft()
  const id = ++serial, identity = stamp
  loading.value = true
  message.value = ''
  try {
    const result = await iqcPurchase.discover({ site: site.value, supplier: supplier.value || undefined,
      item: item.value || undefined, cursor: more ? cursor.value ?? undefined : undefined })
    if (!current(id, identity)) return
    leaves.value = result.items
    cursor.value = result.nextCursor
  } catch (error) {
    if (!current(id, identity)) return
    leaves.value = []
    cursor.value = null
    presentError(error)
  } finally { if (current(id, identity)) loading.value = false }
}

async function select(leaf: IqcLeaf) {
  if (locked.value) return
  resetDraft()
  selected.value = undefined
  const id = ++serial, identity = stamp
  loading.value = true
  try {
    const candidate = await iqcPurchase.candidate(leaf)
    if (!current(id, identity) || !sameIqcId(leaf.receiptId, candidate.source.receiptId) ||
        !sameIqcId(leaf.part.id, candidate.source.part.id)) return
    if (candidate.taskId) await openTask(candidate.taskId, leaf.receiptId, leaf.part.id, id, identity)
    else selected.value = candidate.source
  } catch (error) { if (current(id, identity)) presentError(error) }
  finally { if (current(id, identity)) loading.value = false }
}

async function openTask(taskId: string, receiptId: string, partId: string, id: number, identity: string) {
  const view = await iqcPurchase.task(taskId)
  if (current(id, identity) && sameIqcId(view.id, taskId) &&
      sameIqcId(view.receiptId, receiptId) && sameIqcId(view.partId, partId)) task.value = view
}

async function openHistoricalTask() {
  const taskId = iqcId(historyKey.value)
  if (!taskId || locked.value) return
  const id = ++serial, identity = stamp
  resetDraft()
  selected.value = undefined
  loading.value = true
  message.value = ''
  try {
    const view = await iqcPurchase.task(taskId)
    if (current(id, identity) && sameIqcId(view.id, taskId) && iqcId(view.receiptId) && iqcId(view.partId)) task.value = view
  } catch (error) { if (current(id, identity)) presentError(error) }
  finally { if (current(id, identity)) loading.value = false }
}

function goBack() {
  if (locked.value) return
  serial++
  task.value = selected.value = undefined
  slotId.value = ''
  resetDraft()
  void search(false)
}

function chooseSlot(entry: IqcSlotEntry) {
  if (locked.value) return
  resetDraft()
  slotId.value = entry.slot.id
}

function edit(action: IqcAction) {
  if (locked.value) return
  resetDraft()
  editing.value = action
  if (slot.value?.head) value.value = slot.value.head.original.value
}

function register() {
  const leaf = selected.value
  if (leaf) void begin('REGISTER', leaf.receiptId, leaf.part.id, { receiptId: leaf.receiptId, partId: leaf.part.id,
    source: leaf.part.source, scopeTag: leaf.scopeTag })
}

function submitSnapshot() {
  const view = task.value
  if (view) void begin('SUBMIT', view.receiptId, view.partId, { observationSnapshotRef: view.snapshot.digest })
}

function saveExecution() {
  const view = task.value, action = editing.value
  if (!view || locked.value || !reason.value.trim() || !action || !editingExecution.value) return
  const input = { expectedTaskRevision: view.revision, reason: reason.value }
  const assignee = iqcId(assigneeDraft.value)
  if (action === 'ASSIGN' && !assignee) return
  void begin(action, view.receiptId, view.partId, action === 'ASSIGN' ? { ...input, assignee } : input)
}

function saveEdit() {
  const view = task.value, entry = slot.value, method = rule.value, action = editing.value
  if (!view || !entry || !method || !action || locked.value) return
  const slotId = entry.slot.id
  const date = new Date(occurred.value)
  const timestamp = Number.isFinite(date.getTime()) ? date.toISOString() : ''
  let payload: unknown
  if (action === 'SAMPLE')
    payload = { slotId, takenAt: timestamp, scan: scan.value, location: place.value, seal: seal.value || null }
  if (action === 'MEASURE')
    payload = { slotId, sampleId: entry.sample?.id, expectedSlotRevision: entry.headRevision,
      measurementId: entry.head?.reference.id ?? null, previous: entry.head?.reference ?? null, observedAt: timestamp,
      method: method.method, equipment: equipment.value, scan: scan.value, conditions: conditions.value,
      valueKind: method.valueKind === 'CATEGORICAL_SET' ? 'CATEGORICAL' : 'NUMERIC', value: value.value, unit: method.unit, conversion: null, reason: reason.value || null }
  if (action === 'REVIEW')
    payload = { slotId, measurement: entry.head?.reference, disposition: disposition.value, reason: reason.value }
  if (action === 'EPISODE')
    payload = { slotId, observationSnapshotRef: view.snapshot.digest, approval: approval.value }
  if (action === 'RULING')
    payload = { episodeId: entry.slot.episodeId, observationSnapshotRef: view.snapshot.digest, approval: approval.value,
      invalidityProof: Object.values(invalidity.value).some(Boolean) ? invalidity.value : null }
  if (payload) void begin(action, view.receiptId, view.partId, payload)
}

async function begin(action: IqcAction, receiptId: string, partId: string, body: unknown, tag?: string) {
  if (locked.value || !iqcId(receiptId) || !iqcId(partId)) return
  const command: IqcAttempt = { stamp, key: crypto.randomUUID(), action, receiptId, partId,
    taskId: action === 'REGISTER' ? null : task.value?.id ?? null,
    etag: action === 'REGISTER' ? null : tag ?? task.value?.etag ?? null, body: JSON.stringify(body), recovery: 'UNKNOWN' }
  await finish(command, false)
}

async function retry() {
  if (attempt.value?.recovery === 'TECHNICAL_RETRY') await finish(attempt.value, false)
}

async function recover() {
  if (attempt.value) await finish(attempt.value, true)
}

async function finish(command: IqcAttempt, lookup: boolean) {
  if (busy.value || command.stamp !== identityStamp()) return
  if (!lookup) {
    // 首发与重试共用发送点。先同步保存本次未证状态，存储失败时不发请求。
    const sending: IqcAttempt = { ...command, recovery: 'UNKNOWN' }
    try { writeIqcAttempt(sending) }
    catch {
      message.value = t('wms.iqc.error.storage', '无法保存原请求，未发送。请检查浏览器存储后重试。')
      return
    }
    attempt.value = sending
  }
  busy.value = true
  message.value = ''
  const id = ++serial, identity = stamp
  const relevant = () => current(id, identity) && attempt.value?.key === command.key
  try {
    const receipt = lookup ? await iqcPurchase.result(command.key)
      : await iqcPurchase.send(command.action, command.taskId, command.key, command.etag, command.body)
    if (!relevant()) return
    const result = matchIqcReceipt(command, receipt)
    if (!result) {
      attempt.value = { ...command, recovery: 'UNKNOWN' }
      writeIqcAttempt(attempt.value)
      message.value = t('wms.iqc.error.receiptUnproven', '回执身份不完整，请继续按原键查询。')
      return
    }
    attempt.value = null
    writeIqcAttempt(null)
    resetDraft()
    await openTask(result, command.receiptId, command.partId, id, identity)
  } catch (error) {
    if (!current(id, identity)) return
    const response = presentError(error)
    if (!lookup && relevant()) {
      const recovery = afterIqcFailure(response?.status, response?.data?.code)
      attempt.value = recovery ? { ...command, recovery } : null
      writeIqcAttempt(attempt.value)
    }
  } finally { if (current(id, identity)) busy.value = false }
}

function identityChanged() {
  const now = identityStamp()
  if (now === stamp) return
  stamp = now
  serial++
  busy.value = loading.value = false
  task.value = selected.value = undefined
  leaves.value = []
  slotId.value = site.value = supplier.value = item.value = historyKey.value = message.value = ''
  cursor.value = null
  attempt.value = readIqcAttempt(stamp)
  resetDraft()
  void loadSites()
}

onMounted(() => {
  window.addEventListener(AUTH_EVENT, identityChanged)
  window.addEventListener('storage', identityChanged)
  void loadSites()
})
onBeforeUnmount(() => {
  alive = false
  serial++
  window.removeEventListener(AUTH_EVENT, identityChanged)
  window.removeEventListener('storage', identityChanged)
})
</script>

<style scoped>
.iqc-workbench, .iqc-form { display: grid; gap: 1rem; }
.iqc-toolbar { display: flex; flex-wrap: wrap; align-items: center; gap: .75rem; }
.iqc-toolbar label { display: grid; gap: .25rem; }
.iqc-toolbar .el-select { min-width: 11rem; }
.iqc-form { border: 1px solid var(--el-border-color); padding: 1rem; border-radius: 4px; }
.iqc-form label { display: grid; gap: .25rem; }
</style>
