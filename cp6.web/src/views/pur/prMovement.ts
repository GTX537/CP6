import { same, uuid, type Revision } from './prRevision'
import type { SourceRef } from '@/api/pur/prSources'

type Version = { prId:string; expectedBusinessRevision:string; expectedRowVersion:string }
type Header = Pick<Revision,'legalEntityKey'|'siteKey'|'requesterRef'|'departmentRef'|'requestDate'|'remarks'>
type Target = ({kind:'EXISTING_PR'} & Version | {kind:'NEW_PR';clientTargetHeadKey:string;header:Header}) & {targetHeadKey:string}
type Digest = Revision['contentDigest']
type Allocation = { grantRef:SourceRef; quantity:string; uomCode:string }
type Destination = { targetHeadKey:string; targetLineKey:string; allocations:Allocation[] }
export type Intent = { kind:'SPLIT'|'MERGE';commandDraftId:string;sourceHeads:Version[];targetHeads:Target[]
  lines:{sourcePrLineId:string;targets:Destination[]}[];reason:string }
type Balances = Record<'free'|'protected'|'executed'|'unknown'|'returned'|'blocked',string>
type Amount = {rootOwner:string;rootKey:string;generation:string;authorized:string;balanced:boolean}
type Issue = {field:string;code:string;messageKey:string}
type Share = Revision['lines'][number]['sourceShares'][number]
type Location = {prId:string;prNo:string;businessRevision:string}
type Link = {source:Location;target:Location;kind:'SPLIT'|'MERGE'}
type Slice = Share & Location & {state:string;blockedFromState:string|null;parentGrantRef:SourceRef|null;lineageRef:SourceRef|null
  claimRef:SourceRef|null;executionRef:SourceRef|null}
export type Ledger = {prId:string;businessRevision:string;coverage:'COMPLETE'|'UNPROVEN'|'PARTIAL';asOf:string
  links:Link[]|null
  roots:(Amount & Balances & {canonicalUom:string;shares:Slice[]})[]|null;issues:Issue[];claimRefs:SourceRef[]|null
  executionRefs:SourceRef[]|null;lineageRefs:SourceRef[]|null;dispositionRefs:SourceRef[]|null}
export type Preview = {previewToken:string;intentDigest:Digest;expiresAt:string;eligible:boolean;compatibilityIssues:Issue[]
  conservation:(Amount & {before:Balances;after:Balances})[];invalidatesApproval:boolean;isExecutionPermit:false
  headProjections:{targetHeadKey:string;resultPrId:string|null;resultPrNo:string|null;projectedHeader:Header
    projectedLines:Revision['lines'];newRevisionProjection:Revision|null}[]}
type Base = {schema:'pur.pr/1.0';commandId:string}
type Cancel = Base & {expectedRowVersion:string;reason:string}
export type CancelWork = {commandId:string;registeredBy:string;registeredByName?:string|null;registeredAt:string;waitingFor:string[]}
export type Handling = 'RESUME'|'WITHDRAW'
type Follow = Base & {expectedRowVersion:string;action:Handling}
type Confirm = Base & {previewToken:string;intentDigest:Digest;sourceHeads:Version[]}
export type Pending = {stamp:string;prId:string;revision:string;sent:true;retry?:boolean} &
  ({kind:'cancel';body:Cancel|Follow;registration?:Cancel;ending?:boolean} | {kind:'restructure/confirm';body:Confirm;targets:{key:string;id:string|null}[]})
export type Head = {targetHeadKey:string;prId:string;prNo:string;businessRevision:string;rowVersion:string
  documentState:'DRAFT';approval:'STALE'|'NOT_SUBMITTED'}
type Command = {commandId:string;outcome:string;effect:string;replayed:boolean;errorCode:string|null;recordedAt:string;queryRef:string;handledBy?:string
  resource:{kind:string;id:string;businessRevision:string|null;rowVersion:string|null}|null;provesNoEffect?:false}
export type Result = Command | {schema:string;command:Command;headResults:Head[]|null}

function own(o:object,keys:string[]){ return !!o && keys.every(k=>Object.hasOwn(o,k)) }
const text=(v:unknown)=>typeof v==='string' && !!v.trim()
const seq=(v:string)=>text(v) && /^[1-9]\d{0,18}$/.test(v)
const rv=(v:string)=>text(v) && /^[A-Za-z0-9+/]{10}[AEIMQUYcgkosw048]=$/.test(v)
const qty=(v:string)=>text(v) && /^\d{1,13}\.\d{8}$/.test(v)
const time=(v:string)=>text(v) && Number.isFinite(Date.parse(v))
const digest=(v:Digest)=>own(v,['algorithm','canonicalizationVersion','value']) && v.algorithm==='sha256'
  && v.canonicalizationVersion==='PUR-PR-JCS-1' && /^[a-f0-9]{64}$/.test(v.value)
