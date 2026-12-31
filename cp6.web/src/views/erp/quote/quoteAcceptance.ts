import type { QuoteReceipt, Reference } from './formalQuoteContract'
import { id, revisionOf, same } from './formalQuoteChecks'
import { quoteOwner, validPublic, type PublicDocument } from './quoteDocument'

type Evidence = {
  reference: Reference
  basis: { legal: string; customer: string; document: PublicDocument; commercialContentDigest: string }
  customerActor: string; action: 'ACCEPT' | 'REJECT' | 'REVOKE_ACCEPTANCE'; coverage: 'WHOLE_VERSION'; amended: false
  occurredAt: string; receivedAt: string
}
export type EvidenceRead = { evidence: Evidence; controlTag: string; expiresAt: string; proof: string }
export type AcceptanceInput = { planId: string; evidence: Evidence; mappingRenewalId?: string | null }
export type AcceptancePlan = {
  quoteId: string; versionNo: number; controlTag: string; request: AcceptanceInput; expiresAt: string
}
export type PendingAcceptance = {
  root: string; version: number; key: string; stamp: string; tag: string; input: AcceptanceInput; sent: true; status: 'UNKNOWN'
}
type Attempt = { quoteId: string; versionNo: number; commandKey: string; ifMatch: string; request: AcceptanceInput }
type Fact = { decisionId: string; revision: number; status: 'PROVEN'; evidence: Reference; digest: string }
export type Acceptance = Attempt & {
  status: 'ACCEPTED'; controlTag: string; decisionId: string; decisionDigest: string
  fact: Fact; recordedAt: string; recordedBy: string; useKey: string; receiptHash: string
}
export type CompanyAction = 'WITHDRAW' | 'NEGOTIATE'
export type PendingCompany = Omit<PendingAcceptance, 'input'> & { action: CompanyAction; input: { reason: string } }
export type PendingCommand = PendingAcceptance | PendingCompany
type ActionAttempt = Omit<Attempt, 'request'> & {
  action: CompanyAction | 'REJECT' | 'REVOKE_ACCEPTANCE'; request?: AcceptanceInput | null; reason?: string | null
}
export type ActionReceipt = ActionAttempt & {
  status: 'DRAFT' | 'WITHDRAWN' | 'REJECTED'; controlTag: string; decisionId: string; decisionDigest: string
  recordedAt: string; recordedBy: string; draftTag?: string | null
}
export type Outcome = Acceptance | ActionReceipt
export type AcceptanceCheck = {
  knowledge: 'REGISTERED' | 'NOT_OBSERVED' | 'CONFLICT' | 'REJECTED'; result?: Outcome | null
  reason?: string | null; attempt?: Attempt | ActionAttempt | null
}
export type QuoteControl = { quoteId: string; versionNo: number; revision: number; status: string
  digest: string; net: string; currency: string; eTag: string }
export type AcceptanceCurrent = {
  quoteId: string; versionNo: number; knowledge: 'KNOWN' | 'UNKNOWN'
  status?: string | null; controlTag?: string | null; fact?: Fact | null; observedAt?: string | null; proof?: string | null
}

const text = (v: unknown): v is string => typeof v === 'string' && !!v.trim() && v === v.trim()
const hash = (v: unknown) => text(v) && /^[a-f0-9]{64}$/.test(v)
const eq = (a: unknown, b: unknown) => !!id(a) && id(a) === id(b)
const has = (v: unknown, ...names: string[]) => !!v && typeof v === 'object' && names.every(k => {
  const value = Object.hasOwn(v, k) ? Reflect.get(v, k) : null
  return value != null && value !== '' && (typeof value !== 'number' || Number.isFinite(value))
})
const utc = (v: unknown): v is string => text(v) && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d{1,7})?(Z|\+00:00)$/.test(v)
  && Number.isFinite(Date.parse(v)) && new Date(v).toISOString().slice(0, 10) === v.slice(0, 10)
