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
export type ConversionStart={schema:'pur.pr/1.0';commandId:string;previewToken:string;intentDigest:Digest;expectedRowVersion:string}
export type ConversionResume={schema:'pur.pr/1.0';commandId:string;expectedGroupState:GroupState;expectedGroupRowVersion:string;reason:string;operation?:'END_UNCLAIMED'}
type GroupState='DRAFT'|'REGISTERING'|'VALIDATING'|'BOUND'|'CLAIMING'|'EXECUTING'|'SUCCEEDED'|'PENDING'|'UNKNOWN'|'BLOCKED'|'REJECTED_NO_EFFECT'
type Field<T>={kind:'VALUE';value:T}|{kind:'EMPTY'|'REDACTED'|'UNKNOWN'}
type Step={step:'PREPARATION'|'VALIDATE'|'CREATE_ORDER';transportCommandKey:string;requestHash:string|null;
  state:'NOT_SENT'|'SENT'|'SUCCEEDED'|'REJECTED'|'UNKNOWN';attempt:number;queryRef:string;resultRef:SourceRef|null;lastObservedAt:string|null}
type Frozen=Pick<PreviewGroup,'allocations'|'commercialPayloadHash'|'mappingRefs'>&Header&{
  generation:string;provisionalGroupDigest:Digest;targetCommercialPayloadCanonicalBytesBase64:string;
  mappingEvidenceCanonicalBytesBase64:string[]}&({stage:'PROVISIONAL'}|{stage:'BOUND';preparationVersion:string;
  authorizedBundleRef:SourceRef;authorizedBundleHash:string;manifestHash:string;controlUseRef:SourceRef;contractRef:SourceRef;
  evidenceMode:'REAL'|'DEMO';poAuthorizedBundleCanonicalBytesBase64:string})
type PoLink={grantRef:SourceRef;quantity:string;sourceUom:string;executionEffectId:string;poId:string;poNo:string;
  poLineId:string;commercialPayloadHash:string}
export type ConversionGroup={groupId:string;provisionalGroupDigest:Digest;identityBindingState:'UNBOUND'|'BOUND';
  canonicalGroupKey:string|null;state:GroupState;rowVersion:string;preparationId:string|null;creationKey:string|null;
  transportSteps:Step[];frozen:Field<Frozen>;claimBundleRef:Field<SourceRef>;poId:string|null;poNo:string|null;
  poLines:Field<PoLink[]>;possibleEffectGrantRefs:Field<SourceRef[]>;errorCode:string|null;queryRef:string;lastObservedAt:string}
export type ConversionBatch={batchId:string;prId:string;businessRevision:string;state:'DRAFT'|'PENDING'|'PARTIAL'|'COMPLETE'|'FAILED_NO_EFFECT'|'BLOCKED';
  manifestDigest:Digest;groups:ConversionGroup[];createdAt:string;updatedAt:string}
export type VisibleConversions={prId:string;batches:Pick<ConversionBatch,'batchId'|'businessRevision'|'createdAt'|'groups'>[]}
export type ConversionOriginal={kind:'COMMAND';result:{commandId:string;prId:string;outcome:string;effect:string;
  replayed:boolean;request:ConversionStart|ConversionResume;recordedAt:string;queryRef:string;errorCode:string|null;
  resource:{kind:'CONVERSION_BATCH'|'CONVERSION_GROUP';id:string;businessRevision:string;rowVersion:string|null}|null}}
export type StartCheck=ConversionOriginal['result']|{commandId:string;prId:string;request:ConversionStart;
  outcome:'NOT_OBSERVED';provesNoEffect:boolean;eligibility:'REJECTED'|'UNDETERMINED';errorCode:string|null;queryRef:string}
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
  batches:(pr:string)=>http.get<unknown,VisibleConversions>(url(pr)+'/conversion-batches',local),
  start:(pr:string,b:ConversionStart)=>http.post<unknown,ConversionBatch>(url(pr)+'/conversion-batches',b,
    {...local,headers:{'Idempotency-Key':b.commandId}}),
  batch:(id:string)=>http.get<unknown,ConversionBatch>('/pur/pr/v1/conversion-batches/'+id,local),
  group:(id:string)=>http.get<unknown,ConversionGroup>('/pur/pr/v1/conversion-groups/'+id,local),
  resume:(id:string,b:ConversionResume)=>http.post<unknown,ConversionGroup>('/pur/pr/v1/conversion-groups/'+id+
    (b.operation==='END_UNCLAIMED'?'/end-unclaimed':'/resume'),b,
    {...local,headers:{'Idempotency-Key':b.commandId}}),
  original:(pr:string,id:string)=>http.get<unknown,ConversionOriginal>('/pur/pr/v1/commands/'+id,{...local,params:{prId:pr}}),
  checkStart:(pr:string,b:ConversionStart)=>http.post<unknown,StartCheck>(url(pr)+'/commands/'+b.commandId+'/check',b,local),
  search:(pr:string,input:CommercialSearch)=>http.post<unknown,CandidatePage>(url(pr)+'/commercial-resolutions/search',input,local),
  detail:(pr:string,id:string)=>http.get<unknown,CommercialDetail>(url(pr)+'/commercial-resolutions/'+id,local),
  preview:(pr:string,input:PreviewInput)=>http.post<unknown,ConversionPreview>(url(pr)+'/conversion-previews',input,local),
  check:(pr:string,input:PreviewInput)=>http.post<unknown,Check>(url(pr)+'/conversion-previews/check',input,local),
  current:(pr:string)=>http.get<unknown,{prId:string;businessRevision:string;rowVersion:string;documentState:string;approval:string}>(
    url(pr),{...local,params:{view:'readiness'}}),
}
