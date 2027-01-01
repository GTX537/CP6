import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EVENT, AUTH_EPOCH, identityStamp } from '@/auth/identity'
import sample from '../quote/quoteOrderSample.json'
import type { QuoteOrder } from '../quote/quoteOrderChecks'
import type { QuoteReceipt } from '../quote/formalQuoteContract'
import { matchesSalesDraftReceipt, useSalesOrderDraftStore } from '@/stores/salesOrderDraft'
import type { SalesDraftBody, SalesDraftCommand, SalesDraftReceipt, SalesDraftView } from '@/api/erp/salesOrderDraft'
import SalesOrderDraftPanel from './SalesOrderDraftPanel.vue'

const api = vi.hoisted(() => ({ read: vi.fn(), preview: vi.fn(), send: vi.fn(), original: vi.fn() }))
vi.mock('@/api/erp/salesOrderDraft', () => ({ salesOrderDraft: api }))
const units = vi.hoisted(() => vi.fn())
vi.mock('@/api/erp/uomProfiles', () => ({ uomApi: { list: units } }))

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
    global: { plugins: [pinia, createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })],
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
  expect(api.original).toHaveBeenCalledWith(expect.objectContaining({ commandKey: sent.commandKey, operation: sent.operation }))
  expect(JSON.stringify(localStorage)).not.toContain('supplementalSourceEvidence')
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

const refusal = (status: number, message: string) =>
  ({ response: { status, headers: { 'cache-control': 'no-store' }, data: { message } } })
const rollback = () => refusal(503, 'TECHNICAL_RETRY')
async function press(page: ReturnType<typeof panel>, label: string) {
  const button = page.findAll('button').find(b => b.text() === label)
  expect(button, label).toBeDefined()
  await button!.trigger('click')
  await flushPromises()
}
function finish(c: SalesDraftCommand) {
  return { ...receipt, locator: { operation: c.operation, commandKey: c.commandKey },
    targetId: c.targetId, targetVersion: c.targetVersion, canOpen: c.operation !== 'ORD_DRAFT_CANCEL' }
}
function opened() {
  const store = useSalesOrderDraftStore()
  store.replace(view)
  return { page: panel(), store }
}
function fromQuote(canEdit: boolean) {
  const embedded = mount(SalesOrderDraftPanel, {
    props: { canCreate: false, canEdit, canDiscard: false, quoteOrder: sample.created.order as unknown as QuoteOrder,
      quoteHead: sample.head as unknown as QuoteReceipt },
    global: { plugins: [pinia, createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })],
      stubs: { 'el-card': { template: '<div><slot /></div>' } } },
  })
  mounts.push(embedded)
  return embedded
}

async function schedule(scale: number, packMultiple: string | null = null, quoteScale = 0) {
  const quoted = structuredClone(sample.draft)
  const row = quoted.quoteLines[0]!
  row.unit.quantityScale = quoteScale
  if (packMultiple) {
    row.allocation.requestedQuantity = quoted.draft.lines[0]!.quantity.value = '2'
    row.allocation.ranges[0]!.to = '2'
    row.allocation.net = row.allocation.gross = row.allocation.ranges[0]!.net = '20000'
  }
  api.read.mockResolvedValue(quoted)
  const store = useSalesOrderDraftStore()
  const page = panel()
  await page.get('form input').setValue(quoted.orderId)
  await page.get('form').trigger('submit')
  await flushPromises()
  const profile = { code: row.unit.unitKey, name: '当前销售单位', dimensionKey: row.unit.dimension,
    mode: 'BASE', enabled: true, numerator: '1', denominator: '1', quantityScale: scale, packMultiple }
  const candidate = { tenantId: sample.head.recoveryScope.tenantId, isCurrent: true, profile,
    reference: { owner: 'Main.Erp.UomProfile.v1', id: receiptId, version: '3', digest: 'a'.repeat(64) } }
  units.mockResolvedValue({ data: [candidate,
    ...[{ quantityScale: 1025 }, { quantityScale: -1 }, { dimensionKey: 'OTHER' }, { mode: 'RATIO' },
      { code: 'WRONG' }, { numerator: '2' }, { enabled: false }].map(change => ({
      ...candidate, reference: { ...candidate.reference, id: crypto.randomUUID() }, profile: { ...profile, ...change } }))] })
  await press(page, '查询对应销售单位')
  expect(page.findAll('[data-schedule-unit] option')).toHaveLength(2)
  await page.get('[data-schedule-unit]').setValue(receiptId)
  await page.get('[data-calendar-id]').setValue(crypto.randomUUID())
  await page.get('[data-calendar-version]').setValue('1')
  await page.get('[data-calendar-digest]').setValue('a'.repeat(64))
  const add = async (amount: string) => {
    await page.get('[data-schedule-day]').setValue('2027-07-01')
    await page.get('[data-schedule-qty]').setValue(amount)
    await press(page, '加入交期')
  }
  return { page, store, add }
}

