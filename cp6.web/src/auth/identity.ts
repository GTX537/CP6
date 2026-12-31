// UI epochs reject obsolete responses. They are never a substitute for server authorization.
export const AUTH_RECORD = 'cp6_browser_auth_v1'
export const AUTH_EPOCH = 'cp6_auth_epoch'
export const AUTH_EVENT = 'cp6-auth-changed'
export const CFG_SUBSTITUTION_RECOVERY_PREFIX = 'cp6-cfg-substitution-original:'
export const IMPERSONATION = 'cp6_shared_impersonation_v1'
export const ORDER_FX_RECOVERY_PREFIX = 'cp6-order-fx-original:'
export const LOCATION_DRAFT_RECOVERY_PREFIX = 'cp6_location_draft_v1:'
export const QUALITY_POLICY_RECOVERY_KEY = 'cp6-quality-policy-originals-v1'
export const SPACE_FREEZE_RECOVERY_KEY = 'cp6-space-freeze-v1'
export const SPACE_DELIVERY_PREFIX = 'cp6-space-delivery-v1:'

export function clearOtherDeliveryIdentities(stamp = identityStamp()) {
  for (const name of Object.keys(sessionStorage)) {
    if (!name.startsWith(SPACE_DELIVERY_PREFIX)) continue
    const record = readRecoveryRecord(name)
    if (record && typeof record === 'object' && 'identityStamp' in record && record.identityStamp !== stamp)
      sessionStorage.removeItem(name)
  }
}
export const SHEET_PRICE_RECOVERY_PREFIX = 'cp6-sheet-price-original-v1:'
export const FIN_RATE_RECOVERY_PREFIX = 'cp6-fin-rate-command:'
export const PR_CHANGE_RECOVERY_PREFIX = 'cp6.pr.change.v1/'
export const PR_APPROVAL_RECOVERY_PREFIX = 'cp6.pr.approval.v1/'
export const PR_MOVEMENT_RECOVERY_PREFIX = 'cp6.pr.movement.v1/'
export const PR_CONVERSION_RECOVERY_PREFIX = 'cp6.pr.conversion.v1/'
export const PR_BATCH_RECOVERY_PREFIX = 'cp6.pr.batch.v1/'
export const FIN_PERIOD_RECOVERY_KEY = 'cp6-fin-period-command-v1'
const profileKeys = ['cp6_authed', 'cp6_mustChangePwd', 'cp6_isPlatformAdmin', 'userName', 'nickName', 'menus']

export function identityStamp(): string {
  // Give pre-upgrade sessions a stable UI epoch before their first protected request.
  if (!localStorage.getItem(AUTH_EPOCH)) localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  return JSON.stringify([localStorage.getItem(AUTH_EPOCH), localStorage.getItem('cp6_authed'),
    localStorage.getItem('userName'), localStorage.getItem(IMPERSONATION)])
}

function orderFxRecordKeys(): string[] {
  const keys: string[] = []
  for (let index = 0; index < sessionStorage.length; index++) {
    const key = sessionStorage.key(index)
    if (key?.startsWith(ORDER_FX_RECOVERY_PREFIX)) keys.push(key)
  }
  return keys
}

export function readCurrentOrderFxRecord(expectedStamp?: string): unknown {
  const keys = orderFxRecordKeys()
  if (!keys.length) return
  const stamp = identityStamp()
  if (expectedStamp !== undefined) requireIdentity(expectedStamp)
  const key = ORDER_FX_RECOVERY_PREFIX + stamp
  for (const other of keys) {
    if (other !== key) sessionStorage.removeItem(other)
  }
  const raw = sessionStorage.getItem(key)
  if (raw === null) return
  let record: unknown
  try { record = JSON.parse(raw) } catch { /* 无法核实身份的记录随即清除。 */ }
  if (!record || typeof record !== 'object' || Array.isArray(record) ||
      ('stamp' in record && record.stamp !== stamp)) {
    sessionStorage.removeItem(key)
    return
  }
  // R1 定位器和 R2 正文已按完整身份戳分键，仅迁移当前身份的旧记录。
  if (!('stamp' in record)) {
    record = { ...record, stamp }
    sessionStorage.setItem(key, JSON.stringify(record))
  }
  return record
}

