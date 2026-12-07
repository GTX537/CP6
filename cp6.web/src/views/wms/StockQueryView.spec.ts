import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import type { StockAvailability } from '@/api/wms/stock'
import StockQueryView from './StockQueryView.vue'

const api = vi.hoisted(() => ({ availability: vi.fn() }))
vi.mock('@/api/wms/stock', () => ({ stockApi: api }))
vi.mock('vue-i18n', async importOriginal => ({
  ...await importOriginal<typeof import('vue-i18n')>(),
  useI18n: () => ({ locale: ref('zh-CN'), t: (name: string) => name }),
}))

const first = '09edad03-17e4-48af-9166-dd0da218a19a'
const second = 'c775ad89-2a6a-4e16-99c1-cf6c11859887'
let view: ReturnType<typeof mount> | undefined

function render() {
  const wrapper = mount(StockQueryView, {
    global: {
      directives: { permission: {} },
      stubs: {
        StockCommands: true,
        CpPageShell: { template: '<main><slot /></main>' },
        CpListPage: {
          data: () => ({ rows: [
            { id: first.toUpperCase(), availableQty: 90 }, { id: second, availableQty: 80 }, { availableQty: 70 },
            { id: '00000000-0000-0000-0000-000000000000', availableQty: 60 },
          ] }),
          template: '<div v-for="row in rows"><slot name="col-availableQty" :row="row" /></div>',
        },
        ElDialog: {
          props: ['modelValue'],
          template: '<section v-if="modelValue"><slot /></section>',
        },
        ElButton: { template: '<button><slot /></button>' },
        ElDescriptions: { template: '<div><slot /></div>' },
        ElDescriptionsItem: { template: '<div><slot /></div>' },
        ElTable: true,
        ElTableColumn: true,
      },
    },
  })
  view = wrapper
  return wrapper
}

function complete(poolId: string, freeForNewClaim = '55.00000000'): StockAvailability {
  return {
    poolId, status: 'COMPLETE', physicalQuantity: '100.00000000', openBacked: '30.00000000',
    eligibleBeforeClaims: '75.00000000', blockedUnion: '45.00000000', overlap: '10.00000000',
    freeForNewClaim, reason: null,
  }
}

beforeEach(() => { localStorage.clear(); api.availability.mockReset() })
afterEach(() => { view?.unmount(); view = undefined })

it('查看精确生产可用量并按值匹配大小写不同的库存标识', async () => {
  api.availability.mockResolvedValueOnce({ code: 0, data: complete(first.toUpperCase()) })
  const wrapper = render()
  await wrapper.findAll('button')[0]!.trigger('click')
  await flushPromises()
  expect(api.availability).toHaveBeenCalledExactlyOnceWith(first)
  expect(wrapper.text()).toContain('55.00000000')
  expect(wrapper.text()).toContain('10.00000000')
})

it('缺库存标识的请求或结果和缺数量的结果均不会显示为确切可用', async () => {
  const wrapper = render()
  api.availability.mockResolvedValueOnce({ code: 0, data: { ...complete(first), poolId: undefined } })
  await wrapper.findAll('button')[2]!.trigger('click')
  await wrapper.findAll('button')[3]!.trigger('click')
  expect(api.availability).not.toHaveBeenCalled()
  expect(wrapper.text()).not.toContain('55.00000000')
  await wrapper.findAll('button')[0]!.trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain('无法读取生产可用量')
  expect(wrapper.text()).not.toContain('55.00000000')

  api.availability.mockResolvedValueOnce({ code: 0, data: { ...complete(first), overlap: '' } })
  await wrapper.findAll('button')[0]!.trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain('无法读取生产可用量')
})

it('切换库存后丢弃迟到结果，缺覆盖明确显示未知', async () => {
  let finishFirst!: (value: unknown) => void
  api.availability.mockReturnValueOnce(new Promise(resolve => { finishFirst = resolve }))
  api.availability.mockResolvedValueOnce({ code: 0, data: {
    poolId: second, status: 'UNKNOWN', freeForNewClaim: null, reason: 'STOCK_RESTRICTION_COVERAGE_UNKNOWN',
  } })
  const wrapper = render()
  await wrapper.findAll('button')[0]!.trigger('click')
  await wrapper.findAll('button')[1]!.trigger('click')
  finishFirst({ code: 0, data: complete(first) })
  await flushPromises()
  expect(wrapper.text()).toContain('可用量未知')
  expect(wrapper.text()).not.toContain('55.00000000')

  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(wrapper.text()).not.toContain('可用量未知')
})
