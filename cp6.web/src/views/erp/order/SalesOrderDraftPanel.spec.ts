import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EVENT, AUTH_EPOCH } from '@/auth/identity'
import { matchesSalesDraftReceipt, useSalesOrderDraftStore } from '@/stores/salesOrderDraft'
import type { SalesDraftBody, SalesDraftCommand, SalesDraftReceipt, SalesDraftView } from '@/api/erp/salesOrderDraft'
import SalesOrderDraftPanel from './SalesOrderDraftPanel.vue'

const api = vi.hoisted(() => ({ read: vi.fn(), preview: vi.fn(), send: vi.fn(), original: vi.fn() }))
vi.mock('@/api/erp/salesOrderDraft', () => ({ salesOrderDraft: api }))

const order = 'e4acf99d-c604-4ca1-a7c9-1ea01d16c05a'
const commandKey = 'f1a5b8f8-3f11-42d1-aaba-90d56ed91860'
const receiptId = 'dc0d9bb2-c030-4fbb-9aaf-34e48bc7e78d'
const initialEtag = `"ORD1:${order}:AAAAAAAAAAE"`
const command: SalesDraftCommand = { operation: 'ORD_DRAFT_SAVE', commandKey,
  targetId: order, targetVersion: '2', etag: initialEtag, body: '{"editingVersion":"1"}' }
const receipt: SalesDraftReceipt = { locator: { operation: command.operation, commandKey },
  receiptId, targetId: order, targetVersion: '2', scope: 'ENTITY_APPLY', outcome: 'COMMITTED', canOpen: true,
  completedAt: '2026-12-31T12:00:00Z', replayed: false, noEffectProven: false, finalityEvidence: null }
const body: SalesDraftBody = { editingVersion: '1', lines: [], schedules: [], notes: null, soldTo: null,
  billTo: null, payer: null, currency: null, paymentTerms: null, deliveryTerms: null, shipTo: null,
  responsibleActor: null, customerOrderReference: null }
const view: SalesDraftView = { orderId: order, orderNumber: 'ORD2026120001', lifecycle: 'DRAFT', etag: initialEtag,
  editingVersion: '1', effectiveVersion: null, draft: body, effective: null, salesOrganization: 'D001',
  sourceKind: 'DIRECT_EVIDENCED', asOf: '2026-12-31T12:00:00Z', missingConditions: [{ conditionId: 'LINE_REQUIRED',
    ownerContract: 'ORD-DRAFT/1', policy: null, requiredness: 'REQUIRED', evidenceState: 'NOT_SATISFIED',
    evidence: null, requiredBefore: 'CONFIRM', blockedActions: ['CONFIRM'] }] }

const mounts: ReturnType<typeof mount>[] = []
let pinia: ReturnType<typeof createPinia>

beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  localStorage.setItem(AUTH_EPOCH, 'simulated-identity')
  vi.resetAllMocks()
  api.read.mockResolvedValue(view)
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: (_: string, options: unknown, run?: (lock: unknown) => Promise<void>) =>
      run ? run({}) : (options as () => Promise<void>)(),
  } })
  pinia = createPinia()
  setActivePinia(pinia)
})
afterEach(() => mounts.splice(0).forEach(wrapper => wrapper.unmount()))

function panel() {
  const wrapper = mount(SalesOrderDraftPanel, {
    props: { canCreate: true, canEdit: true, canDiscard: true },
    global: { plugins: [pinia, createI18n({ legacy: false, locale: 'zh-CN' })],
      stubs: { 'el-card': { template: '<div><slot /></div>' } } },
  })
  mounts.push(wrapper)
  return wrapper
}

