import { enableAutoUnmount, flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT, identityStamp } from '@/auth/identity'
import { acceptanceApi, matchesAcceptance, matchesRegistration, validView, type AcceptanceIntent,
  type AcceptanceRegistration, type AcceptanceResult, type AcceptanceView } from '@/api/pur/goodsReceiptAcceptance'
import { grProviderApi, type GrProviderView } from '@/api/pur/goodsReceiptProvider'
import GoodsReceiptAcceptance from './GoodsReceiptAcceptance.vue'
import GoodsReceiptProviderPanel from './GoodsReceiptProviderPanel.vue'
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
// 隔离夹具默认每次登录切换操作员。同一人重新登录的用例另行固定服务端身份。
const tenant = partId
const actor = () => localStorage.getItem(AUTH_EPOCH)!
const slot = (receiptId = wire.receipt.id, actorId = actor(), tenantId = tenant) =>
  'cp6_gr_acceptance_v2:' + tenantId + ':' + actorId + ':' + receiptId
function stored(receiptId = wire.receipt.id, actorId = actor()): AcceptanceIntent | null {
  const raw = localStorage.getItem(slot(receiptId, actorId))
  if (!raw) return null
  const { revision, ...saved } = JSON.parse(raw)
  expect(revision).toBeTruthy()
  return { ...saved, stamp: identityStamp() }
}
const locks = Object.getOwnPropertyDescriptor(navigator, 'locks')
enableAutoUnmount(afterEach)
beforeEach(() => {
  vi.spyOn(grProviderApi, 'scope').mockImplementation(async () => ({ tenantId: tenant, actorId: actor() }))
  const held = new Set<string>()
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    async request(name: string, options: LockOptions, run: (lock: { name: string } | null) => Promise<void>) {
      if (held.has(name) && options.ifAvailable) return run(null)
      held.add(name)
      try { await run({ name }) } finally { held.delete(name) }
    },
  } })
})
afterEach(() => {
  if (locks) Object.defineProperty(navigator, 'locks', locks)
  else Reflect.deleteProperty(navigator, 'locks')
  vi.restoreAllMocks()
  sessionStorage.clear()
  localStorage.clear()
})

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

it.each([
  ['RECEIVED', '库存已收到，等待应用'],
  ['GAP', '等待补齐前序决定'],
  ['PENDING_SOURCE', '等待库存来源'],
  ['UNKNOWN', '库存应用依据不完整'],
  ['FUTURE_STATE', '库存状态暂无法识别'],
])('丙段库存状态 %s 不遮住专业与商业结果', async (stock, reason) => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue({ ...ready, stock, lines: [{ ...ready.lines[0]!, stock }] })
  const panel = open()
  await flushPromises()
  expect(panel.text()).toContain('已决定')
  expect(panel.text()).toContain('待应用')
  expect(panel.text()).toContain(reason)
  expect(panel.text()).toContain('未知')
  expect(panel.text()).not.toContain('验收范围与原件不符')
})

it('丙段换算除不尽时展示原因且不能应用', async () => {
  const stock = 'UNIT_NOT_EXACT'
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue({ ...ready, stock, commercial: stock, targetApplicationId: null,
    lines: [{ ...ready.lines[0]!, stock }] })
  const panel = open()
  await flushPromises()
  expect(panel.text()).toContain('单位换算无法精确到八位小数，不能应用')
  expect(panel.find('[data-test="apply"]').exists()).toBe(false)
  expect(panel.text()).toContain('未知')
})

it('零头换算只标明受阻批次，库存未收件也能按批处理', async () => {
  const other = crypto.randomUUID()
  const source = { ...receipt, amounts: [...receipt.amounts, { ...receipt.amounts[0]!, partId: other }] }
  const blocked = { ...ready.lines[0]!, partId: other.toUpperCase(), conversionError: 'UNIT_NOT_EXACT' as const }
  const view = { ...ready, commercial: 'UNIT_NOT_EXACT', targetApplicationId: null, lines: [ready.lines[0]!, blocked] }
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(view)
  const panel = mount(GoodsReceiptAcceptance, { props: { receipt: source }, global: { directives: { permission: {} } } })
  await flushPromises()
  const messages = panel.findAll('[data-test="conversion-error"]')
  expect(messages).toHaveLength(1)
  expect(messages[0]!.text()).toContain(other.toUpperCase())
  expect(messages[0]!.text()).not.toContain(partId)
  expect(messages[0]!.text()).toContain('撤回后按能除尽的边界重新判定，或作废该批')
  expect(panel.find('[data-test="apply"]').exists()).toBe(false)
  expect(panel.text()).toContain('等待库存收到检验决定')
  expect(validView({ ...view, lines: [view.lines[0], { ...blocked, conversionError: '未知' }] }, source)).toBe(false)
  expect(validView({ ...ready, lines: [{ ...ready.lines[0], conversionError: 'UNIT_NOT_EXACT' }] }, receipt)).toBe(false)
})

it('丙段库存已应用仍须独立说明缺少可用量证据', async () => {
  const stock = 'APPLIED'
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue({ ...ready, stock, lines: [{ ...ready.lines[0]!, stock }] })
  const panel = open()
  await flushPromises()
  expect(panel.text()).toContain('已应用')
  expect(panel.text()).toContain('库存限制或归属依据不完整')
  expect(panel.text()).toContain('未知')
})

it('丙段未知库存状态不能附带可用量，已证实的可用量按库存单位展示', async () => {
  const sample = (stock: string) => ({ ...ready, stock, available: '40.00000000', lines: [{ ...ready.lines[0]!, stock }] })
  expect(validView(sample('FUTURE_STATE'), receipt)).toBe(false)
  expect(validView(sample('RECEIVED'), receipt)).toBe(false)
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(sample('APPLIED'))
  const panel = open()
  await flushPromises()
  expect(panel.get('dl').text()).toContain('40.00000000 EA')
})

it('提交前已保存原键与正文，未回包即卸载再打开只能查原键，错回执不清档', async () => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(ready)
  const send = vi.spyOn(acceptanceApi, 'apply').mockImplementation(() => new Promise(() => {}))
  const first = open()
  await flushPromises()
  await first.get('[data-test="apply"]').trigger('click')
  await flushPromises()
  const saved = stored(id)!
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
  expect(stored(id)).toBeTruthy()
  await again.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  expect(stored(id)).toBeNull()
  expect(send).toHaveBeenCalledTimes(1)
  again.unmount()
})

it('明确回滚后同键重试，回包再次丢失禁止重发，换身份撤下原号且保留本人记录', async () => {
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
  const previous = actor()
  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(stored(id)).toBeNull()
  expect(panel.text()).not.toContain(send.mock.calls[0]![0].requestKey)
  expect(stored(id, previous)?.requestKey).toBe(send.mock.calls[0]![0].requestKey)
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
  const resolve = vi.spyOn(acceptanceApi, 'resolve').mockImplementation(r => registration(r))
  const send = vi.spyOn(acceptanceApi, 'apply')
    .mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    .mockRejectedValueOnce({ response: { status: 412, data: { message: 'GR_ACCEPTANCE_STALE' } } })
  const panel = open()
  await flushPromises()
  await panel.get('[data-test="apply"]').trigger('click')
  await flushPromises()
  await panel.get('[data-test="reset"]').trigger('click')
  await flushPromises()
  expect(resolve).toHaveBeenCalledTimes(1)
  await panel.get('[data-test="apply"]').trigger('click')
  await flushPromises()
  expect(send.mock.calls[1]![0].requestKey).not.toBe(send.mock.calls[0]![0].requestKey)
  expect(panel.text()).toContain('验收版本已变化')
  expect(panel.find('[data-test="recover"]').exists()).toBe(false)
  expect(stored(id)).toBeNull()
  panel.unmount()
})

