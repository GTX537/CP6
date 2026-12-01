import type { EngineeringEnvelope, EngineeringReference } from '../plm/engineeringProducts'
import type { BaselineScope } from '../plm/engineeringBaselines'

export interface ExecutionRequest {
  executionRequestKey: string
  expectedScope: BaselineScope
  dispatchId: string
  dispatchDigest: string
  baseline: EngineeringReference
  technicalManifestDigest: string
  site: EngineeringReference
  purpose: string
  scopeFrom: string
  scopeTo: string
  unit: string
}
export interface ExecutionIdentity { executionRequestKey: string; reservedRoot: string; requestDigest: string }
export interface ExecutionView {
  state: 'PENDING' | 'CLOSED' | 'CREATED' | 'NOT_OBSERVED' | 'CREATION_OUTCOME_UNKNOWN'
  original: { identity: ExecutionIdentity; actorId: string; registeredAt: string; request: ExecutionRequest } | null
  closedAt: string | null
  creationReceipt: { workOrderNo: string; workOrderId: string } | null
  readActions: string[]
}
const root = '/mes/work-orders/execution-intents'
export async function loadExecutionIntentClient() {
  const [{ default: http }, { baselineApi }, { baselineResponse, baselineStorageKey }] = await Promise.all([
    import('../http'), import('../plm/engineeringBaselines'), import('@/auth/baselineRecovery'),
  ])
  return {
    releases: baselineApi.releases, response: baselineResponse, storageKey: baselineStorageKey,
    scope: () => http.get<any, EngineeringEnvelope<BaselineScope>>(`${root}/scope`),
    read: (executionRequestKey: string) => http.get<any, EngineeringEnvelope<ExecutionView>>(root, { params: { executionRequestKey } }),
    check: (body: ExecutionRequest) => http.post<any, EngineeringEnvelope<{ executionRequestKey: string; requestDigest: string }>>(`${root}/check`, body),
    register: (body: ExecutionRequest) => http.post<any, EngineeringEnvelope<ExecutionView>>(root, body),
    close: (identity: ExecutionIdentity) => http.post<any, EngineeringEnvelope<ExecutionView>>(`${root}/close`, identity),
  }
}
