import http from '@/api/http'
import { same, uuid, type Context } from './prRevision'
import type { SourceRef } from '@/api/pur/prSources'

export type ApprovalView = Pick<Context,'prId'|'rowVersion'|'businessRevision'|'contentDigest'|'asOf'|'actions'> & {
  submissionId:string|null; round:string|null; instanceId:string|null; decision:string; decisionRef:SourceRef|null
  received:boolean; application:string; applicationReceiptRef:SourceRef|null; outcomeCode:string|null; withdrawing:boolean
}
type Task = { taskId:string; instanceId:string; taskStatus:number; instanceStatus:number; taskRowVersion:string; instanceRowVersion:string }
type Subject = {
  subject:Context['oaSubjectQuery'] & Pick<Context,'businessRevision'|'contentDigest'>
  policy:{ ref:SourceRef; version:string; digest:Context['policyDigest'] }
  submissionId:string|null; roundId:string|null; instanceId:string|null; myTask:Task|null; workflowState:string
}
export type Snapshot = { view:ApprovalView; context?:Context; subject?:Subject; task?:Task }
type WithdrawBody = { commandId:string; reason:string }
type VoidBody = WithdrawBody & { blockedReceiptId:string }
type VoteBody = { commandId:string; decision:'approve'|'reject'; comment:string; taskRowVersion:string; instanceRowVersion:string }
export type Intent = { stamp:string; prId:string; revision:string; round:string; submissionId:string; instanceId:string
  tag:string; sent:true; retry?:boolean } & ({ kind:'withdraw'; body:WithdrawBody } | { kind:'void-round'; body:VoidBody }
    | { kind:'vote'; taskId:string; body:VoteBody })
type Withdrawal = { commandId:string; prId:string; outcome:string; replayed:boolean; effect:string; submissionId:string
  instanceId:string; round:string; outboxId:string; ifMatch:string; request:WithdrawBody|VoidBody; errorCode:null; recordedAt:string
  queryRef:string; resource:{ kind:string; id:string; businessRevision:string; rowVersion:string } }
type Decision = { commandId:string; state:string; result:{ voteId:string; decisionId:string|null; task:Task }; queryRef:string }

export const cache = { handleErrorLocally:true, transformResponse:[(data:unknown,headers:Record<string,string>)=>{
  if(!/(^|,)\s*no-store\s*(,|$)/i.test(headers?.['cache-control']??'')) throw new Error('NO_STORE_REQUIRED')
  return typeof data==='string' ? JSON.parse(data) : data
}] }
const own=(o:object,keys:string[])=>!!o && keys.every(k=>Object.hasOwn(o,k))
const text=(s:unknown)=>typeof s==='string' && !!s.trim()
const seq=(s:string)=>text(s) && /^[1-9]\d{0,18}$/.test(s)
const rv=(s:string)=>text(s) && /^[A-Za-z0-9+/]{10}[AEIMQUYcgkosw048]=$/.test(s)
const instant=(s:string)=>text(s) && Number.isFinite(Date.parse(s))
const digest=(d:Context['contentDigest'])=>own(d,['algorithm','canonicalizationVersion','value']) &&
  d.algorithm==='sha256' && d.canonicalizationVersion==='PUR-PR-JCS-1' && /^[a-f0-9]{64}$/.test(d.value)
const refOk=(r:SourceRef,owner:string)=>own(r,['owner','id','version']) && r.owner===owner && !!uuid(r.id) && text(r.version)
const taskOk=(t:Task)=>own(t,['taskId','instanceId','taskStatus','instanceStatus','taskRowVersion','instanceRowVersion'])
  && !!uuid(t.taskId) && !!uuid(t.instanceId) && Number.isInteger(t.taskStatus) && Number.isInteger(t.instanceStatus)
  && rv(t.taskRowVersion) && rv(t.instanceRowVersion)
