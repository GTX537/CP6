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

const portion = { ...prep.request.portion, sourceQuantity: { value: '60.00000000', uom: 'EA' },
  baseQuantity: { value: '60', uom: 'EA' }, conversion: { ratio: { numerator: '1', denominator: '1' } } }
const ownership = { assetRecognitionState: 'RECOGNIZED', legalOwner: '模拟买方', inventoryOwner: '模拟买方', riskOfLoss: 'BUYER' }
const unknownTitle = { assetRecognitionState: 'PENDING_EVIDENCE', riskOfLoss: 'UNPROVEN' }
const money = { amount: '300.00', currency: 'CNY', scale: 2 }
const price = { amount: '5.00', currency: 'CNY', scale: 2 }
const sourceRequest = { ...prep.request, binding: { ...prep.request.binding, createdAt: '2026-09-30T00:00:00Z' }, ownership, portion }
const valuation = { ...prep, quantity: '60', operation: 'INV-C02', ownership, portion,
  request: { ...sourceRequest, binding: { ...sourceRequest.binding, route: '/api/fin/inventory/v1/receipt-valuations' },
    sourceFactRef: ref, basis: { basisDigest: digest }, sourceAmount: { ...money, amount: '300' } } }
const line = { lineKey: id('3'), quantity: portion.baseQuantity, unitValue: price, rawAmount: '300',
  roundedAmount: money, layerRef: { ...ref, id: id('b') } }
const outcome = { kind: 'TERMINAL', receipt: { ...receipt, resultRef: ref },
  result: { resultId: ref.id, resultDigest: digest, effectId: id('a'), effectKind: 'RECEIPT_VALUE',
    portionKey: id('3'), basisDigest: digest, lines: [line], uowId: receipt.uowId } }
const candidate = { kind: 'GRNI_CANDIDATE', effectId: id('a'), layerId: id('b'), sourceRef: ref, portionRef: ref,
  amount: money, uowId: receipt.uowId }
const applied = { ...valuation, state: 'APPLIED', operation: null, request: null, bindingDigest: null, effectId: id('a'),
  history: { operation: 'INV-C02', request: valuation.request, bindingDigest: digest, outcome, grniCandidate: candidate,
    ownershipSnapshotRef: ref } }

it('到期未计价只提示缺证并保留原登记', async () => {
  api.prepare.mockResolvedValueOnce({ ...applied, state: 'PENDING', reason: 'OWNERSHIP_UNPROVEN', effectId: null,
    ownership: unknownTitle, history: { operation: 'INV-C01', bindingDigest: digest, request: sourceRequest, outcome: reply,
      ownershipSnapshotRef: ref, grniCandidate: null } })
  const wrapper = await load()
  expect(wrapper.text()).toContain('权属证据不足')
  expect(wrapper.text()).toContain('原登记')
  expect(wrapper.text()).toContain(receipt.receiptId)
  expect(wrapper.text()).not.toContain('历史价值')
  expect(wrapper.find('[data-action="write"]').exists()).toBe(false)
  expect(wrapper.text()).toContain('再次核对来源')
  wrapper.unmount()
})

it('同版依据跨切点后展示原待证工作，追加观察后可继续原份额', async () => {
  const work = { originalCommandId: id('9'), workId: id('b'), kind: 'INV-C01', state: 'WAITING_DEPENDENCY',
    writerEpoch: 1, checkpoint: 'SOURCE_OBSERVED' }
  const waiting = { ...sourceRequest, ownership: unknownTitle, binding: { ...sourceRequest.binding, commandId: id('9') } }
  api.prepare.mockResolvedValueOnce({ ...prep, request: waiting, ownership: unknownTitle, portion,
    reason: 'OWNERSHIP_UNPROVEN', state: 'PENDING' })
  api.write.mockResolvedValueOnce({ kind: 'PENDING', work })
  const wrapper = await load()
  await wrapper.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(readRecovery()?.waiting).toBe(true)
  api.prepare.mockResolvedValueOnce({ ...prep, request: sourceRequest, ownership, portion, state: 'READY',
    history: { operation: 'INV-C01', bindingDigest: digest, request: waiting, outcome: { kind: 'PENDING', work },
      ownershipSnapshotRef: { ...ref, id: id('9') }, grniCandidate: null } })
  await wrapper.get('form').trigger('submit')
  await flushPromises()
  expect(wrapper.text()).toContain(work.workId)
  expect(wrapper.get('[data-action="write"]').text()).toBe('登记来源')
  api.write.mockResolvedValueOnce(reply)
  await wrapper.get('[data-action="write"]').trigger('click')
  await flushPromises()
  api.prepare.mockResolvedValueOnce(valuation)
  await wrapper.get('form').trigger('submit')
  await flushPromises()
  expect(wrapper.get('[data-action="write"]').text()).toBe('确认收货价值')
  for (const value of ['60.00000000 EA', '60 EA', '1 / 1', '模拟买方', '300 CNY']) expect(wrapper.text()).toContain(value)
  api.write.mockResolvedValueOnce(outcome)
  await wrapper.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain('300.00')
  expect(readRecovery()).toBeNull()
  wrapper.unmount()
})