it('换单后不能在新对象重发旧正文，旧回包不能清除未知记录', async () => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(ready)
  let resolve!: (result: AcceptanceResult) => void
  const send = vi.spyOn(acceptanceApi, 'apply').mockImplementation(() => new Promise(r => { resolve = r }))
  const panel = open()
  await flushPromises()
  await panel.get('[data-test="apply"]').trigger('click')
  await flushPromises()
  const original = send.mock.calls[0]![0]
  await panel.setProps({ receipt: { ...receipt, id: partId } })
  resolve(response(original))
  await flushPromises()
  expect(panel.find('[data-test="recover"]').exists()).toBe(false)
  expect(panel.find('[data-test="apply"]').exists()).toBe(false)
  expect(stored(id)).toEqual(original)
  expect(panel.text()).not.toContain('已取得验收原结果')
  panel.unmount()
})

// 以下沿用独立复核的日常场景。服务端样本与 WP07-07 隔离 HTTP 用例的字段一致。
const wireReceipt = wire.receipt as unknown as GrProviderView
const controls = { directives: { permission: {} }, stubs: { ElTable: true, ElTableColumn: true, ElButton: true, ElAlert: true } }
const openWire = () => mount(GoodsReceiptAcceptance, { props: { receipt: wireReceipt }, global: controls })
const openParent = () => mount(GoodsReceiptProviderPanel, { global: controls })
const rejection = (status: number, message: string, extra = {}) => ({ response: {
  status, headers: { 'cache-control': 'no-store' }, data: { code: status, message, ...extra } } })
const outage = rejection(503, 'OWNER_SCOPE_MAPPING_UNAVAILABLE', { registration: 'REJECTED_BEFORE_REGISTRATION' })
const missing = rejection(404, 'GR_ORIGINAL_NOT_FOUND')
const committed = async (request: AcceptanceIntent): Promise<AcceptanceResult> =>
  ({ ...wire.result, requestKey: request.requestKey, state: 'COMMITTED' })
const registration = async (request: AcceptanceIntent, result?: AcceptanceResult): Promise<AcceptanceRegistration> => ({
  requestKey: request.requestKey, receiptId: request.receiptId, tag: request.tag, heads: request.body.heads,
  registration: result ? 'REGISTERED' : 'NOT_REGISTERED', result: result ?? null })
async function click(panel: VueWrapper, selector: string) {
  await panel.get(selector).trigger('click')
  await flushPromises()
}
async function loseReply() {
  const read = vi.spyOn(acceptanceApi, 'read').mockResolvedValue(wire.ready)
  const post = vi.spyOn(acceptanceApi, 'apply').mockRejectedValueOnce(new Error('断线')).mockImplementation(committed)
  const panel = openWire()
  await flushPromises()
  await click(panel, '[data-test="apply"]')
  read.mockResolvedValue(wire.applied)
  expect(stored()).toEqual(post.mock.calls[0]![0])
  panel.unmount()
  return { post, original: post.mock.calls[0]![0] }
}

it('撤销写权后可重新确认，权限范围暂时算不出来时按原编号续办', async () => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(wire.ready)
  const post = vi.spyOn(acceptanceApi, 'apply').mockRejectedValueOnce(missing)
    .mockRejectedValueOnce(outage).mockImplementation(committed)
  const query = vi.spyOn(acceptanceApi, 'query').mockRejectedValue(missing)
  const panel = openWire()
  await flushPromises()
  await click(panel, '[data-test="apply"]')
  expect(panel.text()).toContain('找不到当前可读的原件')
  expect(stored()).toBeNull()
  await click(panel, 'header button')
  await click(panel, '[data-test="apply"]')
  expect(post).toHaveBeenCalledTimes(2)
  expect(post.mock.calls[0]![0].requestKey).not.toBe(post.mock.calls[1]![0].requestKey)
  const canContinue = panel.find('[data-test="retry"], [data-test="reset"], header button').exists()
  expect(canContinue, '权限范围在写前不可用，恢复后不应永远只能查询不存在的命令').toBe(true)
  expect(panel.text()).toContain('写入前已拒绝')
  expect(stored()).toEqual(post.mock.calls[1]![0])
  expect(panel.find('[data-test="reset"]').exists()).toBe(false)
  await click(panel, '[data-test="retry"]')
  expect(post.mock.calls[2]![0]).toEqual(post.mock.calls[1]![0])
  expect(query).not.toHaveBeenCalled()
  expect(stored()).toBeNull()
  expect(panel.text()).toContain('已取得验收原结果')
  panel.unmount()
})

it.each([
  ['没有写前拒绝答复的同码错误', rejection(503, 'OWNER_SCOPE_MAPPING_UNAVAILABLE')],
  ['其他暂时不可用', rejection(503, 'AUTHORITY_FENCE_UNAVAILABLE')],
  ['提交应答不明', rejection(503, 'GR_OUTCOME_UNKNOWN')],
  ['网关错误', rejection(502, '')],
  ['登录失效', rejection(401, '')],
])('%s 仍按结果未知保留原编号，单独查不到不能重试或换号', async (_, failure) => {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(wire.ready)
  const post = vi.spyOn(acceptanceApi, 'apply').mockRejectedValue(failure)
  vi.spyOn(acceptanceApi, 'query').mockRejectedValue(missing)
  const resolve = vi.spyOn(acceptanceApi, 'resolve').mockRejectedValue(missing)
  const panel = openWire()
  await flushPromises()
  await click(panel, '[data-test="apply"]')
  await click(panel, '[data-test="recover"]')
  expect(resolve).toHaveBeenCalledTimes(1)
  expect(panel.find('[data-test="retry"], [data-test="reset"], [data-test="apply"]').exists()).toBe(false)
  expect(panel.text()).toContain('验收结果待确认')
  expect(stored()).toEqual(post.mock.calls[0]![0])
  expect(post).toHaveBeenCalledTimes(1)
  panel.unmount()
})

it('查询时权限范围仍算不出来，说明原因并保留原编号，已确认未写入的请求仍可重试', async () => {
  const { original } = await loseReply()
  const query = vi.spyOn(acceptanceApi, 'query').mockRejectedValue(rejection(503, 'OWNER_SCOPE_MAPPING_UNAVAILABLE'))
  const resolve = vi.spyOn(acceptanceApi, 'resolve').mockImplementation(r => registration(r))
  const unknown = openWire()
  await flushPromises()
  expect(unknown.text()).toContain('权限范围暂时无法确认')
  expect(unknown.find('[data-test="retry"]').exists()).toBe(false)
  expect(stored()).toEqual(original)
  unknown.unmount()
  localStorage.setItem(slot(), JSON.stringify({ ...JSON.parse(localStorage.getItem(slot())!), state: 'ROLLED_BACK' }))
  const rejected = openWire()
  await flushPromises()
  expect(rejected.text()).toContain('原请求未写入')
  expect(rejected.find('[data-test="retry"]').exists()).toBe(true)
  expect(query).toHaveBeenCalledTimes(2)
  expect(resolve).not.toHaveBeenCalled()
  rejected.unmount()
})

