import http from '../http'
import type { EngineeringEnvelope, EngineeringReference } from './engineeringProducts'

export interface UseMeter { occurrenceId: string; profile: string; unit: string; boundary: string; objectScope: string; maximum: string }
export interface UseScope {
  dispatchId: string; dispatchDigest: string; baseline: EngineeringReference; manifestDigest: string; site: EngineeringReference
  purpose: string; activity: string; objective: string; destination: string; stopCondition: string
  meter: UseMeter; from: string; until: string; additionalMeters?: UseMeter[]
}
export interface UsePolicy { required: string[]; observations: { limit: UseMeter; method: string; record: string }[]; applicability: { condition: string; required: boolean; basis: string }[] }
export interface UseSession {
  environmentId: string; tenantId: string; actorId: string; evidenceMode: string; fieldsWritable: boolean; requiredConditions: Record<string,string[]>
}
export interface UseSnapshot {
  dispatchId: string; version: number; state: string; applicant: string; engineeringRequester: string; scope: UseScope
  configuration: EngineeringReference; reviewDigest: string; policy: UsePolicy | null; policyOperation: string | null
  policyActor: string | null; authorizationId: string | null; signer: string | null
  technical: { product: EngineeringReference; category: string; outputRelations: EngineeringReference | null; outputBindingDigest: string | null }
  basis: { condition: string; owner: string; id: string; version: string; evidence: string }[]
  operationId: string; actor: string; recordedAt: string; reason: string
}
export interface UseReceipt { operationId: string; dispatchId: string; version: number; state: string; authorizationId: string | null }
export interface UsePending { operationId: string; dispatchId: string; action: string }
interface Operation { state: 'COMMITTED' | 'UNKNOWN' | 'CLOSED'; result: UseReceipt | null; readActions: string[] }
const root = '/release-use/owner-v1'
function decode<T>(v: EngineeringEnvelope<T>) {
  if (v?.code !== 0 || v.data == null) throw new Error('无法核实用途许可原结果。')
  return v.data
}
// 完整核对冻结原件、评审和工艺来源需要独立的请求时限。超时后仍按原键查询。
const originalRead = { timeout: 120000 }
const get = <T>(p: string) => http.get<unknown, EngineeringEnvelope<T>>(root + p, originalRead).then(decode<T>)
const post = <T>(p: string, value: unknown) => http.post<unknown, EngineeringEnvelope<T>>(root + p, value, originalRead).then(decode<T>)
export const releaseUse = {
  session: () => get<UseSession>('/scope'),
  read: (id: string, version?: number) => get<{ snapshot: UseSnapshot | null; readActions: string[]; authorization: EngineeringReference | null }>(
    '/' + encodeURIComponent(id) + (version === undefined ? '' : '?version=' + version)),
  command: (value: unknown) => post<UseReceipt>('/commands', value),
  operation: (key: string) => get<Operation>('/operations/' + encodeURIComponent(key)),
  close: (p: UsePending) => post<Operation>('/operations/' + encodeURIComponent(p.operationId) + '/close', { dispatchId: p.dispatchId, action: p.action }),
  check: (s: UseSnapshot, scope: UseScope) => post<{ allowed: boolean; reason: string; version: number; readActions: string[] }>(
    '/' + encodeURIComponent(s.dispatchId) + '/check', { authorizationId: s.authorizationId, version: s.version, scope })
}
