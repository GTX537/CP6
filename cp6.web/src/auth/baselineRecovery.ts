import { baselineApi, type BaselineScope, type BaselineOperation, type BaselineView, type FreezeCancellation, type FreezeResult, type SuccessorResult, type ReleaseReceipt } from '@/api/plm/engineeringBaselines'
import type { EngineeringEnvelope } from '@/api/plm/engineeringProducts'
import { definitiveRejection } from './definitiveRejection'
import { identityStamp, requireIdentity } from './identity'
export interface PendingBaseline { operationId: string; action: 'FREEZE' | 'SUCCESSOR' | 'RELEASE'; parentId: string; cancelOperationId?: string; evidenceMode?: string }
export class BaselineRejection extends Error {
  constructor(readonly response: { status: number }, cancel: boolean) {
    super(cancel ? '取消请求已被拒绝，将继续查询原冻结操作。' : '原操作已被拒绝。')
  }
}
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i, hash = /^[0-9a-f]{64}$/
export function baselineStorageKey(s: BaselineScope) {
  if (![s.environmentId, s.tenantId, s.actorId].every(x => uuid.test(x)) || !['REAL', 'DEMO'].includes(s.evidenceMode)) throw new Error('无法确认当前用户和租户。')
  return `cp6_engineering_baseline_operation_v1:${s.environmentId.toLowerCase()}:${s.tenantId.toLowerCase()}:${s.actorId.toLowerCase()}`
}
export function baselineResponse<T>(r: EngineeringEnvelope<T>) { if (r?.code !== 0 || r.data == null) throw new Error('无法确认原操作结果。'); return r.data }
export function pendingBaseline(s: BaselineScope): PendingBaseline | null {
  const raw = localStorage.getItem(baselineStorageKey(s)); if (raw === null) return null
  const p = JSON.parse(raw) as PendingBaseline
  if (!p || !uuid.test(p.operationId) || !uuid.test(p.parentId) || !['FREEZE', 'SUCCESSOR', 'RELEASE'].includes(p.action)
    || p.evidenceMode !== undefined && p.evidenceMode !== s.evidenceMode
    || p.cancelOperationId !== undefined && (p.action !== 'FREEZE' || !uuid.test(p.cancelOperationId) || p.cancelOperationId === p.operationId)) throw new Error('原操作记录异常，请保留记录。')
  return p
}
async function exclusive<T>(s: BaselineScope, guard: () => void, body: (check: () => void) => Promise<T>) {
  if (!navigator.locks?.request) throw new Error('此浏览器不能安全协调多个页面，暂不能提交。')
  const stamp = identityStamp(), channel = baselineStorageKey(s)
  return navigator.locks.request(channel, { mode: 'exclusive', ifAvailable: true }, async lock => {
    if (!lock) throw new Error('另一页面正在处理，请稍后查询原操作。')
    const check = () => { requireIdentity(stamp); guard() }
    check(); const current = baselineResponse(await baselineApi.scope()); check()
    if (baselineStorageKey(current) !== channel || current.evidenceMode !== s.evidenceMode) throw new Error('身份已改变，请重新载入。')
    return body(check)
  })
}
function native(v: any, owner: string) { return v?.owner === owner && uuid.test(v.id) && /^[1-9][0-9]*$/.test(v.version) && hash.test(v.digest) }
function validateOperation(p: PendingBaseline, v: BaselineOperation) {
  const r = v?.result
  if (v?.operationId !== p.operationId || !['COMMITTED', 'CLOSED', 'UNKNOWN'].includes(v.state) || (v.state === 'COMMITTED' ? !r || r.operationId !== p.operationId : r != null)) throw new Error('返回结果与原操作不一致。')
  if (v.state === 'COMMITTED') {
    if (p.action === 'FREEZE') { const f = r as FreezeResult; if (f.state !== 'ACCEPTED' || !native(f.baseline, 'Main.Plm.EngineeringBaseline.v1') || !uuid.test(f.originalOperationId) || !uuid.test(f.resultIntentId) || !hash.test(f.technicalManifestDigest)) throw new Error('冻结原结果不完整。') }
    else if (p.action === 'RELEASE') {
      const receipt = r as ReleaseReceipt
      if (!native(receipt.baseline, 'Main.Plm.EngineeringBaseline.v1') || receipt.baseline.id !== p.parentId || !hash.test(receipt.dispatchDigest)) throw new Error('发布委托回执与原基线不一致。')
    }
    else { const f = r as SuccessorResult; if (!native(f.parentBaseline, 'Main.Plm.EngineeringBaseline.v1') || f.parentBaseline.id !== p.parentId || !native(f.revision, 'Main.Plm.EngineeringRevision.v1') || !native(f.candidate, 'Main.Plm.EngineeringCandidateDraft.v1') || !uuid.test(f.etag)) throw new Error('后继原结果不完整。') }
  }
}
function requirePending(s: BaselineScope, p: PendingBaseline, check: () => void) {
  check()
  if (JSON.stringify(pendingBaseline(s)) !== JSON.stringify(p)) throw new Error('原操作记录已变化。')
}
function finish(s: BaselineScope, p: PendingBaseline, v: BaselineOperation, check: () => void) {
  requirePending(s, p, check)
  if (v.state !== 'UNKNOWN') localStorage.removeItem(baselineStorageKey(s))
  return v
}
async function originalRequest<T>(s: BaselineScope, p: PendingBaseline, check: () => void, request: () => Promise<T>, clearsOnRejection = true) {
  requirePending(s, p, check)
  try { return await request() }
  catch (error) {
    requirePending(s, p, check)
    if (clearsOnRejection && definitiveRejection(error)) {
      if (p.cancelOperationId) {
        // 取消键的确定拒绝只结束本次取消，冻结请求仍须按自己的原键查询。
        const { cancelOperationId, ...freeze } = p
        localStorage.setItem(baselineStorageKey(s), JSON.stringify(freeze))
      } else localStorage.removeItem(baselineStorageKey(s))
      throw new BaselineRejection((error as { response: { status: number } }).response, !!p.cancelOperationId)
    }
    throw error
  }
}
export function saveBaseline(s: BaselineScope, action: PendingBaseline['action'], parentId: string, guard: () => void, write: (operationId: string) => Promise<EngineeringEnvelope<FreezeResult | SuccessorResult | ReleaseReceipt>>, writable: () => boolean) {
  return exclusive(s, guard, async check => {
    if (pendingBaseline(s)) throw new Error('请先处理原操作。')
    if (!uuid.test(parentId)) throw new Error('请选择准确候选或基线。')
    if (!writable()) throw new Error('当前对象或动作已不可写，请刷新后核对。')
    const p: PendingBaseline = { operationId: crypto.randomUUID(), action, parentId, evidenceMode: s.evidenceMode }
    localStorage.setItem(baselineStorageKey(s), JSON.stringify(p))
    const response = await originalRequest(s, p, check, () => write(p.operationId))
    const value: BaselineOperation = { operationId: p.operationId, state: 'COMMITTED', result: baselineResponse(response) }
    validateOperation(p, value)
    return finish(s, p, value, check)
  })
}
function cancelledTarget(receipt: FreezeCancellation, p: PendingBaseline) {
  if (receipt?.operationId !== p.cancelOperationId || receipt.targetOperationId !== p.operationId || !['CLOSED', 'COMMITTED'].includes(receipt.outcome?.state))
    throw new Error('取消回执与原冻结操作不一致。')
  return receipt.outcome
}
export function resolveBaseline(s: BaselineScope, expected: PendingBaseline, close: boolean, guard: () => void, verify: (row: BaselineView) => void) {
  return exclusive(s, guard, async check => {
    requirePending(s, expected, check)
    let p = expected
    let value: BaselineOperation
    if (p.action === 'FREEZE' && (close || p.cancelOperationId)) {
      const cancelId = p.cancelOperationId ?? crypto.randomUUID()
      if (!p.cancelOperationId) {
        p = { ...p, cancelOperationId: cancelId }
        localStorage.setItem(baselineStorageKey(s), JSON.stringify(p))
      }
      if (close) {
        const receipt = baselineResponse(await originalRequest(s, p, check, () => baselineApi.cancel(cancelId, p.operationId)))
        value = cancelledTarget(receipt, p)
      } else {
        const original = baselineResponse(await originalRequest(s, p, check, () => baselineApi.cancelOperation(cancelId)))
        if (original.operationId !== cancelId || !['COMMITTED', 'UNKNOWN'].includes(original.state)
          || (original.state === 'UNKNOWN' ? original.result != null : !original.result)) throw new Error('返回结果与原取消键不一致。')
        value = original.state === 'UNKNOWN' ? { operationId: p.operationId, state: 'UNKNOWN' } : cancelledTarget(original.result!, p)
      }
    } else {
      // 后继和委托的关闭命令沿用原键。关闭被拒不代表旧提交被拒，随后仍用只读入口确认。
      const request = () => baselineApi.operation(p.operationId, p.action, close)
      value = baselineResponse(await originalRequest(s, p, check, request, !close))
    }
    requirePending(s, p, check)
    validateOperation(p, value)
    if (p.action === 'FREEZE' && value.state === 'COMMITTED') {
      // 冻结回执不带候选键。读回准确基线原件，确认候选和原冻结键后才清理本地记录。
      const receipt = value.result as FreezeResult
      const detail = baselineResponse(await originalRequest(s, p, check, () => baselineApi.read(receipt.baseline.id), false))
      requirePending(s, p, check)
      verify(detail)
      if (detail.reference.owner !== receipt.baseline.owner || detail.reference.id !== receipt.baseline.id
        || detail.reference.version !== receipt.baseline.version || detail.reference.digest !== receipt.baseline.digest
        || detail.original.command.sourceCandidate?.owner !== 'Main.Plm.IterationCandidate.v1'
        || detail.original.command.sourceCandidate.id !== p.parentId || detail.original.command.operationId !== receipt.originalOperationId
        || detail.original.manifest.digest !== receipt.technicalManifestDigest || (detail.outputBinding?.bodyDigest ?? null) !== receipt.outputBindingDigest)
        throw new Error('冻结回执与原候选或基线不一致。')
    }
    return finish(s, p, value, check)
  })
}
