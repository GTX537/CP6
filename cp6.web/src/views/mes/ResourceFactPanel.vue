<template>
  <section v-loading="busy" class="resource-facts">
    <div class="fact-actions">
      <el-button :disabled="busy" @click="load">{{ t('刷新时间线') }}</el-button>
      <el-button v-if="pending" :disabled="busy || !canRecover" @click="recover">{{ t('查原命令并续办') }}</el-button>
      <el-button v-if="pending && confirmedRetry && frozen" :disabled="busy" @click="resubmit">{{ t('按原键重试') }}</el-button>
      <el-button v-if="pending && confirmedRetry && frozen" :disabled="busy" @click="editAfterRollback">{{ t('返回编辑') }}</el-button>
    </div>
    <p v-if="message" role="status">{{ message }}</p>
    <el-form v-if="timeline && canRegister && !pending" label-position="top" @submit.prevent="register">
      <el-form-item :label="t('观察类型')">
        <el-select v-model="kind">
          <el-option value="ACTUAL_RUN" :label="t('运行')" />
          <el-option value="ACTUAL_DOWN" :label="t('停机')" />
        </el-select>
      </el-form-item>
      <el-form-item :label="t('开始时点（含时区偏移）')">
        <el-input v-model="start" placeholder="2026-12-12T08:00:00+08:00" />
      </el-form-item>
      <el-form-item :label="t('结束时点（留空表示尚未结束）')">
        <el-input v-model="end" placeholder="2026-12-12T08:30:00+08:00" />
      </el-form-item>
      <el-form-item v-if="kind === 'ACTUAL_DOWN'" :label="t('停机原因编码与版本')">
        <el-input v-model="reasonCode" :placeholder="t('原因编码')" />
        <el-input v-model="reasonVersion" :placeholder="t('版本')" />
      </el-form-item>
      <el-button native-type="submit" type="primary" :disabled="busy || !canRecover">{{ t('保存观察') }}</el-button>
    </el-form>

    <el-table v-if="timeline" :data="timeline.facts" row-key="factId">
      <el-table-column :label="t('观察')" min-width="150">
        <template #default="{ row }">{{ kindLabel(row.record.observation.kind) }}</template>
      </el-table-column>
      <el-table-column :label="t('记录时段')" min-width="270">
        <template #default="{ row }">{{ interval(row.record.observation) }}</template>
      </el-table-column>
      <el-table-column :label="t('有效时段')" min-width="270">
        <template #default="{ row }">{{ row.effective ? interval(row.effective.observation) : t('尚无有效事实') }}</template>
      </el-table-column>
      <el-table-column :label="t('当前状态')" min-width="130">
        <template #default="{ row }">{{ factLabel(row) }}</template>
      </el-table-column>
      <el-table-column v-if="canEnd" :label="t('操作')" min-width="110">
        <template #default="{ row }">
          <el-button v-if="row.effective && !row.effective.observation.end && !row.candidateId
              && row.effective.observation.kind !== 'STATE_OBSERVATION'"
            link type="primary" :disabled="busy || !!pending || !canRecover" @click="selectEnd(row)">
            {{ t('记录结束') }}
          </el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-form v-if="ending && !pending" label-position="top" @submit.prevent="finishFact">
      <el-form-item :label="t('结束时点（含时区偏移）')">
        <el-input v-model="finish" placeholder="2026-12-12T08:30:00+08:00" />
      </el-form-item>
      <el-button native-type="submit" type="primary" :disabled="busy">{{ t('保存结束观察') }}</el-button>
      <el-button :disabled="busy" @click="selectEnd(null)">{{ t('取消') }}</el-button>
    </el-form>

    <section v-for="conflict in openConflicts" :key="conflict.conflictId" class="fact-conflict">
      <h3>{{ t('时段冲突') }}</h3>
      <ul>
        <li v-for="member in members(conflict)" :key="member.factId">
          {{ kindLabel(member.record.observation.kind) }} {{ interval(member.record.observation) }}
          <el-select v-if="member.candidateId && canResolve" :model-value="choices[member.factId]"
            :disabled="busy || !!pending" :placeholder="t('选择候选处置')" @change="(value: string) => choices[member.factId] = value">
            <el-option value="REJECT_CANDIDATE" :label="t('拒绝候选')" />
            <el-option value="CONFIRM_CANDIDATE" :label="t('确认候选')" />
          </el-select>
        </li>
      </ul>
      <el-input v-if="canResolve" v-model="resolutions[conflict.conflictId]" :placeholder="t('处置理由')" :disabled="busy || !!pending" />
      <el-button v-if="canResolve" :disabled="busy || !!pending || !canRecover" @click="resolve(conflict)">
        {{ t('提交整组处置') }}
      </el-button>
    </section>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { factPredecessor, resourceFacts, type FactIdentity, type FactLookup, type FactObservation,
  type FactTime, type FactTimeline, type ResourceFact, type ResourceFactConflict } from '@/api/mes/resourceFacts'
import { resourceUuid } from '@/auth/machineResourceWriteRecovery'
import { identityStamp } from '@/auth/identity'
import { matchResourceFactLookup } from '@/auth/resourceFactRecovery'
import { useOperationsIntent } from '@/composables/useOperationsIntent'

