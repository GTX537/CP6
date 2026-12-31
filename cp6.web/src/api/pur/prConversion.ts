import http from '@/api/http'
import type { SourceRef } from './prSources'

export type GrantInput = { prLineId:string; grantRef:SourceRef; quantity:string; uomCode:string }
export type CommercialSearch = GrantInput & { search:string|null; cursor:string|null; pageSize:20|50 }
type Issue = {field:string; code:string; messageKey:string}
type Header = {supplierKey:string;siteKey:string;buyerKey:string;orderKind:'STANDARD'|'SUBCONTRACT'}
type Evidence = {kind:'RFQ_QUOTE'|'PRICE_VERSION'|'AUTHORIZED_EXCEPTION';basisRef:SourceRef;selectionRef:SourceRef}
export type Selection = {commercialResolutionId:string;selectionRef:SourceRef}
export type Candidate = Header & Evidence & Selection & {version:string; availability:'AVAILABLE'|'STALE'|'BLOCKED'
  unavailableReason:string|null;validUntil:string|null;displayTerms:{kind:'VALUE';value:{currencyCode:string;priceUom:string;deliverySummary:string}}
    |{kind:'EMPTY'|'REDACTED'|'UNKNOWN'}}
export type CandidatePage = {items:Candidate[];nextCursor:string|null;asOf:string;snapshotId:string;coverage:'COMPLETE'|'PARTIAL'|'UNPROVEN'}
export type CommercialDetail = Candidate & {sourceOwner:string;authorizationRevision:string;selectionAuthorityRef:SourceRef
  issues:Issue[];isExecutionPermit:false}
export type PreviewInput = {commandDraftId:string;expectedBusinessRevision:string;expectedRowVersion:string
  allocations:(GrantInput & {commercialSelection:Selection})[]}
type Digest = {algorithm:'sha256';canonicalizationVersion:'PUR-PR-JCS-1';value:string}
type CommercialBasis = Header & Evidence & {mappingRef:SourceRef;targetPayloadHash:string}
export type PreviewGroup = Header & {previewGroupKey:string;allocations:(GrantInput & {commercialBasis:CommercialBasis})[]
  commercialPayloadHash:string;mappingRefs:SourceRef[];eligible:boolean;issues:Issue[]}
export type ConversionPreview = {previewToken:string;prId:string;businessRevision:string;intentDigest:Digest;groups:PreviewGroup[]
  sourceLedgerDigest:Digest;expiresAt:string;isExecutionPermit:false}
export type Check = {state:'NOT_RECORDED'|'REJECTED'|'RECORDED';code:string|null;preview:ConversionPreview|null}
const url=(pr:string)=>'/pur/pr/v1/requests/'+pr
export const commercialResponse=(data:unknown,headers:Record<string,string>)=>{
  if(!/(^|,)\s*no-store\s*(,|$)/i.test(headers?.['cache-control']??'')) throw new Error('NO_STORE_REQUIRED')
  return typeof data==='string'?JSON.parse(data):data
}
const local={handleErrorLocally:true,transformResponse:[commercialResponse]}
export const prConversion={
  search:(pr:string,input:CommercialSearch)=>http.post<unknown,CandidatePage>(url(pr)+'/commercial-resolutions/search',input,local),
  detail:(pr:string,id:string)=>http.get<unknown,CommercialDetail>(url(pr)+'/commercial-resolutions/'+id,local),
  preview:(pr:string,input:PreviewInput)=>http.post<unknown,ConversionPreview>(url(pr)+'/conversion-previews',input,local),
  check:(pr:string,input:PreviewInput)=>http.post<unknown,Check>(url(pr)+'/conversion-previews/check',input,local),
  current:(pr:string)=>http.get<unknown,{prId:string;businessRevision:string;rowVersion:string;documentState:string;approval:string}>(
    url(pr),{...local,params:{view:'readiness'}}),
}
