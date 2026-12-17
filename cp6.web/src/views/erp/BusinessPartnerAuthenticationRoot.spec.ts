import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { nextTick } from 'vue'
import { expect, it, vi } from 'vitest'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { useBpStore } from '@/stores/businessPartner'
import { BpOperationType } from '@/types/erp/businessPartner'
import BusinessPartnerView from './BusinessPartnerView.vue'

const post = vi.hoisted(() => vi.fn())
vi.mock('@/api/http', () => ({ default: { post } }))
vi.mock('vue-router', () => ({ useRoute: () => ({ query: {} }) }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/i18n', () => ({ default: { global: { t: (key: string) => key } } }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ has: () => true }) }))
vi.mock('element-plus', () => ({ ElMessage: { success: vi.fn(), error: vi.fn() }, ElMessageBox: {} }))

it('预登记遇到可重试回滚保留原稿，只有再次点击才发原请求，明确拒绝不自动重放', async () => {
  const retry = { response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } }
  const denied = { response: { status: 403, data: { message: 'ACTION_FORBIDDEN' } } }
  expect(definitiveRejection(retry)).toBe(false)
  expect(definitiveRejection(denied)).toBe(true)
  post.mockRejectedValueOnce(retry).mockRejectedValueOnce(denied)
  const pinia = createPinia()
  const wrapper = mount(BusinessPartnerView, {
    shallow: true,
    global: {
      plugins: [pinia],
      directives: { permission: {} },
      stubs: {
        ElCard: { template: '<div><slot /></div>' },
        ElButton: { props: ['type'], template: '<button type="button"><slot /></button>' },
        ElRadioGroup: true, ElRadioButton: true, ElTag: true, ElForm: true, ElFormItem: true,
        ElInput: true, ElTabs: true, ElTabPane: true,
      },
    },
  })
  try {
    const store = useBpStore(pinia)
    store.setOperationType(BpOperationType.PreRegister)
    Object.assign(store.bp, { bpCd: 'PAR-RETRY', bpName: '同体重试', baseCd: 'B01', customerFlg: true })
    store.markDirty()
    await nextTick()
    const draft = JSON.parse(JSON.stringify(store.bp))
    for (const attempt of [1, 2]) {
      const submit = wrapper.findAll('.btn-row button').find(button => button.text() === 'sales.btn.register')
      expect(submit).toBeDefined()
      await submit!.trigger('click')
      await flushPromises()
      expect(post).toHaveBeenCalledTimes(attempt)
      expect(post).toHaveBeenLastCalledWith('/business-partners', draft, { params: { preRegister: true } })
      expect(store.bp).toEqual(draft)
      expect(store.isPreReg && store.isDirty).toBe(true)
    }
  } finally {
    wrapper.unmount()
  }
})
