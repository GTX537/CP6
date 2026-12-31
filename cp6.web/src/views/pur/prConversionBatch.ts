import type { ConversionBatch, ConversionGroup, ConversionOriginal, ConversionPreview, ConversionResume, ConversionStart, VisibleConversions } from '@/api/pur/prConversion'
import type { SourceRef } from '@/api/pur/prSources'
import { same, uuid } from './prRevision'
import { validGrant } from './prConversion'

export type StoredCommand={stamp:string;pr:string;group:string|null;sent:true;grants:string[];body:ConversionStart|ConversionResume;rolledBack?:true}
const has=(v:object,keys:string[])=>!!v && keys.every(k=>Object.hasOwn(v,k))
const dense=(v:unknown)=>Array.isArray(v) && Array.from(v.keys()).every(i=>Object.hasOwn(v,i))
const text=(v:unknown)=>typeof v==='string' && !!v.trim() && v===v.trim()
const hash=(v:string)=>text(v) && /^[a-f0-9]{64}$/.test(v)
const date=(v:string)=>text(v) && Number.isFinite(Date.parse(v))
const version=(s:string)=>text(s) && /^[A-Za-z0-9+/]{10}[AEIMQUYcgkosw048]=$/.test(s)
const ref=(r:SourceRef,owner:string)=>has(r,['owner','id','version']) && r.owner===owner && text(r.id) && text(r.version)
const digest=(d:ConversionBatch['manifestDigest'])=>has(d,['algorithm','canonicalizationVersion','value'])
  && d.algorithm==='sha256' && d.canonicalizationVersion==='PUR-PR-JCS-1' && hash(d.value)
export const states:Record<string,string>={DRAFT:'待办理',REGISTERING:'登记准备单',VALIDATING:'核对采购授权',BOUND:'已绑定',
  CLAIMING:'已保护份额',EXECUTING:'正在建单',SUCCEEDED:'已建采购单',REJECTED_NO_EFFECT:'已拒绝，未建单',PENDING:'待办理',
  UNKNOWN:'结果未明',BLOCKED:'需补证',COMPLETE:'全部建单',PARTIAL:'部分建单',FAILED_NO_EFFECT:'全部拒绝，未建单'}
