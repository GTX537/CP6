import { masterUuid as uuid } from '@/types/wms/warehouseOwner'

type Ref = { owner: string; id: string; version: string; digest: string }
type Member = {
  sourceId: string; locationId: string; mode: 'CREATE' | 'REUSE_EXISTING'; code: string; revision: string
  change: 'INSERT' | 'UPDATE' | 'CHECK' | 'MISSING' | 'LEGACY'
  plannedCode: string | null; level: number | null; parentId: string | null; mapping: Ref
}
type Plan = {
  warehouseId: string; canonicalId: string; consumerOperationId: string; precheckId: string
  site: Ref; definition: Ref; publicationRef: string; publicationVersion: string
  layout: string; baseLayout: string; baseReceipt: string | null; kind: 'FULL_SNAPSHOT' | 'DELTA'
  rawDigest: string; semanticDigest: string; memberManifestDigest: string; cutDigest: string; members: Member[]
}
type Write = {
  sourceId: string; locationId: string; operationId: string; action: string; effect: string
  locationEtag: string; binDigest: string; nativeDigest: string
}
type Receipt = {
  reference: Ref; canonicalId: string; executionId: string; semanticDigest: string; writeSetDigest: string; writeSet: Write[]
}
export type Step = { kind: 'ADOPT' | 'LOOKUP_PROTECTION' | 'CONTINUE_BUSINESS' | 'ABANDON' | 'CONFIRM_COMMITTED' | 'RELEASE_SEALED'
  attemptId: string; attemptRevision: string; executionRevision: string }
export type Command = { operationId: string; canonicalId: string; semanticDigest: string; step: Step; etag: string }
export type AdoptionView = {
  plan: Plan; transport: 'RECEIVED'; check: 'READY' | 'STALE' | 'PARTIAL_LEGACY' | 'MISSING_FROM_SNAPSHOT' | 'INCOMPLETE_TARGET'
  state: 'OPEN' | 'PREPARING' | 'READY' | 'APPLIED' | 'SEALED_NO_EFFECT'
  postCommit: 'NONE' | 'CONFIRMED' | 'CONFIRM_PENDING' | 'RELEASE_PENDING' | 'RELEASED'
  etag: string; next: Step | null; abandon: Step | null; receipt: Receipt | null; closure: Ref | null
  command: Command | null; admissionGrant: false; runtime: 'UNPROVEN'
}
export type Pending = { stamp: string; original: AdoptionView; command: Command; state: 'UNKNOWN' | 'ROLLED_BACK' }
export type Registration = {
  warehouseId: string; command: Command; registration: 'REGISTERED' | 'NOT_REGISTERED' | 'REJECTED_BEFORE_REGISTRATION'
  result?: AdoptionView | null; reason?: string | null
}

export function noStore(raw: unknown, headers: Record<string, unknown>, _status?: number) {
  if (!/(^|,)\s*no-store\s*(,|$)/i.test(String(headers['cache-control']))) throw new Error('CACHE_POLICY_UNKNOWN')
  return typeof raw === 'string' ? JSON.parse(raw) : raw
}

const text = (s: unknown, max = 100) => typeof s === 'string' && !!s && s.trim() === s && s.length <= max
const hash = (s: unknown) => typeof s === 'string' && /^[0-9a-f]{64}$/.test(s)
const rev = (s: unknown) => typeof s === 'string' && /^[1-9]\d{0,18}$/.test(s) && BigInt(s) <= 9223372036854775807n
const id = (a: unknown, b: unknown) => uuid(a) && uuid(b) && a.toLowerCase() === b.toLowerCase()
function shape(value: unknown, fields: string, nullable = ''): boolean {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return false
  const names = fields.split(' '), optional = nullable.split(' ')
  return Object.keys(value).every(k => names.includes(k) || optional.includes(k)) && names.every(k => {
    if (!Object.hasOwn(value, k)) return false
    const v = Reflect.get(value, k)
    return v != null && v !== '' && (typeof v !== 'number' || Number.isFinite(v))
  }) && optional.every(k => !Object.hasOwn(value, k) || Reflect.get(value, k) !== undefined)
}

function reference(r: Ref | null, owner: string) {
  return !!r && shape(r, 'owner id version digest') && r.owner === owner && uuid(r.id) && rev(r.version) && hash(r.digest)
}

