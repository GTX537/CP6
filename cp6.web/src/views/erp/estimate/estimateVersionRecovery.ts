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
export type VersionAttempt = VersionIntent & {
  phase: 'UNKNOWN' | 'ROLLED_BACK' | 'RETRYABLE' | 'REJECTED'
  bodyDigest: string; sentAt: number
}
export type VersionResponse = { code: number; data: unknown; versionIntentDigest?: unknown }

// 只共享当前页实际发出的这一次请求。刷新丢失 Promise 时，持久化的 UNKNOWN 仍然只能查回。
const pending = new Map<string, Promise<VersionResponse>>()
export function pendingWrite(i: VersionIntent) { return pending.get(JSON.stringify(i)) }
export function sendVersionWrite(i: VersionAttempt, send: () => Promise<VersionResponse>) {
  const key = JSON.stringify(i)
  const job = send().finally(() => pending.delete(key))
  pending.set(key, job)
  return job
}

async function sha256(text: string) {
  const bytes = new TextEncoder().encode(text)
  const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))
  return Array.from(hash, b => b.toString(16).padStart(2,'0')).join('')
}

export function versionBodyDigest(i: VersionIntent) {
  return sha256(JSON.stringify(i.body))
}

// 对齐 CommercialCanonicalV1。版本 DTO 仅含字符串、安全整数、数组和对象，
// UUID 按 Guid 值写出，属性按序号排序，确认数组保留原顺序。
function canonicalDigest(domain: string, data: object) {
  const json = JSON.stringify(data, (name, value: unknown) => {
    if (name === 'estimateId' || name === 'bindingId' || name === 'planId') return calculationUuid(value)
    if (!value || typeof value !== 'object' || Array.isArray(value)) return value
    return Object.fromEntries(Object.keys(value).sort().map(key => [key,(value as Row)[key]]))
  })
  return sha256(domain + '\n' + json)
}

export async function verifyVersionQuery(response: VersionResponse, i: VersionIntent) {
  if ('bodyDigest' in i && i.bodyDigest !== await versionBodyDigest(i)) return 'UNKNOWN'
  const r = response.data
  if (confirmsNoEffect(r,i)) return 'ROLLED_BACK'
  if (!fields(response,'versionIntentDigest') || !digest(response.versionIntentDigest) ||
      !fields(r,'commandKey','operation','estimateId','receiptHash') || !sameId(r.commandKey,i.commandKey) ||
      !calculationUuid(r.estimateId) || !digest(r.receiptHash) || (r.operation !== 'SEAL' && r.operation !== 'WITHDRAW')) return 'UNKNOWN'
  const hash = await canonicalDigest('EST-VERSION-COMMAND-2',i.body)
  const proof = await canonicalDigest('EST-VERSION-RECOVERY-2',{
    commandKey: calculationUuid(i.commandKey), operation: i.operation, id: calculationUuid(i.estimateId),
    number: i.operation === 'WITHDRAW' ? i.body.version.versionNo : null, etag: i.etag, hash,
  })
  return proof === response.versionIntentDigest ? 'MATCH' : 'REJECTED'
}

// 仅在归档失败时保留原槽快照。重挂或多个观察者共享同一次拒绝，其他命令不能继承它。
const unarchived = new Map<string,string>()
export function discardVersionSlot(slot: string) {
  unarchived.delete(slot)
  sessionStorage.removeItem(slot)
}
export function needsArchive(slot: string, i: VersionIntent) {
  return unarchived.get(slot) === JSON.stringify(i)
}
export function exchangeVersion(slot: string, previous: VersionIntent | undefined, next?: VersionIntent) {
  const saved = sessionStorage.getItem(slot)
  if (saved !== (previous ? JSON.stringify(previous) : null)) return false
  if (saved && unarchived.get(slot) === saved && attemptPhase(next) !== 'REJECTED') return false
  if (next) {
    sessionStorage.setItem(slot,JSON.stringify(next))
    unarchived.delete(slot)
  } else discardVersionSlot(slot)
  return true
}
export function archiveRejection(slot: string, i: VersionIntent, retry = false) {
  if (!retry && needsArchive(slot,i)) return 'PENDING'
  try {
    if (exchangeVersion(slot,i,{ ...i, phase: 'REJECTED' } as VersionAttempt)) return 'SAVED'
    if (needsArchive(slot,i)) unarchived.delete(slot)
    return 'STALE'
  } catch {
    unarchived.set(slot,JSON.stringify(i))
    return 'PENDING'
  }
}

// 旧记录无阶段标记，只能查询。缺时间或摘要的状态不能作为发起写入的依据。
export function attemptPhase(i: unknown): VersionAttempt['phase'] {
  if (fields(i,'phase') && i.phase === 'REJECTED') return 'REJECTED'
  if (fields(i,'phase','bodyDigest','sentAt') && digest(i.bodyDigest) && positive(i.sentAt) &&
    (i.phase === 'ROLLED_BACK' || i.phase === 'RETRYABLE')) return i.phase
  return 'UNKNOWN'
}

export function confirmsNoEffect(data: unknown, i: VersionIntent & { bodyDigest?: string; sentAt?: number }) {
  return fields(i,'bodyDigest','sentAt') && digest(i.bodyDigest) && positive(i.sentAt) &&
    fields(data,'commandKey','estimateId','operation','etag','bodyDigest','state','noEffectProven') &&
    data.noEffectProven === true && (data.state === 'ROLLED_BACK' || data.state === 'NOT_COMMITTED') &&
    sameId(data.commandKey,i.commandKey) && sameId(data.estimateId,i.estimateId) &&
    data.operation === i.operation && data.etag === i.etag && data.bodyDigest === i.bodyDigest
}

// 仅解释写请求本身的 Owner 错误。查询失败只说明查询未完成。
export function versionRefusal(status: number | undefined, code: unknown) {
  if (status === 409 && code === 'KEY_REUSED_WITH_DIFFERENT_INTENT') return 'REJECTED'
  if ((status === 503 || status === 409) && code === 'TECHNICAL_RETRY') return 'ROLLED_BACK'
  if ((status === 409 || status === 503) && (code === 'LOCK_BUSY' || code === 'RETRYABLE' || code === 'OWNER_PAUSED'))
    return 'RETRYABLE'
  if (code === 'COMMIT_UNKNOWN') return 'UNKNOWN'
  if (status && [400,412,422,428].includes(status)) return 'INVALID'
  return 'UNKNOWN'
}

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
