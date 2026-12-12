// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createI18n } from 'vue-i18n'
import EstimateCalculationPanel from './EstimateCalculationPanel.vue'
import { type CalculationHead, matchesCalculationReceipt } from './estimateCalculationRecovery'

const mocks = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), stamp: '身份甲' }))
vi.mock('@/api/http', () => ({ default: { get: mocks.get, post: mocks.post } }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', identityStamp: () => mocks.stamp }))

const id = '10000000-0000-4000-8000-000000000001'
const another = '10000000-0000-4000-8000-000000000002'
const runId = '10000000-0000-4000-8000-000000000003'
const inputDigest = 'a'.repeat(64)
const formulaDigest = 'b'.repeat(64)
const resultDigest = 'c'.repeat(64)
const head: CalculationHead = {
  estimateId: id, draftRevision: 2, etag: `"EST-DRAFT:${id}:2"`, inputDigest,
  model: { schemaVersion: 'EST-GENERAL/2', formulaVersion: 'EST-CALC-2', formulaDigest,
    profile: 'GENERAL_MATERIAL', profileRevision: '1' },
  incompleteReasons: [], engineeringReadiness: 'NOT_REQUIRED_FOR_ESTIMATE',
  calculationReadiness: 'READY_TO_CHECK', quoteReadiness: 'OWNER_REQUIRED',
}
const reference = { runId, runNo: 1, inputDigest, resultDigest }
const body = { expectedDraftRevision: 2, expectedInputDigest: inputDigest, expectedFormulaDigest: formulaDigest,
  formulaVersion: 'EST-CALC-2', reason: '核对费率' }
const makeReceipt = (commandKey: string) => ({
  commandKey, estimateId: id, draftRevision: 2, etag: head.etag, reference, formulaDigest, state: 'COMMITTED',
})
const result = {
  estimateId: id, draftRevision: 2, formulaDigest, reference,
  result: {
    currency: 'JPY', outputUnit: 'EA', basisQuality: 'HAS_ASSUMPTIONS', costScope: 'AS_DECLARED',
    quoteReadiness: 'OWNER_REQUIRED', engineeringReadiness: 'NOT_REQUIRED_FOR_ESTIMATE', exclusions: [], assumptions: [],
    tiers: ['1', '3'].map((quantity, index) => ({
      slot: index + 1, quantity, totalCost: quantity, unitCost: '1', proposedPrice: null, proposedAmount: null,
      area: null, markupPercent: null, grossMarginPercent: null,
      lines: [{ lineId: another, label: '原件成本', usageOrigin: 'MANUAL_INPUT', usageQuantity: quantity,
        measureUnit: 'EA', rateAmount: '1', cost: quantity }],
    })),
  },
}

function panel() {
  return mount(EstimateCalculationPanel, {
    props: { head, canEdit: true },
    global: {
      plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })],
      stubs: { ElButton: { template: '<button :type="$attrs.nativeType || \'button\'"><slot /></button>' } },
    },
  })
}

describe('估算计算原结果', () => {
  beforeEach(() => {
    mocks.get.mockReset()
    mocks.post.mockReset()
    mocks.stamp = '身份甲'
    sessionStorage.clear()
  })

  it('两侧同缺或任一侧缺少摘要均不接受回执', () => {
    const intent = { commandKey: another, estimateId: id, identityStamp: mocks.stamp, etag: head.etag, body }
    const receipt = makeReceipt(another.toUpperCase())
    expect(matchesCalculationReceipt(receipt, intent)).toBe(true)
    const { formulaDigest: _receiptDigest, ...withoutReceiptDigest } = receipt
    const { expectedFormulaDigest: _intentDigest, ...withoutIntentDigest } = body
    expect(matchesCalculationReceipt(withoutReceiptDigest, intent)).toBe(false)
    expect(matchesCalculationReceipt(receipt, { ...intent, body: withoutIntentDigest })).toBe(false)
    expect(matchesCalculationReceipt(withoutReceiptDigest, { ...intent, body: withoutIntentDigest })).toBe(false)
    expect(matchesCalculationReceipt({ ...receipt, draftRevision: Number.NaN }, intent)).toBe(false)
  })

  it('响应丢失后重新打开，按原键查询并显示各档实际结果', async () => {
    mocks.post.mockRejectedValueOnce(new Error('回包丢失'))
    const first = panel()
    await first.get('input').setValue('核对费率')
    await first.get('form').trigger('submit')
    await flushPromises()
    const request = mocks.post.mock.calls[0]!
    const command = request[2].headers['Idempotency-Key'] as string
    expect(request[1]).toEqual(body)
    first.unmount()

    mocks.get.mockResolvedValueOnce({ code: 0, data: makeReceipt(command) })
      .mockResolvedValueOnce({ code: 0, data: result })
    const second = panel()
    const recover = second.findAll('button').find(button => button.text() === '查询原计算结果')!
    await recover.trigger('click')
    await flushPromises()
    expect(mocks.get.mock.calls[0]?.[0]).toContain(command)
    expect(second.findAll('details')).toHaveLength(2)
    expect(second.text()).toContain('含显式假设')
    expect(sessionStorage.length).toBe(0)
    second.unmount()
  })

  it('换身份后舍弃迟到的回执和原命令', async () => {
    let complete: (value: unknown) => void = () => undefined
    mocks.post.mockReturnValueOnce(new Promise(resolve => { complete = resolve }))
    const wrapper = panel()
    await wrapper.get('input').setValue('核对费率')
    await wrapper.get('form').trigger('submit')
    const command = mocks.post.mock.calls[0]![2].headers['Idempotency-Key'] as string
    mocks.stamp = '身份乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    complete({ code: 0, data: result, receipt: makeReceipt(command) })
    await flushPromises()
    expect(wrapper.findAll('details')).toHaveLength(0)
    expect(sessionStorage.length).toBe(0)
    wrapper.unmount()
  })
})
