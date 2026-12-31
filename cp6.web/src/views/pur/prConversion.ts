import type { Candidate, CandidatePage, CommercialDetail, ConversionPreview, GrantInput, PreviewGroup, PreviewInput } from '@/api/pur/prConversion'
import type { SourceRef } from '@/api/pur/prSources'
import { same, uuid } from './prRevision'

export type Pending = {stamp:string;prId:string;body:PreviewInput;sent:true}
export type Chosen = {grant:GrantInput;detail:CommercialDetail}
const own=(item:object,keys:string[])=>!!item && keys.every(k=>Object.hasOwn(item,k))
const text=(s:unknown)=>typeof s==='string' && !!s.trim() && s.trim()===s
const hash=(s:string)=>text(s) && /^[a-f0-9]{64}$/.test(s)
const time=(s:string)=>text(s) && Number.isFinite(Date.parse(s))
const ref=(v:SourceRef)=>own(v,['owner','id','version']) && text(v.owner) && text(v.id) && text(v.version)
const selection=(v:SourceRef)=>ref(v) && v.owner==='PR_COMMERCIAL_SELECTION' && !!uuid(v.id)
const issues=(v:PreviewGroup['issues'])=>Array.isArray(v) && v.every(x=>own(x,['field','code','messageKey'])
  && text(x.field) && text(x.code) && x.code===x.messageKey)
const header=(v:Pick<Candidate,'supplierKey'|'siteKey'|'buyerKey'|'orderKind'>)=>own(v,['supplierKey','siteKey','buyerKey','orderKind'])
  && text(v.supplierKey) && text(v.siteKey) && !!uuid(v.buyerKey) && ['STANDARD','SUBCONTRACT'].includes(v.orderKind)
