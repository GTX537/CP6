import http from '@/api/http'
import { CreditAmount } from '@/contracts/exact/creditAmount'
import { ExactDecimal } from '@/contracts/exact/exactDecimal'
import { identityStamp } from '@/auth/identity'

export const prefix = '/api/fin/credit/v1'
export const pendingKey = 'cp6.credit.pending.v1'
export type CreditIntent = {
  stamp: string
  command: string
  order: string
  number: string
  context: string
  action: string
  route: string
  body: string
  tag: string | null
  retry: boolean
  basis?: unknown
  prior?: unknown
}
export type Book = { context: string; legalEntityKey: string; ledgerKey: string }
export type Options = { orderId: string; number: string; customer: string; books: Book[]; actions: string[] }
type Fields = Record<string, unknown>
export function field(o: unknown, name: string): unknown {
  return o && typeof o === 'object' && Object.hasOwn(o, name) ? (o as Fields)[name] : undefined
}
export function text(o: unknown, name: string) {
  const s = field(o, name)
  return typeof s === 'string' && s.trim() !== '' ? s : undefined
}
export function uuid(value: unknown) {
  return typeof value === 'string' && /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(value)
    && value !== '00000000-0000-0000-0000-000000000000' ? value.toLowerCase() : undefined
}
const sameId = (left: unknown, right: unknown) => !!uuid(left) && uuid(left) === uuid(right)
const sameText = (a: unknown, b: unknown, k: string) => !!text(a, k) && text(a, k) === text(b, k)

const sales = 'Main.Erp.SalesOrderSource.v1'
const digest = (o: unknown) => /^[a-f0-9]{64}$/.test(text(o, 'digest') ?? '')
const sequence = (v: unknown): v is string => typeof v === 'string' && /^[1-9]\d{0,18}$/.test(v) && BigInt(v) <= 9223372036854775807n
const instant = (v: unknown) => typeof v === 'string' && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$/.test(v)
  && Number.isFinite(Date.parse(v)) && new Date(v).toISOString() === v
const identifier = (s: unknown) => uuid(s) ?? (typeof s === 'string' && s.trim() ? s : undefined)
function reference(a: unknown, owner: string, type: string, purpose: string) {
  return text(a, 'owner') === owner && text(a, 'type') === type && text(a, 'purpose') === purpose
    && !!text(a, 'id') && !!text(a, 'version') && digest(a)
}
function sameRef(a: unknown, b: unknown) {
  return !!text(a, 'id') && identifier(field(a, 'id')) === identifier(field(b, 'id'))
    && ['owner', 'type', 'version', 'purpose', 'digest'].every(k => sameText(a, b, k))
}
function validEvaluationRef(a: unknown) {
  return reference(a, 'FIN-CREDIT', 'CreditEvaluation', 'CREDIT_EVALUATION')
    && !!uuid(field(a, 'id')) && sequence(field(a, 'version'))
}
export function sameCreditRef(a: unknown, b: unknown): boolean {
  return validEvaluationRef(a) && sameRef(a, b)
}
function policy(a: unknown) {
  return reference(a, 'FIN-CREDIT', 'CreditPolicyVersion', 'CREDIT_POLICY') && /^(0|[1-9]\d*)$/.test(text(a, 'version') ?? '')
}
export const samePolicy = (a: unknown, b: unknown) => policy(a) && sameRef(a, b)

function amount(value: unknown, signed = false) {
  try { return CreditAmount.parse(value, signed ? 'fin-credit-signed' : 'fin-credit-nonnegative').exact }
  catch (error) { if (error instanceof RangeError || error instanceof TypeError) return; throw error }
}
const money = (o: unknown) => /^[A-Z]{3}$/.test(text(o, 'currency') ?? '') && !!amount(field(o, 'amount'))
const sameMoney = (a: unknown, b: unknown) => money(a) && sameText(a, b, 'currency') && sameText(a, b, 'amount')
const sameOptionalId = (a: unknown, b: unknown) => a === null ? b === null : sameId(a, b)
const scopeFields = ['tenantId', 'legalEntityId', 'ledgerId', 'environmentId', 'mode']
const subjectAmounts = ['currentCommittedPolicyAmount', 'targetCommittedPolicyAmount', 'exposureDeltaPolicyAmount']

