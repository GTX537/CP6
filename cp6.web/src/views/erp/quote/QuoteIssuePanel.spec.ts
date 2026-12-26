import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import QuoteIssuePanel from './QuoteIssuePanel.vue'
import type { QuoteReceipt } from './formalQuoteContract'

const api = vi.hoisted(() => ({ stamp: '业务甲', post: vi.fn(), get: vi.fn(), put: vi.fn() }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', identityStamp: () => api.stamp }))
const root = '4729c2f0-8b72-4a0e-b601-992e45cca841'
const approval = '1476ff64-3ccd-4ce5-8ad6-ebe87ee50791'
const label = '"QTN1:' + root + ':5:' + 'a'.repeat(64) + '"'
const head = { quoteId: root, phase: 'APPROVED', eTag: label, applicationId: approval, versionNo: 0,
  body: { offerKey: 'A', staffCd: 'S', baseCd: 'B' } } as QuoteReceipt

function open() {
  return mount(QuoteIssuePanel, { props: { head, draft: head.body },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] } })
}

beforeEach(() => {
  localStorage.clear()
  api.stamp = '业务甲'
  vi.resetAllMocks()
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: (_: string, fn: () => Promise<void>) => fn(),
  } })
  api.get.mockResolvedValue({ data: head })
})

describe('来源认领和封存', () => {
  it('提交前保存原编号，重挂和查回失败不再发送，身份切换隔离', async () => {
    api.post.mockImplementation(() => {
      expect(localStorage.length).toBe(1)
      return new Promise(() => {})
    })
    const first = open()
    await first.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    first.unmount()
    const second = open()
    await flushPromises()
    expect(second.find('[data-offer-seal]').exists()).toBe(false)
    api.get.mockRejectedValueOnce({ response: { status: 404, headers: { 'cache-control': 'no-store' } } })
    await second.get('[data-offer-recover]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(1)
    expect(api.post).toHaveBeenCalledOnce()
    api.stamp = '业务乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(second.find('[data-offer-recover]').exists()).toBe(false)
    second.unmount()
  })

  it('页面锁不可用或目标已改变时不发写请求', async () => {
    const panel = open()
    api.get.mockResolvedValueOnce({ data: { ...head, eTag: label + 'x' } })
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    expect(panel.text()).toContain('页面锁')
    panel.unmount()
  })
})

describe('操作原件核对', () => {
  it.each(['合法', '双方缺字段', '单侧缺字段', '错误主体', '错误版本', '错误标签', '金额缺失'])('封存答复 %s', async variant => {
    api.post.mockImplementation((_url, input, options) => {
      const request = structuredClone(input)
      const data = {
        commandKey: options.headers['Idempotency-Key'], ifMatch: label, request, outcome: 'COMMITTED',
        revision: 6, versionNo: 1, eTag: '"QTN1:' + root + ':6:' + 'c'.repeat(64) + '"',
        control: { quoteId: root.toUpperCase(), versionNo: 1, revision: 1, status: 'DRAFT',
          digest: 'b'.repeat(64), net: '123.45', currency: 'CNY',
          eTag: '"QTN-CONTROL:' + root + ':1:1"' },
      }
      if (variant === '双方缺字段') { delete input.approvalId; delete request.approvalId }
      if (variant === '单侧缺字段') delete request.approvalId
      if (variant === '错误主体') data.control.quoteId = approval
      if (variant === '错误版本') data.control.versionNo++
      if (variant === '错误标签') data.ifMatch = data.eTag
      if (variant === '金额缺失') data.control.net = ''
      return { data }
    })
    const panel = open()
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    expect(localStorage.length).toBe(variant === '合法' ? 0 : 1)
    expect(!!panel.emitted('applied')).toBe(variant === '合法')
    panel.unmount()
  })

  it.each([
    [404, 'RESOURCE_NOT_FOUND', false], [409, 'LOCK_BUSY', true],
    [409, 'SOURCE_OFFER_CONFLICT', false], [503, 'TECHNICAL_RETRY', true],
    [503, 'OPERATIONS_OUTCOME_UNKNOWN', true], [412, 'QUOTE_STALE', false],
  ] as const)('首次提交拒绝 %s %s', async (status, code, retained) => {
    api.post.mockRejectedValueOnce({ response: { status, data: { code }, headers: { 'cache-control': 'no-store' } } })
    const panel = open()
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(retained ? 1 : 0)
    expect(panel.emitted('applied')).toBeUndefined()
    panel.unmount()
  })
})

describe('办理要约', () => {
  const draft = {
    title: '校准', legalEntityKey: 'L', baseCd: 'B', staffCd: 'S', offerKey: 'A',
    mode: 'STANDARD_FORMAL', manualOriginReason: '客户委托', lines: [],
    customer: { owner: 'Main.BP', id: approval, version: '1', digest: 'd'.repeat(64), purpose: 'QUOTE_READ' },
    terms: { qtnNotes: Array(15).fill(null), calcNotes: Array(8).fill(null), memo: Array(3).fill(null), printTotal: true },
  }
  it('选择已受理来源，改稿后失效，重新选择才能保存', async () => {
    const panel = open()
    const current = { ...head, phase: 'DRAFT', body: draft }
    await panel.setProps({ head: current, draft })
    api.get.mockResolvedValue({ data: current })
    api.post.mockResolvedValue({ data: { quoteId: root, kind: 'INTAKE', handoffId: approval, intakeId: ' 受理单 ',
      ifMatch: label, customer: approval.toUpperCase(), offerKey: 'A', context: '已核候选',
      expiresAt: new Date(Date.now() + 600000).toISOString() } })
    await panel.get('[data-offer-kind]').setValue('INTAKE')
    await panel.get('[data-offer-id]').setValue(approval.toUpperCase())
    await panel.get('[data-offer-lookup]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('受理单')
    await panel.setProps({ draft: { ...draft, title: '修改标题' } })
    expect(panel.find('[data-offer-save]').exists()).toBe(false)
    await panel.get('[data-offer-lookup]').trigger('click')
    await flushPromises()
    api.put.mockImplementation((_url, input, options) => ({ data: {
      commandKey: options.headers['Idempotency-Key'], ifMatch: label, request: input, outcome: 'COMMITTED',
      revision: 6, versionNo: 0, eTag: '"QTN1:' + root + ':6:' + 'e'.repeat(64) + '"',
    } }))
    await panel.get('[data-offer-save]').trigger('click')
    await flushPromises()
    expect(api.put.mock.calls[0]?.[1].body.title).toBe('修改标题')
    expect(panel.emitted('applied')).toEqual([[root]])
    panel.unmount()
  })
  it('按准确父版预览，改号使预览失效，回包仅切到新根', async () => {
    const panel = open()
    const current = { ...head, body: draft, phase: 'SEALED', versionNo: 1 }
    await panel.setProps({ head: current, draft })
    api.get.mockResolvedValue({ data: current })
    api.post.mockImplementation((url, input, options) => url.endsWith('/preview') ? { data: input } : { data: {
      commandKey: options.headers['Idempotency-Key'], ifMatch: label, request: input, outcome: 'COMMITTED',
      revision: 1, versionNo: 0, eTag: '"QTN1:' + input.quoteId + ':1:' + 'c'.repeat(64) + '"',
    } })
    await panel.get('[data-offer-number]').setValue('B')
    await panel.get('[data-offer-preview]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-offer-copy]').exists()).toBe(true)
    await panel.get('[data-offer-number]').setValue('C')
    expect(panel.find('[data-offer-copy]').exists()).toBe(false)
    await panel.get('[data-offer-preview]').trigger('click')
    await flushPromises()
    await panel.get('[data-offer-copy]').trigger('click')
    await flushPromises()
    const request = api.post.mock.calls[2]?.[1]
    expect(request.copy).toMatchObject({ parent: root, version: 1, offerKey: 'C' })
    expect(request.quoteId).not.toBe(root)
    expect(panel.emitted('applied')).toEqual([[request.quoteId]])
    panel.unmount()
  })
})

describe('原编号去留', () => {
  it.each([
    [404, 'RESOURCE_NOT_FOUND'], [403, 'FORBIDDEN'], [409, 'COMMAND_KEY_REUSED'],
    [412, 'QUOTE_SOURCE_STALE'], [412, 'QUOTE_CONTEXT_STALE'], [422, 'QUOTE_INVALID'],
    [503, 'OPERATIONS_OUTCOME_UNKNOWN'], [0, '断线'],
  ] as const)('同号再发后收到 %s %s，保留编号且只能查回', async (status, code) => {
    const failure = (n: number, reason: string) => ({ response: { status: n, data: { code: reason },
      headers: { 'cache-control': 'no-store' } } })
    api.post.mockRejectedValueOnce(failure(503, 'TECHNICAL_RETRY'))
      .mockRejectedValueOnce(status === 0 ? Error(code) : failure(status, code))
    const panel = open()
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    await panel.get('[data-offer-retry]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenCalledTimes(2)
    expect(api.post.mock.calls[0]).toEqual(api.post.mock.calls[1])
    expect(localStorage.length).toBe(1)
    expect(panel.find('[data-offer-recover]').exists()).toBe(true)
    expect(panel.find('[data-offer-retry]').exists()).toBe(false)
    panel.unmount()
  })
})
