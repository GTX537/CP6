import { identityStamp } from '@/auth/identity'
import { iqcPaths, type IqcAction } from '@/api/wms/iqcPurchase'

export interface IqcAttempt {
  stamp: string
  key: string
  action: IqcAction
  receiptId: string
  partId: string
  taskId: string | null
  etag: string | null
  body: string
  recovery: 'UNKNOWN' | 'TECHNICAL_RETRY'
}

const storageKey = 'cp6-iqc-purchase-attempt-v1'

// 只有本次明确未写入，才允许放弃原意图。未知的代理或锁冲突响应继续查原键。
const rejectedConflicts = new Set([
  'IQC_COMMAND_CONFLICT', 'IQC_SOURCE_SCOPE_CHANGED', 'IQC_RECEIPT_QUALITY_SCOPE_CHANGED', 'IQC_PROGRAM_CHANGED',
  'IQC_TASK_BASIS_CHANGED', 'IQC_TASK_STATE_CHANGED', 'IQC_TASK_NOT_EXECUTING', 'IQC_OBSERVATION_SET_CHANGED',
  'IQC_QUALIFICATION_CHANGED', 'IQC_PROFESSIONAL_EVIDENCE_CHANGED', 'IQC_SLOT_HEAD_CHANGED', 'IQC_SAMPLE_ALREADY_TAKEN',
  'SLOT_ALREADY_OBSERVED', 'IQC_RETEST_INCOMPLETE', 'IQC_WITHDRAWAL_REQUIRED', 'CONTENT_APPROVAL_STALE', 'STALE_FAMILY_PROOF',
])

export function afterIqcFailure(status?: number, code?: string): IqcAttempt['recovery'] | null {
  if (status === 503 && code === 'TECHNICAL_RETRY' || status === 409 && code === 'IQC_CONTENT_APPROVAL_REQUIRED')
    return 'TECHNICAL_RETRY'
  if (status === 409) return code && rejectedConflicts.has(code) ? null : 'UNKNOWN'
  return status && [400, 403, 404, 412, 422].includes(status) && code ? null : 'UNKNOWN'
}

function record(value: unknown): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && !Array.isArray(value)
}

function text(value: Record<string, unknown>, key: string): string | null {
  const field = value[key]
  return Object.hasOwn(value, key) && typeof field === 'string' && field.trim() ? field : null
}

export function iqcId(value: unknown): string | null {
  return typeof value === 'string' && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value)
    && value !== '00000000-0000-0000-0000-000000000000' ? value.toLowerCase() : null
}

function id(value: Record<string, unknown>, key: string): string | null {
  return iqcId(text(value, key))
}

export function sameIqcId(first: unknown, second: unknown): boolean {
  const expected = iqcId(first)
  return expected !== null && expected === iqcId(second)
}

export function matchIqcReceipt(attempt: unknown, response: unknown): string | null {
  if (!record(attempt) || !record(response)) return null
  const action = text(attempt, 'action')
  if (!action || !Object.hasOwn(iqcPaths, action) || text(response, 'action') !== action) return null
  const key = id(attempt, 'key')
  const receipt = id(attempt, 'receiptId')
  const part = id(attempt, 'partId')
  const task = id(response, 'taskId')
  const revision = response.revision
  if (!key || !receipt || !part || !task || key !== id(response, 'requestKey') ||
      receipt !== id(response, 'receiptId') || part !== id(response, 'partId') ||
      !Object.hasOwn(response, 'revision') || typeof revision !== 'number' || !Number.isSafeInteger(revision) || revision < 1 ||
      !/^[0-9a-f]{64}$/.test(text(response, 'observationSnapshotRef') ?? '')) return null
  if (action === 'FREEZE' || action === 'REVIEW_PACKET' || action === 'DECIDE') {
    if (id(attempt, 'taskId') !== task || !Object.hasOwn(response, 'disposition') || !record(response.disposition)) return null
    const detail = response.disposition
    let input: unknown
    try { input = JSON.parse(text(attempt, 'body') ?? '') } catch { return null }
    if (!record(input) || !Object.hasOwn(input, 'expectedRevision') || !Object.hasOwn(detail, 'revision') ||
      typeof input.expectedRevision !== 'number' || !Number.isSafeInteger(input.expectedRevision) || input.expectedRevision < 0 ||
      !Number.isSafeInteger(detail.revision) || detail.revision !== input.expectedRevision + 1) return null
    const packet = id(detail, 'packetId')
    const digest = text(detail, 'packetDigest')
    if (!packet || !digest || !/^[0-9a-f]{64}$/.test(digest)) return null
    const state = text(response, 'state')
    if (action === 'FREEZE') {
      if (state !== 'FROZEN' || text(input, 'observationSnapshotRef') !== text(response, 'observationSnapshotRef')) return null
    } else {
      if (packet !== id(input, 'packetId') || digest !== text(input, 'packetDigest')) return null
      if (action === 'REVIEW_PACKET') {
        if (!state || !['APPROVED', 'RETURNED', 'REJECTED'].includes(state) || text(input, 'outcome') !== state) return null
      } else if (state === 'TRANSFERRED') {
        if (text(input, 'kind') !== 'TRANSFER' ||
          ['grKey', 'stockKey', 'decisionId', 'sequence'].some(field => detail[field] != null)) return null
      } else {
        const gr = id(detail, 'grKey'), stock = id(detail, 'stockKey')
        if (!['FULL_SNAPSHOT', 'DELTA', 'WITHDRAW'].includes(text(input, 'kind') ?? '') ||
          state !== 'DECIDED' || !gr || !stock || gr === stock || !id(detail, 'decisionId') ||
          !Object.hasOwn(detail, 'sequence') || typeof detail.sequence !== 'number' ||
          !Number.isSafeInteger(detail.sequence) || detail.sequence <= 0) return null
      }
    }
  } else if (action === 'REGISTER') {
    if (!Object.hasOwn(attempt, 'taskId') || attempt.taskId !== null || text(response, 'state') !== 'CREATED') return null
  } else {
    const expectedStates: Partial<Record<IqcAction, string>> = { ASSIGN: 'ASSIGNED', START: 'IN_PROGRESS', CANCEL: 'CANCELLED' }
    if (id(attempt, 'taskId') !== task || text(response, 'state') !== (expectedStates[action as IqcAction] ?? 'COMMITTED')) return null
  }
  return task
}

export function readIqcAttempt(stamp = identityStamp()): IqcAttempt | null {
  let value: unknown
  try { value = JSON.parse(sessionStorage.getItem(storageKey) ?? 'null') }
  catch { value = null }
  if (record(value) && text(value, 'stamp') === stamp && id(value, 'key') &&
      id(value, 'receiptId') && id(value, 'partId') && Object.hasOwn(iqcPaths, text(value, 'action') ?? '') &&
      text(value, 'body') && (value.recovery === 'UNKNOWN' || value.recovery === 'TECHNICAL_RETRY') &&
      (value.action === 'REGISTER' ? Object.hasOwn(value, 'taskId') && value.taskId === null : id(value, 'taskId') && text(value, 'etag')))
    return value as unknown as IqcAttempt
  sessionStorage.removeItem(storageKey)
  return null
}

export function writeIqcAttempt(attempt: IqcAttempt | null): void {
  if (attempt && attempt.stamp === identityStamp()) sessionStorage.setItem(storageKey, JSON.stringify(attempt))
  else sessionStorage.removeItem(storageKey)
}
