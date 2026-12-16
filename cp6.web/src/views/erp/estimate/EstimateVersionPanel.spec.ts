// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createI18n } from 'vue-i18n'
import { normalizeEstimateTag } from './estimateCalculationRecovery'
import EstimateCalculationPanel from './EstimateCalculationPanel.vue'
import { matchesVersionReceipt, type VersionIntent } from './estimateVersionRecovery'
const mocks = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), stamp: '身份甲' }))
vi.mock('@/api/http', () => ({ default: { get: mocks.get, post: mocks.post } }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', identityStamp: () => mocks.stamp }))

const estimateId = 'abcdefab-0000-4000-8000-000000000001'
const runId = 'abcdefab-0000-4000-8000-000000000002'
const planId = 'abcdefab-0000-4000-8000-000000000003'
const digest = 'a'.repeat(64)
const reference = { runId, runNo: 1, inputDigest: digest, resultDigest: digest }
const version = { estimateId, versionNo: 1, digest }
const head = { estimateId, draftRevision: 2, etag: `"EST-DRAFT:${estimateId}:2"`, inputDigest: digest,
  model: { schemaVersion: 'EST-GENERAL/2', formulaVersion: 'EST-CALC-2', formulaDigest: digest,
    profile: 'GENERAL_MATERIAL', profileRevision: '1' }, incompleteReasons: [], engineeringReadiness: 'UNKNOWN',
  calculationReadiness: 'READY_TO_CHECK', quoteReadiness: 'OWNER_REQUIRED' }
const run = { estimateId, draftRevision: 2, formulaDigest: digest, reference,
  result: { currency: 'CNY', outputUnit: 'EA', basisQuality: 'OWNER_SOURCED', costScope: 'AS_DECLARED',
    quoteReadiness: 'OWNER_REQUIRED', engineeringReadiness: 'UNKNOWN', exclusions: [], assumptions: [],
    tiers: [{ slot: 1, quantity: '1', totalCost: '1', unitCost: '1', proposedPrice: null, proposedAmount: null,
      area: null, markupPercent: null, grossMarginPercent: null, lines: [{ lineId: runId, label: '服务',
        usageOrigin: 'MANUAL_INPUT', usageQuantity: '1', measureUnit: 'EA', rateAmount: '1', cost: '1' }] }] } }
const preview = { estimateId, draftRevision: 2, run: reference, model: head.model, canApply: true,
  requiredAssumptionAcknowledgements: [], issues: [], plan: { planId, digest, expiresAt: '2030-01-01T00:00:00.000Z' },
  disclosure: { declaredMaterialIdentityIds: [], excludedMaterialIds: [], manualUsageLineIds: [runId], unresolvedFields: [], digest } }
function panel() {
  return mount(EstimateCalculationPanel, { props: { head, canEdit: true },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })],
      stubs: { ElButton: { template: '<button type="button"><slot /></button>' } } } })
}
async function calculate() {
  mocks.post.mockImplementationOnce((_url, _input, config) => ({ code: 0, data: run, receipt: {
    commandKey: config.headers['Idempotency-Key'], estimateId, draftRevision: 2, etag: head.etag, reference,
    formulaDigest: digest, state: 'COMMITTED' } }))
  const vm = panel()
  await vm.get('input').setValue('重算')
  await vm.get('form').trigger('submit')
  await flushPromises()
  expect(vm.text()).toContain('仅测算成本')
  await vm.get('[data-test="purpose"]').setValue('供产品参考')
  return vm
}
describe('版本封存与原键恢复', () => {
  it('接受真实 Main eTag，拒绝冲突与空标签', () => {
    const { etag, ...body } = head
    expect(normalizeEstimateTag({ ...body, eTag: etag })).toEqual(head)
    expect(normalizeEstimateTag({ ...head, eTag: '错误标签' })).toBeUndefined()
    expect(normalizeEstimateTag({ ...body, eTag: '' })).toBeUndefined()
  })
  it('两侧同缺、单侧缺、无穷数、空摘要、跨根回执均无效', () => {
    const intent: VersionIntent = { identityStamp: '身份甲', commandKey: planId, estimateId, etag: head.etag,
      operation: 'SEAL', run: reference, body: { expectedDraftRevision: 2, plan: preview.plan,
        acknowledgedAssumptions: [], acknowledgedDisclosureDigest: digest, reason: '明示用途' } }
    const receipt = { commandKey: planId.toUpperCase(), estimateId, operation: 'SEAL', outcome: 'APPLIED',
      draftRevision: 2, run: reference, version, receiptHash: digest, planDigest: digest, disclosureDigest: digest,
      control: { version, state: 'AVAILABLE', controlRevision: 1, etag: `"EST-CONTROL:${estimateId}:1:1"` } }
    expect(matchesVersionReceipt(receipt,intent)).toBe(true)
    const { resultDigest: _removed, ...bad } = reference
    const wrong = { ...intent, run: bad } as VersionIntent
    expect(matchesVersionReceipt(receipt,wrong)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, run: bad },intent)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, run: bad },wrong)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, version: { ...version, versionNo: Infinity } },intent)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, receiptHash: '' },intent)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, estimateId: runId },intent)).toBe(false)
  })
  beforeEach(() => { sessionStorage.clear(); mocks.stamp = '身份甲'; mocks.post.mockReset(); mocks.get.mockReset() })
  it('先确认，再提交，未知重开同键同体，换身份丢弃', async () => {
    const vm = await calculate()
    mocks.post.mockResolvedValueOnce({ code: 0, data: preview })
    await vm.get('[data-test="preview"]').trigger('click')
    await flushPromises()
    expect(vm.get('[data-test="seal"]').attributes('disabled')).toBeDefined()
    await vm.get('[data-test="reason"]').setValue('保存依据')
    await vm.get('[data-test="ack"]').setValue(true)
    mocks.post.mockRejectedValueOnce(new Error('断连'))
    await vm.get('[data-test="seal"]').trigger('click')
    await flushPromises()
    const call = mocks.post.mock.calls[2]!
    expect(call[1].acknowledgedDisclosureDigest).toBe(digest)
    vm.unmount()
    const second = panel()
    mocks.post.mockRejectedValueOnce(new Error('断连'))
    await second.get('[data-test="retry"]').trigger('click')
    await flushPromises()
    const retry = mocks.post.mock.calls[3]!
    expect(retry[1]).toEqual(call[1])
    expect(retry[2].headers).toEqual(call[2].headers)
    mocks.stamp = '身份乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(second.find('[data-test="retry"]').exists()).toBe(false)
    second.unmount()
  })
  it('说明变动使在途预览失效', async () => {
    const vm = await calculate()
    let resolve!: (value: unknown) => void
    mocks.post.mockReturnValueOnce(new Promise(r => { resolve = r }))
    await vm.get('[data-test="preview"]').trigger('click')
    await vm.get('[data-test="purpose"]').setValue('新意图')
    resolve({ code: 0, data: preview })
    await flushPromises()
    expect(vm.find('[data-test="ack"]').exists()).toBe(false)
    vm.unmount()
  })
  it('已确认回滚允许放弃原正文，重新预览后生成新键', async () => {
    const vm = await calculate()
    const keys = []
    for (const note of ['第一次','更改用途']) {
      await vm.get('[data-test="purpose"]').setValue(note)
      mocks.post.mockResolvedValueOnce({ code: 0, data: preview })
      await vm.get('[data-test="preview"]').trigger('click')
      await flushPromises()
      await vm.get('[data-test="reason"]').setValue('保存依据')
      await vm.get('[data-test="ack"]').setValue(true)
      mocks.post.mockRejectedValueOnce({ isAxiosError: true, response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
      await vm.get('[data-test="seal"]').trigger('click')
      await flushPromises()
      keys.push(mocks.post.mock.calls.at(-1)![2].headers['Idempotency-Key'])
      expect(vm.find('[data-test="retry"]').exists()).toBe(true)
      await vm.get('[data-test="revise"]').trigger('click')
    }
    expect(keys[0]).not.toBe(keys[1])
    vm.unmount()
  })
  it('切换草稿后丢弃迟到的历史版本', async () => {
    const vm = panel()
    let resolve!: (value: unknown) => void
    mocks.post.mockReturnValueOnce(new Promise(r => { resolve = r }))
    await vm.get('[data-test="history"]').trigger('click')
    await vm.setProps({ head: { ...head, estimateId: runId } })
    resolve({ code: 0, data: { items: [{ reference: version, state: 'AVAILABLE', purposeNote: '旧版本' }] } })
    await flushPromises()
    expect(vm.text()).not.toContain('旧版本')
    vm.unmount()
  })
  it('撤回绑定所选版本与控制，旧 ETag 失败后提示重新读取', async () => {
    const vm = panel()
    const etag = `"EST-CONTROL:${estimateId}:1:1"`
    mocks.post.mockResolvedValueOnce({ code: 0, data: { items: [
      { reference: version, state: 'AVAILABLE', purposeNote: '原依据', controlRevision: 1, etag },
    ] } })
    await vm.get('[data-test="history"]').trigger('click')
    await flushPromises()
    const button = (name: string) => vm.findAll('button').find(b => b.text() === name)!
    await button('撤回版本').trigger('click')
    await vm.get('.versions input').setValue('撤回这一版')
    mocks.post.mockRejectedValueOnce({ isAxiosError: true, response: { status: 412, data: { message: 'EST_CONTROL_STALE' } } })
    await button('确认撤回').trigger('click')
    await flushPromises()
    expect(mocks.post.mock.calls[1]![1].version).toEqual(version)
    expect(mocks.post.mock.calls[1]![2].headers['If-Match']).toBe(etag)
    expect(vm.text()).toContain('控制状态已变更，请重新读取')
    expect(vm.find('[data-test="retry"]').exists()).toBe(false)
    expect(vm.text()).not.toContain('撤回版本')
    vm.unmount()
  })
})
