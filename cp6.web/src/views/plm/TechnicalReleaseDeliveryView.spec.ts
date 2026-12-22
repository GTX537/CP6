import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { AUTH_EVENT } from '@/auth/identity'
import { matchesAttempt, matchesIssue, type Issue, type Revision, type Delivery } from '@/auth/technicalRelease'
import View from './TechnicalReleaseDeliveryView.vue'

const api = vi.hoisted(() => ({ issue: vi.fn(), original: vi.fn(), send: vi.fn(), attempt: vi.fn(), read: vi.fn(),
  context: vi.fn(), permit: vi.fn(), session: vi.fn(), allowed: true }))
vi.mock('@/api/plm/technicalRelease', () => ({ technicalRelease: api }))
vi.mock('@/api/plm/releaseUse', () => ({ releaseUse: { read: api.permit, session: api.session } }))
vi.mock('@/api/mes/workOrderRelease', () => ({ workOrderReleaseApi: { context: api.context } }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => api.allowed }) }))
vi.mock('@/i18n', () => ({ default: { global: { t: (_: string, fallback: string) => fallback } } }))
const id = (n: number) => 'aaaa0000-0000-4000-8000-' + String(n).padStart(12, '0')
const digest = 'a'.repeat(64)
const source = (owner: string, n: number) => ({ owner, id: id(n), version: '1', digest })
const baseline = source('Main.Plm.EngineeringBaseline.v1', 1)
const site = source('Main.Space.PhysicalSiteIdentity.v1', 2)
const authorization = source('Main.Plm.UseAuthorization.v1', 3)
const scope = { actorId: id(4), tenantId: id(5), environmentId: id(6), evidenceMode: 'DEMO' }
const intent = { dispatch: { ...scope, schema: 'Main.Plm.EngineeringReleaseDispatch/1', requestedBy: id(4),
  command: { operationId: id(7), baseline, technicalManifestDigest: digest, purpose: 'TRIAL', targetRefs: [site] } },
  dispatchDigest: digest, link: null, readActions: ['plm-release-use:query'] }
const target = { rootId: id(8), snapshotId: id(9), snapshotDigest: digest, dispatchId: id(7), site, authorization,
  from: '2026-01-01T00:00:00+00:00', until: '2099-01-01T00:00:00+00:00', requirements: 'ROUTING_DOCUMENTS' }
const issue: Issue = { operationId: id(10), releaseId: id(11), expectedRevision: 0, reason: '试制交付',
  baseline, manifestDigest: digest, purpose: 'TRIAL', targets: [target] }
const notice = { contract: 'PLM/LR02/PLM-BC-LR02-002/PLM-XIF-R01-017/H45/1', sender: 'Main.Plm.TechnicalRelease.v1',
  releaseId: id(11), revision: 1, targetId: id(12), scopeVersion: 1, deliveryId: id(13), reason: issue.reason,
  scope: { ...target, ...scope, baseline, manifestDigest: digest, purpose: 'TRIAL', snapshot: source('Main.Mes.WorkOrderSnapshot.v1', 9) },
  adoption: { required: true, owner: 'Main.Mes.WorkOrderTechnicalInbox.v1' }, requirements: target.requirements,
  from: target.from, until: target.until }
const revision: Revision = { operationId: id(10), releaseId: id(11), revision: 1, issuer: scope.actorId,
  reason: issue.reason, targets: [notice], outstanding: [] }
const attempt = { operationId: id(15), releaseId: id(11), revision: 1, targetId: id(12), scopeVersion: 1,
  deliveryId: id(13), payloadDigest: digest }
const outcome: Delivery = { attempt: { command: attempt, attempt: 1, actorId: scope.actorId }, receipt: null }
const view = { release: revision, required: 1, targets: [{ notice, payloadDigest: digest, attempts: [], original: null, adoption: 'UNKNOWN' }] }
let page: VueWrapper | undefined
const open = async () => { page = mount(View, { props: { scope, intents: [intent] } }); await flushPromises() }
const click = async (name: string) => { await page!.get('[data-test="' + name + '"]').trigger('click'); await flushPromises() }
async function draft() {
  await page!.get('[aria-label="技术交付委托"]').setValue(id(7))
  await page!.get('[aria-label="工单根标识"]').setValue(id(8).toUpperCase())
  await page!.get('[aria-label="制造快照标识"]').setValue(id(9))
  await click('add')
  await page!.get('[aria-label="发布依据"]').setValue('试制交付')
}
beforeEach(() => {
  localStorage.clear()
  vi.resetAllMocks()
  api.allowed = true
  api.context.mockResolvedValue({ ...target, workOrderNo: 'WO-A', purpose: 'TRIAL' })
  api.permit.mockResolvedValue({ snapshot: { state: 'SIGNED', dispatchId: id(7), authorizationId: id(3), version: 1,
    scope: { ...target, baseline, manifestDigest: digest, purpose: 'TRIAL', dispatchDigest: digest } },
    authorization, readActions: intent.readActions })
  api.session.mockResolvedValue({ ...scope, fieldsWritable: true })
  api.read.mockResolvedValue(view)
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_: string, __: unknown, fn: (lock: object) => void) => fn({}) } })
})
afterEach(() => page?.unmount())

