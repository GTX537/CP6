import { calculationUuid, type CalculationHead, type CalculationRun } from './estimateCalculationRecovery'

type Run = CalculationRun['reference']
type Ref = { estimateId: string; versionNo: number; digest: string }
type Binding = { bindingId: string; digest: string }
type Plan = { planId: string; digest: string; expiresAt: string }
export type Preview = {
  estimateId: string; draftRevision: number; run: Run; plan: Plan; model: CalculationHead['model']
  requiredAssumptionAcknowledgements: Binding[]
  disclosure: { digest: string; declaredMaterialIdentityIds: string[]; excludedMaterialIds: string[]
    manualUsageLineIds: string[]; unresolvedFields: { path: string; reason: string }[] }
}
export type Summary = { reference: Ref; purposeNote: string; state: string; controlRevision: number; etag: string }
export type VersionIntent = {
  identityStamp: string; estimateId: string; commandKey: string; etag: string
} & ({ operation: 'SEAL'; run: Run; body: { expectedDraftRevision: number; plan: Plan;
  acknowledgedAssumptions: Binding[]; acknowledgedDisclosureDigest: string; reason: string } } |
  { operation: 'WITHDRAW'; body: { action: 'WITHDRAW'; version: Ref; expectedControlRevision: number; reason: string } })
export type Receipt = { version: Ref; outcome: 'APPLIED' | 'NO_CHANGE'; operation: 'SEAL' | 'WITHDRAW' }

