import { locationDraftApi as api, type LocationDraftScope, type LocationDraftContext, type LocationDraftCommand, type LocationDraftOperation } from '@/api/wms/locationDraft'
import { identityStamp, requireIdentity, LOCATION_DRAFT_RECOVERY_PREFIX } from './identity'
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
interface Saved { stamp: string; command: LocationDraftCommand; siteId: string; retryable: boolean }
export class StaleLocationDraftResponse extends Error {}
function discard(key: string) {
  localStorage.removeItem(key)
  localStorage.removeItem(key + ':identity')
  sessionStorage.removeItem(key)
}
export function clearOtherLocationDraftIdentities() {
  const stamp = identityStamp()
  for (const key of Object.keys(localStorage)) {
    if (key.startsWith(LOCATION_DRAFT_RECOVERY_PREFIX) && key.endsWith(':identity') && localStorage.getItem(key) !== stamp)
      discard(key.slice(0, -':identity'.length))
  }
  for (const key of Object.keys(sessionStorage).filter(k => k.startsWith(LOCATION_DRAFT_RECOVERY_PREFIX))) {
    const raw = sessionStorage.getItem(key)
    if (!raw) continue
    try { if (JSON.parse(raw).stamp !== stamp) sessionStorage.removeItem(key) }
    catch { sessionStorage.removeItem(key) }
  }
}
export function pendingLocationDraft(s: LocationDraftScope): string | null {
  const key = locationDraftKey(s), id = localStorage.getItem(key), stamp = localStorage.getItem(key + ':identity')
  if (stamp !== null && stamp !== identityStamp()) { discard(key); return null }
  if (id === null) return null
  // 旧页面只持有 UUID，可在原租户、主体及仓库中查回原件。
  const normalized = locationId(id)
  if (!normalized) throw new Error('原操作记录异常，请保留记录。')
  return normalized
}
function saved(s: LocationDraftScope): Saved | null {
  const key = locationDraftKey(s), id = pendingLocationDraft(s), raw = sessionStorage.getItem(key)
  if (!id || !raw) return null
  const p: Saved = JSON.parse(raw)
  if (p.stamp !== identityStamp() || locationId(p.command?.operationId) !== id) return null
  return p
}
export function retryableLocationDraft(s: LocationDraftScope) {
  const p = saved(s)
  return p?.retryable ? p.command : null
}
function sameDraft(a: Draft, b: Draft) {
  return a.locationCode === b.locationCode && a.locationName === b.locationName && a.locationLevel === b.locationLevel
    && locationId(a.parentLocationId) === locationId(b.parentLocationId) && locationId(a.departmentId) === locationId(b.departmentId)
}
function sameIntent(s: LocationDraftScope, expected: string | null) {
  if (pendingLocationDraft(s) !== expected) throw new StaleLocationDraftResponse()
}
async function whileCurrent<T>(request: Promise<T>, s: LocationDraftScope, expected: string | null, check: () => void) {
  try { return await request }
  finally { check(); sameIntent(s, expected) }
}
export function replaceLocationDraft(s: LocationDraftScope, next?: Draft) {
  const p = retryableLocationDraft(s)
  if (p && (!next || !sameDraft(p, next))) discard(locationDraftKey(s))
}
async function exclusive<T>(s: LocationDraftScope, guard: () => void, action: (check: () => void) => Promise<T>) {
  if (!navigator.locks?.request) throw new Error('此浏览器无法协调多个页面，暂不能提交。')
  const stamp = identityStamp(), key = locationDraftKey(s), expected = pendingLocationDraft(s)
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
function accept(s: LocationDraftScope, id: string, v: LocationDraftOperation, check: () => void) {
  check()
  const r = v?.result, p = saved(s)
  if (locationId(v?.operationId) !== id || locationId(v?.warehouseId) !== locationId(s.warehouseId)
    || !['COMMITTED', 'UNKNOWN', 'CLOSED'].includes(v.state) || pendingLocationDraft(s) !== id
    || (v.state === 'COMMITTED' ? !r || locationId(r.operationId) !== id || locationId(r.warehouseId) !== locationId(s.warehouseId)
      || !locationId(r.locationId) || !locationId(r.siteId) || p && locationId(p.siteId) !== locationId(r.siteId)
      || r.effect !== 'CREATED_QUARANTINED_DRAFT' || r.businessRevision !== '1' || !/^[1-9][0-9]*$/.test(r.hierarchyRevision)
      || !/^"[A-Za-z0-9+/]{11}="$/.test(r.etag) : r != null)) throw new Error('原操作结果不一致，请保留记录。')
  if (v.state !== 'UNKNOWN') discard(locationDraftKey(s))
  return v
}
export function createLocationDraft(context: LocationDraftContext, body: Draft, guard: () => void) {
  const s = context.scope
  const previous = pendingLocationDraft(s)
  return exclusive(s, guard, async check => {
    sameIntent(s, previous)
    replaceLocationDraft(s, body)
    const key = locationDraftKey(s), retry = saved(s), expected = pendingLocationDraft(s)
    if (expected && !retry?.retryable) throw new Error('请先查询或关闭原操作。')
    const current = value(await whileCurrent(api.context(s.warehouseId), s, expected, check))
    check()
    sameIntent(s, expected)
    if (locationDraftKey(current.scope) !== key || current.creation.authorityVersion !== context.creation.authorityVersion
      || locationId(current.creation.tenantId) !== locationId(s.tenantId) || locationId(current.creation.actorId) !== locationId(s.actorId)
      || locationId(current.siteRef.id) !== locationId(context.siteRef.id) || current.siteRef.version !== context.siteRef.version
      || locationId(current.policy.reference.id) !== locationId(context.policy.reference.id)
      || current.policy.reference.version !== context.policy.reference.version || current.hierarchyRevision !== context.hierarchyRevision)
      throw new Error('权限或层级前驱已变化，请重新载入。')
    const command = retry?.command ?? { ...body, operationId: crypto.randomUUID(), authorityVersion: context.creation.authorityVersion,
      expectedPolicyVersion: context.policy.reference.version, expectedHierarchyRevision: context.hierarchyRevision, barcode: null }
    const id = locationId(command.operationId), p: Saved = { command, stamp: identityStamp(), siteId: retry?.siteId ?? context.siteRef.id, retryable: false }
    localStorage.setItem(key + ':identity', p.stamp)
    localStorage.setItem(key, id)
    sessionStorage.setItem(key, JSON.stringify(p))
    if (pendingLocationDraft(s) !== id) throw new Error('无法保存恢复记录。')
    check()
    let result
    try { result = value(await api.create(s.warehouseId, command)) }
    catch (error: any) {
      check()
      sameIntent(s, id)
      if (error?.response?.status === 503 && error.response.data?.message === 'TECHNICAL_RETRY')
        sessionStorage.setItem(key, JSON.stringify({ ...p, retryable: true }))
      else if (definitiveRejection(error) && ![401, 403, 404].includes(error.response.status)
        && error.response.data?.message !== 'ORIGINAL_OPERATION_INPUT_CONFLICT') discard(key)
      throw error
    }
    check()
    sameIntent(s, id)
    return accept(s, id, { operationId: id, warehouseId: s.warehouseId, state: 'COMMITTED', result }, check)
  })
}
export function recoverLocationDraft(s: LocationDraftScope, close: boolean, guard: () => void) {
  const id = pendingLocationDraft(s)
  return exclusive(s, guard, async check => {
    sameIntent(s, id)
    if (!id) throw new Error('没有待确认的原操作。')
    try {
      const response = value(await api.operation(s.warehouseId, id, close))
      check()
      sameIntent(s, id)
      return accept(s, id, response, check)
    }
    catch (error: any) {
      check()
      sameIntent(s, id)
      if (!close && error?.response?.status === 404) return { operationId: id, warehouseId: s.warehouseId, state: 'UNKNOWN' } as const
      throw error
    }
  })
}