const tag = (root: string, version: number, revision: number) => '"QTN-CONTROL:' + id(root) + ':' + version + ':' + revision + '"'
function reference(r: Reference, action = 'ACCEPT') {
  return has(r, 'id', 'owner', 'version', 'digest', 'purpose') && !!id(r.id) && r.owner === 'CustomerEvidenceOwner' &&
    r.purpose === action && text(r.version) && hash(r.digest)
}
export function validEvidence(e: Evidence, root: string, version: number) {
  if (!has(e, 'reference', 'basis', 'customerActor', 'action', 'coverage', 'amended', 'occurredAt', 'receivedAt') ||
      !reference(e.reference, e.action) || !id(e.customerActor) || !['ACCEPT', 'REJECT', 'REVOKE_ACCEPTANCE'].includes(e.action) ||
      e.coverage !== 'WHOLE_VERSION' ||
      e.amended !== false || !utc(e.occurredAt) || !utc(e.receivedAt)) return false
  const b = e.basis
  return has(b, 'customer', 'legal', 'document', 'commercialContentDigest') && !!id(b.customer) && text(b.legal) &&
    hash(b.commercialContentDigest) && validPublic(b.document, root, version) &&
    Date.parse(b.document.issuedAt) <= Date.parse(e.occurredAt) && Date.parse(e.occurredAt) <= Date.parse(e.receivedAt)
}
function normalized(e: Evidence) {
  return { ...e, customerActor: id(e.customerActor), basis: { ...e.basis, customer: id(e.basis.customer) } }
}
function validInput(v: AcceptanceInput, root: string, version: number) {
  return has(v, 'planId', 'evidence') && !!id(v.planId) && validEvidence(v.evidence, root, version) &&
    (v.mappingRenewalId == null || v.evidence.action === 'ACCEPT' && !!id(v.mappingRenewalId))
}
function revision(value: unknown, root: string, version: number) {
  const n = text(value) ? Number(value.split(':').at(-1)?.replace('"', '')) : 0
  return Number.isSafeInteger(n) && n > 0 && value === tag(root, version, n) ? n : 0
}
function decisionTag(value: string, root: string, version: number, e: Evidence) {
  const n = revision(value, root, version)
  return e.action === 'REVOKE_ACCEPTANCE' ? n >= 3 : n === 2
}
export function validRead(read: EvidenceRead, head: QuoteReceipt, doc: PublicDocument, selected: string) {
  if (!has(read, 'evidence', 'controlTag', 'expiresAt', 'proof') || !text(read.proof) || !utc(read.expiresAt) ||
      !validEvidence(read.evidence, head.quoteId, head.versionNo) ||
      !decisionTag(read.controlTag, head.quoteId, head.versionNo, read.evidence) ||
      !validPublic(doc, head.quoteId, head.versionNo) || !eq(read.evidence.reference.id, selected)) return false
  const b = read.evidence.basis
  return same(b.document, doc) && eq(b.customer, head.body.customer?.id) && b.legal === head.body.legalEntityKey &&
    doc.currency === head.body.currency && doc.offerKey === head.body.offerKey && doc.net === head.totals?.net &&
    Date.parse(read.expiresAt) > Date.parse(read.evidence.receivedAt)
}
export function validPlan(p: AcceptancePlan, head: QuoteReceipt, read: EvidenceRead, renewal: string) {
  return has(p, 'quoteId', 'versionNo', 'controlTag', 'request', 'expiresAt') && eq(p.quoteId, head.quoteId) &&
    p.versionNo === head.versionNo && p.controlTag === read.controlTag && utc(p.expiresAt) && p.expiresAt === read.expiresAt &&
    validInput(p.request, p.quoteId, p.versionNo) && validEvidence(read.evidence, p.quoteId, p.versionNo) &&
    same(normalized(p.request.evidence), normalized(read.evidence)) &&
    (renewal ? eq(renewal, p.request.mappingRenewalId) : p.request.mappingRenewalId == null)
}
export function validPending(i: PendingAcceptance, head: QuoteReceipt) {
  return has(i, 'root', 'version', 'key', 'tag', 'stamp', 'input', 'status', 'sent') && !!id(i.key) &&
    i.status === 'UNKNOWN' && i.sent === true && text(i.stamp) && i.stamp === quoteOwner(head) && eq(i.root, head.quoteId) &&
    Number.isSafeInteger(i.version) && i.version > 0 && validInput(i.input, i.root, i.version) &&
    decisionTag(i.tag, i.root, i.version, i.input.evidence)
}
export function matchesAttempt(i: PendingAcceptance, a: Attempt, head: QuoteReceipt) {
  return validPending(i, head) && has(a, 'quoteId', 'versionNo', 'commandKey', 'ifMatch', 'request') &&
    eq(i.root, a.quoteId) && i.version === a.versionNo && eq(i.key, a.commandKey) && i.tag === a.ifMatch &&
    validInput(a.request, i.root, i.version) &&
    same({ ...i.input, evidence: normalized(i.input.evidence) }, { ...a.request, evidence: normalized(a.request.evidence) })
}
function validFact(f: Fact) {
  return has(f, 'decisionId', 'revision', 'status', 'evidence', 'digest') && !!id(f.decisionId) &&
    f.revision === 1 && f.status === 'PROVEN' && reference(f.evidence) && hash(f.digest)
}
function accepted(r: Acceptance) {
  return has(r, 'status', 'controlTag', 'decisionId', 'decisionDigest', 'fact', 'recordedAt', 'recordedBy', 'useKey', 'receiptHash') &&
    r.request.evidence.action === 'ACCEPT' && r.status === 'ACCEPTED' && r.controlTag === tag(r.quoteId, r.versionNo, 3) && validFact(r.fact) &&
    eq(r.decisionId, r.fact.decisionId) && hash(r.decisionDigest) && same(r.fact.evidence, r.request.evidence.reference) &&
    utc(r.recordedAt) && Date.parse(r.recordedAt) >= Date.parse(r.request.evidence.receivedAt) &&
    !!id(r.recordedBy) && !!id(r.useKey) && hash(r.receiptHash)
}
export function matchesReceipt(i: PendingAcceptance, r: Acceptance, head: QuoteReceipt) {
  return matchesAttempt(i, r, head) && accepted(r) && eq(r.recordedBy, head.recoveryScope?.actorId)
}
export function validHistory(r: Acceptance, head: QuoteReceipt, doc: PublicDocument) {
  if (!has(r, 'quoteId', 'versionNo', 'commandKey', 'ifMatch', 'request') || !eq(r.quoteId, head.quoteId) ||
      r.versionNo !== head.versionNo || !id(r.commandKey) || r.ifMatch !== tag(r.quoteId, r.versionNo, 2) ||
      !validInput(r.request, r.quoteId, r.versionNo) || !validPublic(doc, r.quoteId, r.versionNo) || !accepted(r)) return false
  const b = r.request.evidence.basis
  return same(b.document, doc) && b.legal === head.body.legalEntityKey &&
    (head.phase !== 'SEALED' || eq(b.customer, head.body.customer?.id) && doc.currency === head.body.currency &&
      doc.net === head.totals?.net && doc.offerKey === head.body.offerKey)
}
export function validControl(v: QuoteControl, seal: QuoteReceipt) {
  return has(v, 'quoteId', 'versionNo', 'revision', 'status', 'digest', 'net', 'currency', 'eTag') &&
    eq(v.quoteId, seal.quoteId) && v.versionNo === seal.versionNo && Number.isSafeInteger(v.versionNo) && v.versionNo > 0 &&
    revision(v.eTag, v.quoteId, v.versionNo) === v.revision && v.revision > 0 &&
    (v.revision === 1 ? v.status === 'DRAFT' : v.revision === 2 ? ['ISSUED', 'WITHDRAWN'].includes(v.status) :
      ['ACCEPTED', 'REJECTED', 'WITHDRAWN'].includes(v.status)) &&
    seal.phase === 'SEALED' && hash(v.digest) && v.digest === seal.versionDigest &&
    text(v.net) && v.net === seal.totals?.net && text(v.currency) && v.currency === seal.body.currency
}
export function validCommand(i: PendingCommand, head: QuoteReceipt) {
  if (!i || typeof i !== 'object') return false
  if (!('action' in i)) return validPending(i, head)
  if (!has(i, 'root', 'version', 'key', 'tag', 'stamp', 'input', 'status', 'sent', 'action') ||
      !id(i.key) || !text(i.stamp) || i.stamp !== quoteOwner(head) || !eq(i.root, head.quoteId) ||
      i.sent !== true || i.status !== 'UNKNOWN' || !Number.isSafeInteger(i.version) || i.version < 1 ||
      !has(i.input, 'reason') || !text(i.input.reason) || i.input.reason.length > 500 || Object.keys(i.input).length !== 1) return false
  return i.action === 'NEGOTIATE' ? !!revisionOf(i.tag, i.root)
    : i.action === 'WITHDRAW' && [1, 2].includes(revision(i.tag, i.root, i.version))
}
export function matchesCommand(i: PendingCommand, a: Attempt | ActionAttempt, head: QuoteReceipt) {
  if (!validCommand(i, head) || !has(a, 'quoteId', 'versionNo', 'commandKey', 'ifMatch') ||
      !eq(i.root, a.quoteId) || i.version !== a.versionNo || !eq(i.key, a.commandKey) || i.tag !== a.ifMatch) return false
  if ('action' in i) return has(a, 'action', 'reason') && 'action' in a && a.action === i.action &&
      a.request == null && i.input.reason === a.reason
  const action = i.input.evidence.action
  return (action === 'ACCEPT' ? !('action' in a) : has(a, 'action') && 'action' in a && a.action === action && a.reason == null) &&
    matchesAttempt(i, a as Attempt, head)
}
function validAction(r: ActionReceipt) {
  if (!has(r, 'quoteId', 'versionNo', 'commandKey', 'ifMatch', 'action', 'decisionId', 'decisionDigest',
      'controlTag', 'status', 'recordedAt', 'recordedBy') || !id(r.quoteId) || !id(r.commandKey) ||
      !id(r.decisionId) || !id(r.recordedBy) || !utc(r.recordedAt) || !hash(r.decisionDigest) ||
      !Number.isSafeInteger(r.versionNo) || r.versionNo <= 0) return false
  const after = revision(r.controlTag, r.quoteId, r.versionNo)
  if (!after) return false
  if (r.action === 'NEGOTIATE') {
    const prior = revisionOf(r.ifMatch, r.quoteId)
    return r.status === 'DRAFT' && r.request == null && has(r, 'draftTag', 'reason') && text(r.reason) &&
      !!prior && revisionOf(r.draftTag, r.quoteId) === prior + 1
  }
  const before = revision(r.ifMatch, r.quoteId, r.versionNo)
  if (!before || after !== before + 1 || r.draftTag != null) return false
  if (r.action === 'WITHDRAW') return before <= 2 && r.status === 'WITHDRAWN' && r.request == null &&
    has(r, 'reason') && text(r.reason)
  return has(r, 'request') && !!r.request && validInput(r.request, r.quoteId, r.versionNo) &&
    r.request.evidence.action === r.action && r.reason == null && Date.parse(r.recordedAt) >= Date.parse(r.request.evidence.receivedAt) &&
    (r.action === 'REJECT' ? before === 2 && r.status === 'REJECTED'
      : r.action === 'REVOKE_ACCEPTANCE' && before >= 3 && r.status === 'WITHDRAWN')
}
export function matchesOutcome(i: PendingCommand, r: Outcome, head: QuoteReceipt) {
  if (!matchesCommand(i, r, head) || !eq(r.recordedBy, head.recoveryScope?.actorId)) return false
  return 'action' in r ? validAction(r) : !('action' in i) && matchesReceipt(i, r, head)
}
export function validStopHistory(r: ActionReceipt, head: QuoteReceipt, doc?: PublicDocument) {
  if (!validAction(r) || r.action === 'NEGOTIATE' || !eq(r.quoteId, head.quoteId) || r.versionNo !== head.versionNo) return false
  if (r.action === 'WITHDRAW') return true
  const b = r.request!.evidence.basis
  return !!doc && validPublic(doc, r.quoteId, r.versionNo) && same(b.document, doc) &&
    b.legal === head.body.legalEntityKey && (head.phase !== 'SEALED' || eq(b.customer, head.body.customer?.id) &&
      doc.currency === head.body.currency && doc.net === head.totals?.net && doc.offerKey === head.body.offerKey)
}

