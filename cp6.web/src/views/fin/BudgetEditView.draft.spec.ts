// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import {
  beginBudgetCommand, finishBudgetCommand, markBudgetRollback, matchesBudgetReceipt,
  pendingBudget, replaceBudgetInput, type BudgetIntent,
} from './budgetDraftRecovery'

const auth = vi.hoisted(() => ({ stamp: 'one' }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => auth.stamp }))

const [ledger, rootId, versionId, previewId, commandId] = [
  'd2a9d68e-6462-4c70-a078-0f73ebaf8982', 'da5bc9c8-5b87-4bcc-b81d-46d20fe866f4',
  'c90bf25d-3a52-47ae-b487-d57840fc1ade', 'fee09827-e393-43e3-8cf0-fe18d1482bf2', 'a0336fcf-7c5b-4fab-9bf6-15148e6eb570',
] as const
const expectedRv = 'A'.repeat(43) + '='
const nextRv = 'B'.repeat(43) + '='
const context = { ledger, rootId, versionId, previewId, expectedRevision: 7, route: 'imports' as const,
  method: 'POST' as const, path: '/versions/' + versionId + '/imports', needsPreview: true }
const intent = { ...context, stamp: auth.stamp, rolledBack: false, command: { commandId, previewId, expectedRv } }
const receipt = { commandId, rootId, versionId, previewId, route: 'imports', revision: 8, outcome: 'COMMITTED',
  previousRv: expectedRv, rv: nextRv }

describe('预算导入原件与回执', () => {
  beforeEach(() => {
    auth.stamp += '-next'
    sessionStorage.clear()
    pendingBudget(ledger)
  })

  it('按 UUID 值核对预览、版本、原命令和重新计算的预期版头', () => {
    expect(matchesBudgetReceipt(intent, { ...receipt, commandId: commandId.toUpperCase() })).toBe(true)
    expect(matchesBudgetReceipt(intent, { ...receipt, previewId: versionId })).toBe(false)
    expect(matchesBudgetReceipt(intent, { ...receipt, revision: 7, rv: expectedRv, outcome: 'NO_CHANGE' })).toBe(true)
    expect(matchesBudgetReceipt(intent, { ...receipt, previousRv: nextRv })).toBe(false)
    expect(matchesBudgetReceipt(intent, { ...receipt, revision: 9 })).toBe(false)
  })

  it('回执比较拒两侧同缺及单侧缺失，数字须有限', () => {
    for (const field of ['rootId', 'versionId', 'previewId', 'route'] as const) {
      const { [field]: omittedInput, ...partialIntent } = intent
      const { [field]: omittedResult, ...partialResult } = receipt
      expect(omittedInput).toBeDefined()
      expect(omittedResult).toBeDefined()
      expect(matchesBudgetReceipt(partialIntent, partialResult)).toBe(false)
      expect(matchesBudgetReceipt(intent, partialResult)).toBe(false)
      expect(matchesBudgetReceipt(partialIntent, receipt)).toBe(false)
    }
    expect(matchesBudgetReceipt({ ...intent, command: {} }, { ...receipt, commandId: undefined })).toBe(false)
    expect(matchesBudgetReceipt({ ...intent, expectedRevision: Number.NaN }, { ...receipt, revision: Number.NaN })).toBe(false)
    expect(matchesBudgetReceipt({ ...intent, expectedRevision: undefined }, { ...receipt, revision: undefined })).toBe(false)
    const noRv = { ...intent, command: { commandId, previewId } }
    expect(matchesBudgetReceipt(noRv, { ...receipt, previousRv: undefined })).toBe(false)
    expect(matchesBudgetReceipt(noRv, receipt)).toBe(false)
    expect(matchesBudgetReceipt(intent, { ...receipt, previousRv: undefined })).toBe(false)
    expect(matchesBudgetReceipt(intent, { ...receipt, rv: '' })).toBe(false)
    expect(matchesBudgetReceipt(intent, { ...receipt, rootId: Object.create(null) })).toBe(false)
  })

  it('保留未知原体；确认回滚后继续用原键，换预览才安全更换原键', () => {
    const record = beginBudgetCommand(context, { previewId, expectedRv })!
    expect(Object.keys(record.command).sort()).toEqual(['commandId', 'expectedRv', 'previewId'])
    replaceBudgetInput(ledger)
    expect(pendingBudget(ledger)).toBe(record)
    markBudgetRollback(record)
    const retry = pendingBudget(ledger)!
    expect(retry.rolledBack).toBe(true)
    expect(retry.command).toEqual(record.command)
    replaceBudgetInput(ledger)
    expect(pendingBudget(ledger)).toBeUndefined()
    const next = beginBudgetCommand({ ...context, expectedRevision: 8 }, { previewId, expectedRv: nextRv })!
    expect(next.command.commandId).not.toBe(retry.command.commandId)
    finishBudgetCommand(retry as BudgetIntent)
    expect(pendingBudget(ledger)).toBe(next)
  })

  it('换身份丢弃恢复记录', () => {
    beginBudgetCommand(context, { previewId, expectedRv })
    auth.stamp += '-other'
    expect(pendingBudget(ledger)).toBeUndefined()
    expect(sessionStorage.length).toBe(0)
  })
})
