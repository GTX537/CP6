<template>
  <section class="versions">
    <h3>{{ t('估算版本') }}</h3>
    <p>{{ t('封存仅记录测算依据。报价、工程和生产仍需分别批准。') }}</p>
    <div v-if="intent && phase === 'REJECTED'">
      {{ t('原命令键已用于其他请求，本次操作已拒绝。') }}
      <template v-if="archiveSource">
        {{ t('拒绝结果尚未保存，请重试归档。') }}
        <button data-test="archive" @click="retryArchive">{{ t('重试归档') }}</button>
      </template>
      <button v-else-if="canEdit" data-test="restart" @click="revise">{{ t('使用新键重新发起请求') }}</button>
    </div>
    <div v-else-if="intent">
      {{ phase === 'ROLLED_BACK' ? t('已确认回滚') : phase === 'RETRYABLE' ? t('暂时无法写入，可按原命令重试') : t('有待确认的版本命令') }}
      <button v-if="phase === 'UNKNOWN'" data-test="query" :disabled="busy" @click="recover">{{ t('查询原命令') }}</button>
      <button v-if="canEdit && canRetry" data-test="retry" :disabled="busy" @click="retry">{{ t('按原命令重试') }}</button>
      <button v-if="canEdit && phase === 'ROLLED_BACK'" data-test="revise" :disabled="busy" @click="revise">{{ t('放弃已回滚的命令并修改') }}</button>
    </div>
    <template v-else-if="canEdit && run && !selected">
      <div>
        <label>{{ t('版本用途') }} <input v-model="purpose" maxlength="1000" data-test="purpose" /></label>
        <button data-test="preview" :disabled="busy || !purpose.trim()" @click="prepare">{{ t('封存预览') }}</button>
      </div>
      <template v-if="preview">
        <p>{{ t('声明材料') }} {{ preview.disclosure.declaredMaterialIdentityIds.length }}
          · {{ t('排除材料') }} {{ preview.disclosure.excludedMaterialIds.length }}
          · {{ t('人工用量') }} {{ preview.disclosure.manualUsageLineIds.length }}
          · {{ t('参数假设') }} {{ preview.requiredAssumptionAcknowledgements.length }}</p>
        <ul v-if="preview.disclosure.unresolvedFields.length">
          <li v-for="gap in preview.disclosure.unresolvedFields" :key="gap.path">{{ gap.path }} · {{ t(gap.reason) }}</li>
        </ul>
        <label><input v-model="ack" type="checkbox" data-test="ack" /> {{ t('我已核对各档、全部假设、人工用量和材料披露范围') }}</label>
        <div>
          <label>{{ t('封存理由') }} <input v-model.trim="reason" maxlength="1000" data-test="reason" /></label>
          <button data-test="seal" :disabled="busy || !ack || !reason" @click="start">{{ t('确认封存') }}</button>
        </div>
      </template>
    </template>
    <button data-test="history" :disabled="busy || !!intent" @click="history">{{ t('查看历史版本') }}</button>
    <p v-if="message" role="status">{{ message }}</p>
    <div v-for="item in items" :key="item.reference.digest">
      <strong>V{{ item.reference.versionNo }}</strong> {{ item.purposeNote }} · {{ t(item.state === 'AVAILABLE' ? '可用' : '已撤回') }}
      <button v-if="canEdit && !intent && item.state === 'AVAILABLE'" :disabled="busy" @click="choose(item)">{{ t('撤回版本') }}</button>
    </div>
    <div v-if="selected && !intent">
      <label>V{{ selected.reference.versionNo }} {{ t('撤回理由') }} <input v-model.trim="reason" maxlength="1000" /></label>
      <button :disabled="busy || !reason" @click="start">{{ t('确认撤回') }}</button>
      <button :disabled="busy" @click="resetDraft">{{ t('取消') }}</button>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import http from '@/api/http'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { calculationUuid, normalizeEstimateTag, type CalculationHead, type CalculationRun } from './estimateCalculationRecovery'
import {
  archiveRejection, attemptPhase, discardVersionSlot, exchangeVersion, matchesPreview, matchesVersionReceipt, needsArchive,
  pendingWrite, sendVersionWrite, verifyVersionQuery,
  summaries, versionBodyDigest, versionIntent, versionRefusal, type VersionIntent, type Summary, type Preview,
  type VersionResponse, type VersionAttempt,
} from './estimateVersionRecovery'

