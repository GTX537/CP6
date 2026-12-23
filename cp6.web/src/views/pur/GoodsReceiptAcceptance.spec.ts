import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT, identityStamp } from '@/auth/identity'
import { acceptanceApi, matchesAcceptance, validView, type AcceptanceIntent, type AcceptanceResult,
  type AcceptanceView } from '@/api/pur/goodsReceiptAcceptance'
import type { GrProviderView } from '@/api/pur/goodsReceiptProvider'
import GoodsReceiptAcceptance from './GoodsReceiptAcceptance.vue'
import wire from './goodsReceiptAcceptanceWire.json'

vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (s: string) => s }) }))
const id = '29bff6ec-6989-40ed-b922-264402bf102e'
const partId = '28935a5f-e047-4ad6-9a93-d411cfb12921'
const target = 'ee10c8df-c2df-401d-858d-0b53925411b8'
const heads = 'a'.repeat(64)
const tag = '"GRA1:' + id + ':1:' + 'b'.repeat(64) + '"'
const receipt = { id, scopeVersion: '1', scopeTag: '"GR1:' + id + ':1:' + 'c'.repeat(64) + '"', physical: 'RECEIVED',
  amounts: [{ partId, coordinateUnit: { id: 'EA' }, effectiveQuantity: '100.00000000', originalPhysicalQuantity: '100.00000000' }],
} as GrProviderView
const ready: AcceptanceView = {
  receiptId: id, requiredScope: '1', projectedScope: null, scopeTag: receipt.scopeTag, tag, heads,
  applicationId: null, targetApplicationId: target, professional: 'DECIDED', commercial: 'READY', stock: 'PENDING',
  po: 'PENDING', accepted: null, poAccepted: null, available: null,
  lines: [{ partId, effective: '100.00000000', unit: 'EA', taskId: crypto.randomUUID(), decisionId: crypto.randomUUID(),
    professional: 'DECIDED', stock: 'PENDING', accepted: null, rejected: null, hold: null, pending: null }],
}
const storage = 'cp6_gr_acceptance_v1'
const open = () => mount(GoodsReceiptAcceptance, { props: { receipt }, global: { directives: { permission: {} } } })
const pending = (): AcceptanceIntent => ({ receiptId: id, requestKey: 'b5ad5550-7803-4b88-a43f-9a621c952d99',
  stamp: identityStamp(), tag, body: { heads }, applicationId: target, state: 'UNKNOWN' })
function response(intent: AcceptanceIntent): AcceptanceResult {
  return { requestKey: intent.requestKey, receiptId: intent.receiptId, tag: intent.tag, heads: intent.body.heads,
    applicationId: intent.applicationId, state: 'COMMITTED' }
}
afterEach(() => { vi.restoreAllMocks(); sessionStorage.clear(); localStorage.clear() })

// 来自隔离 HTTP 用例的真实序列化样本，只保留本组件使用的收货原件字段。
it.each(['ready', 'applied'] as const)('核对服务端真实视图及逐叶错值 %s', phase => {
  const source = wire.receipt as unknown as GrProviderView
  expect(validView(wire[phase], source)).toBe(true)
  for (const field of Object.keys(wire[phase])) {
    if (field === 'lines') continue
    expect(validView({ ...wire[phase], [field]: '错误返回' }, source), field).toBe(false)
  }
  for (const field of Object.keys(wire[phase].lines[0]!)) {
    const line = { ...wire[phase].lines[0], [field]: '错误返回' }
    expect(validView({ ...wire[phase], lines: [line] }, source), field).toBe(false)
  }
})

it.each(Object.keys(wire.result))('服务端原回执字段有误时不清档 %s', field => {
  const saved: AcceptanceIntent = { stamp: identityStamp(), receiptId: wire.receipt.id, requestKey: wire.result.requestKey,
    body: { heads: wire.ready.heads }, tag: wire.ready.tag, applicationId: wire.ready.targetApplicationId, state: 'UNKNOWN' }
  expect(matchesAcceptance(wire.result, saved)).toBe(true)
  expect(matchesAcceptance({ ...wire.result, [field]: crypto.randomUUID() }, saved)).toBe(false)
})

it('逐字段匹配直接回执和查回结果，拒绝单侧缺失、双侧缺失、错误类型与旧对象', () => {
  const intent = pending()
  const result = response(intent)
  expect(matchesAcceptance({ ...result, receiptId: id.toUpperCase() }, intent)).toBe(true)
  for (const field of Object.keys(result)) {
    for (const bad of [null, undefined, '', NaN, crypto.randomUUID()]) {
      expect(matchesAcceptance({ ...result, [field]: bad }, intent)).toBe(false)
    }
    const left = { ...result }, right = structuredClone(intent)
    Reflect.deleteProperty(left, field)
    Reflect.deleteProperty(field === 'heads' ? right.body : right, field)
    expect(matchesAcceptance(left, intent)).toBe(false)
    expect(matchesAcceptance(result, right)).toBe(false)
    expect(matchesAcceptance(left, right)).toBe(false)
  }
})

