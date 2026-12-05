import { webcrypto } from 'node:crypto'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, identityStamp } from '@/auth/identity'
import type { PriceBatchReceipt } from '@/api/erp/sheetPricePreflight'
import { beginPriceAttempt, currentPriceAttempt, priceReceiptMatches, priceSelectionDigest, storedPriceAttempts, updatePriceAttempt }
  from './sheetPriceBatchRecovery'
import type { PriceBatchAttempt } from './sheetPriceBatchRecovery'

const scope = { tenantId: 'tenant', legalEntityKey: 'LE', baseCd: 'BPA', importDiv: 1 }
const key = '87f81d27-be7d-435d-b7b3-02d2f9ba02c5'
const previewId = 'f2a83c33-7d34-4fcb-a590-b3bb8e22d820'
const previewDigest = 'a'.repeat(64)
const selectionDigest = 'b'.repeat(64)

function attempt(): PriceBatchAttempt {
  return { stamp: identityStamp(), scope: { ...scope }, baseDate: '2026-12-04', key, phase: 'PENDING',
    body: { previewId, previewDigest, selectionDigest, reason: '模拟原因', selectedRowIds: ['L:17'] } }
}

function receipt(): PriceBatchReceipt {
  return { commandKey: key, previewId, previewDigest, selectionDigest, decidedAt: '2026-12-04T16:00:00Z', receiptDigest: 'd'.repeat(64),
    scope: { ...scope }, state: 'COMMITTED', errorCode: null,
    rows: [{ rowKey: 'L:17', outcome: 'CREATE', version: { priceId: key, versionNo: '1', contentDigest: 'c'.repeat(64) } }] }
}

afterEach(() => { vi.unstubAllGlobals(); localStorage.clear(); sessionStorage.clear() })

describe('板纸价格命令恢复', () => {
  it('原选中集合摘要与后端规范化线格式一致', async () => {
    vi.stubGlobal('crypto', webcrypto)
    const ids = ['L:17', 'M:87f81d27-be7d-435d-b7b3-02d2f9ba02c5']
    const serialized = `{"domain":"ERPPRICE_SELECTION","payload":{"previewDigest":"${previewDigest}","previewId":"${previewId}","selectedRowIds":["${ids.join('\",\"')}"]},"schemaVersion":"X1-R2-1"}`
    const digest = await webcrypto.subtle.digest('SHA-256', new TextEncoder().encode(serialized))
    expect(await priceSelectionDigest(previewId, previewDigest, ids)).toBe(Buffer.from(digest).toString('hex'))
  })

  it('两侧同缺、单侧缺字段或非有限数均不认领原回执', () => {
    expect(priceReceiptMatches(attempt(), receipt())).toBe(true)
    const missingIntent = attempt()
    const missingReceipt = receipt()
    Reflect.deleteProperty(missingIntent.body, 'selectionDigest')
    Reflect.deleteProperty(missingReceipt, 'selectionDigest')
    expect(priceReceiptMatches(missingIntent, missingReceipt)).toBe(false)
    expect(priceReceiptMatches(attempt(), missingReceipt)).toBe(false)
    const a = attempt(); const r = receipt()
    a.scope.importDiv = Number.NaN; r.scope.importDiv = Number.NaN
    expect(priceReceiptMatches(a, r)).toBe(false)
    const noVersion = receipt()
    Reflect.deleteProperty(noVersion.rows[0]!.version!, 'contentDigest')
    expect(priceReceiptMatches(attempt(), noVersion)).toBe(false)
  })

  it('保存原正文，确认回滚可重试，旧面板只能修改当前值仍匹配的记录', () => {
    const first = attempt()
    const other = { ...attempt(), key: previewId, scope: { ...scope, baseCd: 'BPB' } }
    expect(beginPriceAttempt(first)).toBe(true)
    expect(beginPriceAttempt(other)).toBe(true)
    expect(beginPriceAttempt({ ...first, key: previewId })).toBe(false)
    updatePriceAttempt(first, 'ROLLED_BACK')
    updatePriceAttempt(first)
    expect(currentPriceAttempt(scope, first.baseDate)).toEqual({ ...first, phase: 'ROLLED_BACK' })
    updatePriceAttempt({ ...first, phase: 'ROLLED_BACK' })
    expect(storedPriceAttempts()).toEqual([other])
    localStorage.setItem(AUTH_EPOCH, '另一身份')
    expect(storedPriceAttempts()).toEqual([])
  })
})
