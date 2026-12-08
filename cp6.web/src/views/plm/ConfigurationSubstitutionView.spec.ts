// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { CFG_SUBSTITUTION_RECOVERY_PREFIX, clearOtherSubstitutionIdentities } from '@/auth/identity'
import { createSubstitutionEditor, matchesSubstitutionReceipt } from '@/stores/configurationSubstitution'
import ConfigurationSubstitutionView from './ConfigurationSubstitutionView.vue'

const api = vi.hoisted(() => ({ read: vi.fn(), submit: vi.fn(), recover: vi.fn(), close: vi.fn() }))
vi.mock('@/api/plm/configurationSubstitution', () => ({ substitutionApi: api }))

const configuration = { owner: 'Main.Plm.ConfigurationRule.v1', id: 'aaaaaaaa-aaaa-4aaa-aaaa-aaaaaaaaaaaa',
  version: '3', digest: 'c'.repeat(64) }
const catalogue = { ...configuration, owner: 'Main.Plm.ConfigurationSubstitution.v1', version: '1' }
const ruleId = 'bbbbbbbb-bbbb-4bbb-bbbb-bbbbbbbbbbbb'
const operationId = 'cccccccc-cccc-4ccc-cccc-cccccccccccc'
const intent = { operationId, kind: 'PUBLICATION', configuration }
const receipt = { ...intent, catalogue, resolution: null }

function envelope<T>(data: T) { return { code: 0, data } }
function page() {
  return mount(ConfigurationSubstitutionView, { props: { configuration, canApprove: true, canChoose: true },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN' })] } })
}
function decision(exact: string, selected = false) {
  const input = JSON.parse(exact)
  return envelope({
    configuration: input.configuration, operationId: input.operationId, kind: 'RESOLUTION', catalogue,
    resolution: {
      status: selected ? 'MATCH' : 'UNKNOWN', reason: selected ? 'EXPLICIT_CHOICE' : 'CHOICE_REQUIRED', catalogue,
      selectedRuleId: selected ? ruleId : null, dependencies: [], furtherChecks: ['REL'],
      candidates: [{ ruleId, reason: 'APPLICABLE', consumption: [] }]
    }
  })
}
function button(wrapper: ReturnType<typeof page>, name: string) {
  const found = wrapper.findAll('button').find(button => button.text() === name)
  if (!found) throw new Error('缺少操作按钮 ' + name)
  return found
}

beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  vi.resetAllMocks()
})

