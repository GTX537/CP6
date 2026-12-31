import type { SourceRef, Technical } from '@/api/pur/prSources'

type Digest = { algorithm: string; canonicalizationVersion: string; value: string }
type Estimate = { kind: 'UNKNOWN'; reasonCode: string } | { kind: 'NOT_APPLICABLE_WITH_BASIS'; basisRef: SourceRef }
  | { kind: 'KNOWN'; amount: string; currencyCode: string; priceUom: string; basisRef: SourceRef; asOf: string }
type Metadata = { requiredDate: string | null; requiredDateConstraint: string; estimate: Estimate; suggestedSupplierRef: SourceRef | null }
export type LineInput = Metadata & { clientLineKey: string; itemKey: string; quantity: string; uomCode: string; purpose: string; technicalBasis: Technical }
type Share = { grantRef: SourceRef; rootOwner: string; rootKey: string; generation: string; sourceBusinessVersion: string
  quantity: string; sourceUom: string; canonicalQuantity: string; canonicalUom: string; conversionEvidenceRef: SourceRef
  conversionNumerator: string; conversionDenominator: string; conversionAlgorithm: string; technicalBasis: Technical
  provenance: { owner: string; sourceKind: string; sourceId: string; sourceLineId: string; authorizationScopeId: string } }
type Line = Omit<LineInput,'clientLineKey'> & { prLineId: string; lineNo: number; lineState: string; lineageRefs: SourceRef[]; sourceShares: Share[] }
type Header = { requestDate: string; requesterRef: SourceRef | null; departmentRef: SourceRef | null; remarks: string | null }
type Version = { prId: string; businessRevision: string; rowVersion: string; contentDigest: Digest }
export type Revision = Header & Version & { prNo: string; currentRevision: string; predecessorRevision: string | null
  sourceKind: string; createdAt: string; createdBy: string; differences: string[]; lines: Line[]; legalEntityKey: string
  siteKey: string; scope: { tenantId: string; environmentId: string }; canonicalBytesBase64: string }
export type Validation = Version & { documentState: string; validForSubmit: boolean; canSubmit: boolean
  validForRestructure: boolean; validForConversion: boolean; checkedAt: string; sourceLedgerDigest: Digest
  blockers: string[]; warnings: string[]; issues: { prLineId: string; code: string }[]; isExecutionPermit: false }
export type Context = Version & { policyLocator: string; policyRef: SourceRef; policyDigest: Digest; round: string
  actions: string[]; asOf: string; oaSubjectQuery: { businessOwner: string; bizType: string; subjectKind: string; subjectId: string } }
export type Mutation = { kind: 'KEEP'; prLineId: string } | ({ kind: 'EDIT_METADATA'; prLineId: string } & Metadata)
  | { kind: 'ADD_MANUAL'; line: LineInput }
type Body = { schema: string; commandId: string; expectedRowVersion: string; expectedBusinessRevision: string; reason: string }
  & ({ policyLocator: string } | { content: Header & { lines: Mutation[] } })
export type Pending = { prId: string; body: Body; kind: 'submit' | 'revisions'; round: string | null; stamp: string; sent: boolean
  resume?: 'retry' | 'rejected' }
export type Result = { commandId: string; prId: string; outcome: string; replayed: boolean; effect: string; request: Body
  resource: { id: string; kind: string; businessRevision: string; rowVersion: string }
  errorCode: string | null; recordedAt: string; submissionId: string | null; round: string | null; queryRef: string }
export type Missing = { commandId:string; outcome:'NOT_OBSERVED'; replayed:false; effect:'NONE_OBSERVED'; resource:null
  errorCode:'NOT_OBSERVED'; recordedAt:string; queryRef:string; provesNoEffect:false }
export type Checked = { commandId:string; prId:string; outcome:'NOT_OBSERVED'; request:Body; eligibility:'UNDETERMINED'; provesNoEffect:false }

