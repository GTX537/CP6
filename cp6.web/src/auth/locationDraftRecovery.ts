import { locationDraftApi as api, type LocationDraftScope, type LocationDraftContext, type LocationDraftCommand, type LocationDraftOperation } from '@/api/wms/locationDraft'
import { identityStamp, requireIdentity, pruneLocationDraftOwner, LOCATION_DRAFT_RECOVERY_PREFIX } from './identity'
import { definitiveRejection } from './definitiveRejection'
import { transferResponse as value } from './transferEnvironmentRecovery'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
export function locationId(value: string | null | undefined) {
  const text = value?.toLowerCase() ?? ''
  if (uuid.test(text)) return text
  const digits = text.replace(/^\{(.+)\}$|^\((.+)\)$/, (_all, braces, parentheses) => braces ?? parentheses)
  if (uuid.test(digits)) return digits
  return /^[0-9a-f]{32}$/.test(digits) ? digits.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5') : ''
}
export function locationDraftKey(scope: LocationDraftScope) {
  const ids = [scope.tenantId, scope.actorId, scope.warehouseId].map(locationId)
  if (ids.some(id => !id)) throw new Error('无法确认当前身份和仓库。')
  return LOCATION_DRAFT_RECOVERY_PREFIX + ids.join(':')
}
type Draft = Pick<LocationDraftCommand, 'departmentId' | 'locationCode' | 'locationName' | 'parentLocationId' | 'locationLevel'>
interface Saved { stamp: string; command: LocationDraftCommand; siteId: string; retryable: boolean; attempt?: string }
export class StaleLocationDraftResponse extends Error {}
function selectedKey(s: LocationDraftScope) {
  const base = locationDraftKey(s), stamp = identityStamp()
  const selection = JSON.parse(sessionStorage.getItem(base + ':selection') ?? 'null')
  if (selection?.stamp === stamp && locationId(selection.slot)) return base + ':draft:' + locationId(selection.slot)
  if (localStorage.getItem(base) !== null) return base
  // 原页签关闭后，没有正文的新页签也能按仓库逐笔查回仍待确认的独立草稿。
  const prefix = base + ':draft:'
  return Object.keys(localStorage).find(key => key.startsWith(prefix) && uuid.test(key.slice(prefix.length))
    && localStorage.getItem(key + ':identity') === stamp) ?? base
}
export function locationDraftIntent(s: LocationDraftScope) {
  const key = selectedKey(s), owner = localStorage.getItem(key + ':identity')
  const raw = localStorage.getItem(key)
  if (raw === null || owner !== null && owner !== identityStamp()) return { key, id: null, version: null }
  const id = locationId(raw)
  if (!id) throw new Error('原操作记录异常，请保留记录。')
  return { key, id, version: localStorage.getItem(key + ':attempt') }
}
type Intent = ReturnType<typeof locationDraftIntent>
export function pendingLocationDraft(s: LocationDraftScope) { return locationDraftIntent(s).id }
function localDraft(key: string): Saved | null {
  const raw = sessionStorage.getItem(key)
  if (!raw) return null
  const p: Saved = JSON.parse(raw)
  return p.stamp === identityStamp() ? p : null
}
function attemptVersion(id: string, attempt: string, retryable: boolean) {
  return JSON.stringify({ id, attempt, retryable })
}
function confirmedRollback(current: Intent, p: Saved) {
  return !!(current.id && p.retryable && p.attempt && locationId(p.command.operationId) === current.id
    && localStorage.getItem(current.key + ':identity') === p.stamp
    && current.version === attemptVersion(current.id, p.attempt, true))
}
export function retryableLocationDraft(s: LocationDraftScope) {
  const current = locationDraftIntent(s), p = localDraft(current.key)
  return p && confirmedRollback(current, p) ? p.command : null
}
function sameDraft(a: Draft, b: Draft) {
  return a.locationCode === b.locationCode && a.locationName === b.locationName && a.locationLevel === b.locationLevel
    && locationId(a.parentLocationId) === locationId(b.parentLocationId) && locationId(a.departmentId) === locationId(b.departmentId)
}
export function requireLocationDraftIntent(s: LocationDraftScope, expected: Intent) {
  const current = locationDraftIntent(s)
  if (current.key !== expected.key || current.id !== expected.id || current.version !== expected.version)
    throw new StaleLocationDraftResponse()
}
async function whileCurrent<T>(request: Promise<T>, s: LocationDraftScope, expected: Intent, check: () => void) {
  try { return await request }
  finally { check(); requireLocationDraftIntent(s, expected) }
}
// 仅在仓库锁内调用。终态清理和回滚作废各自在调用前核验本次共享记录。
function discard(s: LocationDraftScope, current: Intent) {
  requireLocationDraftIntent(s, current)
  localStorage.removeItem(current.key)
  localStorage.removeItem(current.key + ':identity')
  localStorage.removeItem(current.key + ':attempt')
  sessionStorage.removeItem(current.key)
  sessionStorage.removeItem(locationDraftKey(s) + ':selection')
}
function replaceInLock(s: LocationDraftScope, key: string, p: Saved) {
  if (identityStamp() !== p.stamp || selectedKey(s) !== key) return
  const local = localDraft(key)
  if (!local?.retryable || local.attempt !== p.attempt || local.command.operationId !== p.command.operationId) return
  const current = locationDraftIntent(s)
  if (confirmedRollback(current, p)) discard(s, current)
  else {
    sessionStorage.removeItem(key)
    if (current.id) sessionStorage.setItem(locationDraftKey(s) + ':selection',
      JSON.stringify({ stamp: p.stamp, slot: crypto.randomUUID() }))
  }
}
export async function replaceLocationDraft(s: LocationDraftScope, next?: Draft) {
  const key = selectedKey(s), p = localDraft(key)
  if (!p?.retryable || !p.attempt || next && sameDraft(p.command, next)) return
  if (!navigator.locks?.request) return
  await navigator.locks.request(locationDraftKey(s), { mode: 'exclusive' }, () => replaceInLock(s, key, p))
}
async function exclusive<T>(s: LocationDraftScope, guard: () => void, action: (check: () => void) => Promise<T>) {
  if (!navigator.locks?.request) throw new Error('此浏览器无法协调多个页面，暂不能提交。')
  const stamp = identityStamp(), key = locationDraftKey(s), expected = locationDraftIntent(s)
  return navigator.locks.request(key, { mode: 'exclusive', ifAvailable: true }, async lock => {
    if (!lock) throw new Error('另一个页面正在处理，请稍后查询。')
    const check = () => { requireIdentity(stamp); guard() }
    check()
    const current = value(await whileCurrent(api.scope(s.warehouseId), s, expected, check))
    check()
    if (locationDraftKey(current) !== key) throw new Error('当前身份或仓库已变化。')
    return action(check)
  })
}
function accept(s: LocationDraftScope, current: Intent, v: LocationDraftOperation, check: () => void) {
  check()
  requireLocationDraftIntent(s, current)
  const id = current.id, r = v?.result, local = localDraft(current.key)
  const p = local && locationId(local.command.operationId) === id ? local : null
  if (!id || locationId(v?.operationId) !== id || locationId(v?.warehouseId) !== locationId(s.warehouseId)
    || !['COMMITTED', 'UNKNOWN', 'CLOSED'].includes(v.state)
    || (v.state === 'COMMITTED' ? !r || locationId(r.operationId) !== id || locationId(r.warehouseId) !== locationId(s.warehouseId)
      || !locationId(r.locationId) || !locationId(r.siteId) || p && locationId(p.siteId) !== locationId(r.siteId)
      || r.effect !== 'CREATED_QUARANTINED_DRAFT' || r.businessRevision !== '1' || !/^[1-9][0-9]*$/.test(r.hierarchyRevision)
      || !/^"[A-Za-z0-9+/]{11}="$/.test(r.etag) : r != null)) throw new Error('原操作结果不一致，请保留记录。')
  if (v.state !== 'UNKNOWN') discard(s, current)
  return v
}
export function createLocationDraft(context: LocationDraftContext, body: Draft, guard: () => void) {
  const s = context.scope
  const previous = locationDraftIntent(s)
  return exclusive(s, guard, async check => {
    requireLocationDraftIntent(s, previous)
    const prior = localDraft(previous.key)
    if (prior?.retryable && prior.attempt && !sameDraft(prior.command, body)) replaceInLock(s, previous.key, prior)
    const expected = locationDraftIntent(s), key = expected.key, p = localDraft(key)
    const retry = p && confirmedRollback(expected, p) ? p : null
    if (expected.id && !retry) throw new Error('请先查询或关闭原操作。')
    const current = value(await whileCurrent(api.context(s.warehouseId), s, expected, check))
    check()
    requireLocationDraftIntent(s, expected)
    if (locationDraftKey(current.scope) !== locationDraftKey(s) || current.creation.authorityVersion !== context.creation.authorityVersion
      || locationId(current.creation.tenantId) !== locationId(s.tenantId) || locationId(current.creation.actorId) !== locationId(s.actorId)
      || locationId(current.siteRef.id) !== locationId(context.siteRef.id) || current.siteRef.version !== context.siteRef.version
      || locationId(current.policy.reference.id) !== locationId(context.policy.reference.id)
      || current.policy.reference.version !== context.policy.reference.version || current.hierarchyRevision !== context.hierarchyRevision)
      throw new Error('权限或层级前驱已变化，请重新载入。')
    const command = retry?.command ?? { ...body, operationId: crypto.randomUUID(), authorityVersion: context.creation.authorityVersion,
      expectedPolicyVersion: context.policy.reference.version, expectedHierarchyRevision: context.hierarchyRevision, barcode: null }
    const id = locationId(command.operationId), attempt = crypto.randomUUID()
    const active: Saved = { command, stamp: identityStamp(), siteId: retry?.siteId ?? context.siteRef.id, retryable: false, attempt }
    pruneLocationDraftOwner(key)
    localStorage.setItem(key + ':identity', active.stamp)
    const sent = { key, id, version: attemptVersion(id, attempt, false) }
    localStorage.setItem(key + ':attempt', sent.version)
    localStorage.setItem(key, id)
    sessionStorage.setItem(key, JSON.stringify(active))
    requireLocationDraftIntent(s, sent)
    check()
    let result
    try { result = value(await api.create(s.warehouseId, command)) }
    catch (error: any) {
      check()
      requireLocationDraftIntent(s, sent)
      if (error?.response?.status === 503 && error.response.data?.message === 'TECHNICAL_RETRY') {
        localStorage.setItem(key + ':attempt', attemptVersion(id, attempt, true))
        sessionStorage.setItem(key, JSON.stringify({ ...active, retryable: true }))
      }
      else if (definitiveRejection(error) && ![401, 403, 404].includes(error.response.status)
        && error.response.data?.message !== 'ORIGINAL_OPERATION_INPUT_CONFLICT') discard(s, sent)
      throw error
    }
    check()
    return accept(s, sent, { operationId: id, warehouseId: s.warehouseId, state: 'COMMITTED', result }, check)
  })
}
export function recoverLocationDraft(s: LocationDraftScope, close: boolean, guard: () => void) {
  const original = locationDraftIntent(s), id = original.id
  return exclusive(s, guard, async check => {
    requireLocationDraftIntent(s, original)
    if (!id) throw new Error('没有待确认的原操作。')
    let expected = original
    if (close) {
      // 关闭也可能已生效但确认丢失。其发出后，旧的创建回滚凭据不能再作废原键。
      const attempt = crypto.randomUUID(), stamp = identityStamp(), local = localDraft(original.key)
      const version = attemptVersion(id, attempt, false)
      localStorage.setItem(original.key + ':identity', stamp)
      localStorage.setItem(original.key + ':attempt', version)
      if (local && locationId(local.command.operationId) === id)
        sessionStorage.setItem(original.key, JSON.stringify({ ...local, attempt, retryable: false }))
      expected = { key: original.key, id, version }
    }
    try {
      const response = value(await api.operation(s.warehouseId, id, close))
      check()
      return accept(s, expected, response, check)
    }
    catch (error: any) {
      check()
      requireLocationDraftIntent(s, expected)
      if (!close && error?.response?.status === 404) return { operationId: id, warehouseId: s.warehouseId, state: 'UNKNOWN' } as const
      throw error
    }
  })
}
