import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, disposePinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import ElementPlus, { ElFormItem, ElMessage, ElMessageBox, ElOption, ElRadioButton, ElSelect } from 'element-plus'
import OrderEntryView from './OrderEntryView.vue'
import Step1HeaderAndDetails from './order/Step1HeaderAndDetails.vue'
import { identityStamp, ORDER_FX_RECOVERY_PREFIX } from '@/auth/identity'
import { useOrderStore } from '@/stores/order'
import { usePermissionStore } from '@/stores/permission'
import { OrderOperationType } from '@/types/erp/order'

const api = vi.hoisted(() => ({ create: vi.fn(), creditCheck: vi.fn(), lookupBySetProductCd: vi.fn() }))
const fx = vi.hoisted(() => ({ options: vi.fn(), read: vi.fn() }))
const creditPolicy = vi.hoisted(() => vi.fn())
vi.mock('@/api/erp/order', () => ({ orderApi: api }))
vi.mock('@/api/fin/fxPublication', async original => ({ ...await original<object>(), fxPublication: fx }))
vi.mock('@/api/fin/creditPolicy', () => ({ readOrderCreditPolicy: creditPolicy }))

const scope = { environmentId: 'SIM', tenantId: 'T', legalEntityKey: 'L', ledgerKey: 'B', mode: 'REAL' }
const rights = ['erp-order:add', 'erp-order:edit', 'erp-order:query', 'erp-fx-rate:read', 'erp-fx-rate:source-read',
  'erp-fx-rate:history', 'erp-fx-rate:resolve']
let pinia: ReturnType<typeof createPinia>
let page: ReturnType<typeof mount>
let selection: string
const order = () => useOrderStore(pinia)
const step = () => page.getComponent(Step1HeaderAndDetails)
const rateInput = () => page.get<HTMLInputElement>('.footer-card label input')
const record = () => sessionStorage.getItem(ORDER_FX_RECOVERY_PREFIX + identityStamp())
const body = () => JSON.stringify(order().buildDto())

function openPage() {
  const i18n = createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false,
    messages: { 'zh-CN': { sales: { btn: { save: '保存订单' } } } } })
  page = mount(OrderEntryView, { attachTo: document.body, global: {
    plugins: [pinia, i18n, ElementPlus], directives: { permission: {} }, stubs: { MasterReferenceDialog: true },
  } })
}
async function click(text: string, inFirstStep = false) {
  const buttons = (inFirstStep ? step() : page).findAll('button')
  const button = buttons.find(item => item.text() === text)
  expect(button, text).toBeDefined()
  expect(button!.element.disabled, text).toBe(false)
  await button!.trigger('click')
  await flushPromises()
}
async function enterOrder() {
  const fields = step().findAllComponents(ElFormItem)
  const type = fields.find(field => field.props('label') === '受注区分')!.getComponent(ElSelect)
  await type.get('.el-select__wrapper').trigger('click')
  await type.findAllComponents(ElOption).find(option => option.props('value') === '40')!.trigger('click')
  await fields.find(field => field.props('label') === '得意先 CD')!.get('input').setValue('客户-SIM')
  await click('行追加', true)
  await step().get('.el-table__body-wrapper tbody tr input').setValue('产品-SIM')
}
async function clearFromToolbar(accept = true) {
  await click('クリア', true)
  const buttons = Array.from(document.querySelectorAll<HTMLButtonElement>('.el-message-box__btns button'))
  const choice = buttons.find(button => button.textContent?.trim() === (accept ? 'OK' : 'キャンセル'))
  expect(choice).toBeDefined()
  choice!.click()
  await flushPromises()
}
function pendingResponse(mock: typeof api.create) {
  let resolve!: (result: unknown) => void, reject!: (error: unknown) => void
  mock.mockReturnValueOnce(new Promise((yes, no) => { resolve = yes; reject = no }))
  return { resolve, reject }
}
async function submit() {
  await rateInput().setValue(selection)
  await click('保存订单')
}
async function startPendingOrder() {
  const response = pendingResponse(api.create)
  await submit()
  expect(api.create).toHaveBeenCalledTimes(1)
  const stored = JSON.parse(record()!)
  expect(order().fxDraftCommand).toBe(stored.command)
  expect(stored.body).toBe(body())
  return { response, stored }
}
function success(originalBody: string, readable: boolean) {
  return { code: 0, webOrderNo: 'SIM-OLD', readbackUnavailable: !readable,
    data: readable ? { ...JSON.parse(originalBody), webOrderNo: 'SIM-OLD', rowVersion: 'V1' } : null }
}

