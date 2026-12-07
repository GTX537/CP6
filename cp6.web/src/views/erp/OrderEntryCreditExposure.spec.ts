import { afterEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, disposePinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import ElementPlus from 'element-plus'
import { useOrderStore } from '@/stores/order'
import { usePermissionStore } from '@/stores/permission'
import type { ExposureObservation } from '@/api/fin/creditExposure'
import OrderEntryView from './OrderEntryView.vue'

const observe = vi.hoisted(() => vi.fn())
vi.mock('@/api/fin/creditExposure', () => ({ readOrderCreditExposure: observe }))
vi.mock('@/api/fin/creditPolicy', () => ({ readOrderCreditPolicy: vi.fn() }))

let view: VueWrapper | undefined
const pinia = createPinia()
afterEach(() => {
  view?.unmount()
  disposePinia(pinia)
  localStorage.clear()
  sessionStorage.clear()
})

it('切换伙伴或撤销权限后，旧响应不能覆盖当前敞口', async () => {
  let resolveOld!: (value: ExposureObservation) => void
  observe.mockReturnValueOnce(new Promise<ExposureObservation>(resolve => { resolveOld = resolve }))
  observe.mockResolvedValueOnce('UNKNOWN')
  const rights = ['erp-order:add', 'erp-fx-rate:read', 'erp-fx-rate:source-read', 'erp-fx-rate:resolve',
    'fin-cost:query', 'fin-cost:credit-exposure-read']
  const permissions = usePermissionStore(pinia)
  permissions.applyCurrent(rights)
  const store = useOrderStore(pinia)
  const i18n = createI18n({
    legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false, messages: { 'zh-CN': {} },
  })
  view = mount(OrderEntryView, {
    global: { plugins: [pinia, i18n, ElementPlus], directives: { permission: {} },
      stubs: { Step1HeaderAndDetails: true, MasterReferenceDialog: true } },
  })
  store.fxSelection = JSON.stringify([crypto.randomUUID(), crypto.randomUUID(),
    JSON.stringify(['SIM', 'SIM-TENANT', 'SIM-LE', 'SIM-LEDGER', 'REAL'])])
  store.order.customerCd = 'SIM-A'
  await flushPromises()
  const first = observe.mock.calls[0] as [string, string, string, AbortSignal]
  expect(first[2]).toBe('SIM-A')
  store.order.customerCd = 'SIM-B'
  await flushPromises()
  expect(first[3].aborted).toBe(true)
  expect(view.get('.credit-exposure-notice').text()).toContain('待确认')

  resolveOld({ arBooked: '70', unbilled: '55', reserved: '5', total: '130',
    currency: 'CNY', sourceAsOf: '2026-12-07T07:00:00.000Z' })
  await flushPromises()
  expect(view.get('.credit-exposure-notice').text()).toContain('待确认')
  expect(view.get('.credit-exposure-notice').text()).not.toContain('130')
  permissions.applyCurrent(rights.filter(right => right !== 'fin-cost:credit-exposure-read'))
  await flushPromises()
  expect(view.find('.credit-exposure-notice').exists()).toBe(false)
})