function validSubject(intent: Pick<CreditIntent, 'order' | 'action'>, subject: unknown) {
  const order = field(subject, 'orderRef'), partner = field(subject, 'partnerRef')
  const schedules = field(subject, 'lineScheduleRefs'), sources = field(subject, 'sourceRefs')
  const current = amount(field(subject, 'currentCommittedPolicyAmount'))
  const target = amount(field(subject, 'targetCommittedPolicyAmount'))
  const delta = amount(field(subject, 'exposureDeltaPolicyAmount'), true)
  const actionAmount = field(subject, 'actionAmount')
  if (!reference(order, sales, 'SalesOrder', 'CREDIT_SUBJECT') || !sameId(field(order, 'id'), intent.order)
    || text(order, 'version') !== text(subject, 'orderVersion') || !sameRef(order, field(subject, 'orderSource'))
    || !reference(partner, 'Main.BusinessPartner', 'BusinessPartner', 'CREDIT_PARTNER')
    || !uuid(field(partner, 'id')) || !sequence(field(partner, 'version'))
    || !scopeFields.every(k => text(field(subject, 'scope'), k)) || text(subject, 'action') !== intent.action
    || !['PRODUCTION', 'SIMULATION'].includes(text(field(subject, 'scope'), 'mode') ?? '')
    || !current || !target || !delta || current.add(delta).compare(target) !== 0 || !money(actionAmount)
    || (intent.action === 'SHIP_AUTHORIZE' ? delta.coefficient !== 0n : text(actionAmount, 'amount') !== target.toString())
    || !Array.isArray(schedules) || !schedules.length || !Array.isArray(sources) || schedules.length !== sources.length) return false
  const seen = new Set<string>()
  return schedules.every((ref, i) => {
    const id = identifier(field(ref, 'id')), source = sources[i]
    if (!id || seen.has(id)) return false
    seen.add(id)
    return reference(ref, sales, 'SalesOrderSchedule', 'CREDIT_SCHEDULE')
      && reference(source, sales, 'SalesConfirmation', 'CREDIT_SOURCE') && id === identifier(field(source, 'id'))
      && sameText(ref, source, 'version')
  })
}
function sameSubject(a: unknown, b: unknown) {
  return ['partnerRef', 'orderRef', 'orderSource'].every(k => sameRef(field(a, k), field(b, k)))
    && ['lineScheduleRefs', 'sourceRefs'].every(k => {
      const left = field(a, k), right = field(b, k)
      return Array.isArray(left) && Array.isArray(right) && left.length === right.length
        && left.every((x, i) => sameRef(x, right[i]))
    })
    && scopeFields.every(k => sameText(field(a, 'scope'), field(b, 'scope'), k))
    && [...subjectAmounts, 'orderVersion', 'action'].every(k => sameText(a, b, k))
    && sameMoney(field(a, 'actionAmount'), field(b, 'actionAmount'))
    && ['lineageKey', 'currentStageRef'].every(k => field(a, k) === null && field(b, k) === null)
}

function validEvaluation(p: CreditIntent, view: unknown, expected: unknown) {
  const fact = field(view, 'evaluation'), subject = field(fact, 'subject'), cut = field(view, 'exposure')
  const previous = field(fact, 'predecessorRef'), revision = field(fact, 'revision'), root = field(fact, 'rootEvaluationId')
  if (revision === '1') {
    if (!sameId(root, field(fact, 'evaluationId')) || previous !== null || field(fact, 'successorReason') !== null) return false
  } else if (!sequence(revision) || !uuid(root) || !validEvaluationRef(previous)
    || BigInt(text(previous, 'version')!) + 1n !== BigInt(revision) || !text(fact, 'successorReason')) return false
  const ref = field(fact, 'exposureRef'), currency = text(field(subject, 'actionAmount'), 'currency')
  const value = (k: string) => {
    const cell = field(cut, k), v = field(cell, 'value')
    if (field(cell, 'visibility') === 'VISIBLE' && currency && text(v, 'currency') === currency) return amount(field(v, 'amount'), true)
  }
  const ar = value('arBookedExposure'), orders = value('orderUnbilledExposure'), reserved = value('activeReservedDelta')
  const total = value('totalExposure'), requested = amount(field(fact, 'requestedPolicyAmount'), true)
  const limit = field(fact, 'limitPolicyAmount'), outcome = text(fact, 'outcome')
  return validSubject(p, subject) && policy(field(fact, 'policyRef'))
    && sameCreditRef(expected, { owner: 'FIN-CREDIT', type: 'CreditEvaluation', id: field(fact, 'evaluationId'),
      purpose: 'CREDIT_EVALUATION', version: field(fact, 'revision'), digest: field(fact, 'digest') })
    && reference(ref, 'FIN-CREDIT', 'CreditExposureSnapshot', 'CREDIT_EXPOSURE') && !!uuid(field(ref, 'id'))
    && field(ref, 'version') === '1' && sameText(ref, cut, 'digest') && field(cut, 'completeness') === 'COMPLETE'
    && !!ar && !!orders && !!reserved && !!total && ar.add(orders).add(reserved).compare(total) === 0
    && !!requested && requested.toString() === text(subject, 'exposureDeltaPolicyAmount')
    && total.add(requested).toString() === text(fact, 'projectedPolicyAmount') && (limit === null || !!amount(limit))
    && ['PASS', 'REJECT', 'HOLD', 'UNKNOWN'].includes(outcome ?? '') && field(fact, 'exceptionRequired') === (outcome === 'HOLD')
    && instant(field(fact, 'expiresAt'))
}

