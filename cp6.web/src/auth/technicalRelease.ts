import type { EngineeringReference as Ref } from '@/api/plm/engineeringProducts'
import type { BaselineScope } from '@/api/plm/engineeringBaselines'
import { sameWorkOrderId as same, digestValue } from './workOrderIntakeRecovery'

export interface Target {
  rootId: string; snapshotId: string; snapshotDigest: string; dispatchId: string
  site: Ref; authorization: Ref; from: string; until: string; requirements: string
}
interface Origin { releaseId: string; operationId: string }
export interface Issue extends Origin {
  expectedRevision: number; baseline: Ref; manifestDigest: string; purpose: string; reason: string; targets: Target[]
}
interface Identity { releaseId: string; revision: number; targetId: string; scopeVersion: number; deliveryId: string }
export type Attempt = Identity & Origin & { payloadDigest: string }
interface Notice extends Identity {
  contract: string; sender: string; reason: string; requirements: string; from: string; until: string
  adoption: { required: boolean; owner: string }
  scope: { rootId: string; snapshot: Ref; dispatchId: string; site: Ref; authorization: Ref; baseline: Ref
    manifestDigest: string; purpose: string; tenantId: string; environmentId: string; evidenceMode: string }
}
export interface Revision extends Origin { revision: number; issuer: string; reason: string; targets: Notice[]; outstanding: Notice[] }
interface Receipt extends Attempt { owner: string; contract: string; rootId: string; state: string; actorId: string
  reason: string; version: number; recordedAt: string }
interface Recorded { command: Attempt; attempt: number; actorId: string }
export interface Delivery { attempt: Recorded; receipt: Receipt | null }
export interface TargetRow { notice: Notice; payloadDigest: string; attempts: Recorded[]; adoption: string
  original: null | { notice: Notice; history: Receipt[]; response: string; readiness: string; blocker?: string } }
export interface Overview { release: Revision; required: number; targets: TargetRow[] }