it.each([0, 18, 19, 1024])('销售精度 %s 允许整数，按报价精度拒非零小数，去尾零后精确发送', async scale => {
  const { page, store, add } = await schedule(scale)
  await add('1.1')
  expect(page.text()).toContain('不能四舍五入')
  expect(store.draft?.schedules).toHaveLength(0)
  await add('1')
  expect(store.draft?.schedules[0]?.quantity.value).toBe('1')
  await press(page, '移除交期')
  await add('1.0')
  api.send.mockImplementationOnce(async c => finish(c))
  await press(page, '保存编辑稿')
  expect(JSON.parse(api.send.mock.calls[0]![0].body).schedules[0].quantity).toMatchObject({
    value: '1', uom: { evidenceId: receiptId, evidenceVersion: '3', contentDigest: 'a'.repeat(64) } })
  expect(store.records).toHaveLength(0)
})

it('报价六位与销售 1024 位保持十进制原值，不转浮点', async () => {
  const { store, add } = await schedule(1024, null, 6)
  await add('0.123456')
  expect(store.draft?.schedules[0]?.quantity.value).toBe('0.123456')
})

it('原行 2、包装 2、交期 1 被明确拒绝后改 2 换号保存，写前失读撤金额', async () => {
  const { page, store, add } = await schedule(0, '2')
  await add('1')
  api.send.mockRejectedValueOnce(refusal(422, 'UOM_PACK_MULTIPLE_VIOLATION'))
  await press(page, '保存编辑稿')
  expect(page.text()).toContain('包装倍数')
  expect(store.records).toHaveLength(0)
  await press(page, '移除交期')
  await add('2')
  api.send.mockImplementationOnce(async c => finish(c))
  await press(page, '保存编辑稿')
  const [first, second] = api.send.mock.calls
  expect(first![0].commandKey).not.toBe(second![0].commandKey)
  expect(JSON.parse(second![0].body).schedules[0].quantity.value).toBe('2')
  expect(page.text()).toContain('20000')
  api.read.mockRejectedValueOnce(refusal(404, 'ORDER_DRAFT_NOT_FOUND'))
  await press(page, '保存编辑稿')
  expect(page.text()).not.toContain('20000')
  expect(page.find('[data-quote-schedules]').exists()).toBe(false)
  expect(api.send).toHaveBeenCalledTimes(2)
})

