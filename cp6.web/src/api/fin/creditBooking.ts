import http from '@/api/http'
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

export function sameCreditRef(a: unknown, b: unknown): boolean {
  return text(a, 'owner') === 'FIN-CREDIT' && text(a, 'type') === 'CreditEvaluation'
    && text(a, 'purpose') === 'CREDIT_EVALUATION' && /^[1-9]\d*$/.test(text(a, 'version') ?? '') && /^[a-f0-9]{64}$/.test(text(a, 'digest') ?? '')
    && ['owner', 'type', 'version', 'purpose', 'digest'].every(k => sameText(a, b, k))
    && sameId(field(a, 'id'), field(b, 'id'))
}

function expectedSubject(intent: CreditIntent, subject: unknown) {
  const ref = field(subject, 'orderRef')
  return text(ref, 'owner') === 'Main.Erp.SalesOrderSource.v1' && text(ref, 'type') === 'SalesOrder'
    && text(ref, 'purpose') === 'CREDIT_SUBJECT' && !!text(ref, 'version') && /^[a-f0-9]{64}$/.test(text(ref, 'digest') ?? '')
    && sameId(field(ref, 'id'), intent.order) && !!intent.action && text(subject, 'action') === intent.action
}

export function matchReceipt(rawIntent: unknown, reply: unknown): boolean {
  const intent = rawIntent as CreditIntent
  if (!validIntent(intent)) return false
  const input: unknown = JSON.parse(intent.body)
  const query = field(reply, 'commandQueryRef')
  if (!sameId(field(query, 'commandId'), intent.command) || field(query, 'method') !== 'POST'
    || field(query, 'canonicalRoute') !== intent.route) return false
  const evaluation = intent.route === prefix + '/evaluations'
  const proof = field(reply, evaluation ? 'receiptRef' : 'financeReceipt')
  if (text(proof, 'owner') !== 'FIN-CREDIT' || !uuid(field(proof, 'id')) || !text(proof, 'version')
    || text(proof, 'type') !== (evaluation ? 'CreditCommandReceipt' : 'FinanceReceipt')
    || text(proof, 'purpose') !== (evaluation ? 'EVALUATION' : 'WRITE')
    || !/^[a-f0-9]{64}$/.test(text(proof, 'digest') ?? '')) return false
  if (evaluation) {
    const fact = field(field(reply, 'evaluation'), 'evaluation')
    const ref = field(reply, 'evaluationRef')
    const subject = field(fact, 'subject')
    return sameId(field(reply, 'commandId'), intent.command) && sameId(field(ref, 'id'), field(proof, 'id'))
      && sameCreditRef(ref, { owner: 'FIN-CREDIT', type: 'CreditEvaluation', id: field(fact, 'evaluationId'),
        purpose: 'CREDIT_EVALUATION', version: field(fact, 'revision'), digest: field(fact, 'digest') })
      && expectedSubject(intent, subject) && expectedSubject(intent, field(input, 'subject'))
      && canonical(subject) === canonical(field(input, 'subject'))
      && ['PASS', 'REJECT', 'HOLD', 'UNKNOWN'].includes(text(fact, 'outcome') ?? '')
  }
  const child = field(reply, intent.route.includes('/reservations') ? 'reservation' : 'exception')
  const id = uuid(field(child, 'id'))
  const parts = intent.route.slice(prefix.length + 1).split('/')
  if (!id || !text(child, 'revision') || !text(child, 'eTag') || !expectedSubject(intent, field(child, 'subject'))
    || !sameText(child, { state: text(reply, 'status') }, 'state')) return false
  if (!sameCreditRef(field(child, 'evaluationRef'), field(child, 'evaluationRef'))) return false
  if (parts[0] === 'exceptions') {
    const count = field(child, 'used')
    if (typeof count !== 'number' || !Number.isFinite(count) || !Number.isInteger(count) || count < 0) return false
  }
  if (parts.length === 1) return text(child, 'state') === (parts[0] === 'reservations' ? 'RESERVED' : 'REQUESTED')
    && sameId(id, field(proof, 'id'))
    && sameCreditRef(field(input, 'evaluationRef'), field(child, 'evaluationRef'))
  return sameId(id, parts[1]) && !!intent.tag && intent.tag.includes(':' + id + ':')
    && (parts[2] === 'decisions' ? text(child, 'state') === text(input, 'decision')
      : parts[2] === 'release' ? ['EXPIRED', 'RELEASED'].includes(text(child, 'state') ?? '') : text(child, 'state') === 'REVOKED')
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
