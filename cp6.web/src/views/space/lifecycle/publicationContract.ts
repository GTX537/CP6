import type { FreezeContext, Locator, Original, Preview, PreviewInput, Reservation, SealRequest, SealResult, TargetRef } from '@/api/space/publication'
import { publicationPageSize } from '@/api/space/publication'

export const operationKind = 'SOURCE_FREEZE'
export const targetKey = (id: string) => 'source-version:' + uuid(id)
export function uuid(value: unknown) {
  return typeof value === 'string' && /^[a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12}$/i.test(value) &&
    value !== '00000000-0000-0000-0000-000000000000' ? value.toLowerCase() : ''
}
export function positiveRevision(value: unknown): value is string {
  return typeof value === 'string' && /^[1-9]\d{0,18}$/.test(value) && (value.length < 19 || value <= '9223372036854775807')
}
const hash = (value: unknown) => typeof value === 'string' && /^[0-9a-f]{64}$/.test(value)
const text = (value: unknown) => typeof value === 'string' && value.trim() !== ''
const count = (value: unknown): value is number => typeof value === 'number' && Number.isSafeInteger(value) && value >= 0
const current = (id: unknown) => id === 'INITIAL' ? id : uuid(id)
function fields(value: unknown, ...keys: string[]) {
  if (!value || typeof value !== 'object') return false
  return keys.every(key => {
    if (!Object.hasOwn(value, key)) return false
    const v = Reflect.get(value, key)
    return typeof v === 'number' ? Number.isFinite(v) : text(v)
  })
}
function equalId(a: unknown, b: unknown) { return !!uuid(a) && uuid(a) === uuid(b) }
export function validTarget(t: TargetRef) {
  return fields(t, 'targetId', 'warehouseId', 'version', 'digest') && !!uuid(t.targetId) && !!uuid(t.warehouseId) &&
    positiveRevision(t.version) && hash(t.digest) && (t.precheckId == null && t.cutDigest == null ||
      fields(t, 'precheckId', 'cutDigest') && !!uuid(t.precheckId) && hash(t.cutDigest))
}
export function validInput(i: PreviewInput) {
  return fields(i, 'siteId', 'modelId', 'versionId', 'manifestKind', 'expectedContentRevision', 'expectedPublishedVersionId') &&
    !!uuid(i.siteId) && !!uuid(i.modelId) && !!uuid(i.versionId) && count(i.expectedContentRevision) &&
    !!current(i.expectedPublishedVersionId) && ['FULL_SNAPSHOT', 'DELTA'].includes(i.manifestKind) &&
    Object.hasOwn(i, 'targetDefinitionRef') && validTarget(i.targetDefinitionRef)
}
export function matchesPreview(input: PreviewInput, p: Preview) {
  if (!validInput(input) || !fields(p, 'previewId', 'previewDigest', 'modelRevision', 'writeGateRevision', 'contentHash',
    'status', 'purpose', 'targetState', 'blockingCount', 'totalIssues', 'totalItems', 'filteredItems') ||
    !Object.hasOwn(p, 'input') || !validInput(p.input)) return false
  const a = input.targetDefinitionRef, b = p.input.targetDefinitionRef
  return equalId(input.siteId, p.input.siteId) && equalId(input.modelId, p.input.modelId) &&
    equalId(input.versionId, p.input.versionId) && input.expectedContentRevision === p.input.expectedContentRevision &&
    current(input.expectedPublishedVersionId) === current(p.input.expectedPublishedVersionId) &&
    input.manifestKind === p.input.manifestKind && equalId(a.warehouseId, b.warehouseId) && equalId(a.targetId, b.targetId) &&
    a.version === b.version && a.digest === b.digest && uuid(a.precheckId) === uuid(b.precheckId) &&
    (a.cutDigest ?? null) === (b.cutDigest ?? null) && hash(p.previewDigest) && hash(p.contentHash) &&
    [p.blockingCount, p.totalIssues, p.totalItems, p.filteredItems].every(count) && p.filteredItems <= p.totalItems &&
    Object.hasOwn(p, 'productionEligible') && typeof p.productionEligible === 'boolean' &&
    Object.hasOwn(p, 'designEligible') && typeof p.designEligible === 'boolean' &&
    (!p.designEligible || (p.productionEligible && p.status === 'Ready' && p.purpose === 'Production' &&
      p.targetState === 'CURRENT' && p.blockingCount === 0)) &&
    Array.isArray(p.issues) && p.issues.length === p.totalIssues && p.issues.every(i => fields(i, 'code', 'severity')) &&
    Array.isArray(p.items) && p.items.length <= p.filteredItems &&
    p.items.every(i => fields(i, 'logicalId', 'objectType', 'action', 'sequenceNo') &&
      uuid(i.logicalId) && Array.isArray(i.problems) && (i.sourceLocationVersion == null || positiveRevision(i.sourceLocationVersion)))
}
// 单页上限只用于网络响应。预留和封存复核的是已合并的预览。
export function matchesPage(input: PreviewInput, page: Preview, blockingOnly: boolean, old?: Preview) {
  if (!matchesPreview(input, page) || !Object.hasOwn(page, 'nextCursor')) return false
  if (old && (!Object.hasOwn(old, 'sourceFrontier') || !Object.hasOwn(page, 'sourceFrontier') ||
    !sameFrontier(old.sourceFrontier, page.sourceFrontier))) return false
  const offset = old?.items.length ?? 0
  if (page.items.length !== Math.min(publicationPageSize, page.filteredItems - offset) ||
    (!blockingOnly && page.filteredItems !== page.totalItems)) return false
  if (offset + page.items.length < page.filteredItems
    ? !text(page.nextCursor) || page.nextCursor === old?.nextCursor
    : page.nextCursor !== null) return false
  let previous = old?.items.at(-1)?.sequenceNo ?? 0
  for (const item of page.items) {
    if (!count(item.sequenceNo) || item.sequenceNo <= previous || item.sequenceNo > page.totalItems ||
      (blockingOnly ? item.blocking !== true : item.sequenceNo !== previous + 1)) return false
    previous = item.sequenceNo
  }
  return true
}
function sameFrontier(a: Preview['sourceFrontier'], b: Preview['sourceFrontier']) {
  return fields(a, 'revision') && fields(b, 'revision') && count(a.revision) && a.revision === b.revision &&
    Object.hasOwn(a, 'publicationId') && Object.hasOwn(b, 'publicationId') &&
    (a.revision === 0 ? a.publicationId === null && b.publicationId === null : equalId(a.publicationId, b.publicationId))
}
export function matchesIdentity(version: string, r: Reservation) {
  return fields(r, 'versionId', 'publicationId', 'publicationRef', 'publicationVersion', 'reservationRef', 'reservationVersion') &&
    equalId(version, r.versionId) && !!uuid(r.publicationId) && !!uuid(r.reservationRef) &&
    r.publicationRef === 'space:' + uuid(r.publicationId) && positiveRevision(r.publicationVersion) &&
    positiveRevision(r.reservationVersion) && Object.hasOwn(r, 'abandoned') && typeof r.abandoned === 'boolean'
}
export function matchesContext(p: Preview, c: FreezeContext) {
  if (!matchesPreview(p.input, p) || !fields(c, 'previewDigest', 'contextRef', 'targetKey', 'operationKind',
    'expectedContentRevision', 'expectedPublishedVersionId', 'expectedModelRevision', 'expectedWriteGateRevision') ||
    !Object.hasOwn(c, 'identity') || !matchesIdentity(p.input.versionId, c.identity) || c.identity.abandoned ||
    c.previewDigest !== p.previewDigest || !hash(c.contextRef) || c.operationKind !== operationKind ||
    c.targetKey !== targetKey(p.input.versionId) || c.expectedContentRevision !== p.input.expectedContentRevision ||
    current(c.expectedPublishedVersionId) !== current(p.input.expectedPublishedVersionId) ||
    c.expectedModelRevision !== p.modelRevision || c.expectedWriteGateRevision !== p.writeGateRevision) return false
  if (!p.designEligible) return c.approvalBinding == null
  const b = c.approvalBinding, target = p.input.targetDefinitionRef
  if (!b || !Object.hasOwn(c, 'approvalBinding') || !Object.hasOwn(b, 'identity') || !Object.hasOwn(b, 'targets') ||
    !Object.hasOwn(b, 'frontier') || !Object.hasOwn(p, 'sourceFrontier') || !sameFrontier(p.sourceFrontier, b.frontier) ||
    !fields(b, 'siteId', 'modelId', 'contextRef', 'previewDigest') || !matchesIdentity(p.input.versionId, b.identity) ||
    !equalId(b.siteId, p.input.siteId) || !equalId(b.modelId, p.input.modelId) || b.contextRef !== c.contextRef ||
    b.previewDigest !== c.previewDigest || !equalId(b.identity.publicationId, c.identity.publicationId) ||
    !equalId(b.identity.reservationRef, c.identity.reservationRef) || b.identity.abandoned ||
    b.identity.publicationVersion !== c.identity.publicationVersion || b.identity.reservationVersion !== c.identity.reservationVersion ||
    !Array.isArray(b.targets) || b.targets.length !== 1) return false
  const t = b.targets[0]
  return !!t && fields(t, 'targetId', 'definitionVersion', 'definitionDigest', 'cutDigest') &&
    equalId(t.targetId, target.targetId) && t.definitionVersion === target.version &&
    t.definitionDigest === target.digest && t.cutDigest === target.cutDigest
}