function validSlices(row: unknown) {
  const subject = field(row, 'subject'), schedules = field(subject, 'lineScheduleRefs'), slices = field(row, 'slices')
  if (!Array.isArray(slices) || !Array.isArray(schedules) || !slices.length || slices.length !== schedules.length) return false
  const ids = new Set(schedules.map(s => identifier(field(s, 'id'))))
  const heads = new Set<string>(), predecessors = new Set<string>()
  let total = ExactDecimal.fromParts(0n, 0), delta = total
  for (const slice of slices) {
    const target = amount(field(slice, 'target')), change = amount(field(slice, 'delta'))
    const head = uuid(field(slice, 'lineageId')), previous = uuid(field(slice, 'predecessorId'))
    const quantity = text(slice, 'quantity')
    if (!head || !previous || heads.has(head) || predecessors.has(previous) || !uuid(field(slice, 'lineId'))
      || !ids.delete(identifier(field(slice, 'scheduleId'))) || !quantity || !/^(0|[1-9]\d{0,17})(\.\d{1,6})?$/.test(quantity)
      || !/[1-9]/.test(quantity) || !target || !change || change.compare(target) > 0) return false
    heads.add(head); predecessors.add(previous)
    total = total.add(target); delta = delta.add(change)
  }
  return total.toString() === text(subject, 'targetCommittedPolicyAmount') && delta.toString() === text(row, 'delta')
    && delta.toString() === text(subject, 'exposureDeltaPolicyAmount')
}
function sameSlices(a: unknown, b: unknown) {
  const left = field(a, 'slices'), right = field(b, 'slices')
  if (!Array.isArray(left) || !Array.isArray(right) || left.length !== right.length) return false
  const known = new Map(right.map(x => [uuid(field(x, 'lineageId')), x]))
  return left.every(x => {
    const original = known.get(uuid(field(x, 'lineageId')))
    return ['lineId', 'predecessorId'].every(k => sameId(field(x, k), field(original, k)))
      && identifier(field(x, 'scheduleId')) === identifier(field(original, 'scheduleId'))
      && ['quantity', 'target', 'delta'].every(k => sameText(x, original, k))
  })
}

