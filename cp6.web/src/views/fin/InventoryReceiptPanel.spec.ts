// @vitest-environment jsdom
import { mount, flushPromises } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, expect, it, vi } from 'vitest'
import InventoryReceiptPanel from './InventoryReceiptPanel.vue'
import { matchOriginal, sameRef, readRecovery } from './inventoryReceiptRecovery'

const api = vi.hoisted(() => ({
  books: vi.fn(), prepare: vi.fn(), write: vi.fn(), query: vi.fn(), original: vi.fn(), stamp: 'first',
}))
vi.mock('@/auth/identity', () => ({ identityStamp: () => api.stamp, AUTH_EVENT: 'inv-auth' }))
vi.mock('@/api/fin/inventoryReceipt', () => ({ inventoryReceipt: api }))
const id = (c: string) => 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaa' + c
const digest = 'd'.repeat(64)
const ref = { owner: 'FIN-INV', id: id('3'), version: '1', digest }
const scope = { tenantKey: id('1'), companyKey: 'A', ledgerKey: 'L', siteKey: 'S' }
const prep = {
  receiptId: id('2'), partId: id('3'), ledgerId: id('1'), stockRoot: id('4'), movementId: id('5'),
  item: '同一物料', quantity: '19', uom: 'EA', operation: 'INV-C01', bindingDigest: digest,
  sourceFactRef: ref, ownershipSnapshotRef: ref, portionRef: ref,
  request: { binding: { scope, commandId: id('6'), route: '/api/fin/inventory/v1/valuation-sources' },
    source: { sourceLineId: id('3') }, portion: { portionId: id('3'), sourceFactRef: { ...ref, owner: 'WMS-STOCK-01' } } },
}
const receipt = { commandId: id('6'), bindingDigest: digest, resultDigest: digest, receiptId: id('7'),
  uowId: id('8'), terminalAt: '2026-10-01T00:00:00Z', sourceFactRef: ref, ownershipSnapshotRef: ref, portionRef: ref }
const reply = { kind: 'TERMINAL', receipt, result: { resultDigest: digest, sourceFactRef: ref,
  portionRef: ref, ownershipSnapshotRef: ref, portionBalance: { portionId: id('3') } } }
