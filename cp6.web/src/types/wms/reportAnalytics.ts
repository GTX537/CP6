export type Mode = 'CURRENT' | 'ORIGINAL_KNOWN' | 'RESTATED'
export interface AnalyticsScope {
  tenantId: string; actorId: string; revision: string; reportId: string | null; digest: string | null
}
type Nullable = string | null
interface SourceRef { owner: string; id: string; version: string; digest: string }
interface Use {
  action: string
  purposeRef: { id: string; version: string }
  demandRef: SourceRef | null
  technicalRequirementRef: SourceRef | null
}
export interface UseContext {
  cutId: string; revision: string; requestedUse: Use; poolIds: string[]; evaluations: Mode[]
}
export interface AnalyticsRequest {
  definition: 'STOCK_POSITION/1'; mode: Mode; poolIds: string[]; asOf: Nullable
  originalOperationId: Nullable; context: UseContext | null
}
export interface ExportRequest { reportId: string; format: 'CSV' | 'JSON' }
interface Frontier { poolId: string; sequence: Nullable; movementId: Nullable; rowVersion: Nullable }
interface Manifest {
  cutId: string; anchorPoolId: string; poolIds: string[]; previousCutId: Nullable
  requestedUse: Use | null; evaluation: 'CURRENT' | 'EFFECTIVE_RESTATED'; effectiveAt: Nullable
  schema: string; digestDomain: string; observedAt: string; nativeFrontier: Frontier[]
  coverage: 'COMPLETE' | 'UNKNOWN'; reason: Nullable; factCount: number; pageSize: number; contentDigest: string
}
interface Position {
  poolId: string; warehouse: string; location: Nullable; product: string; lot: string
  owner: string; ownerCode: Nullable; unit: Nullable; unitVersion: Nullable; position: string; account: Nullable
  quantity: Nullable; allocated: Nullable; free: Nullable; freeState: string; quantityReason: Nullable
  controlReason: Nullable; value: Nullable; currency: Nullable; valueReason: Nullable
}
interface Total {
  owner: string; ownerCode: Nullable; unit: string; unitVersion: string; position: string; quantity: Nullable; reason: Nullable
}
interface Evidence extends SourceRef {
  poolId: string; kind: string; schema: string; digestDomain: string; legId: Nullable; oppositeLegId: Nullable
  reversesLegId: Nullable; position: Nullable; signedQuantity: Nullable; effectiveAt: Nullable
  ranges: Array<{ rootId: string; from: string; to: string }>
  rootId: Nullable; account: Nullable; lineKey: Nullable; movementId: Nullable; executionKey: Nullable
  nativeHead: { nativeRef: SourceRef; schema: string; digestDomain: string; stream: string; frontier: string } | null
  claim: { claimId: string; revision: string; granted: string; unbacked: string; reservedUnallocated: string
    allocatedUnpicked: string; pickedNotIssued: string; consumedNet: string; releasedNet: string } | null
}
interface Card {
  metric: string; warehouse: string; siteId: Nullable; localDate: Nullable
  calendarRevision: Nullable; count: number | null; unresolved: number | null; reason: Nullable; membershipDigest: Nullable
}
export interface ReportPage {
  operationId: string; request: AnalyticsRequest; state: string; digest: string; source: Manifest
  asOf: string; consistency: string; reasons: string[]; totalRows: number; totalEvidence: number
  offset: number; nextCursor: Nullable; rows: Position[]; totals: Total[]; evidence: Evidence[]; cards: Card[]
  cardsObservedAt: Nullable; cardsDefinition: string
}
export interface ExportReceipt extends ExportRequest {
  operationId: string; reportDigest: string; rowCount: number; byteCount: number; sha256: string; expiresAt: string
}
export type Pending =
  | { resource: 'reports'; id: string; body: AnalyticsRequest }
  | { resource: 'exports'; id: string; body: ExportRequest; digest: string; count: number }