export function validCurrent(v: AcceptanceCurrent, head: QuoteReceipt, prior?: Acceptance) {
  if (!has(v, 'quoteId', 'versionNo', 'knowledge') || !eq(v.quoteId, head.quoteId) || v.versionNo !== head.versionNo ||
      !Number.isSafeInteger(v.versionNo) || v.versionNo < 1) return false
  if (v.knowledge === 'UNKNOWN') return v.proof == null && v.observedAt == null && v.status == null && v.controlTag == null && v.fact == null
  return v.knowledge === 'KNOWN' && has(v, 'status', 'controlTag', 'fact', 'proof', 'observedAt') &&
    v.status === 'ACCEPTED' && revision(v.controlTag, v.quoteId, v.versionNo) >= 3 && !!v.fact &&
    v.fact.status === 'PROVEN' && revised(v.fact) && (v.fact.revision > 1 || v.controlTag === tag(v.quoteId, v.versionNo, 3)) &&
    hash(v.proof) && utc(v.observedAt) && (!prior || prior.versionNo !== v.versionNo ||
      (v.fact.revision > 1 ? eq(v.fact.decisionId, prior.decisionId) : same(v.fact, prior.fact)) && Date.parse(v.observedAt) >= Date.parse(prior.recordedAt))
}

// 更正保留原决定。修订后的事实可处于未证状态，原接受回执仍严格要求首个 PROVEN。
type RevisedFact = Omit<Fact, 'status'> & { status: 'PROVEN' | 'UNPROVEN' }
type Effect = 'CURRENT_EVIDENCE_ONLY' | 'CURRENT_EFFECT_WITHDRAWN' | 'RESTORED_CURRENT' | 'HISTORICAL_ONLY'
type Assessment = { reference: Reference; quoteId: string; versionNo: number; decisionId: string; decisionDigest: string
  factRevision: number; factDigest: string; finding: 'EVIDENCE_REPLACED' | 'ACCEPTANCE_UNPROVEN'
  evidence: Evidence | null; customerRevocationAsserted: false; reason: string }