describe('销售草稿回执', () => {
  it('两侧同缺或单侧缺字段不能匹配，并校验当前对象、原键及版本', () => {
    const { targetVersion: _, ...withoutCommandVersion } = command
    const { targetVersion: __, ...withoutResultVersion } = receipt
    expect(matchesSalesDraftReceipt(withoutCommandVersion, withoutResultVersion)).toBe(false)
    expect(matchesSalesDraftReceipt(command, withoutResultVersion)).toBe(false)
    expect(matchesSalesDraftReceipt(withoutCommandVersion, receipt)).toBe(false)
    expect(matchesSalesDraftReceipt(command, { ...receipt, targetVersion: Number.NaN })).toBe(false)
    expect(matchesSalesDraftReceipt(command, { ...receipt, targetVersion: '3' })).toBe(false)
    expect(matchesSalesDraftReceipt(command, { ...receipt, locator: { operation: command.operation } })).toBe(false)
    expect(matchesSalesDraftReceipt(command, { ...receipt, locator: { ...receipt.locator, commandKey: '' } })).toBe(false)
    expect(matchesSalesDraftReceipt(command, { ...receipt, targetId: order.toUpperCase() })).toBe(true)
    expect(matchesSalesDraftReceipt(command, { ...receipt,
      locator: { ...receipt.locator, commandKey: commandKey.toUpperCase() } })).toBe(false)
  })

  it('用绑定订单的强标签提交，并按头版本匹配回执', async () => {
    const store = useSalesOrderDraftStore()
    const etag = `"ORD1:${order}:AAAAAAAAAAM"`
    api.read.mockResolvedValue({ ...view, etag })
    store.replace({ ...view, etag, lifecycle: 'CONFIRMED', draft: null, editingVersion: null, effective: body, effectiveVersion: '1' })
    const wrapper = panel()
    api.send.mockImplementationOnce(async (request: SalesDraftCommand) => ({
      ...receipt, locator: { operation: request.operation, commandKey: request.commandKey },
      targetVersion: '4', canOpen: false
    }))
    const save = wrapper.findAll('button').find(button => button.text() === '保存编辑稿')!
    await save.trigger('click')
    await flushPromises()
    expect(api.send).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      targetId: order, targetVersion: '4', etag
    }))
    expect(store.pending).toBeUndefined()
    expect(matchesSalesDraftReceipt({
      ...command, etag: `"ORD1:${receiptId}:AAAAAAAAAAE"`
    }, receipt)).toBe(false)
  })

  it('读取当前草稿显示 Confirm 缺项，移除或替换草稿同步丢弃预检', async () => {
    api.read.mockResolvedValue(view)
    const wrapper = panel()
    await wrapper.get('input').setValue(order)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('尚无有效版')
    expect(wrapper.text()).toContain('补齐以下资料后才能提交商业确认')
    expect(wrapper.text()).toContain('商业行')
    const store = useSalesOrderDraftStore()
    store.preview = { orderId: order, previewId: receiptId, editingVersion: '1', originalDigest: 'a'.repeat(64),
      rowCount: 1, errors: [], expiresAt: '2026-12-07T02:50:00Z' }
    await wrapper.get('textarea').setValue('新的编辑稿')
    expect(store.preview).toBeUndefined()
    await wrapper.findAll('button').find(button => button.text() === '清空当前视图')!.trigger('click')
    expect(store.view).toBeUndefined()
  })

  it('补录准确来源凭证会使旧预检失效，并随编辑稿提交', async () => {
    const store = useSalesOrderDraftStore()
    store.replace(view)
    store.preview = { orderId: order, previewId: receiptId, editingVersion: '1', originalDigest: 'a'.repeat(64),
      rowCount: 1, errors: [], expiresAt: '2026-12-07T02:50:00Z' }
    const wrapper = panel()
    await wrapper.get('input[name="evidence-id"]').setValue(receiptId)
    await wrapper.get('input[name="evidence-version"]').setValue('1')
    await wrapper.get('input[name="evidence-digest"]').setValue('b'.repeat(64))
    await wrapper.findAll('button').find(button => button.text() === '补录来源凭证')!.trigger('click')
    expect(store.preview).toBeUndefined()
    api.send.mockRejectedValueOnce({ response: { status: 503, headers: { 'cache-control': 'no-store' }, data: { message: 'TECHNICAL_RETRY' } } })
    await wrapper.findAll('button').find(button => button.text() === '保存编辑稿')!.trigger('click')
    await flushPromises()
    const request = api.send.mock.calls[0]![0] as SalesDraftCommand
    expect(JSON.parse(request.body)).toMatchObject({ supplementalSourceEvidence: [{ evidenceId: receiptId,
      evidenceVersion: '1', contentDigest: 'b'.repeat(64) }] })
  })

  it('已回滚可按同键同体重试，换身份后撤屏并隔离旧恢复记录', async () => {
    const store = useSalesOrderDraftStore()
    store.replace(view)
    const wrapper = panel()
    api.send.mockRejectedValueOnce({ response: { status: 503, headers: { 'cache-control': 'no-store' }, data: { message: 'TECHNICAL_RETRY' } } })
    await wrapper.findAll('button').find(button => button.text() === '保存编辑稿')!.trigger('click')
    await flushPromises()
    const original = api.send.mock.calls[0]![0] as SalesDraftCommand
    expect(store.pending?.retryConfirmed).toBe(true)
    let deliver!: (value: SalesDraftReceipt) => void
    api.send.mockImplementationOnce(() => new Promise(resolve => { deliver = resolve }))
    await wrapper.findAll('button').find(button => button.text() === '按原键重试')!.trigger('click')
    await flushPromises()
    expect(api.send.mock.calls[1]![0]).toMatchObject({ commandKey: original.commandKey, body: original.body })
    localStorage.setItem(AUTH_EPOCH, 'simulated-other-identity')
    window.dispatchEvent(new Event(AUTH_EVENT))
    deliver({ ...receipt, locator: { ...receipt.locator, commandKey: original.commandKey } })
    await flushPromises()
    expect(api.read).toHaveBeenCalledTimes(2)
    expect(JSON.stringify(localStorage)).toContain(original.commandKey)
    expect(store.pending).toBeUndefined()
    expect(store.view).toBeUndefined()
  })
})

