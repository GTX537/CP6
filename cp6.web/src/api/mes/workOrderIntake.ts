import http from '../http'
import type { ExecutionIdentity } from './executionIntents'
import type { ClaimOriginal } from '../plm/deviationClaims'
import type { ReservationRef } from '../plm/releaseReservations'
import type { EngineeringEnvelope } from '../plm/engineeringProducts'
import { baselineResponse } from '@/auth/baselineRecovery'

export interface WorkOrderIntakeCommand {
  intent: ExecutionIdentity
  reservation: ReservationRef
  authorityVersion: string
  departmentId: string | null
  deviationSeals?: ClaimOriginal['receipt']['seals']
}

export interface WorkOrderIntakeReceipt {
  intent: ExecutionIdentity
  workOrderId: string
  workOrderNo: string
  snapshotId: string
  snapshotDigest: string
}

export interface WorkOrderIntakeResult {
  intent: ExecutionIdentity
  state: 'PENDING' | 'CLOSED' | 'COMMITTED' | 'UNKNOWN'
  receipt: WorkOrderIntakeReceipt | null
}

const root = '/mes/work-orders/execution-intents/intake'
const config = { timeout: 480000 }
export const workOrderIntakeApi = {
  create: (body: WorkOrderIntakeCommand) =>
    http.post<unknown, EngineeringEnvelope<WorkOrderIntakeReceipt>>(root, body, config).then(baselineResponse),
  recover: (intent: ExecutionIdentity) =>
    http.post<unknown, EngineeringEnvelope<WorkOrderIntakeResult>>(`${root}/original`, intent, config).then(baselineResponse),
}