function validPlan(p: Plan, warehouse: string, canonical: string) {
  if (!shape(p, 'warehouseId canonicalId consumerOperationId precheckId site definition publicationRef publicationVersion layout baseLayout kind rawDigest semanticDigest memberManifestDigest cutDigest members', 'baseReceipt')
    || !id(p.warehouseId, warehouse) || !id(p.canonicalId, canonical) || !uuid(p.consumerOperationId) || !uuid(p.precheckId)
    || !reference(p.site, 'Main.Space.PhysicalSiteIdentity.v1') || !reference(p.definition, 'Main.Wms.SpaceTargetDefinition.v1')
    || ![p.publicationRef, p.publicationVersion, p.layout, p.baseLayout].every(s => text(s))
    || (p.baseLayout === 'INITIAL' ? p.baseReceipt != null || p.kind === 'DELTA' : !uuid(p.baseReceipt))
    || !['FULL_SNAPSHOT', 'DELTA'].includes(p.kind) || ![p.rawDigest, p.semanticDigest, p.memberManifestDigest, p.cutDigest].every(hash)
    || !Array.isArray(p.members) || !p.members.length || p.members.length > 2000) return false
  const sources = new Set<string>(), anchors = new Set<string>(), mappings = new Set<string>()
  return p.members.every(m => {
    if (!shape(m, 'sourceId locationId mode code revision change mapping', 'plannedCode level parentId')
      || !uuid(m.sourceId) || !uuid(m.locationId) || id(m.sourceId, m.locationId) || !text(m.code)
      || m.revision !== '0' && !rev(m.revision) || !['INSERT', 'UPDATE', 'CHECK', 'MISSING', 'LEGACY'].includes(m.change)
      || !reference(m.mapping, 'Main.Wms.SpaceTargetMapping.v1')) return false
    if (m.mode === 'CREATE') {
      if (!text(m.plannedCode, 30) || m.level == null || !Number.isInteger(m.level) || m.level < 1 || m.level > 5
        || m.parentId != null && (!uuid(m.parentId) || id(m.parentId, m.locationId))) return false
    } else if (m.mode !== 'REUSE_EXISTING' || m.plannedCode != null || m.parentId != null || m.level != null) return false
    sources.add(m.sourceId.toLowerCase()); anchors.add(m.locationId.toLowerCase()); mappings.add(m.mapping.id.toLowerCase())
    return true
  }) && [sources, anchors, mappings].every(set => set.size === p.members.length)
}

function validReceipt(r: Receipt | null, p: Plan) {
  return !!r && shape(r, 'reference canonicalId executionId semanticDigest writeSetDigest writeSet')
    && reference(r.reference, 'WMS-MASTER-01') && id(r.canonicalId, p.canonicalId) && uuid(r.executionId)
    && !id(r.executionId, p.canonicalId) && r.semanticDigest === p.semanticDigest && hash(r.writeSetDigest)
    && Array.isArray(r.writeSet) && r.writeSet.length === p.members.length && r.writeSet.every((w, index) => {
      const m = p.members[index]!
      return shape(w, 'sourceId locationId operationId action effect locationEtag binDigest nativeDigest')
        && id(w.sourceId, m.sourceId) && id(w.locationId, m.locationId) && id(w.operationId, m.mapping.id)
        && w.action === m.change && ['INSERT', 'UPDATE', 'CHECK'].includes(w.action)
        && w.effect === (m.mode === 'CREATE' ? 'CREATED_QUARANTINED_DRAFT' : 'REUSED_EXISTING')
        && typeof w.locationEtag === 'string' && /^"[A-Za-z0-9+/]{11}="$/.test(w.locationEtag)
        && hash(w.binDigest) && hash(w.nativeDigest)
    })
}

function step(s: Step | null, kind: string, canonical: string, etag: string) {
  return !!s && shape(s, 'kind attemptId attemptRevision executionRevision') && s.kind === kind
    && uuid(s.attemptId) && rev(s.attemptRevision) && rev(s.executionRevision)
    && etag === '"WMSA1:' + canonical.toLowerCase() + ':' + s.executionRevision + ':' + s.attemptId.toLowerCase() + ':' + s.attemptRevision + '"'
}

function validCommand(c: Command, plan: Plan) {
  return shape(c, 'operationId canonicalId semanticDigest step etag') && uuid(c.operationId) && id(c.canonicalId, plan.canonicalId)
    && c.semanticDigest === plan.semanticDigest && step(c.step, c.step?.kind, c.canonicalId, c.etag)
    && ['ADOPT', 'ABANDON', 'LOOKUP_PROTECTION', 'CONTINUE_BUSINESS', 'CONFIRM_COMMITTED', 'RELEASE_SEALED'].includes(c.step.kind)
}