it('拒绝两侧同缺、单侧缺、空串、空值、非有限数及错误来源，按值识别大写标识', () => {
  expect(matchesIssue(issue, revision, scope)).toBe(true)
  expect(matchesAttempt({ ...attempt, deliveryId: id(13).toUpperCase() }, outcome, scope, target)).toBe(true)
  for (const value of [undefined, null, '', Number.NaN]) {
    const a = { ...attempt, scopeVersion: value } as unknown as typeof attempt
    expect(matchesAttempt(a, outcome, scope, target)).toBe(false)
    expect(matchesAttempt(a, { ...outcome, attempt: { ...outcome.attempt, command: a } }, scope, target)).toBe(false)
    const ref = { ...authorization, digest: value } as unknown as typeof authorization
    const r = { ...revision, targets: [{ ...notice, scope: { ...notice.scope, authorization: ref } }] }
    expect(matchesIssue(issue, r, scope)).toBe(false)
    expect(matchesIssue({ ...issue, targets: [{ ...target, authorization: ref }] }, r, scope)).toBe(false)
  }
  const missing = structuredClone(attempt) as Partial<typeof attempt>
  delete missing.deliveryId
  expect(matchesAttempt(missing as typeof attempt, { ...outcome, attempt: { ...outcome.attempt, command: missing as typeof attempt } }, scope, target)).toBe(false)
  expect(matchesIssue(issue, { ...revision, targets: [{ ...notice, sender: 'Main.Sales' }] }, scope)).toBe(false)
})

it('原请求未返回时重挂只查原键，迟到结果不清记录，查实后不重复签发', async () => {
  let finish!: (v: Revision) => void
  api.issue.mockImplementation(() => new Promise<Revision>(resolve => { finish = resolve }))
  await open(); await draft(); await click('issue')
  const body = api.issue.mock.calls[0]![0] as Issue
  const result = { ...revision, operationId: body.operationId, releaseId: body.releaseId,
    targets: [{ ...notice, releaseId: body.releaseId }] }
  page!.unmount()
  api.original.mockRejectedValueOnce({ response: { status: 404 } })
  await open()
  expect(api.original).toHaveBeenCalledWith(body.releaseId, body.operationId)
  finish(result); await flushPromises()
  expect(page!.text()).toContain('核对原操作')
  api.original.mockResolvedValue(result)
  await click('recover')
  expect(api.issue).toHaveBeenCalledTimes(1)
  expect(page!.text()).not.toContain('核对原操作')
})

const channel = ['cp6-technical-delivery-v1', scope.environmentId, scope.tenantId, scope.actorId, scope.evidenceMode].join(':')
const receiptFor = (command: typeof attempt, rootId: string): Delivery => ({
  attempt: { ...outcome.attempt, command },
  receipt: { ...command, rootId, contract: 'PLM/LR02/PLM-BC-LR02-002/PLM-XIF-R01-019/H46/1',
    owner: 'Main.Mes.WorkOrderTechnicalInbox.v1', operationId: command.deliveryId, state: 'RECEIVED',
    reason: '隔离模拟收件', actorId: scope.actorId, version: 1, recordedAt: '2026-12-21T00:00:00Z' },
})
async function loadRelease() {
  await open()
  await page!.get('[aria-label="发布标识"]').setValue(id(11))
  await click('read')
  expect(page!.text()).toContain(target.rootId)
}

it('收件须绑定原工单和指定 Owner，单侧或两侧缺工单都不能相等', () => {
  const result = receiptFor(attempt, target.rootId.toUpperCase())
  expect(matchesAttempt(attempt, result, scope, target)).toBe(true)
  for (const value of [undefined, null, '']) {
    const source = { rootId: value } as unknown as Pick<typeof target, 'rootId'>
    const receipt = { ...result.receipt!, ...source }
    if (value === undefined) {
      Reflect.deleteProperty(source, 'rootId')
      Reflect.deleteProperty(receipt, 'rootId')
    }
    expect(matchesAttempt(attempt, result, scope, source)).toBe(false)
    expect(matchesAttempt(attempt, { ...result, receipt }, scope, target)).toBe(false)
    expect(matchesAttempt(attempt, { ...result, receipt }, scope, source)).toBe(false)
  }
  const wrongOwner = { ...result.receipt!, owner: 'Other.Owner' }
  expect(matchesAttempt(attempt, { ...result, receipt: wrongOwner }, scope, target)).toBe(false)
})

