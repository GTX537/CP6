import { describe, expect, it } from 'vitest'
import { matchIqcReceipt } from './iqcPurchaseRecovery'

const task = '1c468fc5-97f2-4153-aaf2-f7057843411d'
const key = '2c468fc5-97f2-4153-aaf2-f7057843411d'
const packet = '3c468fc5-97f2-4153-aaf2-f7057843411d'
const digest = 'a'.repeat(64)
const input = { packetId: packet, packetDigest: digest, expectedRevision: 2, kind: 'FULL_SNAPSHOT' }
const intent = { key, taskId: task.toUpperCase(), partId: key, receiptId: task, action: 'DECIDE', body: JSON.stringify(input) }
const result = {
  ...intent, requestKey: key, taskId: task, revision: 12, observationSnapshotRef: digest, state: 'DECIDED',
  disposition: { packetId: packet.toUpperCase(), packetDigest: digest, revision: 3, decisionId: task, sequence: 1,
    grKey: key, stockKey: packet },
}

describe('独立决定原件', () => {
  it('冻结与审核必须带齐各自的原快照或审核结论', () => {
    const freeze = { ...intent, action: 'FREEZE', body: JSON.stringify({ expectedRevision: 2, observationSnapshotRef: digest }) }
    const frozen = { ...result, action: 'FREEZE', state: 'FROZEN' }
    expect(matchIqcReceipt(freeze, frozen)).toBe(task)
    expect(matchIqcReceipt({ ...freeze, body: '{}' }, frozen)).toBeNull()
    const review = { ...intent, action: 'REVIEW_PACKET', body: JSON.stringify({ ...input, outcome: 'RETURNED' }) }
    const returned = { ...result, action: 'REVIEW_PACKET', state: 'RETURNED' }
    expect(matchIqcReceipt(review, returned)).toBe(task)
    expect(matchIqcReceipt(review, { ...returned, state: 'APPROVED' })).toBeNull()
    expect(matchIqcReceipt({ ...review, body: JSON.stringify(input) }, { ...returned, state: undefined })).toBeNull()
  })
  it('转移回执不能与普通决定互相替代', () => {
    const transfer = { ...intent, body: JSON.stringify({ ...input, kind: 'TRANSFER' }) }
    const moved = { ...result, state: 'TRANSFERRED',
      disposition: { ...result.disposition, decisionId: null, sequence: null, grKey: null, stockKey: null } }
    expect(matchIqcReceipt(transfer, moved)).toBe(task)
    expect(matchIqcReceipt(intent, moved)).toBeNull()
    expect(matchIqcReceipt(transfer, result)).toBeNull()
    expect(matchIqcReceipt(transfer, { ...result, state: 'TRANSFERRED' })).toBeNull()
  })
  it('按 UUID 值及精确处置包匹配，要求原始两键', () => {
    expect(matchIqcReceipt(intent, result)).toBe(task)
    for (const patch of [{ stockKey: key }, { grKey: '' }, { stockKey: null }, { decisionId: '' }, { sequence: NaN },
      { packetDigest: 'b'.repeat(64) }, { revision: 4 }, { packetId: task }]) {
      expect(matchIqcReceipt(intent, { ...result, disposition: { ...result.disposition, ...patch } })).toBeNull()
    }
  })
  it.each(['packetId', 'packetDigest'])('两侧同缺及单侧缺 %s 均不能确认', (field) => {
    const incomplete = { ...intent, body: JSON.stringify({ ...input, [field]: undefined }) }
    const missing = { ...result, disposition: { ...result.disposition, [field]: undefined } }
    expect(matchIqcReceipt(incomplete, missing)).toBeNull()
    expect(matchIqcReceipt(intent, missing)).toBeNull()
    expect(matchIqcReceipt(incomplete, result)).toBeNull()
  })
})
