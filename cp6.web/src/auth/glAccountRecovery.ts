import { matchesFinanceReceipt } from './financeOperationRecovery'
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

export function isGlOriginalResult(record: GlPending, result: GlReceipt) {
  return matchesFinanceReceipt(glOriginalKey(record), 'command' in record ? record.command.rootId : null, result)
}
