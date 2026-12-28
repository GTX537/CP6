import { id, revisionOf } from './formalQuoteChecks'
import { ref } from 'vue'
import { identityStamp as readIdentity } from '@/auth/identity'
import type { QuoteReceipt } from './formalQuoteContract'

// 仅采用本次已核权报价回包的身份。会话戳只作在途校验，不作为跨登录地址。
export function quoteOwner(head: QuoteReceipt) {
  const s = head.recoveryScope
  if (!s || !has(s, 'tenantId', 'environmentId', 'actorId', 'impersonatorId')) return ''
  const parts = [id(s.tenantId), id(s.environmentId), id(s.actorId),
    s.impersonatorId === 'SELF' ? 'SELF' : id(s.impersonatorId)]
  return parts.every(Boolean) ? parts.join('/') : ''
}
export const previewPrefix = (owner: string, root: string) => 'cp6.quote.preview.v2/' + owner + '/' + root + '/'

export function previousPreviews(head: QuoteReceipt, owner: string) {
  const root = id(head.quoteId)
  if (!root || !owner || !Number.isSafeInteger(head.versionNo) || head.versionNo < 1) return []
  const prefix = previewPrefix(owner, root)
  const versions: number[] = []
  for (let index = 0; index < localStorage.length; index++) {
    const address = localStorage.key(index)
    if (!address?.startsWith(prefix)) continue
    const version = Number(address.slice(prefix.length))
    if (Number.isSafeInteger(version) && version > 0 && address === prefix + version &&
        (version < head.versionNo || version === head.versionNo && head.phase !== 'SEALED')) versions.push(version)
  }
  return versions.sort((a, b) => b - a)
}

// 身份读取本身就会访问浏览器存储。阻断后须重新挂载，不沿用上次读到的身份。
export function useQuoteIdentity() {
  const blocked = ref(false)
  function identityStamp() {
    if (blocked.value) return ''
    try { return readIdentity() }
    catch (error) {
      if (!(error instanceof DOMException) || !['SecurityError', 'QuotaExceededError'].includes(error.name)) throw error
      blocked.value = true
      return ''
    }
  }
  return { blocked, identityStamp }
}

export type Template = { templateId: string; version: string; locale: string; templateDigest: string }
export type PreviewInput = { template: Template; previousPlanId?: string | null; submitEstimate: boolean }
type Target = { quoteId: string; versionNo: number; controlTag: string }
export type Preview = Target & { commandKey: string; request: PreviewInput; planId: string
  documentType: string; byteLength: number; sha256: string; expiresAt: string }
export type Catalog = Target & { ifMatch: string; templates: Template[]; previousPlanId?: string | null; latest?: Preview | null }
export type Pending = Target & { stamp: string; key: string; input: PreviewInput; sent: true; status: 'UNKNOWN' }
type Attempt = Target & { commandKey: string; request: PreviewInput }
export type Answer = { knowledge: string; plan?: Preview | null; reason?: string | null; attempt?: Attempt | null }

const has = (v: object, ...names: string[]) => !!v && names.every(k =>
  Object.hasOwn(v, k) && Reflect.get(v, k) != null && Reflect.get(v, k) !== '')