it('断线后服务端确认没有登记才按原编号重试，重开页面须重新核对', async () => {
  const { post, original } = await loseReply()
  const query = vi.spyOn(acceptanceApi, 'query').mockRejectedValue(missing)
  const resolve = vi.spyOn(acceptanceApi, 'resolve').mockImplementationOnce(r => registration(r))
    .mockRejectedValueOnce(missing).mockImplementation(r => registration(r))
  const first = openWire()
  await flushPromises()
  expect(first.text()).toContain('没有登记')
  expect(first.find('[data-test="retry"]').exists()).toBe(true)
  expect(first.find('[data-test="reset"]').exists()).toBe(false)
  expect(stored()).toEqual(original)
  first.unmount()
  const second = openWire()
  await flushPromises()
  expect(second.find('[data-test="retry"]').exists()).toBe(false)
  await click(second, '[data-test="recover"]')
  await click(second, '[data-test="retry"]')
  expect(post.mock.calls[1]![0]).toEqual(original)
  expect(query).toHaveBeenCalledTimes(3)
  expect(resolve.mock.calls).toEqual([[original], [original], [original]])
  expect(stored()).toBeNull()
  expect(second.text()).toContain('90.00000000')
  second.unmount()
})

it('登记答复逐字段核对，缺项、错号、错正文或夹带矛盾结果均保留原编号', async () => {
  const request = { ...pending(), receiptId: wire.receipt.id, requestKey: wire.result.requestKey, tag: wire.ready.tag,
    body: { heads: wire.ready.heads }, applicationId: wire.ready.targetApplicationId }
  const absent = await registration(request)
  const found = await registration(request, await committed(request))
  expect(matchesRegistration(absent, request)).toBe(true)
  expect(matchesRegistration(found, request)).toBe(true)
  for (const reply of [absent, found]) {
    for (const field of ['requestKey', 'receiptId', 'tag', 'heads', 'registration']) {
      for (const bad of [null, undefined, '', partId])
        expect(matchesRegistration({ ...reply, [field]: bad }, request), field).toBe(false)
      const incomplete = { ...reply }
      Reflect.deleteProperty(incomplete, field)
      expect(matchesRegistration(incomplete, request), field).toBe(false)
    }
  }
  expect(matchesRegistration({ ...absent, result: found.result }, request)).toBe(false)
  expect(matchesRegistration({ ...found, result: null }, request)).toBe(false)
  for (const field of Object.keys(found.result!))
    expect(matchesRegistration({ ...found, result: { ...found.result, [field]: partId } }, request), field).toBe(false)

  const { original } = await loseReply()
  vi.spyOn(acceptanceApi, 'query').mockRejectedValue(missing)
  vi.spyOn(acceptanceApi, 'resolve').mockImplementation(async r => ({ ...await registration(r), heads: 'f'.repeat(64) }))
  const panel = openWire()
  await flushPromises()
  expect(panel.find('[data-test="retry"]').exists()).toBe(false)
  expect(panel.text()).toContain('不符')
  expect(stored()).toEqual(original)
  panel.unmount()
})

it('查回期间换身份，不再用新身份核对旧请求', async () => {
  await loseReply()
  let fail!: (reason: unknown) => void
  vi.spyOn(acceptanceApi, 'query').mockImplementation(() => new Promise((_, reject) => { fail = reject }))
  const resolve = vi.spyOn(acceptanceApi, 'resolve').mockImplementation(r => registration(r))
  const panel = openWire()
  await flushPromises()
  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  window.dispatchEvent(new Event(AUTH_EVENT))
  fail(missing)
  await flushPromises()
  expect(resolve).not.toHaveBeenCalled()
  expect(stored()).toBeNull()
  expect(panel.find('[data-test="retry"], [data-test="original"]').exists()).toBe(false)
  panel.unmount()
})

it('已登记后收到迟到的同槽冲突，刷新后只保留库存事实，不显示旧验收与订单量', async () => {
  const conflict: AcceptanceView = { ...wire.ready, projectedScope: '1', tag: wire.applied.tag,
    commercial: 'CONFLICT', targetApplicationId: null }
  vi.spyOn(acceptanceApi, 'read').mockResolvedValueOnce(wire.ready).mockResolvedValueOnce(wire.ready).mockResolvedValueOnce(wire.applied)
    .mockResolvedValueOnce(conflict)
  const post = vi.spyOn(acceptanceApi, 'apply').mockImplementation(committed)
  const panel = openWire()
  await flushPromises()
  await click(panel, '[data-test="apply"]')
  expect(panel.text()).toContain('90.00000000')
  await click(panel, 'header button')
  expect(panel.text()).toContain('原件冲突')
  expect(panel.text()).toContain('库存应用已应用')
  expect(panel.text()).not.toContain('90.000000')
  expect(panel.find('[data-test="apply"]').exists()).toBe(false)
  expect(post).toHaveBeenCalledTimes(1)
  expect(stored()).toBeNull()
  panel.unmount()
})

it('断线后按真实父面板空初值重开，查回后显示原单号和原结果，再按当前权限读取四项状态', async () => {
  const { post, original } = await loseReply()
  const read = vi.mocked(acceptanceApi.read)
  const reads = read.mock.calls.length
  const query = vi.spyOn(acceptanceApi, 'query').mockRejectedValueOnce(missing).mockImplementationOnce(committed)
  vi.spyOn(acceptanceApi, 'resolve').mockRejectedValue(missing)
  const parent = openParent()
  await flushPromises()
  expect(parent.find('[data-test="retry"]').exists()).toBe(false)
  expect(stored()).toEqual(original)
  await click(parent, '[data-test="recover"]')
  expect(query.mock.calls).toEqual([[original], [original]])
  expect(post).toHaveBeenCalledTimes(1)
  expect(stored()).toBeNull()
  const shown = parent.text().includes('已取得验收原结果') || parent.text().includes('90.00000000')
  expect(shown, '原键查回成功后，实际父面板应能看到确认或当前验收结果').toBe(true)
  const history = parent.get('[data-test="original"]').text()
  for (const value of [original.receiptId, original.requestKey, original.applicationId, '不代表当前有效量'])
    expect(history).toContain(value)
  // 只凭历史回执不得出现数量或四项状态。
  expect(read.mock.calls.length).toBe(reads)
  expect(parent.find('section.acceptance dl').exists()).toBe(false)
  expect(parent.text()).not.toContain('90.00000000')

  const lookup = vi.spyOn(grProviderApi, 'receipt').mockResolvedValue(wireReceipt)
  await click(parent, '[data-test="open"]')
  expect(lookup).toHaveBeenCalledWith(original.receiptId)
  expect(parent.get('section.acceptance dl').text()).toContain('已应用')
  expect(parent.text()).toContain('90.00000000')
  expect(parent.get('[data-test="original"]').text()).toContain(original.requestKey)
  parent.unmount()
})

it('没有载入收货单时重试被拒绝，原因和原单号仍可见', async () => {
  const { post, original } = await loseReply()
  vi.spyOn(acceptanceApi, 'query').mockRejectedValue(missing)
  const resolve = vi.spyOn(acceptanceApi, 'resolve').mockImplementation(r => registration(r))
  post.mockRejectedValueOnce(rejection(412, 'GR_ACCEPTANCE_STALE'))
  const parent = openParent()
  await flushPromises()
  await click(parent, '[data-test="retry"]')
  expect(resolve.mock.calls).toEqual([[original], [original]])
  expect(stored()).toBeNull()
  expect(parent.text()).toContain('验收版本已变化')
  expect(parent.get('[data-test="original"]').text()).toContain(original.receiptId)
  expect(parent.get('[data-test="original"]').text()).not.toContain('已提交')
  parent.unmount()
})