it('首次收件错工单时保留原键，原版读取被拒也不能当作投递已回滚', async () => {
  await loadRelease()
  api.send.mockImplementationOnce(async c => receiptFor(c, id(98)))
  api.read.mockRejectedValueOnce({ response: { status: 404, data: { message: 'RESOURCE_NOT_FOUND' } } })
  await click('send')
  const command = api.send.mock.calls[0]![0]
  expect(command).toEqual({ ...attempt, operationId: command.operationId })
  expect(JSON.parse(localStorage.getItem(channel)!)).toMatchObject({ state: 'UNKNOWN', rootId: target.rootId, body: command })
  expect(page!.text()).toContain('结果未明')
  expect(page!.find('[data-test="resume"]').exists()).toBe(false)
  expect(api.read).toHaveBeenLastCalledWith(command.releaseId, command.revision)
  expect(api.read).toHaveBeenCalledTimes(2)
})

it('投递在途刷新只查原键，错工单回查和迟到响应均保留原记录，大小写等值后核销', async () => {
  await loadRelease()
  let finish!: (value: Delivery) => void
  api.send.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  await click('send')
  const command = api.send.mock.calls[0]![0]
  const raw = localStorage.getItem(channel)!
  page!.unmount()
  api.attempt.mockResolvedValueOnce(receiptFor(command, id(98)))
  await open()
  expect(api.attempt).toHaveBeenCalledExactlyOnceWith(command)
  expect(localStorage.getItem(channel)).toBe(raw)
  expect(page!.text()).toContain('结果未明')
  expect(page!.find('[data-test="resume"]').exists()).toBe(false)
  finish(receiptFor(command, target.rootId))
  await flushPromises()
  expect(localStorage.getItem(channel)).toBe(raw)
  api.attempt.mockResolvedValueOnce(receiptFor(command, target.rootId.toUpperCase()))
  await click('recover')
  expect(localStorage.getItem(channel)).toBeNull()
  expect(page!.find('[data-test="recover"]').exists()).toBe(false)
  expect(api.send).toHaveBeenCalledTimes(1)
})

it('旧记录缺工单时只能从相符原版补全来源，仍须按原键核对收件', async () => {
  await loadRelease()
  api.send.mockImplementationOnce(() => new Promise(() => {}))
  await click('send')
  const command = api.send.mock.calls[0]![0]
  page!.unmount()
  const legacy = JSON.parse(localStorage.getItem(channel)!)
  delete legacy.rootId
  localStorage.setItem(channel, JSON.stringify(legacy))
  api.read.mockResolvedValueOnce({ ...view, targets: [{ ...view.targets[0], payloadDigest: 'b'.repeat(64) }] })
  api.attempt.mockResolvedValue(receiptFor(command, target.rootId))
  await open()
  expect(localStorage.getItem(channel)).toBe(JSON.stringify(legacy))
  expect(page!.text()).toContain('结果未明')
  await click('recover')
  expect(JSON.parse(localStorage.getItem(channel)!)).toEqual({ ...legacy, rootId: target.rootId })
  expect(page!.text()).toContain('结果未明')
  expect(api.attempt).not.toHaveBeenCalled()
  await click('recover')
  expect(api.attempt).toHaveBeenCalledExactlyOnceWith(command)
  expect(api.send).toHaveBeenCalledTimes(1)
  expect(localStorage.getItem(channel)).toBeNull()
})

const secondTarget = { ...target, rootId: id(18), snapshotId: id(19) }
const secondNotice = { ...notice, targetId: id(22), deliveryId: id(23),
  scope: { ...notice.scope, rootId: id(18).toUpperCase(), snapshot: source('Main.Mes.WorkOrderSnapshot.v1', 19) } }

it.each([true, false])('双工单逆序签发按值逐项匹配，目标标识大小写重复为 %s', async duplicate => {
  await open(); await draft()
  api.context.mockResolvedValueOnce({ ...secondTarget, workOrderNo: 'WO-B', purpose: 'TRIAL' })
  await page!.get('[aria-label="工单根标识"]').setValue(secondTarget.rootId)
  await page!.get('[aria-label="制造快照标识"]').setValue(secondTarget.snapshotId)
  await click('add')
  api.issue.mockImplementationOnce(async (c: Issue) => ({
    ...revision, operationId: c.operationId, releaseId: c.releaseId,
    targets: [{ ...secondNotice, targetId: duplicate ? notice.targetId.toUpperCase() : secondNotice.targetId,
      releaseId: c.releaseId }, { ...notice, releaseId: c.releaseId }],
  }))
  await click('issue')
  expect(api.issue.mock.calls[0]![0].targets).toEqual([target, secondTarget])
  expect(page!.find('[data-test="recover"]').exists()).toBe(duplicate)
  expect(page!.text()).toContain(duplicate ? '结果未明' : '发布版已签发')
})

