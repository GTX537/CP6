import http from '../http'
import type { EngineeringEnvelope } from '../plm/engineeringProducts'
import { baselineResponse } from '@/auth/baselineRecovery'
import { digestValue, sameWorkOrderId } from '@/auth/workOrderIntakeRecovery'

interface Ref { owner: string; id: string; version: string }
interface Evidence { ref: Ref; digest: string }
interface Quantity { value: string; unitRef: Ref }
interface Scope {
  scopeId: string
  scopeVersion: string
  ranges: { portionId: string; from: string; to: string }[]
}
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
    executionScope: Scope
  }
  bindingRef: Evidence
  materialRevision: string
  observationRef: Evidence
  asKnownCut: Evidence[]
  missingScopes: Scope[]
  missingItems: string[]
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
function decimal(value: unknown): value is string {
  return text(value) && /^[0-9]{1,13}(\.[0-9]{1,8})?$/.test(value)
}
function quantity(value: unknown, unit: Ref) {
  return fields(value, 'value', 'unitRef') && decimal(value.value)
    && reference(value.unitRef) && unit.owner === value.unitRef.owner && sameWorkOrderId(unit.id, value.unitRef.id)
    && unit.version === value.unitRef.version
}

function scope(value: unknown): value is Scope {
  return fields(value, 'scopeId', 'scopeVersion', 'ranges') && text(value.scopeId) && text(value.scopeVersion)
    && Array.isArray(value.ranges) && value.ranges.length > 0
    && value.ranges.every(r => fields(r, 'portionId', 'from', 'to') && text(r.portionId) && decimal(r.from) && decimal(r.to))
}

function sameEvidence(left: Evidence, right: Evidence) {
  return left.ref.owner === right.ref.owner && sameWorkOrderId(left.ref.id, right.ref.id)
    && left.ref.version === right.ref.version && left.digest === right.digest
}

// 与 MAT 的八项来源向量顺序一致。只核实返回的切点，不在页面生成时间戳或推算缺口。
export const materialCutSources = ['材料绑定', '责任转移', '建单回执', '工单状态', '计划谱系', '用途授权', '材料事实', '库存事实']
function observation(row: Record<string, unknown>, binding: MaterialRow['binding']) {
  if (!fields(row, 'bindingRef', 'materialRevision', 'observationRef', 'asKnownCut', 'missingScopes', 'missingItems')
    || !evidence(row.bindingRef) || row.bindingRef.ref.owner !== 'MAT'
    || !sameWorkOrderId(row.bindingRef.ref.id, binding.materialObligationId)
    || row.bindingRef.ref.version !== binding.transitionRef.ref.version
    || !text(row.materialRevision) || !evidence(row.observationRef) || row.observationRef.ref.owner !== 'MAT'
    || row.observationRef.ref.version !== row.materialRevision || !digestValue(row.observationRef.ref.id)
    || !Array.isArray(row.asKnownCut) || row.asKnownCut.length !== materialCutSources.length
    || !row.asKnownCut.every(evidence) || !Array.isArray(row.missingItems) || !row.missingItems.every(text)
    || !Array.isArray(row.missingScopes) || !row.missingScopes.every(scope)) return false
  const [material, transfer, receipt, work, lineage, authority, facts, stock] = row.asKnownCut
  if (!material || !transfer || !receipt || !work || !lineage || !authority || !facts || !stock
    || !sameEvidence(row.bindingRef, material) || !sameEvidence(binding.transitionRef, transfer)
    || receipt.ref.owner !== 'MES_WO' || !sameWorkOrderId(receipt.ref.id, binding.workOrderId)
    || work.ref.owner !== 'MES_WO' || !sameWorkOrderId(work.ref.id, binding.rootWorkOrderId)
    || lineage.ref.owner !== 'PLANNING' || authority.ref.owner !== 'MES_MAT' || facts.ref.owner !== 'MES_MAT'
    || !sameWorkOrderId(facts.ref.id, binding.materialObligationId) || facts.ref.version !== row.materialRevision
    || stock.ref.owner !== 'WMS-STOCK-01' || stock.ref.id !== stock.digest) return false
  if (row.knowledge === 'KNOWN') return !row.missingItems.length && !row.missingScopes.length
  return row.missingItems.length > 0 && row.missingScopes.length > 0
    && row.missingScopes.every(s => s.scopeId === binding.executionScope.scopeId
      && s.scopeVersion === binding.executionScope.scopeVersion)
}

export function matchesMaterial(intake: unknown, row: unknown): row is MaterialRow {
  if (!fields(intake, 'workOrderId', 'snapshotId', 'snapshotDigest') || !digestValue(intake.snapshotDigest)
    || !fields(row, 'binding', 'application', 'transition', 'knowledge', 'planned', 'net', 'reserved', 'consumed',
      'lineSide', 'returned', 'protections', 'pending')) return false
  const b = row.binding
  const a = row.application
  if (!fields(b, 'workOrderId', 'rootWorkOrderId', 'snapshotId', 'snapshotDigest', 'materialLineId', 'operationId',
    'materialObligationId', 'itemRef', 'unitRef', 'transitionRef', 'purpose', 'executionScope') || !scope(b.executionScope)
    || !fields(a, 'materialObligationId', 'receiptId', 'transition')
    || !fields(row.transition, 'transferred', 'retained', 'pending')
    || !sameWorkOrderId(intake.workOrderId, b.workOrderId) || !sameWorkOrderId(b.rootWorkOrderId, b.workOrderId)
    || !sameWorkOrderId(intake.snapshotId, b.snapshotId) || intake.snapshotDigest !== b.snapshotDigest
    || !sameWorkOrderId(a.materialObligationId, b.materialObligationId)
    || ![a.receiptId, b.materialLineId, b.operationId].every(id => sameWorkOrderId(id, id))
    || !reference(b.itemRef) || !reference(b.unitRef) || b.unitRef.owner !== 'Main.Erp.UomProfile.v1'
    || !text(b.purpose) || !evidence(b.transitionRef) || !evidence(a.transition)
    || b.transitionRef.ref.owner !== 'MES_WO' || a.transition.ref.owner !== 'MES_WO'
    || !sameEvidence(b.transitionRef, a.transition) || !Array.isArray(row.protections) || !row.protections.every(evidence)
    || !Array.isArray(row.pending) || !row.pending.every(p => fields(p, 'actionId', 'nativeKind')
      && sameWorkOrderId(p.actionId, p.actionId) && text(p.nativeKind))) return false
  const unit = b.unitRef
  if (![row.planned, row.transition.transferred, row.transition.retained, row.transition.pending].every(q => quantity(q, unit))) return false
  if (row.knowledge !== 'KNOWN' && row.knowledge !== 'PARTIAL' && row.knowledge !== 'UNKNOWN') return false
  if (!observation(row, b as MaterialRow['binding'])) return false
  if (row.knowledge === 'KNOWN' ? !quantity(row.net, unit) : row.net !== null) return false
  return [row.consumed, row.lineSide, row.returned, row.reserved].every(q =>
    (q === null && row.knowledge === 'UNKNOWN') || quantity(q, unit))
}
