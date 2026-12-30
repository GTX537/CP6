import http from '../http'
import { canonicalGrId, type GrProviderView } from './goodsReceiptProvider'

export interface AcceptanceLine {
  partId: string; effective: string; unit: string; taskId: string | null; decisionId: string | null
  professional: string; stock: string; accepted: string | null; rejected: string | null; hold: string | null; pending: string | null
  conversionError?: 'UNIT_NOT_EXACT' | null
}
export interface AcceptanceView {
  receiptId: string; requiredScope: string; projectedScope: string | null; scopeTag: string; tag: string; heads: string
  applicationId: string | null; targetApplicationId: string | null
  professional: string; commercial: string; stock: string; po: string
  accepted: string | null; poAccepted: string | null; available: string | null; lines: AcceptanceLine[]
}
export interface AcceptanceIntent {
  stamp: string; requestKey: string; receiptId: string; tag: string; body: { heads: string }
  applicationId: string; state: 'UNKNOWN' | 'ROLLED_BACK'
  // 仅用于本地恢复。旧版存档没有该字段，载入时一律按已经发送处理。
  sent?: true
}
export interface AcceptanceResult {
  requestKey: string; receiptId: string; tag: string; heads: string; applicationId: string; state: 'COMMITTED'
}
export interface AcceptanceRegistration {
  requestKey: string; receiptId: string; tag: string; heads: string
  registration: 'REGISTERED' | 'NOT_REGISTERED'; result: AcceptanceResult | null
}

