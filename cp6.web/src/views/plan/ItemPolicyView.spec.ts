import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { defineComponent } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { matchesPolicyReceipt, policyRecovery } from '@/auth/itemPolicyRecovery'
import type { PolicyBasis, PolicyIntent } from '@/api/plan/itemPolicyOwner'
import ItemPolicyView from './ItemPolicyView.vue'

const api = vi.hoisted(() => ({ lookup: vi.fn(), choices: vi.fn(), history: vi.fn(), preview: vi.fn(), write: vi.fn(), original: vi.fn() }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (text: string) => text }) }))
vi.mock('@/api/erp/uomProfiles', () => ({ productUnitApi: { lookup: api.lookup } }))
vi.mock('@/api/plan/itemPolicyOwner', () => ({ itemPolicyOwner: api }))

const operationId = '78c368bc-af6a-4f70-b9b4-69391613f281'
const versionId = '8e5d45a5-b70e-49d7-98d4-edf20138b92c'
const control = '42715b89-def0-4fbe-84cf-e9427003af81'
const ref = { owner: 'SIMULATED', id: versionId, version: '1', digest: '0'.repeat(64) }
const basis: PolicyBasis = { itemCd: 'SIM', siteCode: 'SIM-A', unitCode: '个', scope: {
  product: ref, site: ref, mapping: ref, revision: ref, configuration: ref, unit: ref,
  unitBindingVersion: '1', unitBindingDigest: ref.digest, purpose: 'SIMULATED', activity: '', source: '',
} }
const at = '2027-01-01T00:00:00.000Z'
const run: PolicyIntent = { kind: 'RUN', body: { operationId, point: { scope: basis.scope, at }, expectedVersion: versionId, expectedControl: control } }
const receipt = { kind: 'RUN', operationId, versionId, control, at, draftId: null }

const input = defineComponent({ props: ['modelValue'], emits: ['update:modelValue', 'input'],
  template: `<div><input :value="modelValue" @input="$emit('update:modelValue', $event.target.value); $emit('input', $event.target.value)" /><slot name="append" /></div>` })
const select = defineComponent({ props: ['modelValue'], emits: ['change', 'update:modelValue'],
  template: `<select :value="modelValue" @change="$emit('change', $event.target.value); $emit('update:modelValue', $event.target.value)"><option value=""/><slot /></select>` })
const option = defineComponent({ props: ['value', 'label'], template: '<option :value="value">{{ label }}</option>' })
const controlStub = defineComponent({ props: ['label'], template: '<label>{{ label }}<slot /></label>' })
const alert = defineComponent({ props: ['title'], template: '<div role="alert">{{ title }}</div>' })
let wrapper: VueWrapper | undefined

function open() {
  wrapper = mount(ItemPolicyView, { global: { directives: { permission: () => {} }, stubs: {
    ElCard: { template: '<section><slot /></section>' }, ElButton: { template: '<button><slot /></button>' },
    ElForm: { props: ['disabled'], template: '<fieldset :disabled="disabled"><slot /></fieldset>' },
    ElFormItem: controlStub, ElInput: input, ElSelect: select, ElOption: option, ElAlert: alert,
    ElTable: true, ElTableColumn: true,
  } } })
  return wrapper
}

function button(text: string) { return wrapper!.findAll('button').find(candidate => candidate.text() === text)! }
function field(label: string, element = 'input') { return wrapper!.findAll('label').find(item => item.text().startsWith(label))!.get(element) }

async function chooseScope() {
  await field('物料编码').setValue('SIM')
  await button('查询').trigger('click')
  await flushPromises()
  await field('经营产品版本', 'select').setValue(versionId)
  await flushPromises()
  await field('Site、技术修订及单位', 'select').setValue(versionId)
  await field('活动').setValue('MRP')
  await field('来源范围').setValue('供应计划')
  await button('加载策略版本').trigger('click')
  await flushPromises()
}

beforeEach(() => {
  vi.resetAllMocks()
  sessionStorage.clear()
  localStorage.clear()
  localStorage.setItem(AUTH_EPOCH, 'simulated-plan-a')
  policyRecovery.sync()
  api.lookup.mockResolvedValue({ data: [{ id: versionId, productCd: 'SIM', productVersion: '1' }] })
  api.choices.mockResolvedValue({ data: [basis] })
  api.history.mockResolvedValue({ data: { control: null, versions: [], next: null } })
})
afterEach(() => { wrapper?.unmount(); wrapper = undefined })

