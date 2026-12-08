import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import type { StockCutIntent, StockCutPage } from '@/api/wms/stockSourceCuts'
import StockSourceCutDialog from './StockSourceCutDialog.vue'
import { matchesStockCutPage } from './stockSourceCutPage'

const calls = vi.hoisted(() => ({ capture: vi.fn(), read: vi.fn(), download: vi.fn() }))
vi.mock('@/api/wms/stockSourceCuts', () => ({ stockCutApi: calls }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ locale: ref('zh-CN') }) }))

const pool = 'a9000020-ab29-43b0-ba22-a12a43f92993'
const cut = 'be52de57-ce31-4de4-acc7-50c7790874cd'
const intent: StockCutIntent = { cutId: cut, poolIds: [pool], requestedUse: null }

function first(request: StockCutIntent = intent): StockCutPage {
  return {
    manifest: {
      cutId: request.cutId, anchorPoolId: pool, poolIds: [pool], requestedUse: null,
      schema: 'WMS-STOCK-QUERY-1', digestDomain: 'STK-SOURCE-CUT/1', coverage: 'UNKNOWN',
      contentDigest: 'f'.repeat(64), evaluation: 'CURRENT', effectiveAt: null, factCount: 0,
    },
    index: 0, cursor: null, nextCursor: null, digest: 'f'.repeat(64), facts: [],
  }
}

let view: ReturnType<typeof mount> | undefined
function render() {
  const wrapper = mount(StockSourceCutDialog, {
    props: { poolId: pool },
    global: { stubs: {
      ElDialog: { template: '<section><slot /></section>' },
      ElSpace: { template: '<div><slot /></div>' },
      ElButton: { props: ['disabled'], template: '<button :disabled="disabled"><slot /></button>' },
      ElInput: { props: ['modelValue'], template: '<input :value="modelValue" />' },
      ElTable: true,
      ElTableColumn: true,
    } },
  })
  view = wrapper
  return wrapper
}

beforeEach(() => {
  sessionStorage.clear()
  vi.clearAllMocks()
})
afterEach(() => { view?.unmount(); view = undefined })

it('回执比较拒绝两侧同缺或单侧缺字段，合法 UUID 按值比较', () => {
  const response = first()
  const missingIntent = { ...intent, cutId: undefined } as unknown as StockCutIntent
  const missingPage = { ...response, manifest: { ...response.manifest, cutId: undefined } } as unknown as StockCutPage
  expect(matchesStockCutPage(missingPage, missingIntent, 0, null)).toBe(false)
  expect(matchesStockCutPage(response, missingIntent, 0, null)).toBe(false)
  expect(matchesStockCutPage(missingPage, intent, 0, null)).toBe(false)
  const { cursor: _, ...missingCursor } = response
  expect(matchesStockCutPage(missingCursor as unknown as StockCutPage, intent, 0, null)).toBe(false)
  expect(matchesStockCutPage(first({ ...intent, cutId: cut.toUpperCase() }), intent, 0, null)).toBe(true)
})

it('捕获结果未明后关开页面，查询原键且不重新提交', async () => {
  calls.capture.mockRejectedValueOnce({ response: { status: 503 } })
  const original = render()
  await original.findAll('button')[0]!.trigger('click')
  await flushPromises()
  const request = calls.capture.mock.calls[0]![0] as StockCutIntent
  expect(original.text()).toContain('捕获结果未明')
  original.unmount()
  const reopened = render()
  expect(reopened.findAll('button')[0]!.attributes('disabled')).toBeDefined()
  calls.read.mockResolvedValueOnce({ code: 0, data: first(request) })
  await reopened.findAll('button')[1]!.trigger('click')
  await flushPromises()
  expect(calls.read).toHaveBeenCalledExactlyOnceWith(pool, request.cutId, null)
  expect(calls.capture).toHaveBeenCalledTimes(1)
  expect(reopened.text()).toContain('未知数量以空值保留')
})

it('确认回滚后用准确原请求重试，第二次回包未明后仅可查原键', async () => {
  calls.capture
    .mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    .mockRejectedValueOnce(new Error('模拟网络断开'))
  const wrapper = render()
  await wrapper.findAll('button')[0]!.trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain('捕获已回滚')
  await wrapper.findAll('button')[2]!.trigger('click')
  await flushPromises()
  expect(calls.capture.mock.calls[0]![0]).toEqual(calls.capture.mock.calls[1]![0])
  expect(wrapper.text()).toContain('捕获结果未明')
  expect(wrapper.text()).not.toContain('按原键重试')
})
