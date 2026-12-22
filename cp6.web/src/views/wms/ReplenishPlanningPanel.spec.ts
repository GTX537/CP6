import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
const mock = vi.hoisted(() => ({ context: vi.fn(), suggest: vi.fn(), generate: vi.fn(), demand: vi.fn(), operation: vi.fn(), allowed: true }))
vi.mock('@/api/wms/replenishPlanning', () => ({ replenishPlanningApi: { ...mock, planningOperation: mock.operation }, repSelectionDigest: async () => 'a'.repeat(64) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ has: () => mock.allowed }) }))
import View from './ReplenishPlanningPanel.vue'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { matchesDecision } from '@/api/wms/replenishDecision'
vi.mock('@/i18n', () => ({ default: { global: { t: (key: string) => key } } }))
const storageKey = 'cp6_rep_v1:environment:tenant:actor'
function decided(action: string, input: any, result: any) {
  return JSON.parse(JSON.stringify({ ...result, decision: { commandKey: input.command.commandKey, action, input, resultRef: result.ref } }))
}
const failure = (code: number, message: string) => ({ response: { status: code, data: { code, message } } })
const reference = (id: string) => ({ owner: 'Main.Wms.Replenish.v1', id, version: '1', digestDomain: 'REP/' + (id === 'plan' ? 'allocation-plan' : id), codecVersion: '1', digest: 'a'.repeat(64) })
const unit = reference('EA'), quantity = (value: string) => ({ value, uomRef: unit })
const context = { tenantId: 'tenant', actorId: 'actor', environmentId: 'environment', dependencyHealth: 'AVAILABLE', capabilities: ['SUGGEST', 'REGISTER_BATCH'], dispatchCapability: 'WAITING_TRANSFER_ADOPTION', scopes: [{ scope: { siteRef: reference('site'), warehouseRef: reference('warehouse') }, cutRef: reference('cut'), dataKind: 'SIMULATED', coverage: 'COMPLETE', rules: [{ ref: reference('rule'), targetLocationRefs: [reference('target')], productRef: reference('product'), technicalRef: reference('technical'), ownerRef: reference('owner'), baseUomRef: unit, minQuantity: quantity('10'), maxQuantity: quantity('10'), lotMultiple: null, coverage: 'COMPLETE' }] }] }
const suggestion = { ref: reference('suggestion'), cutRef: reference('cut'), coverage: 'COMPLETE', rows: [{ lineKey: 'line', ruleRef: reference('rule'), targetLocationRef: reference('target'), productRef: reference('product'), technicalRef: reference('technical'), ownerRef: reference('owner'), baseUomRef: unit, onHand: quantity('3.00000000'), openIncoming: quantity('2.00000000'), effectivePosition: quantity('5.00000000'), needed: quantity('5.00000000'), proposed: quantity('5.00000000'), allocationPlanRef: reference('plan'), coverage: 'COMPLETE', reasons: ['READY'], sources: [{ sourceLocationRef: reference('source'), quantity: quantity('5.00000000'), spans: [{ rootRef: reference('root'), from: '0', to: '5' }] }] }] }
const batch = { ref: reference('batch'), registration: 'COMMITTED', dispatchSummary: 'NOT_REQUESTED', items: [{ lineKey: 'line', allocationPlanRef: reference('plan'), totalQuantity: quantity('5'), outcome: 'CREATED', splits: [{ splitKey: 'split', orderRef: reference('order'), quantity: quantity('5.00000000'), outcome: 'CREATED' }] }] }
let view: VueWrapper | undefined
const field = (name: string) => view!.get(`[aria-label="${name}"]`)
async function click(label: string) { await view!.findAll('button').find(x => x.text() === label)!.trigger('click'); await flushPromises() }
async function render() { view = mount(View); await flushPromises() }
async function suggest() { await field('补货仓库').setValue('0'); await field('规则 rule').setValue(true); await click('计算补货建议') }
beforeEach(() => {
  vi.resetAllMocks(); localStorage.clear(); localStorage.setItem(AUTH_EPOCH, 'first'); mock.allowed = true
  mock.context.mockResolvedValue(structuredClone(context)); mock.suggest.mockImplementation(async input => decided('suggest', input, suggestion)); mock.generate.mockImplementation(async input => decided('batch', input, batch))
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_key: string, _options: unknown, work: (lock: object) => unknown) => work({}) } })
})
afterEach(() => { view?.unmount(); view = undefined })
it('uses original rule and target references and displays the same-cut demand without number rounding', async () => {
  mock.suggest.mockImplementation(async input => decided('suggest', input, { ...suggestion, rows: [{ ...suggestion.rows[0], onHand: quantity('18999999999999.12345679') }] }))
  await render(); await suggest(); expect(mock.suggest.mock.calls[0]![0].ruleRefs).toEqual([reference('rule')])
  expect(mock.suggest.mock.calls[0]![0].targetLocationRefs).toEqual([reference('target')]); expect(view!.text()).toContain('18999999999999.12345679'); expect(view!.text()).toContain('模拟业务数据')
})
it('registers the selected immutable plan and labels registration separately from movement', async () => {
  await render(); await suggest(); await field('建议 line').setValue(true); await click('登记所选补货')
  expect(mock.generate.mock.calls[0]![0].selectedPlans).toEqual([{ lineKey: 'line', allocationPlanRef: reference('plan') }]); expect(view!.text()).toContain('尚未派发或搬运库存')
  expect(localStorage.getItem('cp6_rep_v1:environment:tenant:actor')).toBeNull()
})
it('keeps unknown quantities unknown and disallows an unproven allocation', async () => {
  mock.suggest.mockImplementation(async input => decided('suggest', input, { ...suggestion, rows: [{ ...suggestion.rows[0], onHand: null, openIncoming: null, effectivePosition: null, proposed: null, allocationPlanRef: null, coverage: 'UNKNOWN', reasons: ['COMPLETE_CUT_REQUIRED'] }] }))
  await render(); await suggest(); expect(view!.text()).toContain('未知'); expect(field('建议 line').attributes()).toHaveProperty('disabled')
})
it('提交未知且查询没有结果时只保留原键查询', async () => {
  mock.suggest.mockRejectedValueOnce(new Error('response lost')); await render(); await suggest(); const first = mock.suggest.mock.calls[0]![0]
  mock.operation.mockResolvedValue({ commandKey: first.command.commandKey, state: 'UNKNOWN', result: null }); await click('查询原操作')
  expect(localStorage.getItem(storageKey)).toBeTruthy(); expect(view!.text()).not.toContain('按原请求重试')
  expect(mock.suggest).toHaveBeenCalledTimes(1); expect(mock.operation).toHaveBeenCalledWith(first.command.commandKey)
})
it('recovers a committed batch without sending another registration', async () => {
  await render(); await suggest(); mock.generate.mockRejectedValueOnce(new Error('response lost')); await field('建议 line').setValue(true); await click('登记所选补货')
  const first = mock.generate.mock.calls[0]![0]; mock.operation.mockResolvedValue({ commandKey: first.command.commandKey, state: 'COMMITTED', result: decided('batch', first, batch) }); await click('查询原操作')
  expect(mock.generate).toHaveBeenCalledTimes(1); expect(view!.text()).toContain('已找回原操作结果'); expect(view!.text()).toContain('订单 order')
})
it('clears stale analysis when the rule selection changes', async () => {
  await render(); await suggest(); await field('规则 rule').setValue(false); expect(view!.find('[aria-label="建议 line"]').exists()).toBe(false)
})
it('keeps confirmed success when a later context refresh fails', async () => {
  await render(); await suggest(); await field('建议 line').setValue(true); await click('登记所选补货')
  mock.context.mockRejectedValueOnce(new Error('read unavailable')); await click('读取补货规则'); expect(view!.text()).toContain('订单 order'); expect(localStorage.getItem('cp6_rep_v1:environment:tenant:actor')).toBeNull()
})
it('rejects late results from an obsolete identity', async () => {
  let resolve!: (value: unknown) => void; mock.suggest.mockImplementation(() => new Promise(r => { resolve = r }))
  await render(); await suggest(); localStorage.setItem(AUTH_EPOCH, 'second'); window.dispatchEvent(new Event(AUTH_EVENT)); resolve(suggestion); await flushPromises()
  expect(view!.find('[aria-label="建议 line"]').exists()).toBe(false)
})