it('报价草稿只补交期和收货，整单作废说明返量，不提供导入、增删行或放弃编辑版', async () => {
  useSalesOrderDraftStore().replace({ ...view, sourceKind: 'QTN' })
  const wrapper = panel()
  await flushPromises()
  expect(wrapper.find('input[type="file"]').exists()).toBe(false)
  expect(wrapper.find('[data-quote-schedules]').exists()).toBe(true)
  expect(wrapper.text()).toContain('作废整单')
  expect(wrapper.text()).toContain('归还')
  expect(wrapper.text()).not.toContain('放弃编辑版')
})

it('原请求未返回就卸载时，同人重开只查原号，第二个订单仍能打开', async () => {
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: (_: string, run: () => Promise<void>) => run(),
  } })
  const store = useSalesOrderDraftStore()
  store.replace(view)
  api.send.mockImplementationOnce(() => new Promise(() => {}))
  api.original.mockRejectedValue({ response: { status: 404 } })
  const first = panel()
  await first.findAll('button').find(button => button.text() === '保存编辑稿')!.trigger('click')
  await flushPromises()
  const sent = api.send.mock.calls[0]![0]
  first.unmount()
  pinia = createPinia()
  setActivePinia(pinia)
  const next = panel()
  await flushPromises()
  expect(api.original).toHaveBeenCalledWith(expect.objectContaining({ commandKey: sent.commandKey, body: sent.body }))
  expect(api.send).toHaveBeenCalledTimes(1)
  expect(next.get('form input').element.matches(':disabled')).toBe(false)
  expect(JSON.stringify(localStorage)).toContain(sent.commandKey)
})

it('清空重开同一销售单时不再沿用原编辑稿的重试资格', async () => {
  const store = useSalesOrderDraftStore()
  store.replace(view)
  const page = panel()
  api.send.mockRejectedValueOnce({ response: { status: 503, headers: { 'cache-control': 'no-store' }, data: { message: 'TECHNICAL_RETRY' } } })
  await page.findAll('button').find(b => b.text() === '保存编辑稿')!.trigger('click')
  await flushPromises()
  expect(page.text()).toContain('按原键重试')
  await page.findAll('button').find(b => b.text() === '清空当前视图')!.trigger('click')
  await page.get('form input').setValue(order)
  await page.get('form').trigger('submit')
  await flushPromises()
  expect(page.text()).not.toContain('按原键重试')
  expect(page.text()).toContain('继续修改')
  expect(api.send).toHaveBeenCalledTimes(1)
})
