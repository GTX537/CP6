import type { ExecutionIdentity } from '@/api/mes/executionIntents'
import type { WorkOrderIntakeCommand, WorkOrderIntakeReceipt } from '@/api/mes/workOrderIntake'
import { identityStamp } from './identity'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const digest = /^[0-9a-f]{64}$/

function field(value: unknown, name: string): unknown {
  return value !== null && typeof value === 'object' && Object.hasOwn(value, name)
    ? (value as Record<string, unknown>)[name]
    : undefined
}

function text(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0
}

export function sameWorkOrderId(left: unknown, right: unknown): boolean {
  return text(left) && text(right) && uuid.test(left) && uuid.test(right)
    && left !== '00000000-0000-0000-0000-000000000000' && left.toLowerCase() === right.toLowerCase()
}

export function digestValue(value: unknown): value is string {
  return typeof value === 'string' && digest.test(value)
}

export function sameWorkOrderIntent(left: unknown, right: unknown): boolean {
  const key = field(left, 'executionRequestKey')
  const checksum = field(left, 'requestDigest')
  return text(key) && key === field(right, 'executionRequestKey')
    && digestValue(checksum) && checksum === field(right, 'requestDigest')
    && sameWorkOrderId(field(left, 'reservedRoot'), field(right, 'reservedRoot'))
}

export function matchesIntakeReceipt(intent: ExecutionIdentity, receipt: unknown): receipt is WorkOrderIntakeReceipt {
  const snapshot = field(receipt, 'snapshotId')
  return sameWorkOrderIntent(intent, field(receipt, 'intent'))
    && sameWorkOrderId(intent.reservedRoot, field(receipt, 'workOrderId'))
    && text(field(receipt, 'workOrderNo')) && sameWorkOrderId(snapshot, snapshot)
    && digestValue(field(receipt, 'snapshotDigest'))
}

export function validIntakeSeals(value: unknown): value is NonNullable<WorkOrderIntakeCommand['deviationSeals']> {
  if (!Array.isArray(value) || value.length === 0) return false
  const claimIds = new Set<string>()
  const scopeIds = new Set<string>()
  for (const seal of value) {
    const claim = field(seal, 'claimId')
    const policy = field(seal, 'policy')
    const scope = field(policy, 'scopeId')
    const number = field(policy, 'policyNumber')
    if (typeof claim !== 'string' || !sameWorkOrderId(claim, claim)
      || typeof scope !== 'string' || !sameWorkOrderId(scope, scope)
      || typeof number !== 'number' || !Number.isSafeInteger(number) || number <= 0
      || !digestValue(field(policy, 'decisionDigest')) || !digestValue(field(seal, 'inputDigest'))
      || claimIds.has(claim.toLowerCase()) || scopeIds.has(scope.toLowerCase())) return false
    claimIds.add(claim.toLowerCase())
    scopeIds.add(scope.toLowerCase())
  }
  return true
}

export function workOrderIntakeRecord(slot: string): WorkOrderIntakeCommand | null {
  const raw = localStorage.getItem(slot)
  if (raw === null) return null
  let record: unknown
  try { record = JSON.parse(raw) } catch { throw new Error('无法读取保存的建单请求。') }
  if (field(record, 'stamp') !== identityStamp()) {
    localStorage.removeItem(slot)
    return null
  }
  const body = field(record, 'body')
  const intent = field(body, 'intent')
  const reservation = field(body, 'reservation')
  const reservationId = field(reservation, 'id')
  const version = field(reservation, 'version')
  const department = field(body, 'departmentId')
  const seals = field(body, 'deviationSeals')
  if (!sameWorkOrderIntent(intent, intent) || !sameWorkOrderId(reservationId, reservationId)
    || typeof version !== 'number' || !Number.isSafeInteger(version) || version < 1
    || !digestValue(field(reservation, 'inputDigest')) || !text(field(body, 'authorityVersion'))
    || department !== null && !sameWorkOrderId(department, department)
    || seals !== undefined && !validIntakeSeals(seals))
    throw new Error('保存的建单请求不完整。')
  return body as WorkOrderIntakeCommand
}

export function saveWorkOrderIntakeRecord(slot: string, body: WorkOrderIntakeCommand) {
  localStorage.setItem(slot, JSON.stringify({ stamp: identityStamp(), body }))
}