export type CorrectionRead = { readId: string; assessment: Assessment; fact: RevisedFact; controlTag: string; factTag: string
  status: string; rootRevision: number; latestSealed: number; stopped: boolean; disputed: boolean; expiresAt: string }
export type CorrectionPlan = { correctionKey: string; planId: string; read: CorrectionRead; commercialEffect: Effect
  canApply: boolean; canRestoreCurrent: boolean; expiresAt: string
  orders: { orderId: string; receiptId: string; allocationId: string; sourceDigest: string }[] }
export type PendingCorrection = { stamp: string; root: string; key: string; input: CorrectionPlan; sent: true }
type CorrectionAttempt = { quoteId: string; commandKey: string; ifMatch: string; factIfMatch: string; request: CorrectionPlan }
export type CorrectionReceipt = CorrectionAttempt & { versionNo: number; fact: RevisedFact; rootRevision: number
  commercialEffect: Effect; controlTag: string; status: string; customerRevocationAsserted: false
  eventId: string; recordedAt: string; recordedBy: string; digest: string }
export type CorrectionCheck = CorrectionAttempt & { knowledge: string; result?: CorrectionReceipt | null; reason?: string | null }
export const effects = { CURRENT_EVIDENCE_ONLY: '只换证据，当前接受不变', CURRENT_EFFECT_WITHDRAWN: '证据未证，撤下当前效力',
  RESTORED_CURRENT: '有据恢复当前接受', HISTORICAL_ONLY: '仅更正历史，不恢复当前接受' }