export type BookingKind = 'reservations' | 'exceptions'
export function validObject(p: Pick<CreditIntent, 'order' | 'action'>, kind: BookingKind, id: string, row: unknown) {
  const reservation = kind === 'reservations', revision = field(row, 'revision'), state = text(row, 'state')
  const tag = /^"(CR1|CE1):([\da-f-]+):([1-9]\d*):[a-f0-9]{64}"$/i.exec(text(row, 'eTag') ?? '')
  if (!sameId(field(row, 'id'), id) || !sequence(revision) || !tag || !sameId(tag[2], id) || tag[3] !== revision
    || tag[1] !== (reservation ? 'CR1' : 'CE1') || !validSubject(p, field(row, 'subject'))
    || !policy(field(row, 'policyRef')) || !validEvaluationRef(field(row, 'evaluationRef'))) return false
  if (reservation) {
    const ex = field(row, 'exceptionId')
    return (revision === '1' ? state === 'RESERVED' : revision === '2' && ['CONSUMED', 'SUPERSEDED', 'RELEASED', 'EXPIRED'].includes(state ?? ''))
      && instant(field(row, 'expiresAt')) && /^[a-f0-9]{64}$/.test(text(row, 'frontier') ?? '')
      && (ex === null || !!uuid(ex)) && validSlices(row)
  }
  const count = field(row, 'used'), maximum = field(row, 'maximum')
  if (typeof count !== 'number' || !Number.isSafeInteger(count) || count < 0 || !text(row, 'reason')) return false
  if (state === 'REQUESTED') return revision === '1' && count === 0 && maximum === null && field(row, 'validTo') === null
  return ['APPROVED', 'REJECTED', 'REVOKED'].includes(state ?? '') && (state !== 'REJECTED' || count === 0)
    && BigInt(revision) === BigInt(count) + (state === 'REVOKED' ? 3n : 2n)
    && money(maximum) && text(maximum, 'amount') !== '0' && instant(field(row, 'validTo'))
    && text(maximum, 'currency') === text(field(field(row, 'subject'), 'actionAmount'), 'currency')
}
function sameOriginal(kind: BookingKind, a: unknown, b: unknown) {
  if (!sameCreditRef(field(a, 'evaluationRef'), field(b, 'evaluationRef')) || !sameSubject(field(a, 'subject'), field(b, 'subject'))
    || !samePolicy(field(a, 'policyRef'), field(b, 'policyRef'))) return false
  if (kind === 'reservations') return sameSlices(a, b) && ['delta', 'frontier', 'expiresAt'].every(k => sameText(a, b, k))
    && sameOptionalId(field(a, 'exceptionId'), field(b, 'exceptionId'))
  return text(a, 'state') === 'REQUESTED' || sameMoney(field(a, 'maximum'), field(b, 'maximum'))
    && sameText(a, b, 'validTo') && sameText(a, b, 'reason')
}

function matchesCreation(p: CreditIntent, kind: BookingKind, input: unknown, reply: unknown, child: unknown) {
  const basis = p.basis, fact = field(basis, 'evaluation'), ref = field(input, 'evaluationRef')
  if (!validEvaluation(p, basis, ref) || !sameCreditRef(ref, field(child, 'evaluationRef'))
    || !sameSubject(field(fact, 'subject'), field(child, 'subject')) || !samePolicy(field(fact, 'policyRef'), field(child, 'policyRef'))
    || !sameId(field(child, 'id'), field(field(reply, 'financeReceipt'), 'id')) || field(child, 'revision') !== '1') return false
  if (kind === 'exceptions') return field(fact, 'outcome') === 'HOLD' && field(child, 'state') === 'REQUESTED'
    && sameText(input, child, 'reason')
  const view = field(reply, 'evaluation'), actual = field(view, 'evaluation')
  const evaluation = { owner: 'FIN-CREDIT', type: 'CreditEvaluation', purpose: 'CREDIT_EVALUATION',
    id: field(child, 'id'), version: '1', digest: field(actual, 'digest') }
  const exception = field(input, 'exceptionId')
  if (field(child, 'state') !== 'RESERVED' || !sameOptionalId(exception, field(child, 'exceptionId'))
    || !validEvaluation(p, view, evaluation) || !sameSubject(field(fact, 'subject'), field(actual, 'subject'))
    || !samePolicy(field(fact, 'policyRef'), field(actual, 'policyRef')) || !sameText(child, actual, 'expiresAt')
    || field(actual, 'outcome') !== (exception === null ? 'PASS' : 'HOLD')
    || field(fact, 'limitPolicyAmount') !== field(actual, 'limitPolicyAmount')) return false
  const previous = field(input, 'supersedes')
  if (previous === null) return sameRef(field(fact, 'exposureRef'), field(actual, 'exposureRef'))
    && sameText(fact, actual, 'projectedPolicyAmount') && sameText(fact, actual, 'outcome')
    && canonical(field(basis, 'exposure')) === canonical(field(view, 'exposure'))
  const deduction = field(field(view, 'exposure'), 'deduction')
  const removed = amount(field(deduction, 'delta')), projected = amount(field(fact, 'projectedPolicyAmount'), true)
  return sameId(previous, field(deduction, 'reservationId')) && !!text(deduction, 'eTag')
    && text(deduction, 'sourceDigest') === text(field(fact, 'exposureRef'), 'digest') && !!removed && !!projected
    && projected.subtract(removed).toString() === text(actual, 'projectedPolicyAmount')
}