export const reviewReasons: Record<string,string> = {
  SNAPSHOT_SCHEMA_INVALID:'整版申请超过审批快照上限，请拆分后重新校验。',
  NOT_AUTHORIZED:'当前权限不足，请核对申请范围和操作授权。',
  APPROVAL_AUTHORITY_EXPIRED:'审批资格已过期，请重新核实。',
  INDEPENDENT_APPROVER_REQUIRED:'请选择未参与建单、申请、修订或提交的独立审批人。',
  REQUESTER_ID_UNRESOLVED:'申请人标识无法对应系统用户编号，请联系管理员核实人员映射。',
  TECHNICAL_BASIS_UNRESOLVED:'技术依据或变更影响尚未核实，请联系技术负责人。',
  SUPPLY_BASIS_REQUIRED:'采购政策要求提供供应证明，请核实供应来源。',
  SUPPLY_POLICY_UNKNOWN:'供应政策未明确，请联系采购负责人。',
  SHARE_NOT_MOVABLE:'份额已受保护、已执行或去向未明，请核对来源。',
  SOURCE_VERIFICATION_RESTRICTED:'以你当前的权限无法核实来源，请由申请人或有权限的人核对。',
  SOURCE_UNREGISTERED:'来源未登记或登记已失效，请核实当前来源。',
  SOURCE_VERSION_CHANGED:'来源版本已变更，请核对原始分配。',
  SOURCE_POLICY_MISMATCH:'物料、单位、用途或技术依据不符合当前政策，请联系采购负责人核实。',
  ESTIMATE_STALE:'估价已失效，送审前要换。请读取授权物料和估价，选择当前有效的估价。',
  SUPPLIER_STALE:'建议供应商与当前估价不匹配，请重新选择授权估价和建议供应商。',
}