describe('配置替代规则原操作', () => {
  it('按值比较标识并拒绝两侧同缺、单侧缺、空字段及继承字段', () => {
    expect(matchesSubstitutionReceipt(intent, { ...receipt, operationId: operationId.toUpperCase() })).toBe(true)
    expect(matchesSubstitutionReceipt({ ...intent, operationId: undefined }, { ...receipt, operationId: undefined })).toBe(false)
    const { digest, ...withoutDigest } = configuration
    expect(digest).toHaveLength(64)
    expect(matchesSubstitutionReceipt({ ...intent, configuration: withoutDigest },
      { ...receipt, configuration: withoutDigest })).toBe(false)
    expect(matchesSubstitutionReceipt(intent, { ...receipt, configuration: withoutDigest })).toBe(false)
    expect(matchesSubstitutionReceipt(intent, { ...receipt, configuration: { ...configuration, owner: '' } })).toBe(false)
    expect(matchesSubstitutionReceipt(intent,
      { ...receipt, configuration: Object.create(configuration) })).toBe(false)
    const { resolution, ...withoutResolution } = receipt
    expect(resolution).toBeNull()
    expect(matchesSubstitutionReceipt(intent, withoutResolution)).toBe(false)
  })

  it('明确选择生成新原键并绑定先前的准确目录', async () => {
    const wrapper = page()
    await button(wrapper, '活动解析').trigger('click')
    await wrapper.get('textarea').setValue(JSON.stringify({ requiredQuantity: '2' }))
    api.submit.mockImplementationOnce((_kind: string, exact: string) => Promise.resolve(decision(exact)))
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('多个供给组合完整且适用')
    const first = JSON.parse(api.submit.mock.calls[0]![1])
    api.submit.mockImplementationOnce((_kind: string, exact: string) => Promise.resolve(decision(exact, true)))
    await button(wrapper, '明确选用此规则').trigger('click')
    await flushPromises()
    const second = JSON.parse(api.submit.mock.calls[1]![1])
    expect(second.operationId).not.toBe(first.operationId)
    expect(second.choice).toEqual({ catalogue, ruleId })
    expect(wrapper.text()).toContain('选用规则 ' + ruleId)
    wrapper.unmount()
  })

  it('确认回滚按原键原文重试，改稿后作废已回滚的键', async () => {
    const wrapper = page()
    await button(wrapper, '活动解析').trigger('click')
    const draft = JSON.stringify({ requiredQuantity: '2.50' })
    await wrapper.get('textarea').setValue(draft)
    const bounced = { response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } }
    api.submit.mockRejectedValueOnce(bounced).mockRejectedValueOnce(bounced)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    await button(wrapper, '按原键重试').trigger('click')
    await flushPromises()
    expect(api.submit.mock.calls[0]).toEqual(api.submit.mock.calls[1])
    await wrapper.get('textarea').setValue(JSON.stringify({ requiredQuantity: '3.25' }))
    expect(wrapper.findAll('button').some(button => button.text() === '按原键重试')).toBe(false)
    api.submit.mockImplementationOnce((_kind: string, exact: string) => Promise.resolve(decision(exact)))
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(JSON.parse(api.submit.mock.calls[2]![1]).operationId)
      .not.toBe(JSON.parse(api.submit.mock.calls[0]![1]).operationId)
    wrapper.unmount()
  })

  it('切换页签丢弃迟到回执，保留原文并按原键恢复', async () => {
    const wrapper = page()
    await button(wrapper, '活动解析').trigger('click')
    await wrapper.get('textarea').setValue(JSON.stringify({ requiredQuantity: '2' }))
    let finish: ((value: unknown) => void) | undefined
    api.submit.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    await wrapper.get('form').trigger('submit')
    const original: string = api.submit.mock.calls[0]![1]
    await button(wrapper, '替代目录').trigger('click')
    finish?.(decision(original))
    await flushPromises()
    expect(wrapper.text()).not.toContain('活动解析结果')
    await button(wrapper, '活动解析').trigger('click')
    expect(wrapper.text()).not.toContain('活动解析结果')
    const { operationId: originalId } = JSON.parse(original)
    api.recover.mockResolvedValueOnce(envelope({ operationId: originalId, state: 'COMMITTED', result: decision(original).data }))
    await button(wrapper, '查询原操作').trigger('click')
    await flushPromises()
    expect(api.recover).toHaveBeenCalledWith(configuration.id, originalId)
    expect(wrapper.text()).toContain('已读回原操作结果')
    expect(api.submit).toHaveBeenCalledTimes(1)
    wrapper.unmount()
  })

  it('清理换身份后的私有原文，保持其他当前面板的记录', () => {
    const publication = createSubstitutionEditor(configuration, 'PUBLICATION')
    const resolution = createSubstitutionEditor(configuration, 'RESOLUTION')
    const published = publication.begin({ reason: 'SIMULATED' })
    resolution.begin({ requiredQuantity: '2' })
    publication.rollbackConfirmed(published, true)
    publication.replaceDraft('[]')
    expect(Object.keys(sessionStorage).filter(key => key.startsWith(CFG_SUBSTITUTION_RECOVERY_PREFIX))).toHaveLength(1)
    clearOtherSubstitutionIdentities('changed identity')
    expect(Object.keys(sessionStorage).filter(key => key.startsWith(CFG_SUBSTITUTION_RECOVERY_PREFIX))).toHaveLength(0)
  })

  it('未确认提交时保留原键，确认关闭后恢复编辑', async () => {
    const wrapper = page()
    await button(wrapper, '活动解析').trigger('click')
    await wrapper.get('textarea').setValue('{"requiredQuantity":"2"}')
    api.submit.mockRejectedValueOnce({ response: { status: 503, data: { message: 'OPERATIONS_OUTCOME_UNKNOWN' } } })
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    const original = JSON.parse(api.submit.mock.calls[0]![1])
    api.close.mockResolvedValueOnce(envelope({ operationId: original.operationId, state: 'CLOSED', result: null }))
    await button(wrapper, '结束未提交操作').trigger('click')
    await flushPromises()
    expect(api.close).toHaveBeenCalledWith(configuration, original.operationId)
    expect(wrapper.get('fieldset').attributes('disabled')).toBeUndefined()
    expect(wrapper.text()).toContain('原操作已结束')
    wrapper.unmount()
  })

  it('载入规则和从目录准备解析都经编辑状态作废旧草稿', async () => {
    const wrapper = page()
    const member = { item: configuration, unit: configuration }
    const rule = { id: ruleId, required: { bom: configuration, occurrenceId: operationId, material: member },
      provided: [member], scope: { site: configuration, customer: configuration, options: [], activity: 'MANUFACTURE' },
      disposition: 'ALTERNATIVE', rounding: 'EXACT', basisBom: configuration, basisApproval: operationId }
    const current = { reference: catalogue, tag: 'tag', configuration, rules: [rule], reason: 'SIMULATED' }
    api.read.mockResolvedValueOnce(envelope(current))
    await wrapper.findAll('form')[0]!.trigger('submit')
    await flushPromises()
    await button(wrapper, '载入规则到编辑区').trigger('click')
    await wrapper.get('input[maxlength="2000"]').setValue('SIMULATED')
    api.submit.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    await wrapper.findAll('form')[1]!.trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('按原键重试')
    await button(wrapper, '载入规则到编辑区').trigger('click')
    expect(wrapper.text()).not.toContain('按原键重试')
    await button(wrapper, '解析此需求').trigger('click')
    const draft = JSON.parse((wrapper.get('textarea').element as HTMLTextAreaElement).value)
    expect(draft.required.occurrenceId).toBe(operationId)
    expect(draft.available).toEqual([{ material: member, quantity: '' }])
    expect(draft.requiredQuantity).toBe('')
    wrapper.unmount()
  })
})
