// @vitest-environment jsdom
import { readFileSync } from 'node:fs'
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, expect, it, vi } from 'vitest'
import InventoryMeasurementPanel from './InventoryMeasurementPanel.vue'
import { matchesMeasurement, validMeasurement } from './inventoryMeasurementRecovery'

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
const plan = { state: 'APPLIED', reason: null, method: 'FIFO', item: '样件', quantity: '1', uom: '件', currency: 'CNY',
  poolKey: digest, poolVersion: 1, total: '5.00', variance: '0.00', extra: '0.00', grandTotal: '5.00',
  poolAfter: { poolId: digest, revision: 2, previousRevision: 1, rowVersion: digest, beforeQty: '1',
    beforeUnroundedValue: '5', deltaQty: '-1', deltaUnroundedValue: '-5',
    state: 'EMPTY', afterQty: '0', afterUnroundedValue: '0', exactAverageNumerator: null,
    exactAverageDenominator: null, displayAverage18: null, discardedRemainderNumerator: null, discardedRemainderDenominator: null },
  uses: [{ layerId: id(3), beforeQty: '1', takeQty: '1', afterQty: '0', cost: amount, layerVersion: 1,
    ranges: [{ from: '0', to: '1' }],
    layerRef: { ...proof, owner: 'FIN-INV', id: id(3) }, sourcePortionRef: { ...proof, owner: 'FIN-INV', id: 'portion/' + id(9) },
    receiptId: id(8), partId: id(9), provisional: false }],
  lines: [{ kind: 'INVENTORY', layerId: id(3), amount }] }
const request = { ledgerId: id(1), workId: id(2), proof, expected: { basisDigest: digest, planDigest: digest, poolVersion: 1,
  poolDigest: digest, layers: digest, writerEpoch: 1, periodVersion: '9' },
  binding: { scope, commandId: id(4), method: 'POST', route: '/api/fin/inventory/v1/measurements', principal: id(8),
    createdAt: '2026-09-02T01:00:00Z', bodyDigest: digest } }
const policy = { id: 'SIM', version: '1', decision: 'APPROVED', approvedAt: '2026-09-01T00:00:00Z' }
const prepared = { ledgerId: id(1), workId: id(2), bindingDigest: digest, request, plan, proof, sourceRevision: 1,
  origins: plan.uses.map(({ receiptId, partId, layerRef, sourcePortionRef }) => ({ receiptId, partId, layerRef, sourcePortionRef })),
  policy, charges: [], advance: null, standard: null,
  occurredAt: '2026-09-01T01:00:00Z', knowledgeAt: '2026-09-02T01:00:00Z' }