it.each(['原号', '改稿', '断线', '忙碌', '未明', '错号'])('销售再次发送须逐次核对回滚证明：%s', async outcome => {
  const { page, store } = opened()
  const wrong = rollback()
  Object.assign(wrong.response.data, { commandKey: crypto.randomUUID() })
  api.send.mockRejectedValueOnce(rollback()).mockRejectedValueOnce(
    outcome === '断线' ? Error() : outcome === '忙碌' ? refusal(409, 'LOCK_BUSY') :
    outcome === '未明' ? refusal(503, 'ORDER_DRAFT_OUTCOME_UNKNOWN') : outcome === '错号' ? wrong : rollback())
  await press(page, '保存编辑稿')
  await press(page, '按原键重试')
  const first = api.send.mock.calls[0]![0]
  expect(api.send.mock.calls[1]![0]).toMatchObject({ body: first.body, commandKey: first.commandKey, etag: first.etag })
  if (outcome === '原号' || outcome === '改稿') {
    api.send.mockImplementationOnce(async c => finish(c))
    if (outcome === '原号') {
      await press(page, '按原键重试')
      expect(api.send.mock.calls[2]![0]).toMatchObject({ body: first.body, commandKey: first.commandKey, etag: first.etag })
    } else {
      await press(page, '继续修改')
      await page.get('textarea').setValue('改后保存')
      await press(page, '保存编辑稿')
      expect(api.send.mock.calls[2]![0].commandKey).not.toBe(first.commandKey)
      expect(JSON.parse(api.send.mock.calls[2]![0].body).notes).toBe('改后保存')
    }
    expect(store.records).toHaveLength(0)
  } else {
    api.original.mockRejectedValueOnce(refusal(404, 'ORDER_DRAFT_NOT_FOUND'))
      .mockRejectedValueOnce(refusal(422, 'UOM_PACK_MULTIPLE_VIOLATION'))
    await press(page, '查询原结果')
    await press(page, '查询原结果')
    expect(store.records[0]?.commandKey).toBe(first.commandKey)
    expect(page.text()).not.toContain('继续修改')
    expect(api.send).toHaveBeenCalledTimes(2)
  }
})

it('独立销售入口无稳定主体，重登后凭本人原号只查，异体、撤权和迟到均不落屏', async () => {
  const { page, store } = opened()
  api.send.mockRejectedValueOnce(Error())
  await page.get('textarea').setValue('不应落盘的销售备注')
  await press(page, '保存编辑稿')
  const sent = api.send.mock.calls[0]![0]
  expect(JSON.stringify(localStorage)).not.toContain('不应落盘的销售备注')
  localStorage.setItem(AUTH_EPOCH, '新周期')
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(page.text()).not.toContain(sent.commandKey)
  const submit = () => page.get('[data-original-query]').trigger('submit').then(() => flushPromises())
  await page.get('[data-original-action]').setValue(sent.operation)
  await page.get('[data-original-key]').setValue(sent.commandKey)
  api.original.mockRejectedValueOnce(refusal(404, 'ORDER_DRAFT_NOT_FOUND'))
    .mockResolvedValueOnce(finish(command)).mockResolvedValueOnce(finish(sent))
  await submit()
  expect(page.text()).not.toContain(order)
  await submit()
  expect(page.text()).not.toContain(order)
  await submit()
  expect(page.text()).toContain(order)
  expect(api.original).toHaveBeenCalledWith({ operation: sent.operation, commandKey: sent.commandKey })
  expect(store.view).toBeUndefined()
  let late!: (v: unknown) => void
  api.original.mockImplementationOnce(() => new Promise(resolve => { late = resolve }))
  await submit()
  localStorage.setItem(AUTH_EPOCH, '又一周期')
  window.dispatchEvent(new Event(AUTH_EVENT))
  late(finish(sent))
  await flushPromises()
  expect(page.text()).not.toContain(order)
  expect(api.send).toHaveBeenCalledTimes(1)
})

