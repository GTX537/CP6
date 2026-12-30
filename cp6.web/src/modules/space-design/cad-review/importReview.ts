import type { ImportSource, MatchPage, ReviewLookup, ReviewRequest } from '@/api/space/designExcelCadMatch'
import type { ISpaceExcelRackValuesV1 } from '../../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

export interface PendingReview {
  stamp: string
  version: string
  key: string
  body: ReviewRequest
  before: ISpaceExcelRackValuesV1
}

const hash = /^[0-9a-f]{64}$/
export function normalizedId(value?: string | null) {
  if (typeof value !== 'string') return ''
  const id = value.trim().toLowerCase()
  const plain = (id.startsWith('{') && id.endsWith('}')) || (id.startsWith('(') && id.endsWith(')'))
    ? id.slice(1, -1) : id
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(plain)
    ? plain.replaceAll('-', '') : id
}

export function sameId(a?: string | null, b?: string | null) {
  const id = normalizedId(a)
  return Boolean(id) && id === normalizedId(b)
}

function complete(value: object | undefined | null, keys: string[]) {
  if (!value) return false
  const record = value as Record<string, unknown>
  return keys.every(key => {
    const field = record[key]
    return Object.hasOwn(record, key) && (typeof field === 'number'
      ? Number.isFinite(field) : typeof field === 'string' && Boolean(field.trim()))
  })
}

function source(file: ImportSource, id?: string, job?: string) {
  return complete(file, ['sourceId', 'fileId', 'jobId', 'attemptId', 'sha256', 'originalName', 'parserVersion',
    'mappingProfileId', 'mappingProfileVersion', 'mappingDefinitionSha256', 'sizeBytes'])
    && sameId(file.sourceId, id) && sameId(file.jobId, job) && hash.test(file.sha256)
    && hash.test(file.mappingDefinitionSha256) && file.sizeBytes > 0 && file.mappingProfileVersion > 0
}

export function reviewable(page: MatchPage) {
  const proof = page.importPreview
  const coordinates = proof?.coordinates
  return Boolean(proof?.isCurrent && !proof.successorJobId && proof.schemaVersion === 1
    && complete(page, ['jobId', 'modelVersionId', 'artifactId', 'artifactPayloadSha256', 'floorLogicalId',
      'excelSourceId', 'preflightJobId', 'cadSourceId', 'cadParseJobId', 'expectedContentRevision'])
    && page.jobStatus === 'Succeeded' && hash.test(page.artifactPayloadSha256!)
    && Number.isSafeInteger(page.expectedContentRevision) && page.expectedContentRevision! >= 0
    && source(proof.excel, page.excelSourceId, page.preflightJobId)
    && source(proof.cad, page.cadSourceId, page.cadParseJobId)
    && coordinates?.unitConfirmed && coordinates.sourceSha256 === proof.cad.sha256
    && sameId(coordinates.targetFloor?.floorLogicalId, page.floorLogicalId)
    && coordinates.targetFloor.coordinateSystem === 'LOCAL_MM_Z_UP' && hash.test(coordinates.transformSha256)
    && coordinates.confirmedUnit && coordinates.confirmedUnit !== 'Unknown'
    && Number.isFinite(coordinates.confirmedScaleToMillimeters) && coordinates.confirmedScaleToMillimeters > 0)
}

const fingerprint = ['excelSourceId', 'cadSourceId', 'cadParseJobId', 'preflightJobId', 'floorLogicalId'] as const

export function samePreview(page: MatchPage, record: PendingReview) {
  const body = record.body
  return complete(page, [...fingerprint, 'jobId', 'modelVersionId', 'artifactPayloadSha256', 'expectedContentRevision'])
    && complete(body, [...fingerprint, 'expectedContentRevision'])
    && complete(body.review, ['parentJobId', 'artifactPayloadSha256', 'excelRowId', 'matchEvidenceSha256', 'decision', 'reason'])
    && sameId(page.modelVersionId, record.version) && sameId(page.jobId, body.review.parentJobId)
    && fingerprint.every(field => sameId(page[field], body[field]))
    && page.expectedContentRevision === body.expectedContentRevision
    && page.artifactPayloadSha256 === body.review.artifactPayloadSha256
}

