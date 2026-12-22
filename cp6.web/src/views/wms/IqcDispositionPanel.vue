<template>
  <section class="iqc-panel">
    <header>
      <strong>{{ t('wms.iqc.disposition', '专业处置') }}</strong>
      <button type="button" :disabled="locked || loading" @click="load">{{ t('wms.iqc.refresh', '读取处置及交接') }}</button>
    </header>
    <p v-if="untrusted" role="alert">{{ t('wms.iqc.untrusted', '处置资料不完整或与任务不符，请重新读取任务和处置。') }}</p>
    <template v-if="view">
      <dl>
        <div><dt>{{ t('wms.iqc.professional', '专业决定') }}</dt>
          <dd>{{ view.currentDisposition ? label('DECIDED') : view.state === 'REJECTED' ? label('NONE') : label(view.state) }}</dd>
        </div>
        <div><dt>{{ t('wms.iqc.gr', '采购应用') }}</dt><dd>{{ legLabel(view.gr.state) }}</dd></div>
        <div v-if="view.lastDecision && validStockIntent(task, view.lastDecision)">
          <dt>{{ t('wms.iqc.stockDispatch', '库存交接') }}</dt><dd>{{ t('wms.iqc.sent', '已发出，请核对库存回执') }}</dd>
        </div>
        <div v-else><dt>{{ t('wms.iqc.stock', '库存应用') }}</dt><dd>{{ legLabel(view.stock.state) }}</dd></div>
        <div><dt>{{ t('wms.iqc.available', '普通可用量') }}</dt><dd>{{ view.available ?? label('UNKNOWN') }}</dd></div>
      </dl>
      <p v-if="view.state === 'REJECTED' || view.state === 'RETURNED'">
        {{ t('wms.iqc.reviewOnly', '本次审核未通过，没有写入新决定。请核对意见后重新编制。') }} {{ view.reviewReason }}
      </p>
      <div v-if="view.lastDecision">
        {{ t('wms.iqc.sequence', '原决定序号') }} {{ view.lastDecision.sequence }} ·
        {{ t('wms.iqc.usage', '已登记使用') }} {{ view.uses }} · {{ t('wms.iqc.impact', '影响待协调记录') }} {{ view.impacts }}
        <p v-if="!view.currentDisposition">{{ t('wms.iqc.noCurrent', '当前处置已失效，以下仅供追溯。') }}</p>
        <p v-for="s in view.lastDecision.partition" :key="s.from">[{{ s.from }}, {{ s.to }}) {{ label(s.quality) }}</p>
        <small>GR {{ view.gr.key }} · Stock {{ view.stock.key }}</small>
      </div>
      <IqcStockApplication v-if="view.lastDecision" :task="task" :decision="view.lastDecision" :locked="locked || loading" />
      <article v-if="view.packet && ['FROZEN', 'APPROVED'].includes(view.state)">
        <strong>{{ label(view.state) }} · {{ label(view.packet.kind) }}</strong> · {{ view.packet.reason }}
        <p>{{ t('wms.iqc.author', '编制人') }} {{ view.packet.author }}</p>
        <dl v-if="view.packet.kind === 'TRANSFER' && view.packet.transfer" class="transfer">
          <div><dt>{{ t('wms.iqc.sourceFamily', '原检验族') }}</dt><dd>{{ view.packet.transfer.familyId }}</dd></div>
          <div><dt>{{ t('wms.iqc.successor', '接收检验族') }}</dt><dd>{{ view.packet.successor }}</dd></div>
          <div><dt>{{ t('wms.iqc.movedRanges', '转出区间') }}</dt>
            <dd v-for="r in view.packet.declaredRanges" :key="r.from">[{{ r.from }}, {{ r.to }})</dd>
          </div>
          <div><dt>{{ t('wms.iqc.retainedRanges', '保留区间') }}</dt>
            <dd v-for="r in view.packet.transfer.retainedRanges" :key="r.from">[{{ r.from }}, {{ r.to }})</dd>
            <dd v-if="!view.packet.transfer.retainedRanges.length">{{ t('wms.iqc.noneRetained', '无，全部转出') }}</dd>
          </div>
        </dl>
        <p v-for="s in view.packet.partition" :key="s.from">[{{ s.from }}, {{ s.to }}) {{ label(s.quality) }}</p>
        <small>{{ t('wms.iqc.packetDigest', '冻结包摘要') }} {{ view.packet.digest }}</small>
        <small>{{ t('wms.iqc.snapshot', '完整观察快照') }} {{ view.packet.snapshotRef }}</small>
        <small>{{ t('wms.iqc.familyRevision', '检验族目录版本') }} {{ view.packet.directoryRevision }}</small>
        <small>{{ t('wms.iqc.useDigest', '已用原件摘要') }} {{ view.packet.useDigest }}</small>
      </article>
      <article v-if="view.correctedScope">
        <strong>{{ t('wms.iqc.reassess', '收货范围已更正，请在新范围完成专业重评。') }}</strong>
        <p v-for="r in view.correctedScope.effective" :key="r.from">
          {{ t('wms.iqc.validLocal', '当前有效的收货叶坐标') }} [{{ r.from }}, {{ r.to }})
        </p>
      </article>
      <fieldset v-else :disabled="locked || loading || !ready">
        <template v-if="view.state === 'FROZEN'">
          <label>{{ t('wms.iqc.reviewReason', '独立审核意见') }}<input v-model="reason" maxlength="2000"></label>
          <button v-for="r in ['APPROVED', 'RETURNED', 'REJECTED']" :key="r" type="button"
            :disabled="!reason.trim()" @click="review(r)">{{ label('REVIEW_' + r) }}</button>
        </template>
        <button v-else-if="view.state === 'APPROVED'" type="button" @click="decide">
          {{ t('wms.iqc.execute', '执行已批准的处置包') }}
        </button>
        <template v-else-if="view.state !== 'TRANSFERRED'">
          <div v-for="(s, i) in segments" :key="i" class="segment">
            <label>{{ t('wms.iqc.from', '起点') }}<input v-model="s.from" inputmode="decimal"></label>
            <label>{{ t('wms.iqc.to', '终点（不含）') }}<input v-model="s.to" inputmode="decimal"></label>
            <select v-model="s.quality" :aria-label="t('wms.iqc.segment', '分段处置')">
              <option v-for="state in ['PENDING', 'HOLD', 'REJECTED', 'ACCEPTED']" :key="state" :value="state">{{ label(state) }}</option>
            </select>
            <button type="button" :disabled="segments.length === 1" @click="segments.splice(i, 1)">{{ t('wms.iqc.remove', '移除此段') }}</button>
          </div>
          <button type="button" :disabled="segments.length >= 500" @click="append">{{ t('wms.iqc.add', '增加一段') }}</button>
          <button type="button" @click="reset">{{ t('wms.iqc.reset', '恢复全待定') }}</button>
          <label>{{ t('wms.iqc.reason', '理由') }}<input v-model="reason" maxlength="2000"></label>
          <button type="button" :disabled="!reason.trim()" @click="freeze(false)">{{ t('wms.iqc.freeze', '冻结完整分区并送审') }}</button>
          <button v-if="view.currentDisposition" type="button" :disabled="!reason.trim()" @click="freeze(true)">
            {{ t('wms.iqc.withdraw', '申请撤回并重开') }}
          </button>
        </template>
      </fieldset>
      <p v-if="!ready">{{ t('wms.iqc.needComplete', '请补齐并提交当前全部观察和复核记录。') }}</p>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp } from '@/auth/identity'
