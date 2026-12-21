<template>
  <section class="control" :aria-busy="busy">
    <p v-if="message" role="status">{{ message }}</p>
    <div v-if="pending" class="row">
      <span>原操作 {{ pending.envelope.operationId }}</span>
      <button v-if="pending.state === 'UNKNOWN'" data-recover :disabled="busy" @click="send(pending, true)">查询原命令</button>
      <template v-else>
        <button data-retry :disabled="busy" @click="send(pending)">按原键继续</button>
        <button v-if="pending.state === 'ROLLED_BACK'" data-edit :disabled="busy" @click="editDraft(pending)">修改草稿</button>
      </template>
    </div>
    <template v-else-if="mode === 'role'">
      <div class="row">
        <label>角色编号 <input v-model.number="roleId" data-role type="number" min="1" @input="resetObject"></label>
        <button data-load @click="readRole">读取范围</button>
      </div>
      <template v-if="role">
        <small>当前版本 {{ role.scopeRevision }}</small>
        <p v-if="roleId === 1 || role.legacyGlobalGrant">历史全局权限，仅供查看。</p>
        <template v-else>
          <p>库区留空表示整仓。删除全部范围后，该角色没有仓库作业数据权限。</p>
          <div v-for="(grant,i) in grants" :key="i" class="row">
            <label>仓库 <input v-model.trim="grant.warehouseCd" maxlength="10" @input="confirmed=false"></label>
            <label>库区 <input v-model.trim="grant.areaCd" maxlength="20" placeholder="整仓" @input="confirmed=false"></label>
            <button data-remove @click="grants.splice(i,1); confirmed=false">移除</button>
          </div>
          <button :disabled="grants.length >= 200" @click="grants.push({warehouseCd:'',areaCd:''}); confirmed=false">添加范围</button>
          <ul><li v-for="line in diff" :key="line">{{ line }}</li></ul>
          <div class="row">
            <label>变更原因 <input v-model.trim="reason" data-reason maxlength="500"></label>
            <label><input v-model="confirmed" data-confirm type="checkbox">已核对全部增删项</label>
            <button data-save :disabled="!canWrite || !confirmed || !reason || !diff.length || busy" @click="replace">保存完整范围</button>
          </div>
        </template>
      </template>
    </template>
    <template v-else>
      <div class="row">
        <label>仓库 <input v-model.trim="warehouse" data-warehouse maxlength="10" @input="resetObject"></label>
        <button data-load @click="readFeature">读取配置</button>
        <label>申请编号 <input v-model.trim="changeId" data-change @input="resetObject"></label>
        <button :disabled="!uuid(changeId)" @click="readChange(changeId)">查询申请</button>
      </div>
      <p v-if="context">当前生效 {{ describe(context.effectiveValues) }} · {{ context.presence === 'ABSENT' ? '执行默认值' : '已配置' }}
        <br><small>版本 {{ context.effectiveRevision }}</small></p>
      <template v-if="detail && context">
        <p>申请目标 {{ describe(detail.change.request.body.targetValues) }} · {{ detail.change.request.body.changeTicket }}</p>
        <p>审批 {{ detail.decision?.state ?? detail.change.decision }} · 应用 {{ detail.change.application }} ·
          节点观察 {{ detail.propagation.observedRevision ?? '未知' }}</p>
        <p>关闭控制 {{ detail.drain.state }} · 在途 {{ detail.drain.openIntentCount ?? '未知' }}</p>
        <ul><li v-for="item in detail.drain.openIntents" :key="item.owner + item.ownerCommandKey">
          {{ item.owner }} · {{ item.ownerCommandKey }} · {{ item.status }}</li></ul>
        <p v-if="detail.prerequisites.coverage !== 'COMPLETE'">前提不完整，待核对 {{ detail.prerequisites.missing.join('、') }}</p>
        <div class="row">
          <button @click="readChange(changeId)">刷新进度</button>
          <button v-if="detail.change.application === 'STALE' && detail.change.drainKey && detail.closureOriginal &&
            detail.drain.state === 'PREPARED'" data-release :disabled="busy || !canWrite || detail.drain.openIntentCount !== 0"
            @click="advance('release-feature-drain')">核对原回执并解除准备控制</button>
          <button v-if="detail.decision?.state === 'REJECTED' && detail.change.decision !== 'REJECTED'"
            :disabled="busy" @click="advance('apply-feature-change')">记录拒绝结果</button>
          <template v-if="detail.change.decision === 'NOT_REQUESTED' && detail.change.application !== 'STALE'">
            <button :disabled="busy || detail.prerequisites.coverage !== 'COMPLETE'" @click="advance('submit-feature-approval')">送交独立审批</button>
            <button :disabled="busy" @click="advance('cancel-feature-change')">取消草稿</button>
          </template>
          <template v-if="detail.decision?.state === 'APPROVED' && !['APPLIED','STALE'].includes(detail.change.application)">
            <button v-if="detail.drain.state === 'NOT_PREPARED'" :disabled="busy" @click="advance('prepare-feature-drain')">阻止新意图并查看在途</button>
            <button v-else :disabled="busy || detail.drain.openIntentCount !== 0" @click="advance('apply-feature-change')">复核并应用</button>
          </template>
          <button v-if="detail.change.application === 'APPLIED' && !context.activeChangeRef" @click="rollback">按原值起草回滚申请</button>
        </div>
      </template>
      <template v-else-if="context">
        <div class="row">
          <label><input v-model="draft.productionMoveEnabled" data-move type="checkbox">移动作业</label>
          <label><input v-model="draft.serialLpnEnabled" data-serial type="checkbox">序列号与 LPN</label>
          <label>扫码保留天数 <input v-model.number="draft.scanRetentionDays" data-days type="number" min="30" max="3650"></label>
        </div>
        <div class="row">
          <label>原因 <input v-model.trim="reason" data-reason maxlength="500"></label>
          <label>变更单 <input v-model.trim="ticket" data-ticket maxlength="100"></label>
          <label>证据地址 <input v-model.trim="uri" maxlength="1000" placeholder="仅用于定位"></label>
          <button data-create :disabled="busy || !reason || !ticket || !canWrite" @click="create">保存申请</button>
        </div>
      </template>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp, AUTH_EVENT } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import http from '@/api/http'