function panel() {
  return mount(InventoryReceiptPanel, { global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN' })] } })
}
async function load() {
  const wrapper = panel()
  await flushPromises()
  await wrapper.get('select').setValue(id('1'))
  await wrapper.get('[name="receipt"]').setValue(id('2').toUpperCase())
  await wrapper.get('[name="part"]').setValue(id('3'))
  await wrapper.get('form').trigger('submit')
  await flushPromises()
  return wrapper
}
beforeEach(() => {
  sessionStorage.clear()
  vi.resetAllMocks()
  api.stamp = 'first'
  api.books.mockResolvedValue([{ id: id('1'), legalEntityKey: 'A', ledgerKey: 'L' }])
  api.prepare.mockResolvedValue(prep)
})

it('逐字段验证引用和回执，任一侧缺值或同缺均拒绝', () => {
  expect(matchOriginal(prep, reply)).toBe(true)
  expect(matchOriginal({}, {})).toBe(false)
  expect(sameRef(ref, { ...ref, id: ref.id.toUpperCase() }, ref.owner)).toBe(true)
  for (const field of ['owner', 'id', 'version', 'digest']) {
    for (const value of [null, undefined, '', '错误引用']) {
      const bad = { ...ref, [field]: value }
      expect(sameRef(ref, bad, ref.owner)).toBe(false)
      expect(sameRef(bad, ref, ref.owner)).toBe(false)
      if (value !== '错误引用' || field === 'owner') expect(sameRef(bad, bad, ref.owner)).toBe(false)
    }
    const omitted = Object.fromEntries(Object.entries(ref).filter(([name]) => name !== field))
    expect(sameRef(omitted, omitted, ref.owner)).toBe(false)
  }
  expect(matchOriginal(prep, { ...reply, receipt: { ...receipt, bindingDigest: null } })).toBe(false)
  expect(matchOriginal(prep, { ...reply, result: { ...reply.result, portionRef: { ...ref, owner: 'PUR_GR' } } })).toBe(false)
})

it('发出前保存未知，同身份刷新只查原键，原组件晚到不能污染新实例', async () => {
  let resolve!: (r: unknown) => void
  api.write.mockImplementation(() => new Promise(r => { resolve = r }))
  const before = await load()
  await before.get('[data-action="write"]').trigger('click')
  expect(readRecovery()?.prepared).toEqual(prep)
  before.unmount()
  api.query.mockResolvedValue({ status: 'COMMITTED', bindingDigest: digest, receipt })
  api.original.mockResolvedValue(reply)
  const after = panel()
  await flushPromises()
  expect(api.write).toHaveBeenCalledTimes(1)
  expect(api.query).toHaveBeenCalledWith({ scope, commandId: id('6') })
  expect(after.text()).toContain('已登记')
  expect(readRecovery()).toBeNull()
  resolve({ kind: 'UNKNOWN' })
  await flushPromises()
  expect(readRecovery()).toBeNull()
  after.unmount()
})

it('明确回滚可同键同体重试，改稿使准备失效，身份切换丢弃旧记录', async () => {
  api.write.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    .mockResolvedValueOnce(reply)
  const wrapper = await load()
  await wrapper.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(readRecovery()?.retry).toBe(true)
  await wrapper.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(api.write.mock.calls[0]).toEqual(api.write.mock.calls[1])
  await wrapper.get('[name="part"]').setValue(id('8'))
  expect(wrapper.find('[data-action="write"]').exists()).toBe(false)
  wrapper.unmount()
  api.write.mockRejectedValueOnce(new Error())
  const other = await load()
  await other.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(readRecovery()?.retry).toBe(false)
  api.stamp = 'second'
  window.dispatchEvent(new Event('inv-auth'))
  expect(readRecovery()).toBeNull()
  other.unmount()
})

it('旧对象的准备响应迟到时不能覆盖已切换的行', async () => {
  let resolve!: (r: unknown) => void
  api.prepare.mockImplementationOnce(() => new Promise(r => { resolve = r }))
  const wrapper = await load()
  await wrapper.get('[name="part"]').setValue(id('a'))
  resolve(prep)
  await flushPromises()
  expect(wrapper.text()).not.toContain(prep.item)
  wrapper.unmount()
})
it('只在完整的价值回执命中原行、依据和结果时确认', () => {
  const valuation = { ...prep, operation: 'INV-C02', request: {
    ...prep.request, binding: { ...prep.request.binding, route: '/api/fin/inventory/v1/receipt-valuations' },
    sourceFactRef: ref, basis: { basisDigest: digest },
  } }
  const r = { kind: 'TERMINAL', receipt: { ...receipt, resultRef: ref },
    result: { resultId: ref.id, resultDigest: digest, effectId: id('a'), effectKind: 'RECEIPT_VALUE',
      portionKey: prep.partId, basisDigest: digest } }
  expect(matchOriginal(valuation, r)).toBe(true)
  expect(matchOriginal(valuation, { ...r, result: { ...r.result, portionKey: id('b') } })).toBe(false)
  expect(matchOriginal(valuation, { ...r, result: { ...r.result, basisDigest: null } })).toBe(false)
  expect(matchOriginal(valuation, { ...r, receipt: { ...r.receipt, resultRef: { ...ref, owner: 'WMS-STOCK-01' } } })).toBe(false)
})

it('未落账的最终门拒绝允许重新准备，未知冲突保留原键', async () => {
  api.write.mockRejectedValueOnce({ response: { status: 409, data: { kind: 'FAILED_NO_EFFECT',
    problem: { code: 'INV_GATE_SOURCE_CAS_MISMATCH' } } } })
  const wrapper = await load()
  await wrapper.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain('请重新核对来源')
  expect(readRecovery()).toBeNull()
  await wrapper.get('form').trigger('submit')
  await flushPromises()
  api.write.mockRejectedValueOnce({ response: { status: 409, data: { message: 'WRITER_PAUSED' } } })
  await wrapper.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(readRecovery()?.prepared).toEqual(prep)
  expect(wrapper.find('[data-action="write"]').exists()).toBe(false)
  wrapper.unmount()
})

it('已确认待定时保留原键，刷新只读原工作，可以重新核对后续证据', async () => {
  const work = { originalCommandId: id('6'), workId: id('7'), kind: 'INV-C01', state: 'WAITING_DEPENDENCY',
    writerEpoch: 1, checkpoint: 'SOURCE_OBSERVED' }
  api.write.mockResolvedValue({ kind: 'PENDING', work })
  api.query.mockResolvedValue({ status: 'PENDING', bindingDigest: digest, work })
  const first = await load()
  await first.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(readRecovery()?.prepared).toEqual(prep)
  first.unmount()
  const restored = panel()
  await flushPromises()
  expect(api.query).toHaveBeenCalledWith({ scope, commandId: id('6') })
  expect(api.write).toHaveBeenCalledTimes(1)
  expect(restored.find('[data-action="write"]').exists()).toBe(false)
  expect(restored.get('form button').attributes('disabled')).toBeUndefined()
  await restored.get('form').trigger('submit')
  await flushPromises()
  expect(api.prepare).toHaveBeenCalledTimes(2)
  restored.unmount()
})
