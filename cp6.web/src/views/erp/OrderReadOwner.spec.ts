import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, disposePinia, type Pinia } from 'pinia'
const api = vi.hoisted(() => ({ searchList: vi.fn(), exportListCsv: vi.fn(), getByWebOrderNo: vi.fn(),
  lookupByHaibaiNo: vi.fn(), creditCheck: vi.fn(), create: vi.fn(), update: vi.fn(), remove: vi.fn() }))
const messages = vi.hoisted(() => ({ success: vi.fn(), warning: vi.fn(), error: vi.fn(), confirm: vi.fn() }))
const fx = vi.hoisted(() => ({ options: vi.fn(), read: vi.fn() }))
vi.mock('@/api/http', () => ({ default: { get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() } }))
vi.mock('@/api/erp/order', () => ({ orderApi: api }))
vi.mock('@/api/fin/fxPublication', async (original) => ({ ...(await original<object>()), fxPublication: fx }))
vi.mock('element-plus', () => ({ ElMessage: messages, ElMessageBox: { confirm: messages.confirm } }))
vi.mock('vue-i18n', async importOriginal => ({ ...await importOriginal<typeof import('vue-i18n')>(), useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('vue-router', () => ({ useRouter: () => ({ push: vi.fn() }) }))
import OrderListView from './OrderListView.vue'
import OrderEntryView from './OrderEntryView.vue'
import { AUTH_EVENT, AUTH_EPOCH, identityStamp, newEpoch } from '@/auth/identity'
import { permission } from '@/directives/permission'
import { usePermissionStore } from '@/stores/permission'
import { OrderOperationType } from '@/types/erp/order'

let pinia: Pinia
let view: ReturnType<typeof mount> | undefined
function render(entry = false, realPermissions = false, appPinia = createPinia()): any {
  pinia = appPinia
  if (realPermissions) { const p = usePermissionStore(pinia); p.actionKeys = new Set(['erp-order:edit']); p.loaded = true }
  view = mount(entry ? OrderEntryView : OrderListView, { global: { plugins: [pinia],
    directives: { loading: {}, permission: realPermissions ? permission : {} }, stubs: {
      CpListPage: { props: ['columns', 'fetch'], template: '<div><span v-for="c in columns" :key="c.prop" data-column>{{c.prop}}</span><slot name="toolbar" /></div>' },
      ElCard: { template: '<div><slot /></div>' }, ElSteps: true, ElStep: true, ElInput: true,
      ElTag: true, ElForm: { template: '<div><slot /></div>' }, ElFormItem: { template: '<div><slot /></div>' },
      ElRadioGroup: true, ElRadioButton: true, ElCheckbox: true, ElIcon: true, CpTag: true,
      ElButton: { props: ['disabled'], template: '<button :disabled="disabled"><slot /></button>' },
      Step1HeaderAndDetails: true, Step2BasicInfo: true, Step3ProcessInfo: true, OrderCancelDialog: true,
    } } })
  return view.vm as any
}
function changeIdentity() { localStorage.setItem(AUTH_EPOCH, crypto.randomUUID()); window.dispatchEvent(new Event(AUTH_EVENT)) }
const query = { page: 1, size: 20, filters: {} }
const row = { webOrderNo: 'ORDER-1', webOrderDetailNo: 1, individualUnitPrice: 17, amount: 34 }
const document = { webOrderNo: 'ORDER-1', customerCd: 'C', orderType: '1', details: [{ ...row, productCd: 'P', processes: [], processNotes: [], materials: [] }] }
const fxScope = { environmentId: 'SIM', tenantId: 'T', legalEntityKey: 'L', ledgerKey: 'B', mode: 'REAL' }
const fxPermissions = ['erp-order:add', 'erp-order:query', 'erp-fx-rate:read', 'erp-fx-rate:source-read',
  'erp-fx-rate:history', 'erp-fx-rate:resolve']
const fxStorageKey = () => 'cp6-order-fx-original:' + identityStamp()
const rejected = (status: number, message: string) => ({ response: { status, data: { code: status, message } } })
function prepareFxOrder() {
  const vm = render(true)
  usePermissionStore(pinia).applyCurrent(fxPermissions)
  vm.store.loadFromDto(structuredClone(document))
  vm.fxSelection = JSON.stringify([crypto.randomUUID(), crypto.randomUUID(), JSON.stringify(Object.values(fxScope))])
  return vm
}
const retryButton = () => view!.findAll('button').find(button => button.text() === '按原键重试')

beforeEach(() => {
  localStorage.clear(); sessionStorage.clear(); vi.clearAllMocks()
  Object.values(api).forEach(mock => mock.mockReset())
  Object.values(fx).forEach(mock => mock.mockReset())
  messages.confirm.mockReset().mockResolvedValue('confirm')
  api.creditCheck.mockResolvedValue({ code: 0, data: { isOver: false } })
})

describe('订单汇率提交与恢复', () => {
  it('服务确认回滚后，刷新页面仍可按原键发送完全相同的正文', async () => {
    const vm = prepareFxOrder()
    const key = fxStorageKey()
    let storedAtFirstRequest: string | null = null
    api.create.mockImplementationOnce(() => {
      storedAtFirstRequest = sessionStorage.getItem(key)
      return Promise.reject(rejected(503, 'TECHNICAL_RETRY'))
    })
    await vm.onSave()
    await flushPromises()
    const [body, command] = api.create.mock.calls[0]!
    expect(storedAtFirstRequest).toContain(command.command)
    expect(storedAtFirstRequest).toContain('"body":')
    expect(JSON.parse(storedAtFirstRequest!).stamp).toBe(identityStamp())
    expect(api.create).toHaveBeenCalledTimes(1)
    expect(fx.read).not.toHaveBeenCalled()

    view!.unmount()
    disposePinia(pinia)
    render(true)
    usePermissionStore(pinia).applyCurrent(fxPermissions)
    await flushPromises()
    expect(api.create).toHaveBeenCalledTimes(1)
    expect(retryButton()).toBeDefined()

    let complete!: (response: unknown) => void
    api.create.mockImplementationOnce(() => new Promise(resolve => { complete = resolve }))
    await retryButton()!.trigger('click')
    await flushPromises()
    expect(api.create).toHaveBeenCalledTimes(2)
    expect(JSON.stringify(api.create.mock.calls[1]![0])).toBe(JSON.stringify(body))
    expect(api.create.mock.calls[1]![1]).toEqual(command)
    expect(sessionStorage.getItem(key)).toContain(command.command)
    complete({ code: 0, data: { ...document, webOrderNo: 'ORDER-FX' } })
    await flushPromises()
    expect(sessionStorage.getItem(key)).toBeNull()
  })

  it('提交期间返回订单页，旧页面收到确认回滚后新页面可按原键重试', async () => {
    const vm = prepareFxOrder()
    fx.options.mockResolvedValue({ actions: [], choices: [] })
    let fail!: (error: unknown) => void
    api.create.mockImplementationOnce(() => new Promise((_, reject) => { fail = reject }))
    const saving = vm.onSave()
    await flushPromises()
    view!.unmount()
    disposePinia(pinia)
    render(true)
    usePermissionStore(pinia).applyCurrent(fxPermissions)
    await flushPromises()
    expect(retryButton()).toBeUndefined()

    fail(rejected(503, 'TECHNICAL_RETRY'))
    await saving
    await flushPromises()
    expect(retryButton()).toBeDefined()
    api.create.mockResolvedValueOnce({ code: 0, data: { ...document, webOrderNo: 'ORDER-FX' } })
    await retryButton()!.trigger('click')
    await flushPromises()
    expect(api.create).toHaveBeenCalledTimes(2)
    expect(api.create.mock.calls[1]).toEqual(api.create.mock.calls[0])
    expect(sessionStorage.getItem(fxStorageKey())).toBeNull()
  })

  it.each(['订单正文', '汇率选择'])('修改%s以后保存使用新命令键和新效果键', async field => {
    const vm = prepareFxOrder()
    api.create.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
    await vm.onSave()
    const [body, command] = api.create.mock.calls[0]!
    if (field === '订单正文') vm.store.order.details[0].amount = 77
    else vm.fxSelection = JSON.stringify([command.context, crypto.randomUUID(), command.scope])
    await flushPromises()
    expect(retryButton()).toBeUndefined()

    api.create.mockRejectedValueOnce(rejected(412, 'RATE_SELECTION_STALE'))
    await vm.onSave()
    expect(api.create).toHaveBeenCalledTimes(2)
    const [changedBody, changedCommand] = api.create.mock.calls[1]!
    expect(changedCommand.command).not.toBe(command.command)
    expect(changedCommand.effect).not.toBe(command.effect)
    if (field === '订单正文') {
      expect(body.details[0].amount).toBe(34)
      expect(changedBody.details[0].amount).toBe(77)
    } else {
      expect(changedCommand.selection).not.toBe(command.selection)
    }
    expect(sessionStorage.getItem(fxStorageKey())).toBeNull()
  })

  it.each([
    ['断网', new Error('连接中断')],
    ['普通 500', rejected(500, 'INTERNAL_ERROR')],
    ['提交结果未知的 503', rejected(503, 'OPERATIONS_OUTCOME_UNKNOWN')],
  ])('%s和原件查询统一 404 都保留恢复记录并禁止重发', async (_label, error) => {
    const vm = prepareFxOrder()
    fx.options.mockResolvedValue({ actions: ['read', 'source-read', 'history'],
      choices: [{ scope: fxScope, contextToken: 'recovery-context' }] })
    fx.read.mockRejectedValueOnce(rejected(404, 'NOT_FOUND_OR_NOT_VISIBLE'))
    api.create.mockRejectedValueOnce(error)
    await vm.onSave()
    await flushPromises()
    const [, command] = api.create.mock.calls[0]!
    const key = fxStorageKey()
    expect(fx.read).toHaveBeenCalledWith('recovery-context', '/order-uses/' + command.command)
    const pending = sessionStorage.getItem(key)
    expect(pending).toContain(command.command)
    expect(retryButton()).toBeUndefined()
    await vm.onSave()
    expect(api.create).toHaveBeenCalledTimes(1)
    expect(sessionStorage.getItem(key)).toBe(pending)

    fx.read.mockResolvedValueOnce({ kind: 'USED', commandId: command.command, receipt: { result: { businessKey: 'ORDER-FX' } } })
    await vm.recoverFx()
    expect(sessionStorage.getItem(key)).toBeNull()
    expect(api.create).toHaveBeenCalledTimes(1)
  })

  it('按原键重试后回包丢失，要重新查询且保留同一记录', async () => {
    const vm = prepareFxOrder()
    fx.options.mockResolvedValue({ actions: [], choices: [] })
    api.create.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
    await vm.onSave()
    await flushPromises()
    const [, command] = api.create.mock.calls[0]!

    api.create.mockRejectedValueOnce(new Error('连接中断'))
    await retryButton()!.trigger('click')
    await flushPromises()
    expect(api.create).toHaveBeenCalledTimes(2)
    expect(retryButton()).toBeUndefined()
    expect(sessionStorage.getItem(fxStorageKey())).toContain(command.command)
    expect(fx.options).toHaveBeenCalledTimes(1)
  })

  it('订单页卸载后切换身份也会移除旧身份的提交正文', async () => {
    const vm = prepareFxOrder()
    const key = fxStorageKey()
    api.create.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
    await vm.onSave()
    expect(sessionStorage.getItem(key)).toContain('"body":')
    sessionStorage.setItem('unrelated', 'keep')
    view!.unmount()
    view = undefined

    newEpoch()
    expect(sessionStorage.getItem(key)).toBeNull()
    expect(sessionStorage.getItem('unrelated')).toBe('keep')
  })

  it('另一标签在应用关闭时换身份，订单页冷启动清除旧记录且不回填或重发', async () => {
    const first = prepareFxOrder(), oldKey = fxStorageKey()
    api.create.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
    await first.onSave()
    const oldRecord = sessionStorage.getItem(oldKey)!
    expect(JSON.parse(oldRecord).body).toContain(document.customerCd)
    view!.unmount()
    disposePinia(pinia)

    localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
    const currentKey = fxStorageKey()
    // 即使外层键属于当前身份，正文内的旧身份也必须被拒绝。
    sessionStorage.setItem(currentKey, oldRecord)
    sessionStorage.setItem('unrelated', 'keep')
    const current = render(true)
    usePermissionStore(pinia).applyCurrent(fxPermissions)
    await flushPromises()
    expect(sessionStorage.getItem(oldKey)).toBeNull()
    expect(sessionStorage.getItem(currentKey)).toBeNull()
    expect(sessionStorage.getItem('unrelated')).toBe('keep')
    expect(current.store.order.customerCd).toBe('')
    expect(current.store.order.details).toEqual([])
    expect(current.fxSelection).toBe('')
    expect(retryButton()).toBeUndefined()
    expect(api.create).toHaveBeenCalledTimes(1)
    expect(fx.options).not.toHaveBeenCalled()
  })

  it('旧版完整记录的存储键含当前身份时补记身份戳，仍可按原键原文重试', async () => {
    const first = prepareFxOrder()
    api.create.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
    await first.onSave()
    const key = fxStorageKey(), legacy = JSON.parse(sessionStorage.getItem(key)!)
    delete legacy.stamp
    sessionStorage.setItem(key, JSON.stringify(legacy))
    view!.unmount()
    disposePinia(pinia)
    render(true)
    usePermissionStore(pinia).applyCurrent(fxPermissions)
    await flushPromises()
    expect(JSON.parse(sessionStorage.getItem(key)!)).toEqual({ ...legacy, stamp: identityStamp() })
    api.create.mockResolvedValueOnce({ code: 0, data: null })
    await retryButton()!.trigger('click')
    await flushPromises()
    expect(api.create.mock.calls[1]).toEqual(api.create.mock.calls[0])
    expect(sessionStorage.getItem(key)).toBeNull()
  })

  it.each([false, true])('旧提交成功时保留重新进入后录入的草稿及选率，详情可读=%s', async readable => {
    const first = prepareFxOrder()
    fx.options.mockResolvedValue({ actions: [], choices: [] })
    let complete!: (response: unknown) => void
    api.create.mockImplementationOnce(() => new Promise(resolve => { complete = resolve }))
    const saving = first.onSave()
    await flushPromises()
    const [, original] = api.create.mock.calls[0]!
    await first.onReset()
    view!.unmount()
    const current = render(true, false, pinia)
    current.store.loadFromDto({ ...structuredClone(document), webOrderNo: undefined, customerCd: '新草稿' })
    current.store.markDirty()
    const selection = JSON.stringify([original.context, crypto.randomUUID(), original.scope])
    current.fxSelection = selection
    const draft = JSON.stringify(current.store.buildDto())
    complete({ code: 0, data: readable ? { ...document, webOrderNo: 'OLD-ORDER' } : null })
    await saving
    await flushPromises()
    expect(sessionStorage.getItem(fxStorageKey())).toBeNull()
    expect(JSON.stringify(current.store.buildDto())).toBe(draft)
    expect(current.store.isNew).toBe(true)
    expect(current.store.isDirty).toBe(true)
    expect(current.fxSelection).toBe(selection)
    expect(messages.success).toHaveBeenCalledTimes(1)
    if (readable) expect(messages.success).toHaveBeenCalledWith(expect.stringContaining('OLD-ORDER'))
  })

  it('原件查询已确认旧提交，新草稿取得新键后，迟到的不可读成功回执保留新记录原文', async () => {
    const first = prepareFxOrder()
    let complete!: (response: unknown) => void
    api.create.mockImplementationOnce(() => new Promise(resolve => { complete = resolve }))
    const saving = first.onSave()
    await flushPromises()
    const [, original] = api.create.mock.calls[0]!
    expect(sessionStorage.getItem(fxStorageKey())).toContain(original.command)
    await first.onReset()
    view!.unmount()
    fx.options.mockResolvedValue({ actions: ['read', 'source-read', 'history'],
      choices: [{ scope: fxScope, contextToken: 'current-book' }] })
    let found!: (response: unknown) => void
    fx.read.mockImplementationOnce(() => new Promise(resolve => { found = resolve }))
    const current = render(true, false, pinia)
    current.store.loadFromDto({ ...structuredClone(document), webOrderNo: undefined, customerCd: '新客户' })
    current.store.markDirty()
    const draft = JSON.stringify(current.store.buildDto())
    await flushPromises()
    expect(fx.read).toHaveBeenCalledWith('current-book', '/order-uses/' + original.command)
    found({ kind: 'USED', commandId: original.command, receipt: { result: { businessKey: '旧单' } } })
    await flushPromises()
    expect(sessionStorage.getItem(fxStorageKey())).toBeNull()
    expect(JSON.stringify(current.store.buildDto())).toBe(draft)
    expect(current.store.isNew).toBe(true)
    current.fxSelection = JSON.stringify([original.context, crypto.randomUUID(), original.scope])
    api.create.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
    await current.onSave()
    const newRecord = sessionStorage.getItem(fxStorageKey())!
    const [, next] = api.create.mock.calls[1]!
    expect(next.command).not.toBe(original.command)
    expect(next.effect).not.toBe(original.effect)
    expect(JSON.parse(newRecord).command).toBe(next.command)
    expect(JSON.parse(newRecord).body).toBe(draft)
    complete({ code: 0, data: null, webOrderNo: '旧单', readbackUnavailable: true })
    await saving
    await flushPromises()
    expect(sessionStorage.getItem(fxStorageKey())).toBe(newRecord)
    expect(JSON.stringify(current.store.buildDto())).toBe(draft)
    expect(current.store.isNew).toBe(true)
    expect(current.store.isDirty).toBe(true)
    expect(retryButton()).toBeDefined()
    expect(api.create).toHaveBeenCalledTimes(2)
    expect(messages.success).toHaveBeenLastCalledWith(expect.stringContaining('旧单'))
  })

  it.each([false, true])('同键未修改的表单在重进后接收原提交成功，详情可读=%s', async readable => {
    const first = prepareFxOrder()
    fx.options.mockResolvedValue({ actions: [], choices: [] })
    let complete!: (response: unknown) => void
    api.create.mockImplementationOnce(() => new Promise(resolve => { complete = resolve }))
    const saving = first.onSave()
    await flushPromises()
    view!.unmount()
    const current = render(true, false, pinia)
    complete({ code: 0, data: readable ? { ...document, webOrderNo: 'OLD-ORDER', rowVersion: 'V2' } : null })
    await saving
    await flushPromises()
    expect(sessionStorage.getItem(fxStorageKey())).toBeNull()
    if (readable) {
      expect(current.store.order.webOrderNo).toBe('OLD-ORDER')
      expect(current.store.order.rowVersion).toBe('V2')
      expect(current.store.isView).toBe(true)
    } else {
      expect(current.store.order.details).toEqual([])
      expect(current.store.isNew).toBe(true)
    }
    expect(messages.success).toHaveBeenCalledTimes(1)
  })

  it.each(['原键改正文', '原键改选率', '新草稿录入相同内容'])('成功回执只更新原提交，保留%s', async scenario => {
    const vm = prepareFxOrder()
    let complete!: (response: unknown) => void
    api.create.mockImplementationOnce(() => new Promise(resolve => { complete = resolve }))
    const saving = vm.onSave()
    await flushPromises()
    const [originalBody, original] = api.create.mock.calls[0]!
    if (scenario === '原键改正文') vm.store.order.customerCd = '已编辑'
    if (scenario === '原键改选率') vm.fxSelection = JSON.stringify([original.context, crypto.randomUUID(), original.scope])
    if (scenario === '新草稿录入相同内容') {
      await vm.onReset()
      vm.store.loadFromDto(structuredClone(originalBody))
      vm.fxSelection = JSON.stringify([original.context, original.selection, original.scope])
    }
    vm.store.markDirty()
    const draft = JSON.stringify(vm.store.buildDto()), selection = vm.fxSelection
    complete({ code: 0, data: { ...document, webOrderNo: '原单' } })
    await saving
    expect(sessionStorage.getItem(fxStorageKey())).toBeNull()
    expect(JSON.stringify(vm.store.buildDto())).toBe(draft)
    expect(vm.fxSelection).toBe(selection)
    expect(vm.store.isNew).toBe(true)
    expect(vm.store.isDirty).toBe(true)
    expect(messages.success).toHaveBeenCalledWith(expect.stringContaining('原单'))
  })

  it.each([
    ['FX_USE_INTENT_REQUIRED', '请选择订单汇率后再保存。'],
    ['FX_EFFECT_CONFLICT', '该订单效果已绑定汇率，请核对原订单。'],
    ['OPERATION_INPUT_CONFLICT', '原命令键已绑定不同内容，请核对原订单。'],
  ])('订单页显示 409 %s 的拒绝原因', async (code, notice) => {
    const vm = code === 'FX_USE_INTENT_REQUIRED' ? render(true) : prepareFxOrder()
    vm.store.loadFromDto(structuredClone(document))
    api.create.mockRejectedValueOnce(rejected(409, code))
    await vm.onSave()
    expect(api.create).toHaveBeenCalledTimes(1)
    expect(messages.error).toHaveBeenCalledExactlyOnceWith(notice)
    expect(sessionStorage.getItem(fxStorageKey())).toBeNull()
  })

  it.each([
    [412, 'RATE_SELECTION_STALE', '所选订单汇率已失效，请重新选择汇率。'],
    [422, 'USE_PURPOSE_DENIED', '所选汇率不适用于订单登记，请按订单用途重新选择。'],
  ])('订单页显示 %s %s 的拒绝原因', async (status, code, notice) => {
    const vm = prepareFxOrder()
    api.create.mockRejectedValueOnce(rejected(status, code))
    await vm.onSave()
    await flushPromises()
    expect(view!.get('[role="alert"]').text()).toBe(notice)
    expect(messages.error).not.toHaveBeenCalled()
    expect(sessionStorage.getItem(fxStorageKey())).toBeNull()
  })
})
afterEach(() => { view?.unmount(); view = undefined; if (pinia) disposePinia(pinia) })

describe('ordinary Order protected reads', () => {
  it('按相同账套刷新上下文并恢复原订单，刷新页面不会重发写入', async () => {
    const scope = { environmentId: 'SIM', tenantId: 'T', legalEntityKey: 'L', ledgerKey: 'B', mode: 'REAL' }
    const p = { context: crypto.randomUUID(), selection: crypto.randomUUID(), command: crypto.randomUUID(),
      effect: crypto.randomUUID(), scope: JSON.stringify(Object.values(scope)) }
    const key = 'cp6-order-fx-original:' + identityStamp()
    sessionStorage.setItem(key, JSON.stringify(p))
    fx.options.mockResolvedValue({ actions: ['read', 'source-read', 'history'],
      choices: [{ scope: { ...scope, ledgerKey: 'other' }, contextToken: 'foreign-context' }, { scope, contextToken: 'new-context' }] })
    fx.read.mockResolvedValue({ kind: 'USED', commandId: p.command, receipt: { result: { businessKey: 'ORDER-FX' } } })

    render(true)
    usePermissionStore(pinia).applyCurrent(['erp-fx-rate:read', 'erp-fx-rate:source-read', 'erp-fx-rate:history', 'erp-order:query'])
    await flushPromises()

    expect(fx.read).toHaveBeenCalledWith('new-context', '/order-uses/' + p.command)
    expect(api.create).not.toHaveBeenCalled()
    expect(sessionStorage.getItem(key)).toBeNull()
    expect(messages.success).toHaveBeenCalledWith('已查到原订单 ORDER-FX')
  })
  it('keeps same-identity draft after leaving the page but clears it on identity change while unmounted', async () => {
    const vm = render(true), store = vm.store
    store.loadFromDto(document); store.markDirty()
    view!.unmount(); view = undefined
    expect(store.order.webOrderNo).toBe('ORDER-1'); expect(store.isDirty).toBe(true)
    changeIdentity()
    expect(store.order.details).toEqual([]); expect(store.isDirty).toBe(false)
  })
  it('hides list columns and clears failed results instead of retaining earlier values', async () => {
    const vm = render()
    api.searchList.mockResolvedValueOnce({ code: 0, data: { rows: [row], total: 1 } })
    await vm.fetchList(query); await flushPromises()
    expect(view!.text()).toContain('individualUnitPrice')
    api.searchList.mockResolvedValueOnce({ code: 0, data: { rows: [{ ...row, priceReadable: false, amountReadable: false }], total: 1 } })
    await vm.fetchList(query); await flushPromises()
    expect(view!.text()).not.toContain('individualUnitPrice'); expect(view!.text()).not.toContain('amount')
    api.searchList.mockRejectedValueOnce({ response: { status: 403 } })
    expect(await vm.fetchList(query)).toEqual({ rows: [], total: 0 })
  })
  it('rejects stale identity or older search results and clears cancel selection', async () => {
    const vm = render(); let resolve!: (value: unknown) => void
    api.searchList.mockImplementationOnce(() => new Promise(r => { resolve = r }))
    const old = vm.fetchList(query)
    vm.openCancelDialog(row); changeIdentity()
    resolve({ code: 0, data: { rows: [row], total: 1 } })
    expect(await old).toEqual({ rows: [], total: 0 }); expect(vm.cancelDialogVisible).toBe(false)
    api.searchList.mockImplementationOnce(() => new Promise(r => { resolve = r }))
    const older = vm.fetchList(query)
    api.searchList.mockResolvedValueOnce({ code: 0, data: { rows: [], total: 0 } })
    await vm.fetchList(query); resolve({ code: 0, data: { rows: [row], total: 1 } })
    expect(await older).toEqual({ rows: [], total: 0 }); expect(vm.showPrices).toBe(false)
  })
  it('does not download a completed blob belonging to a previous identity or duplicate the request', async () => {
    const vm = render(); let resolve!: (value: Blob) => void
    api.exportListCsv.mockImplementationOnce(() => new Promise(r => { resolve = r }))
    const create = vi.fn(); URL.createObjectURL = create
    const request = vm.onExportCsv(); await vm.onExportCsv()
    expect(api.exportListCsv).toHaveBeenCalledTimes(1)
    changeIdentity(); resolve(new Blob(['protected']))
    await request; expect(create).not.toHaveBeenCalled()
  })
  it('clears previous detail on denied read and does not accept a late response after New', async () => {
    const vm = render(true); vm.store.loadFromDto(document); vm.searchNo = 'OTHER'
    api.getByWebOrderNo.mockRejectedValueOnce({ response: { status: 403 } })
    await vm.onLoad(); expect(vm.store.order.details).toEqual([])
    let resolve!: (value: unknown) => void
    api.getByWebOrderNo.mockImplementationOnce(() => new Promise(r => { resolve = r }))
    const request = vm.onLoad(); vm.onNewClick()
    resolve({ code: 0, data: document }); await request
    expect(vm.store.order.details).toEqual([])
  })
  it('keeps an unsaved draft when replacing it is cancelled', async () => {
    const vm = render(true); vm.store.loadFromDto(document); vm.store.markDirty(); vm.searchNo = 'OTHER'
    messages.confirm.mockRejectedValueOnce('cancel')
    await vm.onLoad()
    expect(vm.store.order.webOrderNo).toBe('ORDER-1'); expect(api.getByWebOrderNo).not.toHaveBeenCalled()
  })
  it('clears detail and ignores pending read after cross-tab identity change', async () => {
    const vm = render(true); let resolve!: (value: unknown) => void
    vm.store.loadFromDto(document); vm.searchNo = 'ORDER-1'
    api.getByWebOrderNo.mockImplementationOnce(() => new Promise(r => { resolve = r }))
    const request = vm.onLoad(); changeIdentity(); resolve({ code: 0, data: document }); await request
    expect(vm.store.order.details).toEqual([]); expect(vm.searchNo).toBe('')
  })
  it('treats a committed write with unavailable readback as saved and clears the old document', async () => {
    const vm = render(true); vm.store.loadFromDto(document)
    api.create.mockResolvedValueOnce({ code: 0, data: null, webOrderNo: 'SAVED', readbackUnavailable: true })
    await vm.onSave()
    expect(api.create).toHaveBeenCalledTimes(1); expect(vm.store.order.details).toEqual([])
    expect(messages.success).toHaveBeenCalled()
  })
  it('takes the save lock before credit awaits', async () => {
    const vm=render(true); vm.store.loadFromDto(document)
    let resolve!: (value: unknown) => void
    api.creditCheck.mockImplementationOnce(()=>new Promise(r=>{resolve=r}))
    api.create.mockResolvedValue({code:0,data:null,webOrderNo:'SAVED',readbackUnavailable:true})
    const first=vm.onSave(); const duplicate=vm.onSave()
    resolve({code:0,data:{isOver:false}}); await Promise.all([first,duplicate])
    expect(api.creditCheck).toHaveBeenCalledTimes(1); expect(api.create).toHaveBeenCalledTimes(1)
    expect(api.create.mock.calls[0]![0].details[0].amount).toBe(34)
  })
  it('does not send a pending delete confirmation after identity changes', async () => {
    const vm=render(true); vm.store.loadFromDto(document)
    let resolve!: (value: unknown) => void
    messages.confirm.mockImplementationOnce(()=>new Promise(r=>{resolve=r}))
    const old=vm.onDelete(); await vm.onDelete(); changeIdentity()
    resolve('confirm'); await old
    expect(api.remove).not.toHaveBeenCalled(); expect(messages.confirm).toHaveBeenCalledTimes(1)
  })
  it('does not reset a new draft when an older delete completes', async () => {
    const vm=render(true); vm.store.loadFromDto(document)
    let resolve!: (value: unknown) => void
    api.remove.mockImplementationOnce(()=>new Promise(r=>{resolve=r}))
    const old=vm.onDelete(); await flushPromises()
    vm.onNewClick(); vm.store.order.customerCd='NEW-DRAFT'
    resolve({code:0}); await old
    expect(vm.store.order.customerCd).toBe('NEW-DRAFT'); expect(messages.success).not.toHaveBeenCalled()
  })

  it('keeps edits made during credit checks and cancels the stale save', async () => {
    const vm=render(true); vm.store.loadFromDto(document)
    let resolve!: (value: unknown) => void
    api.creditCheck.mockImplementationOnce(()=>new Promise(r=>{resolve=r}))
    const old=vm.onSave(); vm.store.order.customerCd='CHANGED'
    resolve({code:0,data:{isOver:false}}); await old
    expect(api.create).not.toHaveBeenCalled(); expect(vm.store.order.customerCd).toBe('CHANGED')
  })
  it('preserves edits made after submission while binding the committed order identity', async () => {
    const vm=render(true); vm.store.loadFromDto(document)
    let resolve!: (value: unknown) => void
    api.create.mockImplementationOnce(()=>new Promise(r=>{resolve=r}))
    const old=vm.onSave(); await flushPromises(); vm.store.order.customerCd='UNSAVED'
    resolve({code:0,data:{...document,webOrderNo:'COMMITTED',rowVersion:'VERSION'}}); await old
    expect(vm.store.order.customerCd).toBe('UNSAVED');expect(vm.store.order.webOrderNo).toBe('COMMITTED')
    expect(vm.store.order.rowVersion).toBe('VERSION');expect(vm.store.isEdit).toBe(true);expect(vm.store.isDirty).toBe(true)
    expect(messages.warning).toHaveBeenCalled();expect(api.create).toHaveBeenCalledTimes(1)
  })

  it('shows edit for an edit-only actor after the create button was removed', async () => {
    const vm=render(true,true)
    expect(view!.text()).not.toContain('sales.btn.save')
    vm.store.loadFromDto(document);vm.store.setOperationType(OrderOperationType.Edit);await flushPromises()
    expect(view!.text()).toContain('sales.btn.save')
  })

})
