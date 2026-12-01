import http from '../http'
import { loadExecutionIntentClient, type ExecutionIdentity } from '../mes/executionIntents'
import type { EngineeringEnvelope, EngineeringReference } from './engineeringProducts'
import { releaseUse, type UseMeter } from './releaseUse'

export interface ReservationRef { id: string; version: number; inputDigest: string }
export interface ReservationCommand { intent: ExecutionIdentity; authorization: EngineeringReference; meterOwner: string; measures: UseMeter[] }
export interface ReservationReceipt {
  reference: ReservationRef; executionRequestKey: string; reservedRoot: string; executionDigest: string; authorization: EngineeringReference
  shares: { limit: UseMeter; granted: string; pending: string; covered: string; released: string }[]
}
export interface ReservationView {
  intent: ExecutionIdentity; intentState: string; closed: boolean; receipt: ReservationReceipt | null; authorization: EngineeringReference | null
  authorizationState: string | null; meterOwner: string | null; limits: UseMeter[]; binding: { inputDigest: string; body: string } | null; readActions: string[]
}
interface Decision { inputDigest: string; receipt: ReservationReceipt | null; readActions: string[] }
const root = '/release-reservations/owner-v1'
// 跨 Owner 核对冻结原件和现场读权时，允许已排队的原键完成；失联仍按该键恢复。
const config = { timeout: 480000 }
function data<T>(reply: EngineeringEnvelope<T>) {
  if (reply?.code !== 0 || reply.data == null) throw new Error('无法核实预约原件。')
  return reply.data
}
export const reservationApi = {
  session: releaseUse.session,
  async intent(key: string) {
    const client = await loadExecutionIntentClient()
    return client.response(await client.read(key))
  },
  read: (intent: ExecutionIdentity) => http.get<unknown, EngineeringEnvelope<ReservationView>>(root + '/original', { ...config, params: intent }).then(data),
  check: (c: ReservationCommand) => http.post<unknown, EngineeringEnvelope<Decision>>(root + '/check', c, config).then(data),
  bind: (c: ReservationCommand) => http.post<unknown, EngineeringEnvelope<Decision>>(root + '/bind', c, config).then(data),
  reserve: (body: string) => http.post<unknown, EngineeringEnvelope<Decision>>(root + '/reserve', body,
    { ...config, headers: { 'Content-Type': 'application/json' }, transformRequest: [bytes => bytes] }).then(data),
  close: (intent: ExecutionIdentity, reservation: ReservationRef | null, bindingDigest: string | null) =>
    http.post<unknown, EngineeringEnvelope<ReservationView>>(root + '/close', { intent, reservation, bindingDigest }, config).then(data),
}