export function matchReceipt(rawIntent: unknown, reply: unknown, current?: unknown): boolean {
  if (!validIntent(rawIntent)) return false
  const p = rawIntent, input: unknown = JSON.parse(p.body), query = field(reply, 'commandQueryRef')
  if (!sameId(field(query, 'commandId'), p.command) || field(query, 'method') !== 'POST'
    || field(query, 'canonicalRoute') !== p.route) return false
  const evaluation = p.route === prefix + '/evaluations'
  const proof = field(reply, evaluation ? 'receiptRef' : 'financeReceipt')
  if (!reference(proof, 'FIN-CREDIT', evaluation ? 'CreditCommandReceipt' : 'FinanceReceipt', evaluation ? 'EVALUATION' : 'WRITE')
    || !uuid(field(proof, 'id')) || field(proof, 'version') !== '1') return false
  if (evaluation) {
    const view = field(reply, 'evaluation'), fact = field(view, 'evaluation'), ref = field(reply, 'evaluationRef')
    const requested = field(input, 'subject'), permission = field(input, 'permissionSnapshotRef')
    const previous = field(input, 'predecessorEvaluationRef')
    return field(reply, 'status') === 'APPLIED' && sameId(field(reply, 'commandId'), p.command)
      && sameId(field(reply, 'operationId'), field(proof, 'id')) && sameId(field(ref, 'id'), field(proof, 'id'))
      && reference(permission, 'Main.IAM', 'PermissionSnapshot', 'CREDIT_DISCLOSURE')
      && !!uuid(field(permission, 'id')) && field(permission, 'version') === '1' && /^[a-f0-9]{64}$/.test(text(input, 'bodyHash') ?? '')
      && (previous === null ? field(fact, 'predecessorRef') === null && field(input, 'successorReason') === null
        : sameCreditRef(previous, field(fact, 'predecessorRef')) && sameText(input, fact, 'successorReason'))
      && validEvaluation(p, view, ref) && validSubject(p, requested) && sameSubject(requested, field(fact, 'subject'))
      && samePolicy(field(input, 'expectedPolicyRef'), field(fact, 'policyRef'))
      && text(input, 'expectedOrderVersion') === text(requested, 'orderVersion')
      && text(input, 'expectedPartnerVersion') === text(field(requested, 'partnerRef'), 'version')
  }
  const parts = p.route.slice(prefix.length + 1).split('/')
  const kind = parts[0] === 'reservations' ? 'reservations' : 'exceptions'
  const child = field(reply, kind === 'reservations' ? 'reservation' : 'exception')
  const id = uuid(field(child, 'id')), revision = text(child, 'revision'), latest = text(current, 'revision')
  // C13 是历史决定。C07/C12 独立证明不可变字段与当前版本，分片不能只核合计。
  if (!id || field(reply, 'kind') !== 'WRITE' || !validObject(p, kind, id, child) || !validObject(p, kind, id, current)
    || !sameOriginal(kind, child, current) || !revision || !latest || BigInt(latest) < BigInt(revision)
    || revision === latest && (!sameText(child, current, 'eTag') || !sameText(child, current, 'state'))
    || text(reply, 'status') !== text(child, 'state')) return false
  if (kind === 'exceptions' && (revision === latest && !sameText(child, current, 'reason')
    || revision !== latest && ['REJECTED', 'REVOKED'].includes(text(child, 'state') ?? ''))) return false
  if (parts.length === 1) return matchesCreation(p, kind, input, reply, child)
  const prior = p.prior, previous = text(prior, 'revision')
  if (!sameId(id, parts[1]) || !validObject(p, kind, id, prior) || text(prior, 'eTag') !== p.tag
    || !previous || BigInt(previous) + 1n !== BigInt(revision) || !sameOriginal(kind, prior, child)) return false
  if (parts[2] === 'release') return text(prior, 'state') === 'RESERVED' && ['EXPIRED', 'RELEASED'].includes(text(child, 'state') ?? '')
  if (field(prior, 'used') !== field(child, 'used')) return false
  if (parts[2] === 'revoke') return text(prior, 'state') === 'APPROVED' && text(child, 'state') === 'REVOKED'
  const evidence = field(input, 'evidenceRef')
  return text(prior, 'state') === 'REQUESTED' && ['APPROVED', 'REJECTED'].includes(text(input, 'decision') ?? '')
    && field(evidence, 'owner') === 'FIN-CREDIT' && field(evidence, 'purpose') === 'EXCEPTION_DECISION'
    && !!text(evidence, 'type') && !!text(evidence, 'id') && !!text(evidence, 'version') && digest(evidence)
    && text(input, 'decision') === text(child, 'state') && sameMoney(field(input, 'maximum'), field(child, 'maximum'))
    && sameText(input, child, 'reason') && sameText(input, child, 'validTo')
}


