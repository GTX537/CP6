import type { Delivery, Progress, RegisterRequest, ResumeDecision, ResumeRequest } from '@/api/space/publicationDelivery'
import type { Original } from '@/api/space/publication'
import { validPlan, validReceipt, same } from '@/views/wms/spaceAdoption'
import { uuid, positiveRevision } from './publicationContract'

export interface Basis {
  siteId: string
  modelId: string
  versionId: string
  publicationId: string
  targetId: string
  deliveryId: string
  publicationDigest: string
  rawSha: string
}
export type DeliveryRecord = Basis & {
  identityStamp: string
  operationKey: string
  targetKey: string
  status: 'UNKNOWN' | 'ROLLED_BACK'
} & (
  { operationKind: 'SOURCE_DELIVER', body: RegisterRequest } |
  { operationKind: 'SOURCE_DELIVERY_RESUME', intentDigest: string, body: ResumeRequest }
)
const ids = ['siteId', 'modelId', 'versionId', 'publicationId', 'targetId', 'deliveryId'] as const
const id = (a: unknown, b: unknown) => !!uuid(a) && uuid(a) === uuid(b)
const hash = (v: unknown) => typeof v === 'string' && /^[0-9a-f]{64}$/.test(v)
const text = (v: unknown, limit: number) => typeof v === 'string' && !!v.trim() && v.length <= limit
const fields = (obj: unknown, ...keys: string[]) => !!obj && typeof obj === 'object' &&
  keys.every(k => {
    if (!Object.hasOwn(obj, k)) return false
    const v = Reflect.get(obj, k)
    return v != null && v !== '' && (typeof v !== 'number' || Number.isFinite(v))
  })
export function basisFor(siteId: string, modelId: string, original?: Original): Basis | undefined {
  if (!original || original.targets?.length !== 1) return
  const t = original.targets[0]!, r = original.result
  const b = { siteId: uuid(siteId), modelId: uuid(modelId), versionId: uuid(r.versionId),
    publicationId: uuid(r.publicationId), targetId: uuid(t.targetId), deliveryId: uuid(t.deliveryId),
    publicationDigest: r.intentDigest, rawSha: t.rawSha }
  return validBasis(b) ? b : undefined
}
function validBasis(b: Basis) {
  return fields(b, ...ids, 'publicationDigest', 'rawSha') && ids.every(k => !!uuid(b[k])) &&
    hash(b.publicationDigest) && hash(b.rawSha)
}
export function sameBasis(a: Basis, b: Basis) {
  return validBasis(a) && validBasis(b) && ids.every(k => id(a[k], b[k])) &&
    a.publicationDigest === b.publicationDigest && a.rawSha === b.rawSha
}
export function registerKey(b: Basis) { return 'source-delivery:' + uuid(b.publicationId) + ':' + uuid(b.targetId) }
export function resumeKey(b: Basis) { return 'source-resume:' + uuid(b.deliveryId) + ':QUERY_ORIGINAL' }
function sameTargetKey(value: unknown, expected: string) {
  if (typeof value !== 'string') return false
  const parts = value.split(':')
  if (parts.length !== 3) return false
  return [parts[0], uuid(parts[1]), parts[0] === 'source-delivery' ? uuid(parts[2]) : parts[2]].join(':') === expected
}
export function validRecord(p: DeliveryRecord): boolean {
  if (!validBasis(p) || !fields(p, 'identityStamp', 'operationKind', 'targetKey', 'operationKey', 'body', 'status') ||
    typeof p.identityStamp !== 'string' || !uuid(p.operationKey) || !['UNKNOWN', 'ROLLED_BACK'].includes(p.status) ||
    !fields(p.body, 'contextRef', 'reason') || !text(p.body.contextRef, 160) || !text(p.body.reason, 1000)) return false
  if (p.operationKind === 'SOURCE_DELIVER') return sameTargetKey(p.targetKey, registerKey(p)) &&
    fields(p.body, 'targetId', 'expectedPublicationDigest', 'adapterRef') && Object.keys(p.body).length === 5 &&
    id(p.body.targetId, p.targetId) && p.body.expectedPublicationDigest === p.publicationDigest && text(p.body.adapterRef, 160)
  return p.operationKind === 'SOURCE_DELIVERY_RESUME' && sameTargetKey(p.targetKey, resumeKey(p)) &&
    fields(p, 'intentDigest') && hash(p.intentDigest) && fields(p.body, 'attemptId', 'expectedAttemptRevision', 'step') &&
    Object.keys(p.body).length === 5 && !!uuid(p.body.attemptId) && positiveRevision(p.body.expectedAttemptRevision) &&
    p.body.step === 'QUERY_ORIGINAL'
}

