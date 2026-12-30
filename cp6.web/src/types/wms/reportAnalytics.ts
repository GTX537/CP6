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
  definition: 'STOCK_POSITION/1' | 'WAREHOUSE_ANALYTICS/2'; mode: Mode; poolIds: string[]; asOf: Nullable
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
  occurrence?: { schema: string; kind: string; mode: string; producer: string; occurrenceDigest: string; effectDigest: string; sourceKind?: string }
  nativeHead: { nativeRef: SourceRef; schema: string; digestDomain: string; stream: string; frontier: string } | null
  claim: { claimId: string; revision: string; granted: string; unbacked: string; reservedUnallocated: string
    allocatedUnpicked: string; pickedNotIssued: string; consumedNet: string; releasedNet: string } | null
}
interface Card {
  metric: string; warehouse: string; siteId: Nullable; localDate: Nullable
  calendarRevision: Nullable; count: number | null; unresolved: number | null; reason: Nullable; membershipDigest: Nullable
}
interface Calendar {
  warehouse: string; siteId: Nullable; zone: Nullable; revision: Nullable; day: Nullable; reason: Nullable
}
interface Month {
  poolId: string; warehouse: string; product: string; owner: string; ownerCode: Nullable; unit: Nullable; unitVersion: Nullable
  opening: Nullable; inbound: Nullable; outbound: Nullable; adjustment: Nullable; closing: Nullable
  transferNet: Nullable; returns: Nullable; reason: Nullable
}
interface Abc {
  metric: 'QUANTITY' | 'FREQUENCY'; productOwner: string; productId: string; product: string
  owner: Nullable; ownerCode: Nullable; unit: Nullable; unitVersion: Nullable
  score: Nullable; cumulative: Nullable; denominator: Nullable; rank: number | null; grade: Nullable; state: string
}
interface AgeRange {
  poolId: string; rootId: string; from: string; to: string; quantity: string
  receivedAt: Nullable; enteredAt: Nullable; demandAt: Nullable; ageDays: number | null; locationDays: number | null
  bucket: string; handlingIdle: boolean | null; demandIdle: boolean | null
}
interface Rate { numerator: number | null; denominator: number | null; rate: Nullable; state: string }
interface Bridge {
  start: string; end: string; schema: Nullable; cut: Nullable; observedAt: Nullable; digest: Nullable
  transport: Rate; business: Rate; application: Rate; failedRetryQueue: number | null; dead: number | null
  inFlight: number | null; pending: number | null; applicationUnknown: number | null
  recent: Array<{ id: string; createdAt: string; transport: string; application: string; businessId: string }>
}
export interface WarehouseAnalysis {
  schema: string; sourceCut: string; sourceDigest: string; asOf: string; algorithm: string; idleDays: number
  period: string; scope: string; calendars: Calendar[]; months: Month[]; abc: Abc[]
  totalRanges: number; ranges: AgeRange[]; bridge: Bridge; reasons: string[]
}
export interface ReportPage {
  analysis?: WarehouseAnalysis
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
  const o = e.occurrence
  if (o !== undefined && (!has(o,'schema kind mode producer occurrenceDigest effectDigest') ||
      e.kind !== 'MOVEMENT' || !uuid(e.movementId) || e.position !== 'LOCATION' ||
      (e.owner === 'WMS-IN-01'
        ? !has(o,'sourceKind') || o.sourceKind !== 'RMA_RECEIPT' || o.producer !== 'WMS-IN-01' ||
          !['RECEIPT','RETURN'].includes(o.kind) || e.reversesLegId !== null || !quantity(e.signedQuantity) || Number(e.signedQuantity) <= 0
        : e.owner !== 'WMS-STOCK-01' || o.sourceKind !== undefined) ||
      o.schema !== 'STK-SOURCE-EXECUTION-1' || !['REAL','DEMO'].includes(o.mode) || !nonempty(o.producer) ||
      !['RECEIPT','SHIP','CONSUME','MOVE','RETURN','TRANSIT_DISPATCH','TRANSIT_RECEIVE','ADJUSTMENT'].includes(o.kind) ||
      !hex(o.occurrenceDigest) || !hex(o.effectDigest))) return false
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
    (v.definition !== 'STOCK_POSITION/1' && v.definition !== 'WAREHOUSE_ANALYTICS/2') || !pools(v.poolIds)) return false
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