beforeEach(async () => {
  localStorage.clear()
  sessionStorage.clear()
  for (const mock of [...Object.values(api), ...Object.values(fx)]) mock.mockReset()
  creditPolicy.mockReset()
  api.creditCheck.mockResolvedValue({ code: 0, data: { isOver: false } })
  fx.options.mockResolvedValue({ actions: [], choices: [] })
  vi.spyOn(ElMessage, 'success')
  pinia = createPinia()
  usePermissionStore(pinia).applyCurrent(rights)
  selection = JSON.stringify([crypto.randomUUID(), crypto.randomUUID(), JSON.stringify(Object.values(scope))])
  openPage()
  await enterOrder()
})
afterEach(async () => {
  page.unmount()
  disposePinia(pinia)
  ElMessageBox.close()
  ElMessage.closeAll()
  await flushPromises()
  document.body.replaceChildren()
  vi.restoreAllMocks()
})

it.each([true, false])('第一步清空并重录相同正文后，旧成功只提示原单号，详情可读=%s', async readable => {
  const { response, stored } = await startPendingOrder()
  const oldRecord = record()
  await clearFromToolbar()
  expect(order().fxDraftCommand).toBeUndefined()
  expect(rateInput().element.value).toBe('')
  expect(record()).toBe(oldRecord)
  await enterOrder()
  expect(body()).toBe(stored.body)

  vi.mocked(ElMessage.success).mockClear()
  response.resolve(success(stored.body, readable))
  await flushPromises()
  expect(record()).toBeNull()
  expect(body()).toBe(stored.body)
  expect(order().isNew && order().isDirty).toBe(true)
  expect(ElMessage.success).toHaveBeenCalledExactlyOnceWith('原订单 SIM-OLD 已保存。')
})

it('信用政策只显示当前账套的明确模式，旧响应及撤权后的响应不填入页面', async () => {
  usePermissionStore(pinia).applyCurrent([...rights, 'fin-cost:query'])
  const old = pendingResponse(creditPolicy)
  const fresh = pendingResponse(creditPolicy)
  const first = crypto.randomUUID()
  const second = crypto.randomUUID()
  await rateInput().setValue(JSON.stringify([first.toUpperCase(), crypto.randomUUID(), 'SIM-FIRST']))
  await rateInput().setValue(JSON.stringify([second, crypto.randomUUID(), 'SIM-NEXT']))
  expect(creditPolicy.mock.calls.map(([context]) => context)).toEqual([first, second])
  const notice = () => page.find('.credit-policy-notice')
  const active = { status: 'ACTIVE', protectedAction: 'ORDER_CREATE', modesVisible: true }
  old.resolve({ ...active, missingLimitMode: 'EXPLICIT_UNLIMITED', zeroLimitMode: 'EXPLICIT_UNLIMITED' })
  await flushPromises()
  expect(notice().exists()).toBe(false)
  fresh.resolve({ ...active, missingLimitMode: 'MANUAL_REVIEW', zeroLimitMode: 'ZERO_LIMIT' })
  await flushPromises()
  expect(notice().text()).toContain('额度缺失时人工复核，额度为零时按零额度处理')

  const revoked = pendingResponse(creditPolicy)
  await rateInput().setValue(JSON.stringify([first, crypto.randomUUID(), 'SIM-RETURN']))
  usePermissionStore(pinia).applyCurrent(rights)
  revoked.resolve({ ...active, missingLimitMode: 'EXPLICIT_UNLIMITED', zeroLimitMode: 'EXPLICIT_UNLIMITED' })
  await flushPromises()
  expect(notice().exists()).toBe(false)
  expect(api.create).not.toHaveBeenCalled()
})

it.each([
  {},
  { missingLimitMode: 'BLOCK' },
  { missingLimitMode: 'BLOCK', zeroLimitMode: null },
])('信用政策缺失模式字段时显示不可读，字段=%j', async modes => {
  usePermissionStore(pinia).applyCurrent([...rights, 'fin-cost:query'])
  creditPolicy.mockResolvedValueOnce({ status: 'ACTIVE', protectedAction: 'ORDER_CREATE', modesVisible: true, ...modes })
  await rateInput().setValue(selection)
  await flushPromises()
  expect(page.get('.credit-policy-notice').text()).toBe('当前无法读取该账套的信用政策。')
})

