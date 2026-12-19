import http from '../http'
import type { EngineeringEnvelope } from '../plm/engineeringProducts'
import { baselineResponse } from '@/auth/baselineRecovery'
import { digestValue, sameWorkOrderId } from '@/auth/workOrderIntakeRecovery'

interface Ref { owner: string; id: string; version: string }
interface Evidence { ref: Ref; digest: string }
interface Quantity { value: string; unitRef: Ref }
export interface MaterialRow {
  binding: {
    rootWorkOrderId: string
    workOrderId: string
    snapshotId: string
    snapshotDigest: string
    materialLineId: string
    materialObligationId: string
    operationId: string
    transitionRef: Evidence
    itemRef: Ref
    unitRef: Ref
    purpose: string
  }
  application: { materialObligationId: string; transition: Evidence; receiptId: string }
  transition: { transferred: Quantity; retained: Quantity; pending: Quantity }
  knowledge: 'KNOWN' | 'PARTIAL' | 'UNKNOWN'
  planned: Quantity
  net: Quantity | null
  reserved: Quantity | null
  consumed: Quantity | null
  returned: Quantity | null
  lineSide: Quantity | null
  protections: Evidence[]
  pending: { actionId: string; nativeKind: string }[]
}

export function readMaterials(root: string, snapshot: string) {
  return http.get<unknown, EngineeringEnvelope<MaterialRow[]>>(
    `/mes/work-orders/intake/${root}/snapshots/${snapshot}/materials`, { timeout: 480000 },
  ).then(baselineResponse)
}

function fields(value: unknown, ...names: string[]): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && names.every(name => Object.hasOwn(value, name))
}
function text(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0
}
function reference(value: unknown): value is Ref {
  return fields(value, 'owner', 'id', 'version') && text(value.owner) && text(value.id) && text(value.version)
}
function evidence(value: unknown): value is Evidence {
  return fields(value, 'ref', 'digest') && reference(value.ref) && digestValue(value.digest)
}
function quantity(value: unknown, unit: Ref) {
  return fields(value, 'value', 'unitRef') && text(value.value) && /^[0-9]{1,13}(\.[0-9]{1,8})?$/.test(value.value)
    && reference(value.unitRef) && unit.owner === value.unitRef.owner && sameWorkOrderId(unit.id, value.unitRef.id)
    && unit.version === value.unitRef.version
}

export function matchesMaterial(intake: unknown, row: unknown): row is MaterialRow {
  if (!fields(intake, 'workOrderId', 'snapshotId', 'snapshotDigest') || !digestValue(intake.snapshotDigest)
    || !fields(row, 'binding', 'application', 'transition', 'knowledge', 'planned', 'net', 'reserved', 'consumed',
      'lineSide', 'returned', 'protections', 'pending')) return false
  const b = row.binding
  const a = row.application
  if (!fields(b, 'workOrderId', 'rootWorkOrderId', 'snapshotId', 'snapshotDigest', 'materialLineId', 'operationId',
    'materialObligationId', 'itemRef', 'unitRef', 'transitionRef', 'purpose')
    || !fields(a, 'materialObligationId', 'receiptId', 'transition')
    || !fields(row.transition, 'transferred', 'retained', 'pending')
    || !sameWorkOrderId(intake.workOrderId, b.workOrderId) || !sameWorkOrderId(b.rootWorkOrderId, b.workOrderId)
    || !sameWorkOrderId(intake.snapshotId, b.snapshotId) || intake.snapshotDigest !== b.snapshotDigest
    || !sameWorkOrderId(a.materialObligationId, b.materialObligationId)
    || ![a.receiptId, b.materialLineId, b.operationId].every(id => sameWorkOrderId(id, id))
    || !reference(b.itemRef) || !reference(b.unitRef) || b.unitRef.owner !== 'Main.Erp.UomProfile.v1'
    || !text(b.purpose) || !evidence(b.transitionRef) || !evidence(a.transition)
    || b.transitionRef.ref.owner !== 'MES_WO' || a.transition.ref.owner !== 'MES_WO'
    || !sameWorkOrderId(b.transitionRef.ref.id, a.transition.ref.id) || b.transitionRef.ref.version !== a.transition.ref.version
    || b.transitionRef.digest !== a.transition.digest || !Array.isArray(row.protections) || !row.protections.every(evidence)
    || !Array.isArray(row.pending) || !row.pending.every(p => fields(p, 'actionId', 'nativeKind')
      && sameWorkOrderId(p.actionId, p.actionId) && text(p.nativeKind))) return false
  const unit = b.unitRef
  if (![row.planned, row.transition.transferred, row.transition.retained, row.transition.pending].every(q => quantity(q, unit))) return false
  if (row.knowledge !== 'KNOWN' && row.knowledge !== 'PARTIAL' && row.knowledge !== 'UNKNOWN') return false
  if (row.knowledge === 'KNOWN' ? !quantity(row.net, unit) : row.net !== null) return false
  return [row.consumed, row.lineSide, row.returned, row.reserved].every(q =>
    (q === null && row.knowledge === 'UNKNOWN') || quantity(q, unit))
}