function matchesTarget(b: Basis, r: Pick<Progress, 'publicationId' | 'targetId' | 'deliveryId' | 'rawSha'>) {
  return validBasis(b) && fields(r, 'publicationId', 'targetId', 'deliveryId', 'rawSha') &&
    id(r.publicationId, b.publicationId) && id(r.targetId, b.targetId) && id(r.deliveryId, b.deliveryId) && r.rawSha === b.rawSha
}
function decision(b: Basis, r: Delivery | ResumeDecision) {
  return matchesTarget(b, r) && fields(r, 'operationKind', 'targetKey', 'operationKey', 'requestDigest', 'intentDigest',
    'attemptId', 'attemptRevision', 'expectedAttemptRevision', 'transportState', 'wmsAdoption', 'originalResultAvailable') &&
    !!uuid(r.attemptId) && positiveRevision(r.attemptRevision) && positiveRevision(r.expectedAttemptRevision) &&
    text(r.operationKey, 160) && hash(r.requestDigest) && hash(r.intentDigest) && typeof r.originalResultAvailable === 'boolean' &&
    (r.errorCode == null || text(r.errorCode, 160))
}

function observation(b: Basis, r: Delivery, original?: Original) {
  const v = r.wmsResult
  if (v == null) return r.transportState !== 'RECEIVED' && r.wmsAdoption === 'UNKNOWN'
  const p = v.plan
  if (!fields(v, 'plan', 'transport', 'check', 'state', 'postCommit', 'precheckStatus', 'admissionGrant', 'runtime') ||
    r.transportState !== 'RECEIVED' || v.transport !== 'RECEIVED' || v.runtime !== 'UNPROVEN' || v.admissionGrant !== false ||
    !validPlan(p, r.consumerLocator.warehouseId, p?.canonicalId) || !id(p.site.id, b.siteId) || !id(p.definition.id, b.targetId) ||
    !id(p.consumerOperationId, r.consumerLocator.operationId) || !id(p.precheckId, r.consumerLocator.precheckId) ||
    p.rawDigest !== b.rawSha || p.semanticDigest !== r.semanticDigest || p.publicationRef !== r.consumerLocator.alias ||
    (original && (p.publicationVersion !== original.result.publicationVersion ||
      p.memberManifestDigest !== original.result.memberManifestDigest)) ||
    !['READY', 'STALE', 'PARTIAL_LEGACY', 'MISSING_FROM_SNAPSHOT', 'INCOMPLETE_TARGET'].includes(v.check) ||
    r.wmsAdoption !== (v.check === 'PARTIAL_LEGACY' ? v.check : v.state) ||
    (v.commandDisclosure != null && !['仅本人按原号查回', '非本人，不披露'].includes(v.commandDisclosure)) ||
    (v.check === 'PARTIAL_LEGACY') !== p.members.some(m => m.change === 'LEGACY') ||
    ['command', 'etag', 'executionRevision'].some(k => Object.hasOwn(v, k))) return false
  if (v.state === 'APPLIED') return v.abandon == null && v.closure == null && v.check === 'READY' &&
    v.precheckStatus === 'NOT_REQUIRED' && validReceipt(v.receipt, p) &&
    (v.postCommit === 'CONFIRMED' && v.next == null || v.postCommit === 'CONFIRM_PENDING' && v.next === 'CONFIRM_COMMITTED')
  if (v.state === 'SEALED_NO_EFFECT') return v.receipt == null && v.abandon == null && v.precheckStatus === 'NOT_REQUIRED' &&
    !!v.closure && fields(v.closure, 'owner', 'id', 'version', 'digest') && v.closure.owner === 'WMS-MASTER-01' &&
    !!uuid(v.closure.id) && positiveRevision(v.closure.version) && hash(v.closure.digest) &&
    (v.postCommit === 'RELEASED' && v.next == null || v.postCommit === 'RELEASE_PENDING' && v.next === 'RELEASE_SEALED')
  return ['OPEN', 'PREPARING', 'READY'].includes(v.state) && v.receipt == null && v.closure == null &&
    v.precheckStatus === v.check && v.postCommit === 'NONE' && v.abandon === 'ABANDON' &&
    (v.check !== 'READY' ? v.next == null : v.next === { OPEN: 'ADOPT', PREPARING: 'LOOKUP_PROTECTION', READY: 'CONTINUE_BUSINESS' }[v.state])
}

