import http from '../http'
export interface SchedRef { owner: string; id: string; version: string; digest: string }
export interface WoExpected { revision: string; controlEpoch: string; evidenceVersion: string; bindingRegistryRevision: string; snapshotId: string }
export interface SchedInterval { start: string; end: string }
export interface RootSchedule { interval: SchedInterval | null; priority: string; reason: string }
export interface SchedOperation { operationId: string; occurrenceRef: SchedRef; routeSortOrder: number; processLabel: string; scheduleRevision: string; interval: SchedInterval | null; assignmentRef: SchedRef | null; resourceRef: SchedRef | null; goodQty: { value: string } | null; defectQty: { value: string } | null }
export interface SchedContext { tenantId: string; actorId: string; environmentId: string; roots: { rootId: string; workOrderNo: string; siteRef: SchedRef; zoneId: string }[] }
export interface SchedCapture { captureId: string; asOf: string; expiresAt: string; dataKind: string; completeForRoot: boolean; root: { rootId: string; workOrderNo: string; zoneId: string; expected: WoExpected; schedule: RootSchedule; operations: SchedOperation[] } }
export interface SchedChange { captureId: string; operationId: string; expectedScheduleRevision: string; woExpected: WoExpected; kind: 'TIME_ONLY' | 'RESOURCE_CHANGE'; proposedStart: string; proposedEnd: string; proposedPriority: string | null; resourceChoiceRef: SchedRef | null; reason: string }
export interface SchedPlan { planId: string; revision: string; digest: string; eligible: boolean; input: SchedChange; capture: SchedCapture; rootApplyGroup: { groupId: string; rootWoId: string; oldRootSchedule: RootSchedule; newRootSchedule: RootSchedule; changedOperations: { operationId: string; newInterval: SchedInterval }[]; unchangedOperationRefs: SchedRef[] }; gates: { code: string; operationId: string; state: string }[] }
export interface SchedApply { commandId: string; planId: string; expectedPlanRevision: string; expectedPlanDigest: string; reason: string }
export interface SchedReply { commandId: string; outcome: string; workId: string; replayed: boolean; result: { applicationRef: SchedRef; oldWoExpected: WoExpected; newWoExpected: WoExpected; ownTransitionRef: SchedRef; operationResults: { operationId: string; oldScheduleRevision: string; newScheduleRevision: string; acceptedInterval: SchedInterval }[] } }
export interface SchedWork { workId: string; planId: string; state: string; originalCommandId: string | null; payloadDigest: string | null; rootApplyGroup: SchedPlan['rootApplyGroup']; result: SchedReply['result'] | null; canInferNoEffect: false; asOf: string }
export interface WorkOrderResource extends SchedRef { kind: string }
export interface WorkOrderScheduleOperation {
  occurrenceId: string
  processCode: string
  name: string
  routeSortOrder: number
  dependsOn: string[]
  resources: WorkOrderResource[]
  executionState: string
  plannedInterval: SchedInterval | null
  actualInterval: SchedInterval | null
  actualStart: string | null
  actualEnd: string | null
  executionRevision: string | null
  executionGeneration: string | null
  executionOperationId: string | null
  resourceChanged: boolean
  resourceCutDigest: string | null
  resourceWindows: { resource: WorkOrderResource; active: { start: string; end: string | null }[] | null }[] | null
  plannedStartLocal: string | null
  plannedEndLocal: string | null
  actualStartLocal: string | null
  actualEndLocal: string | null
  plannedReason: string | null
  actualReason: string | null
  goodQty: string | null
  defectQty: string | null
}
export interface ScheduleWorkOrder {
  rootId: string
  workOrderNo: string
  snapshotRef: SchedRef
  siteRef: SchedRef
  deliveryDate: string | null
  rootInterval: SchedInterval | null
  rootStartLocal: string | null
  rootEndLocal: string | null
  priority: string
  quantity: string
  unit: string
  operations: WorkOrderScheduleOperation[]
}
export interface WorkOrderCapture {
  captureId: string
  asOf: string
  digest: string
  siteRef: SchedRef
  roots: ScheduleWorkOrder[]
  expiresAt: string
}
export interface WorkOrderIntent {
  commandId: string
  captureId: string
  reason: string
  window: SchedInterval | null
  estimateMinutes: number | null
  roots: { rootId: string; snapshotRef: SchedRef; priority: string; changes: { occurrenceId: string; interval: SchedInterval }[] }[]
}
export interface WorkOrderCandidate {
  commandId: string
  input: WorkOrderIntent
  capture: WorkOrderCapture
  groups: { rootId: string; snapshotRef: SchedRef; priority: string; gates: string[]; envelope: SchedInterval | null
    items: { occurrenceId: string; rank: number; proposedInterval: SchedInterval | null; basis: string; reasons: string[] }[] }[]
  queues: { resource: WorkOrderResource; positions: { occurrenceKey: string; ordinal: number; state: string }[]; completeForWrite: false }[]
  algorithm: string
  frozenAt: string
  eligible: false
  canStart: false
  manifestDigest: string
}
const root = '/mes/scheduling'
export const schedulingApi = {
  workOrderCapture: (ids: string[]) => http.get<WorkOrderCapture>(`${root}/work-order-captures`,
    { params: new URLSearchParams(ids.map(id => ['rootIds', id])), timeout: 60000 }).then(r => r.data),
  freezeCandidate: (body: WorkOrderIntent) => http.post<WorkOrderCandidate>(`${root}/work-order-candidates`, body, { timeout: 60000 }).then(r => r.data),
  workOrderCandidate: (key: string) => http.get<WorkOrderCandidate>(`${root}/work-order-candidates/${key}`, { timeout: 60000 }).then(r => r.data),
  context: () => http.get<SchedContext>(`${root}/context`).then(r => r.data),
  capture: (id: string) => http.get<SchedCapture>(`${root}/roots/${id}/capture`).then(r => r.data),
  prepare: (body: SchedChange) => http.post<SchedPlan>(`${root}/change-plans`, body).then(r => r.data),
  plan: (id: string) => http.get<SchedPlan>(`${root}/change-plans/${id}`).then(r => r.data),
  work: (id: string) => http.get<SchedWork>(`${root}/works/${id}`).then(r => r.data),
  reconcile: (id: string) => http.post<SchedWork>(`${root}/works/${id}/reconcile`).then(r => r.data),
  apply: (body: SchedApply) => http.post<SchedReply>(`${root}/change-plans/${body.planId}/apply`, body).then(r => r.data),
  command: (id: string) => http.get<{ status: string; canInferNoEffect: false; reply?: SchedReply }>(`${root}/commands/${id}`).then(r => r.data)
}