it.each(['页签', '本机'])('旧%s确证回滚迁入只准改办，不自动发送或误判成未决', async origin => {
  const stamp = identityStamp()
  const prior = { ...command, stamp, retryConfirmed: true }
  if (origin === '页签') sessionStorage.setItem('cp6-sales-order-draft-operation-v1', JSON.stringify(prior))
  else localStorage.setItem('cp6.sales.original.v2/' + encodeURIComponent(stamp) + '/' + order + '/' + command.operation,
    JSON.stringify({ ...prior, status: 'UNKNOWN', sent: true }))
  const { page, store } = opened()
  await flushPromises()
  expect(page.text()).not.toContain('按原键重试')
  expect(api.original).not.toHaveBeenCalled()
  await press(page, '继续修改')
  expect(store.pending).toBeUndefined()
  expect(api.send).not.toHaveBeenCalled()
})

it.each(['页签', '本机'])('旧%s未明迁入后跨入口仍只查，换周期不继承也不迁入正文', async origin => {
  const stamp = identityStamp()
  const prior = { ...command, targetId: sample.draft.orderId, etag: sample.draft.etag, stamp, quoted: true,
    body: JSON.stringify({ notes: '旧稿不进入新存档' }), sent: true, status: 'UNKNOWN', retryConfirmed: false }
  const storage = origin === '页签' ? sessionStorage : localStorage
  const slot = origin === '页签' ? 'cp6-sales-order-draft-operation-v1'
    : 'cp6.sales.original.v2/' + encodeURIComponent(stamp) + '/' + prior.targetId + '/' + prior.operation
  storage.setItem(slot, JSON.stringify(prior))
  api.read.mockResolvedValue(sample.draft)
  api.original.mockRejectedValue(refusal(404, 'ORDER_DRAFT_NOT_FOUND'))
  const quote = fromQuote(true)
  await flushPromises()
  expect(storage.getItem(slot)).toBeNull()
  expect(quote.text()).toContain(commandKey)
  expect(JSON.stringify(localStorage)).not.toContain('旧稿不进入新存档')
  pinia = createPinia()
  const sales = panel()
  await flushPromises()
  await sales.get('form input').setValue(prior.targetId)
  await sales.get('form').trigger('submit')
  await flushPromises()
  expect(sales.text()).toContain(commandKey)
  expect(sales.get('textarea').element.matches(':disabled')).toBe(true)
  expect(api.original).toHaveBeenCalledTimes(2)
  expect(api.original.mock.calls.every(([c]) => c.commandKey === commandKey)).toBe(true)
  localStorage.setItem(AUTH_EPOCH, '另一周期')
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(sales.text()).not.toContain(commandKey)
  expect(quote.text()).not.toContain(commandKey)
  expect(api.send).not.toHaveBeenCalled()
})

it.each([403, 404])('写前整单重读 %s 撤下旧内容，恢复后重新核单', async status => {
  const { page, store } = opened()
  await page.get('textarea').setValue('旧内容')
  api.read.mockRejectedValueOnce(refusal(status, 'ORDER_DRAFT_NOT_FOUND'))
  await press(page, '保存编辑稿')
  expect(page.text()).not.toContain(view.orderNumber)
  expect(page.find('textarea').exists()).toBe(false)
  expect(store.draft).toBeUndefined()
  expect(api.send).not.toHaveBeenCalled()
  await page.get('form input').setValue(order)
  await page.get('form').trigger('submit')
  await flushPromises()
  expect(store.view).toEqual(view)
  expect(store.draft?.notes).toBeNull()
})

it('撤写留读时不得再发已回滚的原件，恢复后不沿用发送资格', async () => {
  const { page } = opened()
  api.send.mockRejectedValueOnce(rollback())
  await press(page, '保存编辑稿')
  await page.setProps({ canEdit: false })
  expect(page.text()).not.toContain('按原键重试')
  expect(page.text()).toContain(view.orderNumber)
  await page.setProps({ canEdit: true })
  await flushPromises()
  expect(api.read).toHaveBeenCalledTimes(2)
  expect(page.text()).not.toContain('按原键重试')
  expect(api.send).toHaveBeenCalledTimes(1)
})

