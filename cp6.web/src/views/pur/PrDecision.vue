<template>
  <section v-if="allowed" class="approval" :aria-label="t('审批决定和采购应用')">
    <button type="button" data-test="pr-approval" :disabled="busy" @click="load">{{ t('核对审批进度') }}</button>
    <p v-if="notice" role="status">{{ t(notice) }}</p>
    <template v-if="snapshot">
      <dl>
        <div><dt>{{ t('审批轮次') }}</dt><dd>{{ snapshot.view.round ?? t('尚未提交') }}</dd></div>
        <div><dt>{{ t('OA 决定') }}</dt><dd>{{ label(snapshot.subject?.workflowState ?? snapshot.view.decision) }}</dd></div>
        <div><dt>{{ t('采购收件') }}</dt><dd>{{ t(snapshot.view.received?'已收件':'未收件') }}</dd></div>
        <div><dt>{{ t('采购应用') }}</dt><dd>{{ label(snapshot.view.application) }}</dd></div>
      </dl>
      <p v-if="snapshot.view.withdrawing && !snapshot.view.received">{{ t('撤回已登记，等待 OA 送回决定。') }}</p>
      <p v-if="['BLOCKED','STALE','CONFLICT','WITHDRAWN','REJECTED'].includes(snapshot.view.application)">{{ t(cause(snapshot.view.outcomeCode)) }}</p>
      <p v-if="snapshot.view.decision==='GAP'">{{ t('缺少前序决定，等待按原链补齐。') }}</p>
      <p v-if="snapshot.view.application==='APPLIED'">{{ t('本版审批已生效，尚未据此创建订单。') }}</p>
      <p v-if="mayVoid">{{ t('作废后，本轮批准将永久失效。保留原决定和阻断回执，申请退回草稿，修订后须重新送审。') }}</p>
      <div v-if="!pending && (snapshot.task || mayWithdraw || mayVoid)" class="buttons">
        <label>{{ t('操作理由') }} <input v-model="reason" maxlength="500" :disabled="busy" data-test="approval-reason" /></label>
        <template v-if="snapshot.task">
          <button type="button" data-test="approve" :disabled="busy || !reason.trim()" @click="send('approve')">{{ t('批准') }}</button>
          <button type="button" data-test="reject" :disabled="busy || !reason.trim()" @click="send('reject')">{{ t('驳回') }}</button>
        </template>
        <button v-if="mayWithdraw" type="button" data-test="withdraw" :disabled="busy || !reason.trim()" @click="send('withdraw')">{{ t('撤回送审') }}</button>
        <button v-if="mayVoid" type="button" data-test="void-round" :disabled="busy || !reason.trim()" @click="send('void-round')">{{ t('作废本轮，退回修订') }}</button>
      </div>
    </template>
    <div v-if="pending" class="buttons">
      <span>{{ t('原编号') }} {{ pending.body.commandId }}</span>
      <button type="button" data-test="recover-approval" :disabled="busy" @click="recover(false)">{{ t('查回原结果') }}</button>
      <button v-if="pending.retry" type="button" data-test="retry-approval" :disabled="busy" @click="retry">{{ t('按原文重试') }}</button>
      <button v-if="canEnd" type="button" data-test="end-approval" :disabled="busy" @click="recover(true)">{{ t('再次核实并结束') }}</button>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onDeactivated, onActivated, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp, PR_APPROVAL_RECOVERY_PREFIX } from '@/auth/identity'
import http from '@/api/http'
import { same, uuid, reviewReasons, type Context } from './prRevision'
import { cache, root, validApprovalContext, validView, readSubject, readTask, validIntent, matchWithdrawal,
  matchVote, query, missing, type ApprovalView, type Snapshot, type Intent } from './prDecision'

