import { beforeEach, describe, expect, it, vi } from 'vitest'
import { matchesIntakeReceipt, sameWorkOrderIntent, saveWorkOrderIntakeRecord, workOrderIntakeRecord } from './workOrderIntakeRecovery'

const identity = vi.hoisted(() => ({ stamp: '现行主体' }))
vi.mock('./identity', () => ({ identityStamp: () => identity.stamp }))

const root = 'abe2439b-5c4e-4878-86b5-cd4445589ea0'
const intent = { executionRequestKey: 'EXEC-01', reservedRoot: root, requestDigest: 'a'.repeat(64) }
const receipt = { intent, workOrderId: root, workOrderNo: 'WO01', snapshotId: '54edce0c-9eb3-4d2f-a192-ee4a4bd4d06b',
  snapshotDigest: 'b'.repeat(64) }
const body = { intent, reservation: { id: root, version: 1, inputDigest: 'c'.repeat(64) },
  authorityVersion: 'version', departmentId: null }

describe('原执行意图建单回执', () => {
  beforeEach(() => { localStorage.clear(); identity.stamp = '现行主体' })

  it('区分缺字段并按 UUID 值匹配同一根', () => {
    const absent = { executionRequestKey: intent.executionRequestKey, reservedRoot: root }
    expect(sameWorkOrderIntent(absent, absent)).toBe(false)
    expect(sameWorkOrderIntent(intent, absent)).toBe(false)
    expect(sameWorkOrderIntent(intent, { ...intent, requestDigest: '' })).toBe(false)
    expect(matchesIntakeReceipt(intent, { ...receipt, snapshotId: null })).toBe(false)
    expect(matchesIntakeReceipt(intent, { ...receipt, workOrderNo: '' })).toBe(false)
    expect(matchesIntakeReceipt(intent, { ...receipt, workOrderId: receipt.snapshotId })).toBe(false)
    expect(matchesIntakeReceipt(intent, { ...receipt, workOrderId: root.toUpperCase() })).toBe(true)
  })

  it('保存整个同键正文并在换身份后丢弃', () => {
    saveWorkOrderIntakeRecord('工单', body)
    expect(workOrderIntakeRecord('工单')).toEqual(body)
    identity.stamp = '另一主体'
    expect(workOrderIntakeRecord('工单')).toBeNull()
    expect(localStorage.getItem('工单')).toBeNull()
  })

  it('拒绝不完整的预约版本', () => {
    saveWorkOrderIntakeRecord('工单', { ...body, reservation: { ...body.reservation, version: Infinity } })
    expect(() => workOrderIntakeRecord('工单')).toThrow('保存的建单请求不完整。')
  })
})