function readRecoveryRecord(key: string): unknown {
  try { return JSON.parse(sessionStorage.getItem(key) ?? 'null') }
  catch { return null }
}

function belongsToIdentity(record: unknown, stamp: string): boolean {
  return !!record && typeof record === 'object' && 'stamp' in record && record.stamp === stamp
}

// 调用方在仓库锁中清理，旧页签排队后必须重新读取当前登录。
export function pruneLocationDraftOwner(key: string, identityChanged = false): void {
  const owner = localStorage.getItem(key + ':identity')
  if (owner === identityStamp() || owner === null && !identityChanged) return
  localStorage.removeItem(key)
  localStorage.removeItem(key + ':attempt')
  localStorage.removeItem(key + ':identity')
}

export function clearOtherLocationDraftIdentities(stamp = identityStamp(), identityChanged = false): void {
  const keys = new Set(Object.keys(localStorage).filter(key => key.startsWith(LOCATION_DRAFT_RECOVERY_PREFIX))
    .map(key => key.replace(/:(identity|attempt)$/, '')))
  for (const key of keys) {
    const owner = localStorage.getItem(key + ':identity')
    if (owner === stamp || owner === null && !identityChanged) continue
    const prune = () => pruneLocationDraftOwner(key, identityChanged)
    const warehouseKey = key.split(':draft:')[0]!
    if (navigator.locks?.request) void navigator.locks.request(warehouseKey, { mode: 'exclusive' }, prune)
    else prune()
  }
  for (const key of Object.keys(sessionStorage)) {
    if (key.startsWith(LOCATION_DRAFT_RECOVERY_PREFIX) && !belongsToIdentity(readRecoveryRecord(key), stamp))
      sessionStorage.removeItem(key)
  }
}

function clearOtherQualityPolicyIdentities(stamp: string): void {
  const records = readRecoveryRecord(QUALITY_POLICY_RECOVERY_KEY)
  const current = Array.isArray(records) ? records.filter(record => belongsToIdentity(record, stamp)) : []
  if (!current.length) sessionStorage.removeItem(QUALITY_POLICY_RECOVERY_KEY)
  else if (Array.isArray(records) && current.length !== records.length)
    sessionStorage.setItem(QUALITY_POLICY_RECOVERY_KEY, JSON.stringify(current))
}

