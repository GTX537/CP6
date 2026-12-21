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
  expect(matchesAttempt({ ...attempt, deliveryId: id(13).toUpperCase() }, outcome, scope)).toBe(true)
  for (const value of [undefined, null, '', Number.NaN]) {
    const a = { ...attempt, scopeVersion: value } as unknown as typeof attempt
    expect(matchesAttempt(a, outcome, scope)).toBe(false)
    expect(matchesAttempt(a, { ...outcome, attempt: { ...outcome.attempt, command: a } }, scope)).toBe(false)
    const ref = { ...authorization, digest: value } as unknown as typeof authorization
    const r = { ...revision, targets: [{ ...notice, scope: { ...notice.scope, authorization: ref } }] }
    expect(matchesIssue(issue, r, scope)).toBe(false)
    expect(matchesIssue({ ...issue, targets: [{ ...target, authorization: ref }] }, r, scope)).toBe(false)
  }
  const missing = structuredClone(attempt) as Partial<typeof attempt>
  delete missing.deliveryId
  expect(matchesAttempt(missing as typeof attempt, { ...outcome, attempt: { ...outcome.attempt, command: missing as typeof attempt } }, scope)).toBe(false)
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
