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
  if (action === 'REGISTER') {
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