it('明确写前拒绝后可改稿并使用新键', async () => {
  mock.suggest.mockRejectedValueOnce(failure(412, 'REP_RULE_STALE'))
  await render(); await suggest()
  expect(view!.text()).toContain('规则版本')
  expect(localStorage.getItem(storageKey)).toBeNull()
  await field('规则 rule').setValue(false); await field('规则 rule').setValue(true); await click('计算补货建议')
  expect(mock.suggest.mock.calls[1]![0].command.commandKey).not.toBe(mock.suggest.mock.calls[0]![0].command.commandKey)
})

it('明确回滚同体可重试，选择改稿后释放旧键', async () => {
  mock.suggest.mockRejectedValueOnce(failure(503, 'TECHNICAL_RETRY')).mockRejectedValueOnce(failure(503, 'TECHNICAL_RETRY'))
  await render(); await suggest(); await click('按原请求重试')
  expect(mock.suggest.mock.calls[1]![0]).toEqual(mock.suggest.mock.calls[0]![0])
  await click('修改选择'); expect(localStorage.getItem(storageKey)).toBeNull()
  await suggest(); expect(mock.suggest.mock.calls[2]![0].command.commandKey).not.toBe(mock.suggest.mock.calls[0]![0].command.commandKey)
})

it.each([[503,'OPERATIONS_OUTCOME_UNKNOWN'],[409,'REP_COMMAND_CONFLICT'],[409,'UNRECOGNIZED'],[400,'UNRECOGNIZED']])(
  '未确认无效果的响应 %s %s 只可查询', async (status, message) => {
    mock.suggest.mockRejectedValueOnce(failure(status, message))
    await render(); await suggest()
    expect(view!.text()).toContain('查询原操作')
    expect(view!.text()).not.toContain('按原请求重试')
    expect(localStorage.getItem(storageKey)).toBeTruthy()
  })