function validDelivery(b: Basis, r: Delivery, original?: Original) {
  if (!decision(b, r) || r.operationKind !== 'SOURCE_DELIVER' || !sameTargetKey(r.targetKey, registerKey(b)) ||
    r.attemptRevision !== r.expectedAttemptRevision || !fields(r, 'raw', 'byteLength', 'storageLocator', 'contentDigest',
      'semanticDigest', 'semanticVersion', 'consumerLocator', 'allowedSteps') ||
    !fields(r.consumerLocator, 'warehouseId', 'precheckId', 'operationId', 'alias') ||
    !uuid(r.consumerLocator.warehouseId) || !uuid(r.consumerLocator.precheckId) || !uuid(r.consumerLocator.operationId) ||
    r.consumerLocator.alias !== 'space:' + uuid(b.publicationId) ||
    typeof r.storageLocator !== 'string' || !r.storageLocator.startsWith('cp6_space_publication_v1.deliveries/') ||
    !uuid(r.storageLocator.split('/')[1]) || !id(r.storageLocator.split('/')[2], b.deliveryId) ||
    !hash(r.contentDigest) || !hash(r.semanticDigest) || r.semanticVersion !== 'wms-intent-v1' ||
    !Number.isInteger(r.byteLength) || r.byteLength < 1 || r.byteLength > 2097152 ||
    typeof r.raw !== 'string' || (original && r.raw !== original.targets[0]?.raw) ||
    !['HOLD_OWNER_GATE', 'QUEUED', 'PAUSED', 'STOPPED', 'UNKNOWN', 'RECEIVED'].includes(r.transportState) ||
    r.originalResultAvailable !== (r.wmsResult != null && r.errorCode == null) || !observation(b, r, original)) return false
  try { if (atob(r.raw).length !== r.byteLength) return false } catch { return false }
  const query = ['UNKNOWN', 'RECEIVED'].includes(r.transportState) &&
    !['CONFIRMED', 'RELEASED'].includes(r.wmsResult?.postCommit ?? '')
  return Array.isArray(r.allowedSteps) && same(r.allowedSteps, query ? ['QUERY_ORIGINAL'] : [])
}

export function validProgress(b: Basis, view: Progress, original?: Original) {
  if (!matchesTarget(b, view) || !fields(view, 'checkedAt', 'canRegister', 'allowedSteps') ||
    !Object.hasOwn(view, 'current') || typeof view.canRegister !== 'boolean' || !Array.isArray(view.allowedSteps) ||
    !Number.isFinite(Date.parse(view.checkedAt))) return false
  const r = view.current
  if (Object.hasOwn(view, 'firstRegistration')) {
    const refs = view.firstRegistration
    if (!r || !refs || !fields(refs, 'contextRef', 'adapterRef') || !text(refs.contextRef, 160) ||
      !text(refs.adapterRef, 160) || !['HOLD_OWNER_GATE', 'STOPPED'].includes(r.transportState)) return false
  }
  if (r === null) return !view.allowedSteps.length
  return validDelivery(b, r, original) && (!view.canRegister || ['HOLD_OWNER_GATE', 'STOPPED'].includes(r.transportState)) &&
    (!view.allowedSteps.length || same(view.allowedSteps, r.allowedSteps))
}