import { controlMatch, messages, operations, sameRef, uuid, type Detail, type Feature, type Grant, type Intent, type Role, type Values } from './wmsControl'

const props = defineProps<{ mode: 'role' | 'feature' }>()
const { t } = useI18n()
const perms = usePermissionStore()
const canRead = computed(() => perms.loaded && perms.has(props.mode === 'role' ? 'pub-data-scope:query' : 'wms-mobile:device-manage'))
const canWrite = computed(() => canRead.value && (props.mode === 'feature' || perms.has('pub-data-scope:edit')))
const root = '/wms/controls', storage = 'cp6.ctrl.v3.' + props.mode
const roleId = ref(2), warehouse = ref(''), changeId = ref(''), reason = ref(''), ticket = ref(''), uri = ref('')
const role = ref<Role>(), grants = ref<Grant[]>([]), confirmed = ref(false)
const context = ref<Feature>(), detail = ref<Detail>(), draft = ref<Values>({ productionMoveEnabled:false,serialLpnEnabled:false,scanRetentionDays:180 })
const pending = ref<Intent>(), busy = ref(false), message = ref('')
let stamp = identityStamp(), seq = 0, alive = true
const current = (n: number) => alive && n === seq && stamp === identityStamp() && canRead.value
const explain = (code: string) => t(Object.hasOwn(messages, code) ? messages[code as keyof typeof messages] : messages.UNKNOWN)
const describe = (v: Values) => `移动作业${v.productionMoveEnabled ? '开' : '关'}，序列号与 LPN${v.serialLpnEnabled ? '开' : '关'}，保留 ${v.scanRetentionDays} 天`
const diff = computed(() => {
  const changes = (a: Grant[], b: Grant[], action: string) => a.filter(g => !b.some(x => x.warehouseCd === g.warehouseCd &&
    x.areaCd === g.areaCd)).map(g => action + ' ' + g.warehouseCd + ' / ' + (g.areaCd || '整仓'))
  const prior = role.value?.grantItems ?? []
  return [...changes(prior,grants.value,'移除'), ...changes(grants.value,prior,'新增')]
})
function clearDraft(reset: boolean) {
  seq++
  pending.value = undefined
  busy.value = false
  sessionStorage.removeItem(storage)
  confirmed.value = false
  if (reset) {
    context.value = undefined
    detail.value = undefined
    role.value = undefined
    grants.value = []
    reason.value = ticket.value = uri.value = ''
  }
}
function resetObject() {
  if (pending.value) return
  clearDraft(true)
  message.value = ''
}
async function editDraft(record: Intent) {
  const { action, envelope: e } = record
  if (record.state !== 'ROLLED_BACK' || record.stamp !== identityStamp()) return
  clearDraft(false)
  if (action === 'replace-role-scopes') {
    const id = Number(e.targetKey.slice(5))
    roleId.value = id
    if (!role.value) await readRole()
    if (!alive || roleId.value !== id || role.value?.roleId !== id || record.stamp !== identityStamp()) return
    grants.value = (e.body.grantItems as Grant[]).map(row => ({ ...row }))
    reason.value = (e.body.reason as { text:string }).text
    return
  }
  if (action === 'create-feature-change') {
    warehouse.value = String(e.body.warehouseCd)
    if (!context.value) await readFeature()
    if (!alive || context.value?.warehouseCd !== e.body.warehouseCd || record.stamp !== identityStamp()) return
    draft.value = { ...(e.body.targetValues as Values) }
    reason.value = String(e.body.reason)
    ticket.value = String(e.body.changeTicket)
    uri.value = String(e.body.evidenceUri ?? '')
  } else await readChange(e.targetKey.slice(16))
}
function changed() {
  if (stamp === identityStamp()) return
  stamp = identityStamp()
  clearDraft(true)
  warehouse.value = changeId.value = message.value = ''
}
watch(canRead, ok => {
  if (ok) return
  seq++
  busy.value = false
  role.value = context.value = detail.value = undefined
  message.value = ''
})
async function read<T>(path: string, apply: (value:T) => void) {
  if (!canRead.value || pending.value) return
  const n = ++seq
  busy.value = true
  try {
    const value = await http.get<unknown,T>(root + path)
    if (current(n)) apply(value)
  } catch { if (current(n)) message.value = explain('READ') }
  finally { if (current(n)) busy.value = false }
}
function readRole() {
  const id = roleId.value
  return read<Role>('/role-scopes/' + id, value => {
    if (!Number.isSafeInteger(id) || value.roleId !== id || !value.scopeRevision || !sameRef(value.roleRef,value.roleRef,'SYS-IAM')
      || (id !== 1 && !sameRef(value.delegationRef,value.delegationRef,'SYS-IAM'))) throw new Error()
    const keep = role.value && diff.value.length > 0
    if (!keep) { clearDraft(true); grants.value = value.grantItems.map(x => ({ ...x })) }
    role.value = value
    confirmed.value = false
  })
}
function verifyContext(value: Feature) {
  if (!value.effectiveRevision || !value.targetKey || !sameRef(value.warehouseRef,value.warehouseRef,'WMS-MASTER-01') ||
    !sameRef(value.contextRef,value.contextRef,'WMS-CTRL-01') || !sameRef(value.featurePolicyRef,value.featurePolicyRef,'WMS-CTRL-01'))
    throw new Error()
}
function readFeature() {
  const code = warehouse.value
  resetObject()
  changeId.value = ''
  return read<Feature>('/features/' + encodeURIComponent(code), value => {
    verifyContext(value)
    if (!code || value.warehouseCd !== code) throw new Error()
    if (value.activeChangeRef) { void readChange(value.activeChangeRef.id); return }
    context.value = value
    draft.value = { ...value.effectiveValues }
  })
}
function readChange(id: string) {
  const target = uuid(id)
  if (!target) return
  changeId.value = target
  return read<Detail>('/feature-changes/' + target, value => {
    verifyContext(value.effective)
    if (uuid(value.change.request.changeId) !== target || value.change.request.body.warehouseCd !== value.effective.warehouseCd
      || !sameRef(value.change.request.snapshotRef,value.change.request.snapshotRef,'WMS-CTRL-01')
      || value.decision && !sameRef(value.decision.reference,value.decision.reference,'Main Workflow')) throw new Error()
    detail.value = value
    context.value = value.effective
    warehouse.value = value.effective.warehouseCd
  })
}
function rollback() {
  const previous = detail.value!.change.request.baseValues
  const basis = context.value
  clearDraft(true)
  context.value = basis
  changeId.value = ''
  draft.value = { ...previous }
}
function save(intent: Intent) {
  sessionStorage.setItem(storage,JSON.stringify(intent))
  pending.value = intent
}
function write(action:string,targetKey:string,expectedRevision:string|null,body:Record<string,unknown>) {
  if (pending.value || !canWrite.value) return
  const envelope = { contractVersion:'S1-WMS-CTRL-3', operationId:crypto.randomUUID(), targetKey, expectedRevision, body }
  void send({stamp,action,envelope:JSON.parse(JSON.stringify(envelope)),state:'UNKNOWN'})
}
function replace() {
  const r = role.value!
  if (!confirmed.value || r.roleId !== roleId.value || r.roleId === 1) return
  write('replace-role-scopes','role/' + r.roleId,r.scopeRevision,{ roleRef:r.roleRef, grantItems:grants.value,
    expectedIamEpoch:r.iamEpoch, delegationRef:r.delegationRef, reason:{ code:'CHANGE',text:reason.value } })
}
function create() {
  const c = context.value!
  if (draft.value.serialLpnEnabled && !draft.value.productionMoveEnabled) { message.value = explain('FEATURE-DEPENDENCY'); return }
  write('create-feature-change',c.targetKey,null,{ warehouseRef:c.warehouseRef,warehouseCd:c.warehouseCd,baseContextRef:c.contextRef,
    baseRevision:c.effectiveRevision,targetValues:draft.value,reason:reason.value,changeTicket:ticket.value,evidenceUri:uri.value || null,
    evidenceRefs:[],featurePolicyRef:c.featurePolicyRef,shutdownPolicy:'DRAIN' })
}
function advance(action: string) {
  const v = detail.value!, c = v.change, r = c.request, p = c.prerequisite, policy = v.effective.featurePolicyRef
  if (action==='release-feature-drain') {
    const target = 'feature-changes/' + uuid(r.changeId), key = c.drainKey
    if (!key || key.targetKey!==target || key.command!=='prepare-feature-drain' || key.contractVersion!=='S1-WMS-CTRL-3' ||
      !uuid(key.operationId) || !c.drainRef || !v.closureOriginal) { message.value=explain('NEWER_CONTROL_CONFLICT'); return }
    write(action,target,c.revision,{originalDrainKey:key,drainBindingRef:c.drainRef,closureOriginal:v.closureOriginal,expectedGateHead:c.drainRef})
    return
  }
  const requestSnapshotRef = r.snapshotRef, decisionRef = v.decision?.reference, baseRevision = r.body.baseRevision
  const body = action === 'submit-feature-approval' ? { requestSnapshotRef, prerequisiteSnapshotRef:v.prerequisites.snapshotRef,
    expectedBaseRevision:baseRevision,approvalPolicyRef:policy } : action === 'cancel-feature-change' ?
    { requestSnapshotRef, reason:'取消尚未送审的草稿',originalApplicationKey:null } : action === 'prepare-feature-drain' ?
    { requestSnapshotRef,decisionRef,baseRevision,shutdownPolicyRef:policy,participantManifestRef:p?.participantManifestRef } :
    { requestSnapshotRef,decisionRef,baseRevision,prerequisiteSnapshotRef:p?.snapshotRef,expectedPrerequisiteHeads:p?.heads,
      drainBindingRef:c.drainRef ?? null }
  write(action,'feature-changes/' + uuid(r.changeId),c.revision,body)
}
async function send(intent: Intent, query = false) {
  if (busy.value || intent.stamp !== identityStamp() || !canRead.value || !query && !canWrite.value) return
  const n = ++seq, e = intent.envelope, isRole = props.mode === 'role'
  const path = isRole ? '/role-scopes/' + e.targetKey.slice(5) : '/feature-changes' +
    (intent.action === 'create-feature-change' ? '' : '/' + e.targetKey.slice(16) + operations[intent.action])
  busy.value = true
  message.value = ''
  let result: unknown
  try {
    save({ ...intent,state:'UNKNOWN' })
    result = query ? await http.get(root + (isRole ? path : '') + '/operations/' + e.operationId,
      { params:{contractVersion:e.contractVersion,command:intent.action,targetKey:e.targetKey} })
      : isRole ? await http.put(root + path,e) : await http.post(root + path,e)
  } catch (err: any) {
    if (!current(n) || pending.value?.envelope.operationId !== e.operationId) return
    result = err?.response?.data
    const code = err?.response?.data?.message
    if (!query && intent.state!=='RESUME' && err?.response?.status===400 && err.response.data?.code===400 &&
      code==='WMS_CONTROL_INVALID' && !Object.hasOwn(err.response.data,'operationId')) {
      clearDraft(false)
      message.value = isRole ? t('范围输入无效，请核对仓库、库区和原因后重新提交。') : explain(code)
      return
    }
    const delegationChanged = isRole && intent.action === 'replace-role-scopes' && code === 'SCOPE-AUTHORITY-CHANGED' &&
      err.response.status === 409 && err.response.data.code === 409 && !Object.hasOwn(err.response.data,'operationId')
    if (!query && (delegationChanged || ['TECHNICAL_RETRY','FEATURE-REVISION-CONFLICT','FEATURE-WITHDRAWAL-REQUIRED','FEATURE-APPROVAL-MISMATCH',
      'SCOPE_MAPPING_DISABLED','SCOPE_MAPPING_REQUIRED','SCOPE_AUTHORITY_CHANGED','NEWER_CONTROL_CONFLICT','REQUIRED_FENCED'].includes(code))) {
      save({ ...intent,state:intent.state==='RESUME' ? 'RESUME' : 'ROLLED_BACK' })
      message.value = explain(code)
      return
    }
  } finally { if (current(n)) busy.value = false }
  if (!current(n) || pending.value?.envelope.operationId !== e.operationId) return
  if (!controlMatch(intent,result)) { message.value = explain('UNKNOWN'); return }
  message.value = result.code==='STALE' && e.body.drainBindingRef
    ? t('审批依据已过时，配置未变。请核对原门与无效果回执，解除准备控制后再申请。') : explain(result.code)
  if (result.code === 'FAILED_NO_EFFECT' && result.terminal === false) { save({ ...intent,state:'RESUME' }); return }
  if (!isRole && !result.terminal) return
  const success = ['DRAFT','SUBMITTED','APPLIED','PREPARED','CANCELLED','RELEASED'].includes(result.code)
  clearDraft(success)
  if (isRole) { if (success) { roleId.value = result.roleId!; await readRole() } }
  else if (result.changeId && (success || intent.action !== 'create-feature-change')) await readChange(result.changeId)
}
onMounted(() => {
  window.addEventListener(AUTH_EVENT, changed)
  window.addEventListener('storage',changed)
  const raw = sessionStorage.getItem(storage)
  if (!raw) return
  try {
    const record: Intent = JSON.parse(raw)
    if (record.stamp !== stamp) { clearDraft(true); return }
    if (!['UNKNOWN', 'ROLLED_BACK', 'RESUME'].includes(record.state) || !uuid(record.envelope.operationId)
        || !record.envelope.body || record.envelope.contractVersion !== 'S1-WMS-CTRL-3' ||
        (props.mode === 'role' ? !/^role\/[1-9][0-9]*$/.test(record.envelope.targetKey)
          : record.action === 'create-feature-change' ? !/^warehouse\/[^/]+\/feature-changes$/.test(record.envelope.targetKey)
          : !record.envelope.targetKey.startsWith('feature-changes/') || !uuid(record.envelope.targetKey.slice(16))) ||
        (props.mode === 'role' ? record.action !== 'replace-role-scopes' : !Object.hasOwn(operations,record.action))) throw new Error()
    pending.value = record
    if (record.state === 'UNKNOWN') void send(record,true)
  } catch { busy.value = true; message.value = t('恢复记录损坏，请联系管理员核查原键。') }
})
onBeforeUnmount(() => {
  alive = false
  seq++
  window.removeEventListener(AUTH_EVENT,changed)
  window.removeEventListener('storage',changed)
})
</script>

<style scoped>
.control { display: grid; gap: 12px; padding: 14px; margin-block: 12px; border: 1px solid var(--el-border-color); border-radius: 6px; overflow-wrap: anywhere; }
.row { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; }
p, ul { margin: 0; line-height: 1.6; }
small { color: var(--el-text-color-secondary); }
input, button { font: inherit; padding: 6px 9px; border: 1px solid var(--el-border-color); border-radius: 4px; background: var(--el-bg-color); color: inherit; }
button { color: var(--el-color-primary); cursor: pointer; }
button:disabled { color: var(--el-text-color-disabled); cursor: not-allowed; }
[role=status] { color: var(--el-color-warning-dark-2); }
</style>
