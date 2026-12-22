import http from '@/api/http'
import { identityStamp } from '@/auth/identity'

export type Mode = 'REAL' | 'SIMULATION'
export type Action = 'ACK' | 'CLOSE'
interface Policy {
  policyId: string
  revision: string
  severity: string
  low?: string
  high?: string
  unit: string
  clearCount: number
  freshnessSeconds: number
}
interface Reading {
  readingId: string
  stream: string
  mode: Mode
  sensor: string
  readAt: string
  receivedAt: string
  unit: string
  value: string | null
  quality: string
  session: string
  sequence: string
  eventId: string
  calibration?: string
  qualification: string
  bindingRevision: string
  evidence: string
  policy: Policy
  late: boolean
  violation: boolean
}
export interface Alarm {
  alarmId: string
  stream: string
  mode: Mode
  triggerReading: string
  clearReading?: string
  policy: Policy
  tag: string
  signal: 'ACTIVE' | 'CLEARED'
  workflow: 'NEW' | 'ACKNOWLEDGED' | 'CLOSED'
  ackAt?: string
  ackBy?: string
  startedAt: string
}
export interface Sensor {
  stream: string
  sensor: string
  site: string
  warehouse: string
  location: string
  kind: string
  unit: string
  origin: string
  mode: Mode
  enabled: boolean
  count: number
  policy: Policy
  current?: Reading
  quality: string
  knowledge: string
  alarms: Alarm[]
  canAck: boolean
  canClose: boolean
  canRecover: boolean
}
export interface HistoryPage { stream: string; mode: Mode; items: Reading[]; total: number; cut?: string }
export interface Attempt {
  stream: string
  alarmId: string
  action: Action
  mode: Mode
  operationId: string
  tag: string
  reason: string
  policyId: string
  policyRevision: string
  triggerReading: string
  signal: string
}
type Entry = { stamp: string; status: 'UNKNOWN' | 'RETRY'; input: Attempt }
const storage = 'cp6.telemetry.v1'
const uuid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i
function id(value: unknown) {
  return typeof value === 'string' && uuid.test(value) && value !== '00000000-0000-0000-0000-000000000000'
    ? value.toLowerCase() : ''
}
export const sameId = (a: unknown, b: unknown) => !!id(a) && id(a) === id(b)
const identifiers = ['stream', 'alarmId', 'operationId', 'triggerReading'] as const
const fields = ['action', 'mode', 'tag', 'reason', 'policyId', 'policyRevision', 'signal'] as const
function hasText(x: object, field: string) {
  if (!Object.hasOwn(x, field)) return false
  const value = (x as Record<string, unknown>)[field]
  return typeof value === 'string' && value.trim().length > 0
}
export function validAttempt(x: Attempt) {
  if (!x || !identifiers.every(k => hasText(x, k) && !!id(x[k])) || !fields.every(k => hasText(x, k))) return false
  const rev = x.tag.match(/:([1-9]\d*)"$/)?.[1]
  return !!rev && x.tag === `"IOT1:${id(x.stream)}:${id(x.alarmId)}:${rev}"`
    && ['REAL', 'SIMULATION'].includes(x.mode) && ['ACK', 'CLOSE'].includes(x.action)
    && (x.signal === 'CLEARED' || x.action === 'ACK' && x.signal === 'ACTIVE')
    && /^[1-9]\d*$/.test(x.policyRevision) && x.reason.trim() === x.reason && x.reason.length <= 500
}
export function matchesReceipt(input: Attempt, value: unknown): boolean {
  if (!validAttempt(input) || !value || typeof value !== 'object') return false
  const r = value as Attempt & { workflow: string; state: string; actor: string; recordedAt: string; resultTag: string }
  if (!validAttempt(r) || !['state', 'workflow', 'actor', 'recordedAt', 'resultTag'].every(k => hasText(r, k))) return false
  const next = input.tag.replace(/:([1-9]\d*)"$/, (_, rev) => `:${BigInt(rev) + 1n}"`)
  return identifiers.every(k => sameId(input[k], r[k])) && fields.every(k => input[k] === r[k])
    && r.state === 'COMMITTED' && !!id(r.actor) && Number.isFinite(Date.parse(r.recordedAt)) && r.resultTag === next
    && r.workflow === (input.action === 'ACK' ? 'ACKNOWLEDGED' : 'CLOSED')
}

// 仅确认回滚的草稿可替换。身份切换、清空、改稿和原结果消费共用此入口。
export const attempts = {
  read(): Entry | undefined {
    const raw = sessionStorage.getItem(storage)
    if (!raw) return
    const entry = JSON.parse(raw) as Entry
    if (entry.stamp !== identityStamp()) { sessionStorage.removeItem(storage); return }
    if (!validAttempt(entry.input) || !['RETRY', 'UNKNOWN'].includes(entry.status)) throw new Error('TELEMETRY_STORAGE')
    return entry
  },
  replace(input?: Attempt, status: Entry['status'] = 'UNKNOWN', resolved?: string) {
    const old = this.read()
    if (old?.status === 'UNKNOWN' && !sameId(old.input.operationId, resolved)) throw new Error('TELEMETRY_UNKNOWN')
    if (!input) { sessionStorage.removeItem(storage); return }
    if (!validAttempt(input)) throw new Error('TELEMETRY_SHAPE')
    sessionStorage.setItem(storage, JSON.stringify({ input, status, stamp: identityStamp() }))
  },
}

const root = '/wms/specials/v1/automation/sensors'
const config = { handleErrorLocally: true, headers: { Accept: 'application/json' } }
type Envelope<T> = { code: number; data: T }
function data<T>(response: Envelope<T>) {
  if (response?.code !== 0 || !Object.hasOwn(response, 'data')) throw new Error('TELEMETRY_RESPONSE')
  return response.data
}
export const telemetry = {
  list: async (mode: Mode) => data(await http.get<unknown, Envelope<Sensor[]>>(root, { ...config, params: { mode } })),
  history: async (stream: string, cut?: string, offset = 0) =>
    data(await http.get<unknown, Envelope<HistoryPage>>(`${root}/${id(stream)}/readings`,
      { ...config, params: { cut, offset, limit: 200 } })),
  result: async (a: Attempt) => data(await http.get<unknown, Envelope<unknown>>(
    `${root}/${id(a.stream)}/operations/${id(a.operationId)}`, config)),
  decide: async (a: Attempt) => data(await http.post<unknown, Envelope<unknown>>(
    `${root}/${id(a.stream)}/alarms/${id(a.alarmId)}/${a.action.toLowerCase()}`,
    { operationId: a.operationId, reason: a.reason }, { ...config, headers: { ...config.headers, 'If-Match': a.tag } })),
}