describe('版本化计划策略页面', () => {
  it('实际草稿清空入口不会提交采购或提前期默认值', async () => {
    open()
    await chooseScope()
    await field('提前期').setValue('7.12500001')
    await button('清空草稿').trigger('click')
    await field('生效起点').setValue('2027-01-01T08:00')
    api.write.mockImplementation(async (intent: PolicyIntent) => ({ data: { ...receipt,
      kind: 'DRAFT', operationId: intent.body.operationId, control: versionId } }))
    await button('保存草稿').trigger('click')
    await flushPromises()
    expect(api.write).toHaveBeenCalledOnce()
    expect(api.write.mock.calls[0]![0]).toMatchObject({ kind: 'DRAFT', body: { expectedControl: null,
      draft: { makeOrBuy: null, leadDays: null, safetyStock: null } } })
    expect(policyRecovery.original.value).toBeUndefined()
  })

  it('未知原键刷新回读失败后保留，身份切换时清除', async () => {
    policyRecovery.begin(run)
    api.original.mockRejectedValue({ response: { status: 404 } })
    open()
    await flushPromises()
    expect(api.original).toHaveBeenCalledWith(operationId)
    expect(wrapper!.text()).toContain('已保留原键')
    expect(api.write).not.toHaveBeenCalled()
    expect(policyRecovery.original.value?.intent).toEqual(run)
    localStorage.setItem(AUTH_EPOCH, 'simulated-plan-b')
    window.dispatchEvent(new Event(AUTH_EVENT))
    await flushPromises()
    expect(policyRecovery.original.value).toBeUndefined()
    expect(wrapper!.text()).not.toContain(operationId)
  })

  it('清空原操作后只能按当前键应用结果，范围切换丢弃迟到预览', async () => {
    open()
    await chooseScope()
    await wrapper!.get('input[aria-label="解析时点"]').setValue('2027-01-01T08:00')
    let finish!: (response: unknown) => void
    api.preview.mockImplementation(() => new Promise(resolve => { finish = resolve }))
    await button('解析策略').trigger('click')
    localStorage.setItem(AUTH_EPOCH, 'simulated-plan-b')
    window.dispatchEvent(new Event(AUTH_EVENT))
    finish({ data: { status: 'CONFLICT', reason: 'PLAN_POLICY_CONFLICT' } })
    await flushPromises()
    expect(wrapper!.text()).not.toContain('有效区间重叠')
  })
})

describe('计划策略原结果匹配', () => {
  it('按 UUID 值匹配，单侧缺字段和两侧同缺都拒绝', () => {
    expect(matchesPolicyReceipt(run, { ...receipt, operationId: operationId.toUpperCase(), versionId: versionId.toUpperCase() })).toBe(true)
    expect(matchesPolicyReceipt(run, { ...receipt, control: undefined })).toBe(false)
    expect(matchesPolicyReceipt({ ...run, body: { ...run.body, operationId: undefined } }, { ...receipt, operationId: undefined })).toBe(false)
    expect(matchesPolicyReceipt({ ...run, body: { ...run.body, point: { ...run.body.point, at: '' } } }, { ...receipt, at: '' })).toBe(false)
    const frozen = { kind: 'FROZEN', body: { operationId, expectedControl: control } }
    expect(matchesPolicyReceipt(frozen, { ...receipt, kind: 'FROZEN', control: versionId, draftId: null })).toBe(false)
  })

  it('确认回滚只重发原键和原正文，旧记录不能覆盖当前记录', () => {
    const attempt = policyRecovery.begin(run)!
    expect(policyRecovery.begin(run)).toBeUndefined()
    policyRecovery.rolledBack(attempt)
    const retry = policyRecovery.retry(policyRecovery.original.value!)!
    expect(retry.intent).toEqual(attempt.intent)
    policyRecovery.clear(retry)
    const newer = policyRecovery.begin({ ...run, body: { ...run.body, operationId: control } })!
    policyRecovery.clear(attempt)
    expect(policyRecovery.original.value).toEqual(newer)
  })
})