const props=defineProps<{prId:string;revision:string;rowVersion?:string}>()
const {t}=useI18n()
const perm=usePermissionStore()
const allowed=computed(()=>perm.loaded && perm.has('pur-pr:query') && perm.has('pur-pr:approval.read'))
const withdrawRight=computed(()=>perm.has('pur-pr:withdraw'))
const snapshot=ref<Snapshot>()
const pending=ref<Intent>()
const busy=ref(false),canEnd=ref(false)
const reason=ref(''), notice=ref('')
const uncertain='结果未明，请查回原编号。'
const mismatch='无法核实审批资料，请刷新申请或联系审批负责人。'
const lockedOut='另一窗口正在办理。可以查回原结果，稍后再清除编号。'
const unavailable='浏览器存储不可用，请启用本地存储后重试。'
const mayWithdraw=computed(()=>withdrawRight.value && snapshot.value?.view.actions.includes('WITHDRAW') &&
  ['RUNNING','SUSPENDED','RETURNED'].includes(snapshot.value?.subject?.workflowState??''))
const mayVoid=computed(()=>withdrawRight.value && snapshot.value?.view.actions.includes('VOID_ROUND'))
const labels:Record<string,string>={NONE:'无决定',PENDING:'等待决定',NOT_SUBMITTED:'尚未送审',SUBMITTED:'已送审',
  APPROVED_NOT_APPLIED:'已批准，等待应用',APPROVED:'已批准',APPLIED:'已应用',REJECTED:'已驳回',WITHDRAWN:'已撤回',
  GAP:'缺少前序',BLOCKED:'已阻断',CONFLICT:'原件冲突',STALE:'旧版失效',RUNNING:'审批中',SUSPENDED:'已暂停',
  RETURNED:'已退回',UNVERIFIED_LEGACY:'旧审批未经核实'}