it('独立页旧记录进入报价销售面板仍保号，撤写可查，重新登录不会看到其他经办人的记录', async () => {
  const { page, store } = opened()
  api.read.mockResolvedValue(sample.draft)
  await page.get('form input').setValue(sample.draft.orderId)
  await page.get('form').trigger('submit')
  await flushPromises()
  api.send.mockRejectedValueOnce(Error())
  await press(page, '保存编辑稿')
  const sent = api.send.mock.calls[0]![0]
  page.unmount()
  api.original.mockRejectedValueOnce(refusal(404, 'ORDER_DRAFT_NOT_FOUND'))
  const embedded = fromQuote(false)
  await flushPromises()
  expect(api.original).toHaveBeenCalledWith(expect.objectContaining({ commandKey: sent.commandKey }))
  expect(embedded.text()).toContain(sent.commandKey)
  expect(api.send).toHaveBeenCalledTimes(1)
  localStorage.setItem(AUTH_EPOCH, '乙的新周期')
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(store.records).toHaveLength(0)
  expect(embedded.text()).not.toContain(sent.commandKey)
})

it('报价页在途保存与另一窗口独立销售页共用原号，同名新周期不继承', async () => {
  api.read.mockResolvedValue(sample.draft)
  const original = fromQuote(true)
  await flushPromises()
  api.send.mockImplementationOnce(() => new Promise(() => {}))
  await original.findAll('button').find(b => b.text() === '保存编辑稿')!.trigger('click')
  await flushPromises()
  const sent = api.send.mock.calls[0]![0]
  pinia = createPinia()
  setActivePinia(pinia)
  api.original.mockRejectedValueOnce(refusal(404, 'ORDER_DRAFT_NOT_FOUND'))
  const next = panel()
  await flushPromises()
  expect(next.text()).toContain(sent.commandKey)
  await next.get('form input').setValue(sample.draft.orderId)
  await next.get('form').trigger('submit')
  await flushPromises()
  expect(next.get('textarea').element.matches(':disabled')).toBe(true)
  localStorage.setItem(AUTH_EPOCH, '另一次登录')
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(next.text()).not.toContain(sent.commandKey)
  expect(api.original).toHaveBeenCalledTimes(1)
  expect(api.send).toHaveBeenCalledTimes(1)
})

it('同一销售页收起期间另一窗口已查清，沿用原 Pinia 展开不再显示或查询旧号', async () => {
  const first = pinia
  const { page, store } = opened()
  api.send.mockRejectedValueOnce(Error('断线'))
  await press(page, '保存编辑稿')
  const sent = api.send.mock.calls[0]![0]
  page.unmount()
  pinia = createPinia()
  api.original.mockResolvedValueOnce(finish(sent))
  const other = panel()
  await flushPromises()
  expect(other.text()).not.toContain(sent.commandKey)
  expect(JSON.stringify(localStorage)).not.toContain(sent.commandKey)
  pinia = first
  const reopened = panel()
  await flushPromises()
  expect(reopened.text()).not.toContain(sent.commandKey)
  expect(store.records).toHaveLength(0)
  expect(api.original).toHaveBeenCalledTimes(1)
  expect(api.send).toHaveBeenCalledTimes(1)
})

