import http from '../http'
import type { EngineeringEnvelope, EngineeringReference } from '../plm/engineeringProducts'
import type { QualityInspectionDto } from '@/types/mes/mes'

export type PolicyKind = 'PLAN' | 'GROUND' | 'POLICY'
export type PolicyMode = 'REQUIRED' | 'NONE' | 'EXEMPT'
export interface PolicyRef { id: string; version: number; revision: number; digest: string }
export interface PolicyContext { environmentId: string; tenantId: string; actorId: string; evidenceMode: string; catalog: number }
export interface PolicyScope {
  product: EngineeringReference; site: EngineeringReference; stage: string; sourceKind: string; purpose: string
  populationUnit: EngineeringReference; minimum: string; maximum: string | null; from: string; until: string
  supplier: EngineeringReference | null; supplierNotApplicable: EngineeringReference | null
}
export interface Binding { scope: PolicyScope; specification: EngineeringReference; specificationControl: EngineeringReference;
  baseline: EngineeringReference | null; technicalNa: EngineeringReference | null; technicalNaControl: EngineeringReference | null;
  dispatchId: string | null; useAuthorization: EngineeringReference | null }
export interface PolicyCharacteristic { requirementId: string; kind: string; selection: string; standardDocument: EngineeringReference }
export interface GroundDecision { requirementId: string; disposition: string; basis: EngineeringReference; waiverAuthority: EngineeringReference | null }
export interface PolicyInput { name: string; mode: PolicyMode; bindings: Binding[]; professionalTerms: EngineeringReference | null;
  characteristics: PolicyCharacteristic[] | null; decisions: GroundDecision[] | null; plan: PolicyRef | null; ground: PolicyRef | null }
export interface SourceOption { schema: string; reference: EngineeringReference; control: EngineeringReference | null; original: { authorizedScope: PolicyScope;
  characteristics: PolicyCharacteristic[] | null; decisions: GroundDecision[] | null; purpose: string } }
export interface Expected { draft: number; control: number; catalog: number }
export interface PolicyView { reference: PolicyRef; expected: Expected; original: { kind: PolicyKind; state: string; input: PolicyInput;
  packet: { id: string; inputDigest: string } | null; approval: { actor: string } | null } }
export interface PolicyCommand { operationId: string; objectId: string; version: number; kind: PolicyKind; action: string;
  expected: Expected; previous: PolicyRef | null; reviewPacketId: string | null; input: PolicyInput | null; reason: string }
export interface PolicyReceipt { operationId: string; action: string; reference: PolicyRef; state: string; catalog: number }
export interface Resolution { mode: string; reason: string | null; catalog: number; policy: PolicyRef | null;
  sampling: { requirementId: string; kind: string; requiredCount: number | null }[] | null }
export interface TaskRange { from: string; to: string }
export interface TaskContext { mapping: { partKey: string; revision: number; stage: string; domain: EngineeringReference;
  source: { producer: string; sourceKind: string; documentId: string; lineId: string; executionKey: string; sourceVersion: string } };
  populationQuantity: string; populationRanges: TaskRange[];
  localRanges: TaskRange[]; canonicalRanges: TaskRange[]; directoryRevision: number; directoryDigest: string; familyId: string | null }
export interface Preview { workOrderId: string; sourceRevision: number; resolution: Resolution; taskContext?: TaskContext; contextStamp?: string }
export interface InspectionCommand { operationId: string; inspectionNo: string | null; expectedSource: number; expectedCatalog: number; policy: PolicyRef; inspection: QualityInspectionDto; expectedTaskContext?: string }
export interface InspectionReceipt { operationId: string; inspectionNo: string; workOrderId: string; sourceRevision: number; resolution: Resolution; submittedContext?: string; taskContext?: TaskContext }
const root = '/mes/inspections/policy'
const read = <T>(path: string, params?: object) => http.get<unknown, EngineeringEnvelope<T>>(root + path, { params })
const write = <T>(path: string, body: unknown) => http.post<unknown, EngineeringEnvelope<T>>(root + path, body)
export const policyApi = {
  context: () => read<PolicyContext>('/context'),
  options: (specification: EngineeringReference) => read<SourceOption[]>('/options', specification),
  catalog: (specification: string, page = 1) => read<PolicyView[]>('/catalog', { specification, page }),
  read: (id: string, version: number) => read<PolicyView>(`/versions/${id}/${version}`),
  validate: (id: string, version: number) => read<{reference:PolicyRef; complete:boolean; reason:string|null}>(`/versions/${id}/${version}/validation`),
  save: (command: PolicyCommand) => write<PolicyReceipt>('/commands', command),
  operation: (c: PolicyCommand) => read<PolicyReceipt>(`/versions/${c.objectId}/${c.version}/operations/${c.operationId}`),
  preview: (workOrder: string) => read<Preview>('/preview', { workOrder }),
  entry: (c: InspectionCommand) => {
    const { expectedTaskContext, ...entry } = c
    return expectedTaskContext
      ? write<InspectionReceipt>('/mapped-entries', { entry, expectedTaskContext })
      : write<InspectionReceipt>('/entries', entry)
  },
  entryOperation: (c: InspectionCommand) => read<InspectionReceipt>(`/entries/operations/${c.operationId}`, { workOrder: c.inspection.workOrderNo }),
}