// 首次核对只能看到当时的登记。原发送可能尚未进入写事务。
it('断线重开时仍未登记，原请求稍后提交，同号重试先遇范围故障再遇撤权，恢复后仍应能查回', async () => {
  const read = vi.spyOn(acceptanceApi, 'read').mockResolvedValue(wire.ready)
  let finish!: (value: AcceptanceResult) => void
  const post = vi.spyOn(acceptanceApi, 'apply').mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    .mockRejectedValueOnce(outage).mockRejectedValueOnce(missing)
  const query = vi.spyOn(acceptanceApi, 'query').mockRejectedValueOnce(missing).mockImplementation(committed)
  vi.spyOn(acceptanceApi, 'resolve').mockImplementation(r => registration(r))
  const first = openWire()
  await flushPromises()
  await click(first, '[data-test="apply"]')
  const original = post.mock.calls[0]![0]
  expect(stored()).toEqual(original)
  first.unmount()
  const again = openWire()
  try {
    await flushPromises()
    expect(again.text()).toContain('没有登记')
    read.mockResolvedValue(wire.applied)
    finish(await committed(original))
    await flushPromises()
    await click(again, '[data-test="retry"]')
    expect(again.text()).toContain('写入前已拒绝')
    expect(again.find('[data-test="reset"], [data-test="end"]').exists()).toBe(false)
    expect(stored()).toEqual(original)
    await click(again, '[data-test="retry"]')
    expect(post.mock.calls).toEqual([[original], [original], [original]])
    expect(stored(), '同号可能已由前次请求提交，撤权的 404 不能清除原编号').toEqual(original)
    expect(again.text()).toContain('权限恢复后')
    expect(again.find('header button, [data-test="retry"], [data-test="end"]').exists()).toBe(false)
    await click(again, '[data-test="recover"]')
    expect(query.mock.calls).toEqual([[original], [original]])
    expect(again.get('[data-test="original"]').text()).toContain(original.applicationId)
    expect(stored()).toBeNull()
  } finally { again.unmount() }
})

const rollback = rejection(503, 'TECHNICAL_RETRY')
const stale = rejection(412, 'GR_ACCEPTANCE_STALE')
const attempts = ['首次', '重试'] as const
type Attempt = typeof attempts[number]

// 重试一律先模拟断线，完成一次只读核对。后续不得复用这次“未登记”。
async function arrange(attempt: Attempt) {
  vi.spyOn(acceptanceApi, 'read').mockResolvedValue(wire.ready)
  const post = vi.spyOn(acceptanceApi, 'apply').mockImplementation(committed)
  const query = vi.spyOn(acceptanceApi, 'query').mockRejectedValue(missing)
  const resolve = vi.spyOn(acceptanceApi, 'resolve').mockRejectedValue(missing)
  const panel = openWire()
  await flushPromises()
  if (attempt === '重试') {
    post.mockRejectedValueOnce(new Error('断线'))
    resolve.mockImplementationOnce(r => registration(r))
    await click(panel, '[data-test="apply"]')
    await click(panel, '[data-test="recover"]')
  }
  const send = () => click(panel, attempt === '首次' ? '[data-test="apply"]' : '[data-test="retry"]')
  return { panel, post, query, resolve, send }
}

function expectLookup(panel: VueWrapper, original: AcceptanceIntent) {
  expect(stored(original.receiptId)).toEqual(original)
  expect(panel.find('[data-test="recover"]').exists()).toBe(true)
  expect(panel.find('header button, [data-test="apply"], [data-test="reset"], [data-test="retry"], [data-test="end"], [data-test="original"]').exists()).toBe(false)
}

for (const attempt of attempts) {
  it.each([
    ['请求错误', rejection(400, 'GR_REQUEST_INVALID')], ['撤权', missing],
    ['异体冲突', rejection(409, 'GR_ACCEPTANCE_CONFLICT')], ['前驱缺口', rejection(409, 'GR_GAP')],
    ['来源变化', rejection(409, 'GR_REASSESS')], ['版本过期', stale],
    ['专业决定失效', rejection(422, 'IQC_CURRENT_BLOCKED')],
  ] as const)(attempt + '明确拒绝 %s，重试不可凭旧核对清号', async (_, failure) => {
    const { panel, post, query, send } = await arrange(attempt)
    post.mockRejectedValueOnce(failure)
    await send()
    const original = post.mock.calls[0]![0]
    if (attempt === '首次') {
      expect(stored()).toBeNull()
      expect(panel.find('[data-test="recover"]').exists()).toBe(false)
      await click(panel, 'header button')
      await click(panel, '[data-test="apply"]')
      expect(post.mock.calls[1]![0].requestKey).not.toBe(original.requestKey)
    } else {
      expectLookup(panel, original)
      query.mockImplementationOnce(committed)
      await click(panel, '[data-test="recover"]')
    }
    expect(panel.get('[data-test="original"]').text()).toContain(original.applicationId)
    expect(stored()).toBeNull()
    panel.unmount()
  })

  it.each([
    ['断线', new Error('断线')], ['超时', new Error('超时')], ['登录失效', rejection(401, '')],
    ['禁止访问', rejection(403, '')], ['无业务码', rejection(404, '')], ['网关故障', rejection(502, '')],
    ['结果未知', rejection(503, 'GR_OUTCOME_UNKNOWN')], ['无写前标记', rejection(503, 'OWNER_SCOPE_MAPPING_UNAVAILABLE')],
  ] as const)(attempt + '结论未明 %s，查询及核对前只留原号', async (_, failure) => {
    const { panel, post, resolve, send } = await arrange(attempt)
    post.mockRejectedValueOnce(failure)
    await send()
    const original = post.mock.calls[0]![0]
    expectLookup(panel, original)
    resolve.mockImplementationOnce(async r => registration(r, await committed(r)))
    await click(panel, '[data-test="recover"]')
    expect(panel.get('[data-test="original"]').text()).toContain(original.requestKey)
    expect(stored()).toBeNull()
    panel.unmount()
  })

  it.each([['写前拒绝', outage], ['事务回滚', rollback]] as const)(
    attempt + '%s 只证明本次未写入，重试不能直接放弃', async (_, failure) => {
      const { panel, post, send } = await arrange(attempt)
      post.mockRejectedValueOnce(failure)
      await send()
      const original = post.mock.calls[0]![0]
      expect(panel.find('[data-test="reset"]').exists()).toBe(attempt === '首次' && failure === rollback)
      expect(panel.find('[data-test="end"]').exists()).toBe(false)
      expect(stored()?.requestKey).toBe(original.requestKey)
      await click(panel, '[data-test="retry"]')
      expect(post.mock.calls.at(-1)).toEqual([original])
      expect(panel.get('[data-test="original"]').text()).toContain(original.requestKey)
      expect(stored()).toBeNull()
      panel.unmount()
    })

  it.each(['直回', '查询', '核对'] as const)(attempt + '%s 错回执不清号，重新查询取得历史', async path => {
    const { panel, post, query, resolve, send } = await arrange(attempt)
    const wrong = async (r: AcceptanceIntent) => ({ ...await committed(r), tag })
    if (path === '直回') post.mockImplementationOnce(wrong)
    else post.mockRejectedValueOnce(new Error('断线'))
    await send()
    const original = post.mock.calls[0]![0]
    if (path === '查询') query.mockImplementationOnce(wrong)
    if (path === '核对') resolve.mockImplementationOnce(async r => registration(r, await wrong(r)))
    if (path !== '直回') await click(panel, '[data-test="recover"]')
    expectLookup(panel, original)
    query.mockImplementationOnce(committed)
    await click(panel, '[data-test="recover"]')
    expect(panel.get('[data-test="original"]').text()).toContain(original.requestKey)
    expect(stored()).toBeNull()
    panel.unmount()
  })

  it.each([
    ['查询范围异常', rejection(503, 'OWNER_SCOPE_MAPPING_UNAVAILABLE')], ['不可读', missing],
    ['冲突', rejection(409, 'GR_ACCEPTANCE_CONFLICT')], ['暂时失败', rollback], ['断网', new Error('断网')],
  ] as const)(attempt + '后核对失败 %s，不给换号或重发出口', async (reason, failure) => {
    const { panel, post, query, resolve, send } = await arrange(attempt)
    post.mockRejectedValueOnce(new Error('回包丢失'))
    await send()
    const original = post.mock.calls[0]![0]
    if (reason === '查询范围异常') query.mockRejectedValueOnce(failure)
    else resolve.mockRejectedValueOnce(failure)
    await click(panel, '[data-test="recover"]')
    expectLookup(panel, original)
    resolve.mockImplementationOnce(r => registration(r))
    await click(panel, '[data-test="recover"]')
    expect(panel.find('[data-test="retry"]').exists()).toBe(true)
    expect(panel.find('[data-test="end"]').exists()).toBe(true)
    expect(stored()).toEqual(original)
    panel.unmount()
  })

  it.each(['换单', '卸载', '换身份'] as const)(attempt + '后核对在途时%s，迟到的已登记回执不得串单', async change => {
    const { panel, post, query, resolve, send } = await arrange(attempt)
    post.mockRejectedValueOnce(new Error('回包丢失'))
    await send()
    const original = post.mock.calls[0]![0]
    expect(stored()).toMatchObject({ sent: true, state: 'UNKNOWN' })
    let finish!: (reply: AcceptanceRegistration) => void
    resolve.mockImplementationOnce(() => new Promise(done => { finish = done }))
    await click(panel, '[data-test="recover"]')
    if (change === '卸载') panel.unmount()
    else if (change === '换单') await panel.setProps({ receipt })
    else {
      localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
      window.dispatchEvent(new Event(AUTH_EVENT))
    }
    finish(await registration(original, await committed(original)))
    await flushPromises()
    if (change === '换身份') {
      expect(stored()).toBeNull()
      expect(panel.find('[data-test="original"]').exists()).toBe(false)
      panel.unmount()
      return
    }
    expect(stored()).toEqual(original)
    query.mockImplementationOnce(committed)
    if (change === '换单') {
      expect(panel.text()).toContain('请返回原收货单')
      expect(panel.find('[data-test="original"], [data-test="apply"], [data-test="retry"]').exists()).toBe(false)
      await panel.setProps({ receipt: wireReceipt })
    }
    const again = change === '卸载' ? openWire() : panel
    await flushPromises()
    expect(again.get('[data-test="original"]').text()).toContain(original.requestKey)
    expect(stored()).toBeNull()
    expect(post).toHaveBeenCalledTimes(attempt === '首次' ? 1 : 2)
    again.unmount()
  })

  it(attempt + '后损坏的存档不清除、不重发', async () => {
    const { panel, post, query, send } = await arrange(attempt)
    post.mockRejectedValueOnce(new Error('断线'))
    await send()
    panel.unmount()
    const raw = JSON.stringify({ ...JSON.parse(localStorage.getItem(slot())!), tag })
    localStorage.setItem(slot(), raw)
    const again = openWire()
    await flushPromises()
    expect(again.text()).toContain('记录损坏')
    expect(localStorage.getItem(slot())).toBe(raw)
    expect(query).toHaveBeenCalledTimes(attempt === '首次' ? 0 : 1)
    expect(post).toHaveBeenCalledTimes(attempt === '首次' ? 1 : 2)
    again.unmount()
  })
}

