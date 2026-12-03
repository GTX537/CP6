import http from '../http'
import type { EngineeringEnvelope } from './engineeringProducts'

export interface DevScope { sourceId: string; sourceVersion: string; sourceDigest: string; position: string; baselineVersion: string; site: string; configuration: string; objectScope: string; purpose: string }
export interface DevMeter { profile: string; event: string; unit: string; precision: number; deduplicationScope: string; mode: string; observationOwnerId: string }
export interface DevProposal {
  application: string; kind: string; scope: DevScope; difference: string; nonconformance: string | null
  occurredAt: string | null; discoveredAt: string | null; from: string | null; until: string | null
  meter: DevMeter | null; total: string | null; conditions: string; requiresCustomer: boolean
  claimBasis?: { profile: string; occurrenceId: string; boundary: string } | null
}
export interface DevPolicy {
  number: number; applicant: string; submittedAt: string; proposal: DevProposal
  assessments: { discipline: string; actorId: string; opinion: { verdict: string; evidence: string; evidenceVersion: string } }[]
}
interface Decision { policy: DevPolicy; decider: string; decidedAt: string; reason: string; effectiveFrom: string | null }
export interface DevState {
  scopeId: string; version: number; pending: DevPolicy | null; accepted: Decision | null; rejected: Decision | null
  exposure: { meter: DevMeter; opening: { used: string; held: string; evidence: string; evidenceVersion: string }; actorId: string } | null
  balance: string | null; stopped: boolean; lastEvent: string; recordedAt: string; lastActor: string; lastReason: string
}
export interface DevSession { environmentId: string; tenantId: string; actorId: string; authorityVersion: string; fieldsWritable: boolean }
export interface DevReceipt { operationId: string; scopeId: string; version: number; event: string }
export interface DevOperation { state: 'COMMITTED' | 'CLOSED' | 'UNKNOWN'; result?: DevReceipt }
const base = '/engineering-deviations/owner-v1'
function unpack<T>(r: EngineeringEnvelope<T>) {
  if (r?.code !== 0 || r.data == null) throw new Error('未能确认偏离原结果。')
  return r.data
}
function get<T>(path: string) { return http.get<unknown, EngineeringEnvelope<T>>(base + path).then(unpack<T>) }
function post<T>(path: string, body?: unknown) { return http.post<unknown, EngineeringEnvelope<T>>(base + path, body).then(unpack<T>) }
export const deviation = {
  session: () => get<DevSession>('/scope'),
  list: (page: number) => get<string[]>('?page=' + page),
  read: (id: string, version?: number) => get<DevState>('/' + encodeURIComponent(id) + (version ? '?version=' + version : '')),
  command: (body: unknown) => post<DevReceipt>('/commands', body),
  operation: (id: string, close?: { scopeId: string; sourceId: string; action: string }) => close ? post<DevOperation>('/operations/' + encodeURIComponent(id) + '/close', close) : get<DevOperation>('/operations/' + encodeURIComponent(id)),
  assess: (id: string, scope: DevScope) => post<{ devScopeMatches: boolean; executionAuthorized: false; effectivePolicyNumber: number | null; effectiveBalance: string | null }>('/' + encodeURIComponent(id) + '/applicability', scope)
}
