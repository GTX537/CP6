import { afterEach, expect, it, vi } from 'vitest'
import { webcrypto } from 'node:crypto'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import { identityStamp } from '@/auth/identity'
import { matchReceipt, sameCreditRef, type CreditIntent } from '@/api/fin/creditBooking'
import CreditBookingPanel from './CreditBookingPanel.vue'

const http = vi.hoisted(() => ({ post: vi.fn(), get: vi.fn() }))
vi.mock('@/api/http', () => ({ default: http }))
const order = crypto.randomUUID(), context = crypto.randomUUID(), id = crypto.randomUUID()
const reference = { owner: 'FIN-CREDIT', type: 'CreditEvaluation', id, version: '1', purpose: 'CREDIT_EVALUATION', digest: 'a'.repeat(64) }
const route = '/api/fin/credit/v1/reservations'
const key = 'cp6.credit.pending.v1'
const intent = (): CreditIntent => ({
  stamp: identityStamp(), command: crypto.randomUUID(), context, order, number: 'SIM-1', action: 'ORDER_CONFIRM',
  route, body: '', tag: null, retry: false,
})
let view: VueWrapper | undefined
afterEach(() => {
  view?.unmount()
  view = undefined
  sessionStorage.clear()
  localStorage.clear()
  vi.resetAllMocks()
  vi.unstubAllGlobals()
})

it('信用引用两侧同缺、单侧缺、空串、错 Owner 均拒绝，UUID 按值比较', () => {
  for (const field of Object.keys(reference)) {
    const missing: Record<string, unknown> = { ...reference }
    delete missing[field]
    expect(sameCreditRef(missing, missing)).toBe(false)
    expect(sameCreditRef(missing, reference)).toBe(false)
    expect(sameCreditRef(reference, { ...reference, [field]: '' })).toBe(false)
    expect(sameCreditRef({ ...reference, [field]: null }, reference)).toBe(false)
  }
  expect(sameCreditRef(reference, { ...reference, owner: 'Sales' })).toBe(false)
  expect(sameCreditRef(reference, { ...reference, id: id.toUpperCase() })).toBe(true)
  expect(matchReceipt({}, {})).toBe(false)
})