it('计价终态刷新重进只复读当时原件，撤回后原金额与当前权属独立展示', async () => {
  api.prepare.mockResolvedValueOnce(valuation).mockResolvedValueOnce(applied)
    .mockResolvedValueOnce({ ...applied, state: 'CORRECTION_PENDING', reason: 'OWNERSHIP_UNPROVEN', ownership: unknownTitle })
  api.write.mockResolvedValueOnce(outcome)
  const first = await load()
  await first.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(readRecovery()).toBeNull()
  first.unmount()
  const wrapper = panel()
  await flushPromises()
  expect(api.prepare).toHaveBeenCalledTimes(2)
  expect(wrapper.text()).toContain('本行已计价')
  expect(wrapper.find('[data-action="write"]').exists()).toBe(false)
  await wrapper.get('form').trigger('submit')
  await flushPromises()
  expect(wrapper.text()).toContain('等待更正')
  expect(wrapper.text()).toContain('权属证据不足')
  for (const value of ['60.00000000 EA', '60 EA', '1 / 1', '模拟买方', '5.00 CNY', '300 CNY', '300.00 CNY',
    'GRNI 暂估候选', receipt.commandId, receipt.receiptId, outcome.result.effectId]) expect(wrapper.text()).toContain(value)
  expect(wrapper.find('[data-action="write"]').exists()).toBe(false)
  expect(api.write).toHaveBeenCalledTimes(1)
  wrapper.unmount()
  api.stamp = 'second'
  const switched = panel()
  await flushPromises()
  expect(api.prepare).toHaveBeenCalledTimes(3)
  expect(switched.text()).not.toContain('300.00')
  switched.unmount()
})

it('历史候选错行、错效果、错引用或金额单侧与双侧缺失均不展示', async () => {
  for (const grniCandidate of [{ ...candidate, effectId: id('c') }, { ...candidate, amount: null },
    { ...candidate, portionRef: { ...ref, owner: 'PUR_GR' } }, { ...candidate, sourceRef: { ...ref, digest: '' } },
    { ...candidate, amount: { ...money, amount: '100.00' } }, { ...candidate, amount: { ...money, scale: NaN } }]) {
    api.prepare.mockResolvedValueOnce({ ...applied, history: { ...applied.history, grniCandidate } })
    const wrapper = await load()
    expect(wrapper.text()).not.toContain('300.00')
    expect(wrapper.text()).toContain('暂时无法核对')
    wrapper.unmount()
  }
  for (const bad of [{ ...line, lineKey: id('c') }, { ...line, roundedAmount: {} }]) {
    api.prepare.mockResolvedValueOnce({ ...applied, history: { ...applied.history,
      grniCandidate: { ...candidate, amount: bad.roundedAmount },
      outcome: { ...outcome, result: { ...outcome.result, lines: [bad] } } } })
    const wrapper = await load()
    expect(wrapper.text()).toContain('暂时无法核对')
    wrapper.unmount()
  }
})

it('刷新时迟到的历史结果不能覆盖新行', async () => {
  api.prepare.mockResolvedValueOnce(applied)
  const first = await load()
  first.unmount()
  let resolve!: (value: unknown) => void
  api.prepare.mockImplementationOnce(() => new Promise(r => { resolve = r }))
  const restored = panel()
  await flushPromises()
  expect(api.prepare).toHaveBeenCalledTimes(2)
  await restored.get('[name="part"]').setValue(id('b'))
  api.prepare.mockResolvedValueOnce({ ...prep, partId: id('b'), item: '新行', operation: null, request: null })
  await restored.get('form').trigger('submit')
  await flushPromises()
  resolve(applied)
  await flushPromises()
  expect(restored.text()).toContain('新行')
  expect(restored.text()).not.toContain('300.00')
  restored.unmount()
})

it('批准暂估在收货确认前后都提示更正义务', async () => {
  const basis = { ...valuation.request.basis, methodBasis: { missingValue: { kind: 'APPROVED_PROVISIONAL_VALUE' } } }
  api.prepare.mockResolvedValue({ ...valuation, request: { ...valuation.request, basis } })
  api.write.mockResolvedValue(outcome)
  const w = await load()
  expect(w.text()).toContain('批准暂估')
  await w.get('[data-action="write"]').trigger('click')
  await flushPromises()
  expect(w.text()).toContain('到期前办理更正')
  expect(w.text()).toContain('300.00')
  w.unmount()
})
