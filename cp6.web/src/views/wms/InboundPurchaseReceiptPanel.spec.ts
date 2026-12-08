// @vitest-environment jsdom
import { flushPromises, shallowMount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import InboundPurchaseReceiptPanel from './InboundPurchaseReceiptPanel.vue'
import { matchPurchaseResult, readPurchaseGrant, readPurchaseRecovery } from './purchaseReceiptRecovery'

const api = vi.hoisted(() => ({ grant: vi.fn(), prepare: vi.fn(), post: vi.fn(), query: vi.fn() }))
vi.mock('@/api/wms/inboundReceipt', () => ({
  inboundReceiptApi: {
    purchaseGrant: api.grant, preparePurchase: api.prepare, postPurchase: api.post, queryPurchase: api.query,
  },
}))

const receiptId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'
const permit = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
const tag = `"GR1:${receiptId}:1:${'c'.repeat(64)}"`
const intent = { receiptId, permit, tag }
const grant = { id: receiptId, grant: { id: permit }, scopeTag: tag }
const reply = (status: string, receiptNo?: string) => ({ receiptId, original: { requestKey: permit, status, receiptNo } })
const container = { template: '<div><slot name="header"/><slot/><slot name="append"/></div>' }

function mountPanel() {
  return shallowMount(InboundPurchaseReceiptPanel, {
    global: {
      plugins: [createI18n({ legacy: false, locale: 'zh-CN' })],
      directives: { permission: () => undefined },
      stubs: {
        ElCard: container, ElFormItem: container, ElSpace: container,
        ElAlert: { props: ['title'], template: '<div>{{ title }}</div>' },
        ElButton: { props: ['disabled'], template: '<button :disabled="disabled"><slot/></button>' },
        ElForm: { template: '<form><slot/></form>' },
        ElInput: {
          props: ['modelValue', 'disabled'],
          emits: ['update:modelValue'],
          template: '<input :value="modelValue" :disabled="disabled" @input="$emit(\'update:modelValue\', $event.target.value)"><slot name="append"/>',
        },
      },
    },
  })
}

beforeEach(() => {
  sessionStorage.clear()
  localStorage.clear()
  localStorage.setItem(AUTH_EPOCH, '采购收货隔离前端用例')
  vi.resetAllMocks()
})
afterEach(() => sessionStorage.clear())

describe('采购原许可恢复', () => {
  it('两侧同缺、单侧缺、空串和其他收货原件的回执均被拒', () => {
    expect(matchPurchaseResult({}, { original: {} })).toBeNull()
    expect(matchPurchaseResult({ ...intent, permit: undefined }, { receiptId, original: { status: 'POSTED' } })).toBeNull()
    expect(matchPurchaseResult(intent, reply('POSTED', ''))).toBeNull()
    expect(matchPurchaseResult(intent, { ...reply('POSTED', 'RC-1'), receiptId: permit })).toBeNull()
    const inheritedKey = Object.assign(Object.create({ requestKey: permit }), { status: 'POSTED', receiptNo: 'RC-1' })
    expect(matchPurchaseResult(intent, { receiptId, original: inheritedKey })).toBeNull()
    expect(matchPurchaseResult(intent, { receiptId: receiptId.toUpperCase(),
      original: { requestKey: permit.toUpperCase(), status: 'POSTED', receiptNo: 'RC-1' } })).toEqual({
      status: 'POSTED', receiptNo: 'RC-1',
    })
    expect(readPurchaseGrant(permit, grant)).toBeNull()
    expect(readPurchaseGrant(receiptId, { ...grant, scopeTag: tag.replace(receiptId, permit) })).toBeNull()
  })

  it('提交回包丢失后查询原许可，未知时禁用提交，匹配的终态才清记录', async () => {
    api.grant.mockResolvedValue(grant)
    api.prepare.mockResolvedValue(reply('READY'))
    api.post.mockRejectedValue(new Error('丢失提交回包'))
    api.query.mockResolvedValueOnce(reply('UNKNOWN')).mockResolvedValueOnce(reply('POSTED', 'RC-1'))
    const wrapper = mountPanel()
    const press = async (label: string) => {
      const button = wrapper.findAll('button').find(item => item.text() === label)
      expect(button?.exists()).toBe(true)
      await button!.trigger('click')
      await flushPromises()
    }
    await wrapper.get('input').setValue(receiptId.toUpperCase())
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    await press('准备收货')
    expect(api.prepare).toHaveBeenCalledWith(receiptId, permit, tag)
    await press('提交实收')
    expect(api.post).toHaveBeenCalledExactlyOnceWith(receiptId, permit)
    expect(readPurchaseRecovery()).toMatchObject({ phase: 'post', retry: false, intent })
    await press('查询原结果')
    expect(readPurchaseRecovery()).not.toBeNull()
    await press('查询原结果')
    expect(api.query).toHaveBeenLastCalledWith(receiptId, permit)
    expect(readPurchaseRecovery()).toBeNull()
    expect(wrapper.text()).toContain('原收货已过账')
    wrapper.unmount()
  })

  it('切换原件和身份都会作废迟到的读取', async () => {
    let finish!: (value: unknown) => void
    api.grant.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
    const wrapper = mountPanel()
    await wrapper.get('input').setValue(receiptId)
    await wrapper.get('form').trigger('submit')
    await wrapper.get('input').setValue(permit)
    finish(grant)
    await flushPromises()
    expect(wrapper.text()).not.toContain('准备收货')
    api.grant.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
    await wrapper.get('input').setValue(receiptId)
    await wrapper.get('form').trigger('submit')
    localStorage.setItem(AUTH_EPOCH, '新身份')
    window.dispatchEvent(new Event(AUTH_EVENT))
    finish(grant)
    await flushPromises()
    expect(wrapper.get('input').element.value).toBe('')
    expect(wrapper.text()).not.toContain('准备收货')
    wrapper.unmount()
  })
})