const fields = ['floorCode', 'zoneCode', 'rackCode', 'xMillimeters', 'yMillimeters', 'zMillimeters',
  'widthMillimeters', 'depthMillimeters', 'heightMillimeters', 'rotationZDegrees', 'rackTemplateCode', 'lifecycleStatus'] as const

export function matchesLookup(record: PendingReview, lookup: ReviewLookup) {
  const intent = record.body.review
  if (!complete(record, ['key', 'stamp', 'version']) ||
      !complete(intent, ['parentJobId', 'artifactPayloadSha256', 'excelRowId', 'matchEvidenceSha256', 'decision', 'reason']) ||
      !complete(lookup, ['operationId', 'parentJobId', 'artifactPayloadSha256', 'state']) ||
      !sameId(lookup.operationId, record.key) || !sameId(lookup.parentJobId, intent.parentJobId) ||
      lookup.artifactPayloadSha256 !== intent.artifactPayloadSha256) return false
  if (lookup.state !== 'REGISTERED')
    return !lookup.jobId && !lookup.review && (lookup.state === 'UNREGISTERED' ||
      (lookup.state === 'REJECTED' && Boolean(lookup.reason?.trim())))
  const review = lookup.review
  if (!lookup.jobId?.trim() || !review || !complete(review, ['parentJobId', 'artifactPayloadSha256', 'excelRowId',
    'matchEvidenceSha256', 'decision', 'reason', 'actorId', 'reviewedAtUtc']) ||
    !Number.isFinite(Date.parse(review.reviewedAtUtc)) || !review.before || !review.after || !record.before ||
    !sameId(review.parentJobId, intent.parentJobId) || review.artifactPayloadSha256 !== intent.artifactPayloadSha256 ||
    review.matchEvidenceSha256 !== intent.matchEvidenceSha256 || review.excelRowId !== intent.excelRowId ||
    review.reason !== intent.reason || review.decision !== intent.decision) return false
  if (intent.decision === 'Correct' && (![record.before, review.before, review.after, intent]
    .every(x => complete(x, ['xMillimeters', 'yMillimeters']) &&
      Number.isFinite(x.xMillimeters) && Number.isFinite(x.yMillimeters)))) return false
  const after = intent.decision === 'Correct'
    ? { ...record.before, xMillimeters: intent.xMillimeters, yMillimeters: intent.yMillimeters } : record.before
  return fields.every(field => (record.before[field] ?? null) === (review.before[field] ?? null)
    && (after[field] ?? null) === (review.after[field] ?? null))
}

const messages: Record<string, [string, string]> = {
  SPACE_EXCEL_CAD_MATCH_INVALID: ['请核对候选行、楼层内坐标与校正理由。', 'Check the row, floor bounds and reason.'],
  SPACE_EXCEL_CAD_MATCH_ARTIFACT_INVALID: ['原制品不可用，请重新预览。', 'The original file is unavailable. Run a new preview.'],
  SPACE_CONCURRENCY_CONFLICT: ['预览或权限已变化，请刷新原作业。', 'The preview or access changed. Refresh the original job.'],
  SOURCE_VERSION_FROZEN: ['设计已冻结，请选择可编辑草稿。', 'This design is frozen. Select an editable draft.'],
  SPACE_IDEMPOTENCY_KEY_REUSED: ['审核编号与原记录冲突，请核对原件。', 'The request conflicts with the original review.'],
  RESOURCE_NOT_FOUND: ['无权读取或未找到记录，请核实当前站点权限。', 'Check your access to this site.'],
}

export function reviewError(error: unknown) {
  const response = (error as { response?: { data?: { code?: string }, status?: number } })?.response
  const code = response?.status === 404 ? 'RESOURCE_NOT_FOUND' : response?.data?.code
  const message = code && Object.hasOwn(messages, code) ? messages[code] : undefined
  return message?.[document.documentElement.lang === 'en' ? 1 : 0] ?? ''
}