type Expected = Pick<SealResult, 'publicationId' | 'publicationRef' | 'publicationVersion' | 'versionId' | 'contentRevision' |
  'contentHash' | 'validationRunId' | 'expectedModelRevision' | 'manifestDigest' | 'memberManifestDigest' | 'sourceRevision'> &
  { expectedPublishedVersionId: string, targetId: string }
export interface PendingSeal extends Locator { identityStamp: string, body: SealRequest, expected: Expected }
const expectedKeys = ['publicationId', 'publicationRef', 'publicationVersion', 'versionId', 'contentRevision', 'contentHash',
  'validationRunId', 'expectedModelRevision', 'manifestDigest', 'memberManifestDigest', 'sourceRevision']
function validBasis(e: Expected | SealResult) {
  return fields(e, ...expectedKeys) && !!uuid(e.versionId) && !!uuid(e.publicationId) && !!uuid(e.validationRunId) &&
    positiveRevision(e.publicationVersion) && e.publicationRef === 'space:' + uuid(e.publicationId) &&
    count(e.contentRevision) && count(e.sourceRevision) && e.sourceRevision > 0 &&
    hash(e.contentHash) && hash(e.manifestDigest) && hash(e.memberManifestDigest)
}
export function validPending(p: PendingSeal) {
  if (!fields(p, 'identityStamp', 'operationKind', 'targetKey', 'operationKey') || !Object.hasOwn(p, 'body') ||
    !Object.hasOwn(p, 'expected') || !validBasis(p.expected) || !fields(p.expected, 'expectedPublishedVersionId', 'targetId') ||
    !current(p.expected.expectedPublishedVersionId) || !uuid(p.expected.targetId)) return false
  const b = p.body
  if (!fields(b, 'versionId', 'previewId', 'previewDigest', 'contextRef', 'expectedContentRevision', 'expectedWriteGateRevision', 'reason') ||
    !Object.hasOwn(b, 'sourceDecisionRef') || !fields(b.sourceDecisionRef, 'owner', 'id', 'version', 'digest')) return false
  const d = b.sourceDecisionRef
  return p.operationKind === operationKind && text(p.operationKey) && !p.operationKey.includes('\0') &&
    [...p.operationKey].length <= 80 && p.targetKey === targetKey(b.versionId) &&
    equalId(p.expected.versionId, b.versionId) && b.expectedContentRevision === p.expected.contentRevision &&
    hash(b.previewDigest) && hash(b.contextRef) && positiveRevision(b.expectedWriteGateRevision) &&
    d.owner === 'SPACE-PUB-01' && !!uuid(d.id) && positiveRevision(d.version) && hash(d.digest) && text(b.reason) && b.reason.length <= 1000
}
export function prepareSeal(stamp: string, p: Preview, c: FreezeContext, body: SealRequest, operationKey: string) {
  if (!matchesContext(p, c) || !c.approvalBinding || !p.designEligible || p.blockingCount !== 0 ||
    !Object.hasOwn(p, 'sourceFrontier') ||
    !fields(p, 'validationRunId', 'manifestDigest', 'memberManifestDigest') || !fields(p.sourceFrontier, 'revision') ||
    !count(p.sourceFrontier.revision) || body.previewId !== p.previewId || body.previewDigest !== p.previewDigest ||
    body.contextRef !== c.contextRef || body.expectedWriteGateRevision !== c.expectedWriteGateRevision) return
  const e = c.identity
  const pending: PendingSeal = { identityStamp: stamp, operationKind, targetKey: c.targetKey, operationKey, body,
    expected: { publicationId: e.publicationId, publicationVersion: e.publicationVersion, publicationRef: e.publicationRef,
      versionId: p.input.versionId, targetId: p.input.targetDefinitionRef.targetId, contentRevision: p.input.expectedContentRevision,
      contentHash: p.contentHash, expectedPublishedVersionId: p.input.expectedPublishedVersionId,
      expectedModelRevision: p.modelRevision, sourceRevision: p.sourceFrontier.revision + 1,
      validationRunId: p.validationRunId!, manifestDigest: p.manifestDigest!, memberManifestDigest: p.memberManifestDigest! } }
  return validPending(pending) ? pending : undefined
}