it('读取前逐叶核对原范围和四轴状态，不能带入别单或缺失的数量', () => {
  expect(validView(ready, receipt)).toBe(true)
  for (const field of ['receiptId','requiredScope','scopeTag','tag','heads','targetApplicationId','professional','commercial','stock','po','lines'])
    expect(validView({ ...ready, [field]: '' }, receipt)).toBe(false)
  for (const field of ['partId','effective','unit','taskId','decisionId','professional','stock'])
    expect(validView({ ...ready, lines: [{ ...ready.lines[0], [field]: '' }] }, receipt)).toBe(false)
  expect(validView({ ...ready, lines: [...ready.lines, ...ready.lines] }, receipt)).toBe(false)
  expect(validView({ ...ready, accepted: '90.00000000' }, receipt)).toBe(false)
  expect(validView({ ...ready, tag: tag.replace(id, partId) }, receipt)).toBe(false)
})

it('提交前已保存原键与正文，未回包即卸载再打开只能查原键，错回执不清档', async () => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(ready)
  const send = vi.spyOn(acceptanceApi, 'apply').mockImplementation(() => new Promise(() => {}))
  const first = open()
  await flushPromises()
  await first.get('[data-test="apply"]').trigger('click')
  const saved = JSON.parse(sessionStorage.getItem(storage)!) as AcceptanceIntent
  expect(saved).toEqual(send.mock.calls[0]![0])
  expect(saved.state).toBe('UNKNOWN')
  first.unmount()
  const recover = vi.spyOn(acceptanceApi, 'query').mockResolvedValueOnce({ ...response(saved), applicationId: partId })
    .mockResolvedValueOnce(response(saved))
  const again = open()
  await flushPromises()
  expect(recover).toHaveBeenCalledWith(saved)
  expect(again.find('[data-test="apply"]').exists()).toBe(false)
  expect(again.find('[data-test="retry"]').exists()).toBe(false)
  expect(sessionStorage.getItem(storage)).toBeTruthy()
  await again.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  expect(sessionStorage.getItem(storage)).toBeNull()
  expect(send).toHaveBeenCalledTimes(1)
  again.unmount()
})

it('明确回滚后同键重试，回包再次丢失禁止重发，换身份清除记录', async () => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(ready)
  const send = vi.spyOn(acceptanceApi, 'apply')
    .mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    .mockRejectedValueOnce(new Error('隔离回包丢失'))
  const panel = open()
  await flushPromises()
  await panel.get('[data-test="apply"]').trigger('click')
  await flushPromises()
  await panel.get('[data-test="retry"]').trigger('click')
  await flushPromises()
  expect(send.mock.calls[1]![0]).toEqual(send.mock.calls[0]![0])
  expect(panel.find('[data-test="retry"]').exists()).toBe(false)
  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(sessionStorage.getItem(storage)).toBeNull()
  panel.unmount()
})

it('切换对象后丢弃迟到响应，作废后不显示旧验收或零可用', async () => {
  let resolve!: (view: AcceptanceView) => void
  vi.spyOn(acceptanceApi, 'read').mockImplementationOnce(() => new Promise(r => { resolve = r }))
    .mockResolvedValueOnce({ ...ready, professional: 'REASSESS', commercial: 'REASSESS', po: 'REASSESS',
      targetApplicationId: null, lines: [{ ...ready.lines[0]!, professional: 'REASSESS' }] })
  const panel = open()
  await flushPromises()
  await panel.setProps({ receipt: undefined })
  resolve(ready)
  await flushPromises()
  expect(panel.find('[data-test="apply"]').exists()).toBe(false)
  await panel.setProps({ receipt })
  await flushPromises()
  expect(panel.text()).toContain('待重新评定')
  expect(panel.text()).toContain('未知')
  expect(panel.text()).not.toContain('90.00000000')
  panel.unmount()
})

it('已回滚的验收可明确放弃，重新确认创建新键，版本拒绝不引导查询未写入的决定', async () => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(ready)
  const send = vi.spyOn(acceptanceApi, 'apply')
    .mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    .mockRejectedValueOnce({ response: { status: 412, data: { message: 'GR_ACCEPTANCE_STALE' } } })
  const panel = open()
  await flushPromises()
  await panel.get('[data-test="apply"]').trigger('click')
  await flushPromises()
  await panel.get('[data-test="reset"]').trigger('click')
  await flushPromises()
  await panel.get('[data-test="apply"]').trigger('click')
  await flushPromises()
  expect(send.mock.calls[1]![0].requestKey).not.toBe(send.mock.calls[0]![0].requestKey)
  expect(panel.text()).toContain('验收版本已变化')
  expect(panel.find('[data-test="recover"]').exists()).toBe(false)
  expect(sessionStorage.getItem(storage)).toBeNull()
  panel.unmount()
})

it('换单后不能在新对象重发旧正文，旧回包不能清除未知记录', async () => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(ready)
  let resolve!: (result: AcceptanceResult) => void
  const send = vi.spyOn(acceptanceApi, 'apply').mockImplementation(() => new Promise(r => { resolve = r }))
  const panel = open()
  await flushPromises()
  await panel.get('[data-test="apply"]').trigger('click')
  const original = send.mock.calls[0]![0]
  await panel.setProps({ receipt: { ...receipt, id: partId } })
  resolve(response(original))
  await flushPromises()
  expect(panel.find('[data-test="recover"]').exists()).toBe(false)
  expect(panel.find('[data-test="apply"]').exists()).toBe(false)
  expect(JSON.parse(sessionStorage.getItem(storage)!)).toEqual(original)
  expect(panel.text()).not.toContain('已取得验收原结果')
  panel.unmount()
})