export function validIntent(record: unknown): record is CreditIntent {
  if (!record || typeof record !== 'object') return false
  const saved = record as CreditIntent
  if (saved.stamp !== identityStamp() || !uuid(saved.order) || !uuid(saved.command) || !uuid(saved.context)
    || !text(saved, 'action') || !text(saved, 'number') || !text(saved, 'body') || !text(saved, 'route')
    || !['ORDER_CREATE', 'ORDER_CONFIRM', 'ORDER_RELEASE', 'SHIP_AUTHORIZE'].includes(saved.action)
    || typeof saved.retry !== 'boolean' || !(saved.tag === null || text(saved, 'tag'))) return false
  const path = saved.route.split('/')
  const resource = path[5]
  if (!saved.route.startsWith(prefix + '/') || !(
    path.length === 6 && ['evaluations', 'reservations', 'exceptions'].includes(resource ?? '') && saved.tag === null
    || path.length === 8 && uuid(path[6]) && saved.tag
      && (resource === 'reservations' && path[7] === 'release'
        || resource === 'exceptions' && ['decisions', 'revoke'].includes(path[7] ?? '')))) return false
  try { return sameId(field(JSON.parse(saved.body), 'commandId'), saved.command) } catch { return false }
}

export function readPending(): CreditIntent | undefined {
  const json = sessionStorage.getItem(pendingKey)
  if (!json) return
  try {
    const value: unknown = JSON.parse(json)
    if (validIntent(value)) return value
    if (field(value, 'stamp') !== identityStamp()) sessionStorage.removeItem(pendingKey)
  } catch { /* 损坏的记录不作为新写入许可。 */ }
}

function canonical(value: unknown): string {
  if (typeof value === 'string') return JSON.stringify(value.normalize())
  if (Array.isArray(value)) return '[' + value.map(canonical).join(',') + ']'
  if (value && typeof value === 'object') return '{' + Object.keys(value).sort()
    .map(k => JSON.stringify(k) + ':' + canonical(field(value, k))).join(',') + '}'
  return JSON.stringify(value)
}

export async function evaluationBody(view: unknown, commandId: string) {
  const subject = field(view, 'subject')
  const input = { subject, commandId, requestedAsOf: field(view, 'asOf'), expectedPolicyRef: field(view, 'policyRef'),
    expectedOrderVersion: field(subject, 'orderVersion'), expectedPartnerVersion: field(field(subject, 'partnerRef'), 'version'),
    permissionSnapshotRef: field(view, 'permissionSnapshotRef'), predecessorEvaluationRef: null, successorReason: null }
  const hash = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(canonical(input)))
  return { ...input, bodyHash: Array.from(new Uint8Array(hash), b => b.toString(16).padStart(2, '0')).join('') }
}

const root = prefix.slice(4)
const options = (context: string) => ({ headers: { 'X-Finance-Context': context }, handleErrorLocally: true })
export const booking = {
  options(number: string) {
    const config = { params: { number }, handleErrorLocally: true }
    return http.get<unknown, Options>(root + '/options', config)
  },
  order: (context: string, id: string, action: string) => http.get<unknown, unknown>(
    root + '/orders/' + id + '/credit-context', { ...options(context), params: { action } }),
  policy: (context: string, action: string) => http.get<unknown, unknown>(
    root + '/policies/effective', { ...options(context), params: { action } }),
  read: (context: string, path: string) => http.get<unknown, unknown>(root + path, options(context)),
  post: (p: CreditIntent) => http.post<unknown, unknown>(p.route.slice(4), p.body, {
    ...options(p.context), headers: { ...options(p.context).headers, 'Content-Type': 'application/json',
      ...(p.tag ? { 'If-Match': p.tag } : {}) },
  }),
  recover: (p: CreditIntent) => http.get<unknown, unknown>(root + '/commands/' + p.command,
    { ...options(p.context), params: { method: 'POST', canonicalRoute: p.route } }),
}
