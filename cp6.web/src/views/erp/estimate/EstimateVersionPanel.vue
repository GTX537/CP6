<template>
  <section class="versions">
    <h3>{{ t('估算版本') }}</h3>
    <p>{{ t('封存仅记录测算依据。报价、工程和生产仍需分别批准。') }}</p>
    <div v-if="intent">
      {{ t('有待确认的版本命令') }}
      <button :disabled="busy" @click="submit(true)">{{ t('查询原命令') }}</button>
      <button v-if="canEdit" data-test="retry" :disabled="busy" @click="submit(false)">{{ t('按原命令重试') }}</button>
      <button v-if="canEdit && rolledBack" data-test="revise" :disabled="busy" @click="clear(intent)">{{ t('放弃已回滚的命令并修改') }}</button>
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
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import http from '@/api/http'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { calculationUuid, normalizeEstimateTag, type CalculationHead, type CalculationRun } from './estimateCalculationRecovery'
import { matchesPreview, matchesVersionReceipt, summaries, versionIntent, type VersionIntent, type Summary, type Preview } from './estimateVersionRecovery'

const props = defineProps<{ head: CalculationHead; canEdit: boolean; run?: CalculationRun }>()
const { t } = useI18n()
const purpose = ref(''), reason = ref(''), ack = ref(false), busy = ref(false), message = ref('')
const preview = ref<Preview>(), selected = ref<Summary>(), items = ref<Summary[]>([]), intent = ref<VersionIntent>()
const rolledBack = ref(false)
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
  rolledBack.value = false
  preview.value = selected.value = undefined
  reason.value = message.value = ''
}
function reset() {
  resetDraft()
  items.value = []
  purpose.value = ''
  intent.value = undefined
  const id = calculationUuid(props.head.estimateId)
  try {
    if (stamp && stamp !== identityStamp() && slot && JSON.parse(sessionStorage.getItem(slot) || 'null')?.identityStamp === stamp)
      sessionStorage.removeItem(slot)
    stamp = identityStamp()
    slot = id ? 'cp6.estimate.version:' + id : ''
    path = '/main/v2/estimates/' + id
    if (!id) return
    const saved = sessionStorage.getItem(slot)
    if (!saved) return
    const value: unknown = JSON.parse(saved)
    if (versionIntent(value,id,stamp)) intent.value = value
    else sessionStorage.removeItem(slot)
  } catch { message.value = t('无法读取版本恢复记录') }
}
function choose(item: Summary) { resetDraft(); selected.value = item }
function clear(i: VersionIntent) {
  if (sessionStorage.getItem(slot) === JSON.stringify(i)) sessionStorage.removeItem(slot)
  intent.value = undefined
  resetDraft()
}
type Response = { code: number; data: unknown }
async function execute(job: () => Promise<Response>, apply: (result: unknown) => void, writing?: VersionIntent) {
  if (busy.value || !slot || !authenticationCanRead() || stamp !== identityStamp()) return
  const current = ++seq
  const matches = () => current === seq && stamp === identityStamp() && authenticationCanRead()
  busy.value = true
  rolledBack.value = false
  message.value = ''
  try {
    const response = await job()
    if (matches()) apply(response?.code === 0 ? response.data : undefined)
  } catch (e) {
    if (!matches()) return
    const response = isAxiosError(e) ? e.response : undefined
    const code = response?.data?.message
    rolledBack.value = !!writing && response?.status === 503 && code === 'TECHNICAL_RETRY'
    if (response && [403,404,412].includes(response.status)) items.value = []
    if (writing && response && [400,412,422,428].includes(response.status)) clear(writing)
    message.value = t(errors[code] ?? (intent.value ? '结果待确认，请查询原命令' : '操作未完成，请重新读取并核实权限'))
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
  if (!versionIntent(i,props.head.estimateId,stamp)) return
  try { sessionStorage.setItem(slot,JSON.stringify(i)) }
  catch { message.value = t('无法保存恢复记录，尚未提交'); return }
  intent.value = i
  submit(false)
}
function submit(query: boolean) {
  const i = intent.value
  if (!i || (!props.canEdit && !query) || !versionIntent(i,props.head.estimateId,stamp)) return
  const tail = i.operation === 'SEAL' ? '/versions' : '/versions/' + i.body.version.versionNo + '/control'
  void execute(() => query ? http.get('/main/v2/estimates/commands/' + i.commandKey) :
    http.post(path + tail,i.body,{ headers: { 'If-Match': i.etag, 'Idempotency-Key': i.commandKey } }), data => {
    if (data && typeof data === 'object' && 'control' in data)
      data = { ...data, control: normalizeEstimateTag(data.control) }
    if (intent.value?.commandKey !== i.commandKey || !matchesVersionReceipt(data,i)) {
      message.value = t('回执未能核实，请查询原命令'); return
    }
    clear(i)
    items.value = []
    message.value = 'V' + data.version.versionNo + ' · ' + t(data.outcome === 'NO_CHANGE' ? '无变更' : i.operation === 'SEAL' ? '已封存' : '已撤回')
  }, query ? undefined : i)
}
watch(purpose,resetDraft,{ flush: 'sync' })
watch(() => [props.head,props.run,props.canEdit],reset,{ immediate: true, flush: 'sync' })
onMounted(() => window.addEventListener(AUTH_EVENT,reset))
onBeforeUnmount(() => { ++seq; window.removeEventListener(AUTH_EVENT,reset) })
</script>
<style scoped>
.versions { display: grid; gap: 12px; justify-items: start; border-top: 1px solid var(--el-border-color); padding-top: 16px; }
h3, p { margin: 0; }
div { display: flex; gap: 10px; flex-wrap: wrap; align-items: center; }
input, button { font: inherit; color: inherit; background: var(--el-bg-color); border: 1px solid var(--el-border-color); padding: 6px 10px; border-radius: 4px; }
button:enabled { color: var(--el-color-primary); cursor: pointer; }
button:disabled { opacity: .55; }
</style>