it.each(['通知先到', '旧查询先返回'])('另一窗口核清 A，%s，编辑 B 不等待过时的查询也不采用旧答复', async timing => {
  const { page, store } = opened()
  api.send.mockRejectedValueOnce(Error('断线'))
  await press(page, '保存编辑稿')
  const sent = api.send.mock.calls[0]![0]
  const slot = Object.keys(localStorage).find(k => localStorage.getItem(k)?.includes(sent.commandKey))!
  api.read.mockResolvedValueOnce(sample.draft)
  await page.get('form input').setValue(sample.draft.orderId)
  await page.get('form').trigger('submit')
  await flushPromises()
  await page.get('textarea').setValue('保留 B 的编辑稿')
  const generation = store.generation
  let late!: () => void
  api.original.mockImplementationOnce(() => new Promise((_, reject) => {
    late = () => reject(refusal(404, 'ORDER_DRAFT_NOT_FOUND'))
  })).mockResolvedValueOnce(finish(sent))
  await press(page, '查询原结果')
  pinia = createPinia()
  panel()
  await flushPromises()
  expect(localStorage.getItem(slot)).toBeNull()
  if (timing === '通知先到') window.dispatchEvent(new StorageEvent('storage', { key: slot }))
  else late()
  await flushPromises()
  expect(page.text()).not.toContain(sent.commandKey)
  expect(page.get('textarea').element.matches(':disabled')).toBe(false)
  if (timing === '通知先到') late()
  await flushPromises()
  expect(page.text()).not.toContain('当前无法读取此单')
  expect(store.generation).toBe(generation)
  expect(store.draft?.notes).toBe('保留 B 的编辑稿')
  api.read.mockResolvedValue(sample.draft)
  api.send.mockImplementationOnce(async c => finish(c))
  await press(page, '保存编辑稿')
  expect(api.send).toHaveBeenCalledTimes(2)
  expect(api.send.mock.calls[1]![0].targetId).toBe(sample.draft.orderId)
})

it.each(['保存', '作废', '迟到成功', '迟到失败', '跨页签'])('编辑 B 查询 A 不改正文、交期、标签和编辑状态：%s', async mode => {
  const { page, store } = opened()
  api.send.mockRejectedValueOnce(Error())
  if (mode === '作废') {
    await page.get('[data-discard-reason]').setValue('整单误建')
    await page.get('[data-discard-reason]').element.closest('form')!.dispatchEvent(new Event('submit', { cancelable: true }))
    await flushPromises()
  } else await press(page, '保存编辑稿')
  const a = api.send.mock.calls[0]![0]
  const address = Object.keys(localStorage).find(k => localStorage.getItem(k)?.includes(a.commandKey))!
  api.read.mockResolvedValueOnce(sample.draft)
  await page.get('form input').setValue(sample.draft.orderId)
  await page.get('form').trigger('submit')
  await flushPromises()
  await page.get('textarea').setValue('B 的编辑稿')
  await page.get('[data-schedule-qty]').setValue('0.75')
  await page.get('[data-schedule-day]').setValue('2027-04-02')
  const snapshot = () => [store.view, store.draft, store.view?.etag, store.generation, store.pending, store.retryKey]
  const before = snapshot()
  if (mode === '跨页签') {
    localStorage.removeItem(address)
    window.dispatchEvent(new StorageEvent('storage', { key: address }))
    await flushPromises()
  } else if (mode.startsWith('迟到')) {
    let done!: () => void
    api.original.mockImplementationOnce(() => new Promise((resolve, reject) => {
      done = () => mode === '迟到成功' ? resolve(finish(a)) : reject(refusal(404, 'ORDER_DRAFT_NOT_FOUND'))
    }))
    await press(page, '查询原结果')
    api.read.mockResolvedValueOnce({ ...view, orderId: receiptId, etag: initialEtag.replace(order, receiptId) })
    await page.get('form input').setValue(receiptId)
    await page.get('form').trigger('submit')
    await flushPromises()
    await page.get('textarea').setValue('C 的编辑稿')
    done()
    await flushPromises()
    expect(store.draft?.notes).toBe('C 的编辑稿')
    expect(store.view?.orderId).toBe(receiptId)
    expect(store.records).toHaveLength(1)
    return
  } else {
    api.original.mockResolvedValueOnce(finish(a))
    await press(page, '查询原结果')
  }
  expect(store.records).toHaveLength(0)
  expect(snapshot()).toEqual(before)
  expect((page.get('[data-schedule-qty]').element as HTMLInputElement).value).toBe('0.75')
  expect((page.get('[data-schedule-day]').element as HTMLInputElement).value).toBe('2027-04-02')
  expect(api.send).toHaveBeenCalledTimes(1)
})
