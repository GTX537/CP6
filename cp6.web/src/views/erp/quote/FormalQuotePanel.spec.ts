import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import FormalQuotePanel from './FormalQuotePanel.vue'
import { matchesQuote, quoteDiff, type QuoteIntent, type QuoteReceipt } from './formalQuote'

const mock = vi.hoisted(() => ({ stamp: '甲', post: vi.fn(), get: vi.fn() }))
vi.mock('@/api/http', () => ({ default: { get: mock.get, post: mock.post } }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', identityStamp: () => mock.stamp }))

const root = '34a9b6f1-0d5a-4bb9-9872-298d6a162b18'
const operation = '19b6bd41-17a8-44ca-beba-c40ba90c87e1'
const digest = 'a'.repeat(64)
const body = { title: '校准', legalEntityKey: 'L', baseCd: 'B01', staffCd: 'S01', offerKey: 'OFFER',
  mode: 'STANDARD_FORMAL', manualOriginReason: '委托', lines: [], terms: { qtnNotes: Array(15).fill(null), calcNotes: Array(8).fill(null), memo: Array(3).fill(null), printTotal: true } }
const command = { operationId: operation, quoteId: root, action: 'CREATE', reason: '委托', body }
const intent = { identityStamp: '甲', command, status: 'UNKNOWN' } as QuoteIntent
const receipt = {
  ...command, revision: 1, versionNo: 0, phase: 'DRAFT', intentDigest: digest,
  eTag: `"QTN1:${root}:1:${digest}"`, evidenceMode: 'DEMO', body, request: command, outcome: 'COMMITTED',
} as unknown as QuoteReceipt

function open() {
  const i18n = createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })
  return mount(FormalQuotePanel, { global: { plugins: [i18n] }, props: { legacy: { baseCd: 'B01', staffCd: 'S01', details: [] } } })
}

beforeEach(() => {
  sessionStorage.clear()
  mock.get.mockReset()
  mock.post.mockReset()
  mock.stamp = '甲'
})

