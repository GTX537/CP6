import { beforeEach, describe, expect, it } from 'vitest'
import { AUTH_EPOCH } from '@/auth/identity'
import {
  beginGlDraft, clearGlDraftAuthority, finishGlDraft, matchesGlDraftResult, pendingGlDraft, replaceGlDraft,
  setGlDraftRollback,
} from './glJournalDraft'

const ledger = 'ab989af0-d0f7-40d1-9e7b-208916904401'
const journalId = 'ab989af0-d0f7-40d1-9e7b-208916904402'
const eventId = 'ab989af0-d0f7-40d1-9e7b-208916904403'
const commandId = 'ab989af0-d0f7-40d1-9e7b-208916904404'
const command = { commandId, expectedRevision: 1 }
const target = { journalId, eventId, revision: 1 }
const result = { kind: 'COMPLETED', commandId, journalId, eventId, revision: 2, state: 'DRAFT' }
const draft = { voucherDate: '2026-11-05', currency: 'CNY', description: '模拟草稿', lines: [] }
beforeEach(() => { sessionStorage.clear(); localStorage.clear(); clearGlDraftAuthority() })

describe('账套凭证草稿恢复', () => {
  it.each(['journalId', 'eventId'] as const)('拒绝原修订和回执中两侧同缺、单侧缺少的 %s', (key) => {
    const incompleteTarget: Partial<typeof target> = { ...target }
    const incompleteResult: Partial<typeof result> = { ...result }
    delete incompleteTarget[key]
    delete incompleteResult[key]
    expect(matchesGlDraftResult({ command, target: incompleteTarget }, incompleteResult)).toBe(false)
    expect(matchesGlDraftResult({ command, target }, incompleteResult)).toBe(false)
    expect(matchesGlDraftResult({ command, target: incompleteTarget }, result)).toBe(false)
  })

  it('按 UUID 值匹配并拒绝缺失、继承、空或非有限字段', () => {
    const intent = { command, target }
    expect(matchesGlDraftResult(intent, { ...result, journalId: journalId.toUpperCase() })).toBe(true)
    expect(matchesGlDraftResult(intent, { ...result, journalId: journalId.replaceAll('-', ''), eventId: `{${eventId}}` })).toBe(true)
    expect(matchesGlDraftResult(intent, { ...result, commandId: '' })).toBe(false)
    expect(matchesGlDraftResult({ command: { expectedRevision: 1 }, target },
      { ...result, commandId: undefined })).toBe(false)
    expect(matchesGlDraftResult({ command, target: null }, { ...result, revision: 1 })).toBe(false)
    expect(matchesGlDraftResult(intent, Object.create(result))).toBe(false)
    for (const value of [undefined, null, '', Infinity, NaN, 3])
      expect(matchesGlDraftResult(intent, { ...result, revision: value })).toBe(false)
  })

  it('保留原键原正文，回滚后可替换，迟到旧回执不能删掉新键', () => {
    const first = beginGlDraft(ledger, target, draft)
    expect(replaceGlDraft(ledger)).toBe(false)
    clearGlDraftAuthority()
    const original = pendingGlDraft(ledger)!
    expect(original.command).toEqual(first.command)
    expect(setGlDraftRollback(original, true)).toBe(true)
    expect(replaceGlDraft(ledger)).toBe(true)
    const next = beginGlDraft(ledger, target, { ...draft, description: '新修订' })
    finishGlDraft(original)
    expect(pendingGlDraft(ledger)).toEqual(next)
    expect(next.command.commandId).not.toEqual(original.command.commandId)
    localStorage.setItem(AUTH_EPOCH, '另一个已验证身份')
    expect(pendingGlDraft(ledger)).toBeUndefined()
  })
})