it('写入在途卸载再挂载，错键、错正文与晚到响应不能替换原记录', async () => {
  let resolve!: (value: unknown) => void
  mock.suggest.mockImplementationOnce(() => new Promise(r => { resolve = r }))
  await render(); await suggest()
  const input = mock.suggest.mock.calls[0]![0], saved = JSON.parse(localStorage.getItem(storageKey)!)
  expect(saved.state).toBe('UNKNOWN'); expect(saved.identityStamp).toBeTruthy(); expect(saved.body).toEqual(input)
  view!.unmount(); await render()
  const result = decided('suggest', input, suggestion)
  mock.operation.mockResolvedValueOnce({ commandKey: 'wrong', state: 'COMMITTED', result })
    .mockResolvedValueOnce({ commandKey: input.command.commandKey, state: 'COMMITTED', result: decided('suggest', { ...input, ruleRefs: [] }, suggestion) })
  await click('查询原操作'); await click('查询原操作'); resolve(result); await flushPromises()
  expect(localStorage.getItem(storageKey)).toBeTruthy(); expect(mock.suggest).toHaveBeenCalledTimes(1)
  expect(view!.text()).not.toContain('按原请求重试')
  mock.operation.mockResolvedValue({ commandKey: input.command.commandKey, state: 'COMMITTED', result })
  await click('查询原操作'); expect(localStorage.getItem(storageKey)).toBeNull()
  expect(view!.text()).toContain('已找回原操作结果')
})

it('原批次已成功时显示原订单并撤下再次登记入口', async () => {
  mock.generate.mockImplementationOnce(async input => decided('batch', input, { ...batch, items: batch.items.map(item =>
    ({ ...item, outcome: 'EXISTING', splits: item.splits.map(split => ({ ...split, outcome: 'EXISTING' })) })) }))
  await render(); await suggest(); await field('建议 line').setValue(true); await click('登记所选补货')
  expect(view!.text()).toContain('原有登记'); expect(view!.text()).not.toContain('登记所选补货')
  expect(mock.generate).toHaveBeenCalledTimes(1)
})

it('版本、摘要、Owner 两侧同缺、单缺、空值或错动作均不能确认', async () => {
  await render(); await suggest()
  const input = mock.suggest.mock.calls[0]![0]
  for (const field of ['id','owner','version','digest','digestDomain','codecVersion']) {
    for (const bad of [undefined, null, '']) {
      const body = JSON.parse(JSON.stringify(input))
      const receipt = decided('suggest', body, suggestion)
      receipt.decision.input.ruleRefs[0][field] = bad
      expect(matchesDecision({ kind:'suggest',body }, receipt)).toBe(false)
      body.ruleRefs[0][field] = bad
      expect(matchesDecision({ kind:'suggest',body }, receipt)).toBe(false)
    }
  }
  for (const field of ['owner','version','digest']) {
    const receipt = decided('suggest', input, suggestion)
    receipt.ref[field] = receipt.decision.resultRef[field] = 'wrong'
    expect(matchesDecision({ kind:'suggest',body:input },receipt)).toBe(false)
  }
  expect(matchesDecision({ kind:'suggest',body:input },decided('batch',input,suggestion))).toBe(false)
})

