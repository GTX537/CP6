import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import WorkspaceInsightsPanel from './WorkspaceInsightsPanel.vue'
import { axisMax, defectRate, parseProductionInsights, productionInsightPermission } from './workspaceInsights'

const api = vi.hoisted(() => ({ trend: vi.fn(), process: vi.fn(), defects: vi.fn(), unshipped: vi.fn() }))
vi.mock('@/api/mes/mes', () => ({ mesDashboardApi: { dailyTrend: api.trend, processProgress: api.process, defectTop5: api.defects } }))
vi.mock('@/api/erp/order', () => ({ orderApi: { searchUnshipped: api.unshipped } }))
vi.mock('@/api/sys/rolePerm', () => ({ rolePermApi: { myActions: vi.fn() } }))
vi.mock('vue-i18n', async () => {
  const { ref } = await import('vue')
  return { useI18n: () => ({ t: (key: string) => key, locale: ref('zh-CN') }) }
})

const ok = (data: unknown) => ({ code: 0, data })
const trend = [{ date: '2026-12-24', goodQty: 990, defectQty: 10 }, { date: '2026-12-25', goodQty: 0, defectQty: 0 }]
const process = [{ processCd: 'P01', processName: '印刷', notStarted: 4, inProgress: 2, completed: 6 }]
const defects = [{ categoryCd: 'D01', categoryName: '印刷不良', count: 2, qty: 30 }]
let wrapper: ReturnType<typeof mount> | undefined

function render(...keys: string[]) {
  const pinia = createPinia()
  setActivePinia(pinia)
  usePermissionStore().applyCurrent(keys)
  wrapper = mount(WorkspaceInsightsPanel, { global: { plugins: [pinia], stubs: { ElIcon: true } } })
  return wrapper
}
beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  localStorage.setItem('cp6_authed', '1')
  localStorage.setItem(AUTH_EPOCH, 'tenant-A')
  api.trend.mockResolvedValue(ok(trend))
  api.process.mockResolvedValue(ok(process))
  api.defects.mockResolvedValue(ok(defects))
  api.unshipped.mockImplementation(async (query: { onlyOverdue?: boolean }) => ok({ items: [], total: query.onlyOverdue ? 2 : 29 }))
})
afterEach(() => { wrapper?.unmount(); wrapper = undefined })

describe('工作台经营图表', () => {
  it('有权限时按接口数据绘制四张图', async () => {
    const view = render(productionInsightPermission)
    await flushPromises()
    expect(view.findAll('[data-insight]').map(card => card.attributes('data-insight'))).toEqual(['trend', 'delivery', 'process', 'defects'])
    expect(view.findAll('.slot')).toHaveLength(2)
    expect(view.findAll('.slot > i')).toHaveLength(1)
    expect(view.get('[data-insight=trend] tbody').text()).toContain('1.00%')
    expect(view.get('[data-insight=trend] tbody tr:last-child').text()).toContain('—')
    expect(view.get('[data-insight=process]').text()).toContain('6 / 12')
    expect(view.get('[data-insight=defects]').text()).toContain('30')
    expect(view.get('[data-insight=delivery]').text()).toMatch(/未超期\s*27/)
  })

  it('没有 MES 查询权限时不请求也不显示生产图表', async () => {
    const view = render()
    await flushPromises()
    expect(api.trend).not.toHaveBeenCalled()
    expect(api.process).not.toHaveBeenCalled()
    expect(api.defects).not.toHaveBeenCalled()
    expect(view.findAll('[data-insight]').map(card => card.attributes('data-insight'))).toEqual(['delivery'])
  })

  it('撤权立即清除图表，后端 403 显示无权而不是空数据', async () => {
    const view = render(productionInsightPermission)
    await flushPromises()
    usePermissionStore().applyCurrent([])
    await flushPromises()
    expect(view.find('[data-insight=trend]').exists()).toBe(false)
    api.trend.mockRejectedValue({ response: { status: 403 } })
    usePermissionStore().applyCurrent([productionInsightPermission])
    await flushPromises()
    expect(view.get('[data-insight=trend]').text()).toContain('当前无权查看')
    expect(view.text()).not.toContain('dashboard.noData')
  })

  it('切换身份后拒绝晚到的旧数据', async () => {
    let release!: (value: unknown) => void
    api.trend.mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    const view = render(productionInsightPermission)
    api.trend.mockResolvedValue(ok([{ date: '2026-12-25', goodQty: 5, defectQty: 0 }]))
    localStorage.setItem(AUTH_EPOCH, 'tenant-B')
    window.dispatchEvent(new Event(AUTH_EVENT))
    await flushPromises()
    release(ok([{ date: '2026-12-25', goodQty: 777, defectQty: 0 }]))
    await flushPromises()
    expect(view.get('[data-insight=trend] tbody').text()).toContain('5')
    expect(view.text()).not.toContain('777')
  })

  it('拒绝不完整的数据，区分零产量与零不良，并取整齐的坐标上限', () => {
    expect(() => parseProductionInsights([ok(trend), ok(process), ok([{ categoryCd: 'D01' }])])).toThrow()
    expect(() => parseProductionInsights([ok(trend), ok(process)])).toThrow()
    expect(defectRate({ goodQty: 0, defectQty: 0 })).toBeNull()
    expect(defectRate({ goodQty: 10, defectQty: 0 })).toBe(0)
    expect([0, 990, 133702, 150000, 850].map(axisMax)).toEqual([1, 1000, 150000, 150000, 1000])
  })
})