export function validCommand(body:StoredCommand['body'],resume:boolean){
  if(!has(body,['commandId','schema']) || !uuid(body.commandId) || body.schema!=='pur.pr/1.0') return false
  if(resume) return 'expectedGroupRowVersion' in body && has(body,['expectedGroupRowVersion','expectedGroupState','reason'])
    && (!Object.hasOwn(body,'operation') || body.operation==='END_UNCLAIMED')
    && version(body.expectedGroupRowVersion) && text(body.reason) && Object.hasOwn(states,body.expectedGroupState)
  return 'previewToken' in body && has(body,['previewToken','expectedRowVersion','intentDigest']) &&
    !!uuid(body.previewToken) && version(body.expectedRowVersion) && digest(body.intentDigest)
}
export function originalMatches(v:ConversionOriginal,id:string,pr:string,stored?:StoredCommand){
  const r=v?.result
  if(v?.kind!=='COMMAND' || !uuid(id) || !uuid(pr) || !has(r,['commandId','prId','resource','outcome','effect','request',
    'queryRef','recordedAt','replayed','errorCode']) || uuid(r.commandId)!==uuid(id) || uuid(r.prId)!==uuid(pr)
    || r.outcome!=='SUCCEEDED' || r.replayed!==true || r.errorCode!==null || !date(r.recordedAt)
    || r.queryRef!=='/api/pur/pr/v1/commands/'+uuid(id)+'?prId='+uuid(pr) || !r.resource
    || !has(r.resource,['kind','id','businessRevision','rowVersion']) || !uuid(r.resource.id)
    || !/^[1-9]\d*$/.test(r.resource.businessRevision) || r.resource.rowVersion!==null) return false
  const group=r.resource.kind==='CONVERSION_GROUP'
  return (group || r.resource.kind==='CONVERSION_BATCH') && r.effect===r.resource.kind+'_REGISTERED'
    && validCommand(r.request,group) && uuid(r.request.commandId)===uuid(id)
    && (!stored || validCommand(stored.body,group) && same(stored.body,r.request)
      && (group?uuid(stored.group)===uuid(r.resource.id):stored.group===null))
}
function bytes(s:string){return text(s) && /^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$/.test(s)}
export function validGroup(g:ConversionGroup,site:string,previous?:ConversionGroup):boolean{
  if(!has(g,['groupId','provisionalGroupDigest','identityBindingState','canonicalGroupKey','state','rowVersion',
    'preparationId','creationKey','transportSteps','frozen','claimBundleRef','poId','poNo','poLines','possibleEffectGrantRefs',
    'errorCode','queryRef','lastObservedAt']) || !uuid(g.groupId) || !version(g.rowVersion) || !digest(g.provisionalGroupDigest)
    || !Object.hasOwn(states,g.state) || ['COMPLETE','PARTIAL','FAILED_NO_EFFECT'].includes(g.state)
    || !date(g.lastObservedAt) || g.queryRef!=='/api/pur/pr/v1/conversion-groups/'+uuid(g.groupId)
    || !(g.errorCode===null || text(g.errorCode)) || !(g.preparationId===null || uuid(g.preparationId))
    || !dense(g.transportSteps) || g.transportSteps.length!==3 || g.frozen?.kind!=='VALUE') return false
  const f=g.frozen.value
  if(!has(f,['stage','generation','provisionalGroupDigest','commercialPayloadHash','mappingRefs','allocations','siteKey',
    'supplierKey','buyerKey','orderKind','targetCommercialPayloadCanonicalBytesBase64','mappingEvidenceCanonicalBytesBase64'])
    || !digest(f.provisionalGroupDigest) || !same(f.provisionalGroupDigest,g.provisionalGroupDigest) || f.generation!=='1'
    || !text(site) || site!==f.siteKey || !text(f.supplierKey) || !uuid(f.buyerKey) || !['STANDARD','SUBCONTRACT'].includes(f.orderKind)
    || !bytes(f.targetCommercialPayloadCanonicalBytesBase64) || !hash(f.commercialPayloadHash)
    || !dense(f.allocations) || !f.allocations.length || !dense(f.mappingRefs)
    || !dense(f.mappingEvidenceCanonicalBytesBase64) || f.mappingRefs.length!==f.allocations.length
    || f.mappingEvidenceCanonicalBytesBase64.length!==f.allocations.length || !f.mappingEvidenceCanonicalBytesBase64.every(bytes)
    || !f.allocations.every((r,i)=>{
      const b=r?.commercialBasis
      return validGrant(r) && has(b,['supplierKey','buyerKey','siteKey','orderKind','kind','basisRef','selectionRef','targetPayloadHash','mappingRef'])
        && b.supplierKey===f.supplierKey && uuid(b.buyerKey)===uuid(f.buyerKey) && b.siteKey===site && b.orderKind===f.orderKind
        && ['RFQ_QUOTE','PRICE_VERSION','AUTHORIZED_EXCEPTION'].includes(b.kind) && ref(b.basisRef,b.kind)
        && ref(b.selectionRef,'PR_COMMERCIAL_SELECTION') && !!uuid(b.selectionRef.id) && b.targetPayloadHash===f.commercialPayloadHash
        && ref(b.mappingRef,'Main Procurement') && hash(b.mappingRef.id) && same(b.mappingRef,f.mappingRefs[i])
    })) return false
  if(f.stage==='BOUND'){
    if(!has(f,['preparationVersion','authorizedBundleRef','authorizedBundleHash','manifestHash','controlUseRef','contractRef',
      'evidenceMode','poAuthorizedBundleCanonicalBytesBase64']) || g.identityBindingState!=='BOUND' || !uuid(g.preparationId)
      || !uuid(g.creationKey) || uuid(g.creationKey)!==uuid(g.canonicalGroupKey)
      || !text(f.preparationVersion) || !ref(f.authorizedBundleRef,'PO_AUTHORIZED_BUNDLE') || !hash(f.authorizedBundleHash)
      || !hash(f.manifestHash) || !ref(f.controlUseRef,'PO_SOURCE_CONTROL') || !ref(f.contractRef,'PUR-PO')
      || f.contractRef.id!=='PUR-PR' || f.contractRef.version!=='1.1' || !['REAL','DEMO'].includes(f.evidenceMode)
      || !bytes(f.poAuthorizedBundleCanonicalBytesBase64)) return false
  }else if(f.stage!=='PROVISIONAL' || g.identityBindingState!=='UNBOUND' || g.creationKey!==null || g.canonicalGroupKey!==null) return false
  if(!g.transportSteps.every((s,i)=>has(s,['step','transportCommandKey','state','requestHash','queryRef','resultRef','attempt','lastObservedAt'])
    && s.step===['PREPARATION','VALIDATE','CREATE_ORDER'][i] && !!uuid(s.transportCommandKey)
    && ['NOT_SENT','SENT','SUCCEEDED','REJECTED','UNKNOWN'].includes(s.state) && Number.isSafeInteger(s.attempt) && s.attempt>=0
    && (s.lastObservedAt===null || date(s.lastObservedAt)) && (s.requestHash===null?s.attempt===0:hash(s.requestHash))
    && s.queryRef==='/api/pur/po/v1/commands/'+uuid(s.transportCommandKey)
    && (s.state==='SUCCEEDED'?!!s.resultRef && ref(s.resultRef,'PUR-PO') && uuid(s.resultRef.id)===uuid(s.transportCommandKey):s.resultRef===null))
    || new Set(g.transportSteps.map(s=>uuid(s.transportCommandKey))).size!==3) return false
  if(previous && (!validGroup(previous,site) || uuid(g.groupId)!==uuid(previous.groupId) || !digest(previous.provisionalGroupDigest)
    || !same(previous.provisionalGroupDigest,g.provisionalGroupDigest) || previous.frozen.kind!=='VALUE'
    || !same(previous.frozen.value.allocations,f.allocations) || !same(previous.frozen.value.mappingRefs,f.mappingRefs)
    || previous.frozen.value.commercialPayloadHash!==f.commercialPayloadHash
    || previous.identityBindingState==='BOUND' && !same(previous.frozen.value,f)
    || previous.state==='SUCCEEDED' && (g.state!=='SUCCEEDED' || uuid(g.poId)!==uuid(previous.poId)
      || g.poNo!==previous.poNo || !same(g.poLines,previous.poLines))
    || previous.state==='REJECTED_NO_EFFECT' && g.state!==previous.state
    || previous.creationKey!==null && uuid(g.creationKey)!==uuid(previous.creationKey)
    || previous.preparationId!==null && uuid(g.preparationId)!==uuid(previous.preparationId)
    || !previous.transportSteps.every((s,i)=>uuid(s.transportCommandKey)===uuid(g.transportSteps[i]?.transportCommandKey)))) return false
  if(g.claimBundleRef?.kind==='VALUE'){
    if(f.stage!=='BOUND' || !ref(g.claimBundleRef.value,'Main Procurement') || uuid(g.claimBundleRef.value.id)!==uuid(g.groupId)) return false
  }else if(g.claimBundleRef?.kind!=='EMPTY') return false
  if(g.possibleEffectGrantRefs?.kind==='VALUE'){
    if(!same(g.possibleEffectGrantRefs.value,f.allocations.map(r=>r.grantRef))) return false
  }else if(g.possibleEffectGrantRefs?.kind!=='EMPTY') return false
  if(g.state!=='SUCCEEDED') return g.poId===null && g.poNo===null && g.poLines?.kind==='EMPTY'
    && (g.claimBundleRef.kind==='VALUE')===(g.possibleEffectGrantRefs.kind==='VALUE')
  return f.stage==='BOUND' && g.claimBundleRef.kind==='VALUE' && g.transportSteps.every(s=>s.state==='SUCCEEDED')
    && !!uuid(g.poId) && text(g.poNo) && g.poLines?.kind==='VALUE' && dense(g.poLines.value)
    && g.poLines.value.length===f.allocations.length && new Set(g.poLines.value.map(l=>uuid(l?.grantRef?.id))).size===f.allocations.length
    && g.poLines.value.every(l=>has(l,['poId','poNo','poLineId','grantRef','executionEffectId','commercialPayloadHash','sourceUom','quantity'])
      && uuid(l.poId)===uuid(g.poId) && l.poNo===g.poNo && !!uuid(l.poLineId) && !!uuid(l.executionEffectId) && hash(l.commercialPayloadHash)
      && f.allocations.some(r=>same(r.grantRef,l.grantRef) && r.quantity===l.quantity && r.uomCode===l.sourceUom))
}
// 只展示当前可读组，不能用可见子集推算整批是否完成。
export function validVisible(v:VisibleConversions,pr:string,site:string){
  if(!has(v,['prId','batches']) || !uuid(pr) || uuid(v.prId)!==uuid(pr) || !dense(v.batches)) return false
  const batches=new Set<string>(),groups=new Set<string>()
  return v.batches.every(b=>{
    if(!has(b,['batchId','businessRevision','createdAt','groups']) || !uuid(b.batchId) || batches.has(uuid(b.batchId))
      || !text(b.businessRevision) || !/^[1-9]\d*$/.test(b.businessRevision) || !date(b.createdAt)
      || !dense(b.groups) || !b.groups.length || b.groups.length>200) return false
    batches.add(uuid(b.batchId))
    return b.groups.every(g=>{
      if(!validGroup(g,site) || groups.has(uuid(g.groupId))) return false
      groups.add(uuid(g.groupId))
      return true
    })
  })
}
// 与服务端 SummaryState 共用同一口径，未明组不能显示成已结束的部分成功。
function batchState(groups:ConversionGroup[]){
  const states=groups.map(g=>g.state)
  if(states.every(s=>s==='DRAFT')) return 'DRAFT'
  if(states.every(s=>s==='SUCCEEDED')) return 'COMPLETE'
  if(states.some(s=>!['REJECTED_NO_EFFECT','SUCCEEDED','BLOCKED'].includes(s))) return 'PENDING'
  if(states.every(s=>s==='REJECTED_NO_EFFECT')) return 'FAILED_NO_EFFECT'
  return states.includes('SUCCEEDED')?'PARTIAL':'BLOCKED'
}
export function validBatch(v:ConversionBatch,pr:string,site:string,preview?:ConversionPreview){
  if(!has(v,['batchId','prId','state','manifestDigest','businessRevision','groups','createdAt','updatedAt']) || !uuid(pr)
    || uuid(v.prId)!==uuid(pr) || !uuid(v.batchId) || !digest(v.manifestDigest) || !/^[1-9]\d*$/.test(v.businessRevision)
    || !date(v.createdAt) || !date(v.updatedAt) || !dense(v.groups) || !v.groups.length || v.groups.length>200
    || !v.groups.every(g=>validGroup(g,site)) || new Set(v.groups.map(g=>uuid(g.groupId))).size!==v.groups.length
    || v.state!==batchState(v.groups)) return false
  if(!preview) return true
  return uuid(preview.prId)===uuid(pr) && preview.businessRevision===v.businessRevision && preview.groups.length===v.groups.length
    && v.groups.every((g,i)=>{
      const f=g.frozen.kind==='VALUE' && g.frozen.value,p=preview.groups[i]
      return !!f && !!p?.eligible && f.supplierKey===p.supplierKey && f.siteKey===p.siteKey && uuid(f.buyerKey)===uuid(p.buyerKey)
        && f.orderKind===p.orderKind && same(f.allocations,p.allocations) && same(f.mappingRefs,p.mappingRefs)
        && f.commercialPayloadHash===p.commercialPayloadHash
    })
}