function evidence(v:Pick<Candidate,'kind'|'basisRef'|'selectionRef'>){
  return own(v,['kind','basisRef','selectionRef']) && ['PRICE_VERSION','RFQ_QUOTE','AUTHORIZED_EXCEPTION'].includes(v.kind)
    && ref(v.basisRef) && v.basisRef.owner===v.kind && selection(v.selectionRef)
}
function candidate(v:Candidate,site:string){
  if(!header(v) || !evidence(v) || !text(site) || v.siteKey!==site
    || !own(v,['commercialResolutionId','version','availability','unavailableReason','validUntil','displayTerms'])
    || uuid(v.commercialResolutionId)!==uuid(v.selectionRef.id) || v.version!==v.selectionRef.version
    || (v.validUntil!==null && !time(v.validUntil)) || !own(v.displayTerms,['kind'])) return false
  if(v.availability!=='AVAILABLE') return ['STALE','BLOCKED'].includes(v.availability) && text(v.unavailableReason)
    && ['EMPTY','UNKNOWN','REDACTED'].includes(v.displayTerms.kind)
  if(v.unavailableReason!==null || v.displayTerms.kind!=='VALUE') return false
  const terms=v.displayTerms.value
  return own(terms,['currencyCode','priceUom','deliverySummary']) && /^[A-Z]{3,8}$/.test(terms.currencyCode)
    && text(terms.priceUom) && text(terms.deliverySummary)
}
export function validPage(v:CandidatePage,site:string,snapshot?:string){
  return own(v,['items','snapshotId','nextCursor','coverage','asOf']) && !!uuid(v.snapshotId)
    && (!snapshot || uuid(v.snapshotId)===uuid(snapshot)) && time(v.asOf)
    && (v.coverage==='COMPLETE' ? v.nextCursor===null : v.coverage==='PARTIAL' && text(v.nextCursor))
    && Array.isArray(v.items) && v.items.length<=20 && v.items.every(x=>candidate(x,site))
    && new Set(v.items.map(x=>uuid(x.commercialResolutionId))).size===v.items.length
}
export function validDetail(v:CommercialDetail,expected:Candidate,site:string){
  if(!candidate(v,site) || !candidate(expected,site) || !own(v,['sourceOwner','authorizationRevision','selectionAuthorityRef','issues','isExecutionPermit'])) return false
  const {sourceOwner,authorizationRevision,selectionAuthorityRef,issues:problems,isExecutionPermit,...item}=v
  return same(item,expected) && sourceOwner===v.kind && ref(selectionAuthorityRef) && !!uuid(selectionAuthorityRef.id)
    && selectionAuthorityRef.owner==='Main Procurement Policy' && selectionAuthorityRef.version===authorizationRevision
    && issues(problems) && (v.availability==='AVAILABLE' ? problems.length===0 : problems.some(i=>i.code===v.unavailableReason))
    && isExecutionPermit===false
}
export function validGrant(v:GrantInput){
  return own(v,['prLineId','grantRef','quantity','uomCode']) && !!uuid(v.prLineId) && ref(v.grantRef)
    && v.grantRef.owner==='Main Procurement' && v.grantRef.version==='1' && !!uuid(v.grantRef.id)
    && text(v.quantity) && /^\d{1,13}\.\d{8}$/.test(v.quantity) && !/^0+\.0+$/.test(v.quantity) && text(v.uomCode)
}
export function validInput(b:PreviewInput){
  return own(b,['commandDraftId','expectedBusinessRevision','expectedRowVersion','allocations']) && !!uuid(b.commandDraftId)
    && text(b.expectedBusinessRevision) && /^[1-9]\d{0,18}$/.test(b.expectedBusinessRevision)
    && text(b.expectedRowVersion) && /^[A-Za-z0-9+/]{10}[AEIMQUYcgkosw048]=$/.test(b.expectedRowVersion)
    && Array.isArray(b.allocations) && b.allocations.length>0 && b.allocations.length<=200
    && b.allocations.every(x=>validGrant(x) && own(x,['commercialSelection'])
      && own(x.commercialSelection,['commercialResolutionId','selectionRef']) && selection(x.commercialSelection.selectionRef)
      && uuid(x.commercialSelection.commercialResolutionId)===uuid(x.commercialSelection.selectionRef.id))
    && new Set(b.allocations.map(x=>uuid(x.grantRef.id))).size===b.allocations.length
}
function canonical(v:unknown):string {
  if(Array.isArray(v)) return '['+v.map(canonical).join(',')+']'
  if(v!==null && typeof v==='object') return '{'+Object.keys(v).sort().map(k=>JSON.stringify(k)+':'+canonical(Reflect.get(v,k))).join(',')+'}'
  return JSON.stringify(v)
}
export async function intentHash(body:PreviewInput) {
  const data=new TextEncoder().encode(canonical(body))
  const digest=await crypto.subtle.digest('SHA-256',data)
  return Array.from(new Uint8Array(digest),x=>x.toString(16).padStart(2,'0')).join('')
}
function digest(v:ConversionPreview['intentDigest']) {
  return own(v,['algorithm','canonicalizationVersion','value']) && v.algorithm==='sha256'
    && v.canonicalizationVersion==='PUR-PR-JCS-1' && hash(v.value)
}
export async function matchesPreview(v:ConversionPreview,pr:string,b:PreviewInput,site:string,chosen:Chosen[]=[]){
  if(!validInput(b) || !uuid(pr) || !text(site) || !own(v,['previewToken','prId','businessRevision','intentDigest',
    'groups','sourceLedgerDigest','expiresAt','isExecutionPermit']) || uuid(v.prId)!==uuid(pr) || !uuid(v.previewToken)
    || v.businessRevision!==b.expectedBusinessRevision || !digest(v.intentDigest) || !digest(v.sourceLedgerDigest)
    || !time(v.expiresAt) || v.isExecutionPermit!==false || !Array.isArray(v.groups) || !v.groups.length) return false
  const seen=new Set<string>()
  const groups=new Set<string>()
  for(const g of v.groups){
    if(!header(g) || g.siteKey!==site || !own(g,['allocations','commercialPayloadHash','mappingRefs','eligible','issues','previewGroupKey'])
      || !hash(g.commercialPayloadHash) || !hash(g.previewGroupKey) || groups.has(g.previewGroupKey) || !issues(g.issues)
      || g.eligible!==(g.issues.length===0) || !Array.isArray(g.mappingRefs) || !Array.isArray(g.allocations)
      || !g.allocations.length || g.allocations.length!==g.mappingRefs.length) return false
    groups.add(g.previewGroupKey)
    for(const [i,row] of g.allocations.entries()){
      if(!validGrant(row) || !own(row,['commercialBasis'])) return false
      const id=uuid(row.grantRef.id)
      const original=b.allocations.find(x=>uuid(x.grantRef.id)===id)
      const basis=row.commercialBasis
      if(!original || seen.has(id) || !header(basis) || !evidence(basis) || !own(basis,['mappingRef','targetPayloadHash'])
        || !ref(basis.mappingRef) || basis.mappingRef.owner!=='Main Procurement' || !hash(basis.mappingRef.id)
        || basis.mappingRef.version!=='1' || !same(basis.mappingRef,g.mappingRefs[i]) || basis.targetPayloadHash!==g.commercialPayloadHash
        || basis.supplierKey!==g.supplierKey || uuid(basis.buyerKey)!==uuid(g.buyerKey) || basis.orderKind!==g.orderKind
        || basis.siteKey!==site || !same(row.grantRef,original.grantRef) || uuid(row.prLineId)!==uuid(original.prLineId)
        || row.quantity!==original.quantity || row.uomCode!==original.uomCode || !same(basis.selectionRef,original.commercialSelection.selectionRef)) return false
      const d=chosen.find(x=>uuid(x.grant.grantRef.id)===id)?.detail
      if(chosen.length && (!d || !candidate(d,site) || !same(d.basisRef,basis.basisRef) || !same(d.selectionRef,basis.selectionRef)
        || d.supplierKey!==g.supplierKey || uuid(d.buyerKey)!==uuid(g.buyerKey) || d.orderKind!==g.orderKind)) return false
      seen.add(id)
    }
  }
  return seen.size===b.allocations.length && await intentHash(b)===v.intentDigest.value
}