it('第一步清空后以相同正文和选率取得新键，旧提交详情不可读时新草稿和新记录逐字节保留', async () => {
  const { response, stored } = await startPendingOrder()
  await clearFromToolbar()
  await enterOrder()
  expect(body()).toBe(stored.body)
  page.unmount()
  fx.options.mockResolvedValue({ actions: ['read', 'source-read', 'history'], choices: [{ scope, contextToken: 'SIM-BOOK' }] })
  fx.read.mockResolvedValueOnce({ kind: 'USED', commandId: stored.command, receipt: { result: { businessKey: 'SIM-OLD' } } })
  openPage()
  await flushPromises()
  expect(fx.read).toHaveBeenCalledWith('SIM-BOOK', '/order-uses/' + stored.command)
  expect(record()).toBeNull()
  api.create.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
  await submit()
  const latest = record()!, next = JSON.parse(latest)
  expect(next.body).toBe(stored.body)
  expect(next.selection).toBe(stored.selection)
  expect(next.command).not.toBe(stored.command)
  expect(next.effect).not.toBe(stored.effect)

  vi.mocked(ElMessage.success).mockClear()
  response.resolve(success(stored.body, false))
  await flushPromises()
  expect(record()).toBe(latest)
  expect(body()).toBe(next.body)
  expect(order().fxDraftCommand).toBe(next.command)
  expect(rateInput().element.value).toBe(selection)
  expect(order().isNew && order().isDirty).toBe(true)
  expect(page.text()).toContain('按原键重试')
  expect(ElMessage.success).toHaveBeenCalledExactlyOnceWith('原订单 SIM-OLD 已保存。')
})

it('取消第一步清空确认后，原表单仍接收成功并载入原订单', async () => {
  const { response, stored } = await startPendingOrder()
  await clearFromToolbar(false)
  expect(order().fxDraftCommand).toBe(stored.command)
  expect(rateInput().element.value).toBe(selection)
  expect(body()).toBe(stored.body)
  response.resolve(success(stored.body, true))
  await flushPromises()
  expect(order().isEdit).toBe(true)
  expect(order().order.webOrderNo).toBe('SIM-OLD')
  expect(record()).toBeNull()
})

it('切换模式后返回新建，原样正文不再属于旧提交', async () => {
  order().order.webOrderNo = 'SIM-LOADED'
  const { response, stored } = await startPendingOrder()
  for (const mode of [OrderOperationType.View, OrderOperationType.New]) {
    const radio = page.findAllComponents(ElRadioButton).find(option => option.props('value') === mode)!
    await radio.get('input').setValue(true)
    await flushPromises()
    expect(order().operationType).toBe(mode)
  }
  expect(order().fxDraftCommand).toBeUndefined()
  expect(rateInput().element.value).toBe('')
  response.resolve(success(stored.body, true))
  await flushPromises()
  expect(body()).toBe(stored.body)
  expect(order().isNew).toBe(true)
})

it('重新引入全部相同明细后，旧回执不替换当前草稿', async () => {
  const { response, stored } = await startPendingOrder()
  api.lookupBySetProductCd.mockResolvedValueOnce({ code: 0, data: JSON.parse(stored.body).details })
  await step().get('input[placeholder="製品 CD で部材引入"]').setValue('部材-SIM')
  await click('引入', true)
  expect(api.lookupBySetProductCd).toHaveBeenCalledWith('部材-SIM')
  expect(body()).toBe(stored.body)
  expect(order().fxDraftCommand).toBeUndefined()
  expect(rateInput().element.value).toBe('')
  response.resolve(success(stored.body, true))
  await flushPromises()
  expect(body()).toBe(stored.body)
  expect(order().isNew).toBe(true)
})

it('复制明细行后保留新增行及当前草稿', async () => {
  const { response, stored } = await startPendingOrder()
  await step().get('.el-table__body-wrapper tbody tr').trigger('click')
  await click('行コピー', true)
  expect(order().order.details).toHaveLength(2)
  const copied = body()
  expect(copied).not.toBe(stored.body)
  response.resolve(success(stored.body, true))
  await flushPromises()
  expect(body()).toBe(copied)
  expect(order().isNew).toBe(true)
})

it('信用检查期间第一步清空并重录相同正文，旧保存不会发出订单请求', async () => {
  const credit = pendingResponse(api.creditCheck)
  const original = body()
  await submit()
  expect(api.creditCheck).toHaveBeenCalledTimes(1)
  await clearFromToolbar()
  await enterOrder()
  expect(body()).toBe(original)
  credit.resolve({ code: 0, data: { isOver: false } })
  await flushPromises()
  expect(api.create).not.toHaveBeenCalled()
  expect(record()).toBeNull()
  expect(body()).toBe(original)
})

it('第一步清空后重进空草稿，迟到的确认回滚只更新原恢复记录', async () => {
  const { response, stored } = await startPendingOrder()
  await clearFromToolbar()
  page.unmount()
  openPage()
  response.reject({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
  await flushPromises()
  expect(JSON.parse(record()!)).toMatchObject({ command: stored.command, body: stored.body, retryConfirmed: true })
  expect(order().fxDraftCommand).toBeUndefined()
  expect(rateInput().element.value).toBe('')
  expect(order().order.details).toHaveLength(0)
  expect(page.text()).not.toContain('按原键重试')
})
