import { describe, expect, it } from 'vitest'
import { matchInboundOriginal } from './inboundOriginalResult'

const key = 'd1000000-0000-4000-8000-000000001001'

describe('入库原结果匹配', () => {
  it('同一原键按 UUID 值匹配，拒绝迟到的其他原键', () => {
    expect(matchInboundOriginal(key.toUpperCase(), { requestKey: key, status: 'UNKNOWN' })).toEqual({ status: 'UNKNOWN' })
    expect(matchInboundOriginal(key, { requestKey: 'd1000000-0000-4000-8000-000000001002', status: 'POSTED' })).toBeNull()
  })

  it('两侧同时缺键或任一侧缺字段时拒绝采用', () => {
    expect(matchInboundOriginal(undefined, { status: 'POSTED' })).toBeNull()
    expect(matchInboundOriginal(key, { status: 'POSTED' })).toBeNull()
    expect(matchInboundOriginal(undefined, { requestKey: key, status: 'POSTED' })).toBeNull()
    expect(matchInboundOriginal(key, { requestKey: key })).toBeNull()
    expect(matchInboundOriginal(key, { requestKey: null, status: 'POSTED' })).toBeNull()
    expect(matchInboundOriginal(key, { requestKey: key, status: 'POSTED' })).toBeNull()
    expect(matchInboundOriginal(key, { requestKey: key, status: 'POSTED', receiptNo: '' })).toBeNull()
    expect(matchInboundOriginal(key, { requestKey: key, status: 'POSTED', receiptNo: 'RC1' }))
      .toEqual({ status: 'POSTED', receiptNo: 'RC1' })
    expect(matchInboundOriginal(key, Object.create({ requestKey: key, status: 'POSTED' }))).toBeNull()
  })
})