const positive = (n: number) => Number.isSafeInteger(n) && n > 0
function revised(f: RevisedFact) {
  return has(f, 'decisionId', 'revision', 'status', 'evidence', 'digest') && !!id(f.decisionId) && positive(f.revision) &&
    (f.status === 'PROVEN' || f.status === 'UNPROVEN' && f.revision > 1) && reference(f.evidence) && hash(f.digest)
}
export function validAssessment(r: CorrectionRead, head: QuoteReceipt, n: number, decision: string, assessment: string) {
  if (!has(r, 'readId', 'assessment', 'fact', 'controlTag', 'factTag', 'status', 'rootRevision', 'latestSealed',
    'stopped', 'disputed', 'expiresAt') || !id(r.readId) || !utc(r.expiresAt) || !positive(r.rootRevision) ||
    !positive(n) || !positive(r.latestSealed) || r.latestSealed < n || typeof r.stopped !== 'boolean' ||
    typeof r.disputed !== 'boolean' || !revised(r.fact) || !eq(decision, r.fact.decisionId) ||
    revision(r.controlTag, head.quoteId, n) < 3 || !['ACCEPTED', 'WITHDRAWN', 'REJECTED'].includes(r.status) ||
    r.factTag !== '"QTN-ACCEPTANCE-FACT:' + id(decision) + ':' + r.fact.revision + '"') return false
  const a = r.assessment
  return has(a, 'reference', 'quoteId', 'versionNo', 'decisionId', 'decisionDigest', 'factRevision', 'factDigest',
    'finding', 'customerRevocationAsserted', 'reason') && has(a.reference, 'owner', 'purpose', 'id', 'version', 'digest') &&
    a.reference.owner === 'AcceptanceFactOwner' && a.reference.purpose === 'CORRECTION' && eq(a.reference.id, assessment) &&
    text(a.reference.version) && hash(a.reference.digest) && eq(a.quoteId, head.quoteId) && a.versionNo === n &&
    eq(a.decisionId, decision) && hash(a.decisionDigest) && a.factRevision === r.fact.revision && a.factDigest === r.fact.digest &&
    a.customerRevocationAsserted === false && text(a.reason) && (a.finding === 'ACCEPTANCE_UNPROVEN' && a.evidence == null ||
      a.finding === 'EVIDENCE_REPLACED' && !!a.evidence && a.evidence.action === 'ACCEPT' && validEvidence(a.evidence, a.quoteId, n))
}
export function validCorrection(p: CorrectionPlan, head: QuoteReceipt, original: CorrectionRead, key: string) {
  const a = original?.assessment
  if (!a || !validAssessment(original, head, a.versionNo, a.decisionId, a.reference?.id) ||
      !has(p, 'correctionKey', 'planId', 'read', 'commercialEffect', 'canApply', 'canRestoreCurrent', 'orders', 'expiresAt') ||
      !validAssessment(p.read, head, a.versionNo, a.decisionId, a.reference.id) || !same(original, p.read) ||
      !eq(p.correctionKey, key) || !id(p.planId) || !utc(p.expiresAt) || Date.parse(p.expiresAt) > Date.parse(original.expiresAt) ||
      p.canApply !== true || !Object.hasOwn(effects, p.commercialEffect) || p.canRestoreCurrent !== (p.commercialEffect === 'RESTORED_CURRENT') ||
      !Array.isArray(p.orders) || new Set(p.orders.map(o => id(o?.orderId))).size !== p.orders.length ||
      !p.orders.every(o => has(o, 'orderId', 'receiptId', 'allocationId', 'sourceDigest') && !!id(o.orderId) &&
        !!id(o.receiptId) && !!id(o.allocationId) && hash(o.sourceDigest))) return false
  if (p.commercialEffect === 'HISTORICAL_ONLY') return true
  if (original.disputed || original.stopped || original.latestSealed !== a.versionNo) return false
  return p.commercialEffect === 'CURRENT_EFFECT_WITHDRAWN' ? original.status === 'ACCEPTED' && a.finding === 'ACCEPTANCE_UNPROVEN'
    : a.finding === 'EVIDENCE_REPLACED' && original.status === (p.canRestoreCurrent ? 'WITHDRAWN' : 'ACCEPTED')
}
export function validPendingCorrection(i: PendingCorrection, head: QuoteReceipt) {
  return has(i, 'stamp', 'root', 'key', 'input', 'sent') && i.sent === true && eq(i.root, head.quoteId) &&
    text(i.stamp) && i.stamp === quoteOwner(head) && validCorrection(i.input, head, i.input.read, i.key)
}
export function correctionMatches(i: PendingCorrection, r: CorrectionAttempt, head: QuoteReceipt) {
  return validPendingCorrection(i, head) && has(r, 'quoteId', 'commandKey', 'ifMatch', 'factIfMatch', 'request') &&
    eq(i.root, r.quoteId) && eq(i.key, r.commandKey) && r.ifMatch === i.input.read.controlTag && r.factIfMatch === i.input.read.factTag &&
    validCorrection(r.request, head, i.input.read, i.key) && same(i.input, r.request)
}
export function correctionResult(i: PendingCorrection, r: CorrectionReceipt, head: QuoteReceipt) {
  if (!correctionMatches(i, r, head) || !has(r, 'versionNo', 'fact', 'rootRevision', 'commercialEffect', 'controlTag', 'status',
    'customerRevocationAsserted', 'eventId', 'recordedAt', 'recordedBy', 'digest') || !revised(r.fact)) return false
  const before = i.input.read
  const a = before.assessment
  const after = i.input.canRestoreCurrent ? 'ACCEPTED' : i.input.commercialEffect === 'CURRENT_EFFECT_WITHDRAWN' ? 'WITHDRAWN' : before.status
  return r.versionNo === a.versionNo && eq(r.fact.decisionId, a.decisionId) && r.rootRevision === before.rootRevision + 1 &&
    r.fact.revision === a.factRevision + 1 && r.fact.status === (a.evidence ? 'PROVEN' : 'UNPROVEN') &&
    same(r.fact.evidence, a.evidence?.reference ?? before.fact.evidence) && r.commercialEffect === i.input.commercialEffect &&
    r.status === after && r.controlTag === tag(r.quoteId, r.versionNo, revision(before.controlTag, r.quoteId, r.versionNo) +
      (before.status === after ? 0 : 1)) && r.customerRevocationAsserted === false && !!id(r.eventId) && utc(r.recordedAt) &&
    eq(r.recordedBy, head.recoveryScope?.actorId) && hash(r.digest)
}