export function advances(prior: Delivery | null | undefined, next: Delivery | null) {
  if (!prior) return true
  if (!next || !same(prior.consumerLocator, next.consumerLocator) || prior.rawSha !== next.rawSha ||
    prior.intentDigest !== next.intentDigest || prior.semanticDigest !== next.semanticDigest) return false
  if (!id(prior.attemptId, next.attemptId)) return ['HOLD_OWNER_GATE', 'STOPPED'].includes(prior.transportState)
  if (BigInt(next.attemptRevision) <= BigInt(prior.attemptRevision)) return same(prior, next)
  const old = prior.wmsResult, current = next.wmsResult
  if (old && (!current || !same(old.plan, current.plan) || old.receipt && !same(old.receipt, current.receipt) ||
    old.closure && !same(old.closure, current.closure) ||
    ['CONFIRMED', 'RELEASED'].includes(old.postCommit) && old.postCommit !== current.postCommit)) return false
  return !(prior.transportState === 'UNKNOWN' && !['UNKNOWN', 'RECEIVED'].includes(next.transportState))
}

// 与 Main 操作账的 UTF-8、字段顺序和默认 JSON 转义一致。说明参与请求摘要，不参与业务槽。
function canonical(value: object): string {
  return JSON.stringify(value).replace(/\\["\\bfnrt]|[\u007f-\uffff<>&'+`]/g, s =>
    s === '\\"' ? '\\u0022' : s.length > 1 ? s : '\\u' + s.charCodeAt(0).toString(16).padStart(4, '0').toUpperCase())
}
async function digest(value: object) {
  const encoded = new TextEncoder().encode(canonical(value))
  return sha256(encoded)
}
async function sha256(encoded: Uint8Array<ArrayBuffer>) {
  const bytes = new Uint8Array(await crypto.subtle.digest('SHA-256', encoded))
  return Array.from(bytes, v => v.toString(16).padStart(2, '0')).join('')
}
export async function matchesOperation(p: DeliveryRecord, r: Delivery | ResumeDecision, original?: Original) {
  if (!validRecord(p) || !decision(p, r) || !sameTargetKey(r.targetKey, p.operationKind === 'SOURCE_DELIVER' ?
    registerKey(p) : resumeKey(p)) || r.operationKey !== p.operationKey) return false
  const context = { ContextRef: p.body.contextRef, Reason: p.body.reason }
  if (p.operationKind === 'SOURCE_DELIVER') {
    return r.operationKind === p.operationKind && validDelivery(p, r, original) &&
      ['HOLD_OWNER_GATE', 'QUEUED'].includes(r.transportState) && r.errorCode == null &&
      r.rawSha === await sha256(Uint8Array.from(atob(r.raw), c => c.charCodeAt(0))) &&
      r.requestDigest === await digest({ Version: 'space-source-deliver-request-v1', PublicationId: uuid(p.publicationId),
        Request: { TargetId: uuid(p.targetId), ExpectedPublicationDigest: p.publicationDigest, ...context, AdapterRef: p.body.adapterRef } })
  }
  return r.operationKind === p.operationKind && fields(r, 'step') && r.step === p.body.step &&
    id(r.attemptId, p.body.attemptId) && r.intentDigest === p.intentDigest &&
    r.expectedAttemptRevision === p.body.expectedAttemptRevision && BigInt(r.attemptRevision) === BigInt(r.expectedAttemptRevision) + 1n &&
    ['UNKNOWN', 'RECEIVED'].includes(r.transportState) &&
    ['UNKNOWN', 'OPEN', 'PREPARING', 'READY', 'APPLIED', 'SEALED_NO_EFFECT', 'PARTIAL_LEGACY'].includes(r.wmsAdoption) &&
    r.originalResultAvailable === (r.transportState === 'RECEIVED' && r.errorCode == null) &&
    r.requestDigest === await digest({ Version: 'space-delivery-resume-request-v1', DeliveryId: uuid(p.deliveryId),
      Request: { AttemptId: uuid(p.body.attemptId), ExpectedAttemptRevision: p.body.expectedAttemptRevision, Step: p.body.step, ...context } })
}

export function manualMatch(b: Basis, key: string, resume: boolean, r: Delivery | ResumeDecision, original?: Original) {
  if (!decision(b, r) || key !== r.operationKey) return false
  return resume ? r.operationKind === 'SOURCE_DELIVERY_RESUME' && sameTargetKey(r.targetKey, resumeKey(b)) &&
    r.step === 'QUERY_ORIGINAL' && BigInt(r.attemptRevision) === BigInt(r.expectedAttemptRevision) + 1n :
    r.operationKind === 'SOURCE_DELIVER' && validDelivery(b, r, original) && ['HOLD_OWNER_GATE', 'QUEUED'].includes(r.transportState)
}