const receiver = 'Main.Mes.WorkOrderTechnicalInbox.v1'
const has = (v: unknown, ...names: string[]) => !!v && typeof v === 'object' && names.every(name => {
  if (!Object.hasOwn(v, name)) return false
  const field = (v as Record<string, unknown>)[name]
  return typeof field === 'string' ? !!field.trim() : typeof field === 'number' ? Number.isFinite(field) : field != null
})
const positive = (n: number) => Number.isSafeInteger(n) && n > 0
export function sameRef(a: Ref, b: Ref, owner: string) {
  return [a,b].every(v => has(v, 'owner','id','version','digest') && v.owner === owner && digestValue(v.digest))
    && same(a.id,b.id) && a.version === b.version && a.digest === b.digest
}
function identity(a: Identity, b: Identity) {
  return [a,b].every(v => has(v,'releaseId','revision','targetId','scopeVersion','deliveryId') &&
    positive(v.revision) && positive(v.scopeVersion) && v.scopeVersion <= v.revision)
    && same(a.releaseId,b.releaseId) && a.revision === b.revision && same(a.targetId,b.targetId)
    && a.scopeVersion === b.scopeVersion && same(a.deliveryId,b.deliveryId)
}
function validNotice(n: Notice, s: BaselineScope) {
  return identity(n,n) && has(n,'contract','sender','scope','adoption','reason','requirements','from','until')
    && n.contract === 'PLM/LR02/PLM-BC-LR02-002/PLM-XIF-R01-017/H45/1' && n.sender === 'Main.Plm.TechnicalRelease.v1'
    && has(n.adoption,'owner','required') && n.adoption.owner === receiver && n.adoption.required === true
    && has(n.scope,'tenantId','environmentId','evidenceMode','rootId','snapshot','dispatchId','purpose','manifestDigest','baseline','authorization','site')
    && has(s,'environmentId','tenantId','evidenceMode','actorId') && same(n.scope.tenantId,s.tenantId)
    && same(n.scope.environmentId,s.environmentId) && n.scope.evidenceMode === s.evidenceMode
    && same(n.scope.rootId,n.scope.rootId) && same(n.scope.dispatchId,n.scope.dispatchId)
    && sameRef(n.scope.snapshot,n.scope.snapshot,'Main.Mes.WorkOrderSnapshot.v1') && n.scope.snapshot.version === '1'
    && sameRef(n.scope.authorization,n.scope.authorization,'Main.Plm.UseAuthorization.v1')
    && sameRef(n.scope.site,n.scope.site,'Main.Space.PhysicalSiteIdentity.v1')
    && sameRef(n.scope.baseline,n.scope.baseline,'Main.Plm.EngineeringBaseline.v1') && digestValue(n.scope.manifestDigest)
    && ['ROUTING_DOCUMENTS','ROUTING_DOCUMENTS_MATERIALS'].includes(n.requirements) && Date.parse(n.from) < Date.parse(n.until)
}
function matchesTarget(t: Target, n: Notice) {
  return has(t,'rootId','snapshotId','snapshotDigest','dispatchId','site','authorization','requirements','from','until') &&
    same(n.scope.rootId,t.rootId) && same(n.scope.snapshot.id,t.snapshotId) && n.scope.snapshot.digest === t.snapshotDigest &&
    same(n.scope.dispatchId,t.dispatchId) && sameRef(t.site,n.scope.site,'Main.Space.PhysicalSiteIdentity.v1') &&
    sameRef(t.authorization,n.scope.authorization,'Main.Plm.UseAuthorization.v1') &&
    n.requirements === t.requirements && n.from === t.from && n.until === t.until
}
function sameNotice(a: Notice, b: Notice, s: BaselineScope) {
  return validNotice(a,s) && validNotice(b,s) && identity(a,b) && a.reason === b.reason &&
    a.scope.purpose === b.scope.purpose && a.scope.manifestDigest === b.scope.manifestDigest &&
    sameRef(a.scope.baseline,b.scope.baseline,'Main.Plm.EngineeringBaseline.v1') &&
    matchesTarget({ rootId:a.scope.rootId, snapshotId:a.scope.snapshot.id, snapshotDigest:a.scope.snapshot.digest,
      dispatchId:a.scope.dispatchId, site:a.scope.site, authorization:a.scope.authorization,
      requirements:a.requirements, from:a.from, until:a.until },b)
}
function revision(r: Revision, s: BaselineScope) {
  return has(r,'releaseId','operationId','issuer','revision','targets','reason','outstanding') && positive(r.revision) &&
    same(r.issuer,s.actorId) && same(r.operationId,r.operationId) && Array.isArray(r.targets) && r.targets.length > 0 &&
    r.targets.every(n => validNotice(n,s) && same(n.releaseId,r.releaseId) && n.revision === r.revision && n.reason === r.reason) &&
    new Set(r.targets.map(n => n.scope.rootId.toLowerCase())).size === r.targets.length &&
    new Set(r.targets.map(n => n.targetId.toLowerCase())).size === r.targets.length &&
    new Set(r.targets.map(n => n.deliveryId.toLowerCase())).size === r.targets.length && Array.isArray(r.outstanding) &&
    r.outstanding.every(n => validNotice(n,s) && same(n.releaseId,r.releaseId) && n.revision < r.revision)
}
export function matchesIssue(c: Issue, r: Revision, s: BaselineScope) {
  if (!has(c,'operationId','releaseId','expectedRevision','reason','baseline','manifestDigest','purpose','targets') ||
      !revision(r,s) || !same(c.operationId,r.operationId) || !same(c.releaseId,r.releaseId) ||
      !Number.isSafeInteger(c.expectedRevision) || r.revision !== c.expectedRevision + 1 || r.reason !== c.reason ||
      !Array.isArray(c.targets) || r.targets.length !== c.targets.length) return false
  const obligations = new Map(r.targets.map(n => [n.scope.rootId.toLowerCase(), n]))
  for (const t of c.targets) {
    if (!has(t,'rootId') || !same(t.rootId,t.rootId)) return false
    const root = t.rootId.toLowerCase()
    const n = obligations.get(root)
    if (!n || !matchesTarget(t,n) || !sameRef(c.baseline,n.scope.baseline,'Main.Plm.EngineeringBaseline.v1') ||
        n.scope.manifestDigest !== c.manifestDigest || n.scope.purpose !== c.purpose) return false
    obligations.delete(root)
  }
  return obligations.size === 0
}
type WorkOrderSource = Pick<Target, 'rootId'>
function matchesReceipt(c: Attempt, r: Receipt, s: BaselineScope, source: WorkOrderSource) {
  return identity(c,r) && has(r,'contract','owner','operationId','rootId','state','reason','actorId','version','payloadDigest','recordedAt') &&
    r.owner === receiver && r.contract === 'PLM/LR02/PLM-BC-LR02-002/PLM-XIF-R01-019/H46/1' &&
    same(r.actorId,s.actorId) && has(source,'rootId') && same(r.rootId,source.rootId) && same(r.operationId,r.operationId) && positive(r.version) &&
    r.payloadDigest === c.payloadDigest && Number.isFinite(Date.parse(r.recordedAt))
}
export function matchesAttempt(c: Attempt, result: Delivery, s: BaselineScope, source: WorkOrderSource) {
  const a = result?.attempt, b = a?.command
  return has(result,'attempt') && Object.hasOwn(result,'receipt') && has(a,'actorId','command','attempt') &&
    positive(a.attempt) && same(a.actorId,s.actorId) && identity(c,b) &&
    [c,b].every(x => has(x,'operationId','payloadDigest') && digestValue(x.payloadDigest)) &&
    same(c.operationId,b.operationId) && c.payloadDigest === b.payloadDigest &&
    (result.receipt === null || matchesReceipt(c,result.receipt,s,source) && result.receipt.version === 1 &&
      result.receipt.state === 'RECEIVED' && same(result.receipt.operationId,c.deliveryId))
}
export function originalWorkOrder(c: Attempt, v: Overview, s: BaselineScope) {
  if (!has(c,'payloadDigest') || !matchesOverview(c.releaseId,c.revision,v,s)) return
  return v.targets.find(row => identity(c,row.notice) && row.payloadDigest === c.payloadDigest)?.notice.scope.rootId
}
export function matchesOverview(id: string, version: number, v: Overview, s: BaselineScope) {
  return has(v,'release','required','targets') && revision(v.release,s) && same(id,v.release.releaseId) &&
    version === v.release.revision && v.required === v.release.targets.length && Array.isArray(v.targets) &&
    v.targets.length === v.required && v.targets.every((row,i) => {
      const n = v.release.targets[i]!
      if (!has(row,'notice','adoption','attempts','payloadDigest') || !Object.hasOwn(row,'original') ||
        !sameNotice(row.notice,n,s) ||
        !digestValue(row.payloadDigest) || row.adoption !== 'UNKNOWN' || !Array.isArray(row.attempts)) return false
      if (!row.attempts.every((a,j) => has(a,'command','attempt','actorId') && a.attempt === j + 1 &&
        identity(a.command,n) && a.command.payloadDigest === row.payloadDigest &&
        matchesAttempt(a.command,{ attempt: a, receipt: null },s,n.scope))) return false
      const o = row.original
      if (o === null) return true
      if (!has(o,'notice','response','readiness','history') || !sameNotice(o.notice,n,s) || !Array.isArray(o.history) ||
        !o.history.length || !row.attempts.length) return false
      const answer = [...o.history].reverse().find(r => ['ACCEPTED','REJECTED','NEEDS_DATA'].includes(r?.state))
      const last = o.history[o.history.length - 1]
      return o.response === (answer?.state ?? 'UNKNOWN') &&
        (o.readiness === 'UNKNOWN' ? !['READY','BLOCKED'].includes(last?.state ?? '') :
          o.response === 'ACCEPTED' && (o.readiness === 'READY' && last?.state === 'READY' ||
            o.readiness === 'BLOCKED' && has(o,'blocker') && ['READY','BLOCKED'].includes(last?.state ?? ''))) &&
        o.history.every((r,j) => matchesReceipt({ ...n, operationId: n.deliveryId, payloadDigest: row.payloadDigest },r,s,n.scope)
          && r.version === j + 1 && (j === 0 ? r.state === 'RECEIVED' &&
            same(r.operationId,n.deliveryId) : ['ACCEPTED','REJECTED','NEEDS_DATA','READY','BLOCKED'].includes(r.state)))
    })
}
