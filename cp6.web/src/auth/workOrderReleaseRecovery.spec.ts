import { describe, expect, it } from 'vitest'
import { matchesReleaseOriginal, matchesReleaseReceipt } from './workOrderReleaseRecovery'

const operationId = 'aaaaaaaa-aaaa-4444-aaaa-aaaaaaaaaaaa'
const identity = { rootId: 'bbbbbbbb-bbbb-4444-bbbb-bbbbbbbbbbbb', snapshotId: 'cccccccc-cccc-4444-cccc-cccccccccccc',
  snapshotDigest: 'd'.repeat(64) }
const command = { operationId, roots: [identity] }
const released = { ...identity, lifecycle: 'RELEASED' }
const receipt = { operationId, roots: [released] }

describe('工单下达原回执匹配', () => {
  it('按 UUID 值匹配原键、工单和准确快照', () => {
    expect(matchesReleaseReceipt(command, { ...receipt, operationId: operationId.toUpperCase() })).toBe(true)
    expect(matchesReleaseReceipt(command, { ...receipt, roots: [{ ...released, snapshotId: operationId }] })).toBe(false)
  })

  it.each(['rootId', 'snapshotId', 'snapshotDigest'] as const)('拒绝单侧缺失或两侧同缺的 %s', field => {
    const { [field]: omittedCommand, ...root } = identity
    const { [field]: omittedReceipt, ...decision } = released
    expect(omittedCommand).toBe(omittedReceipt)
    expect(matchesReleaseReceipt(command, { ...receipt, roots: [decision] })).toBe(false)
    expect(matchesReleaseReceipt({ ...command, roots: [root] }, { ...receipt, roots: [decision] })).toBe(false)
  })

  it('拒绝两侧未记录原键和不完整根组', () => {
    expect(matchesReleaseReceipt({ roots: command.roots }, { roots: receipt.roots })).toBe(false)
    expect(matchesReleaseReceipt({ ...command, roots: [identity, identity] }, receipt)).toBe(false)
  })

  it.each(['rootId', 'operationId', 'state', 'receipt'] as const)('恢复外层要求自有字段 %s', name => {
    const result = { rootId: identity.rootId, operationId, state: 'COMMITTED', receipt }
    const { [name]: missing, ...remaining } = result
    expect(matchesReleaseOriginal(command, identity.rootId, result)).toBe(true)
    expect(matchesReleaseOriginal(command, identity.rootId, remaining)).toBe(false)
    expect(matchesReleaseOriginal(command, identity.rootId, Object.assign(Object.create({ [name]: missing }), remaining))).toBe(false)
  })
})