function open() {
  const pinia = createPinia()
  usePermissionStore(pinia).applyCurrent(['fin-cost:query', 'fin-cost:credit-exposure-read', 'fin-cost:credit-result-read',
    'fin-cost:credit-evaluate', 'fin-cost:credit-reserve'])
  view = mount(CreditBookingPanel, {
    props: { number: 'SIM-1', draftRevision: 1 },
    global: { plugins: [pinia, createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': {} } })] },
  })
  return view
}

it('重试发出前先保存未知状态，卸载重挂只能查原键，迟到请求无效', async () => {
  const saved = intent()
  saved.retry = true
  saved.body = JSON.stringify({ commandId: saved.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  sessionStorage.setItem(key, JSON.stringify(saved))
  let resolve!: (value: unknown) => void
  http.post.mockImplementationOnce(() => {
    expect(JSON.parse(sessionStorage.getItem(key)!).retry).toBe(false)
    return new Promise(done => { resolve = done })
  })
  const first = open()
  await first.get('[data-credit="retry"]').trigger('click')
  await flushPromises()
  expect(http.post).toHaveBeenCalledTimes(1)
  first.unmount()
  const second = open()
  expect(second.find('[data-credit="retry"]').exists()).toBe(false)
  http.get.mockRejectedValueOnce({ response: { status: 404 } })
  await second.get('[data-credit="recover"]').trigger('click')
  await flushPromises()
  expect(http.get.mock.calls[0]?.[0]).toContain(saved.command)
  resolve({})
  await flushPromises()
  expect(http.post).toHaveBeenCalledTimes(1)
  expect(JSON.parse(sessionStorage.getItem(key)!).body).toBe(saved.body)
  expect(second.text()).toContain('待确认')
})

it('切换身份后不显示上一身份的原键', () => {
  sessionStorage.setItem(key, JSON.stringify({ ...intent(), stamp: 'previous' }))
  expect(open().find('[data-credit="recover"]').exists()).toBe(false)
  expect(sessionStorage.getItem(key)).toBeNull()
})

it('明确回滚可以同键同体重试，真实异体冲突仅可核原键', async () => {
  const saved = intent()
  saved.retry = true
  saved.body = JSON.stringify({ commandId: saved.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  sessionStorage.setItem(key, JSON.stringify(saved))
  http.post.mockRejectedValueOnce({ response: { status: 503, data: { code: 'TECHNICAL_RETRY' } } })
    .mockRejectedValueOnce({ response: { status: 409, data: { code: 'COMMAND_KEY_REUSED' } } })
  const form = open()
  await form.get('[data-credit="retry"]').trigger('click')
  await flushPromises()
  expect(form.text()).toContain('事务已回滚')
  expect(JSON.parse(sessionStorage.getItem(key)!).retry).toBe(true)
  await form.get('[data-credit="retry"]').trigger('click')
  await flushPromises()
  expect(http.post.mock.calls.map(call => call[1])).toEqual([saved.body, saved.body])
  expect(form.find('[data-credit="retry"]').exists()).toBe(false)
  expect(form.get('[data-credit="recover"]').text()).toContain('查询原结果')
  expect(JSON.parse(sessionStorage.getItem(key)!).command).toBe(saved.command)
})

it('临时暂停不写终态，确认回滚后改稿放弃旧键', async () => {
  const saved = intent()
  saved.retry = true
  saved.body = JSON.stringify({ commandId: saved.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  sessionStorage.setItem(key, JSON.stringify(saved))
  http.post.mockRejectedValueOnce({ response: { status: 409, data: { code: 'CREDIT_WRITER_INACTIVE' } } })
  const form = open()
  await form.get('[data-credit="retry"]').trigger('click')
  await flushPromises()
  expect(form.text()).toContain('尚未启用')
  expect(JSON.parse(sessionStorage.getItem(key)!).retry).toBe(true)
  await form.findAll('button').find(button => button.text().includes('改稿'))!.trigger('click')
  expect(sessionStorage.getItem(key)).toBeNull()
})

it('旧对象的写请求迟到时保留原键，页面不应用旧响应', async () => {
  const saved = intent()
  saved.retry = true
  saved.body = JSON.stringify({ commandId: saved.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  sessionStorage.setItem(key, JSON.stringify(saved))
  let reject!: (e: unknown) => void
  http.post.mockImplementationOnce(() => new Promise((_, fail) => { reject = fail }))
  const form = open()
  await form.get('[data-credit="retry"]').trigger('click')
  await form.setProps({ number: 'SIM-2', draftRevision: 2 })
  reject({ response: { status: 412, data: { code: 'ORDER_CHANGED' } } })
  await flushPromises()
  expect(form.text()).not.toContain('依据已变化')
  expect(form.find('[data-credit="recover"]').exists()).toBe(true)
  expect(JSON.parse(sessionStorage.getItem(key)!).command).toBe(saved.command)
})

it('无选项读权时不显示订单入口，保留原结果读权可继续恢复', async () => {
  const form = open()
  expect(form.text()).not.toContain('读取信用选项')
  usePermissionStore().applyCurrent(['fin-cost:query', 'fin-cost:credit-exposure-read', 'fin-cost:credit-result-read',
    'fin-cost:credit-options-read'])
  await flushPromises()
  expect(form.text()).toContain('读取信用选项')
  usePermissionStore().applyCurrent(['fin-cost:query', 'fin-cost:credit-exposure-read', 'fin-cost:credit-result-read'])
  await flushPromises()
  expect(form.text()).not.toContain('读取信用选项')
})

// 隔离模拟两个交期各已计 12，C05 以 15 和 17 复核，C07 保留预留的原始分配。
function bookingSample() {
  const p = intent(), reservationId = crypto.randomUUID()
  const source = 'Main.Erp.SalesOrderSource.v1'
  const policyRef = { ...reference, type: 'CreditPolicyVersion', id: 'SIM-POLICY', purpose: 'CREDIT_POLICY' }
  const orderRef = { ...reference, id: order, owner: source, type: 'SalesOrder', purpose: 'CREDIT_SUBJECT', version: 'SIM-V1' }
  const lineId = crypto.randomUUID()
  const slices = ['3', '5'].map((delta, i) => ({ lineId, scheduleId: crypto.randomUUID(), lineageId: crypto.randomUUID(),
    predecessorId: crypto.randomUUID(), quantity: '1', target: i ? '17' : '15', delta }))
  const lineScheduleRefs = slices.map(s => ({ ...reference, owner: source, id: s.scheduleId,
    type: 'SalesOrderSchedule', purpose: 'CREDIT_SCHEDULE' }))
  const subject = { scope: { tenantId: 'SIM-T', legalEntityId: 'SIM-LE', ledgerId: 'SIM-GL', environmentId: 'SIM-E', mode: 'SIMULATION' },
    orderRef, orderSource: orderRef, orderVersion: orderRef.version, action: p.action, actionAmount: { currency: 'CNY', amount: '32' },
    partnerRef: { ...reference, owner: 'Main.BusinessPartner', type: 'BusinessPartner', purpose: 'CREDIT_PARTNER', id: crypto.randomUUID() },
    currentCommittedPolicyAmount: '24', targetCommittedPolicyAmount: '32', exposureDeltaPolicyAmount: '8',
    lineageKey: null, currentStageRef: null, lineScheduleRefs,
    sourceRefs: lineScheduleRefs.map(s => ({ ...s, type: 'SalesConfirmation', purpose: 'CREDIT_SOURCE' })) }
  const cell = (amount: string) => ({ value: { amount, currency: 'CNY' }, visibility: 'VISIBLE', reasonCodes: [] })
  const exposure = { completeness: 'COMPLETE', sourceAsOf: '2026-12-20T01:00:00.000Z', digest: 'b'.repeat(64), activeReservedDelta: cell('0'),
    orderUnbilledExposure: cell('24'), arBookedExposure: cell('0'), totalExposure: cell('24') }
  const expiresAt = '2030-01-01T00:00:00.000Z'
  const fact = { subject, policyRef, requestedPolicyAmount: '8', limitPolicyAmount: '100', projectedPolicyAmount: '32',
    rootEvaluationId: id, predecessorRef: null, successorReason: null,
    evaluationId: id, digest: reference.digest, revision: '1', outcome: 'PASS', expiresAt, exceptionRequired: false,
    exposureRef: { ...reference, type: 'CreditExposureSnapshot', id: crypto.randomUUID(), digest: exposure.digest, purpose: 'CREDIT_EXPOSURE' } }
  p.basis = { evaluation: fact, exposure }
  p.body = JSON.stringify({ commandId: p.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  const reservation = { id: reservationId, revision: '1', state: 'RESERVED', subject, policyRef, evaluationRef: reference,
    delta: '8', exceptionId: null, slices, expiresAt, frontier: 'c'.repeat(64), eTag: '"CR1:' + reservationId + ':1:' + 'd'.repeat(64) + '"' }
  const reply = { kind: 'WRITE', status: 'RESERVED', commandQueryRef: { commandId: p.command, method: 'POST', canonicalRoute: route },
    financeReceipt: { ...reference, type: 'FinanceReceipt', id: reservationId, purpose: 'WRITE' },
    evaluation: { evaluation: { ...fact, evaluationId: reservationId, rootEvaluationId: reservationId }, exposure }, reservation }
  return { p, reply: structuredClone(reply), original: structuredClone(reservation) }
}

it('C05 绑定原主体、政策和金额，意图与结果同缺金额也不能确认', () => {
  const { p, original, reply } = bookingSample()
  p.route = '/api/fin/credit/v1/evaluations'
  const input = { commandId: p.command, subject: original.subject, expectedPolicyRef: original.policyRef,
    expectedPartnerVersion: original.subject.partnerRef.version, expectedOrderVersion: original.subject.orderVersion,
    permissionSnapshotRef: { ...reference, owner: 'Main.IAM', type: 'PermissionSnapshot', purpose: 'CREDIT_DISCLOSURE' },
    predecessorEvaluationRef: null, successorReason: null, bodyHash: 'c'.repeat(64) }
  p.body = JSON.stringify(input)
  const response = { commandId: p.command, operationId: id, status: 'APPLIED', evaluationRef: reference,
    evaluation: p.basis as typeof reply.evaluation, commandQueryRef: { ...reply.commandQueryRef, canonicalRoute: p.route },
    receiptRef: { ...reference, type: 'CreditCommandReceipt', purpose: 'EVALUATION' } }
  expect(matchReceipt(p, response)).toBe(true)
  for (const name of ['currentCommittedPolicyAmount', 'targetCommittedPolicyAmount', 'exposureDeltaPolicyAmount', 'actionAmount']) {
    const copy = structuredClone(response), requested = structuredClone(input)
    Reflect.deleteProperty(copy.evaluation.evaluation.subject, name)
    expect(matchReceipt(p, copy)).toBe(false)
    Reflect.deleteProperty(requested.subject, name)
    expect(matchReceipt({ ...p, body: JSON.stringify(requested) }, copy)).toBe(false)
  }
  for (const name of ['requestedPolicyAmount', 'projectedPolicyAmount', 'limitPolicyAmount']) {
    const copy = structuredClone(response)
    Reflect.deleteProperty(copy.evaluation.evaluation, name)
    expect(matchReceipt(p, copy)).toBe(false)
  }
  for (const name of ['owner', 'id', 'type', 'purpose', 'version', 'digest']) {
    const copy = structuredClone(response)
    Reflect.set(copy.evaluation.evaluation.policyRef, name, name === 'digest' ? 'e'.repeat(64) : '2')
    expect(matchReceipt(p, copy)).toBe(false)
  }
  const unrelated = structuredClone(response)
  unrelated.evaluation.evaluation.rootEvaluationId = crypto.randomUUID()
  expect(matchReceipt(p, unrelated)).toBe(false)
})

it('C05、回执、C07 按原件交叉核对，金额、引用、特批和逐项分配不可替换', () => {
  const { p, reply, original } = bookingSample()
  expect(matchReceipt(p, reply, original)).toBe(true)
  expect(matchReceipt(p, reply)).toBe(false)
  const bad = (change: (r: typeof reply) => void) => {
    const copy = structuredClone(reply)
    change(copy)
    expect(matchReceipt(p, copy, original)).toBe(false)
  }
  bad(r => { Reflect.deleteProperty(r.reservation, 'delta') })
  bad(r => { r.reservation.delta = '80' })
  bad(r => { r.reservation.policyRef.owner = 'Main.Sales' })
  bad(r => { r.reservation.subject.orderRef.version = '999' })
  bad(r => { r.reservation.evaluationRef.digest = 'e'.repeat(64) })
  bad(r => { Object.assign(r.reservation, { exceptionId: crypto.randomUUID() }) })
  bad(r => { r.financeReceipt.version = '0' })
  bad(r => { r.reservation.slices[0]!.target = '14'; r.reservation.slices[0]!.delta = '2'
    r.reservation.slices[1]!.target = '18'; r.reservation.slices[1]!.delta = '6' })
  bad(r => { r.reservation.slices[0]!.scheduleId = r.reservation.slices[1]!.scheduleId })
  bad(r => { r.reservation.slices[1]!.predecessorId = r.reservation.slices[0]!.predecessorId })
  bad(r => { r.evaluation.evaluation.projectedPolicyAmount = '320' })
  bad(r => { r.evaluation.exposure.activeReservedDelta.value.currency = 'USD' })
  bad(r => { r.reservation.subject.sourceRefs[0]!.digest = 'e'.repeat(64) })
  for (const value of [null, '', undefined, 'Main.Sales']) {
    const both = bookingSample()
    for (const row of [both.original, both.reply.reservation, both.reply.evaluation.evaluation,
      (both.p.basis as typeof reply.evaluation).evaluation]) {
      if (value === undefined) Reflect.deleteProperty(row.policyRef, 'owner')
      else Object.assign(row.policyRef, { owner: value })
    }
    expect(matchReceipt(both.p, both.reply, both.original)).toBe(false)
  }
})

it('释放只认原标签绑定的预留及其后继，特批决定和撤销核对原件、上限、使用次数', () => {
  const { p, reply, original } = bookingSample()
  const released = { ...original, revision: '2', state: 'RELEASED', eTag: '"CR1:' + original.id + ':2:' + 'f'.repeat(64) + '"' }
  const release = { ...p, body: JSON.stringify({ commandId: p.command }), route: route + '/' + original.id + '/release',
    prior: original, tag: original.eTag }
  const receipt = { ...reply, status: released.state, reservation: released, evaluation: null,
    financeReceipt: { ...reply.financeReceipt, id: crypto.randomUUID() }, commandQueryRef: { ...reply.commandQueryRef, canonicalRoute: release.route } }
  expect(matchReceipt(release, receipt, released)).toBe(true)
  expect(matchReceipt({ ...release, tag: released.eTag }, receipt, released)).toBe(false)
  const request = { id: original.id, revision: '1', state: 'REQUESTED', used: 0, subject: original.subject,
    policyRef: original.policyRef, evaluationRef: reference, maximum: null, validTo: null, reason: '模拟申请', eTag: original.eTag.replace('CR1', 'CE1') }
  const terms = { maximum: { amount: '40', currency: 'CNY' }, validTo: original.expiresAt, reason: '模拟决定' }
  const approved = { ...request, ...terms, state: 'APPROVED', revision: '2', eTag: released.eTag.replace('CR1', 'CE1') }
  const revoked = { ...approved, state: 'REVOKED', revision: '3', eTag: '"CE1:' + request.id + ':3:' + 'e'.repeat(64) + '"' }
  const path = '/api/fin/credit/v1/exceptions/' + request.id
  const decision = { ...p, route: path + '/decisions', prior: request, tag: request.eTag,
    body: JSON.stringify({ commandId: p.command, decision: 'APPROVED', ...terms,
      evidenceRef: { ...reference, type: 'FinanceApproval', purpose: 'EXCEPTION_DECISION' } }) }
  const result = { ...receipt, reservation: null, exception: approved, status: approved.state,
    commandQueryRef: { ...receipt.commandQueryRef, canonicalRoute: decision.route } }
  expect(matchReceipt(decision, result, revoked)).toBe(true)
  expect(matchReceipt(decision, { ...result, exception: { ...approved, maximum: { amount: '30', currency: 'CNY' } } }, revoked)).toBe(false)
  const revoke = { ...release, route: path + '/revoke', prior: approved, tag: approved.eTag }
  const last = { ...result, status: revoked.state, exception: revoked, commandQueryRef: { ...result.commandQueryRef, canonicalRoute: revoke.route } }
  expect(matchReceipt(revoke, last, revoked)).toBe(true)
  expect(matchReceipt(revoke, last, { ...revoked, used: 1 })).toBe(false)
})

it.each(['SUPERSEDED', 'CONSUMED', 'EXPIRED', 'RELEASED', 'RESERVED'])('同页失联后按 C07 的 %s 状态判定释放资格', async state => {
  const { p, reply, original } = bookingSample()
  const evaluationKey = crypto.randomUUID()
  let nextKey: string = evaluationKey
  vi.stubGlobal('crypto', { subtle: webcrypto.subtle, randomUUID: () => nextKey })
  const form = open()
  const actions = ['query', 'credit-options-read', 'credit-exposure-read', 'credit-result-read', 'credit-reserve', 'credit-evaluate']
  usePermissionStore().applyCurrent(actions.map(k => 'fin-cost:' + k))
  await flushPromises()
  const { subject, policyRef } = original
  const partnerId = subject.partnerRef.id
  const evaluation = { evaluationRef: reference, evaluation: p.basis, status: 'APPLIED', commandId: evaluationKey, operationId: id,
    commandQueryRef: { commandId: evaluationKey, method: 'POST', canonicalRoute: '/api/fin/credit/v1/evaluations' },
    receiptRef: { ...reference, type: 'CreditCommandReceipt', purpose: 'EVALUATION' } }
  const row = state === 'RESERVED' ? original : { ...original, state, revision: '2',
    eTag: '"CR1:' + original.id + ':2:' + 'f'.repeat(64) + '"' }
  http.get.mockResolvedValueOnce({ orderId: order, number: p.number, customer: 'SIM', books: [{ context, legalEntityKey: 'SIM-LE' }], actions })
    .mockResolvedValueOnce({ partnerId, exposure: reply.evaluation.exposure })
    .mockResolvedValueOnce({ subject, policyRef, sourceCompleteness: 'COMPLETE', asOf: reply.evaluation.exposure.sourceAsOf,
      permissionSnapshotRef: { ...reference, owner: 'Main.IAM', type: 'PermissionSnapshot', purpose: 'CREDIT_DISCLOSURE' } })
    .mockResolvedValueOnce({ policyRef })
    .mockResolvedValueOnce(reply).mockResolvedValueOnce(row)
  http.post.mockResolvedValueOnce({ items: [{ bp: { bpCd: 'SIM', legalEntityKey: 'SIM-LE', bpId: partnerId } }] })
    .mockResolvedValueOnce(evaluation).mockRejectedValueOnce(Error('模拟提交回包丢失'))
  const click = async (label: string) => {
    await form.findAll('button').find(b => b.text() === label)!.trigger('click')
    await flushPromises()
  }
  await click('读取信用选项')
  await click('核对订单与额度')
  await click('确认仅评估')
  await vi.waitFor(() => expect(form.text()).toContain('确认预留额度'))
  nextKey = p.command
  await click('确认预留额度')
  expect(JSON.parse(sessionStorage.getItem(key)!)).toMatchObject({ command: p.command, basis: p.basis })
  await click('查询原结果')
  expect(http.get.mock.calls.at(-1)?.[0]).toContain('/reservations/' + original.id)
  expect(form.text()).toContain('历史原结果')
  expect(form.text()).toContain('当前状态 ' + state)
  expect(form.text().includes('确认释放预留')).toBe(state === 'RESERVED')
  expect(sessionStorage.getItem(key)).toBeNull()
})

it('历史特批申请查回后展示 C12 已撤销状态，不能再次决定或撤销', async () => {
  const { p, original, reply } = bookingSample()
  const reason = '隔离模拟特批'
  p.route = '/api/fin/credit/v1/exceptions'
  p.body = JSON.stringify({ commandId: p.command, evaluationRef: reference, reason })
  Object.assign((p.basis as typeof reply.evaluation).evaluation, { outcome: 'HOLD', exceptionRequired: true })
  const request = { id: original.id, revision: '1', state: 'REQUESTED', used: 0, subject: original.subject,
    policyRef: original.policyRef, evaluationRef: reference, maximum: null, validTo: null, reason, eTag: original.eTag.replace('CR1', 'CE1') }
  const revoked = { ...request, state: 'REVOKED', revision: '3', maximum: { amount: '40', currency: 'CNY' },
    validTo: original.expiresAt, eTag: '"CE1:' + original.id + ':3:' + 'e'.repeat(64) + '"' }
  const receipt = { status: 'REQUESTED', kind: 'WRITE', financeReceipt: reply.financeReceipt, exception: request,
    commandQueryRef: { ...reply.commandQueryRef, canonicalRoute: p.route } }
  sessionStorage.setItem(key, JSON.stringify(p))
  http.get.mockResolvedValueOnce(receipt).mockResolvedValueOnce(revoked)
  const form = open()
  await form.get('[data-credit="recover"]').trigger('click')
  await flushPromises()
  expect(http.get.mock.calls.at(-1)?.[0]).toContain('/exceptions/' + request.id)
  expect(form.text()).toContain('REQUESTED')
  expect(form.text()).toContain('当前状态 REVOKED')
  expect(form.text()).not.toMatch(/确认批准|确认撤销特批/)
  expect(sessionStorage.getItem(key)).toBeNull()
})

it('旧记录从评估原件补证，C07 返回前切换订单时保留原键并丢弃迟到结果', async () => {
  const { p, reply, original } = bookingSample()
  const basis = p.basis
  delete p.basis
  sessionStorage.setItem(key, JSON.stringify(p))
  let finish!: (v: unknown) => void
  http.get.mockResolvedValueOnce(reply).mockResolvedValueOnce(basis).mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  const form = open()
  await form.get('[data-credit="recover"]').trigger('click')
  await flushPromises()
  expect(http.get.mock.calls[1]?.[0]).toContain('/evaluations/' + id)
  await form.setProps({ number: 'SIM-2', draftRevision: 2 })
  finish(original)
  await flushPromises()
  expect(form.text()).not.toContain('RESERVED')
  expect(JSON.parse(sessionStorage.getItem(key)!)).toMatchObject({ command: p.command, body: p.body })
})

it('原件缺金额、后继分配冲突或 C07 读不到时继续保留原键和原正文', async () => {
  const { p, reply, original } = bookingSample()
  sessionStorage.setItem(key, JSON.stringify(p))
  const form = open()
  const broken = structuredClone(reply)
  Reflect.deleteProperty(broken.reservation, 'delta')
  for (const [response, current] of [[broken, original], [reply, { ...original, slices: [] }], [reply, undefined]]) {
    http.get.mockImplementation(async path => path.includes('/commands/') ? response : current)
    await form.get('[data-credit="recover"]').trigger('click')
    await flushPromises()
    expect(form.text()).toContain('待确认')
    expect(form.text()).not.toContain('确认释放预留')
    expect(JSON.parse(sessionStorage.getItem(key)!)).toMatchObject({ command: p.command, body: p.body, retry: false })
  }
})