import { iqcPurchase, type IqcAction, type IqcTask, type IqcDisposition, type IqcSegment } from '@/api/wms/iqcPurchase'
import { sameIqcId } from './iqcPurchaseRecovery'
import { trustedIqcDisposition } from './iqcDispositionView'
import IqcStockApplication from './IqcStockApplication.vue'
import { validStockIntent } from './iqcStockReceipt'

const props = defineProps<{ task: IqcTask; locked: boolean }>()
const emit = defineEmits<{ submit: [action: IqcAction, body: unknown, tag: string]; error: [error: unknown] }>()
const { t } = useI18n()
const view = ref<IqcDisposition>(), loading = ref(false), reason = ref(''), segments = ref<IqcSegment[]>([])
const untrusted = ref(false)
let serial = 0
const ready = computed(() => ['AWAITING_REVIEW', 'DISPOSITION_RECORDED'].includes(props.task.executionState) &&
  props.task.submission?.digest === props.task.snapshot.digest && ['FAIL', 'REVIEWED'].includes(props.task.snapshot.state))

function label(code: string) {
  const labels: Record<string, string> = { NONE: '未决定', FROZEN: '待独立审核', APPROVED: '已批准，待执行',
    RETURNED: '审核退回', REJECTED: '拒绝', PENDING: '待定', HOLD: '保留', ACCEPTED: '接受', UNKNOWN: '未证',
    DECIDED: '已决定', REOPEN: '已重开', WITHDRAWN: '已撤回', TRANSFERRED: '已转移', FULL_SNAPSHOT: '完整分区',
    DELTA: '部分更正', WITHDRAW: '撤回', TRANSFER: '检验族转移', REVIEW_APPROVED: '独立批准', REVIEW_REJECTED: '拒绝处置包',
    REVIEW_RETURNED: '退回修改', NOT_SENT: '尚未交接', APPLIED: '已应用', RECEIVED: '已接收，待应用' }
  return t(`wms.iqc.dispositionState.${code}`, labels[code] ?? code)
}
function legLabel(code: string) { return code === 'PENDING' ? t('wms.iqc.pending', '待应用') : label(code) }
function pending(): IqcSegment[] { return (view.value?.ranges ?? []).map(r => ({ ...r, quality: 'PENDING' })) }
function reset() { segments.value = pending(); reason.value = '' }
function append() { segments.value.push({ from: segments.value.at(-1)?.to ?? '', to: '', quality: 'PENDING' }) }
async function load() {
  if (props.locked) return
  const id = ++serial, stamp = identityStamp(), task = props.task
  const current = () => serial === id && stamp === identityStamp() && sameIqcId(task.id, props.task.id) && !props.locked
  loading.value = true
  untrusted.value = false
  try {
    const data = await iqcPurchase.disposition(task.id)
    if (!current()) return
    if (!trustedIqcDisposition(data, task)) {
      view.value = undefined
      untrusted.value = true
      reset()
      return
    }
    view.value = data
    reset()
  } catch (error) { if (current()) { view.value = undefined; emit('error', error) } }
  finally { if (serial === id) loading.value = false }
}
function freeze(withdraw: boolean) {
  const v = view.value!
  emit('submit', 'FREEZE', { expectedRevision: v.revision, observationSnapshotRef: props.task.snapshot.digest,
    kind: withdraw ? 'WITHDRAW' : 'FULL_SNAPSHOT', partition: withdraw ? pending() : segments.value,
    declaredRanges: [], reason: reason.value, successor: null }, v.etag)
}
function packet() {
  const v = view.value!
  return { expectedRevision: v.revision, packetId: v.packet!.id, packetDigest: v.packet!.digest }
}
function review(outcome: string) { emit('submit', 'REVIEW_PACKET', { ...packet(), outcome, reason: reason.value }, view.value!.etag) }
function decide() { emit('submit', 'DECIDE', { ...packet(), kind: view.value!.packet!.kind }, view.value!.etag) }
watch([() => props.task, () => props.locked], ([task, locked], [previous]) => {
  ++serial
  loading.value = false
  if (task !== previous) { view.value = undefined; untrusted.value = false; reset() }
  if (!locked && !view.value && task.submission) void load()
}, { immediate: true })
onBeforeUnmount(() => { serial++ })
</script>

<style scoped>
.iqc-panel { padding: 1rem; border: 1px solid var(--el-border-color); border-radius: 6px; overflow-wrap: anywhere; }
header, fieldset, .segment { display: flex; gap: .75rem; align-items: center; flex-wrap: wrap; }
fieldset { border: 0; margin: 1rem 0 0; padding: 0; }
.segment { width: 100%; }
.segment input { width: 8rem; }
button, input, select { font: inherit; color: inherit; padding: .45rem .65rem; border: 1px solid var(--el-border-color); background: var(--el-bg-color); border-radius: 4px; }
button:enabled { cursor: pointer; color: var(--el-color-primary); }
:disabled { opacity: .65; }
dl { display: grid; grid-template-columns: repeat(auto-fit, minmax(140px, 1fr)); gap: .75rem; }
.transfer { grid-template-columns: repeat(2, minmax(0, 1fr)); padding: .75rem; background: var(--el-fill-color-light); }
.transfer dd { font-variant-numeric: tabular-nums; }
dt, small { display: block; color: var(--el-text-color-secondary); }
dd { margin: .25rem 0; font-weight: 600; }
</style>
