import type { ReleaseCommand, ReleaseReceipt } from '@/api/mes/workOrderRelease'
import { identityStamp } from './identity'
import { digestValue, sameWorkOrderId } from './workOrderIntakeRecovery'

function field(value: unknown, name: string): unknown {
  return value !== null && typeof value === 'object' && Object.hasOwn(value, name)
    ? (value as Record<string, unknown>)[name]
    : undefined
}

export function sameReleaseRoot(left: unknown, right: unknown) {
  const digest = field(left, 'snapshotDigest')
  return sameWorkOrderId(field(left, 'rootId'), field(right, 'rootId'))
    && sameWorkOrderId(field(left, 'snapshotId'), field(right, 'snapshotId'))
    && digestValue(digest) && digest === field(right, 'snapshotDigest')
}

export function matchesReleaseReceipt(command: unknown, receipt: unknown): receipt is ReleaseReceipt {
  const expected = field(command, 'roots')
  const actual = field(receipt, 'roots')
  return sameWorkOrderId(field(command, 'operationId'), field(receipt, 'operationId'))
    && Array.isArray(expected) && Array.isArray(actual) && expected.length > 0 && expected.length === actual.length
    && expected.every(root => actual.filter(result => sameReleaseRoot(root, result) && field(result, 'lifecycle') === 'RELEASED').length === 1)
    && actual.every(result => expected.filter(root => sameReleaseRoot(root, result)).length === 1)
}

export function matchesReleaseOriginal(command: unknown, rootId: string, result: unknown) {
  return field(result, 'state') === 'COMMITTED'
    && sameWorkOrderId(field(result, 'rootId'), rootId)
    && sameWorkOrderId(field(command, 'operationId'), field(result, 'operationId'))
    && matchesReleaseReceipt(command, field(result, 'receipt'))
}

export interface ReleaseDraft {
  command: ReleaseCommand
  rolledBack: boolean
}

export function readReleaseDraft(slot: string): ReleaseDraft | null {
  const raw = sessionStorage.getItem(slot)
  if (raw === null) return null
  let saved: unknown
  try { saved = JSON.parse(raw) } catch { throw new Error('保存的下达请求不完整。') }
  const stamp = field(saved, 'stamp')
  if (typeof stamp !== 'string' || !stamp) throw new Error('保存的下达请求缺少身份。')
  if (stamp !== identityStamp()) {
    sessionStorage.removeItem(slot)
    return null
  }
  const command = field(saved, 'command')
  const operation = field(command, 'operationId')
  const roots = field(command, 'roots')
  if (!sameWorkOrderId(operation, operation) || !Array.isArray(roots) || roots.length !== 1
    || !sameReleaseRoot(roots[0], roots[0]) || !Array.isArray(field(roots[0], 'occurrences')))
    throw new Error('保存的下达请求不完整。')
  return { command: command as ReleaseCommand, rolledBack: field(saved, 'rolledBack') === true }
}

export function saveReleaseDraft(slot: string, draft: ReleaseDraft) {
  sessionStorage.setItem(slot, JSON.stringify({ stamp: identityStamp(), ...draft }))
}

export function clearReleaseDraft(slot: string, operationId: string) {
  if (sameWorkOrderId(readReleaseDraft(slot)?.command.operationId, operationId)) sessionStorage.removeItem(slot)
}
