import type { AxiosRequestConfig } from 'axios'
import http from '../http'

export type GrProviderKind = 'ARRIVAL' | 'RECEIPT' | 'GRANT' | 'VOID'
export interface GrProviderEvidence { owner: string; id: string; version: string; digest: string }
export interface GrProviderRange { from: string; to: string }
export interface GrProviderPart {
  arrivalLine: string; poLineId: string; scheduleId: string; portionId: string; range: GrProviderRange
}
export interface GrProviderView {
  id: string; arrivalId: string; poId: string; poRevisionId: string; intentHash: string; scopeVersion: string; scopeTag: string
  commercial: string; physical: string; quality: string
  scope: { partId: string; effective: GrProviderRange[]; excluded: GrProviderRange[] }[]
  amounts: { partId: string; coordinateUnit: { id: string }; effectiveQuantity: string; originalPhysicalQuantity: string | null }[]
}
export interface GrProviderCommand {
  requestKey: string; kind: GrProviderKind; resourceId: string; state: string; original: Record<string, unknown>
}
type RequestBody =
  | { poId: string; evidence: GrProviderEvidence }
  | { arrivalId: string; poRevisionId: string; lines: GrProviderPart[] }
  | { stockAndQualityEvidence: GrProviderEvidence }
  | { correction: GrProviderEvidence }

export interface GrProviderPending {
  stamp: string; key: string; kind: GrProviderKind; body: RequestBody; target?: string; tag?: string
  rollbackConfirmed?: boolean
}

const root = '/pur/gr/v1'
const options: AxiosRequestConfig & { handleErrorLocally: boolean } = { handleErrorLocally: true }
const kinds = new Set<GrProviderKind>(['ARRIVAL', 'RECEIPT', 'GRANT', 'VOID'])
const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
export function canonicalGrId(value: unknown): string {
  if (typeof value !== 'string' || !uuidPattern.test(value)) return ''
  const id = value.toLowerCase()
  return id === '00000000-0000-0000-0000-000000000000' ? '' : id
}

function record(value: unknown): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && !Array.isArray(value)
}

function ownId(value: Record<string, unknown>, field: string): string {
  return Object.hasOwn(value, field) ? canonicalGrId(value[field]) : ''
}

export function matchGrProviderCommand(value: unknown, pending: GrProviderPending): value is GrProviderCommand {
  if (!record(value) || !Object.hasOwn(value, 'state') || value.state !== 'COMMITTED' ||
      !Object.hasOwn(value, 'kind') || !Object.hasOwn(pending, 'kind') || !kinds.has(pending.kind) || value.kind !== pending.kind ||
      !Object.hasOwn(value, 'original') || !record(value.original)) return false
  const key = ownId(value, 'requestKey')
  const resource = ownId(value, 'resourceId')
  if (!key || !Object.hasOwn(pending, 'key') || key !== canonicalGrId(pending.key) ||
      !resource || resource !== ownId(value.original, 'id')) return false
  const expected = pending.body
  if (!Object.hasOwn(pending, 'body') || !record(expected)) return false
  if (pending.kind === 'ARRIVAL') {
    const po = ownId(expected, 'poId')
    return !!po && po === ownId(value.original, 'poId')
  }
  if (pending.kind === 'RECEIPT') {
    const arrival = ownId(expected, 'arrivalId')
    const revision = ownId(expected, 'poRevisionId')
    return !!arrival && !!revision && arrival === ownId(value.original, 'arrivalId') &&
      revision === ownId(value.original, 'poRevisionId')
  }
  return Object.hasOwn(pending, 'target') && canonicalGrId(pending.target) === resource
}

export const grProviderApi = {
  scope() {
    return http.get<unknown, { tenantId: string; actorId: string }>(root + '/scope', options)
  },
  command(key: string) {
    return http.get<unknown, GrProviderCommand>(root + '/commands/' + key, options)
  },
  receipt(id: string) {
    return http.get<unknown, GrProviderView>(root + '/receipts/' + id, options)
  },
  arrival(id: string) {
    return http.get<unknown, { id: string; supplier: string; site: string; lines: { id: string; item: string; quantity: string }[] }>(
      root + '/arrivals/' + id, options)
  },
  submit(pending: GrProviderPending) {
    const { kind, body, key, target, tag } = pending
    const endpoints: Record<GrProviderKind, string> = {
      ARRIVAL: '/arrivals', RECEIPT: '/receipts', GRANT: '/receipts/' + target + '/grant', VOID: '/receipts/' + target + '/void',
    }
    const headers: Record<string, string> = { 'Idempotency-Key': key }
    if (tag) headers['If-Match'] = tag
    return http.post<unknown, GrProviderCommand>(root + endpoints[kind], body, { ...options, headers })
  },
}