it.each(['未登记', '已登记', '核对断线', '核对错标', '离线'] as const)('重试版本过期后重新核对 %s', async outcome => {
  const { panel, post, resolve, send } = await arrange('重试')
  const original = post.mock.calls[0]![0]
  post.mockRejectedValueOnce(stale)
  if (outcome === '核对断线') resolve.mockRejectedValueOnce(new Error('断线'))
  else resolve.mockImplementationOnce(async r => {
    const reply = await registration(r, outcome === '已登记' ? await committed(r) : undefined)
    if (outcome === '核对错标') reply.tag = tag
    return reply
  })
  if (outcome === '离线') vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  await send()
  if (outcome === '未登记') {
    expect(resolve).toHaveBeenCalledTimes(2)
    expect(stored()).toBeNull()
    expect(panel.text()).toContain('验收版本已变化')
    await click(panel, 'header button')
    await click(panel, '[data-test="apply"]')
    expect(post.mock.calls[2]![0].requestKey).not.toBe(original.requestKey)
  } else if (outcome === '已登记') {
    expect(panel.get('[data-test="original"]').text()).toContain(original.requestKey)
    expect(stored()).toBeNull()
  } else expectLookup(panel, original)
  panel.unmount()
})

it.each(['撤权', '回滚'] as const)('同号重试%s后，重开及换单不能恢复旧的结束资格', async failure => {
  const { panel, post, resolve, send } = await arrange('重试')
  const original = post.mock.calls[0]![0]
  post.mockRejectedValueOnce(failure === '撤权' ? missing : rollback)
  await send()
  expect(panel.find('[data-test="reset"], [data-test="end"]').exists()).toBe(false)
  resolve.mockImplementationOnce(r => registration(r))
  await click(panel, '[data-test="recover"]')
  expect(panel.find('[data-test="end"]').exists()).toBe(true)
  panel.unmount()
  const again = openWire()
  await flushPromises()
  expectLookup(again, original)
  vi.mocked(acceptanceApi.read).mockResolvedValueOnce(ready)
  await again.setProps({ receipt })
  await flushPromises()
  expect(again.find('dl').exists()).toBe(true)
  expect(again.find('[data-test="apply"], [data-test="end"]').exists()).toBe(false)
  resolve.mockImplementationOnce(r => registration(r))
  await again.setProps({ receipt: wireReceipt })
  await flushPromises()
  post.mockRejectedValueOnce(missing)
  await click(again, '[data-test="retry"]')
  expectLookup(again, original)
  again.unmount()
})

it.each(['取消', '离线', '断网', '不可读', '核对错标', '已登记', '换单', '换身份', '应答时离线', '未登记'] as const)(
  '确认结束时再核对原请求 %s', async outcome => {
    const { panel, post, query, resolve } = await arrange('重试')
    const original = post.mock.calls[0]![0]
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(outcome !== '取消')
    const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(outcome !== '离线')
    let finish: ((reply: AcceptanceRegistration) => void) | undefined
    if (outcome === '断网') resolve.mockRejectedValueOnce(new Error('断网'))
    else if (outcome !== '不可读') resolve.mockImplementationOnce(() => new Promise(done => { finish = done }))
    await click(panel, '[data-test="end"]')
    if (outcome === '取消' || outcome === '离线') {
      expect(resolve).toHaveBeenCalledTimes(1)
      expect(stored()).toEqual(original)
      panel.unmount()
      return
    }
    expect(confirm).toHaveBeenCalledTimes(1)
    expect(resolve.mock.calls).toEqual([[original], [original]])
    if (outcome === '换单') await panel.setProps({ receipt })
    if (outcome === '换身份') {
      localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
      window.dispatchEvent(new Event(AUTH_EVENT))
      sessionStorage.setItem(storage, JSON.stringify(pending()))
    }
    if (outcome === '应答时离线') online.mockReturnValue(false)
    if (finish) {
      const reply = await registration(original, outcome === '已登记' ? await committed(original) : undefined)
      if (outcome === '核对错标') reply.tag = tag
      finish(reply)
      await flushPromises()
    }
    if (outcome === '未登记') {
      expect(stored()).toBeNull()
      expect(panel.find('[data-test="apply"]').exists()).toBe(true)
    } else if (outcome === '换身份') {
      expect(sessionStorage.getItem(storage)).toBeNull()
      expect(stored(id)).toEqual({ ...pending(), sent: true })
      expect(stored(original.receiptId, JSON.parse(original.stamp)[0])?.requestKey).toBe(original.requestKey)
    } else if (outcome === '换单') expect(stored()).toEqual(original)
    else {
      expectLookup(panel, original)
      query.mockImplementationOnce(committed)
      await click(panel, '[data-test="recover"]')
      expect(panel.get('[data-test="original"]').text()).toContain(original.requestKey)
    }
    expect(post).toHaveBeenCalledTimes(1)
    panel.unmount()
  })