export function uuid(value: unknown): string {
  if (typeof value !== 'string') return ''
  const id = value.toLowerCase()
  return /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/.test(id) && !/^0{8}-(?:0{4}-){3}0{12}$/.test(id) ? id : ''
}
const present = (value: unknown) => typeof value === 'string' && value.trim().length > 0
const seq = (value: string) => typeof value === 'string' && /^[1-9]\d{0,18}$/.test(value)
const instant = (s: string) => present(s) && Number.isFinite(Date.parse(s))
const rv = (v: string) => typeof v === 'string' && /^[A-Za-z0-9+/]{10}[AEIMQUYcgkosw048]=$/.test(v)
const strings = (v: unknown) => Array.isArray(v) && v.every(present)
const digest = (d: Digest) => d?.algorithm === 'sha256' && d.canonicalizationVersion === 'PUR-PR-JCS-1' && /^[a-f0-9]{64}$/.test(d.value)
const reference = (r: SourceRef) => present(r?.owner) && present(r.id) && present(r.version)
const optional = (r: SourceRef | null) => r === null || reference(r)
const own = (o: object, fields: string[]) => !!o && fields.every(k => Object.hasOwn(o,k) && present(Reflect.get(o,k)))
export function same(a: unknown, b: unknown, field = ''): boolean {
  if (a === undefined || b === undefined) return false
  if (typeof a === 'number') return Number.isFinite(a) && a === b
  if (typeof a === 'string' && /^(?:id|.*Id|policyLocator)$/.test(field) && uuid(a)) return uuid(a) === uuid(b)
  if (a === null || b === null || typeof a !== 'object' || typeof b !== 'object') return a === b
  if (Array.isArray(a) || Array.isArray(b)) return Array.isArray(a) && Array.isArray(b) && a.length === b.length
    && a.every((v,i) => Object.hasOwn(b,i) && same(v,b[i]))
  return Object.keys(a).length === Object.keys(b).length && Object.keys(a).every(k =>
    Object.hasOwn(b,k) && same(Reflect.get(a,k),Reflect.get(b,k),k))
}
function validEstimate(e: Estimate) {
  if (e?.kind === 'UNKNOWN') return present(e.reasonCode)
  if (e?.kind === 'NOT_APPLICABLE_WITH_BASIS') return reference(e.basisRef)
  return e?.kind === 'KNOWN' && /^\d{1,15}(\.\d{1,4})?$/.test(e.amount) && /^[A-Z]{3,8}$/.test(e.currencyCode)
    && present(e.priceUom) && instant(e.asOf) && reference(e.basisRef)
}
function metadata(x: Metadata) {
  return validEstimate(x?.estimate) && optional(x.suggestedSupplierRef)
    && ['HARD','REQUESTED','NONE','UNKNOWN'].includes(x.requiredDateConstraint)
    && (x.requiredDate === null ? !['HARD','REQUESTED'].includes(x.requiredDateConstraint) : /^\d{4}-\d\d-\d\d$/.test(x.requiredDate))
}
function validLine(l: Omit<LineInput,'clientLineKey'>) {
  const basis = l?.technicalBasis
  return metadata(l) && own(l,['itemKey','quantity','uomCode','purpose']) && /^\d{1,13}(\.\d{1,8})?$/.test(l.quantity)
    && basis?.itemKey === l.itemKey && basis.purpose === l.purpose && present(basis.siteKey) && present(basis.result)
    && optional(basis.revisionRef) && optional(basis.evidenceRef)
}
export function validIntent(p: Pending): boolean {
  const b = p?.body
  if (p?.resume !== undefined && p.resume !== 'retry' && p.resume !== 'rejected') return false
  if (!uuid(p?.prId) || !present(p.stamp) || p.sent !== true || !own(b,['schema','commandId','reason','expectedBusinessRevision','expectedRowVersion'])
    || !uuid(b.commandId) || b.schema !== 'pur.pr/1.0' || !seq(b.expectedBusinessRevision) || !rv(b.expectedRowVersion)) return false
  if (p.kind === 'submit') return 'policyLocator' in b && !!uuid(b.policyLocator) && seq(p.round ?? '')
  if (p.kind !== 'revisions' || !('content' in b) || !b.content || p.round !== null) return false
  const c = b.content
  return optional(c.requesterRef) && optional(c.departmentRef) && present(c.requestDate) && (c.remarks === null || typeof c.remarks === 'string')
    && Array.isArray(c.lines) && c.lines.length > 0 && c.lines.every(l => l?.kind === 'ADD_MANUAL'
      ? validLine(l.line) && present(l.line.clientLineKey)
      : !!uuid(l?.prLineId) && (l.kind === 'KEEP' || l.kind === 'EDIT_METADATA' && metadata(l)))
}
export function matchesMissing(p:Pending,r:Missing) {
  return validIntent(p) && own(r,['commandId','outcome','effect','errorCode','recordedAt','queryRef'])
    && r.outcome==='NOT_OBSERVED' && uuid(r.commandId)===uuid(p.body.commandId) && r.replayed===false
    && r.provesNoEffect===false && r.effect==='NONE_OBSERVED' && r.errorCode==='NOT_OBSERVED' && r.resource===null
    && instant(r.recordedAt) && r.queryRef==='/api/pur/pr/v1/commands/'+uuid(p.body.commandId)+'?prId='+uuid(p.prId)
}
export function matchesCheck(p:Pending,r:Checked) {
  return validIntent(p) && own(r,['commandId','prId','outcome','eligibility']) && r.outcome==='NOT_OBSERVED'
    && r.provesNoEffect===false && r.eligibility==='UNDETERMINED' && uuid(r.commandId)===uuid(p.body.commandId)
    && uuid(r.prId)===uuid(p.prId) && Object.hasOwn(r,'request') && same(r.request,p.body)
}
export function matchesResult(p: Pending,r: Result): boolean {
  if (!validIntent(p) || !own(r,['commandId','prId','outcome','effect','recordedAt','queryRef'])
    || !own(r.resource,['id','kind','businessRevision','rowVersion']) || !Object.hasOwn(r,'request')
    || !same(p.body,r.request) || uuid(r.commandId) !== uuid(p.body.commandId) || typeof r.replayed !== 'boolean'
    || uuid(r.prId) !== uuid(p.prId) || uuid(r.resource.id) !== uuid(p.prId) || !instant(r.recordedAt)
    || r.errorCode !== null || !rv(r.resource.rowVersion) || r.resource.rowVersion === p.body.expectedRowVersion
    || r.queryRef !== '/api/pur/pr/v1/commands/' + uuid(p.body.commandId) + '?prId=' + uuid(p.prId)) return false
  return p.kind === 'submit'
    ? r.outcome === 'PENDING' && r.effect === 'PR_SUBMITTED' && r.resource.kind === 'REQUEST' && !!uuid(r.submissionId)
      && r.round === p.round && r.resource.businessRevision === p.body.expectedBusinessRevision
    : r.outcome === 'SUCCEEDED' && r.effect === 'PR_REVISED' && r.resource.kind === 'REVISION' && r.submissionId === null
      && r.round === null && r.resource.businessRevision === String(BigInt(p.body.expectedBusinessRevision)+1n)
}
export function validValidation(v: Validation,pr: string,n: string,version: string) {
  return !!uuid(pr) && uuid(v?.prId) === uuid(pr) && seq(n) && v.businessRevision === n && rv(version) && v.rowVersion === version
    && digest(v.contentDigest) && digest(v.sourceLedgerDigest) && v.isExecutionPermit === false && instant(v.checkedAt)
    && strings(v.blockers) && strings(v.warnings) && v.validForSubmit === v.canSubmit && v.canSubmit === !v.blockers.length
    && present(v.documentState) && v.validForConversion === false && typeof v.validForRestructure === 'boolean'
    && Array.isArray(v.issues) && v.issues.every(x => !!uuid(x?.prLineId) && present(x.code))
}
export function validContext(c: Context,v: Validation) {
  const q = c?.oaSubjectQuery
  return v.canSubmit && uuid(c?.prId) === uuid(v.prId) && c.rowVersion === v.rowVersion && c.businessRevision === v.businessRevision
    && same(c.contentDigest,v.contentDigest) && reference(c.policyRef) && c.policyRef.owner === 'Main Procurement Policy'
    && !!uuid(c.policyLocator) && uuid(c.policyRef.id) === uuid(c.policyLocator) && digest(c.policyDigest) && seq(c.round)
    && q?.businessOwner === 'MainProcurement' && q.bizType === 'PUR_PR' && q.subjectKind === 'PURCHASE_REQUEST_APPROVAL'
    && uuid(q.subjectId) === uuid(v.prId) && same(c.actions,['SUBMIT']) && instant(c.asOf)
}
export async function validRevision(v: Revision,pr: string,n: string,current: string,version: string) {
  if (!v || !uuid(pr) || uuid(v.prId) !== uuid(pr) || v.businessRevision !== n || !seq(n) || v.currentRevision !== current
    || !seq(current) || BigInt(n)>BigInt(current) || v.rowVersion !== version || !rv(version) || !digest(v.contentDigest)
    || !instant(v.createdAt) || !uuid(v.createdBy) || !strings(v.differences) || !present(v.prNo) || !uuid(v.scope?.tenantId)
    || !present(v.scope?.environmentId) || !present(v.legalEntityKey) || !present(v.siteKey) || !present(v.requestDate)
    || !optional(v.requesterRef) || !optional(v.departmentRef) || !['MANUAL','PLAN','RESTRUCTURE'].includes(v.sourceKind)
    || v.predecessorRevision !== (n === '1' ? null : String(BigInt(n)-1n)) || !Array.isArray(v.lines) || !v.lines.length) return false
  const ids = new Set<string>()
  if (!v.lines.every((l,i) => {
    const id = uuid(l?.prLineId)
    if (!id || ids.has(id) || l.lineNo !== i+1 || !validLine(l) || l.technicalBasis.siteKey !== v.siteKey
      || !['ACTIVE','CANCELLED'].includes(l.lineState) || !Array.isArray(l.lineageRefs) || !l.lineageRefs.every(reference)) return false
    ids.add(id)
    return Array.isArray(l.sourceShares) && l.sourceShares.length && l.sourceShares.every(s =>
      reference(s?.grantRef) && s.grantRef.owner === 'Main Procurement' && !!uuid(s.grantRef.id) && reference(s.conversionEvidenceRef)
      && own(s,['rootOwner','rootKey','generation','sourceBusinessVersion','quantity','sourceUom','canonicalQuantity',
        'conversionNumerator','conversionDenominator','conversionAlgorithm']) && s.canonicalUom === l.uomCode
      && same(s.technicalBasis,l.technicalBasis) && s.provenance?.owner === s.rootOwner
      && own(s.provenance,['sourceKind','sourceId','sourceLineId','authorizationScopeId']))
  })) return false
  const bytes = Uint8Array.from(atob(v.canonicalBytesBase64),s => s.charCodeAt(0))
  const hash = await crypto.subtle.digest('SHA-256',bytes)
  const frozen = JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes))
  const content = { scope:v.scope,prId:v.prId,businessRevision:n,legalEntityKey:v.legalEntityKey,siteKey:v.siteKey,
    requestDate:v.requestDate,requesterRef:v.requesterRef,departmentRef:v.departmentRef,remarks:v.remarks,lines:v.lines }
  return Array.from(new Uint8Array(hash),b => b.toString(16).padStart(2,'0')).join('') === v.contentDigest.value && same(content,frozen)
}
