import { beforeEach, describe, expect, it, vi } from 'vitest'
import { matchIqcReceipt, readIqcAttempt, writeIqcAttempt, type IqcAttempt } from './iqcPurchaseRecovery'

const identity = vi.hoisted(() => ({ stamp: '测试主体 A' }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => identity.stamp }))
vi.mock('@/api/wms/iqcPurchase', () => ({ iqcPaths: { REGISTER: 'tasks', MEASURE: 'measurements' } }))

const taskId = '12345678-abcd-1234-abcd-123456789abc'
const source = 'feedface-abcd-1234-abcd-123456789abc'
const part = 'deadcafe-abcd-1234-abcd-123456789abc'
const key = 'abcdef34-5678-abcd-ef12-345678abcd90'

function command(): IqcAttempt {
  return { stamp: identity.stamp, key, action: 'MEASURE', receiptId: source, partId: part, taskId, etag: '"原标签"',
    body: '{"value":"1.00"}', recovery: 'UNKNOWN' }
}

function receipt() {
  return { action: 'MEASURE', requestKey: key, receiptId: source, partId: part, taskId, state: 'COMMITTED',
    revision: 2, observationSnapshotRef: 'a'.repeat(64) }
}

describe('采购来料检验的原键回执', () => {
  beforeEach(() => {
    identity.stamp = '测试主体 A'
    sessionStorage.clear()
  })

  it('按值匹配原键、收货叶和任务标识', () => {
    expect(matchIqcReceipt(command(), { ...receipt(), taskId: taskId.toUpperCase(), requestKey: key.toUpperCase() })).toBe(taskId)
    expect(matchIqcReceipt(command(), { ...receipt(), partId: source })).toBeNull()
  })

  it('意图与结果同缺或单侧缺字段均不相等', () => {
    const { receiptId: _, ...incompleteCommand } = command()
    const { receiptId: __, ...incompleteReceipt } = receipt()
    expect(matchIqcReceipt(incompleteCommand, incompleteReceipt)).toBeNull()
    expect(matchIqcReceipt(command(), incompleteReceipt)).toBeNull()
    expect(matchIqcReceipt(incompleteCommand, receipt())).toBeNull()
    expect(matchIqcReceipt(command(), { ...receipt(), observationSnapshotRef: undefined })).toBeNull()
    expect(matchIqcReceipt(command(), { ...receipt(), revision: Infinity })).toBeNull()
    expect(matchIqcReceipt(command(), Object.create(receipt()))).toBeNull()
  })

  it('按原键保存原正文，同身份可重试，换身份即清除', () => {
    const first = { ...command(), recovery: 'TECHNICAL_RETRY' as const }
    writeIqcAttempt(first)
    expect(readIqcAttempt()).toEqual(first)
    identity.stamp = '测试主体 B'
    expect(readIqcAttempt()).toBeNull()
    identity.stamp = '测试主体 A'
    expect(readIqcAttempt()).toBeNull()
  })
})