function validAnalysis(a: WarehouseAnalysis | undefined, page: ReportPage) {
  if (!a || !has(a,'schema sourceCut sourceDigest asOf algorithm idleDays period scope calendars months abc totalRanges ranges bridge reasons') ||
    a.schema !== 'WAREHOUSE_ANALYTICS/2' || !sameId(a.sourceCut,page.source.cutId) || a.sourceDigest !== page.source.contentDigest ||
    a.asOf !== page.asOf || a.algorithm !== 'END_CUMULATIVE_LE_V1' || a.idleDays !== 90 ||
    a.period !== 'SITE_MONTH_TO_DATE' || a.scope !== 'REQUESTED_POOLS' ||
    !Array.isArray(a.reasons) || !a.reasons.every(r => nonempty(r) && page.reasons.includes(r)) ||
    !Array.isArray(a.months) || a.months.length !== page.request.poolIds.length ||
    !a.months.every((m,i) => sameId(m?.poolId,page.request.poolIds[i])) ||
    !Array.isArray(a.abc) || !Array.isArray(a.calendars) || !Array.isArray(a.ranges) || !count(a.totalRanges) ||
    a.ranges.length !== Math.min(100,Math.max(0,a.totalRanges-page.offset))) return false
  const textOrNull = (s: unknown) => s === null || nonempty(s)
  const timeOrNull = (s: unknown) => s === null || time(s)
  const q = (s: unknown) => s === null || quantity(s)
  const n = (v: unknown) => v === null || count(v)
  const date = (v: unknown) => v === null || Number.isSafeInteger(v)
  const flag = (v: unknown) => v === null || typeof v === 'boolean'
  const b = a.bridge
  if (!has(b,'start end schema cut observedAt digest transport business application failedRetryQueue dead inFlight pending applicationUnknown recent') ||
    !time(b.start) || !time(b.end) || b.end !== page.asOf || Date.parse(b.start) >= Date.parse(b.end) ||
    !(b.cut === null ? b.schema === null && b.observedAt === null && b.digest === null :
      nonempty(b.cut) && b.schema === 'INT-OPS/1' && time(b.observedAt) && hex(b.digest)) ||
    ![b.dead,b.failedRetryQueue,b.pending,b.inFlight,b.applicationUnknown].every(n) ||
    !Array.isArray(b.recent) || b.recent.length > 10 ||
    !b.recent.every(e => has(e,'id createdAt transport application businessId') && nonempty(e.id) && time(e.createdAt) &&
      nonempty(e.transport) && nonempty(e.application) && nonempty(e.businessId))) return false
  if (![b.transport,b.business,b.application].every(r => has(r,'numerator denominator rate state') &&
    (r.state === 'KNOWN' ? nonempty(r.rate) && /^(0(\.\d+)?|1)$/.test(r.rate) && count(r.numerator) && count(r.denominator) &&
      r.denominator > 0 && r.numerator <= r.denominator : r.rate === null &&
      (r.state === 'NO_DATA' ? r.numerator === 0 && r.denominator === 0 :
        r.state === 'UNKNOWN' && r.numerator === null && r.denominator === null)))) return false
  return a.calendars.every(c => has(c,'warehouse siteId zone revision day reason') && nonempty(c.warehouse) &&
    (c.reason === null ? uuid(c.siteId) && nonempty(c.zone) && nonempty(c.revision) && nonempty(c.day) && /^\d{4}-\d\d-\d\d$/.test(c.day) :
      nonempty(c.reason) && c.siteId === null && c.zone === null && c.revision === null && c.day === null)) &&
    a.months.every(m => has(m,'poolId warehouse product owner ownerCode unit unitVersion opening inbound outbound adjustment closing transferNet returns reason') &&
      nonempty(m.warehouse) && nonempty(m.product) && nonempty(m.owner) && [m.unit,m.unitVersion,m.ownerCode].every(textOrNull) &&
      a.calendars.some(c => c.warehouse === m.warehouse) && textOrNull(m.reason) &&
      (m.reason === 'RETURN_SOURCE_UNKNOWN'
        ? m.returns === null && a.reasons.includes(m.reason) &&
          [m.opening,m.inbound,m.outbound,m.adjustment,m.closing,m.transferNet].every(quantity)
        : [m.opening,m.inbound,m.outbound,m.adjustment,m.closing,m.transferNet,m.returns].every(m.reason ? q : quantity))) &&
    a.abc.every(r => has(r,'metric productOwner productId product owner ownerCode unit unitVersion score cumulative denominator rank grade state') &&
      [r.productOwner,r.productId,r.product].every(nonempty) && textOrNull(r.ownerCode) &&
      (r.metric === 'FREQUENCY' ? r.owner === null && r.unit === null && r.unitVersion === null :
        r.metric === 'QUANTITY' && [r.owner,r.unit,r.unitVersion].every(nonempty)) &&
      [r.score,r.cumulative,r.denominator].every(v => v === null || (r.metric === 'QUANTITY' ? quantity(v) : nonempty(v) && /^\d+$/.test(v))) &&
      (r.state === 'RANKED' ? count(r.rank) && r.rank > 0 && nonempty(r.grade) && ['A','B','C'].includes(r.grade) &&
        [r.score,r.cumulative,r.denominator].every(nonempty) : r.grade === null && r.rank === null &&
        ['NO_DATA','NO_ACTIVITY','UNRESOLVED','INCOMPLETE_DENOMINATOR'].includes(r.state))) &&
    a.ranges.every(r => has(r,'poolId rootId from to quantity receivedAt enteredAt demandAt ageDays locationDays bucket handlingIdle demandIdle') &&
      page.request.poolIds.some(id => sameId(id,r.poolId)) && uuid(r.rootId) && [r.from,r.to,r.quantity].every(quantity) &&
      [r.receivedAt,r.enteredAt,r.demandAt].every(timeOrNull) && date(r.ageDays) && date(r.locationDays) &&
      ['D0_30','D31_60','D61_90','OVER_90','UNKNOWN','FUTURE_ANOMALY'].includes(r.bucket) &&
      flag(r.handlingIdle) && flag(r.demandIdle))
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
  if (p.request.definition === 'WAREHOUSE_ANALYTICS/2' ? !validAnalysis(p.analysis,p) : p.analysis !== undefined) return false
  if (p.rows.length !== part(p.totalRows) || p.evidence.length !== part(p.totalEvidence) ||
      (Math.max(p.totalRows,p.totalEvidence,p.analysis?.totalRanges ?? 0) > offset + 100 ? !uuid(p.nextCursor) : p.nextCursor !== null)) return false
  const stable = ({ offset: _a, nextCursor: _b, rows: _c, evidence: _d, analysis, ...rest }: ReportPage) =>
    analysis ? { ...rest, analysis: { ...analysis, ranges: [] } } : rest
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