const props = defineProps<{ head: CalculationHead; canEdit: boolean; run?: CalculationRun }>()
const { t } = useI18n()
const purpose = ref(''), reason = ref(''), ack = ref(false), busy = ref(false), message = ref('')
const preview = ref<Preview>(), selected = ref<Summary>(), items = ref<Summary[]>([])
const intent = shallowRef<VersionIntent>()
const archiveSource = shallowRef<VersionIntent>()
const phase = computed(() => intent.value && attemptPhase(intent.value))
const canRetry = computed(() => phase.value === 'ROLLED_BACK' || phase.value === 'RETRYABLE')
let stamp = '', slot = '', path = '', seq = 0
const errors: Record<string,string> = {
  EST_DRAFT_STALE: '草稿已变更，请刷新后重新计算', RUN_NOT_CURRENT: '请先计算当前草稿',
  CONTEXT_STALE: '预览已失效，请重新预览', EST_CONTROL_STALE: '控制状态已变更，请重新读取',
  EST_SOURCE_STALE: '来源已变化，请重新核实', ASSUMPTION_SET_MISMATCH: '假设不一致，请重新预览',
  DISCLOSURE_ACK_MISMATCH: '材料披露不一致，请重新预览', TECHNICAL_RETRY: '已回滚，可按原命令重试',
  COMMIT_UNKNOWN: '提交结果待确认，请查询原命令', OWNER_PARTICIPANT_UNPROVEN: '尚不能核实完整来源',
}
function resetDraft() {
  ++seq
  busy.value = ack.value = false
  preview.value = selected.value = undefined
  reason.value = message.value = ''
}
function reset() {
  resetDraft()
  items.value = []
  purpose.value = ''
  intent.value = undefined
  archiveSource.value = undefined
  const id = calculationUuid(props.head.estimateId)
  try {
    if (stamp && stamp !== identityStamp() && slot && JSON.parse(sessionStorage.getItem(slot) || 'null')?.identityStamp === stamp)
      discardVersionSlot(slot)
    stamp = identityStamp()
    slot = id ? 'cp6.estimate.version:' + id : ''
    path = '/main/v2/estimates/' + id
    if (!id) return
    const saved = sessionStorage.getItem(slot)
    if (!saved) return
    const value: unknown = JSON.parse(saved)
    if (versionIntent(value,id,stamp)) {
      if (needsArchive(slot,value)) { showRejection(value,true); return }
      intent.value = value
      const job = pendingWrite(value)
      if (job) void observe(value,job,true)
    } else if (value && typeof value === 'object' && 'identityStamp' in value && value.identityStamp !== stamp) {
      discardVersionSlot(slot)
    } else message.value = t('版本恢复记录不完整，已暂停提交')
  } catch { message.value = t('无法读取版本恢复记录') }
}
function choose(item: Summary) { resetDraft(); selected.value = item }
function active(i: VersionIntent) {
  return intent.value === i && authenticationCanRead() && stamp === identityStamp() &&
    versionIntent(i,props.head.estimateId,stamp)
}
function showRejection(i: VersionIntent, pending: boolean) {
  resetDraft()
  archiveSource.value = pending ? i : undefined
  intent.value = { ...i, phase: 'REJECTED' } as VersionAttempt
}
function rejectCommand(i: VersionIntent, target: string) {
  const result = archiveRejection(target,i)
  if (!active(i)) return
  if (result === 'STALE') reset()
  else showRejection(i,result === 'PENDING')
}
function retryArchive() {
  const source = archiveSource.value
  if (!source || !intent.value || !active(intent.value)) return
  const result = archiveRejection(slot,source,true)
  if (result === 'STALE') reset()
  else if (result === 'SAVED') archiveSource.value = undefined
}
function replace(previous: VersionIntent | undefined, next?: VersionIntent) {
  try {
    if (!exchangeVersion(slot,previous,next)) {
      reset()
      return false
    }
    intent.value = next
    return true
  } catch { message.value = t('无法更新恢复记录，已暂停操作'); return false }
}
function revise() {
  const i = intent.value
  if (!i || archiveSource.value || !props.canEdit || busy.value || !active(i) || !['ROLLED_BACK','REJECTED'].includes(attemptPhase(i))) return
  if (replace(i)) resetDraft()
}
async function execute(job: () => Promise<VersionResponse>, apply: (result: unknown) => void) {
  if (busy.value || !slot || !authenticationCanRead() || stamp !== identityStamp()) return
  const current = ++seq
  const matches = () => current === seq && stamp === identityStamp() && authenticationCanRead()
  busy.value = true
  message.value = ''
  try {
    const response = await job()
    if (matches()) apply(response?.code === 0 ? response.data : undefined)
  } catch (e) {
    if (!matches()) return
    const response = isAxiosError(e) ? e.response : undefined
    const code = response?.data?.message
    if (response && [403,404,412].includes(response.status)) items.value = []
    message.value = intent.value ? t('尚未查到可核实的结果，请稍后查询原命令') :
      t(errors[code] ?? '操作未完成，请重新读取并核实权限')
  } finally { if (matches()) busy.value = false }
}
function prepare() {
  const r = props.run
  if (!r || !props.canEdit || intent.value || !purpose.value.trim()) return
  resetDraft()
  void execute(() => http.post(path + '/seal-preview', { expectedDraftRevision: props.head.draftRevision,
    run: r.reference, purposeNote: purpose.value.trim() }), data => {
    if (matchesPreview(data,props.head,r)) preview.value = data
    else message.value = t('预览与当前测算不符，请重新读取')
  })
}
function history() {
  if (intent.value) return
  resetDraft()
  items.value = []
  void execute(() => http.post(path + '/versions/query', { limit: 50, beforeVersionNo: null }), data => {
    if (data && typeof data === 'object' && 'items' in data && Array.isArray(data.items))
      data = { ...data, items: data.items.map(normalizeEstimateTag) }
    if (!summaries(data,props.head.estimateId)) { message.value = t('版本列表不完整，请重试'); return }
    items.value = data.items
    if (!items.value.length) message.value = t('尚无封存版本')
  })
}
function start() {
  const p = preview.value, v = selected.value
  if (!props.canEdit || intent.value || busy.value || !reason.value || !slot || stamp !== identityStamp()) return
  const common = { commandKey: crypto.randomUUID(), estimateId: props.head.estimateId, identityStamp: stamp }
  let i: VersionIntent
  if (v) i = { ...common, operation: 'WITHDRAW', etag: v.etag, body: { version: v.reference,
    expectedControlRevision: v.controlRevision, action: 'WITHDRAW', reason: reason.value } }
  else if (p && ack.value && props.run && matchesPreview(p,props.head,props.run))
    i = { ...common, operation: 'SEAL', etag: props.head.etag, run: p.run, body: { expectedDraftRevision: p.draftRevision,
      plan: p.plan, acknowledgedAssumptions: p.requiredAssumptionAcknowledgements,
      acknowledgedDisclosureDigest: p.disclosure.digest, reason: reason.value } }
  else return
  void write(i)
}
function retry() {
  const i = intent.value
  if (i && active(i) && canRetry.value) void write(i)
}
async function write(i: VersionIntent) {
  const prior = intent.value
  if (busy.value || !props.canEdit || !slot || !authenticationCanRead() || stamp !== identityStamp() ||
    !versionIntent(i,props.head.estimateId,stamp) || (prior && (prior !== i || !canRetry.value))) return
  const current = ++seq
  busy.value = true
  message.value = ''
  try {
    const snapshot: VersionIntent = JSON.parse(JSON.stringify(i))
    const bodyDigest = await versionBodyDigest(snapshot)
    if (seq !== current || stamp !== identityStamp() || !authenticationCanRead() || !props.canEdit) return
    if (prior && (!('bodyDigest' in prior) || prior.bodyDigest !== bodyDigest)) {
      message.value = t('原命令正文摘要不符，已暂停重试'); return
    }
    const attempt: VersionAttempt = { ...snapshot, phase: 'UNKNOWN', bodyDigest, sentAt: Date.now() }
    const tail = attempt.operation === 'SEAL' ? '/versions' : '/versions/' + attempt.body.version.versionNo + '/control'
    if (!replace(prior,attempt)) return
    const job = sendVersionWrite(attempt, () => http.post(path + tail,attempt.body,
      { headers: { 'If-Match': attempt.etag, 'Idempotency-Key': attempt.commandKey } }))
    await observe(attempt,job,false)
  } catch {
    if (seq === current) message.value = intent.value === prior ? t('无法准备恢复记录，尚未提交') : t('结果待确认，请查询原命令')
  } finally { if (seq === current) busy.value = false }
}
async function observe(i: VersionIntent, job: Promise<VersionResponse>, reopened: boolean) {
  const target = slot
  let result: VersionResponse
  try { result = await job }
  catch (e) {
    const response = isAxiosError(e) ? e.response : undefined
    const code = response?.data?.message
    const refusal = versionRefusal(response?.status,code)
    if (refusal === 'REJECTED') {
      if (active(i) || (!reopened && authenticationCanRead() && identityStamp() === i.identityStamp))
        rejectCommand(i,target)
      return
    }
    if (!active(i)) {
      // 卸载到重挂之间收到明确拒绝时，只允许原请求更新仍未被替换的同身份记录。
      if (!reopened && refusal !== 'UNKNOWN' && authenticationCanRead() && identityStamp() === i.identityStamp) {
        try { exchangeVersion(target,i,refusal === 'INVALID' ? undefined : { ...i, phase: refusal } as VersionAttempt) }
        catch { /* 存储不可用时保留原 UNKNOWN，重挂后仍需查证。 */ }
      }
      return
    }
    if (response && [403,404,412].includes(response.status)) items.value = []
    if (refusal === 'UNKNOWN') { message.value = t('结果待确认，请查询原命令'); return }
    if (!replace(i,refusal === 'INVALID' ? undefined : { ...i, phase: refusal } as VersionAttempt)) return
    resetDraft()
    if (refusal === 'INVALID') message.value = t(errors[code] ?? '本次操作被拒绝，请核实输入后重新发起')
    return
  }
  if (!active(i)) return
  if (reopened) {
    // 迟到回包只触发当前面板重新查证，失权或已切换命令时不展示旧响应。
    ++seq
    busy.value = false
    recover()
  } else accept(i,result?.code === 0 ? result.data : undefined)
}
function recover() {
  const i = intent.value
  if (!i || !active(i) || phase.value !== 'UNKNOWN') return
  // 以查询发起时为准。若与原写并发，连已提交的同键回执也不替代这次写的结论。
  const waiting = pendingWrite(i)
  let verdict: Awaited<ReturnType<typeof verifyVersionQuery>> = 'UNKNOWN'
  void execute(async () => {
    const response = await http.get<unknown,VersionResponse>('/main/v2/estimates/commands/' + i.commandKey)
    if (!waiting && response?.code === 0) verdict = await verifyVersionQuery(response,i)
    return response
  }, data => {
    if (!active(i)) return
    if (waiting) { message.value = t('查询时原命令仍在途，请等待写入结果或稍后再查'); return }
    if (verdict === 'REJECTED') { rejectCommand(i,slot); return }
    if (verdict === 'ROLLED_BACK') {
      replace(i,{ ...i, phase: 'ROLLED_BACK' } as VersionAttempt)
      return
    }
    if (verdict !== 'MATCH') { message.value = t('原命令指纹未能核实，请稍后查询'); return }
    accept(i,data)
  })
}
function accept(i: VersionIntent, data: unknown) {
  if (data && typeof data === 'object' && 'control' in data)
    data = { ...data, control: normalizeEstimateTag(data.control) }
  if (!matchesVersionReceipt(data,i)) {
    message.value = t('回执未能核实，请查询原命令'); return
  }
  if (!replace(i)) return
  resetDraft()
  items.value = []
  message.value = 'V' + data.version.versionNo + ' · ' + t(data.outcome === 'NO_CHANGE' ? '无变更' : i.operation === 'SEAL' ? '已封存' : '已撤回')
}
watch(purpose,resetDraft,{ flush: 'sync' })
watch(() => [props.head,props.run,props.canEdit],reset,{ immediate: true, flush: 'sync' })
onMounted(() => window.addEventListener(AUTH_EVENT,reset))
onBeforeUnmount(() => { ++seq; intent.value = undefined; window.removeEventListener(AUTH_EVENT,reset) })
</script>
<style scoped>
.versions { display: grid; gap: 12px; justify-items: start; border-top: 1px solid var(--el-border-color); padding-top: 16px; }
h3, p { margin: 0; }
div { display: flex; gap: 10px; flex-wrap: wrap; align-items: center; }
input, button { font: inherit; color: inherit; background: var(--el-bg-color); border: 1px solid var(--el-border-color); padding: 6px 10px; border-radius: 4px; }
button:enabled { color: var(--el-color-primary); cursor: pointer; }
button:disabled { opacity: .55; }
</style>
