import { describe, expect, it } from 'vitest'
import { resourceWriteOperationState, matchResourceWriteReceipt } from './machineResourceWriteRecovery'

const operation = '50000000-0000-4000-8000-000000000001'
const resource = '2abc0000-0000-4000-8000-000000000001'
const receipt = { operationId: operation, objectId: resource, kind: 'MACHINE', version: '2', digest: 'a'.repeat(64), changed: true }

describe('设备资料写入原结果匹配', () => {
  it('用 UUID 值匹配，拒绝其他设备和请求', () => {
    expect(matchResourceWriteReceipt(receipt, operation, resource.toUpperCase())).toBe(true)
    expect(matchResourceWriteReceipt(receipt, operation, operation)).toBe(false)
    expect(matchResourceWriteReceipt(receipt, resource, resource)).toBe(false)
  })

  it('任一必需字段缺失、空白或无效均不匹配', () => {
    for (const key of Object.keys(receipt)) {
      const omitted: Record<string, unknown> = { ...receipt }
      delete omitted[key]
      expect(matchResourceWriteReceipt(omitted, operation, resource)).toBe(false)
      expect(matchResourceWriteReceipt({ ...receipt, [key]: null }, operation, resource)).toBe(false)
      expect(matchResourceWriteReceipt({ ...receipt, [key]: '' }, operation, resource)).toBe(false)
    }
    expect(matchResourceWriteReceipt({}, undefined, undefined)).toBe(false)
    expect(matchResourceWriteReceipt(receipt, undefined, resource)).toBe(false)
    expect(resourceWriteOperationState({ state: 'COMMITTED', result: {} }, undefined, undefined)).toBeNull()
    expect(resourceWriteOperationState({ operationId: operation, state: 'UNKNOWN', result: receipt }, operation, resource)).toBeNull()
    expect(resourceWriteOperationState({ operationId: operation, resourceId: resource, kind: 'MACHINE', state: 'CLOSED' },
      operation, resource)).toBe('CLOSED')
    expect(resourceWriteOperationState({ operationId: operation, kind: 'MACHINE', state: 'CLOSED' },
      operation, resource)).toBeNull()
  })
})
