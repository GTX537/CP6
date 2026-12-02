import { matchesFinanceReceipt } from './financeOperationRecovery'
import { watch, type WatchSource } from 'vue'
import type { GlCommand, GlReceipt } from '@/api/fin/glAccountWorkflow'

const slot = 'cp6-fin-gl-operation-pending'
type Scope = { identity: string; scope: string; knownRollback?: true }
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

export function pendingForIdentity(identity: string) {
  const record = readGlPending()
  if (record?.identity === identity) return record
  if (record) clearGlPending(record)
  return undefined
}

// 所有编辑、清空和替换均通过同一组响应式草稿来源使旧提交失效。
export function glDraftSubmission(fields: WatchSource) {
  let submitted: string | undefined
  let revision = 0
  watch(fields, () => { submitted = undefined; revision++ }, { deep: true, flush: 'sync' })
  return {
    bind(key: string) { submitted = key },
    matches(key: string) { return submitted === key },
    revision() { return revision },
  }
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