it.each(['UNKNOWN', 'ROLLED_BACK'] as const)('旧版存档 %s 无发送标记，重试遇撤权仍保留', async state => {
  const original = { ...pending(), state }
  sessionStorage.setItem(storage, JSON.stringify(original))
  vi.spyOn(acceptanceApi, 'query').mockRejectedValue(missing)
  vi.spyOn(acceptanceApi, 'resolve').mockImplementationOnce(r => registration(r))
  vi.spyOn(acceptanceApi, 'apply').mockRejectedValueOnce(missing)
  const panel = open()
  await flushPromises()
  expect(panel.find('[data-test="reset"]').exists()).toBe(false)
  await click(panel, '[data-test="retry"]')
  expectLookup(panel, { ...original, sent: true, state: 'UNKNOWN' })
  expect(sessionStorage.getItem(storage)).toBeNull()
  panel.unmount()
})

it('关闭窗口结束会话，同一身份新开窗口先查回原号，不能直接重新应用', async () => {
  const { panel, post, query, send } = await arrange('首次')
  post.mockRejectedValueOnce(new Error('回包丢失'))
  await send()
  const original = post.mock.calls[0]![0]
  panel.unmount()
  sessionStorage.clear()
  expect(identityStamp()).toBe(original.stamp)
  const again = openWire()
  try {
    await flushPromises()
    expect(query.mock.calls).toEqual([[original]])
    expect(again.find('[data-test="recover"]').exists()).toBe(true)
    expect(again.find('[data-test="apply"], [data-test="retry"]').exists()).toBe(false)
    query.mockImplementationOnce(committed)
    await click(again, '[data-test="recover"]')
    expect(again.get('[data-test="original"]').text()).toContain(original.applicationId)
    expect(post).toHaveBeenCalledTimes(1)
  } finally { again.unmount() }
})

it('结束核对期间换人，新人也断线，原操作员再登录仍可查回自己的原号', async () => {
  const { panel, post, resolve, query } = await arrange('重试')
  const original = post.mock.calls[0]![0]
  const epoch = localStorage.getItem(AUTH_EPOCH)!
  vi.spyOn(window, 'confirm').mockReturnValue(true)
  let finish!: (reply: AcceptanceRegistration) => void
  resolve.mockImplementationOnce(() => new Promise(done => { finish = done }))
  await click(panel, '[data-test="end"]')
  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(panel.text()).not.toContain(original.requestKey)
  expect(panel.find('[data-test="recover"], [data-test="retry"], [data-test="end"]').exists()).toBe(false)
  post.mockRejectedValueOnce(new Error('断线'))
  await click(panel, 'header button')
  await click(panel, '[data-test="apply"]')
  const next = post.mock.calls[1]![0]
  expect(next.requestKey).not.toBe(original.requestKey)
  finish(await registration(original))
  await flushPromises()
  expect(panel.text()).toContain(next.requestKey)
  panel.unmount()
  localStorage.setItem(AUTH_EPOCH, epoch)
  const again = openWire()
  try {
    await flushPromises()
    expect(again.text()).toContain(original.requestKey)
    expect(again.text()).not.toContain(next.requestKey)
    expect(query.mock.calls).toEqual([[original], [original]])
    expect(post).toHaveBeenCalledTimes(2)
  } finally { again.unmount() }
})

function changeIdentity() {
  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  window.dispatchEvent(new Event(AUTH_EVENT))
}
function syncTab(key = slot()) {
  window.dispatchEvent(new StorageEvent('storage', { key, newValue: localStorage.getItem(key), storageArea: localStorage }))
}

it('同名跨租户、同租户换人均不展示原号，本人新登录代次重新绑定后只能先查', async () => {
  const scope = vi.mocked(grProviderApi.scope)
  scope.mockResolvedValue({ tenantId: tenant, actorId: id })
  const { panel, post, query, send } = await arrange('首次')
  post.mockRejectedValueOnce(new Error('断线'))
  await send()
  const original = post.mock.calls[0]![0]
  const raw = localStorage.getItem(slot(wire.receipt.id, id))!
  expect(Object.keys(JSON.parse(raw)).sort()).toEqual(
    ['applicationId', 'body', 'receiptId', 'requestKey', 'revision', 'sent', 'state', 'tag'])
  for (const other of [{ tenantId: id, actorId: id }, { tenantId: tenant, actorId: target }]) {
    scope.mockResolvedValue(other)
    changeIdentity()
    await flushPromises()
    expect(panel.text()).not.toContain(original.requestKey)
    expect(panel.find('[data-test="recover"], [data-test="retry"]').exists()).toBe(false)
    expect(query).not.toHaveBeenCalled()
  }
  scope.mockResolvedValue({ tenantId: tenant.toUpperCase(), actorId: id.toUpperCase() })
  changeIdentity()
  await flushPromises()
  expect(identityStamp()).not.toBe(original.stamp)
  expect(query.mock.calls).toEqual([[{ ...original, stamp: identityStamp() }]])
  expect(panel.text()).toContain(original.requestKey)
  expect(post).toHaveBeenCalledTimes(1)
  expect(localStorage.getItem(slot(wire.receipt.id, id))).toBe(raw)
  panel.unmount()
})

it.each(['查回', '确认结束'] as const)('两个标签页同时操作只发送一次，另一页%s后同步撤下原号', async outcome => {
  const { panel, post, query, resolve, send } = await arrange('首次')
  const other = openWire()
  await flushPromises()
  post.mockRejectedValueOnce(new Error('断线'))
  await Promise.all([send(), click(other, '[data-test="apply"]')])
  expect(post).toHaveBeenCalledTimes(1)
  const original = post.mock.calls[0]![0]
  syncTab()
  await flushPromises()
  for (const w of [panel, other]) expectLookup(w, original)
  if (outcome === '查回') {
    query.mockImplementationOnce(committed)
    await click(other, '[data-test="recover"]')
  } else {
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    resolve.mockImplementation(r => registration(r))
    await click(other, '[data-test="recover"]')
    await click(other, '[data-test="end"]')
    expect(resolve).toHaveBeenCalledTimes(2)
  }
  expect(stored()).toBeNull()
  syncTab()
  await flushPromises()
  expect(panel.find('[data-test="recover"], [data-test="retry"]').exists()).toBe(false)
  expect(panel.text()).not.toContain(original.requestKey)
  expect(post).toHaveBeenCalledTimes(1)
  panel.unmount()
  other.unmount()
})

