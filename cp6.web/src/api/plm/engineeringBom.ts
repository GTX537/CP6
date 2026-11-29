import http from '../http'
import type { EngineeringEnvelope, EngineeringReference, EngineeringScope } from './engineeringProducts'
import type { DraftApplicability, RevisionDiff, RevisionOption } from './engineeringRevisions'
import type { UomReference } from '../erp/uomProfiles'
export interface ProvidedMaterial { item: EngineeringReference; unit: UomReference; quantity: string; loss: string | null; lossBasis: string; installationEvidence: string }
export interface MaterialScope { rule: EngineeringReference; mapping: EngineeringReference; businessProduct: EngineeringReference; workOrderBaseCode: string; customerCode: string; validFrom: string; validTo: string; options: RevisionOption[] }
export interface BomOccurrence { occurrenceId: string; parentOccurrenceId: string | null; path: string; semanticOrder: number; name: string; itemRef: EngineeringReference | null; quantity: string | null; unitRef: UomReference | null; quantityBasis: string; loss: string | null; lossBasis: string; applicability: DraftApplicability; reason: string; configurationCondition: string; substitutionRequirement: string; routingOccurrenceId: string | null; note: string; legacyRowId?: string | null; provided?: ProvidedMaterial[]; requiredOptions?: RevisionOption[] }
export interface BomBody { name: string; kind: 'EBOM' | 'MBOM'; revisionOrigin: EngineeringReference; productRef: EngineeringReference; siteRef: EngineeringReference | null; routingRef: EngineeringReference | null; occurrences: BomOccurrence[]; materialScope?: MaterialScope }
export interface BomLegacy { mappingRef: EngineeringReference; productRef: EngineeringReference; digest: string; rows: unknown[]; capturedAt: string; suggestedOccurrences: BomOccurrence[] }
export interface BomSnapshot { tenantId: string; reference: EngineeringReference; etag: string; isCurrent: boolean; body: BomBody; action: string; reason: string; parentVersion: string | null; actorId: string; recordedAt: string; legacy: BomLegacy | null; originalJson: string; missing: string[]; materialConfigurationQualified: boolean; state: 'DRAFT'; readiness: 'DRAFT_ONLY' }
export interface BomCommand { operationId: string; bomId: string; action: 'CREATE' | 'REVISE'; expectedVersion: string | null; expectedEtag: string | null; body: BomBody; reason: string; legacyMappingRef?: EngineeringReference | null; legacyDigest?: string | null }
export type BomReceiptKind = 'ENGINEERING_BOM' | 'BOM_MATERIAL_APPROVAL' | 'BOM_MATERIAL_PIN'
export interface BomResult { operationId: string; kind: BomReceiptKind; objectId: string; version: string; digest: string; workOrderId?: string }
export interface BomMaterialDecision { operationId: string; action: 'APPROVE' | 'PIN'; bom: EngineeringReference; expectedEtag: string; reason: string; workOrderId?: string; options?: RevisionOption[]; replaces?: EngineeringReference[] }
export interface MaterialQuantity { item: EngineeringReference; bindingVersion: string; bindingDigest: string; conversionSource: string; from: UomReference; to: UomReference; base: UomReference; dimension: string; fromNumerator: string; fromDenominator: string; toNumerator: string; toDenominator: string; quantity: string; convertedQuantity: string; loss: string | null; convertedLoss: string | null }
export interface MaterialApproval { tenantId: string; bom: EngineeringReference; operationId: string; actorId: string; reason: string; approvedAt: string; occurrences: { occurrenceId: string; required: MaterialQuantity; effectiveMaterials: MaterialQuantity[] }[]; replaces: EngineeringReference[] }
export interface WorkOrderMaterials { tenantId: string; workOrderId: string; workOrderNo: string; operationId: string; fixedAt: string; options: RevisionOption[]; approval: MaterialApproval }
export interface BomOperation { operationId: string; state: 'COMMITTED' | 'CLOSED' | 'UNKNOWN'; result?: BomResult | null }
export interface BomItemChoice { reference: EngineeringReference; code: string; name: string }
export interface BomUsage { bomRef: EngineeringReference; name: string; kind: string; occurrenceId: string; path: string }
const root = '/engineering-bom/owner-v1'
export const bomApi = {
  scope: () => http.get<any, EngineeringEnvelope<EngineeringScope>>(`${root}/scope`),
  list: (revisionId?: string, search = '', page = 1) => http.get<any, EngineeringEnvelope<BomSnapshot[]>>(root, { params: { revisionId, search, page } }),
  items: (kind: string, search = '', page = 1) => http.get<any, EngineeringEnvelope<BomItemChoice[]>>(`${root}/item-choices`, { params: { kind, search, page } }),
  whereUsed: (reference: EngineeringReference, page = 1) => http.post<any, EngineeringEnvelope<BomUsage[]>>(`${root}/where-used`, reference, { params: { page } }),
  read: (id: string, version?: string) => http.get<any, EngineeringEnvelope<BomSnapshot>>(`${root}/${encodeURIComponent(id)}`, { params: { version } }),
  diff: (id: string, before: string, after: string) => http.get<any, EngineeringEnvelope<RevisionDiff>>(`${root}/${encodeURIComponent(id)}/diff`, { params: { before, after } }),
  legacy: (reference: EngineeringReference) => http.post<any, EngineeringEnvelope<BomLegacy>>(`${root}/legacy-preview`, reference),
  save: (command: BomCommand) => http.post<any, EngineeringEnvelope<BomResult>>(`${root}/commands`, command),
  decide: (command: BomMaterialDecision) => http.post<any, EngineeringEnvelope<BomResult>>(`${root}/material-decisions`, command),
  approval: (id: string, version: string) => http.get<any, EngineeringEnvelope<MaterialApproval | null>>(`${root}/${encodeURIComponent(id)}/material-approval`, { params: { version } }),
  pinned: (id: string) => http.get<any, EngineeringEnvelope<WorkOrderMaterials | null>>(`${root}/work-orders/${encodeURIComponent(id)}/materials`),
  operation: (id: string, close: boolean) => close ? http.post<any, EngineeringEnvelope<BomOperation>>(`${root}/operations/${encodeURIComponent(id)}/close`, {}) : http.get<any, EngineeringEnvelope<BomOperation>>(`${root}/operations/${encodeURIComponent(id)}`),
}