const label=(s:string)=>t(labels[s]??'未明')
const cause=(s:string|null)=>reviewReasons[s??'']??({
  POLICY_CHANGED:'审批政策已变更，请核实原政策和当前授权。',APPROVER_AUTHORITY_CHANGED:'实际审批人资格已变更，请联系审批负责人。',
  APPROVAL_SOURCE_MISSING:'审批来源未接入，请联系审批负责人。', ALREADY_DECIDED:'本轮已有决定，请刷新审批进度。',
  INTENT_PAYLOAD_CONFLICT:'原编号已有不同内容，请查回原结果。',WITHDRAW_CONTEXT_UNAVAILABLE:'当前无法撤回，请核实 OA 状态。',
  SUBMISSION_SUPERSEDED:'本轮已被替代或版本已变更，原决定未生效。请刷新申请查看当前轮次。',
  WITHDRAW_FACT_MISMATCH:'撤回原件不一致，未更改申请。请联系审批负责人核对原轮次和撤回记录。',
  WITHDRAWAL_WON:'本地撤回在先，OA 决定未生效。申请已撤回，可修订后重新送审。',
  WITHDRAWN:'申请已撤回，可修订后重新送审。',REJECTED:'申请已驳回，可修订后重新送审。',
  REJECTED_NOT_INDEPENDENT:'办理人不独立，已记录该事实。申请已驳回，可修订后重新送审。',
  ROUND_VOIDED:'本轮已作废，原批准不会生效。请修订后重新送审。',
  BLOCKED_RECEIPT_CHANGED:'阻断原因已变化，请刷新审批进度并重新核对。',NOT_BLOCKED:'当前没有可作废的阻断批准，请刷新审批进度。',
  NOT_FOUND:'当前范围内未找到申请，请核对权限。', TECHNICAL_RETRY:'本次已回滚，可以按原编号重试。'
} as Record<string,string>)[s??'']??'当前无法办理，请核实权限、来源和原审批记录。'
const key=(stamp:string)=>PR_APPROVAL_RECOVERY_PREFIX+stamp+'/'+uuid(props.prId)
let generation=0
type Live=()=>boolean
function saved(stamp:string) {
  try {
    const raw=localStorage.getItem(key(stamp))
    if(raw===null) return
    const p=JSON.parse(raw) as Intent
    if(validIntent(p) && p.stamp===stamp && uuid(p.prId)===uuid(props.prId)) return p
  } catch { throw Error('STORAGE') }
  throw Error('STORAGE')
}
function store(p:Intent|undefined,stamp:string) {
  try {
    if(p) localStorage.setItem(key(stamp),JSON.stringify(p))
    else localStorage.removeItem(key(stamp))
  } catch { throw Error('STORAGE') }
  pending.value=p
  canEnd.value=false
}
function reset() {
  generation++
  snapshot.value=pending.value=undefined
  reason.value=notice.value=''
  busy.value=canEnd.value=false
  if(!allowed.value) return
  try { pending.value=saved(identityStamp()); if(pending.value) notice.value=uncertain }
  catch { notice.value=unavailable }
}
function changed(e:StorageEvent) { if(!e.key || e.key.startsWith(PR_APPROVAL_RECOVERY_PREFIX)) reset() }
watch([()=>props.prId,()=>props.revision,()=>props.rowVersion,allowed,withdrawRight],reset,{immediate:true,flush:'sync'})
onMounted(()=>{window.addEventListener(AUTH_EVENT,reset);window.addEventListener('storage',changed)})
onBeforeUnmount(()=>{generation++;window.removeEventListener(AUTH_EVENT,reset);window.removeEventListener('storage',changed)})
onDeactivated(()=>{generation++;snapshot.value=pending.value=undefined;reason.value=''})
onActivated(reset)
async function run(work:(live:Live,stamp:string)=>Promise<void>) {
  if(busy.value || !allowed.value) return
  const n=++generation
  let stamp:string
  try { stamp=identityStamp() } catch { notice.value=unavailable;return }
  const live=()=>generation===n && identityStamp()===stamp && allowed.value
  busy.value=true
  notice.value=''
  try { await work(live,stamp) }
  catch(e) {
    if(n===generation) {
      snapshot.value=undefined
      notice.value=e instanceof Error && e.message==='STORAGE'?unavailable:
        pending.value?'查询或核对失败，请保留原编号并稍后查回。':mismatch
    }
  } finally { if(generation===n) busy.value=false }
}
async function exclusive(stamp:string,live:Live,work:()=>Promise<void>) {
  if(!navigator.locks?.request){notice.value+=' 浏览器不支持页面锁，请使用支持页面锁的浏览器。';return}
  await navigator.locks.request(key(stamp),{ifAvailable:true},async lock=>{
    if(!live()) return
    if(!lock){notice.value+=' '+lockedOut;return}
    await work()
  })
}
async function read(live:Live,local=false):Promise<Snapshot> {
  const path=root(props.prId)
  const c=await http.get<unknown,Context>(path+'/approval-context',cache).catch(()=>undefined)
  if(!live()) throw Error('LATE')
  if(c && !validApprovalContext(c,props.prId,props.revision,props.rowVersion)) throw Error('MISMATCH')
  const v=await http.get<unknown,ApprovalView>(path+'/approval-view',cache)
  if(!live() || !validView(v,props.prId,props.revision,props.rowVersion) ||
    (c && (!same(c.contentDigest,v.contentDigest) || c.rowVersion!==v.rowVersion))) throw Error('MISMATCH')
  if(!c || !v.submissionId || v.received || v.withdrawing) return {view:v,context:c}
  if(c.round!==v.round) throw Error('MISMATCH')
  try {
    const subject=await readSubject(c,v)
    if(!live()) throw Error('LATE')
    const task=await readTask(subject)
    return {view:v,context:c,subject,task}
  } catch(e) {
    if(!local || !live()) throw e
    notice.value=mismatch
    return {view:v,context:c}
  }
}
function load() {
  snapshot.value=undefined
  reason.value=''
  return run(async live=>{const data=await read(live,true);if(live()) snapshot.value=data})
}
function stable(s:Snapshot) {
  return { ...s,context:s.context?{...s.context,asOf:null}:null,view:{...s.view,asOf:null},task:s.task??null }
}
function success(p:Intent) {
  notice.value=p.kind==='void-round'?'本轮已作废，请刷新申请后修订并重新送审。':
    p.kind==='withdraw'?'已登记撤回，等待 OA 送回决定。':'OA 已登记意见，请刷新核对采购端应用结果。'
  snapshot.value=undefined
  reason.value=''
}
function status(e:unknown) {
  const r=(e as {response?:{status?:number;data?:{code?:string}}})?.response
  return {status:r?.status,code:r?.data?.code}
}
async function transmit(p:Intent,live:Live,retrying=false) {
  if(!validIntent(p) || !live()) throw Error('MISMATCH')
  const intent={...p}
  delete intent.retry
  store(intent,p.stamp)
  if(!same(saved(p.stamp),intent)) throw Error('STORAGE')
  const headers=p.kind==='vote'?{'If-Match':p.tag}:{'If-Match':p.tag,'Idempotency-Key':p.body.commandId}
  const url=p.kind==='vote'?'/oa/tasks/'+uuid(p.taskId)+'/decision':root(p.prId)+'/'+p.kind
  let response:unknown
  try { response=await http.post(url,p.body,{...cache,headers}) }
  catch(e){
    if(!live() || !same(saved(p.stamp),intent)) return
    const r=status(e)
    notice.value=uncertain
    if(!r.status || !r.code) return
    if(r.status===503 && r.code==='TECHNICAL_RETRY'){
      store({...intent,retry:true},p.stamp)
      notice.value=cause(r.code)
    } else if([400,403,404,409,412,422].includes(r.status)) {
      if(!retrying && !['INTENT_PAYLOAD_CONFLICT','COMMAND_PAYLOAD_CONFLICT'].includes(r.code)) store(undefined,p.stamp)
      notice.value=cause(r.code)
      if(r.status===412){
        snapshot.value=undefined
        const updated=await read(live,true).catch(()=>undefined)
        if(live()){snapshot.value=updated;notice.value='版本已变更，请重新核对申请与 OA 任务。'}
      }
      if(r.status===403 || r.status===404 || r.code==='BLOCKED_RECEIPT_CHANGED' || r.code==='NOT_BLOCKED') snapshot.value=undefined
    }
    return
  }
  if(!live() || !same(saved(p.stamp),intent)) return
  if(!(p.kind==='vote'?matchVote(p,response):matchWithdrawal(p,response))){notice.value=uncertain;return}
  store(undefined,p.stamp)
  success(p)
}
function send(action:'withdraw'|'void-round'|'approve'|'reject') {
  const original=snapshot.value
  const comment=reason.value
  if(!original || pending.value || !comment.trim()) return
  return run((live,stamp)=>exclusive(stamp,live,async()=>{
    if(saved(stamp)) { reset();return }
    const next=await read(live)
    if(!live()) return
    if(!same(stable(original),stable(next)) || saved(stamp) || comment!==reason.value) throw Error('MISMATCH')
    const {view,task}=next
    const instanceId=view.instanceId??task?.instanceId
    if(!view.round || !view.submissionId || !instanceId) throw Error('MISMATCH')
    const common={stamp,prId:uuid(props.prId),revision:props.revision,round:view.round,submissionId:view.submissionId,
      instanceId,sent:true as const}
    const commandId=crypto.randomUUID()
    if(action==='withdraw' && mayWithdraw.value) await transmit({...common,kind:'withdraw',body:{commandId,reason:comment},
      tag:'"'+view.rowVersion+'"'},live)
    else if(action==='void-round' && mayVoid.value && view.applicationReceiptRef) await transmit({...common,kind:action,
      body:{commandId,reason:comment,blockedReceiptId:uuid(view.applicationReceiptRef.id)},tag:'"'+view.rowVersion+'"'},live)
    else if((action==='approve' || action==='reject') && task) await transmit({...common,kind:'vote',taskId:task.taskId,tag:'"'+task.taskRowVersion+'"',
      body:{commandId,decision:action,comment,taskRowVersion:task.taskRowVersion,instanceRowVersion:task.instanceRowVersion}},live)
  }))
}
function retry(){
  const p=pending.value
  if(!p?.retry) return
  return run((live,stamp)=>exclusive(stamp,live,async()=>{
    if(p.stamp!==stamp || !same(saved(stamp),p)) throw Error('MISMATCH')
    await transmit(p,live,true)
  }))
}
async function lookup(p:Intent){
  const value=await http.get<unknown,{kind:string;result:unknown}>(query(p),cache)
  if(p.kind==='vote' && matchVote(p,value)) return true
  if(p.kind!=='vote' && value?.kind==='COMMAND') {
    if(matchWithdrawal(p,value.result)) return true
    if(missing(p,value.result)) return false
  }
  throw Error('MISMATCH')
}
async function inspect(p:Intent){
  try {
    const checked=await http.post<unknown,unknown>(root(p.prId)+'/commands/'+p.body.commandId+'/check',p.body,
      {...cache,headers:{'If-Match':p.tag}})
    if(matchWithdrawal(p,checked)) return 'found'
    if(same(checked,{commandId:p.body.commandId,prId:p.prId,outcome:'NOT_OBSERVED',provesNoEffect:false,
      eligibility:'UNDETERMINED',request:p.body,ifMatch:p.tag})) return 'retry'
  } catch(e) {
    const r=status(e)
    if((r.status===412 && r.code==='VERSION_CHANGED') ||
      (r.status===409 && (p.kind==='withdraw' && r.code==='ALREADY_DECIDED' ||
        p.kind==='void-round' && r.code==='BLOCKED_RECEIPT_CHANGED'))) return 'end'
    throw e
  }
  throw Error('MISMATCH')
}
function recover(end:boolean) {
  const p=pending.value
  if(!p) return
  return run(async(live,stamp)=>{
    if(stamp!==p.stamp || !same(saved(stamp),p)) throw Error('MISMATCH')
    let found=false
    try { found=await lookup(p) }
    catch(e) {
      if(!live() || p.kind!=='vote' || status(e).status!==404) throw e
      if(!end){canEnd.value=true;notice.value='未查到决定。可使用 OA 原编号核实并关闭迟到请求。';return}
    }
    if(!live()) return
    if(found) success(p)
    await exclusive(stamp,live,async()=>{
      if(!same(saved(stamp),p)) throw Error('MISMATCH')
      if(found){store(undefined,stamp);return}
      if(p.kind==='vote'){
        if(!end) return
        const r=await http.post<unknown,{commandId:string;state:string;result:unknown}>('/oa/tasks/'+p.taskId+'/decision-commands/'+p.body.commandId+'/close',{},cache)
        if(!live() || uuid(r.commandId)!==uuid(p.body.commandId) || !same(saved(stamp),p)) return
        if(r.state==='COMPLETED' && matchVote(p,r.result)) success(p)
        else if(r.state==='CLOSED' && r.result==null) notice.value='OA 已关闭原编号，请重新核对任务。'
        else throw Error('MISMATCH')
        store(undefined,stamp)
        return
      }
      const state=await inspect(p)
      if(!live() || !same(saved(stamp),p)) return
      if(state==='found'){store(undefined,stamp);success(p);return}
      if(state==='end' && end){
        const late=await lookup(p)
        if(!live() || !same(saved(stamp),p)) return
        store(undefined,stamp)
        if(late) success(p)
        else notice.value='原版本已失效且未查到登记，请刷新申请。'
      } else {
        store({...p,retry:state==='retry'},stamp)
        canEnd.value=state==='end'
        notice.value=canEnd.value?'原版本已失效。可再次核实并结束。':'未观察到登记，仅可按原编号和原文重试。'
      }
    })
  })
}
</script>

<style scoped>
.approval { margin-block: 1rem; padding-block: .75rem; border-block: 1px solid var(--el-border-color-light) }
dl,.buttons { display:flex; flex-wrap:wrap; gap:16px; align-items:center }
dt { color:var(--el-text-color-secondary); font-size:.875rem }
dd { margin:4px 0 0; font-weight:600 }
.buttons { margin-top:12px; overflow-wrap:anywhere }
input,button { padding:.4rem .7rem }
</style>
