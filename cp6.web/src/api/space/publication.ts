import http from '../http'

export interface TargetRef {
  warehouseId: string
  targetId: string
  version: string
  digest: string
  precheckId?: string | null
  cutDigest?: string | null
}
export interface PreviewInput {
  siteId: string
  modelId: string
  versionId: string
  expectedContentRevision: number
  expectedPublishedVersionId: string
  targetDefinitionRef: TargetRef
  manifestKind: string
}
export interface PreviewItem {
  sequenceNo: number
  logicalId: string
  objectType: string
  action: string
  beforeCode?: string | null
  afterCode?: string | null
  legacyPublishVersion?: string | null
  sourceLocationVersion?: string | null
  sourceState?: string | null
  versionsDiffer?: boolean | null
  blocking: boolean
  problems: string[]
}
export interface Preview {
  input: PreviewInput
  previewId: string
  previewDigest: string
  modelRevision: string
  writeGateRevision: string
  status: string
  purpose: string
  validationRunId: string | null
  contentHash: string
  manifestDigest: string | null
  memberManifestDigest: string | null
  targetState: string
  targetMembers: number | null
  boundLocations: number | null
  manifestOperations: number | null
  totalItems: number
  filteredItems: number
  totalIssues: number
  blockingCount: number
  designEligible: boolean
  productionEligible: boolean
  issues: { code: string, logicalId: string | null, severity: string }[]
  items: PreviewItem[]
  nextCursor: string | null
  sourceFrontier: { revision: number, publicationId: string | null }
}
export interface Reservation {
  versionId: string
  publicationId: string
  publicationRef: string
  publicationVersion: string
  reservationRef: string
  reservationVersion: string
  abandoned: boolean
}
export interface FreezeContext {
  identity: Reservation
  previewDigest: string
  contextRef: string
  targetKey: string
  operationKind: string
  expectedContentRevision: number
  expectedPublishedVersionId: string
  expectedModelRevision: string
  expectedWriteGateRevision: string
  approvalBinding: {
    siteId: string, modelId: string, identity: Reservation, contextRef: string, previewDigest: string,
    frontier: Preview['sourceFrontier'],
    targets: { targetId: string, definitionVersion: string, definitionDigest: string, cutDigest: string }[]
  } | null
}
export interface SealRequest {
  versionId: string
  previewId: string
  previewDigest: string
  contextRef: string
  expectedContentRevision: number
  expectedWriteGateRevision: string
  sourceDecisionRef: { owner: string, id: string, version: string, digest: string }
  reason: string
}
export interface SealResult {
  publicationId: string
  publicationRef: string
  publicationVersion: string
  versionId: string
  contentRevision: number
  contentHash: string
  validationRunId: string
  previousCurrent: string | null
  expectedModelRevision: string
  manifestDigest: string
  memberManifestDigest: string
  sourceRevision: number
  freezeRevision: number
  sealedModelRevision: string
  intentDigest: string
  bindingId: string
  state: string
  transport: string
  wmsAdoption: string
  runtime: string
  promotion: string
}
export interface Original {
  result: SealResult
  currentEffect: string
  targets: { targetId: string, raw: string, rawSha: string, deliveryId: string }[]
}
export interface Locator { operationKind: string, targetKey: string, operationKey: string }

const root = '/space/publications/v1/'
export const publicationPageSize = 50
const config = { handleErrorLocally: true, timeout: 60000 }
export const publicationApi = {
  preview: (input: PreviewInput, blockingOnly: boolean) =>
    http.post<unknown, Preview>(root + 'previews', input, { ...config, params: { blockingOnly, limit: publicationPageSize } }),
  page: (previewId: string, blockingOnly: boolean, cursor: string) =>
    http.get<unknown, Preview>(root + 'previews/' + encodeURIComponent(previewId) + '/items',
      { ...config, params: { blockingOnly, limit: publicationPageSize, cursor } }),
  reserve: ({ previewId, previewDigest }: Preview) =>
    http.post<unknown, FreezeContext>(root + 'reservations', { previewId, previewDigest }, config),
  reservation: (versionId: string) => http.get<unknown, Reservation>(root + 'versions/' + versionId + '/reservation', config),
  seal: (body: SealRequest, operationKey: string) =>
    http.post<unknown, SealResult>(root + 'publications', body, { ...config, headers: { 'Idempotency-Key': operationKey } }),
  lookup: ({ operationKind, targetKey, operationKey }: Locator) =>
    http.get<unknown, SealResult>(root + 'operations/lookup', { ...config, params: { operationKind, targetKey, operationKey } }),
  original: (publicationId: string) => http.get<unknown, Original>(root + 'publications/' + publicationId, config),
}