const props = defineProps<{ machineId: string; canRegister: boolean; canEnd: boolean; canResolve: boolean; canRecover: boolean }>()
const { t } = useI18n()
const machine = resourceUuid(props.machineId)
const api = resourceFacts(machine ?? '')
const storageKey = `cp6.resourceFacts.v1.${machine}`
type Original = Pick<FactIdentity, 'machineId' | 'commandId'> & Partial<Pick<FactIdentity, 'intentId' | 'evidenceId'>>
type Frozen = { commandId: string; path: string; body: unknown }
const pending = ref<Original | null>(null)
const frozen = ref<Frozen | null>(null)
const confirmedRetry = ref(false)
const timeline = ref<FactTimeline | null>(null)
const message = ref('')
const kind = ref<'ACTUAL_RUN' | 'ACTUAL_DOWN'>('ACTUAL_RUN')
const start = ref('')
const end = ref('')
const reasonCode = ref('')
const reasonVersion = ref('')
const ending = ref<ResourceFact | null>(null)
const finish = ref('')
const choices = ref<Record<string, string>>({})
const resolutions = ref<Record<string, string>>({})
const openConflicts = computed(() => timeline.value?.conflicts.filter(conflict => !conflict.resolved) ?? [])
const intent = useOperationsIntent(() => {
  localStorage.removeItem(storageKey)
  pending.value = null
  timeline.value = null
  frozen.value = null
  confirmedRetry.value = false
  message.value = ''
  clearDrafts()
})
const busy = intent.busy

function clearDrafts() {
  start.value = ''; end.value = ''; reasonCode.value = ''; reasonVersion.value = ''
  ending.value = null; finish.value = ''; choices.value = {}; resolutions.value = {}
}

function readOriginal(): Original | null {
  const raw = localStorage.getItem(storageKey)
  if (!raw) return null
  try {
    const value = JSON.parse(raw) as { stamp: string; original: Original }
    if (value.stamp === identityStamp() && resourceUuid(value.original.machineId) === machine
        && resourceUuid(value.original.commandId)) return value.original
    localStorage.removeItem(storageKey)
  } catch { localStorage.removeItem(storageKey) }
  return null
}

function saveOriginal(value: Original) {
  localStorage.setItem(storageKey, JSON.stringify({ stamp: identityStamp(), original: value }))
  pending.value = value
}

async function inLock(run: (current: () => boolean) => Promise<void>, canConfirmRollback = false) {
  if (!machine) return
  const request = intent.begin()
  if (!request) return
  const current = () => intent.current(request) && resourceUuid(props.machineId) === machine
  try {
    if (!navigator.locks?.request) {
      if (current()) message.value = t('浏览器无法提供原键互斥锁')
      return
    }
    await navigator.locks.request(storageKey, { ifAvailable: true }, async lock => {
      if (!current()) return
      if (!lock) { message.value = t('其他标签页正在处理此设备，稍后再试'); return }
      pending.value = readOriginal()
      await run(current)
    })
  } catch (error) {
    if (!current()) return
    const fault = error as { response?: { status?: number; data?: { message?: string } } }
    const status = fault.response?.status
    const code = fault.response?.data?.message
    confirmedRetry.value = canConfirmRollback && code === 'TECHNICAL_RETRY' && !!frozen.value
      && frozen.value.commandId === pending.value?.commandId
    if (confirmedRetry.value) message.value = t('已确认回滚，可按原键重试')
    else if (pending.value) message.value = t('结果未确认，请保留原键并查询')
    else if (status === 404 || status === 403) { timeline.value = null; message.value = t('当前无法读取资源事实') }
    else message.value = t('资源事实暂不可用')
  } finally {
    intent.finish(request)
  }
}

async function reload(current: () => boolean) {
  const data = await api.timeline()
  if (current() && resourceUuid(data.machineId) === machine) timeline.value = data
}

async function apply(original: Original, value: FactLookup, current: () => boolean) {
  if (!current() || pending.value?.commandId !== original.commandId) return
  if (!matchResourceFactLookup(original, value)) {
    message.value = t('回执与原命令不一致，请查询原键')
    return
  }
  confirmedRetry.value = false
  if (value.lookupState === 'IN_PROGRESS') {
    saveOriginal({ machineId: value.machineId, commandId: value.commandId, intentId: value.intentId, evidenceId: value.evidenceId })
    message.value = t('观察已收到，事实尚未确认')
    return
  }
  localStorage.removeItem(storageKey)
  pending.value = null
  frozen.value = null
  clearDrafts()
  message.value = value.commandResult?.decisionOutcome === 'APPLIED' ? t('事实已确认')
    : value.commandResult?.decisionOutcome === 'PENDING' ? t('观察存在冲突，事实尚未确认')
    : value.commandResult?.errorCode === 'RESOURCE_FACT_PREDECESSOR_CHANGED' ? t('前驱已经变化，请查看最新时间线')
    : t('本次事实效果已拒绝')
  await reload(current)
}

