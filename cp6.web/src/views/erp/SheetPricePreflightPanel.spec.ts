import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { MetadataRead, PricePreview } from '@/api/erp/sheetPricePreflight'
import { sheetPricePreflightApi } from '@/api/erp/sheetPricePreflight'
import Panel from './SheetPricePreflightPanel.vue'

vi.mock('@/api/http', () => ({ default: { post: vi.fn() } }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))

const scope = { tenantId: 'tenant', legalEntityKey: 'LE', baseCd: 'B1', importDiv: 1 }
const profile = {
  profileRef: { profileId: 'profile', revision: '2', digest: 'digest' },
  currency: { code: 'USD' }, measureUnit: { unitKey: 'BOX' },
  outputUnitPolicy: { mode: 'EXACT', unitKey: 'BOX', reason: null },
  productPolicy: { mode: 'SPECIFIC_PRODUCT', allowedProducts: [{ productCode: 'PR2', reference: { owner: 'owner', id: 'product', version: '4', digest: 'original' } }] },
  quantityPolicy: { mode: 'BOUNDED', intervals: [{ minInclusive: '1', maxExclusive: '9' }], reason: '模拟数量范围', outputQuantityUnitKey: 'BOX' },
  windowPolicy: { toRule: 'FIXED_END', fixedEnd: '2026-12-31' }, zeroPolicy: { allowZero: true },
}
const metadata: MetadataRead = { contextId: 'context', contextDigest: 'contextDigest', scope, baseDate: '2026-12-04',
  formatVersion: 'PRICE-13-XLSX-1', expiresAt: '2026-12-04T18:42:00Z', profiles: [profile], issues: [], knowledge: 'COMPLETE' }
const observation: PricePreview = { previewId: 'preview', previewDigest: 'previewDigest', scope,
  baseDate: metadata.baseDate, formatVersion: metadata.formatVersion, supplementSnapshot: { metadataContext: metadata, profileSnapshot: profile },
  file: { sheetName: '模拟工作表' }, status: 'READY', rows: [], issues: [] }

const views: VueWrapper[] = []
function panel() {
  const wrapper = mount(Panel, { props: { baseCd: 'B1', baseDate: '2026-12-04', importDiv: 1 },
    global: { stubs: { ElCard: { template: '<div><slot /></div>' } } } })
  views.push(wrapper)
  return wrapper
}
const button = (view: VueWrapper, name: string) => view.findAll('button').find(candidate => candidate.text() === name)!
const read = async (view: VueWrapper) => {
  await view.get('form input').setValue('LE')
  await view.get('form').trigger('submit')
  await flushPromises()
}
const file = async (view: VueWrapper, name: string) => {
  const picker = view.get('input[type=file]')
  Object.defineProperty(picker.element, 'files', { configurable: true, value: [new File(['合成'], name)] })
  await picker.trigger('change')
}
afterEach(() => { views.splice(0).forEach(wrapper => wrapper.unmount()); vi.restoreAllMocks() })

describe('板纸价格预检面板', () => {
  it('上传选择准确版本，迟到结果不会覆盖更换 Base 后的草稿', async () => {
    vi.spyOn(sheetPricePreflightApi, 'metadata').mockResolvedValue({ code: 0, message: '', data: metadata })
    let resolve!: (value: { code: number; message: string; data: PricePreview }) => void
    const send = vi.spyOn(sheetPricePreflightApi, 'file').mockReturnValue(new Promise(value => { resolve = value }))
    const view = panel()
    await read(view)
    await view.get('form select').setValue('0')
    expect(view.text()).toContain('USD')
    expect(view.text()).toContain('[1, 9)')
    await file(view, 'price.xlsx')
    await button(view, '运行只读预检').trigger('click')
    expect(send.mock.calls[0]![1]).toMatchObject({ contextId: 'context', profileRef: profile.profileRef, rowSupplements: [] })
    await view.setProps({ baseCd: 'B2' })
    resolve({ code: 0, message: '', data: observation })
    await flushPromises()
    expect(view.text()).not.toContain('模拟工作表')
    expect(view.text()).not.toContain('预检通过')
  })

  it('逐行补充后重新预检，文件、产品原引用和零价理由完整传递', async () => {
    vi.spyOn(sheetPricePreflightApi, 'metadata').mockResolvedValue({ code: 0, message: '', data: metadata })
    const row = { rowKey: 'L:17', sourceLine: 17, rawValues: Array.from({ length: 13 }, () => '0'), classification: 'ERROR', issues: [] }
    const send = vi.spyOn(sheetPricePreflightApi, 'file')
      .mockResolvedValueOnce({ code: 0, message: '', data: { ...observation, status: 'INVALID', rows: [row] } })
      .mockResolvedValueOnce({ code: 0, message: '', data: { ...observation, rows: [row] } })
    const view = panel()
    await read(view)
    await view.get('form select').setValue('0')
    await file(view, 'price.xlsx')
    await button(view, '运行只读预检').trigger('click')
    await flushPromises()
    await view.get('[aria-label="L:17 精确产品"]').setValue('0')
    await view.get('[aria-label="L:17 零价理由"]').setValue('模拟零价理由')
    await button(view, '运行只读预检').trigger('click')
    await flushPromises()
    expect(send.mock.calls[1]![1].rowSupplements).toEqual([{ rowKey: 'L:17', productReference: profile.productPolicy.allowedProducts[0]!.reference,
      zeroReason: '模拟零价理由' }])
    expect(send.mock.calls[1]![2]).toBe(send.mock.calls[0]![2])
    expect(view.text()).toContain('预检通过')
  })

  it('手工模式保留十进制价格和原行标识，无效扩展名不会调用服务', async () => {
    vi.spyOn(sheetPricePreflightApi, 'metadata').mockResolvedValue({ code: 0, message: '', data: metadata })
    const send = vi.spyOn(sheetPricePreflightApi, 'manual').mockResolvedValue({ code: 0, message: '', data: { ...observation, file: null } })
    const view = panel()
    await read(view)
    await view.get('form select').setValue('0')
    await file(view, 'old.xls')
    expect(view.get('[role=alert]').text()).toContain('请选择原始 XLSX 文件')
    await view.get('input[value=manual]').setValue(true)
    await button(view, '添加行').trigger('click')
    await view.get('input[maxlength="500"]').setValue('模拟录入')
    await view.get('[aria-label="1 单价"]').setValue('12345678901.2345')
    await button(view, '运行只读预检').trigger('click')
    await flushPromises()
    expect(send.mock.calls[0]![2]).toBe('模拟录入')
    expect(send.mock.calls[0]![3][0]).toMatchObject({ rowId: expect.any(String), unitPrice: '12345678901.2345' })
    await button(view, '清空预检').trigger('click')
    expect(view.find('[aria-label="1 单价"]').exists()).toBe(false)
  })
})