export function uuid(value: unknown): value is string {
  return typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
    && value !== '00000000-0000-0000-0000-000000000000'
}
const nonempty = (s: unknown): s is string => typeof s === 'string' && s.trim().length > 0
const hex = (s: unknown): s is string => nonempty(s) && /^[a-f0-9]{64}$/.test(s)
const count = (n: unknown): n is number => typeof n === 'number' && Number.isSafeInteger(n) && n >= 0
const time = (s: unknown): s is string => nonempty(s) && /T.*(?:Z|[+-]\d\d:\d\d)$/.test(s) && Number.isFinite(Date.parse(s))
const quantity = (n: unknown) => nonempty(n) && /^-?(?:0|[1-9]\d{0,29})\.\d{8}$/.test(n)
const object = (v: unknown): v is Record<string, unknown> => !!v && typeof v === 'object' && !Array.isArray(v)
const has = (value: unknown, fields: string) => object(value) && fields.split(' ').every(k =>
  Object.hasOwn(value, k) && value[k] !== undefined)
const sameId = (a: unknown, b: unknown) => uuid(a) && uuid(b) && a.toLowerCase() === b.toLowerCase()

function canonical(value: unknown, normalize = false): string {
  if (Array.isArray(value)) return '[' + value.map(v => canonical(v, normalize)).join(',') + ']'
  if (object(value)) return '{' + Object.keys(value).sort().map(k => JSON.stringify(k) + ':' + canonical(value[k], normalize)).join(',') + '}'
  if (value === undefined || typeof value === 'number' && !Number.isFinite(value)) throw new Error('INVALID_VALUE')
  if (normalize && uuid(value)) return JSON.stringify(value.toLowerCase())
  return JSON.stringify(value)
}
function same(a: unknown, b: unknown) { return canonical(a, true) === canonical(b, true) }

export async function sha256(bytes: ArrayBuffer): Promise<string> {
  const digest = await crypto.subtle.digest('SHA-256', bytes)
  return Array.from(new Uint8Array(digest), b => b.toString(16).padStart(2, '0')).join('')
}
export async function unpack(value: unknown): Promise<unknown> {
  if (!object(value) || value.code !== 0 || !object(value.data) || !hex(value.proof)) return null
  const bytes = new TextEncoder().encode('WMS-ANALYTICS-RESPONSE/1\0' + canonical(value.data))
  return await sha256(bytes.buffer) === value.proof ? value.data : null
}
function reference(v: unknown) {
  return v === null || object(v) && has(v, 'owner id version digest') &&
    nonempty(v.owner) && nonempty(v.id) && nonempty(v.version) && hex(v.digest)
}
function validSource(e: Evidence) {
  if (!has(e,'rootId account lineKey movementId executionKey nativeHead claim')) return false
  if (e.kind === 'MOVEMENT') return hex(e.legId) && hex(e.oppositeLegId) && hex(e.account) &&
    nonempty(e.lineKey) && nonempty(e.executionKey) && quantity(e.signedQuantity) &&
    (e.movementId === null || uuid(e.movementId)) && (e.reversesLegId === null || hex(e.reversesLegId))
  if (e.kind === 'ROOT') return uuid(e.rootId)
  if (e.kind === 'CLAIM') {
    const claim = e.claim
    return !!claim && has(claim,'claimId revision granted unbacked reservedUnallocated allocatedUnpicked pickedNotIssued consumedNet releasedNet') &&
      e.owner === 'WMS-STOCK-01' && sameId(e.id,claim.claimId) && claim.revision === e.version &&
      [claim.granted,claim.unbacked,claim.reservedUnallocated,claim.allocatedUnpicked,claim.pickedNotIssued,claim.consumedNet,claim.releasedNet].every(quantity)
  }
  const head = e.nativeHead
  return !!head && has(head,'nativeRef schema digestDomain stream frontier') && head.schema === e.schema &&
    head.digestDomain === e.digestDomain && nonempty(head.stream) && nonempty(head.frontier) &&
    same(head.nativeRef,{ owner:e.owner,id:e.id,version:e.version,digest:e.digest })
}
function use(v: unknown): v is Use {
  return object(v) && has(v, 'action purposeRef demandRef technicalRequirementRef') &&
    nonempty(v.action) && ['RESERVE','ALLOCATE','PICK','SHIP','CONSUME','MOVE','RECEIVE','RETURN','ADJUST','CORRECT'].includes(v.action) &&
    object(v.purposeRef) && has(v.purposeRef, 'id version') && nonempty(v.purposeRef.id) && nonempty(v.purposeRef.version) &&
    reference(v.demandRef) && reference(v.technicalRequirementRef)
}
function pools(v: unknown): v is string[] {
  return Array.isArray(v) && v.length > 0 && v.length <= 200 && v.every(uuid) && new Set(v.map(id => id.toLowerCase())).size === v.length
}
export function validContext(v: unknown, cut: string, ids: string[]): v is UseContext {
  return object(v) && has(v, 'cutId revision requestedUse poolIds evaluations') && sameId(v.cutId, cut) &&
    hex(v.revision) && use(v.requestedUse) && pools(v.poolIds) && same(v.poolIds, ids) &&
    same(v.evaluations, ['CURRENT','ORIGINAL_KNOWN','RESTATED'])
}
export function validInput(v: unknown): v is AnalyticsRequest {
  if (!object(v) || !has(v, 'definition mode poolIds asOf originalOperationId context') ||
    v.definition !== 'STOCK_POSITION/1' || !pools(v.poolIds)) return false
  if (v.context !== null && (!object(v.context) || !uuid(v.context.cutId) || !validContext(v.context, v.context.cutId, v.poolIds))) return false
  if (v.mode === 'CURRENT') return v.asOf === null && v.originalOperationId === null
  return time(v.asOf) && (v.mode === 'ORIGINAL_KNOWN' && uuid(v.originalOperationId) ||
    v.mode === 'RESTATED' && v.originalOperationId === null && v.context !== null)
}