const load = () => inLock(reload)
const recover = () => inLock(async current => {
  const original = pending.value
  if (!original) return
  const found = await api.read(original.commandId)
  await apply(original, found, current)
  if (!current() || !matchResourceFactLookup(original, found) || found.lookupState !== 'IN_PROGRESS') return
  const saved = pending.value
  if (saved?.intentId) await apply(saved, await api.resume(saved.intentId), current)
})
const resubmit = () => inLock(async current => {
  if (!pending.value || !frozen.value || !confirmedRetry.value) return
  const original = pending.value
  if (frozen.value.commandId !== original.commandId) return
  await apply(original, await api.write(frozen.value.path, original.commandId, frozen.value.body), current)
}, true)

const editAfterRollback = () => inLock(async () => {
  if (!confirmedRetry.value || !frozen.value || pending.value?.commandId !== frozen.value.commandId) return
  localStorage.removeItem(storageKey)
  pending.value = null
  frozen.value = null
  confirmedRetry.value = false
  message.value = ''
})

function submit(path: string, body: unknown) {
  return inLock(async current => {
    if (pending.value || !machine) return
    const original = { machineId: machine, commandId: crypto.randomUUID() }
    frozen.value = { commandId: original.commandId, path, body }
    saveOriginal(original)
    try { await apply(original, await api.write(path, original.commandId, body), current) }
    catch (error) {
      const status = (error as { response?: { status?: number } }).response?.status
      if (current() && (status === 400 || status === 403 || status === 413)) {
        localStorage.removeItem(storageKey)
        pending.value = null
        frozen.value = null
        message.value = status === 403 ? t('当前无权登记此观察') : t('观察输入未通过校验')
        return
      }
      throw error
    }
  }, true)
}

function factTime(raw: string): FactTime | null {
  const value = raw.trim()
  const match = /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,6})?(Z|[+-]\d\d:\d\d)$/.exec(value)
  return match ? { value, originalText: value, zoneId: match[1] === 'Z' ? 'UTC' : match[1]! } : null
}

function register() {
  const from = factTime(start.value)
  const to = end.value.trim() ? factTime(end.value) : null
  if (!from || end.value.trim() && !to || kind.value === 'ACTUAL_DOWN' && (!reasonCode.value.trim() || !reasonVersion.value.trim())) {
    message.value = t('请输入明确的时点和适用的停机原因')
    return
  }
  const body: FactObservation = { kind: kind.value, start: from, end: to,
    ...(kind.value === 'ACTUAL_DOWN' ? { reasonRef: { code: reasonCode.value.trim(), version: reasonVersion.value.trim() } } : {}) }
  void submit(`/machines/${machine}/facts`, body)
}

function selectEnd(fact: ResourceFact | null) { ending.value = fact; finish.value = '' }

function finishFact() {
  const fact = ending.value
  const to = factTime(finish.value)
  if (!fact || !to) { message.value = t('请输入明确的结束时点'); return }
  void submit(`/facts/${fact.factId}/end`, { ...factPredecessor(fact), end: to, evidenceRefs: [] })
}

function members(conflict: ResourceFactConflict) {
  return timeline.value?.facts.filter(fact => conflict.members.includes(fact.factId)) ?? []
}

function resolve(conflict: ResourceFactConflict) {
  const all = members(conflict).map(fact => ({ ...factPredecessor(fact), factId: fact.factId,
    expectedCandidateId: fact.candidateId, action: fact.candidateId ? choices.value[fact.factId] : 'KEEP' }))
  const reason = resolutions.value[conflict.conflictId]?.trim()
  if (!reason || all.length !== conflict.members.length || all.some(member => !member.action)) {
    message.value = t('请为整组候选选择处置并填写理由')
    return
  }
  void submit(`/conflict-sets/${conflict.conflictId}/resolutions`, { expectedConflictVersion: conflict.version,
    expectedTimelineVersion: conflict.timelineVersion, memberDigest: conflict.memberDigest, members: all, reason, evidenceRefs: [] })
}

const interval = (observation: FactObservation) => `${observation.start.value} – ${observation.end?.value ?? t('尚未结束')}`
const kindLabel = (value: FactObservation['kind']) => value === 'ACTUAL_RUN' ? t('运行') : value === 'ACTUAL_DOWN' ? t('停机') : t('状态观察')
const factLabel = (fact: ResourceFact) => fact.candidateId ? t('待处置')
  : openConflicts.value.some(conflict => conflict.members.includes(fact.factId)) ? t('当前有争议')
  : fact.effective ? t('已确认') : t('无有效事实')
onMounted(load)
</script>

<style scoped>
.resource-facts, .fact-conflict { display: grid; gap: 1rem; }
.fact-actions { display: flex; flex-wrap: wrap; gap: .5rem; }
.fact-actions :deep(.el-button) { margin-left: 0; }
.fact-conflict { padding: .75rem; border: 1px solid var(--el-border-color); }
.fact-conflict h3, .fact-conflict ul { margin: 0; }
.fact-conflict li { margin: .5rem 0; }
.fact-conflict :deep(.el-select) { width: 11rem; margin-left: .5rem; }
</style>
