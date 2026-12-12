import { describe, expect, it } from 'vitest'
import type { FactIdentity, FactLookup } from '@/api/mes/resourceFacts'
import { matchResourceFactLookup } from './resourceFactRecovery'

const identity: FactIdentity = {
  machineId: 'c3807a61-e83d-4d2a-ab7a-49acc86dad01',
  commandId: 'c3807a61-e83d-4d2a-ab7a-49acc86dad02',
  intentId: 'c3807a61-e83d-4d2a-ab7a-49acc86dad03',
  evidenceId: 'c3807a61-e83d-4d2a-ab7a-49acc86dad04',
}
const received: FactLookup = { ...identity, lookupState: 'IN_PROGRESS', intentState: 'READY', retryMode: 'QUERY_RESULT', commandResult: null }
const terminal: FactLookup = { ...received, lookupState: 'TERMINAL', intentState: 'COMPLETED',
  commandResult: { ...identity, status: 'COMMITTED', decisionOutcome: 'APPLIED', errorCode: null } }

describe('运行停机原键回执', () => {
  it('待处理和终态使用同一规范身份', () => {
    expect(matchResourceFactLookup({ ...identity, commandId: identity.commandId.toUpperCase() }, received)).toBe(true)
    expect(matchResourceFactLookup(identity, terminal)).toBe(true)
    expect(matchResourceFactLookup(identity, { ...received, commandResult: terminal.commandResult })).toBe(false)
  })

  it.each(Object.keys(identity) as Array<keyof FactIdentity>)('拒绝单侧或两侧缺少 %s', field => {
    const left = { ...identity }
    const result = { ...terminal.commandResult! }
    delete (result as Partial<FactIdentity>)[field]
    expect(matchResourceFactLookup(left, { ...terminal, commandResult: result })).toBe(false)
    delete (left as Partial<FactIdentity>)[field]
    const lookup = { ...terminal, commandResult: result }
    delete (lookup as Partial<FactIdentity>)[field]
    expect(matchResourceFactLookup(left, lookup)).toBe(false)
  })

  it('拒绝迟到的原键结果和指向其他设备的终态', () => {
    expect(matchResourceFactLookup({ ...identity, commandId: identity.intentId }, terminal)).toBe(false)
    expect(matchResourceFactLookup(identity, { ...terminal, commandResult: { ...terminal.commandResult!, machineId: identity.commandId } })).toBe(false)
  })
})