it('另一页已重试相同正文，旧未登记结论不能再重试或结束，旧查询不能清新记录', async () => {
  const { panel, post, resolve, query } = await arrange('重试')
  resolve.mockImplementation(r => registration(r))
  const other = openWire()
  await flushPromises()
  const before = localStorage.getItem(slot())
  post.mockRejectedValueOnce(new Error('断线'))
  await click(panel, '[data-test="retry"]')
  const after = localStorage.getItem(slot())
  expect(after).not.toBe(before)
  await click(other, '[data-test="retry"]')
  expect(post).toHaveBeenCalledTimes(2)
  syncTab()
  await flushPromises()
  expectLookup(other, post.mock.calls[0]![0])
  let finish!: (value: AcceptanceResult) => void
  query.mockImplementationOnce(() => new Promise(done => { finish = done }))
  await click(other, '[data-test="recover"]')
  await click(panel, '[data-test="recover"]')
  post.mockRejectedValueOnce(new Error('第二次断线'))
  await click(panel, '[data-test="retry"]')
  finish(await committed(post.mock.calls[0]![0]))
  await flushPromises()
  expect(other.find('[data-test="original"]').exists()).toBe(false)
  expect(stored()).toEqual(post.mock.calls[0]![0])
  panel.unmount()
  other.unmount()
})

it('本机保存失败不发请求，重新取得身份之前不能采用原件', async () => {
  const { panel, post, send } = await arrange('首次')
  const write = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new DOMException('空间不足') })
  await send()
  expect(post).not.toHaveBeenCalled()
  expect(panel.text()).toContain('保存')
  expect(panel.text()).toContain('浏览器存储')
  expect(panel.text()).not.toContain('页面锁')
  write.mockRestore()
  panel.unmount()
  vi.mocked(grProviderApi.scope).mockRejectedValueOnce(missing)
  const again = openWire()
  await flushPromises()
  expect(again.find('[data-test="apply"]').exists()).toBe(false)
  await click(again, 'header button')
  expect(again.find('[data-test="apply"]').exists()).toBe(true)
  again.unmount()
})

it('两个窗口各自打开一单，按收货单分别保存，查回一单不动另一单', async () => {
  const { panel, post, send, query } = await arrange('首次')
  vi.mocked(acceptanceApi.read).mockImplementation(async receiptId => receiptId === id ? ready : wire.ready)
  const other = open()
  await flushPromises()
  post.mockRejectedValue(new Error('断线'))
  await Promise.all([send(), click(other, '[data-test="apply"]')])
  const a = post.mock.calls.find(([r]) => r.receiptId === wire.receipt.id)![0]
  const b = post.mock.calls.find(([r]) => r.receiptId === id)![0]
  expectLookup(panel, a)
  expectLookup(other, b)
  other.unmount()
  const reopened = open()
  await flushPromises()
  expect(query.mock.calls).toEqual([[b]])
  query.mockResolvedValueOnce(response(b))
  await click(reopened, '[data-test="recover"]')
  syncTab(slot(id))
  await flushPromises()
  expect(stored(id)).toBeNull()
  expectLookup(panel, a)
  expect(post).toHaveBeenCalledTimes(2)
  panel.unmount()
  reopened.unmount()
})

it('旧身份的取数迟到不读前人的存档，换回本人后仍可恢复', async () => {
  const { original } = await loseReply()
  const first = actor()
  let complete!: (scope: { tenantId: string; actorId: string }) => void
  vi.mocked(grProviderApi.scope).mockImplementationOnce(() => new Promise(done => { complete = done }))
  const query = vi.spyOn(acceptanceApi, 'query').mockRejectedValue(new Error('断线'))
  const panel = openWire()
  changeIdentity()
  await flushPromises()
  complete({ tenantId: tenant, actorId: first })
  await flushPromises()
  expect(query).not.toHaveBeenCalled()
  expect(panel.text()).not.toContain(original.requestKey)
  vi.mocked(grProviderApi.scope).mockResolvedValue({ tenantId: tenant, actorId: first })
  changeIdentity()
  await flushPromises()
  expect(panel.text()).toContain(original.requestKey)
  expect(query).toHaveBeenCalledTimes(1)
  panel.unmount()
})

it('旧标签页的另一编号不覆盖本人已有记录，异身份也不迁移旧档', async () => {
  const { original } = await loseReply()
  const legacy = JSON.stringify({ ...original, requestKey: crypto.randomUUID() })
  sessionStorage.setItem(storage, legacy)
  const query = vi.spyOn(acceptanceApi, 'query').mockRejectedValue(new Error('断线'))
  const panel = openWire()
  await flushPromises()
  expectLookup(panel, original)
  expect(sessionStorage.getItem(storage)).toBe(legacy)
  changeIdentity()
  await flushPromises()
  expect(query.mock.calls).toEqual([[original]])
  expect(sessionStorage.getItem(storage)).toBe(legacy)
  expect(stored()).toBeNull()
  expect(panel.text()).not.toContain(original.requestKey)
  panel.unmount()
})

it('两页先后点同一份决定，前页已经成功而后页尚未处理存储通知，不应换号再发', async () => {
  const { panel, post, send } = await arrange('首次')
  const other = openWire()
  await flushPromises()
  const read = vi.mocked(acceptanceApi.read)
  expect(read).toHaveBeenCalledTimes(2)
  post.mockImplementation(async request => {
    read.mockResolvedValue(wire.applied)
    return committed(request)
  })
  await send()
  expect(panel.find('[data-test="original"]').exists()).toBe(true)
  expect(stored()).toBeNull()
  expect(post).toHaveBeenCalledTimes(1)
  // 第一页已经清号，第二页仍持有旧按钮，尚未收到存储通知。
  await click(other, '[data-test="apply"]')
  expect(post).toHaveBeenCalledTimes(1)
  expect(other.get('[role="status"]').text()).toContain('已在其他窗口处理')
  expect(other.get('dl').text()).toContain('收货验收已应用')
  expect(other.find('[data-test="apply"]').exists()).toBe(false)
  syncTab()
  await flushPromises()
  expect(other.find('[data-test="apply"]').exists()).toBe(false)
  expect(post).toHaveBeenCalledTimes(1)
  expect(other.get('[role="status"]').text()).toContain('已在其他窗口处理')
})

it.each([
  ['目标', { targetApplicationId: crypto.randomUUID() }],
  ['强标签', { tag: wire.ready.tag.replace(/[a-f0-9]{64}/, 'd'.repeat(64)) }],
  ['正文', { heads: 'e'.repeat(64) }],
] as const)('锁内重读发现%s变化，更新视图，须本人再次确认才应用新决定', async (_, patch) => {
  const { panel, post, send } = await arrange('首次')
  const next = { ...wire.ready, ...patch }
  vi.mocked(acceptanceApi.read).mockResolvedValue(next)
  await send()
  expect(post).not.toHaveBeenCalled()
  expect(stored()).toBeNull()
  expect(panel.get('[role="status"]').text()).toContain('已在其他窗口处理')
  await send()
  expect(post).toHaveBeenCalledTimes(1)
  expect(post.mock.calls[0]![0]).toMatchObject({ applicationId: next.targetApplicationId, tag: next.tag, body: { heads: next.heads } })
})

it.each(['断线', '错单标签', '缺正文'] as const)('锁内重读%s时不发送，刷新成功后可重新确认', async failure => {
  const { panel, post, send } = await arrange('首次')
  const read = vi.mocked(acceptanceApi.read)
  if (failure === '断线') read.mockRejectedValueOnce(new Error('断线'))
  else read.mockResolvedValueOnce({ ...wire.ready, ...(failure === '错单标签' ? { tag } : { heads: '' }) })
  await send()
  expect(post).not.toHaveBeenCalled()
  expect(stored()).toBeNull()
  expect(panel.get('[role="status"]').text()).toContain('刷新')
  expect(panel.find('[data-test="apply"]').exists()).toBe(false)
  await click(panel, 'header button')
  await send()
  expect(post).toHaveBeenCalledTimes(1)
})