const response = { kind: 'TERMINAL', prepared, receipt: { commandId: id(4), uowId: id(5), receiptId: id(6),
  resultRef: { owner: 'FIN-INV', id: id(7), version: '1', digest }, resultDigest: digest, bindingDigest: digest,
  terminalAt: prepared.knowledgeAt },
  result: { ledgerId: id(1), workId: id(2), stableEffectKey: digest, planDigest: digest, plan, proof, uowId: id(5), effectId: id(7),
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
it('原件的份额、池修订与业务坐标，单侧缺失、两侧同缺或同错均拒绝', () => {
  const directory = process.env.CP6_INVENTORY_MEASURE_REPLAY
  const sample = directory ? JSON.parse(readFileSync(directory + '/measurement.json', 'utf8'))
    : { prepared, original: response }
  expect(matchesMeasurement(sample.prepared, sample.original)).toBe(true)
  for (const path of ['uses.0.ranges', 'uses.0.ranges.0.from', 'uses.0.ranges.0.to', 'uses.0.provisional',
    'uses.0.layerVersion', 'uses.0.partId', 'uses.0.sourcePortionRef.digest', 'lines.0.amount.rank',
    ...Object.keys(plan.poolAfter).map(k => 'poolAfter.' + k)]) {
    const parts = path.split('.'), name = parts.pop()!
    for (const value of ['删除', undefined, '', NaN, ...(name in plan.poolAfter &&
      Reflect.get(plan.poolAfter, name) === null ? [] : [null])]) {
      const local = structuredClone(sample.prepared)
      const reply = { ...sample.original, prepared: structuredClone(sample.original.prepared),
        result: structuredClone(sample.original.result) }
      function damage(p: unknown) {
        const target = parts.reduce<object>((o, k) => Reflect.get(o, k), p as object)
        expect(Object.hasOwn(target, name)).toBe(true)
        if (value === '删除') Reflect.deleteProperty(target, name)
        else Reflect.set(target, name, value)
      }
      damage(local.plan)
      expect(matchesMeasurement(local, sample.original), path).toBe(false)
      damage(reply.result.plan)
      expect(matchesMeasurement(sample.prepared, reply), path).toBe(false)
      damage(reply.prepared.plan)
      expect(matchesMeasurement(local, reply), path).toBe(false)
    }
  }
  const active = { ...plan.poolAfter, state: 'ACTIVE', beforeQty: '2', beforeUnroundedValue: '10',
    afterQty: '1', afterUnroundedValue: '5', exactAverageNumerator: '5', exactAverageDenominator: '1',
    discardedRemainderNumerator: '0', discardedRemainderDenominator: '1', displayAverage18: '5.000000000000000000' }
  function both(replacement: unknown) {
    const p = { ...prepared, plan: replacement }
    return matchesMeasurement(p, { ...response, prepared: p, result: { ...response.result, plan: replacement } })
  }
  expect(both({ ...plan, poolAfter: active })).toBe(true)
  for (const change of [{ poolId: 'a'.repeat(64) }, { previousRevision: 9 }, { beforeQty: '4' }, { deltaQty: '5' },
    { deltaUnroundedValue: '1' }, { discardedRemainderDenominator: '0' }, { discardedRemainderNumerator: undefined },
    { exactAverageDenominator: null }, { displayAverage18: '' }, { state: 'EMPTY' }])
    expect(both({ ...plan, poolAfter: { ...active, ...change } })).toBe(false)
  for (const change of [{ ranges: [] }, { ranges: [{ from: '0', to: '2' }] }, { ranges: [{ from: '1', to: '0' }] },
    { ranges: [{ from: '0', to: '0.5' }, { from: '0.4', to: '0.9' }] }, { partId: id(4) }, { receiptId: id(2) }])
    expect(both({ ...plan, uses: [{ ...plan.uses[0], ...change }] })).toBe(false)
})
it('标准、暂估、费用的必需字段和费用行不得两侧同缺', () => {
  const cost = { id: 'SIM-COST', version: '1', currency: 'CNY', unit: plan.uom, approval: 'APPROVED', unitValue: '5' }
  const standard = { approval: policy, cost, variancePolicy: policy, effectiveFrom: policy.approvedAt,
    effectiveTo: '2027-01-01T00:00:00Z' }
  const advance = { approval: policy, cost, maxQuantity: '1', maxAmount: '5', expiresAt: standard.effectiveTo,
    trueUpDueAt: standard.effectiveTo, correctionOwner: 'SIM' }
  const zero = { ...amount, raw: '0', roundedBefore: '0.00', final: '0.00' }
  const variance = { kind: 'VARIANCE', layerId: id(3), amount: zero }
  const standardPlan = { ...plan, method: 'STANDARD', lines: [...plan.lines, variance] }
  const charge = { kind: 'TAX', amount: { currency: 'CNY', scale: 2, amount: '5' }, basis: 'QUANTITY',
    weights: [], fx: null, fxRef: null }
  const withCharge = { ...plan, lines: [...plan.lines, { kind: 'TAX', layerId: id(3), amount }],
    extra: '5.00', grandTotal: '10.00' }
  function match(change: object, selected = plan) {
    const p = { ...prepared, ...change, plan: selected }
    return matchesMeasurement(p, { ...response, prepared: p, result: { ...response.result, plan: selected } })
  }
  expect(match({ standard }, standardPlan)).toBe(true)
  expect(match({ advance })).toBe(true)
  expect(match({ charges: [charge] }, withCharge)).toBe(true)
  expect.soft(match({ standard: { ...standard, cost: null } }, standardPlan)).toBe(false)
  expect.soft(match({ advance: { ...advance, correctionOwner: '' } })).toBe(false)
  expect.soft(match({ charges: [{ ...charge, amount: { ...charge.amount, scale: undefined } }] }, withCharge)).toBe(false)
  expect.soft(match({ charges: [charge] })).toBe(false)
})
it('残缺的终态保留未知记录，刷新后仍只读原键', async () => {
  mock.write.mockResolvedValueOnce({ ...response, result: { ...response.result,
    plan: { ...plan, poolAfter: { ...plan.poolAfter, rowVersion: null } } } })
  const w = await ready()
  await w.get('[data-action="measure"]').trigger('click')
  await flushPromises()
  expect(w.text()).toContain('提交结果未知')
  expect(sessionStorage.length).toBe(1)
  w.unmount()
  const next = panel()
  await flushPromises()
  await next.get('[data-action="recover"]').trigger('click')
  await flushPromises()
  expect(next.text()).toContain(id(7))
  expect(mock.write).toHaveBeenCalledTimes(1)
  expect(mock.original).toHaveBeenCalledTimes(1)
  expect(sessionStorage.length).toBe(0)
  next.unmount()
})
it('待证试算须明确登记，刷新只查原键，登记后可重核且不能再次登记', async () => {
  const preview = { ...prepared, request: null, registration: request,
    origins: prepared.origins.map(o => ({ ...o, layerVersion: 1, used: [] })),
    plan: { ...plan, state: 'PENDING', reason: 'PENDING_MISSING_LAYERS', poolAfter: null, uses: [], lines: [],
      total: null, variance: null, extra: null, grandTotal: null } }
  const waiting = { kind: 'PENDING', prepared: preview, checkpoint: { state: 'PENDING', commandId: id(4),
    uowId: id(5), sourceRevision: 1, proof, bindingDigest: digest, originsDigest: digest, planDigest: digest },
    current: { status: 'PENDING', currentRevision: 1, completedCommandId: null } }
  mock.prepare.mockResolvedValueOnce({ kind: 'PREPARED', prepared: preview }).mockResolvedValueOnce(waiting)
  mock.write.mockImplementationOnce(() => new Promise(() => {}))
  mock.original.mockResolvedValueOnce({ ...waiting, checkpoint: { ...waiting.checkpoint, commandId: id(8) } })
    .mockResolvedValueOnce(waiting)
  const w = await ready()
  expect(w.text()).toContain('尚未登记')
  expect(mock.write).not.toHaveBeenCalled()
  expect(w.find('[data-action="measure"]').exists()).toBe(false)
  await w.get('[data-action="register"]').trigger('click')
  expect(mock.write).toHaveBeenCalledWith(request)
  w.unmount()
  const next = panel()
  await flushPromises()
  await next.get('[data-action="recover"]').trigger('click')
  await flushPromises()
  expect(next.text()).toContain('提交结果未知')
  expect(sessionStorage.length).toBe(1)
  await next.get('[data-action="recover"]').trigger('click')
  await flushPromises()
  expect(next.text()).toContain('已登记待证')
  expect(next.find('[data-action="register"]').exists()).toBe(false)
  expect(sessionStorage.length).toBe(0)
  await next.get('form').trigger('submit')
  await flushPromises()
  expect(next.text()).toContain('已登记待证')
  expect(next.findAll('table')).toHaveLength(0)
  expect(mock.write).toHaveBeenCalledTimes(1)
  expect(mock.original).toHaveBeenCalledWith({ scope, commandId: id(4) })
  next.unmount()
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
  function checkTables() {
    const tables = next.findAll('.measurement table')
    expect(tables.map(t => t.get('caption').text())).toEqual(['逐层消耗', '计价和费用明细'])
    const rows = tables[0]!.findAll('tbody tr')
    expect(rows).toHaveLength(fixture.prepared.plan.uses.length)
    for (const [index, row] of rows.entries()) {
      const u = fixture.prepared.plan.uses[index]
      expect(row.findAll('td').map(cell => cell.text())).toEqual([u.layerId + ' · ' + u.layerVersion,
        u.beforeQty, u.takeQty, u.afterQty, u.cost.raw, u.cost.residue, u.cost.final])
    }
    const lines = tables[1]!.findAll('tbody tr')
    expect(lines).toHaveLength(fixture.prepared.plan.lines.length)
    for (const [index, row] of lines.entries()) {
      const l = fixture.prepared.plan.lines[index]
      expect(row.findAll('td').map(cell => cell.text())).toEqual(['库存价值', l.layerId, l.amount.raw,
        l.amount.roundedBefore, l.amount.residue, l.amount.final])
    }
    expect(next.get('select').element.value).toBe(fixture.prepared.ledgerId)
    expect(next.text()).toContain(fixture.prepared.plan.grandTotal + ' CNY')
    expect(next.text()).toContain(fixture.prepared.request.binding.commandId)
    expect(next.text()).toContain(fixture.original.result.effectId)
    expect(next.text()).toContain(fixture.original.receipt.receiptId)
  }
  checkTables()
  expect(next.text()).not.toContain('等待更正')
  await next.get('form').trigger('submit')
  await flushPromises()
  expect(next.text()).toContain('等待更正')
  checkTables()
  expect(mock.write).toHaveBeenCalledTimes(1)
  expect(mock.original).toHaveBeenCalledTimes(1)
  expect(mock.prepare).toHaveBeenCalledTimes(2)
  next.unmount()
})

// 复核样本为 8 件原额 35.00，标准单价 4.25，运费 10 USD。金额直接取独立预期。
function freightCase(numerator: string, denominator: string, extra: string, grandTotal: string) {
  const fx = { id: 'SIM-FX', version: '1', fromCurrency: 'USD', toCurrency: 'CNY', numerator, denominator,
    validFrom: policy.approvedAt, expiresAt: '2027-01-01T00:00:00Z', qualification: 'QUALIFIED' }
  const charge = { kind: 'FREIGHT', amount: { amount: '10', currency: 'USD', scale: 2 }, basis: 'QUANTITY',
    weights: [], fx, fxRef: { owner: 'TREASURY-FX', id: fx.id, version: fx.version, digest } }
  const standard = { approval: policy, variancePolicy: policy, effectiveFrom: fx.validFrom, effectiveTo: fx.expiresAt,
    cost: { id: 'SIM-STD', version: '1', currency: 'CNY', unit: plan.uom, approval: 'APPROVED', unitValue: '4.25' } }
  const money = (final: string) => ({ ...amount, raw: final.replace(/\.00$/, ''), roundedBefore: final, final })
  const priced = { ...plan, method: 'STANDARD', quantity: '8', total: '34.00', variance: '1.00', extra, grandTotal,
    poolAfter: { ...plan.poolAfter, beforeQty: '8', deltaQty: '-8', beforeUnroundedValue: '35', deltaUnroundedValue: '-35' },
    uses: [{ ...plan.uses[0]!, beforeQty: '8', takeQty: '8', ranges: [{ from: '0', to: '8' }], cost: money('35.00') }],
    lines: [{ kind: 'INVENTORY', layerId: id(3), amount: money('34.00') },
      { kind: 'VARIANCE', layerId: id(3), amount: money('1.00') },
      { kind: 'FREIGHT', layerId: id(3), amount: money(extra) }] }
  const local = { ...prepared, standard, charges: [charge], plan: priced }
  const reply = { ...response, prepared: structuredClone(local), result: { ...response.result, plan: priced },
    current: { status: 'CURRENT', currentRevision: 1, poolRevision: 2 } }
  return { local, reply }
}

it.each([
  ['7', '1', '70.00', '105.00'],
  ['71', '10', '71.00', '106.00'],
  ['11', '1', '110.00', '145.00'],
  ['1', '10', '1.00', '36.00'],
])('外币运费汇率 %s/%s 可试算并确认计量', async (n, d, fee, total) => {
  const { local, reply } = freightCase(n, d, fee, total)
  mock.prepare.mockResolvedValueOnce({ kind: 'PREPARED', prepared: local })
  mock.write.mockResolvedValueOnce(reply)
  const w = await ready()
  expect(w.get('strong').text()).toBe('总计 ' + total + ' CNY')
  expect(w.text()).toContain('费用合计 ' + fee)
  await w.get('[data-action="measure"]').trigger('click')
  await flushPromises()
  expect(mock.write).toHaveBeenCalledWith(request)
  expect(w.get('[role="status"]').text()).toContain('已确认库存层计量')
  expect(w.text()).toContain(reply.result.effectId)
  expect(sessionStorage.length).toBe(0)
  w.unmount()
})

it('外币运费汇率的分子和分母均须为无前导零的正整数原文', () => {
  const { local, reply } = freightCase('7', '1', '70.00', '105.00')
  for (const name of ['numerator', 'denominator'] as const) {
    for (const bad of ['0', '', '01', 'd', '1d', '7dd', '1.2', '-1', '+1', '1e2', ' 1', '1 ', '1\n', '1２',
      7, null, undefined, '删除']) {
      const broken = structuredClone(local)
      const fx = broken.charges[0]!.fx
      if (bad === '删除') Reflect.deleteProperty(fx, name)
      else Reflect.set(fx, name, bad)
      const invalid = { ...reply, prepared: broken }
      const label = name + '=' + JSON.stringify(bad)
      expect.soft(validMeasurement(broken), label).toBe(false)
      expect.soft(matchesMeasurement(broken, invalid), label).toBe(false)
      expect(matchesMeasurement(local, invalid), label).toBe(false)
      expect(matchesMeasurement(broken, reply), label).toBe(false)
    }
  }
})

it('外币运费汇率超出安全整数时逐位核对，未确认或末位不同只允许查原键', async () => {
  // 将 71/10 同乘 9007199254740993，两项均超出安全整数范围。
  const { local, reply } = freightCase('639511147086610503', '90071992547409930', '71.00', '106.00')
  const changed = structuredClone(reply)
  changed.prepared.charges[0]!.fx.numerator = '639511147086610504'
  mock.prepare.mockResolvedValueOnce({ kind: 'PREPARED', prepared: local })
  mock.write.mockResolvedValueOnce({ ...reply, kind: 'PREPARED' })
  mock.original.mockResolvedValueOnce(changed).mockResolvedValueOnce(reply)
  const w = await ready()
  await w.get('[data-action="measure"]').trigger('click')
  await flushPromises()
  expect(w.text()).toContain('提交结果未知')
  expect(w.text()).not.toContain(reply.result.effectId)
  expect(sessionStorage.length).toBe(1)
  w.unmount()
  const next = panel()
  await flushPromises()
  expect(next.find('[data-action="measure"]').exists()).toBe(false)
  await next.get('[data-action="recover"]').trigger('click')
  await flushPromises()
  expect(next.text()).toContain('提交结果未知')
  expect(next.text()).not.toContain(reply.result.effectId)
  expect(sessionStorage.length).toBe(1)
  await next.get('[data-action="recover"]').trigger('click')
  await flushPromises()
  expect(mock.original.mock.calls).toEqual([[{ scope, commandId: id(4) }], [{ scope, commandId: id(4) }]])
  expect(mock.write).toHaveBeenCalledTimes(1)
  expect(next.text()).toContain('已确认库存层计量')
  expect(next.text()).toContain(reply.result.effectId)
  expect(next.text()).toContain('106.00 CNY')
  expect(sessionStorage.length).toBe(0)
  next.unmount()
})
