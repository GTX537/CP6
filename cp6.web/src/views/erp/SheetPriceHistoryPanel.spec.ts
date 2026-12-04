import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, expect, it, vi } from 'vitest'
import { sheetPricePreflightApi } from '@/api/erp/sheetPricePreflight'
import type { PriceHistoryRead } from '@/api/erp/sheetPricePreflight'
import Panel from './SheetPriceHistoryPanel.vue'

vi.mock('@/api/http', () => ({ default: { post: vi.fn(), get: vi.fn() } }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))

const source = { priceId: '87f81d27-be7d-435d-b7b3-02d2f9ba02c5', versionNo: '1', contentDigest: 'b'.repeat(64) }
const fullKey = { customerCd: 'C', sheetFlute: 'A', paperCdF: 'F', printCdF: 'PF', embossCdF: 'EF',
  paperCdC: 'C', printCdC: 'PC', embossCdC: 'EC', paperCdB: 'B', printCdB: 'PB', embossCdB: 'EB' }
const original = { version: { reference: source, fullKey, unitPrice: '6.125', salesStaffCd: 'S', businessRevisionDate: '2026-12-04',
  profile: { currency: { code: 'USD' }, measureUnit: { unitKey: 'CASE' } } },
  currentControl: { state: 'RETIRED', controlRevision: '2' } } as PriceHistoryRead

afterEach(() => { vi.restoreAllMocks(); localStorage.clear() })

it('显式选择基准日期与 Estimate，仅接受所点的准确历史版本', async () => {
  const query = vi.spyOn(sheetPricePreflightApi, 'query').mockResolvedValue({ code: 0, message: '', data: {
    items: [{ priceId: source.priceId, state: 'ACTIVE', price: original }, { priceId: 'conflict', state: 'CONFLICT', price: null }],
    total: 2, legacyItems: [], legacyTotal: 0,
  } })
  const read = vi.spyOn(sheetPricePreflightApi, 'version').mockResolvedValue({ code: 0, message: '', data: original })
  const view = mount(Panel, { props: { baseCd: 'BPA', baseDate: '2026-12-04', importDiv: 2 },
    global: { stubs: { ElCard: { template: '<div><slot /></div>' } } } })
  await view.get('form input').setValue('LE')
  await view.get('form').trigger('submit')
  await flushPromises()
  expect(query).toHaveBeenCalledWith(expect.objectContaining({ basisDate: '2026-12-04', importDiv: 2, baseCd: 'BPA' }))
  expect(view.text()).toContain('版本冲突')
  await view.get('tbody button').trigger('click')
  await flushPromises()
  expect(read).toHaveBeenCalledWith(source)
  expect(view.get('dl').text()).toContain('已停用')
  expect(view.get('dl').text()).toContain('6.125 USD / CASE')
  read.mockResolvedValue({ code: 0, message: '', data: { ...original, version: { ...original.version, reference: { ...source, versionNo: '2' } } } })
  await view.get('tbody button').trigger('click')
  await flushPromises()
  expect(view.find('dl').exists()).toBe(false)
  expect(view.get('[role=alert]').text()).toContain('当前无法读取价格原件')
  read.mockResolvedValue({ code: 0, message: '', data: original })
  await view.findAll('form')[1]!.trigger('submit')
  await flushPromises()
  expect(view.get('dl').text()).toContain('6.125 USD / CASE')
  view.unmount()
})