it('概览拒绝规范化后重复的目标，签发不能重复使用同一张请求工单', async () => {
  const repeated = { ...secondNotice, targetId: notice.targetId.toUpperCase() }
  expect(matchesIssue({ ...issue, targets: [target, { ...target, rootId: target.rootId.toUpperCase() }] },
    { ...revision, targets: [notice, secondNotice] }, scope)).toBe(false)
  api.read.mockResolvedValueOnce({ release: { ...revision, targets: [notice, repeated] }, required: 2,
    targets: [...view.targets, { ...view.targets[0], notice: repeated }] })
  await open()
  await page!.get('[aria-label="发布标识"]').setValue(id(11))
  await click('read')
  expect(page!.find('[data-test="send"]').exists()).toBe(false)
})

it('确认回滚保键，移除和清空草稿后换键，失权时拒绝写入', async () => {
  api.issue.mockRejectedValue({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
  await open(); await draft(); await click('issue'); await click('issue')
  expect(api.issue.mock.calls[1]![0]).toEqual(api.issue.mock.calls[0]![0])
  await click('remove'); await draft(); await click('issue')
  expect(api.issue.mock.calls[2]![0].operationId).not.toEqual(api.issue.mock.calls[0]![0].operationId)
  await click('clear'); await draft(); await click('issue')
  expect(api.issue.mock.calls[3]![0].operationId).not.toEqual(api.issue.mock.calls[2]![0].operationId)
  api.allowed = false; window.dispatchEvent(new Event(AUTH_EVENT)); await flushPromises()
  expect(page!.find('[data-test="issue"]').exists()).toBe(false)
})

it('交付后按原版本读取，迟到的旧查询与失败均不能覆盖新对象', async () => {
  await open()
  let finish!: (v: unknown) => void
  api.read.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  await page!.get('[aria-label="发布标识"]').setValue(id(11))
  await click('read')
  await page!.get('[aria-label="发布标识"]').setValue(id(16))
  finish(view); await flushPromises()
  expect(page!.text()).not.toContain(id(12))
  await page!.get('[aria-label="发布标识"]').setValue(id(11))
  await click('read')
  api.send.mockImplementationOnce(async command => ({ ...outcome, attempt: { ...outcome.attempt, command } }))
  await click('send')
  expect(api.send).toHaveBeenCalledOnce()
  expect(page!.text()).toContain('实际采用未知')
  const command = api.send.mock.calls[0]![0]
  api.send.mockImplementationOnce(async () => ({ ...outcome, attempt: { ...outcome.attempt, command } }))
  await click('resume')
  expect(api.send.mock.calls[1]![0]).toEqual(command)
})

it('迟到的失败不能覆盖原件，建立后继清空旧提交键，不同身份不恢复旧正文', async () => {
  await open()
  let fail!: (reason: unknown) => void
  api.read.mockImplementationOnce(() => new Promise((_, reject) => { fail = reject }))
  await page!.get('[aria-label="发布标识"]').setValue(id(16))
  await click('read')
  await page!.get('[aria-label="发布标识"]').setValue(id(11))
  await click('read')
  fail(new Error('迟到的失败')); await flushPromises()
  expect(page!.text()).toContain(id(12))
  expect(page!.text()).not.toContain('暂时无法核实')
  api.issue.mockRejectedValueOnce({ response: { status: 409, data: { message: 'REL_SUSPENDED' } } })
  await draft(); await click('issue')
  expect(page!.text()).toContain('许可已暂停')
  await click('successor'); await draft()
  api.issue.mockRejectedValueOnce(new Error('模拟失联'))
  await click('issue')
  expect(api.issue.mock.calls[1]![0]).toMatchObject({ releaseId:id(11), expectedRevision:1 })
  expect(api.issue.mock.calls[1]![0].operationId).not.toBe(api.issue.mock.calls[0]![0].operationId)
  localStorage.setItem('userName','切换后的身份')
  window.dispatchEvent(new Event(AUTH_EVENT)); await flushPromises()
  expect(api.original).not.toHaveBeenCalled()
  expect(page!.text()).not.toContain('核对原操作')
})
