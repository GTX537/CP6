import type { QuoteReceipt, Reference } from './formalQuoteContract'
import { id, same } from './formalQuoteChecks'
import { quoteOwner, validPublic, type PublicDocument } from './quoteDocument'

type Evidence = {
  reference: Reference
  basis: { legal: string; customer: string; document: PublicDocument; commercialContentDigest: string }
  customerActor: string; action: 'ACCEPT'; coverage: 'WHOLE_VERSION'; amended: false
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
export type AcceptanceCheck = {
  knowledge: 'REGISTERED' | 'NOT_OBSERVED' | 'CONFLICT' | 'REJECTED'; result?: Acceptance | null
  reason?: string | null; attempt?: Attempt | null
}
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
function reference(r: Reference) {
  return has(r, 'id', 'owner', 'version', 'digest', 'purpose') && !!id(r.id) && r.owner === 'CustomerEvidenceOwner' &&
    r.purpose === 'ACCEPT' && text(r.version) && hash(r.digest)
}
function validEvidence(e: Evidence, root: string, version: number) {
  if (!has(e, 'reference', 'basis', 'customerActor', 'action', 'coverage', 'amended', 'occurredAt', 'receivedAt') ||
      !reference(e.reference) || !id(e.customerActor) || e.action !== 'ACCEPT' || e.coverage !== 'WHOLE_VERSION' ||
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
    (v.mappingRenewalId == null || !!id(v.mappingRenewalId))
}
export function validRead(read: EvidenceRead, head: QuoteReceipt, doc: PublicDocument, selected: string) {
  if (!has(read, 'evidence', 'controlTag', 'expiresAt', 'proof') || !text(read.proof) || !utc(read.expiresAt) ||
      read.controlTag !== tag(head.quoteId, head.versionNo, 2) || !validEvidence(read.evidence, head.quoteId, head.versionNo) ||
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
    Number.isSafeInteger(i.version) && i.version > 0 && i.tag === tag(i.root, i.version, 2) && validInput(i.input, i.root, i.version)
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
    r.status === 'ACCEPTED' && r.controlTag === tag(r.quoteId, r.versionNo, 3) && validFact(r.fact) &&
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
export function validCurrent(v: AcceptanceCurrent, head: QuoteReceipt, prior?: Acceptance) {
  if (!has(v, 'quoteId', 'versionNo', 'knowledge') || !eq(v.quoteId, head.quoteId) || v.versionNo !== head.versionNo ||
      !Number.isSafeInteger(v.versionNo) || v.versionNo < 1) return false
  if (v.knowledge === 'UNKNOWN') return v.proof == null && v.observedAt == null && v.status == null && v.controlTag == null && v.fact == null
  return v.knowledge === 'KNOWN' && has(v, 'status', 'controlTag', 'fact', 'proof', 'observedAt') &&
    v.status === 'ACCEPTED' && v.controlTag === tag(v.quoteId, v.versionNo, 3) && !!v.fact && validFact(v.fact) &&
    hash(v.proof) && utc(v.observedAt) && (!prior || prior.versionNo !== v.versionNo ||
      same(v.fact, prior.fact) && Date.parse(v.observedAt) >= Date.parse(prior.recordedAt))
}
