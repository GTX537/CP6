import { describe, expect, it } from 'vitest'
import { exposureObservation } from './creditExposure'

const partnerId = '8ecb8214-9592-4701-834d-2a55faff94c0'
const cell = (amount: string) => ({ visibility: 'VISIBLE', value: { currency: 'CNY', amount } })
const exposure = {
  completeness: 'COMPLETE', sourceAsOf: '2026-12-07T07:04:00.000Z',
  arBookedExposure: cell('70'), orderUnbilledExposure: cell('20'),
  activeReservedDelta: cell('0.00000001'), totalExposure: cell('90.00000001'),
}

describe('订单信用敞口观察', () => {
  it('按 UUID 值匹配并保留精确金额字符串', () => {
    expect(exposureObservation({ partnerId, exposure }, partnerId.toUpperCase())).toEqual({
      sourceAsOf: exposure.sourceAsOf, arBooked: '70', unbilled: '20', reserved: '0.00000001',
      total: '90.00000001', currency: 'CNY',
    })
  })
  it('两侧同缺伙伴身份或只缺其中一侧均保留 UNKNOWN', () => {
    expect(exposureObservation({ exposure }, undefined)).toBe('UNKNOWN')
    expect(exposureObservation({ exposure }, partnerId)).toBe('UNKNOWN')
    expect(exposureObservation({ partnerId, exposure }, undefined)).toBe('UNKNOWN')
  })
  it('缺少任一金额单元的值或来源时间时保持 UNKNOWN', () => {
    expect(exposureObservation({ partnerId, exposure: { ...exposure, activeReservedDelta: { visibility: 'VISIBLE' } } }, partnerId))
      .toBe('UNKNOWN')
    expect(exposureObservation({ partnerId, exposure: { ...exposure, sourceAsOf: '' } }, partnerId)).toBe('UNKNOWN')
  })
  it('保持字段遮罩状态', () => {
    const hidden = { visibility: 'REDACTED', value: null }
    expect(exposureObservation({ partnerId, exposure: {
      completeness: 'UNKNOWN', arBookedExposure: hidden, orderUnbilledExposure: hidden,
      activeReservedDelta: hidden, totalExposure: hidden,
    } }, partnerId)).toBe('REDACTED')
  })
})