export function validView(v: AdoptionView, warehouse: string, canonical: string): boolean {
  if (!shape(v, 'plan transport check state postCommit etag admissionGrant runtime', 'next abandon receipt closure command')
    || !validPlan(v.plan, warehouse, canonical) || v.transport !== 'RECEIVED' || v.admissionGrant !== false || v.runtime !== 'UNPROVEN'
    || typeof v.etag !== 'string' || !v.etag.startsWith('"WMSA1:' + canonical.toLowerCase() + ':')
    || !['READY', 'STALE', 'MISSING_FROM_SNAPSHOT', 'INCOMPLETE_TARGET', 'PARTIAL_LEGACY'].includes(v.check)
    || v.command != null && !validCommand(v.command, v.plan)) return false
  const parts = v.etag.slice(1, -1).split(':')
  if (!v.etag.endsWith('"') || parts.length !== 5 || !rev(parts[2]) || !uuid(parts[3]) || !rev(parts[4])) return false
  const legacy = v.plan.members.some(m => m.change === 'LEGACY')
  const missing = v.plan.members.some(m => m.change === 'MISSING')
  if (legacy !== (v.check === 'PARTIAL_LEGACY') || missing && !legacy && v.check !== 'MISSING_FROM_SNAPSHOT') return false
  if (v.state === 'APPLIED') return v.abandon == null && v.closure == null && v.check === 'READY' && validReceipt(v.receipt, v.plan)
    && (v.postCommit === 'CONFIRMED' && v.next == null || v.postCommit === 'CONFIRM_PENDING' && step(v.next, 'CONFIRM_COMMITTED', canonical, v.etag))
  if (v.state === 'SEALED_NO_EFFECT') return v.abandon == null && v.receipt == null && reference(v.closure, 'WMS-MASTER-01')
    && (v.postCommit === 'RELEASED' && v.next == null || v.postCommit === 'RELEASE_PENDING' && step(v.next, 'RELEASE_SEALED', canonical, v.etag))
  if (v.receipt != null || v.closure != null || v.postCommit !== 'NONE' || !step(v.abandon, 'ABANDON', canonical, v.etag)) return false
  if (!['OPEN', 'PREPARING', 'READY'].includes(v.state)) return false
  if (v.check !== 'READY') return v.next == null
  return step(v.next, { OPEN: 'ADOPT', PREPARING: 'LOOKUP_PROTECTION', READY: 'CONTINUE_BUSINESS' }[v.state], canonical, v.etag)
}

// 只在两边都通过完整结构检查后比较。可空字段允许省略，业务字符串保留原值。
function same(a: unknown, b: unknown, key = ''): boolean {
  if (a == null || b == null) return a == null && b == null
  if (Array.isArray(a)) return Array.isArray(b) && a.length === b.length && a.every((v, i) => same(v, b[i]))
  if (typeof a === 'object' && typeof b === 'object')
    return [...new Set([...Object.keys(a), ...Object.keys(b)])].every(k => same(Reflect.get(a, k), Reflect.get(b, k), k))
  return key === 'id' || key.endsWith('Id') || key === 'baseReceipt' ? id(a, b) : a === b
}

export function validPending(p: Pending, warehouse: string): boolean {
  const original = p?.original, c = p?.command
  return !!c && !!original && validView(original, warehouse, c.canonicalId) && validCommand(c, original.plan)
    && original.etag === c.etag && (same(c.step, original.next) || same(c.step, original.abandon))
    && ['UNKNOWN', 'ROLLED_BACK'].includes(p.state)
}

export function matches(p: Pending, v: AdoptionView): boolean {
  const before = p?.original, warehouse = before?.plan?.warehouseId
  if (!validPending(p, warehouse) || !validView(v, warehouse, p.command.canonicalId)
    || !same(v.plan, before.plan) || !same(v.command, p.command)) return false
  if (before.receipt && !same(v.receipt, before.receipt) || before.closure && !same(v.closure, before.closure)) return false
  if (p.command.step.kind === 'ABANDON') return v.state === 'SEALED_NO_EFFECT'
  if (p.command.step.kind === 'ADOPT' && v.state === 'OPEN') return false
  return true
}

export function matchesRegistration(p: Pending, reply: Registration): boolean {
  if (!shape(reply, 'warehouseId command registration', 'result reason')
    || !validPending(p, reply.warehouseId) || !validCommand(reply.command, p.original.plan)
    || !same(p.command, reply.command)) return false
  if (reply.registration === 'REGISTERED') return reply.reason == null && !!reply.result && matches(p, reply.result)
  if (reply.result != null) return false
  if (reply.registration === 'NOT_REGISTERED') return reply.reason == null || reply.reason === 'SPACE_ADOPTION_ACTION_DENIED'
  return reply.registration === 'REJECTED_BEFORE_REGISTRATION' && (reply.reason === 'RECOVERY_VERSION_STALE'
    || reply.reason === 'STALE_PREDECESSOR' && ['ADOPT', 'LOOKUP_PROTECTION'].includes(p.command.step.kind)
    || reply.reason === 'SPACE_ADOPTION_OVERLAP' && p.command.step.kind === 'ADOPT'
    || reply.reason === 'ALREADY_APPLIED' && p.command.step.kind === 'ABANDON')
}