const local=(v:SourceRef)=>own(v,['owner','id','version']) && v.owner==='Main Procurement' && !!uuid(v.id) && v.version==='1'
const validVersion=(v:Version)=>own(v,['prId','expectedBusinessRevision','expectedRowVersion']) && !!uuid(v.prId)
  && seq(v.expectedBusinessRevision) && rv(v.expectedRowVersion)
const balances=(b:Balances)=>!!b && (['free','protected','executed','unknown','returned','blocked'] as const)
  .every(k=>Object.hasOwn(b,k) && qty(b[k]))
const amount=(r:Amount)=>text(r?.rootOwner) && text(r.rootKey) && seq(r.generation) && qty(r.authorized) && r.balanced===true
const location=(v:Location)=>own(v,['prId','prNo','businessRevision']) && !!uuid(v.prId) && text(v.prNo) && seq(v.businessRevision)
export function validWork(v:CancelWork){
  return own(v,['commandId','registeredBy','registeredAt','waitingFor']) && !!uuid(v.commandId) && !!uuid(v.registeredBy)
    && (v.registeredByName==null || text(v.registeredByName))
    && time(v.registeredAt) && same(v.waitingFor,['PO_EXECUTE','PO_WORKER','SOURCE_CLAIM'])
}
export function validLedger(v:Ledger,pr:string,revision:string){
  if(!uuid(pr) || uuid(v?.prId)!==uuid(pr) || !seq(revision) || v.businessRevision!==revision || !time(v.asOf)
    || !Array.isArray(v.issues) || !v.issues.every(i=>text(i.field)&&text(i.code)&&text(i.messageKey))) return false
  const refs=[v.claimRefs,v.executionRefs,v.lineageRefs,v.dispositionRefs]
  if(v.coverage!=='COMPLETE') return ['PARTIAL','UNPROVEN'].includes(v.coverage) && v.roots===null && v.links==null && refs.every(x=>x===null)
  if(!Array.isArray(v.links) || !v.links.every(l=>l && ['SPLIT','MERGE'].includes(l.kind) && location(l.source)
    && location(l.target) && uuid(l.source.prId)!==uuid(l.target.prId))) return false
  const ids=new Set<string>()
  return refs.every(list=>Array.isArray(list) && list.every(local)) && Array.isArray(v.roots) && !!v.roots.length &&
    v.roots.every(r=>amount(r) && balances(r) && text(r.canonicalUom) && Array.isArray(r.shares) && !!r.shares.length &&
      r.shares.every(s=>{
        const id=uuid(s?.grantRef?.id)
        if(!id || ids.has(id)) return false
        ids.add(id)
        return location(s) && local(s.grantRef) && s.rootOwner===r.rootOwner && s.rootKey===r.rootKey && s.generation===r.generation
          && !!s.provenance && s.provenance.owner===r.rootOwner && text(s.provenance.sourceId) && text(s.provenance.sourceLineId)
          && s.canonicalUom===r.canonicalUom && qty(s.canonicalQuantity) && text(s.sourceBusinessVersion)
          && ['FREE','PROTECTED','EXECUTED','UNKNOWN','BLOCKED','RETURNED'].includes(s.state)
          && [s.parentGrantRef,s.lineageRef,s.claimRef,s.executionRef].every(x=>x===null || local(x))
          && (s.state==='BLOCKED'?['FREE','PROTECTED','UNKNOWN'].includes(s.blockedFromState??''):s.blockedFromState===null)
      }))
}
const version=(v:Revision):Version=>({prId:uuid(v.prId),expectedBusinessRevision:v.businessRevision,expectedRowVersion:v.rowVersion})
const header=(v:Revision):Header=>({legalEntityKey:v.legalEntityKey,siteKey:v.siteKey,requesterRef:v.requesterRef,
  departmentRef:v.departmentRef,requestDate:v.requestDate,remarks:v.remarks})