it('锁内重读期间出现其他窗口的未决存档，保留原号并停止新请求', async () => {
  const { panel, post, send } = await arrange('首次')
  const saved = { ...pending(), receiptId: wire.receipt.id, tag: wire.ready.tag, applicationId: wire.ready.targetApplicationId,
    body: { heads: wire.ready.heads }, sent: true as const }
  vi.mocked(acceptanceApi.read).mockImplementationOnce(async () => {
    const { stamp, ...record } = saved
    localStorage.setItem(slot(), JSON.stringify({ ...record, revision: crypto.randomUUID() }))
    return wire.ready
  })
  await send()
  expect(post).not.toHaveBeenCalled()
  expectLookup(panel, saved)
})

it('锁内重读未返回时另一页不能抢发，换单后丢弃迟到的可应用结果', async () => {
  const { panel, post, send } = await arrange('首次')
  const other = openWire()
  await flushPromises()
  let finish!: (view: AcceptanceView) => void
  vi.mocked(acceptanceApi.read).mockImplementationOnce(() => new Promise(done => { finish = done }))
  await send()
  await click(other, '[data-test="apply"]')
  expect(post).not.toHaveBeenCalled()
  expect(other.text()).toContain('其他窗口正在处理')
  await panel.setProps({ receipt: undefined })
  finish(wire.ready)
  await flushPromises()
  expect(post).not.toHaveBeenCalled()
  expect(stored()).toBeNull()
})

it('锁内重读只约束新编号，重试仍按原编号和原正文发送', async () => {
  const { post, send } = await arrange('重试')
  const read = vi.mocked(acceptanceApi.read).mockClear().mockRejectedValue(new Error('断线'))
  post.mockRejectedValueOnce(new Error('断线'))
  await send()
  expect(read).not.toHaveBeenCalled()
  expect(post).toHaveBeenCalledTimes(2)
  expect(post.mock.calls[1]).toEqual(post.mock.calls[0])
})

it.each(['缺少接口', '拒绝取锁'] as const)('页面锁不可用（%s）时首次不发，并提示恢复条件', async cause => {
  const { panel, post, send } = await arrange('首次')
  if (cause === '缺少接口') Reflect.deleteProperty(navigator, 'locks')
  else vi.spyOn(navigator.locks, 'request').mockRejectedValueOnce(new DOMException('拒绝取锁', 'SecurityError'))
  await send()
  expect(post).not.toHaveBeenCalled()
  expect(stored()).toBeNull()
  const status = panel.get('[role="status"]').text()
  for (const text of ['页面锁', '未发送', '支持', '安全连接', '重新打开']) expect(status).toContain(text)
  expect(status).not.toContain('存储')
})

it.each(['直接查回', '核对已登记'] as const)('页面锁不可用时%s仍显示匹配结果，保留编号直至恢复', async path => {
  const { panel, post, send, query, resolve } = await arrange('首次')
  post.mockRejectedValueOnce(new Error('回包丢失'))
  await send()
  const raw = localStorage.getItem(slot())
  const original = post.mock.calls[0]![0]
  const service = navigator.locks
  Reflect.deleteProperty(navigator, 'locks')
  query.mockRejectedValueOnce(new Error('断线'))
  await click(panel, '[data-test="recover"]')
  expect(panel.text()).toContain('验收结果待确认')
  if (path === '直接查回') query.mockImplementationOnce(committed)
  else resolve.mockImplementationOnce(async r => registration(r, await committed(r)))
  await click(panel, '[data-test="recover"]')
  expect(localStorage.getItem(slot())).toBe(raw)
  expect(panel.get('[data-test="original"]').text()).toContain(original.applicationId)
  expect(panel.text()).not.toContain('待确认')
  expect(panel.find('[data-test="retry"], [data-test="end"], [data-test="reset"], [data-test="apply"]').exists()).toBe(false)
  for (const text of ['已提交', '页面锁', '保留原编号', '支持', '安全连接', '重新打开']) expect(panel.get('[role="status"]').text()).toContain(text)
  Object.defineProperty(navigator, 'locks', { configurable: true, value: service })
  panel.unmount()
  query.mockImplementationOnce(committed)
  const again = openWire()
  await flushPromises()
  expect(again.get('[data-test="original"]').text()).toContain(original.requestKey)
  expect(stored()).toBeNull()
  expect(post).toHaveBeenCalledTimes(1)
})

it('提交已落库但回包滞留，另一页显示已查回的回执并在锁释放后收尾', async () => {
  let applied = false
  vi.spyOn(acceptanceApi, 'read').mockImplementation(async () => applied ? wire.applied : wire.ready)
  let lose!: () => void
  const post = vi.spyOn(acceptanceApi, 'apply').mockImplementation(() => new Promise((_, reject) => {
    applied = true
    lose = () => reject(new Error('回包超时'))
  }))
  const query = vi.spyOn(acceptanceApi, 'query').mockImplementation(committed)
  const first = openWire()
  await flushPromises()
  await click(first, '[data-test="apply"]')
  const saved = stored()!
  const raw = localStorage.getItem(slot())
  expect(post).toHaveBeenCalledTimes(1)
  const second = openWire()
  await flushPromises()
  expect(query.mock.calls).toEqual([[saved]])
  expect(localStorage.getItem(slot())).toBe(raw)
  const shown = second.find('[data-test="original"]').exists()
  const message = second.get('[role="status"]').text()
  const history = shown ? second.get('[data-test="original"]').text() : ''
  const canQuery = second.find('[data-test="recover"]').exists()
  lose()
  await flushPromises()
  if (canQuery) await click(second, '[data-test="recover"]')
  expect(stored()).toBeNull()
  expect(post).toHaveBeenCalledTimes(1)
  expect(shown).toBe(true)
  expect(history).toContain(saved.applicationId)
  expect(history).toContain(saved.requestKey)
  expect(message).toContain('暂时保留原编号')
  expect(message).toContain('稍后')
  expect(canQuery).toBe(true)
  expect(query.mock.calls).toEqual([[saved], [saved]])
  expect(second.get('[data-test="original"]').text()).toContain(saved.applicationId)
  expect(second.find('[data-test="recover"]').exists()).toBe(false)
})

it.each(['换人', '换单', '存档换版', '原编号变化'] as const)('查回后等待锁忙通知期间%s，不展示旧回执或清号', async change => {
  const { post, original } = await loseReply()
  const key = slot()
  const raw = localStorage.getItem(key)!
  const query = vi.spyOn(acceptanceApi, 'query').mockImplementation(committed)
  let notify!: () => void
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    async request(name: string, options: LockOptions, run: (lock: null) => Promise<void>) {
      expect(name).toBe(key)
      expect(options.ifAvailable).toBe(true)
      await new Promise<void>(done => { notify = done })
      await run(null)
    },
  } })
  const panel = openWire()
  await flushPromises()
  expect(query.mock.calls).toEqual([[original]])
  if (change === '换人') changeIdentity()
  else if (change === '换单') await panel.setProps({ receipt })
  else {
    const field = change === '存档换版' ? 'revision' : 'requestKey'
    localStorage.setItem(key, JSON.stringify({ ...JSON.parse(raw), [field]: crypto.randomUUID() }))
  }
  const current = localStorage.getItem(key)
  expect(current).not.toBeNull()
  notify()
  await flushPromises()
  expect(panel.find('[data-test="original"]').exists()).toBe(false)
  expect(panel.text()).not.toContain('验收已提交')
  expect(localStorage.getItem(key)).toBe(current)
  expect(post).toHaveBeenCalledTimes(1)
})