it('换身份不沿用原请求，撤写权后禁止重试', async () => {
  mock.suggest.mockRejectedValueOnce(failure(503,'TECHNICAL_RETRY'))
  await render(); await suggest(); view!.unmount(); mock.allowed = false; await render()
  expect(view!.text()).not.toContain('按原请求重试')
  localStorage.setItem(AUTH_EPOCH,'changed'); window.dispatchEvent(new Event(AUTH_EVENT))
  expect(localStorage.getItem(storageKey)).toBeNull(); expect(mock.suggest).toHaveBeenCalledTimes(1)
})

it('正式订单只显示原拆分的当前来源需求，拒绝错归属、错版本或错状态', async () => {
  const approved = structuredClone(context)
  approved.scopes[0]!.dataKind = 'OBSERVED'
  const master = (name: string) => ({ ...reference(name), owner:'MASTER', digestDomain:'MASTER/' + name })
  const rootRef = { ...reference('root'), owner:'WMS-STOCK-01', digestDomain:'STOCK/ROOT' }
  const ruleRef = master('rule'), from = master('reserve'), to = master('target')
  const baseUomRef = { ...master('EA'), digestDomain:'STOCK/UNIT' }
  const qty = (value: string) => ({ value, uomRef:baseUomRef })
  Object.assign(approved.scopes[0]!.rules[0]!, { ref:ruleRef, targetLocationRefs:[to], baseUomRef,
    minQuantity:qty('10'), maxQuantity:qty('10') })
  const spans = [{ rootRef, from:'0', to:'5' }]
  const source = { sourceLocationRef:from, quantity:qty('5'), spans }
  const row = { ...suggestion.rows[0]!, ruleRef, targetLocationRef:to, sources:[source], baseUomRef,
    onHand:qty('3'), openIncoming:qty('2'), effectivePosition:qty('5'), needed:qty('5'), proposed:qty('5') }
  const formal = structuredClone(batch)
  const split = formal.items[0]!.splits[0]!
  formal.items[0]!.totalQuantity = qty('5')
  split.quantity = qty('5.00000000')
  mock.suggest.mockImplementation(async input => decided('suggest', input, { ...suggestion, rows:[row] }))
  mock.generate.mockImplementation(async input => decided('batch', input, formal))
  mock.context.mockResolvedValue(approved)
  await render(); await suggest(); await field('建议 line').setValue(true); await click('登记所选补货')
  const current = { ref:reference('source-demand'), intentRef:reference('active-intent'), cutRef:reference('cut'),
    orderRef:split.orderRef, planRef:reference('plan'), splitKey:split.splitKey, demandSlotKey:'slot',
    productRef:reference('product'), ownerRef:reference('owner'), technicalRef:reference('technical'),
    ruleRef, from, to, state:'REGISTERED_COUNTED', canDispatch:false, quantity:split.quantity, spans }
  const invalid = [
    { orderRef:{ ...split.orderRef, version:'2' } }, { state:'MOVED' },
    { planRef:reference('other') }, { splitKey:'other' }, { quantity:qty('4') }, { quantity:quantity('5') },
    ...[undefined, null, '', 'Main.Wms.Replenish.v1'].flatMap(owner => [
      { from:{ ...from, owner } }, { to:{ ...to, owner } }, { ruleRef:{ ...ruleRef, owner } },
      { spans:[{ ...spans[0], rootRef:{ ...rootRef, owner } }] }
    ]),
    { spans:[{ ...spans[0], rootRef:{ ...rootRef, digestDomain:'REP/root' } }] },
    { spans:[{ ...spans[0], rootRef:{ ...rootRef, version:'2' } }] }
  ]
  for (const change of invalid) {
    mock.demand.mockResolvedValueOnce(JSON.parse(JSON.stringify({ ...current, ...change })))
    await click('查看订单 order 的来源')
    expect(view!.text()).not.toContain('reserve 至 target')
  }
  mock.demand.mockResolvedValueOnce(current)
  await click('查看订单 order 的来源'); expect(view!.text()).toContain('reserve 至 target')
})
