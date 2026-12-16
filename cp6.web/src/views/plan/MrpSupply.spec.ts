import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, expect, it, vi } from 'vitest'
import { AUTH_EVENT, AUTH_EPOCH } from '@/auth/identity'
import MrpBoardView from './MrpBoardView.vue'

const api = vi.hoisted(() => ({ runs: vi.fn(async () => ({ data: [] })), supply: vi.fn(), original: vi.fn() }))
vi.mock('@/api/plan/plan', () => ({ mrpApi: api }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (text: string) => text }) }))
vi.mock('element-plus', () => ({ ElMessage: {}, ElMessageBox: {} }))

const id = '1992c112-cf09-4a3c-93b9-e913298b9890'
const other = '468edae2-b83a-4f3c-bef2-db21c595bb53'
const page = { cutId: id, ordinal: 1, pageCount: 2, cutDigest: 'a'.repeat(64), pageDigest: 'b'.repeat(64),
  rows: [], reasons: [], total: '9007199254740993.00000001', state: 'COMPLETE', current: 'CURRENT',
  adoption: 'UNPROVEN', itemCd: 'SIM', watermarks: [], view: 'MRP', window: { policyVersion: id, scope: { site: { id }, unit: { id } } } }
let wrapper: VueWrapper
function open() {
  wrapper = mount(MrpBoardView, { global: { directives: { permission: () => {}, loading: () => {} }, stubs: {
    ElCard: { template: '<section><slot /></section>' }, ElSelect: true, ElOption: true,
    ElTable: true, ElTableColumn: true, ElTag: true, ElButton: true,
  } } })
  return wrapper.get('[data-testid="supply-key"]')
}
async function search() {
  await wrapper.get('[data-testid="supply-query"]').trigger('click')
  await flushPromises()
}
afterEach(() => { wrapper.unmount(); vi.clearAllMocks() })

it('原操作的查找和切点响应都必须带齐相同身份，切换方式不能沿用旧结果', async () => {
  const input = open()
  const mode = wrapper.get('.supply select')
  await mode.setValue('operation')
  await input.setValue(id)
  for (const invalid of [{}, { operationId: id, id: other, kind: 'CUT', state: ' ' },
    { operationId: other, id, kind: 'CUT', state: 'COMPLETE' }, { operationId: id, kind: 'CUT', state: 'COMPLETE' }]) {
    api.original.mockResolvedValueOnce({ data: invalid })
    await search()
    expect(api.supply).not.toHaveBeenCalled()
  }
  const result = { operationId: id.toUpperCase(), id: other, kind: 'CUT', state: 'COMPLETE', policyVersion: id, digest: page.cutDigest }
  for (const invalid of [{ digest: 'b'.repeat(64) }, { policyVersion: other }, { state: 'UNKNOWN' }]) {
    api.original.mockResolvedValueOnce({ data: { ...result, ...invalid } })
    api.supply.mockResolvedValueOnce({ data: { ...page, cutId: other } })
    await search()
    expect(wrapper.text()).not.toContain(page.total)
  }
  api.original.mockResolvedValueOnce({ data: result })
  api.supply.mockResolvedValueOnce({ data: { ...page, cutId: other } })
  await search()
  expect(wrapper.text()).toContain(page.total)
  await mode.setValue('cut')
  expect(wrapper.text()).not.toContain(page.total)
})

it('大写切点按值读，翻页不拼不同切点，身份变化清除展示', async () => {
  const input = open()
  await input.setValue(id.toUpperCase())
  api.supply.mockResolvedValueOnce({ data: page })
  await search()
  expect(api.supply).toHaveBeenCalledWith(id, 1)
  expect(wrapper.text()).toContain(page.total)
  api.supply.mockResolvedValueOnce({ data: { ...page, ordinal: 2, cutDigest: 'c'.repeat(64), total: '899' } })
  await wrapper.get('[data-testid="supply-next"]').trigger('click')
  await flushPromises()
  expect(wrapper.text()).not.toContain('899')
  localStorage.setItem(AUTH_EPOCH, 'other')
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(wrapper.text()).not.toContain(page.total)
  expect((input.element as HTMLInputElement).value).toBe('')
})

it('切换键后丢弃迟到的成功和失败，未证数量不显示为零', async () => {
  const input = open()
  for (const reject of [false, true]) {
    let settle!: () => void
    api.supply.mockReturnValueOnce(new Promise((resolve, fail) => {
      settle = () => reject ? fail(new Error('late')) : resolve({ data: page })
    }))
    await input.setValue(id)
    await search()
    await input.setValue(other)
    api.supply.mockResolvedValueOnce({ data: { ...page, cutId: other, state: 'UNKNOWN', total: null, reasons: ['PAGE_GAP'] } })
    await search()
    settle()
    await flushPromises()
    expect(wrapper.text()).toContain('PAGE_GAP')
    expect(wrapper.text()).not.toContain(page.total)
    expect(wrapper.text()).not.toContain('late')
  }
})

it('原键与结果同时缺失、单侧缺失、空值或非有限页码均不采纳', async () => {
  const input = open()
  await input.setValue('')
  await search()
  expect(api.supply).not.toHaveBeenCalled()
  await input.setValue(id)
  for (const invalid of [{ cutId: undefined }, { cutId: null }, { cutId: '' }, { cutId: other },
    { ordinal: NaN }, { ordinal: Infinity }, { pageCount: undefined }, { pageDigest: '' }]) {
    api.supply.mockResolvedValueOnce({ data: { ...page, ...invalid } })
    await search()
    expect(wrapper.text()).not.toContain(page.total)
  }
})

it('在途原件查询卸载后不自动续发，临时拒绝后可按原键重查冲突', async () => {
  const input = open()
  await input.setValue(id)
  let finish!: () => void
  api.supply.mockReturnValueOnce(new Promise(resolve => { finish = () => resolve({ data: page }) }))
  await search()
  wrapper.unmount()
  const next = open()
  await flushPromises()
  expect(api.supply).toHaveBeenCalledTimes(1)
  await next.setValue(id)
  api.supply.mockRejectedValueOnce({ response: { status: 409 } })
  await search()
  expect(wrapper.text()).toContain('请按原键查询')
  expect((next.element as HTMLInputElement).value).toBe(id)
  api.supply.mockResolvedValueOnce({ data: { ...page, state: 'UNKNOWN', total: null, reasons: ['NATIVE_CONFLICT'] } })
  await search()
  finish()
  await flushPromises()
  expect(api.supply.mock.calls).toEqual([[id, 1], [id, 1], [id, 1]])
  expect(wrapper.text()).toContain('NATIVE_CONFLICT')
  expect(wrapper.text()).toContain('截至地平线的候选量 未知')
  expect(wrapper.text()).not.toContain(page.total)
})