export function validScope(value: unknown, reportId?: string): value is AnalyticsScope {
  return object(value) && has(value,'tenantId actorId revision reportId digest') &&
    uuid(value.tenantId) && uuid(value.actorId) && hex(value.revision) &&
    (reportId === undefined ? value.reportId === null && value.digest === null :
      sameId(value.reportId,reportId) && hex(value.digest))
}

export function validPending(v: unknown): v is Pending {
  if (!object(v) || !uuid(v.id) || !has(v,'resource id body')) return false
  if (v.resource === 'reports') return validInput(v.body)
  return v.resource === 'exports' && object(v.body) && has(v.body,'reportId format') &&
    uuid(v.body.reportId) && (v.body.format === 'CSV' || v.body.format === 'JSON') && hex(v.digest) && count(v.count)
}

export function requestEqual(a: AnalyticsRequest, b: AnalyticsRequest) {
  if (!validInput(a) || !validInput(b)) return false
  if (a.asOf && b.asOf && Date.parse(a.asOf) === Date.parse(b.asOf)) {
    const fraction = (s: string) => (s.match(/\.(\d+)/)?.[1] ?? '').padEnd(7, '0')
    if (fraction(a.asOf) !== fraction(b.asOf)) return false
    return same({ ...a, asOf: b.asOf }, b)
  }
  return same(a, b)
}

interface Registration {
  operationId: string
  resource: Pending['resource']
  body: AnalyticsRequest | ExportRequest
  state: 'REGISTERED' | 'NOT_REGISTERED' | 'REJECTED_BEFORE_REGISTRATION' | 'REJECTED' | 'RETIRED'
  reason?: string
}