const digest = /^[a-f0-9]{64}$/
const version = /^[1-9]\d*$/
const eight = /^(0|[1-9]\d*)\.\d{8}$/
const six = /^(0|[1-9]\d*)\.\d{6}$/
const object = (v: unknown): v is Record<string, unknown> => !!v && typeof v === 'object' && !Array.isArray(v)
function text(o: unknown, field: string): string {
  return object(o) && Object.hasOwn(o, field) && typeof o[field] === 'string' ? o[field] : ''
}
const uuid = (o: unknown, field: string) => canonicalGrId(text(o, field))
function boundTag(value: string, id: string, v?: string) {
  const parts = /^"GRA1:([a-f0-9-]{36}):([1-9]\d*):([a-f0-9]{64})"$/.exec(value)
  return !!parts && !!id && canonicalGrId(parts[1]) === id && (!v || parts[2] === v)
}
export function validIntent(value: unknown): value is AcceptanceIntent {
  return object(value) && !!text(value, 'stamp') && !!uuid(value, 'requestKey') && !!uuid(value, 'applicationId') &&
    (!Object.hasOwn(value, 'sent') || value.sent === true) &&
    boundTag(text(value, 'tag'), uuid(value, 'receiptId')) && Object.hasOwn(value, 'body') &&
    digest.test(text(value.body, 'heads')) && ['UNKNOWN', 'ROLLED_BACK'].includes(text(value, 'state'))
}
export function matchesAcceptance(value: unknown, intent: AcceptanceIntent): value is AcceptanceResult {
  return validIntent(intent) && text(value, 'state') === 'COMMITTED' && text(value, 'tag') === intent.tag &&
    text(value, 'heads') === intent.body.heads &&
    ['requestKey', 'receiptId', 'applicationId'].every(k => uuid(value, k) === uuid(intent, k))
}
export function matchesRegistration(value: unknown, intent: AcceptanceIntent): value is AcceptanceRegistration {
  const state = text(value, 'registration')
  return object(value) && validIntent(intent) && text(value, 'tag') === intent.tag &&
    text(value, 'heads') === intent.body.heads &&
    ['requestKey', 'receiptId'].every(k => uuid(value, k) === uuid(intent, k)) &&
    (state === 'REGISTERED' ? matchesAcceptance(value.result, intent) : state === 'NOT_REGISTERED' && value.result == null)
}
// 只认服务端写明的写前拒绝。单凭 503 或错误码不能判断请求没有提交。
export function rejectedBeforeWrite(status: number | undefined, body: unknown) {
  return status === 503 && text(body, 'registration') === 'REJECTED_BEFORE_REGISTRATION'
}
const professional = ['PENDING', 'DECIDED', 'WITHDRAWN', 'REASSESS', 'EMPTY_SCOPE']
// 库存状态由库存端独立演进。未知代码只允许显示，不能据此确认有可用数量。
const stockCode = /^[A-Z][A-Z0-9_]{0,63}$/
const commercial = ['PENDING', 'GAP', 'REASSESS', 'CONFLICT', 'READY', 'EMPTY_SCOPE', 'APPLIED', 'UNIT_NOT_EXACT']
export function validView(value: unknown, original: GrProviderView): value is AcceptanceView {
  const id = uuid(original, 'id'), scope = text(original, 'scopeVersion')
  const state = text(value, 'commercial'), applied = state === 'APPLIED'
  const canApply = state === 'READY' || state === 'EMPTY_SCOPE'
  if (!object(value) || !id || uuid(value, 'receiptId') !== id || !version.test(scope) ||
    text(value, 'requiredScope') !== scope || !text(original, 'scopeTag') || text(value, 'scopeTag') !== original.scopeTag ||
    !boundTag(text(value, 'tag'), id, scope) || !digest.test(text(value, 'heads')) || !commercial.includes(state) ||
    !['APPLIED', 'PRECISION_BLOCKED', 'PENDING', 'REASSESS'].includes(text(value, 'po')) ||
    (value.projectedScope != null && (!version.test(text(value, 'projectedScope')) || BigInt(text(value, 'projectedScope')) > BigInt(scope))) ||
    (applied ? !uuid(value, 'applicationId') || value.projectedScope !== scope : value.applicationId != null) ||
    (canApply ? !uuid(value, 'targetApplicationId') : value.targetApplicationId != null) ||
    (value.accepted != null && (!applied || !eight.test(text(value, 'accepted')))) ||
    (value.poAccepted != null && (!applied || value.po !== 'APPLIED' || !six.test(text(value, 'poAccepted')))) ||
    (value.available != null && !eight.test(text(value, 'available'))) ||
    !Array.isArray(original.amounts) || !Array.isArray(value.lines) || !value.lines.length ||
    value.lines.length !== original.amounts.length) return false
  const amounts = new Map(original.amounts.map(a => [uuid(a, 'partId'), a]))
  const states = new Set<string>(), inventory = new Set<string>()
  for (const line of value.lines) {
    const part = uuid(line, 'partId'), amount = amounts.get(part)
    if (!object(line) || !part || !amount || !eight.test(text(line, 'effective')) ||
      line.effective !== amount.effectiveQuantity || !text(line, 'unit') || line.unit !== amount.coordinateUnit?.id ||
      !professional.includes(text(line, 'professional')) || !stockCode.test(text(line, 'stock')) || line.stock === 'MIXED' ||
      (line.conversionError != null && (state !== 'UNIT_NOT_EXACT' || line.professional !== 'DECIDED' ||
        text(line, 'conversionError') !== 'UNIT_NOT_EXACT')) ||
      (value.available != null && !['APPLIED', 'APPLIED_WITH_NONCURRENT_SUBJECTS'].includes(text(line, 'stock'))) ||
      (line.taskId != null && !uuid(line, 'taskId')) || (line.decisionId != null && !uuid(line, 'decisionId')) ||
      (!!line.taskId !== !!line.decisionId) || (line.professional === 'DECIDED' && !line.decisionId) ||
      ((applied || canApply) && !['DECIDED', 'EMPTY_SCOPE'].includes(text(line, 'professional'))) ||
      ['accepted','rejected','hold','pending'].some(k => applied ? !eight.test(text(line, k)) : line[k] != null)) return false
    amounts.delete(part)
    states.add(text(line, 'professional'))
    inventory.add(text(line, 'stock'))
  }
  const axis = (values: Set<string>) => values.size === 1 ? [...values][0] : 'MIXED'
  return !amounts.size && text(value, 'professional') === axis(states) && text(value, 'stock') === axis(inventory) &&
    applied === ['APPLIED', 'PRECISION_BLOCKED'].includes(text(value, 'po'))
}

const path = (id: string) => '/pur/gr/v1/receipts/' + canonicalGrId(id) + '/acceptance'
const options = { handleErrorLocally: true, timeout: 60000 }
const original = (request: AcceptanceIntent) =>
  ({ ...options, headers: { 'Idempotency-Key': request.requestKey, 'If-Match': request.tag } })
export const acceptanceApi = {
  read: (id: string) => http.get<unknown, AcceptanceView>(path(id), options),
  query: (request: AcceptanceIntent) => http.get<unknown, AcceptanceResult>(
    path(request.receiptId) + '/commands/' + request.requestKey, options),
  apply: (request: AcceptanceIntent) => http.post<unknown, AcceptanceResult>(path(request.receiptId) + '/apply',
    request.body, original(request)),
  resolve: (request: AcceptanceIntent) => http.post<unknown, AcceptanceRegistration>(path(request.receiptId) + '/resolve',
    request.body, original(request)),
}
