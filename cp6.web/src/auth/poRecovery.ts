import { shallowRef } from 'vue'
import { AUTH_EVENT, identityStamp } from './identity'
import { purchaseId as uuid } from './purchaseId'
import { commercialOrders, poActions, poActionPath, type PoAction } from '@/api/pur/commercialOrders'

export interface PoIntent {
  stamp:string; key:string; target:string; action:PoAction; raw:string; requestHash:string; attempt:number; state:'UNKNOWN'|'ROLLED_BACK'; revision?:string; fenceKey?:string
}
const storage='cp6-pur-po-commands-v1'
export const poPending=shallowRef<PoIntent | null>(null)
interface DraftScope { generation: number }

let owner:string | undefined
let identityVersion=0
let requestVersion=0
let draftBinding: { scope: DraftScope; intent: PoIntent } | undefined
const field=(value:unknown,key:string):unknown => value!==null && typeof value==='object' && Object.hasOwn(value,key)
  ? (value as Record<string,unknown>)[key] : undefined
const textField=(value:unknown,key:string) => {
  const data=field(value,key)
  return typeof data==='string' && data.trim()!=='' ? data : undefined
}
function valid(value:unknown):value is PoIntent {
  const attempt=field(value,'attempt')
  const action=textField(value,'action')
  return !!(textField(value,'stamp') && uuid(textField(value,'key')) && uuid(textField(value,'target')) &&
    action && Object.hasOwn(poActions,action) && (action!=='release' || uuid(textField(value,'revision'))) &&
    textField(value,'raw') && /^[0-9a-f]{64}$/.test(textField(value,'requestHash')??'') && typeof attempt==='number' &&
    Number.isFinite(attempt) && Number.isSafeInteger(attempt) && attempt>0 &&
    (!Object.hasOwn(value as object,'fenceKey') || uuid(textField(value,'fenceKey'))) && ['UNKNOWN','ROLLED_BACK'].includes(textField(value,'state') ?? ''))
}
function readRecord():PoIntent|null {
  let value:unknown
  try { value=JSON.parse(sessionStorage.getItem(storage) ?? 'null') } catch { return null }
  return valid(value) ? value:null
}
function stored():PoIntent|null {
  const value=readRecord()
  return value?.stamp===identityStamp()?value:null
}
function equalIntent(left:unknown,right:unknown) {
  return valid(left) && valid(right) && left.stamp===right.stamp && uuid(left.key)===uuid(right.key) &&
    uuid(left.target)===uuid(right.target) && left.action===right.action && left.raw===right.raw &&
    left.requestHash===right.requestHash && left.attempt===right.attempt && left.state===right.state &&
    (left.action!=='release' || uuid(left.revision)===uuid(right.revision)) &&
    (!left.fenceKey && !right.fenceKey || !!left.fenceKey && !!right.fenceKey && uuid(left.fenceKey)===uuid(right.fenceKey))
}
export function syncPoIdentity() {
  const stamp=identityStamp()
  if(owner!==stamp) {
    const previous=readRecord()
    if(previous && previous.stamp!==stamp && equalIntent(previous,readRecord())) sessionStorage.removeItem(storage)
    owner=stamp
    identityVersion++
    requestVersion++
    draftBinding=undefined
    poPending.value=stored()
  }
  return stamp
}
function draftOf(intent:PoIntent|null) {
  return draftBinding && equalIntent(draftBinding.intent,intent) ? draftBinding.scope : undefined
}
function replace(expected:PoIntent|null,next:PoIntent|null,scope=draftOf(expected)) {
  const value=stored()
  if(expected ? !equalIntent(expected,value) : value!==null) { poPending.value=value; return false }
  if(next) {
    if(next.stamp!==identityStamp()) return false
    sessionStorage.setItem(storage,JSON.stringify(next))
  } else sessionStorage.removeItem(storage)
  draftBinding=next && scope ? { scope, intent:next } : undefined
  poPending.value=next
  return true
}
function invalidatePoDraft(scope:DraftScope) {
  syncPoIdentity()
  scope.generation++
  // 只使用本草稿登记的原尝试作为比对值，当前共享记录可能属于另一个面板。
  if(draftBinding?.scope===scope && draftBinding.intent.state==='ROLLED_BACK' && draftBinding.intent.action!=='work')
    replace(draftBinding.intent,null)
}
export function matchesPoReceipt(intent:unknown,reply:unknown) {
  if(!valid(intent)) return false
  const command=uuid(textField(reply,'commandId'))
  const target=uuid(textField(reply,'targetId'))
  const order=uuid(textField(reply,'poId'))
  const effect=textField(reply,'effect')
  const resource=field(reply,'resource')
  const resourceId=uuid(textField(resource,'id'))
  const definition=poActions[intent.action]
  if(intent.action==='create' && effect==='PO_CREATION_FENCED') {
    let request:unknown
    try {request=JSON.parse(intent.raw)} catch {return false}
    const hash=textField(request,'manifestHash'), data=field(reply,'data'), fence=field(data,'fence')
    const generation=textField(data,'generation'),ref=field(fence,'ref')
    const paths=field(fence,'coveredPaths'),grants=field(fence,'shareGrantRefs')
    const lines=field(data,'poLines'),effects=field(data,'possibleEffects')
    return !!(hash && /^[0-9a-f]{64}$/.test(hash) && generation && /^[1-9][0-9]*$/.test(generation) &&
      command===uuid(intent.key) && target===uuid(intent.target) && uuid(textField(request,'canonicalGroupKey'))===target &&
      textField(reply,'requestHash')===intent.requestHash && textField(reply,'outcome')==='CANCELLED_NO_EFFECT' &&
      resourceId===target && textField(resource,'kind')==='GROUP' && textField(resource,'businessRevision')===generation &&
      textField(resource,'version')===generation && uuid(textField(data,'canonicalGroupKey'))===target && textField(data,'manifestHash')===hash &&
      textField(data,'outcome')==='CANCELLED_NO_EFFECT' && field(data,'terminal')===true && field(data,'completeForManifest')===true &&
      textField(fence,'terminal')==='CANCELLED_NO_EFFECT' && textField(fence,'generation')===generation &&
      uuid(textField(fence,'canonicalGroupKey'))===target && textField(fence,'manifestHash')===hash && textField(fence,'closedThrough') &&
      textField(ref,'owner')==='PUR-PO' && uuid(textField(ref,'id')) && textField(ref,'version') &&
      Array.isArray(lines) && !lines.length && Array.isArray(effects) && !effects.length &&
      Array.isArray(paths) && paths.length===1 && paths[0]==='/api/pur/po/v1/'+poActionPath('create',intent.target) &&
      Array.isArray(grants) && grants.length>0 && grants.every(g=>textField(g,'owner') && textField(g,'id') && textField(g,'version')))
  }
  const blocked=intent.action==='confirm' && effect==='CONFIRMATION_BLOCKED'
    || intent.action==='work' && textField(field(reply,'data'),'phase')==='REJECTED'
  if(blocked && !(intent.action==='work'?['PO_QUANTITY_CHANGED']:['PO_DELIVERY_CONFLICT','PO_DELIVERY_UNRESOLVED'])
    .includes(textField(reply,'errorCode')??''))return false
  if(!command || command!==uuid(intent.key) || !target || target!==uuid(intent.target) ||
      !resourceId || !effect || textField(reply,'requestHash')!==intent.requestHash || textField(reply,'outcome')!==(blocked?'REJECTED':'SUCCEEDED') ||
      textField(resource,'kind')!==definition.kind || !textField(resource,'version') || !textField(resource,'businessRevision') ||
      !(definition.effects as readonly string[]).includes(effect)) return false
  if(intent.action==='release' && uuid(intent.revision)!==resourceId) return false
  if(intent.action==='work') {
    let input:unknown
    try { input=JSON.parse(intent.raw) } catch { return false }
    const data=field(reply,'data')
    const phase=textField(data,'phase'), kind=textField(input,'kind'), operation=textField(input,'operation')
    const revision=uuid(textField(input,'revisionId'))
    if (!phase || !kind || !operation || !revision || !['START','RESUME','ABANDON'].includes(operation) ||
        !['CANCEL','CHANGE','DELAY','RECEIVING_CLOSE','PROCUREMENT_CLOSE'].includes(kind) ||
        !['AWAITING_APPROVAL','REQUESTED','DRAINING','UNKNOWN','SUCCEEDED','CLEANUP_PENDING','REJECTED','ABANDONED'].includes(phase)) return false
    if (phase==='SUCCEEDED' && !uuid(textField(data,'applicationId'))) return false
    return order===target && resourceId===uuid(textField(input,'workId')) && resourceId===uuid(textField(data,'workId')) &&
      revision===uuid(textField(data,'revisionId')) && textField(data,'kind')===kind && textField(data,'operation')===operation &&
      textField(resource,'version')===textField(data,'version') && /^[1-9][0-9]*$/.test(textField(resource,'businessRevision')!) &&
      textField(data,'outcome')===(phase==='SUCCEEDED'?'APPLIED':'NOT_APPLIED')
  }
  if(definition.kind==='PREPARATION') return intent.action==='prepare'?command===target:resourceId===target
  if(!order) return false
  return definition.kind==='ORDER' ? order===resourceId : order===target
}
export function poError(error:unknown) {
  const response=field(error,'response')
  return textField(field(response,'data'),'code') ?? (error instanceof Error?error.message:'PO_OUTCOME_UNKNOWN')
}
class RecordedDecision extends Error {}
// 履约只允许全新意图或已确认回滚的同体意图发起写入。查原键、网络错误和未约定的响应都不能解除待核。
const workRejections = new Map<number,readonly string[]>([
  [400,['PO_COMMAND_KEY_REQUIRED','PO_INVALID_INPUT','RFQ_INVALID_INPUT','RFQ_INVALID_DECIMAL','PO_WORK_SCOPE_INVALID']],
  [409,['PO_WORK_SCOPE_INVALID','PO_WORK_HELD_OR_DISPUTED','PO_WORK_VERSION_CONFLICT','PO_REVISION_CONFLICT',
    'PO_WORK_ALREADY_APPLIED','PO_WORK_CLOSED','PO_QUANTITY_CHANGED','PO_RECEIVING_NOT_CLOSED','PO_WORK_PROOF_CONFLICT',
    'PO_PROOF_CHANGED','PO_TRANSFER_MISMATCH','PO_EVIDENCE_SUPERSEDED','PO_ACK_SUPERSEDED','PO_SOURCE_UNPROVEN',
    'PO_GR_SCOPE_UNPROVEN','PO_SOURCE_CONFLICT','PO_SUPPLY_PREDECESSOR_UNPROVEN','PO_RECEIPT_TIME_AMBIGUOUS']],
  [422,['RFQ_INVALID_DECIMAL','PO_TRANSFER_MISMATCH']],
  [503,['TECHNICAL_RETRY','PO_OWNER_ATOMICITY_UNAVAILABLE','PO_WRITE_CATALOG_UNPROVEN','AUTHORITY_FENCE_UNAVAILABLE']],
])
export const localPoFence=(a:PoAction)=>['prepare','editPreparation','validatePreparation','approval','acknowledge'].includes(a)
function matchesFence(saved:PoIntent,reply:unknown) {
  if(!valid(saved) || !uuid(saved.fenceKey) || !localPoFence(saved.action))return false
  const global=saved.action==='prepare' || saved.action==='approval'
  return uuid(textField(reply,'commandId'))===uuid(saved.key) && uuid(textField(reply,'fenceCommandId'))===uuid(saved.fenceKey) &&
    textField(reply,'requestHash')===saved.requestHash && textField(reply,'outcome')==='CANCELLED_NO_EFFECT' &&
    textField(reply,'effect')==='LOCAL_COMMAND_FENCED' && textField(reply,'originalMethod')===(saved.action==='editPreparation'?'PATCH':'POST') &&
    textField(reply,'originalPath')==='/api/pur/po/v1/'+poActionPath(saved.action,saved.target,saved.revision) &&
    (global?field(reply,'targetId')===null:uuid(textField(reply,'targetId'))===uuid(saved.target))
}
async function perform(scope:DraftScope,saved:PoIntent,read:boolean,fence=false) {
  const request=++requestVersion
  const draft=scope.generation
  const current=()=>identityStamp()===saved.stamp && request===requestVersion && draft===scope.generation && equalIntent(saved,stored())
  try {
    const path=poActionPath(saved.action,saved.target,saved.revision)
    const method=saved.action==='editPreparation'?'PATCH':'POST'
    const result=fence ? await commercialOrders.send('commands/'+saved.key+'/fence-unobserved',saved.fenceKey!,JSON.stringify({
      originalMethod:method,originalPath:'/api/pur/po/v1/'+path,originalRequestHash:saved.requestHash}),'POST') :
      read ? await commercialOrders.original(saved.key) : await commercialOrders.send(path,saved.key,saved.raw,method)
    if(!current()) return
    if(matchesFence(saved,result) && replace(saved,null))throw new RecordedDecision('PO_FENCED_NO_EFFECT')
    if(!matchesPoReceipt(saved,result)) throw new Error('PO_RECEIPT_MISMATCH')
    if(replace(saved,null)) {
      if(textField(result,'effect')==='PO_CREATION_FENCED') throw new RecordedDecision('PO_CREATION_FENCED')
      if(textField(result,'outcome')==='REJECTED') throw new RecordedDecision('PO_RECORDED_'+textField(result,'errorCode'))
      return poActions[saved.action].kind==='PREPARATION'?uuid(textField(field(result,'resource'),'id')):uuid(textField(result,'poId'))
    }
  } catch(error) {
    if(error instanceof RecordedDecision) throw error
    if(!current()) return
    const response=field(error,'response')
    const status=field(response,'status')
    if(saved.action==='work') {
      const rejection=textField(field(response,'data'),'code')
      if(!read && !fence && typeof status==='number' && rejection) {
        if(status===404 && rejection==='PO_NOT_FOUND') replace(saved,null)
        else if(workRejections.get(status)?.includes(rejection)) replace(saved,{...saved,state:'ROLLED_BACK'})
      }
      throw error
    }
    const code=poError(error)
    if(!read && !fence && (code==='TECHNICAL_RETRY' || typeof status==='number' && [400,409,412,422].includes(status) && code!=='PO_COMMAND_CONTENT_CONFLICT'))
      replace(saved,{...saved,state:'ROLLED_BACK'})
    throw error
  }
}
async function submitPo(scope:DraftScope,action:PoAction,target:string,raw:string,revisionId?:string) {
  const stamp=syncPoIdentity()
  const id=uuid(target)
  if(!stamp || !id || !raw.trim()) throw new Error('PO_INVALID_INPUT')
  const generation=scope.generation
  const identity=identityVersion
  const revision=action==='release'?uuid(revisionId):undefined
  const path=poActionPath(action,id,revision)
  const method=action==='editPreparation'?'PATCH':'POST'
  const digest=await crypto.subtle.digest('SHA-256',new TextEncoder().encode(method+'\n/api/pur/po/v1/'+path+'\n'+raw))
  if(generation!==scope.generation || identity!==identityVersion || identityStamp()!==stamp)return
  const requestHash=Array.from(new Uint8Array(digest),n=>n.toString(16).padStart(2,'0')).join('')
  const old=stored()
  const existingScope=draftOf(old)
  if(old?.state==='UNKNOWN' || existingScope && existingScope!==scope ||
     old && old.action!==action && (old.action==='work' || action==='work')) throw new Error('PO_RESOLVE_ORIGINAL')
  const same=old && old.action===action && uuid(old.target)===id && old.raw===raw && old.requestHash===requestHash
  const key=same?old.key:action==='prepare'?id:crypto.randomUUID()
  const next:PoIntent={stamp,action,target:id,raw,requestHash,revision,key,attempt:same?old.attempt+1:1,state:'UNKNOWN'}
  if(replace(old,next,scope)) return perform(scope,next,false)
}
async function recoverPo(scope:DraftScope,saved:PoIntent) {
  syncPoIdentity()
  if(equalIntent(stored(),saved)) return perform(scope,saved,true)
}
async function retryPo(scope:DraftScope,saved:PoIntent) {
  syncPoIdentity()
  if(saved.state!=='ROLLED_BACK') return
  const next:PoIntent={...saved,attempt:saved.attempt+1,state:'UNKNOWN'}
  if(replace(saved,next,draftOf(saved)??scope)) return perform(scope,next,false)
}
async function fencePo(scope:DraftScope,saved:PoIntent) {
  syncPoIdentity()
  if(saved.state!=='UNKNOWN' || !localPoFence(saved.action) || !equalIntent(stored(),saved))return
  const next={...saved,fenceKey:saved.fenceKey??crypto.randomUUID(),attempt:saved.attempt+1}
  if(replace(saved,next))return perform(scope,next,false,true)
}

export function createPoDraft() {
  const scope:DraftScope={generation:0}
  return {
    invalidate:()=>invalidatePoDraft(scope),
    editRolledBack:(saved:PoIntent)=>{
      syncPoIdentity()
      if(saved.state!=='ROLLED_BACK' || saved.action!=='work' || !equalIntent(saved,stored())) return false
      const binding=draftOf(saved)
      if(binding && binding!==scope) return false
      scope.generation++
      return replace(saved,null)
    },
    dispose:()=>{
      invalidatePoDraft(scope)
      if(draftBinding?.scope===scope) draftBinding=undefined
    },
    submit:(action:PoAction,target:string,raw:string,revisionId?:string)=>submitPo(scope,action,target,raw,revisionId),
    query:(saved:PoIntent)=>recoverPo(scope,saved),
    retry:(saved:PoIntent)=>retryPo(scope,saved),
    fence:(saved:PoIntent)=>fencePo(scope,saved),
    canResume:(saved:PoIntent)=>{
      const binding=draftOf(saved)
      return !binding || binding===scope
    },
  }
}
if(typeof window!=='undefined') window.addEventListener(AUTH_EVENT,syncPoIdentity)
