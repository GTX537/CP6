// @vitest-environment jsdom
import { readFileSync } from 'node:fs'
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, expect, it, vi } from 'vitest'
import InventoryMeasurementPanel from './InventoryMeasurementPanel.vue'
import { matchesMeasurement } from './inventoryMeasurementRecovery'

const mock = vi.hoisted(() => ({
  stamp: 'a', books: vi.fn(), prepare: vi.fn(), write: vi.fn(), original: vi.fn(),
}))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'auth-inv-measure', identityStamp: () => mock.stamp }))
vi.mock('@/api/fin/inventoryMeasurement', () => ({ inventoryMeasurement: mock }))
const id = (n: number) => 'aa000000-0000-4000-8000-00000000000' + n
const digest = 'e'.repeat(64)
const scope = { tenantKey: id(9), companyKey: 'A', ledgerKey: 'B', siteKey: 'S' }
const proof = { owner: 'MAIN-FINANCE', id: id(2), version: '1', digest }
const amount = { raw: '5', roundedBefore: '5.00', residue: '0.00', final: '5.00', rank: 1 }
const plan = { state: 'APPLIED', method: 'FIFO', item: '样件', quantity: '1', uom: '件', currency: 'CNY',
  poolKey: digest, poolVersion: 1, total: '5.00', variance: '0.00', extra: '0.00', grandTotal: '5.00',
  poolAfter: { revision: 2, state: 'EMPTY', afterQty: '0', afterUnroundedValue: '0', exactAverageNumerator: null,
    exactAverageDenominator: null, displayAverage18: null, discardedRemainderNumerator: null, discardedRemainderDenominator: null },
  uses: [{ layerId: id(3), beforeQty: '1', takeQty: '1', afterQty: '0', cost: amount, layerVersion: 1,
    layerRef: { ...proof, owner: 'FIN-INV', id: id(3) }, sourcePortionRef: { ...proof, owner: 'FIN-INV', id: 'portion/1' },
    receiptId: id(8), partId: id(9), provisional: false }],
  lines: [{ kind: 'INVENTORY', layerId: id(3), amount }] }
const request = { ledgerId: id(1), workId: id(2), proof, expected: { basisDigest: digest, planDigest: digest, poolVersion: 1 },
  binding: { scope, commandId: id(4), method: 'POST', route: '/api/fin/inventory/v1/measurements' } }
const prepared = { ledgerId: id(1), workId: id(2), bindingDigest: digest, request, plan, proof, sourceRevision: 1,
  occurredAt: '2026-09-01T01:00:00Z', knowledgeAt: '2026-09-02T01:00:00Z' }
const response = { kind: 'TERMINAL', prepared, receipt: { commandId: id(4), uowId: id(5), receiptId: id(6),
  resultRef: { owner: 'FIN-INV', id: id(7), version: '1', digest }, resultDigest: digest, bindingDigest: digest,
  terminalAt: prepared.knowledgeAt },
  result: { ledgerId: id(1), workId: id(2), planDigest: digest, plan, proof, uowId: id(5), effectId: id(7),
    resultDigest: digest, terminalAt: prepared.knowledgeAt },
  current: { status: 'CORRECTION_PENDING', currentRevision: 2, poolRevision: 3 } }