describe('报价原键和当前读门', () => {
  it('在录入前说明行数及审批快照限制', () => {
    const page = open()
    expect(page.text()).toContain('最多 200 行')
    expect(page.text()).toContain('256 KiB')
    page.unmount()
  })
  it('摘要裁剪不生成可写草稿，按稳定行标识比对价格和条款', async () => {
    mock.get.mockResolvedValueOnce({ data: {
      quoteId: root, revision: 3, versionNo: 1, phase: 'SEALED', title: '工时', gross: '13001',
      redactedFields: ['net', 'tax', 'gross'], evidenceMode: 'DEMO',
    } })
    const panel = open()
    await panel.get('[data-root]').setValue(root)
    await panel.get('[data-summary]').trigger('click')
    await flushPromises()
    expect(panel.get('[data-summary-result]').text()).toContain('隐藏')
    expect(panel.text()).not.toContain('13001')
    expect(panel.find('[data-title]').exists()).toBe(false)
    expect(quoteDiff({ lines: [{ lineId: root, unitPrice: '10' }] },
      { lines: [{ lineId: root, unitPrice: '12' }] })).toEqual([{ path: 'lines.' + root + '.unitPrice', before: '10', after: '12' }])
    panel.unmount()
  })
  it('按 UUID 值匹配，拒绝双缺、单缺、另一个根及非有限修订', () => {
    expect(matchesQuote(intent, { ...receipt, quoteId: root.toUpperCase() })).toBe(true)
    for (const field of ['quoteId', 'operationId', 'action'] as const) {
      const left = structuredClone(intent)
      const right = structuredClone(receipt)
      Reflect.deleteProperty(left.command, field)
      expect(matchesQuote(left, receipt)).toBe(false)
      Reflect.deleteProperty(right, field)
      expect(matchesQuote(left, right)).toBe(false)
      expect(matchesQuote(intent, right)).toBe(false)
    }
    expect(matchesQuote(intent, { ...receipt, quoteId: operation })).toBe(false)
    expect(matchesQuote(intent, { ...receipt, revision: NaN })).toBe(false)
    expect(matchesQuote(intent, { ...receipt, eTag: '' })).toBe(false)
  })

  it('写入前同步保存 UNKNOWN，卸载重挂仅回查原键，换身份不回显', async () => {
    mock.post.mockImplementation(() => new Promise(() => {}))
    mock.get.mockRejectedValue({ response: { status: 404 } })
    const first = open()
    await first.get('[data-create]').trigger('click')
    expect(mock.post).toHaveBeenCalledTimes(1)
    const sent = mock.post.mock.calls[0]![1]
    const saved = JSON.parse(sessionStorage.getItem('cp6.qtn.intent.v1')!)
    expect(saved).toMatchObject({ status: 'UNKNOWN', identityStamp: '甲', command: sent })
    first.unmount()
    const second = open()
    await flushPromises()
    expect(mock.get).toHaveBeenCalledWith('/quotations/formal/operations/' + sent.operationId)
    expect(second.find('[data-recover]').exists()).toBe(true)
    expect(mock.post).toHaveBeenCalledTimes(1)
    mock.stamp = '乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(sessionStorage.getItem('cp6.qtn.intent.v1')).toBeNull()
    second.unmount()
  })

  it('同根同键仍核原正文、动作结果与强标签，缺必需字段或篡改均拒绝', () => {
    for (const wrong of [
      { request: null }, { request: { ...command, reason: '其他' } },
      { request: { ...command, body: { ...body, title: '其他' } } },
      { body: { ...body, staffCd: '他人' } }, { phase: 'SEALED' },
      { eTag: `"QTN1:${root}:1:other:${digest}"` }, { evidenceMode: 'UNKNOWN' },
    ]) expect(matchesQuote(intent, { ...receipt, ...wrong } as QuoteReceipt)).toBe(false)
    for (const field of ['title', 'legalEntityKey', 'baseCd', 'staffCd', 'offerKey', 'manualOriginReason']) {
      const left = structuredClone(intent)
      const right = structuredClone(receipt)
      Reflect.deleteProperty(left.command.body!, field)
      Reflect.deleteProperty(right.body, field)
      expect(matchesQuote(left, right)).toBe(false)
      expect(matchesQuote(intent, right)).toBe(false)
    }
  })

  it('明确回滚同体同键重试，改稿后不用旧键，暂时拒绝保留恢复', async () => {
    mock.post.mockRejectedValueOnce({ response: { status: 503, data: { code: 'TECHNICAL_RETRY' } } })
      .mockRejectedValueOnce({ response: { status: 409, data: { code: 'LOCK_BUSY' } } })
      .mockRejectedValueOnce({ response: { status: 422, data: { code: 'QUOTE_INVALID' } } })
    const panel = open()
    await panel.get('[data-create]').trigger('click')
    await flushPromises()
    await panel.get('[data-retry]').trigger('click')
    await flushPromises()
    expect(mock.post.mock.calls[0]![1]).toEqual(mock.post.mock.calls[1]![1])
    await panel.get('[data-title]').setValue('另一个意图')
    await panel.get('[data-create]').trigger('click')
    await flushPromises()
    expect(mock.post.mock.calls[2]![1].operationId).not.toBe(mock.post.mock.calls[0]![1].operationId)
    expect(sessionStorage.getItem('cp6.qtn.intent.v1')).toBeNull()
    panel.unmount()
  })

  it('切根后丢弃迟到结果，清空也不回填', async () => {
    let resolve!: (value: unknown) => void
    mock.get.mockImplementationOnce(() => new Promise(done => { resolve = done }))
    const panel = open()
    await panel.get('[data-root]').setValue(root)
    await panel.get('[data-load]').trigger('click')
    await panel.get('[data-root]').setValue(operation)
    resolve({ data: receipt })
    await flushPromises()
    expect(panel.find('[data-phase]').exists()).toBe(false)
    await panel.get('[data-reset]').trigger('click')
    expect((panel.get('[data-root]').element as HTMLInputElement).value).toBe('')
    panel.unmount()
  })
})
