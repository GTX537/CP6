import type { GlCommand, GlReceipt } from '@/api/fin/glAccountWorkflow'

const slot = 'cp6-fin-gl-operation-pending'
type Scope = { identity: string; scope: string }
export type GlPending = Scope & ({ command: GlCommand } | { operationRef: string })

export function glOriginalKey(record: GlPending) {
  return 'command' in record ? record.command.operationRef : record.operationRef
}

export function readGlPending(): GlPending | undefined {
  const value = sessionStorage.getItem(slot)
  if (value === null) return undefined
  const record: GlPending = JSON.parse(value)
  if (!record?.identity || !record.scope || !glOriginalKey(record)) throw new Error('科目原操作记录异常，请保留原件。')
  return record
}

export function saveGlPending(record: GlPending) {
  sessionStorage.setItem(slot, JSON.stringify(record))
}

export function redactGlPending() {
  const record = readGlPending()
  if (record && 'command' in record)
    saveGlPending({ identity: record.identity, scope: record.scope, operationRef: record.command.operationRef })
}

export function matchesGlPending(record: GlPending, current = readGlPending()) {
  return current?.identity === record.identity && current.scope === record.scope && glOriginalKey(current) === glOriginalKey(record)
}

export function clearGlPending(record: GlPending) {
  if (!matchesGlPending(record)) return false
  sessionStorage.removeItem(slot)
  return true
}

const terminalKinds = new Set([
  'DRAFT_CREATED', 'DRAFTS_CREATED', 'DRAFT_REVISED', 'SUCCESSOR_OPENED', 'NO_CHANGE',
  'SUBMITTED', 'WITHDRAWN', 'CLOSED', 'APPROVED', 'REJECTED', 'RELEASED', 'RESTORE_APPROVED',
  'ENABLED', 'SUSPENDED', 'RETIRED',
])

export function isGlOriginalResult(record: GlPending, result: GlReceipt) {
  if (result?.operationRef !== glOriginalKey(record) || !terminalKinds.has(result.kind)) return false
  const expectedRoot = 'command' in record ? record.command.rootId : null
  // 技术拒绝只带原键和错误码。已登记对象的业务回执还需匹配原科目。
  return !expectedRoot || result.rootId === expectedRoot || (result.kind === 'REJECTED' && !!result.errorCode && !result.rootId)
}
