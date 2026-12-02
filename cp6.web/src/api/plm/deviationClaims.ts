import http from '../http'
import type { ExecutionIdentity } from '../mes/executionIntents'
import type { EngineeringEnvelope } from './engineeringProducts'
import type { DevMeter } from './engineeringDeviation'
import type { UseMeter } from './releaseUse'
import type { ReservationRef } from './releaseReservations'

interface Policy { scopeId: string; policyNumber: number; decisionDigest: string }
export interface ClaimCommand { intent: ExecutionIdentity; reservation: ReservationRef; limits: Policy[] }
export interface ClaimLimit {
  policy: Policy; position: string; meter: DevMeter; reservationLimit: UseMeter
  maximumExposure: string; total: string; used: string; held: string
}
export interface ClaimPreview { command: ClaimCommand; limits: ClaimLimit[]; readActions: string[] }
export interface ClaimOriginal {
  receipt: { state: 'HELD' | 'REJECTED'; reason: string | null; executionRequestKey: string; executionDigest: string
    reservedRoot: string; reservation: ReservationRef; scopeFrom: string; scopeTo: string; limits: ClaimLimit[]
    seals: { claimId: string; policy: Policy; inputDigest: string }[] }
  inputDigest: string; readActions: string[]
}
const path = '/deviation-claims/owner-v1'
const config = { timeout: 480000 }
function unpack<T>(value: EngineeringEnvelope<T>) {
  if (value?.code !== 0 || value.data == null) throw new Error('偏离占额原件待核实。')
  return value.data
}
export const deviationClaims = {
  async read(key: string) {
    type Observation = { state: string; provesNoEffect: boolean }
    const reply = await http.get<unknown, EngineeringEnvelope<ClaimOriginal> | Observation>(path + '/original',
      { ...config, params: { executionRequestKey: key }, validateStatus: status => status === 200 || status === 404 })
    if ('state' in reply) {
      if (reply.state === 'NOT_OBSERVED' && reply.provesNoEffect === false) return null
      throw new Error('无法核实原决定的观测结果。')
    }
    return unpack(reply)
  },
  preview: (intent: ExecutionIdentity) => http.post<unknown, EngineeringEnvelope<ClaimPreview>>(path + '/preview', intent, config).then(unpack<ClaimPreview>),
  claim: (bytes: string) => http.post<unknown, EngineeringEnvelope<ClaimOriginal>>(path + '/claim', bytes,
    { ...config, headers: { 'Content-Type': 'application/json' }, transformRequest: [value => value] }).then(unpack<ClaimOriginal>),
}
