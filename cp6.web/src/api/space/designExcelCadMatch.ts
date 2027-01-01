import http from '../http'
import type {
  ICompensateSpaceExcelCadApplyRequest,
  ICompensateSpaceExcelCadApplyResponse,
  IConfirmSpaceExcelCadMatchRequest,
  IConfirmSpaceExcelCadMatchResponse,
  ISpaceExcelCadApplyDto,
  ISpaceExcelCadMatchDto,
  ISpaceCadCoordinateMetadataV1,
  ISpaceExcelRackValuesV1,
  IStartSpaceExcelCadMatchRequest,
  IStartSpaceExcelCadMatchResponse,
} from '../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

const root = '/space/design/v1'

export interface ImportSource {
  sourceId: string
  fileId: string
  originalName: string
  sha256: string
  sizeBytes: number
  jobId: string
  attemptId: string
  parserVersion: string
  mappingProfileId: string
  mappingProfileVersion: number
  mappingDefinitionSha256: string
}

export interface ImportReview {
  parentJobId: string
  artifactPayloadSha256: string
  excelRowId: string
  matchEvidenceSha256: string
  decision: 'Correct' | 'Accept' | 'Reject'
  reason: string
}

export interface ImportReviewRecord extends ImportReview {
  actorId: string
  reviewedAtUtc: string
  before: ISpaceExcelRackValuesV1
  after: ISpaceExcelRackValuesV1
}

export interface ReviewLookup {
  operationId: string
  parentJobId: string
  artifactPayloadSha256: string
  state: 'REGISTERED' | 'UNREGISTERED' | 'REJECTED'
  reason?: string | null
  jobId?: string | null
  review?: ImportReviewRecord | null
}

export interface ImportPreview {
  schemaVersion: number
  siteId: string
  excel: ImportSource
  cad: ImportSource
  artifactFileId: string
  cadArtifactId: string
  cadArtifactFileId: string
  cadArtifactFileSha256: string
  cadProducerJobId: string
  previewSetSha256: string
  providerKey?: string | null
  providerVersion?: string | null
  providerStatus: 'QUALIFIED' | 'UNKNOWN'
  coordinates: ISpaceCadCoordinateMetadataV1
  originalProjectionSha256: string
  memberCount: number
  findingCount: number
  isCurrent: boolean
  successorJobId?: string | null
  reviews: ImportReviewRecord[]
}

// HTTP 适配器直接接收和发送 JSON，嵌套值沿用原报文约束，无需生成类的实例方法。
export interface MatchPage extends Omit<ISpaceExcelCadMatchDto, 'importPreview'> {
  importPreview?: ImportPreview | null
}

export interface ReviewRequest extends Omit<IStartSpaceExcelCadMatchRequest, 'review'> {
  review: ImportReview & { xMillimeters?: number, yMillimeters?: number }
}

export interface SpaceExcelCadMatchFilters {
  disposition?: string
  rackCode?: string
  sourceRef?: string
  onlyLocatable?: boolean
  limit?: number
  cursor?: string
}

export const designExcelCadMatchApi = {
  start(
    versionId: string,
    request: IStartSpaceExcelCadMatchRequest | ReviewRequest,
    idempotencyKey: string,
  ) {
    return http.post<unknown, IStartSpaceExcelCadMatchResponse>(
      `${root}/versions/${versionId}/excel-cad-matches`,
      request,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    )
  },

  get(
    versionId: string,
    jobId: string,
    filters: SpaceExcelCadMatchFilters = {},
  ) {
    return http.get<unknown, MatchPage>(
      `${root}/versions/${versionId}/excel-cad-matches/${jobId}`,
      { params: filters },
    )
  },

  lookup(versionId: string, jobId: string, operationId: string) {
    return http.get<unknown, ReviewLookup>(
      `${root}/versions/${versionId}/excel-cad-matches/${jobId}/review-operations/${operationId}`,
    )
  },

  download(versionId: string, jobId: string, fileId: string) {
    return http.get<unknown, Blob>(
      `${root}/versions/${versionId}/excel-cad-matches/${jobId}/files/${fileId}`,
      { responseType: 'blob', headers: { Accept: 'application/octet-stream' } },
    )
  },

  confirm(
    versionId: string,
    matchJobId: string,
    request: IConfirmSpaceExcelCadMatchRequest,
    idempotencyKey: string,
  ) {
    return http.post<unknown, IConfirmSpaceExcelCadMatchResponse>(
      `${root}/versions/${versionId}/excel-cad-matches/${matchJobId}/confirmations`,
      request,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    )
  },

  getConfirmation(
    versionId: string,
    matchJobId: string,
    applyJobId: string,
  ) {
    return http.get<unknown, ISpaceExcelCadApplyDto>(
      `${root}/versions/${versionId}/excel-cad-matches/${matchJobId}`
      + `/confirmations/${applyJobId}`,
    )
  },

  compensate(
    versionId: string,
    matchJobId: string,
    applyJobId: string,
    request: ICompensateSpaceExcelCadApplyRequest,
    idempotencyKey: string,
  ) {
    return http.post<unknown, ICompensateSpaceExcelCadApplyResponse>(
      `${root}/versions/${versionId}/excel-cad-matches/${matchJobId}`
      + `/confirmations/${applyJobId}:compensate`,
      request,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    )
  },
}