function validResult(r: SealResult) {
  return validBasis(r) && fields(r, 'bindingId', 'freezeRevision', 'sealedModelRevision', 'intentDigest',
    'state', 'transport', 'wmsAdoption', 'runtime', 'promotion') && !!uuid(r.bindingId) && hash(r.intentDigest) &&
    count(r.freezeRevision) && r.freezeRevision > 0 && Object.hasOwn(r, 'previousCurrent') &&
    (r.previousCurrent === null || !!uuid(r.previousCurrent)) && r.state === 'FROZEN' &&
    r.transport === 'AWAITING_DELIVERY_AUTHORIZATION' && r.wmsAdoption === 'UNKNOWN' &&
    r.runtime === 'UNKNOWN' && r.promotion === 'WAITING_OWNER_FACTS'
}
export function matchesResult(p: PendingSeal, value: unknown) {
  const r = value as SealResult
  if (!validPending(p) || !validResult(r)) return false
  const e = p.expected
  return equalId(e.publicationId, r.publicationId) && e.publicationRef === r.publicationRef &&
    e.publicationVersion === r.publicationVersion && equalId(e.versionId, r.versionId) &&
    e.contentRevision === r.contentRevision && e.contentHash === r.contentHash && equalId(e.validationRunId, r.validationRunId) &&
    e.expectedModelRevision === r.expectedModelRevision && e.manifestDigest === r.manifestDigest &&
    e.memberManifestDigest === r.memberManifestDigest && e.sourceRevision === r.sourceRevision &&
    current(e.expectedPublishedVersionId) === (r.previousCurrent === null ? 'INITIAL' : uuid(r.previousCurrent)) &&
    BigInt(p.body.expectedWriteGateRevision) + 1n === BigInt(r.freezeRevision)
}
export function matchesOriginal(reference: Reservation | SealResult, view: Original, targetId?: string) {
  const r = view?.result
  if (!validResult(r) || !Object.hasOwn(view, 'result') || !Object.hasOwn(view, 'targets') || !fields(view, 'currentEffect') ||
    !fields(reference, 'versionId', 'publicationId', 'publicationVersion', 'publicationRef') ||
    !equalId(reference.versionId, r.versionId) || !equalId(reference.publicationId, r.publicationId) ||
    reference.publicationRef !== r.publicationRef || reference.publicationVersion !== r.publicationVersion ||
    !['FROZEN', 'SUPERSEDED'].includes(view.currentEffect) || !Array.isArray(view.targets) || view.targets.length !== 1) return false
  if ('bindingId' in reference && (!validResult(reference) || !equalId(reference.bindingId, r.bindingId) ||
    reference.intentDigest !== r.intentDigest || reference.manifestDigest !== r.manifestDigest ||
    reference.memberManifestDigest !== r.memberManifestDigest || reference.contentHash !== r.contentHash ||
    reference.contentRevision !== r.contentRevision || !equalId(reference.validationRunId, r.validationRunId) ||
    reference.sourceRevision !== r.sourceRevision || reference.freezeRevision !== r.freezeRevision ||
    reference.expectedModelRevision !== r.expectedModelRevision || reference.sealedModelRevision !== r.sealedModelRevision ||
    uuid(reference.previousCurrent) !== uuid(r.previousCurrent))) return false
  return view.targets.every(t => fields(t, 'targetId', 'deliveryId', 'raw', 'rawSha') && uuid(t.targetId) &&
    (!targetId || equalId(t.targetId, targetId)) && uuid(t.deliveryId) && hash(t.rawSha) && text(t.raw))
}
