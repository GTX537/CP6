import { beforeEach, describe, expect, it } from 'vitest'
import { AUTH_EPOCH, FIN_PERIOD_RECOVERY_KEY } from '@/auth/identity'
import { clearPeriodCommand, isCurrentPeriodCommand, matchesPeriodResult, readPeriodCommand, savePeriodCommand } from './periodCloseRecovery'

const periodId = 'ab989af0-d0f7-40d1-9e7b-208916904402'
const commandId = 'ab989af0-d0f7-40d1-9e7b-208916904403'
const command = { periodId, commandId, action: 'close' }
const result = { ...command, status: 1 }

beforeEach(() => { localStorage.clear(); sessionStorage.clear() })

describe('会计期间原结果', () => {
  it.each(['commandId', 'periodId', 'action'])('拒绝两侧同缺或单侧缺少 %s', (field) => {
    const incompleteCommand: Record<string, unknown> = { ...command }
    const incompleteResult: Record<string, unknown> = { ...result }
    delete incompleteCommand[field]
    delete incompleteResult[field]
    expect(matchesPeriodResult(incompleteCommand, incompleteResult)).toBe(false)
    expect(matchesPeriodResult(command, incompleteResult)).toBe(false)
    expect(matchesPeriodResult(incompleteCommand, result)).toBe(false)
  })

  it('按 UUID 值匹配，并要求动作与返回状态准确对应', () => {
    expect(matchesPeriodResult(command, { ...result, periodId: periodId.toUpperCase() })).toBe(true)
    for (const status of [undefined, null, '', Number.NaN, Number.POSITIVE_INFINITY, 0, 2, 3]) {
      expect(matchesPeriodResult(command, { ...result, status })).toBe(false)
    }
    expect(matchesPeriodResult(command, { ...result, commandId: '' })).toBe(false)
    expect(matchesPeriodResult(command, Object.create(result))).toBe(false)
  })

  it('恢复同一身份的原动作和原键，跨身份丢弃，旧结果不能清除新键', () => {
    const first = savePeriodCommand(periodId, 'close')
    expect(readPeriodCommand()).toEqual(first)
    const second = savePeriodCommand(periodId, 'reopen')
    expect(isCurrentPeriodCommand(first)).toBe(false)
    clearPeriodCommand(first)
    expect(readPeriodCommand()).toEqual(second)

    localStorage.setItem(AUTH_EPOCH, 'another-login')
    expect(readPeriodCommand()).toBeUndefined()
    expect(sessionStorage.getItem(FIN_PERIOD_RECOVERY_KEY)).toBeNull()
  })
})