export function validRegistration(value: unknown, op: Pending): value is Registration {
  if (!validPending(op) || !object(value) || !has(value,'operationId resource body state') ||
      !sameId(value.operationId,op.id) || value.resource !== op.resource) return false
  if (value.state === 'REJECTED' || value.state === 'REJECTED_BEFORE_REGISTRATION') {
    if (!Object.hasOwn(value,'reason') || !nonempty(value.reason)) return false
    if (value.state === 'REJECTED') {
      if (op.resource !== 'reports' ||
          !['REPORT_TIME_OUTSIDE_CUT','REPORT_LIMIT','METRIC_OVERFLOW','INCONSISTENT_CUT'].includes(value.reason)) return false
    } else if (!['REPORT_NOT_FOUND','REPORT_QUERY_INVALID'].includes(value.reason) &&
        !(op.resource === 'reports' && ['REPORT_DEFINITION_CHANGED','REPORT_TIME_OUTSIDE_CUT','REPORT_LIMIT'].includes(value.reason))) return false
    if (value.reason === 'REPORT_TIME_OUTSIDE_CUT' && (op.resource !== 'reports' || !op.body.asOf)) return false
  } else if (Object.hasOwn(value,'reason') ||
      value.state !== 'REGISTERED' && value.state !== 'NOT_REGISTERED' && value.state !== 'RETIRED') return false
  if (op.resource === 'reports') return validInput(value.body) && requestEqual(value.body,op.body)
  return object(value.body) && has(value.body,'reportId format') && same(value.body,op.body)
}