const text = (v: unknown) => typeof v === 'string' && v.length <= 128 && !!v.trim() && v === v.trim()
const hash = (v: unknown) => typeof v === 'string' && /^[a-f0-9]{64}$/.test(v)
const validId = (a: unknown, b: unknown) => !!id(a) && id(a) === id(b)
export const samePrevious = (a: unknown, b: unknown) => a == null && b == null || validId(a, b)
function validTarget(v: Target, root: string, number: number) {
  if (!has(v, 'quoteId', 'versionNo', 'controlTag') || !validId(v.quoteId, root) ||
      v.versionNo !== number || !Number.isSafeInteger(number) || number <= 0 || typeof v.controlTag !== 'string') return false
  const rev = Number(v.controlTag.split(':').at(-1)?.slice(0, -1))
  return Number.isSafeInteger(rev) && rev > 0 && v.controlTag === '"QTN-CONTROL:' + id(root) + ':' + number + ':' + rev + '"'
}
function validTemplate(t: Template) {
  return has(t, 'templateId', 'version', 'locale', 'templateDigest') && text(t.templateId) && text(t.version)
    && t.locale === 'zh-CN' && hash(t.templateDigest)
}
export function sameTemplate(a: Template, b: Template) {
  return validTemplate(a) && validTemplate(b) && a.templateId === b.templateId && a.version === b.version
    && a.locale === b.locale && a.templateDigest === b.templateDigest
}
function validInput(v: PreviewInput) {
  return has(v, 'template', 'submitEstimate') && v.submitEstimate === false && validTemplate(v.template)
    && (v.previousPlanId == null || !!id(v.previousPlanId))
}
export function validPending(v: Pending, stamp: string, root: string, number: number) {
  return validTarget(v, root, number) && has(v, 'stamp', 'key', 'input', 'sent', 'status')
    && !!stamp && v.stamp === stamp && !!id(v.key) && validInput(v.input) && v.sent === true && v.status === 'UNKNOWN'
}
function validPlan(p: Preview, target: Target) {
  return validTarget(p, target.quoteId, target.versionNo) && p.controlTag === target.controlTag &&
    has(p, 'commandKey', 'request', 'planId', 'documentType', 'byteLength', 'sha256', 'expiresAt') &&
    !!id(p.commandKey) && !!id(p.planId) && validInput(p.request) && !validId(p.planId, p.request.previousPlanId)
    && p.documentType === 'QUOTATION' && Number.isSafeInteger(p.byteLength) && p.byteLength > 0 && p.byteLength <= 2147483647
    && hash(p.sha256) && typeof p.expiresAt === 'string' && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d{1,7})?(Z|\+00:00)$/.test(p.expiresAt)
    && Number.isFinite(Date.parse(p.expiresAt)) && new Date(p.expiresAt).toISOString().slice(0, 10) === p.expiresAt.slice(0, 10)
}
export function accepts(i: Pending, a: Answer, stamp: string, root: string, number: number) {
  const p = a?.plan
  if (!validPending(i, stamp, root, number) || !has(a, 'knowledge', 'plan') || a.reason != null || a.attempt != null ||
      !p || !validPlan(p, i) || !validId(p.commandKey, i.key) ||
      !sameTemplate(p.request.template, i.input.template) || !samePrevious(p.request.previousPlanId, i.input.previousPlanId)) return false
  return a.knowledge === 'REGISTERED' && Date.parse(p.expiresAt) > Date.now() ||
    a.knowledge === 'EXPIRED' && Date.parse(p.expiresAt) <= Date.now()
}
export function matchesAttempt(i: Pending, a: Answer) {
  const attempt = a?.attempt
  return has(a, 'knowledge', 'attempt') && a.plan == null && !!attempt &&
    validTarget(attempt, i.quoteId, i.versionNo) && attempt.controlTag === i.controlTag &&
    has(attempt, 'commandKey', 'request') && validId(attempt.commandKey, i.key) &&
    validInput(i.input) && validInput(attempt.request) && sameTemplate(attempt.request.template, i.input.template)
    && samePrevious(attempt.request.previousPlanId, i.input.previousPlanId) &&
    (a.knowledge === 'NOT_OBSERVED' && a.reason == null ||
      a.knowledge === 'REJECTED' && has(a, 'reason') && text(a.reason) && a.reason !== 'COMMAND_KEY_REUSED' ||
      a.knowledge === 'CONFLICT' && has(a, 'reason') && a.reason === 'COMMAND_KEY_REUSED')
}
export function validCatalog(c: Catalog, root: string, number: number, tag: string) {
  return validTarget(c, root, number) && has(c, 'ifMatch', 'templates') && c.ifMatch === tag && !!revisionOf(tag, root)
    && Array.isArray(c.templates) && c.templates.every(validTemplate)
    && new Set(c.templates.map(t => JSON.stringify([t.templateId, t.version, t.locale]))).size === c.templates.length
    && (c.previousPlanId == null || !!id(c.previousPlanId)) && (c.latest == null ||
      validPlan(c.latest, c) && validId(c.latest.planId, c.previousPlanId) && Date.parse(c.latest.expiresAt) > Date.now()
      && c.templates.some(t => sameTemplate(t, c.latest!.request.template)))
}