type Row = Record<string, unknown>
function fields(value: unknown, ...names: string[]): value is Row {
  return !!value && typeof value === 'object' && !Array.isArray(value) &&
    names.every(name => Object.hasOwn(value, name) && (value as Row)[name] != null)
}
const valid = (s: unknown): s is string => typeof s === 'string' && !!s.trim()
const digest = (s: unknown) => valid(s) && /^[0-9a-f]{64}$/.test(s)
const positive = (n: unknown) => typeof n === 'number' && Number.isSafeInteger(n) && n > 0
const sameId = (a: unknown, b: unknown) => !!calculationUuid(a) && calculationUuid(a) === calculationUuid(b)
function version(v: unknown, id: string): v is Ref {
  return fields(v, 'estimateId', 'versionNo', 'digest') && sameId(v.estimateId, id) && positive(v.versionNo) && digest(v.digest)
}
function validPlan(p: unknown): p is Plan {
  return fields(p, 'planId', 'digest', 'expiresAt') && !!calculationUuid(p.planId) && digest(p.digest) &&
    valid(p.expiresAt) && Number.isFinite(Date.parse(p.expiresAt))
}
function sameRun(a: unknown, b: unknown) {
  const keys = ['runId', 'runNo', 'inputDigest', 'resultDigest']
  return fields(a, ...keys) && fields(b, ...keys) && sameId(a.runId, b.runId) && positive(a.runNo) &&
    a.runNo === b.runNo && digest(a.inputDigest) && a.inputDigest === b.inputDigest &&
    digest(a.resultDigest) && a.resultDigest === b.resultDigest
}
function bindings(value: unknown): value is Binding[] {
  return Array.isArray(value) && value.every(x => fields(x,'bindingId','digest') && calculationUuid(x.bindingId) && digest(x.digest)) &&
    new Set(value.map(x => calculationUuid(x.bindingId))).size === value.length
}
function controlTag(v: Ref, revision: number) {
  return `"EST-CONTROL:${calculationUuid(v.estimateId)}:${v.versionNo}:${revision}"`
}
export function summaries(data: unknown, id: string): data is { items: Summary[] } {
  return fields(data,'items') && Array.isArray(data.items) && data.items.every((x: Summary) =>
    fields(x,'reference','purposeNote','state','controlRevision','etag') && version(x.reference,id) &&
    valid(x.purposeNote) && positive(x.controlRevision) && x.etag === controlTag(x.reference,x.controlRevision) &&
    ['AVAILABLE','WITHDRAWN'].includes(x.state))
}
export function matchesPreview(p: unknown, h: CalculationHead, r: CalculationRun): p is Preview {
  const model = ['schemaVersion','profile','profileRevision','formulaVersion','formulaDigest']
  if (!fields(p,'estimateId','draftRevision','run','model','plan','disclosure','requiredAssumptionAcknowledgements','canApply') ||
      !fields(h,'estimateId','draftRevision','model') || !fields(r,'reference','result') || p.canApply !== true ||
      !sameId(h.estimateId,p.estimateId) || !positive(p.draftRevision) || h.draftRevision !== p.draftRevision ||
      !sameRun(p.run,r.reference) || !validPlan(p.plan) || !bindings(p.requiredAssumptionAcknowledgements) ||
      !fields(p.model,...model) || !fields(h.model,...model)) return false
  const m = p.model
  const d = p.disclosure
  const expected = r.result.assumptions.map(x => x.binding)
  return bindings(expected) && p.requiredAssumptionAcknowledgements.length === expected.length &&
    p.requiredAssumptionAcknowledgements.every(b => expected.some(e => sameId(b.bindingId,e.bindingId) && b.digest === e.digest)) &&
    model.every(k => valid(m[k]) && m[k] === (h.model as Row)[k]) && digest(m.formulaDigest) &&
    fields(d,'digest','declaredMaterialIdentityIds','excludedMaterialIds','manualUsageLineIds','unresolvedFields') &&
    digest(d.digest) && [d.declaredMaterialIdentityIds,d.excludedMaterialIds,d.manualUsageLineIds]
      .every(a => Array.isArray(a) && a.every(calculationUuid)) &&
    Array.isArray(d.unresolvedFields) && d.unresolvedFields.every(f => fields(f,'path','reason') && valid(f.path) && valid(f.reason))
}
export function versionIntent(i: unknown, id: string, stamp: string): i is VersionIntent {
  if (!fields(i,'identityStamp','estimateId','commandKey','etag','operation','body') || !valid(stamp) ||
    i.identityStamp !== stamp || !sameId(i.estimateId,id) || !calculationUuid(i.commandKey) ||
    !fields(i.body,'reason') || !valid(i.body.reason)) return false
  const b = i.body
  if (i.operation === 'WITHDRAW') return fields(b,'version','action','expectedControlRevision') && version(b.version,id) &&
    b.action === 'WITHDRAW' && positive(b.expectedControlRevision) && i.etag === controlTag(b.version, Number(b.expectedControlRevision))
  return i.operation === 'SEAL' && fields(i,'run') && sameRun(i.run,i.run) &&
    fields(b,'expectedDraftRevision','plan','acknowledgedAssumptions','acknowledgedDisclosureDigest') &&
    positive(b.expectedDraftRevision) && validPlan(b.plan) && bindings(b.acknowledgedAssumptions) &&
    digest(b.acknowledgedDisclosureDigest) && i.etag === `"EST-DRAFT:${calculationUuid(id)}:${b.expectedDraftRevision}"`
}
export function matchesVersionReceipt(r: unknown, i: VersionIntent): r is Receipt {
  if (!versionIntent(i,i.estimateId,i.identityStamp) ||
    !fields(r,'operation','estimateId','commandKey','version','control','receiptHash','outcome') ||
    !sameId(i.commandKey,r.commandKey) || !sameId(i.estimateId,r.estimateId) || r.operation !== i.operation ||
    !digest(r.receiptHash) || !version(r.version,i.estimateId) || !['NO_CHANGE','APPLIED'].includes(String(r.outcome)) ||
    !fields(r.control,'version','controlRevision','etag','state') || !version(r.control.version,i.estimateId) ||
    r.control.version.digest !== r.version.digest || r.control.version.versionNo !== r.version.versionNo ||
    !positive(r.control.controlRevision) || r.control.etag !== controlTag(r.version,Number(r.control.controlRevision))) return false
  if (i.operation === 'WITHDRAW') return r.version.digest === i.body.version.digest &&
    r.version.versionNo === i.body.version.versionNo && r.control.state === 'WITHDRAWN' &&
    r.control.controlRevision === i.body.expectedControlRevision + (r.outcome === 'APPLIED' ? 1 : 0)
  return fields(r,'run','draftRevision','planDigest','disclosureDigest') && sameRun(i.run,r.run) &&
    r.draftRevision === i.body.expectedDraftRevision && r.planDigest === i.body.plan.digest &&
    r.disclosureDigest === i.body.acknowledgedDisclosureDigest && (r.outcome === 'NO_CHANGE'
      ? ['AVAILABLE','WITHDRAWN'].includes(String(r.control.state)) : r.control.state === 'AVAILABLE' && r.control.controlRevision === 1)
}
