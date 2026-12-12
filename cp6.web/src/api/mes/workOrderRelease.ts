import http from '../http'
import type { EngineeringEnvelope } from '../plm/engineeringProducts'
import { baselineResponse } from '@/auth/baselineRecovery'

export interface ReleaseRoot {
  rootId: string
  snapshotId: string
  snapshotDigest: string
  occurrences: Array<{ occurrenceId: string; qualityContextDigest: string; resourceClaimId: string | null }>
}

export interface ReleaseCommand {
  operationId: string
  roots: ReleaseRoot[]
}

interface Handoff {
  owner: 'EXEC' | 'MAT' | 'SUP'
  state: string
}

export interface ReleaseDecision {
  rootId: string
  snapshotId: string
  snapshotDigest: string
  workOrderNo: string
  lifecycle: string
  executionAdmission: string
  handoffs: Handoff[]
}

export interface ReleaseContext extends ReleaseDecision {
  purpose: string
  releaseOperationId: string | null
  occurrences: Array<{ occurrenceId: string; processCode: string; name: string; requiresResources: boolean }>
}

export interface ReleaseReceipt {
  operationId: string
  roots: ReleaseDecision[]
}

interface ReleaseOriginal {
  operationId: string
  rootId: string
  state: string
  receipt: ReleaseReceipt | null
}

const root = '/mes/work-orders/release'
const config = { timeout: 480000 }

export const workOrderReleaseApi = {
  context: (rootId: string, snapshotId: string) =>
    http.get<unknown, EngineeringEnvelope<ReleaseContext>>(`${root}/${rootId}/snapshots/${snapshotId}`, config).then(baselineResponse),
  release: (body: ReleaseCommand) =>
    http.post<unknown, EngineeringEnvelope<ReleaseReceipt>>(root, body, config).then(baselineResponse),
  original: (rootId: string, operation: string) =>
    http.get<unknown, EngineeringEnvelope<ReleaseOriginal>>(`${root}/${rootId}/original/${operation}`, config).then(baselineResponse),
}