const properties={
  itemKey:'物料不同',uomCode:'单位不同',purpose:'用途不同',technicalBasis:'技术依据不同',
  requiredDateConstraint:'交期约束不同',requiredDate:'日期不同',estimate:'估价不同',suggestedSupplierRef:'建议供应商不同',
}
type Line=Revision['lines'][number]
function differences(a:Line,b:Line){
  return (Object.keys(properties) as (keyof typeof properties)[]).filter(k=>!same(a[k],b[k])).map(k=>properties[k])
}
export function mergePlan(versions:Revision[]){
  const groups:Line[]=[]
  return versions.flatMap(v=>v.lines.map(line=>{
    let index=groups.findIndex(g=>!differences(g,line).length)
    let reasons:string[]=[]
    if(index<0){
      if(groups.length) reasons=groups.map(g=>differences(g,line)).sort((a,b)=>a.length-b.length)[0]!
      index=groups.push(line)-1
    }else reasons=['内容相同，合为一行']
    return {prNo:v.prNo,lineNo:line.lineNo,item:line.itemKey,target:index+1,reasons}
  }))
}
export function intent(versions:Revision[],quantities:Record<string,string>,reason:string,plan=versions.length>1?mergePlan(versions):[]):Intent {
  const first=versions[0]!
  const split=versions.length===1
  const targets:Target[]=[]
  if(split) targets.push({kind:'EXISTING_PR',targetHeadKey:'retained',...version(first)})
  targets.push({kind:'NEW_PR',targetHeadKey:'new',clientTargetHeadKey:crypto.randomUUID(),header:header(first)})
  let next=0
  const lines=versions.flatMap(v=>v.lines.map(l=>{
    const targetLineKey=split?uuid(l.prLineId):'line-'+plan[next++]!.target
    const destinations:Destination[]=[]
    for(const target of targets) {
      const allocations=l.sourceShares.map(s=>({grantRef:{...s.grantRef,id:uuid(s.grantRef.id)},uomCode:s.canonicalUom,
        quantity:split ? quantities[uuid(s.grantRef.id)+'/'+target.targetHeadKey]?.trim()??'' : s.canonicalQuantity})).filter(x=>!!x.quantity)
      if(allocations.length) destinations.push({targetHeadKey:target.targetHeadKey,targetLineKey,allocations})
    }
    return {sourcePrLineId:uuid(l.prLineId),targets:destinations}
  }))
  return {kind:split?'SPLIT':'MERGE',commandDraftId:crypto.randomUUID(),sourceHeads:versions.map(version),targetHeads:targets,lines,reason}
}
// 行号按首次出现的目标键排列。核对每行对应的源份额和数量，不在页面重新计算换算或金额。
function projectedRows(h:Preview['headProjections'][number],i:Intent,originals:Map<string,Line>){
  const groups=new Map<string,{origin:string;allocations:Allocation[]}>()
  for(const line of i.lines) for(const dest of line.targets){
    if(dest.targetHeadKey!==h.targetHeadKey) continue
    const row=groups.get(dest.targetLineKey)??{origin:line.sourcePrLineId,allocations:[]}
    row.allocations.push(...dest.allocations)
    groups.set(dest.targetLineKey,row)
  }
  if(groups.size!==h.projectedLines.length) return false
  return [...groups.values()].every(({origin,allocations},n)=>{
    const received=h.projectedLines[n],source=originals.get(origin)
    if(!received || !source || uuid(received.prLineId)!==origin || differences(source,received).length
      || !Array.isArray(received.sourceShares) || received.sourceShares.length!==allocations.length) return false
    return allocations.every((a,k)=>{
      const share=received.sourceShares[k]
      const [whole,fraction='']=a.quantity.split('.')
      return !!share && same(share.grantRef,a.grantRef) && share.canonicalUom===a.uomCode
        && share.canonicalQuantity===whole+'.'+fraction.padEnd(8,'0')
    })
  })
}
export function validPreview(p:Preview,i:Intent,v:Revision,versions:Revision[]=[v]){
  const originals=new Map(versions.flatMap(x=>x.lines.map(l=>[uuid(l.prLineId),l] as const)))
  return !!uuid(p?.previewToken) && digest(p.intentDigest) && time(p.expiresAt) && p.eligible===true && p.isExecutionPermit===false
    && typeof p.invalidatesApproval==='boolean' && Array.isArray(p.compatibilityIssues) && !p.compatibilityIssues.length
    && Array.isArray(p.conservation) && !!p.conservation.length && p.conservation.every(x=>amount(x) && balances(x.before)
      && balances(x.after) && same(x.before,x.after)) && Array.isArray(p.headProjections) && p.headProjections.length===i.targetHeads.length
    && i.targetHeads.every((t,index)=>{
      const h=p.headProjections[index]
      return text(t.targetHeadKey) && !!h && t.targetHeadKey===h.targetHeadKey && same(h.projectedHeader,header(v))
        && (t.kind==='NEW_PR' ? h.resultPrId===null && h.resultPrNo===null : uuid(h.resultPrId)===uuid(v.prId) && h.resultPrNo===v.prNo)
        && h.newRevisionProjection===null && Array.isArray(h.projectedLines) && !!h.projectedLines.length && projectedRows(h,i,originals) &&
        h.projectedLines.every((l,j)=>l.lineNo===j+1 && !!uuid(l.prLineId) && text(l.itemKey) && qty(l.quantity) && text(l.uomCode)
          && l.lineState==='ACTIVE' && Array.isArray(l.sourceShares) && !!l.sourceShares.length
          && l.sourceShares.every(s=>local(s.grantRef) && qty(s.canonicalQuantity) && s.canonicalUom===l.uomCode))
    })
}
export function validPending(p:Pending){
  if(!own(p,['stamp','prId','revision','sent','kind','body']) || !text(p.stamp) || !uuid(p.prId) || !seq(p.revision) || p.sent!==true ||
    !own(p.body,['commandId','schema']) || p.body.schema!=='pur.pr/1.0' || !uuid(p.body.commandId)) return false
  if(p.kind==='cancel') return own(p.body,['expectedRowVersion']) && rv(p.body.expectedRowVersion) &&
    ('action' in p.body ? own(p.body,['action']) && ['RESUME','WITHDRAW'].includes(p.body.action)
      : own(p.body,['reason']) && text(p.body.reason))
  return p.kind==='restructure/confirm' && own(p.body,['previewToken','intentDigest','sourceHeads']) && !!uuid(p.body.previewToken)
    && digest(p.body.intentDigest) && Array.isArray(p.body.sourceHeads) && p.body.sourceHeads.every(validVersion)
    && p.body.sourceHeads.some(v=>uuid(v.prId)===uuid(p.prId) && v.expectedBusinessRevision===p.revision)
    && Array.isArray(p.targets) && !!p.targets.length && new Set(p.targets.map(t=>t.key)).size===p.targets.length
    && p.targets.every(t=>own(t,['id','key']) && text(t.key) && (t.id===null || !!uuid(t.id)))
}
export const query=(p:Pending)=>'/pur/pr/v1/commands/'+uuid(p.body.commandId)+'?prId='+uuid(p.prId)
export function matchMovement(p:Pending,r:Result){
  if(!validPending(p) || !r) return false
  const c='command' in r?r.command:r
  if(!own(c,['commandId','outcome','effect','replayed','recordedAt','errorCode','queryRef','resource']) ||
    uuid(c.commandId)!==uuid(p.body.commandId) || c.queryRef!=='/api'+query(p) || !time(c.recordedAt) ||
    typeof c.replayed!=='boolean' || c.errorCode!==null || !own(c.resource!,['kind','id','businessRevision','rowVersion'])) return false
  const resource=c.resource!
  if(p.kind==='cancel') return !('command' in r) && resource.kind==='REQUEST' && uuid(resource.id)===uuid(p.prId)
    && rv(resource.rowVersion??'') && (c.outcome==='SUCCEEDED' && c.effect==='CANCELLED' && resource.businessRevision===String(BigInt(p.revision)+1n)
      || 'action' in p.body && c.outcome==='SUCCEEDED' && c.effect==='LINES_CANCELLED' && resource.businessRevision===String(BigInt(p.revision)+1n)
      || c.outcome==='CANCELLED_NO_EFFECT' && ['SHARES_RELEASED','CANCEL_WITHDRAWN'].includes(c.effect) && resource.businessRevision===p.revision
      || c.outcome==='CANCELLED_NO_EFFECT' && c.effect==='CANCEL_ABANDONED' && seq(resource.businessRevision??'')
        && BigInt(resource.businessRevision!)>=BigInt(p.revision))
  if(!('command' in r) || r.schema!=='pur.pr.restructure-result/1.0' || c.outcome!=='SUCCEEDED' || c.effect!=='PR_RESTRUCTURED'
    || resource.kind!=='RESTRUCTURE' || uuid(resource.id)!==uuid(p.body.commandId) || resource.businessRevision!==null || resource.rowVersion!==null
    || !Array.isArray(r.headResults) || r.headResults.length!==p.targets.length) return false
  const heads=r.headResults
  return new Set(heads.map(h=>uuid(h?.prId))).size===heads.length && p.targets.every(t=>{
    const h=heads.find(x=>x?.targetHeadKey===t.key)
    return !!h && own(h,['targetHeadKey','prId','prNo','businessRevision','rowVersion','approval','documentState'])
      && !!uuid(h.prId) && text(h.prNo) && rv(h.rowVersion) && h.documentState==='DRAFT'
      && (t.id===null ? h.approval==='NOT_SUBMITTED' && h.businessRevision==='1' && !p.body.sourceHeads.some(x=>uuid(x.prId)===uuid(h.prId))
        : h.approval==='STALE' && uuid(h.prId)===uuid(t.id) && h.businessRevision===String(BigInt(p.revision)+1n))
  })
}