export function clearTabIdentity(): void {
  const stamp = identityStamp()
  const freeze = readRecoveryRecord(SPACE_FREEZE_RECOVERY_KEY)
  clearOtherDeliveryIdentities(stamp)
  if (freeze && typeof freeze === 'object' && 'identityStamp' in freeze && freeze.identityStamp !== stamp)
    sessionStorage.removeItem(SPACE_FREEZE_RECOVERY_KEY)
  clearOtherSubstitutionIdentities(stamp)
  if (!belongsToIdentity(readRecoveryRecord(FIN_PERIOD_RECOVERY_KEY), stamp)) sessionStorage.removeItem(FIN_PERIOD_RECOVERY_KEY)
  clearOtherLocationDraftIdentities(stamp, true)
  clearOtherQualityPolicyIdentities(stamp)
  sessionStorage.removeItem('cp6-workflow-authoring-pending')
  sessionStorage.removeItem('cp6-form-authoring-pending')
  sessionStorage.removeItem('cp6-form-publication-pending')
  sessionStorage.removeItem('cp6-definition-clone-FLOW-pending')
  sessionStorage.removeItem('cp6-definition-clone-FORM-pending')
  sessionStorage.removeItem('cp6-form-activation-pending')
  sessionStorage.removeItem('cp6-workflow-publication-pending')
  sessionStorage.removeItem('cp6-workflow-activation-pending')
  sessionStorage.removeItem('cp6-approval-binding-pending')
  sessionStorage.removeItem('cp6-workspace-preferences-pending')
  sessionStorage.removeItem('cp6-personal-form-pending')
  sessionStorage.removeItem('cp6-personal-form-favorite-pending')
  sessionStorage.removeItem('cp6-form-disposition-pending')
  sessionStorage.removeItem('cp6-personal-task-pending')
  sessionStorage.removeItem('cp6-native-inbox-read-pending')
  sessionStorage.removeItem('cp6-oa-notification-pref-pending')
  sessionStorage.removeItem('cp6-task-delegation-pending')
  sessionStorage.removeItem('cp6-fin-standard-document-pending')
  sessionStorage.removeItem('cp6-fin-gl-operation-pending')
  sessionStorage.removeItem('cp6-business-partner-workspace-pending')
  sessionStorage.removeItem('cp6-integration-ops-pending')
  for (const key of Object.keys(sessionStorage)) {
    if (key.startsWith(SHEET_PRICE_RECOVERY_PREFIX) && !belongsToIdentity(readRecoveryRecord(key), stamp)) sessionStorage.removeItem(key)
    if (key.startsWith(FIN_RATE_RECOVERY_PREFIX) && !belongsToIdentity(readRecoveryRecord(key), stamp)) sessionStorage.removeItem(key)
  }
  for (const key of orderFxRecordKeys()) sessionStorage.removeItem(key)
  for (const key of ['cp6_impersonating', 'cp6_oa_acting_as', 'cp6-login-transition']) sessionStorage.removeItem(key)
}

export function clearOtherSubstitutionIdentities(stamp = identityStamp()): void {
  for (const name of Object.keys(sessionStorage)) {
    if (name.startsWith(CFG_SUBSTITUTION_RECOVERY_PREFIX) && !belongsToIdentity(readRecoveryRecord(name), stamp))
      sessionStorage.removeItem(name)
  }
}

export function clearProfile(): void {
  for (const key of profileKeys) localStorage.removeItem(key)
  localStorage.removeItem(IMPERSONATION)
  clearTabIdentity()
  window.dispatchEvent(new Event(AUTH_EVENT))
}

export function newEpoch(): string {
  // 退出后旧登录周期不能续办，清除该身份在各申请下暂存的原文。
  if (localStorage.getItem(AUTH_EPOCH)) {
    const stamp = identityStamp() + '/'
    const previous = [PR_CHANGE_RECOVERY_PREFIX + stamp, PR_APPROVAL_RECOVERY_PREFIX + stamp,
      PR_MOVEMENT_RECOVERY_PREFIX + stamp, PR_CONVERSION_RECOVERY_PREFIX + stamp, PR_BATCH_RECOVERY_PREFIX + stamp]
    for (const key of Object.keys(localStorage)) {
      if (previous.some(prefix => key.startsWith(prefix))) localStorage.removeItem(key)
    }
  }
  const epoch = crypto.randomUUID()
  localStorage.setItem(AUTH_EPOCH, epoch)
  clearProfile()
  window.dispatchEvent(new Event(AUTH_EVENT))
  return epoch
}

export class AuthenticationChangedError extends Error {
  constructor() { super('登录状态已改变，请重新读取当前页面。'); this.name = 'AuthenticationChangedError' }
}

export function requireIdentity(stamp: string): void {
  if (identityStamp() !== stamp) throw new AuthenticationChangedError()
}

export function applyProfile(profile: any): void {
  localStorage.setItem('cp6_authed', '1')
  localStorage.setItem('cp6_mustChangePwd', profile.mustChangePassword ? '1' : '')
  localStorage.setItem('cp6_isPlatformAdmin', profile.isPlatformAdmin ? '1' : '')
  localStorage.setItem('userName', profile.userName)
  localStorage.setItem('nickName', profile.nickName || profile.userName)
  localStorage.setItem('menus', JSON.stringify(profile.menus || []))
  window.dispatchEvent(new Event(AUTH_EVENT))
}