function panel() {
  return mount(InventoryMeasurementPanel, { global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN' })] } })
}
async function ready() {
  const w = panel()
  await flushPromises()
  await w.get('select').setValue(id(1))
  await w.get('input').setValue(id(2).toUpperCase())
  await w.get('form').trigger('submit')
  await flushPromises()
  return w
}
beforeEach(() => {
  sessionStorage.clear()
  vi.resetAllMocks()
  mock.stamp = 'a'
  mock.books.mockResolvedValue([{ id: id(1), legalEntityKey: 'A', ledgerKey: 'B' }])
  mock.prepare.mockResolvedValue({ kind: 'PREPARED', prepared })
  mock.original.mockResolvedValue(response)
  mock.write.mockResolvedValue(response)
})
it('核对两侧必填值、完整引用和金额，单侧或两侧缺失都不确认', () => {
  expect(matchesMeasurement(prepared, response)).toBe(true)
  for (const bad of [undefined, null, '', 'WRONG']) {
    const broken = { ...proof, owner: bad }
    expect(matchesMeasurement(prepared, { ...response, result: { ...response.result, proof: broken } })).toBe(false)
    expect(matchesMeasurement({ ...prepared, proof: broken }, { ...response, result: { ...response.result, proof: broken } })).toBe(false)
  }
  for (const bad of [undefined, null, '', NaN]) {
    const replacement = { ...plan, total: bad }
    const reply = { ...response, prepared: { ...prepared, plan: replacement }, result: { ...response.result, plan: replacement } }
    expect(matchesMeasurement(prepared, reply)).toBe(false)
    expect(matchesMeasurement({ ...prepared, plan: replacement }, reply)).toBe(false)
  }
  const wrong = { ...response.receipt, resultRef: { ...response.receipt.resultRef, id: id(1) } }
  expect(matchesMeasurement(prepared, { ...response, receipt: wrong })).toBe(false)
})
it('在途卸载后只能查原键，原回执定位历史效果并重查当前版本', async () => {
  mock.write.mockImplementation(() => new Promise(() => {}))
  const w = await ready()
  await w.get('[data-action="measure"]').trigger('click')
  w.unmount()
  const next = panel()
  await flushPromises()
  expect(next.find('[data-action="measure"]').exists()).toBe(false)
  expect(next.text()).not.toContain('5.00')
  await next.get('[data-action="recover"]').trigger('click')
  await flushPromises()
  expect(mock.write).toHaveBeenCalledTimes(1)
  expect(mock.original).toHaveBeenCalledWith({ scope, commandId: id(4) })
  expect(next.text()).toContain(id(7))
  expect(next.text()).toContain('等待更正')
  next.unmount()
})
it('切换身份丢弃旧键和未完成的响应', async () => {
  let resolve!: (x: unknown) => void
  mock.write.mockImplementation(() => new Promise(r => { resolve = r }))
  const w = await ready()
  await w.get('[data-action="measure"]').trigger('click')
  mock.stamp = 'b'
  window.dispatchEvent(new Event('auth-inv-measure'))
  resolve(response)
  await flushPromises()
  expect(w.text()).not.toContain(id(7))
  expect(w.find('[data-action="recover"]').exists()).toBe(false)
  expect(sessionStorage.length).toBe(0)
  w.unmount()
})
it('确认回滚才允许原体重试，改编号、改账套与放弃都使旧键失效', async () => {
  const failure = { response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } }
  for (const which of ['input', 'select', 'discard', 'retry']) {
    sessionStorage.clear()
    mock.write.mockRejectedValueOnce(failure)
    const w = await ready()
    await w.get('[data-action="measure"]').trigger('click')
    await flushPromises()
    if (which === 'retry') {
      await w.get('[data-action="retry"]').trigger('click')
      await flushPromises()
      expect(mock.write).toHaveBeenLastCalledWith(request)
      expect(w.text()).toContain('5.00')
    } else if (which === 'discard') await w.get('[data-action="discard"]').trigger('click')
    else await w.get(which).setValue(which === 'input' ? id(8) : '')
    expect(w.find('[data-action="retry"]').exists()).toBe(false)
    w.unmount()
  }
})
it('改计量号作废迟到的准备成功或失败', async () => {
  for (const fail of [false, true]) {
    let finish!: () => void
    mock.prepare.mockImplementationOnce(() => new Promise((resolve, reject) => {
      finish = () => fail ? reject(new Error()) : resolve({ kind: 'PREPARED', prepared })
    }))
    const w = await ready()
    await w.get('input').setValue(id(8))
    finish()
    await flushPromises()
    expect(w.text()).not.toContain('5.00')
    expect(w.find('[data-action="measure"]').exists()).toBe(false)
    expect(w.find('[role="status"]').exists()).toBe(false)
    w.unmount()
  }
})
it('暂时拒绝可重新核对，异体冲突保留原键', async () => {
  for (const code of ['INV_GATE_EXPECTED_VECTOR_CAS_MISMATCH', 'COMMAND_BINDING_CONFLICT']) {
    mock.write.mockRejectedValueOnce({ response: { status: 409, data: { message: code } } })
    const w = await ready()
    await w.get('[data-action="measure"]').trigger('click')
    await flushPromises()
    expect(w.find('[data-action="recover"]').exists()).toBe(code === 'COMMAND_BINDING_CONFLICT')
    expect(w.get('input').attributes('disabled') !== undefined).toBe(code === 'COMMAND_BINDING_CONFLICT')
    w.unmount()
  }
})

it('逐层表和金额表分别定位，回查后重新核对当前专业版本', async () => {
  // 只读取隔离库用例专门导出的计量响应。普通组件回归使用同合同的内置样本。
  const directory = process.env.CP6_INVENTORY_MEASURE_REPLAY
  const fixture = directory
    ? JSON.parse(readFileSync(directory + '/measurement.json', 'utf8'))
    : { books: [{ id: id(1), legalEntityKey: 'A', ledgerKey: 'B' }], prepared,
        original: { ...response, current: { status: 'CURRENT', currentRevision: 1, poolRevision: 2 } }, reopened: response }
  mock.books.mockResolvedValue(fixture.books)
  mock.prepare.mockResolvedValueOnce({ kind: 'PREPARED', prepared: fixture.prepared }).mockResolvedValueOnce(fixture.reopened)
  mock.original.mockResolvedValue(fixture.original)
  mock.write.mockImplementationOnce(() => new Promise(() => {}))
  const w = panel()
  await flushPromises()
  await w.get('select').setValue(fixture.prepared.ledgerId)
  await w.get('input').setValue(fixture.prepared.workId.toUpperCase())
  await w.get('form').trigger('submit')
  await flushPromises()
  await w.get('[data-action="measure"]').trigger('click')
  w.unmount()
  const next = panel()
  await flushPromises()
  expect(next.findAll('table')).toHaveLength(0)
  await next.get('[data-action="recover"]').trigger('click')
  await flushPromises()
  const tables = next.findAll('.measurement table')
  expect(tables).toHaveLength(2)
  const rows = tables[0]!.findAll('tbody tr')
  expect(rows).toHaveLength(fixture.prepared.plan.uses.length)
  for (const [index, row] of rows.entries()) {
    const expected = fixture.prepared.plan.uses[index]
    expect(row.text()).toContain(expected.layerId)
    expect(row.findAll('td').slice(1).map(cell => cell.text())).toEqual([expected.beforeQty, expected.takeQty,
      expected.afterQty, expected.cost.raw, expected.cost.residue, expected.cost.final])
  }
  expect(tables[1]!.findAll('tbody tr')).toHaveLength(fixture.prepared.plan.lines.length)
  expect(next.text()).toContain(fixture.original.result.effectId)
  expect(next.text()).toContain(fixture.original.receipt.receiptId)
  expect(next.text()).toContain(fixture.original.result.plan.grandTotal)
  expect(next.text()).not.toContain('等待更正')
  await next.get('form').trigger('submit')
  await flushPromises()
  expect(next.text()).toContain('等待更正')
  expect(next.text()).toContain(fixture.original.receipt.receiptId)
  expect(mock.write).toHaveBeenCalledTimes(1)
  expect(mock.original).toHaveBeenCalledTimes(1)
  expect(mock.prepare).toHaveBeenCalledTimes(2)
  next.unmount()
})