export const root=(pr:string)=>'/pur/pr/v1/requests/'+uuid(pr)
export function validApprovalContext(c:Context,pr:string,revision:string,version?:string) {
  return !!uuid(pr) && seq(revision) && own(c,['prId','businessRevision','rowVersion','round','asOf','actions','policyLocator'])
    && uuid(c.prId)===uuid(pr) && c.businessRevision===revision && rv(c.rowVersion) && (!version || version===c.rowVersion)
    && digest(c.contentDigest) && seq(c.round) && instant(c.asOf) && Array.isArray(c.actions) && c.actions.every(x=>x==='SUBMIT')
    && refOk(c.policyRef,'Main Procurement Policy') && uuid(c.policyRef.id)===uuid(c.policyLocator) && digest(c.policyDigest)
    && same(c.oaSubjectQuery,{businessOwner:'MainProcurement',bizType:'PUR_PR',subjectKind:'PURCHASE_REQUEST_APPROVAL',subjectId:pr})
}
export function validView(v:ApprovalView,pr:string,revision:string,version?:string) {
  if(!own(v,['prId','businessRevision','rowVersion','contentDigest','submissionId','round','instanceId','decision','decisionRef',
    'received','application','applicationReceiptRef','outcomeCode','withdrawing','actions','asOf']) || !uuid(pr)
    || uuid(v.prId)!==uuid(pr) || !seq(revision) || v.businessRevision!==revision || !rv(v.rowVersion)
    || (version && v.rowVersion!==version) || !digest(v.contentDigest) || !instant(v.asOf)
    || typeof v.received!=='boolean' || typeof v.withdrawing!=='boolean' || !Array.isArray(v.actions)
    || v.actions.length>1 || !v.actions.every(x=>x==='WITHDRAW' || x==='VOID_ROUND')
    || (v.outcomeCode!==null && !text(v.outcomeCode))) return false
  if(!['NONE','PENDING','APPROVED','REJECTED','WITHDRAWN','GAP','CONFLICT','UNVERIFIED_LEGACY','UNKNOWN'].includes(v.decision)
    || !['NOT_SUBMITTED','SUBMITTED','APPROVED_NOT_APPLIED','APPLIED','REJECTED','WITHDRAWN','STALE','BLOCKED','GAP','CONFLICT','UNKNOWN'].includes(v.application)) return false
  if(v.submissionId===null) return v.round===null && v.instanceId===null && !v.received && !v.withdrawing &&
    v.application==='NOT_SUBMITTED' && v.decisionRef===null && v.applicationReceiptRef===null && !v.actions.length
  if(!uuid(v.submissionId) || !v.round || !seq(v.round) || (v.instanceId!==null && !uuid(v.instanceId))) return false
  if(v.decisionRef!==null && !refOk(v.decisionRef,'Main Workflow')) return false
  if(v.applicationReceiptRef!==null && (!refOk(v.applicationReceiptRef,'MainProcurement') || !seq(v.applicationReceiptRef.version))) return false
  if(v.received && (!uuid(v.instanceId) || (!v.decisionRef && v.decision!=='GAP'))) return false
  if(['APPLIED','WITHDRAWN','REJECTED','STALE','BLOCKED','CONFLICT'].includes(v.application)
    && (!v.received || !v.applicationReceiptRef || !v.outcomeCode)) return false
  if(v.application==='APPLIED' && v.decision!=='APPROVED') return false
  if(v.actions.includes('VOID_ROUND')) return !v.withdrawing && v.decision==='APPROVED' && v.application==='BLOCKED'
  return !v.actions.length || (!!uuid(v.instanceId) && !v.withdrawing && !v.received && v.application==='SUBMITTED')
}
export async function readSubject(c:Context,view?:ApprovalView) {
  const s=await http.get<unknown,Subject>('/oa/app/v2/subject-view',{...cache,params:c.oaSubjectQuery})
  if(!own(s,['subject','policy','submissionId','instanceId','roundId','myTask','workflowState']) ||
    !same(s.subject,{...c.oaSubjectQuery,businessRevision:c.businessRevision,contentDigest:c.contentDigest}) ||
    !same(s.policy,{ref:c.policyRef,version:c.policyRef.version,digest:c.policyDigest}) || !text(s.workflowState)) throw Error('MISMATCH')
  if(view) {
    if(uuid(s.submissionId)!==uuid(view.submissionId) || !uuid(s.submissionId) || s.roundId!==view.round ||
      !uuid(s.instanceId) || (view.instanceId!==null && uuid(s.instanceId)!==uuid(view.instanceId))) throw Error('MISMATCH')
  } else if(s.myTask!==null || (s.submissionId===null ? s.instanceId!==null || s.roundId!==null || s.workflowState!=='NONE' :
    !uuid(s.submissionId) || !s.roundId || !seq(s.roundId) || BigInt(s.roundId)>=BigInt(c.round) ||
      !['REJECTED','WITHDRAWN'].includes(s.workflowState))) throw Error('MISMATCH')
  return s
}
export async function readTask(s:Subject) {
  if(s.myTask===null) return
  if(!taskOk(s.myTask) || uuid(s.instanceId)!==uuid(s.myTask.instanceId) || s.workflowState!=='RUNNING'
    || s.myTask.taskStatus!==0 || s.myTask.instanceStatus!==0) throw Error('MISMATCH')
  const task=await http.get<unknown,Task>('/oa/app/v2/submissions/'+uuid(s.submissionId)+'/my-task',cache)
  if(!taskOk(task) || !same(task,s.myTask)) throw Error('MISMATCH')
  return task
}
export function validIntent(p:Intent) {
  if(!own(p,['kind','stamp','prId','revision','round','submissionId','instanceId','tag','sent','body'])
    || !text(p.stamp) || !uuid(p.prId) || !seq(p.revision) || !seq(p.round) || !uuid(p.submissionId) || !uuid(p.instanceId)
    || !text(p.tag) || !p.tag.startsWith('"') || !p.tag.endsWith('"') || !rv(p.tag.slice(1,-1)) || p.sent!==true
    || !own(p.body,['commandId']) || !uuid(p.body.commandId)) return false
  if(p.kind==='withdraw' || p.kind==='void-round') return own(p.body,['reason']) && text(p.body.reason) && p.body.reason.length<=500
    && (p.kind==='withdraw' ? !Object.hasOwn(p.body,'blockedReceiptId') :
      own(p.body,['blockedReceiptId']) && !!uuid(p.body.blockedReceiptId))
  return p.kind==='vote' && own(p,['taskId']) && !!uuid(p.taskId)
    && own(p.body,['decision','comment','taskRowVersion','instanceRowVersion']) && ['approve','reject'].includes(p.body.decision)
    && text(p.body.comment) && rv(p.body.taskRowVersion) && rv(p.body.instanceRowVersion) && p.tag==='"'+p.body.taskRowVersion+'"'
}
export function matchWithdrawal(p:Intent,value:unknown) {
  const r=value as Withdrawal
  if(!validIntent(p) || p.kind==='vote') return false
  const voiding=p.kind==='void-round'
  return own(r,['commandId','prId','outcome','replayed','effect','submissionId',
    'instanceId','round','outboxId','ifMatch','request','errorCode','recordedAt','queryRef','resource']) &&
    uuid(r.commandId)===uuid(p.body.commandId) && uuid(r.prId)===uuid(p.prId) && r.outcome===(voiding?'SUCCEEDED':'PENDING') &&
    typeof r.replayed==='boolean' && r.effect===(voiding?'PR_ROUND_VOIDED':'PR_WITHDRAW_REQUESTED') &&
    uuid(r.submissionId)===uuid(p.submissionId) &&
    uuid(r.instanceId)===uuid(p.instanceId) && r.round===p.round && !!uuid(r.outboxId) && r.ifMatch===p.tag &&
    same(r.request,p.body) && r.errorCode===null && instant(r.recordedAt) && r.queryRef==='/api'+query(p) &&
    own(r.resource,['kind','id','businessRevision','rowVersion']) && r.resource.kind==='REQUEST' && uuid(r.resource.id)===uuid(p.prId)
    && r.resource.businessRevision===p.revision && rv(r.resource.rowVersion) && '"'+r.resource.rowVersion+'"'!==p.tag
}
export function matchVote(p:Intent,value:unknown) {
  const r=value as Decision
  return validIntent(p) && p.kind==='vote' && own(r,['commandId','state','result','queryRef']) &&
    uuid(r.commandId)===uuid(p.body.commandId) && r.state==='COMPLETED' && r.queryRef==='/api'+query(p) &&
    own(r.result,['voteId','decisionId','task']) && !!uuid(r.result.voteId) &&
    (r.result.decisionId===null || !!uuid(r.result.decisionId)) && taskOk(r.result.task) &&
    uuid(r.result.task.taskId)===uuid(p.taskId) && uuid(r.result.task.instanceId)===uuid(p.instanceId) &&
    r.result.task.taskStatus===(p.body.decision==='approve'?1:2) && r.result.task.instanceStatus>=0 && r.result.task.instanceStatus<=5
}
export const query=(p:Intent)=>p.kind==='vote' ? '/oa/tasks/decision-commands/'+uuid(p.body.commandId) :
  '/pur/pr/v1/commands/'+uuid(p.body.commandId)+'?prId='+uuid(p.prId)
export function missing(p:Intent,value:unknown) {
  const m=value as {commandId:string;outcome:string;replayed:boolean;effect:string;resource:null;errorCode:string;
    recordedAt:string;queryRef:string;provesNoEffect:boolean}
  return validIntent(p) && own(m,['commandId','outcome','replayed','effect','resource','errorCode','recordedAt','queryRef','provesNoEffect'])
    && uuid(m.commandId)===uuid(p.body.commandId) && m.outcome==='NOT_OBSERVED' && m.replayed===false &&
    m.effect==='NONE_OBSERVED' && m.resource===null && m.errorCode==='NOT_OBSERVED' && instant(m.recordedAt) &&
    m.queryRef==='/api'+query(p) && m.provesNoEffect===false
}
