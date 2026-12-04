import { describe, expect, it } from 'vitest'
import { exactPriceFields } from './sheetPriceObservation'

describe('价格预检观察匹配', () => {
  it('匹配两端实际存在的准确版本', () => {
    const left = { revision: '1', id: 'P', importDiv: 2 }
    expect(exactPriceFields(left, { ...left }, ['revision', 'id', 'importDiv'])).toBe(true)
    expect(exactPriceFields(left, { ...left, revision: '2' }, ['revision', 'id', 'importDiv'])).toBe(false)
  })

  it('两侧同缺、单侧缺、空字符串和非有限数都不匹配', () => {
    expect(exactPriceFields({}, {}, ['id'])).toBe(false)
    expect(exactPriceFields({ id: 'P' }, {}, ['id'])).toBe(false)
    expect(exactPriceFields({ id: '' }, { id: '' }, ['id'])).toBe(false)
    expect(exactPriceFields({ id: null }, { id: null }, ['id'])).toBe(false)
    expect(exactPriceFields({ importDiv: Infinity }, { importDiv: Infinity }, ['importDiv'])).toBe(false)
  })
})