export function validPage(value: unknown, id: string, expected?: AnalyticsRequest, prior?: ReportPage, offset = 0): value is ReportPage {
  const p = value as ReportPage
  if (!has(p,'operationId request state digest source asOf consistency reasons totalRows totalEvidence offset nextCursor rows totals evidence cards cardsDefinition cardsObservedAt') ||
      !sameId(id, p.operationId) || !validInput(p.request) || expected && !requestEqual(expected,p.request) ||
      !hex(p.digest) || !time(p.asOf) || p.consistency !== 'NATIVE_FRONTIERS_ONLY' || p.cardsDefinition !== 'OPS-CARDS-1' ||
      !count(p.totalRows) || !count(p.totalEvidence) || !count(p.offset) || p.offset !== offset ||
      !Array.isArray(p.rows) || !Array.isArray(p.evidence) || !Array.isArray(p.totals) || !Array.isArray(p.cards) ||
      !Array.isArray(p.reasons) || !p.reasons.every(nonempty) ||
      p.state !== (p.reasons.length ? 'READY_PARTIAL' : 'READY_COMPLETE')) return false
  const s = p.source
  if (!has(s,'cutId anchorPoolId poolIds previousCutId requestedUse evaluation effectiveAt schema digestDomain observedAt nativeFrontier coverage reason factCount pageSize contentDigest') ||
      !uuid(s.cutId) || !pools(s.poolIds) || !sameId(s.anchorPoolId,s.poolIds[0]) || !same(p.request.poolIds,s.poolIds) ||
      !same(p.request.context?.requestedUse ?? null,s.requestedUse) || !time(s.observedAt) ||
      s.schema !== 'WMS-STOCK-QUERY-1' || s.digestDomain !== 'STK-SOURCE-CUT/1' || !hex(s.contentDigest) ||
      !count(s.factCount) || !s.factCount || !count(s.pageSize) || !s.pageSize || s.pageSize > 200 ||
      !['UNKNOWN','COMPLETE'].includes(s.coverage) || s.coverage === 'UNKNOWN' && !nonempty(s.reason) ||
      !Array.isArray(s.nativeFrontier) || s.nativeFrontier.length !== s.poolIds.length ||
      !s.nativeFrontier.every((f,i) => has(f,'poolId sequence movementId rowVersion') && sameId(f.poolId,s.poolIds[i]) &&
        (f.sequence === null ? f.movementId === null && f.rowVersion === null :
          nonempty(f.sequence) && /^\d+$/.test(f.sequence) && uuid(f.movementId) && nonempty(f.rowVersion)))) return false
  const current = p.request.mode === 'CURRENT'
  if (p.asOf !== (p.request.asOf ?? s.observedAt) || Date.parse(p.asOf) > Date.parse(s.observedAt) ||
      current && (s.evaluation !== 'CURRENT' || s.effectiveAt !== null || !time(p.cardsObservedAt)) ||
      !current && p.cardsObservedAt !== null ||
      p.request.mode === 'RESTATED' && (s.evaluation !== 'EFFECTIVE_RESTATED' || s.effectiveAt !== p.asOf)) return false
  const part = (n: number) => Math.min(100, Math.max(0, n - offset))
  if (p.rows.length !== part(p.totalRows) || p.evidence.length !== part(p.totalEvidence) ||
      (Math.max(p.totalRows,p.totalEvidence) > offset + 100 ? !uuid(p.nextCursor) : p.nextCursor !== null)) return false
  const stable = ({ offset: _a, nextCursor: _b, rows: _c, evidence: _d, ...rest }: ReportPage) => rest
  if (prior && !same(stable(prior), stable(p))) return false
  return p.rows.every(r => has(r,'poolId warehouse location product lot owner ownerCode unit unitVersion position account quantity allocated free freeState quantityReason controlReason value currency valueReason') &&
    s.poolIds.some(x => sameId(x,r.poolId)) && nonempty(r.warehouse) && nonempty(r.product) && typeof r.lot === 'string' &&
    nonempty(r.owner) && ['LOCATION','TRANSIT','EXTERNAL','CONSUMED','VOID'].includes(r.position) &&
    (r.quantity === null ? nonempty(r.quantityReason) : quantity(r.quantity)) &&
    (r.allocated === null || current && quantity(r.allocated)) && ['KNOWN','UNKNOWN','NOT_EVALUATED'].includes(r.freeState) &&
    (r.freeState === 'KNOWN' ? current && !!p.request.context && quantity(r.free) : r.free === null) &&
    r.value === null && r.currency === null && nonempty(r.valueReason)) &&
    p.totals.every(t => has(t,'owner ownerCode unit unitVersion position quantity reason') && nonempty(t.unit) &&
      nonempty(t.unitVersion) && nonempty(t.owner) && (t.quantity === null ? nonempty(t.reason) : quantity(t.quantity))) &&
    p.evidence.every(e => has(e,'poolId kind owner id version digest schema digestDomain legId oppositeLegId reversesLegId position signedQuantity effectiveAt ranges') &&
      s.poolIds.some(x => sameId(x,e.poolId)) && nonempty(e.kind) && reference(e) && nonempty(e.schema) && nonempty(e.digestDomain) && validSource(e) &&
      (e.signedQuantity === null || quantity(e.signedQuantity)) && (e.effectiveAt === null || time(e.effectiveAt)) &&
      Array.isArray(e.ranges) && e.ranges.every(r => has(r, 'rootId from to') && uuid(r.rootId) && nonempty(r.from) && nonempty(r.to))) &&
    p.cards.every(c => has(c,'metric warehouse siteId localDate calendarRevision count unresolved reason membershipDigest') &&
      nonempty(c.metric) && nonempty(c.warehouse) && (c.count === null ? nonempty(c.reason) :
        current && count(c.count) && count(c.unresolved) && hex(c.membershipDigest)))
}

export function validExport(value: unknown, pending: Pending): value is ExportReceipt {
  const e = value as ExportReceipt
  return validPending(pending) && pending.resource === 'exports' &&
    has(e,'operationId reportId reportDigest format rowCount byteCount sha256 expiresAt') &&
    sameId(e.operationId,pending.id) && sameId(e.reportId,pending.body.reportId) &&
    e.reportDigest === pending.digest && e.format === pending.body.format && e.rowCount === pending.count &&
    count(e.byteCount) && e.byteCount > 0 && hex(e.sha256) && time(e.expiresAt)
}
