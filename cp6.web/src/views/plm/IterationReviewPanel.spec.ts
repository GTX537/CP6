import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import type { EngineeringIterationSnapshot } from '@/api/plm/engineeringIteration'
import type { CandidateSnapshot } from '@/api/plm/iterationCandidate'
import type { ReviewContext, ReviewDetail, ReviewResult, ReviewSubmitCommand } from '@/api/plm/iterationReview'
const api = vi.hoisted(() => ({ context: vi.fn(), roles: vi.fn(), reviewers: vi.fn(), policy: vi.fn(), submit: vi.fn(), detail: vi.fn(), operation: vi.fn(), scope: vi.fn(), authenticated: true, denied: [] as string[] }))
vi.mock('@/api/plm/iterationReview', () => ({ iterationReviewApi: api }))
vi.mock('@/api/plm/engineeringIteration', () => ({ engineeringIterationApi: { scope: api.scope } }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: (key: string) => !api.denied.includes(key) }) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => api.authenticated }))
import Panel from './IterationReviewPanel.vue'
import { pendingIterationReview } from '@/auth/iterationReviewRecovery'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
const guid = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`
const scope = { environmentId: guid(99), evidenceMode: 'DEMO' as const, tenantId: guid(1), actorId: guid(2) }
const reference = { owner: 'Main.Plm.EngineeringIteration.v1', id: guid(3), version: '3', digest: 'a'.repeat(64) }
const projectReference = { ...reference, id: guid(70), version: '1' }
const requirementSet = { ...reference, owner: 'Main.Plm.RequirementSet.v1', id: guid(71), version: '2' }
const doc: EngineeringIterationSnapshot = {
  tenantId: scope.tenantId, authorId: scope.actorId, reference, etag: guid(4), isCurrent: true,
  requiredReadActions: ['plm-engineering-iteration:query'], missing: [], sourceDrift: 'UNCHANGED', progress: null, originalJson: '{}',
  body: {
    kind: 'ITERATION', number: 'IT-003', name: '评审面板测试迭代', project: null,
    iteration: {
      projectId: projectReference.id, projectReference, planVersion: '1', inputVersion: '2', stage: 'IN_DESIGN', holdState: 'NORMAL',
      plan: { name: '评审面板测试迭代', ownerId: scope.actorId, goal: '核对全部方案', startDate: '2026-10-27', endDate: '2026-10-30' },
      origin: { type: 'NEW_PRODUCT', noParentReason: '首次设计' }, tasks: [],
      input: {
        proof: { environmentId: scope.environmentId, tenantId: scope.tenantId, evidenceMode: scope.evidenceMode,
          requirementSet, submissionId: guid(72), decisionId: guid(73), approvalId: guid(74) },
        requirementSetOriginal: '{}', adoptedAt: '2026-10-27T00:00:00Z', adoptedBy: scope.actorId,
      },
    },
  },
}
const policy = { reference: { owner: 'Main.Plm.IterationReviewPolicy.v1', id: guid(7), version: '1', digest: 'b'.repeat(64) }, fact: { recordedAt: '2026-10-28T00:00:00Z', body: { operationId: guid(8), state: 'ENABLED' as const, requirements: [{ code: 'TECHNICAL', description: 'Private independent review requirement', roleId: 73, minimumApprovals: 1 }], rejectDisposition: 'RETURN' as const, separateAuthorAndReviewer: true as const, effectiveFrom: '2026-10-27T00:00:00Z', effectiveTo: '2026-10-30T00:00:00Z', reason: 'Explicit policy' } } }
const candidates = Array.from({ length: 21 }, (_, i) => ({ reference: { owner: 'Main.Plm.IterationCandidate.v1', id: guid(100 + i), version: `${i + 1}`, digest: 'c'.repeat(64) }, isCurrent: true, original: { definition: { title: `方案 ${i + 1}`, changeSummary: 'Complete source difference', assumptions: 'Explicit limits', technicalSource: { state: 'PASS' }, technicalSourceOriginal: '{"exact":true}' }, previousChanges: [], parentChanges: [] }, findings: [], sourceDrift: 'UNCHANGED' } as unknown as CandidateSnapshot))
const initial: ReviewContext = { issues: [], requiredReadActions: ['plm-engineering-iteration:query', 'quality-specification:query'], iterationId: reference.id, etag: '"ir1-original"', iteration: doc, candidates, policies: [policy], submissions: [] }
const ok = <T,>(data: T) => ({ code: 0, data })
let view: VueWrapper | undefined, context: ReviewContext, receipt: ReviewResult | undefined
const field = (name: string) => view!.get(`[aria-label="${name}"]`)
const button = (text: string) => view!.findAll('button').find(x => x.text() === text)!
async function click(text: string) { await button(text).trigger('click'); await flushPromises() }
async function start(stubActions = false) { view = mount(Panel, { props: { iteration: doc, scope }, global: { stubs: { IterationReviewActionsPanel: stubActions } } }); await flushPromises() }
async function submit() { await click('读取项目评审成员'); await field('独立评审人').setValue([guid(5)]); await field('迭代评审依据').setValue('Check all exact candidate originals'); await field('迭代送审原因').setValue('Ready for independent review'); await button('提交迭代评审').trigger('submit'); await flushPromises() }
beforeEach(() => {
  vi.resetAllMocks(); localStorage.clear(); localStorage.setItem(AUTH_EPOCH, 'first'); api.authenticated = true; api.denied = []; context = structuredClone(initial); receipt = undefined
  api.scope.mockResolvedValue(ok(scope)); api.context.mockImplementation(async () => ok(structuredClone(context))); api.reviewers.mockResolvedValue(ok([{ id: scope.actorId, name: 'Author' }, { id: guid(5), name: 'Independent reviewer' }]))
  api.roles.mockResolvedValue(ok([{ roleId: 73, roleName: 'Engineering professional' }]))
  api.submit.mockImplementation(async (_id: string, _etag: string, input: ReviewSubmitCommand) => {
    const submission = { submissionId: guid(9), roundId: guid(10), iteration: input.iteration, policy: input.policy, package: { owner: 'Main.Plm.IterationReviewPackage.v1', id: guid(9), version: '1', digest: 'd'.repeat(64) }, snapshotDigest: 'e'.repeat(64), dispatchState: 'PENDING', businessStage: 'IN_REVIEW' as const, applicationState: 'NOT_RECEIVED' as const }
    receipt = { operationId: input.operationId, iterationId: input.iteration.id, kind: 'SUBMIT', reference: { owner: 'Main.Plm.IterationReviewSubmission.v1', id: guid(9), version: '1', digest: 'f'.repeat(64) }, submission }
    context.submissions = [submission]; context.iteration.body.iteration!.stage = 'IN_REVIEW'; return ok(receipt)
  })
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_key: string, _options: unknown, action: (lock: object) => unknown) => action({}) } })
})
afterEach(() => { view?.unmount(); view = undefined })
it('submits all 21 displayed exact candidate versions and assigned independent reviewers', async () => {
  await start(); await submit(); expect(api.submit).toHaveBeenCalledTimes(1)
  expect(api.submit.mock.calls[0]!.slice(0, 2)).toEqual([reference.id, initial.etag]); expect(api.submit.mock.calls[0]![2]).toMatchObject({ iteration: reference, inputVersion: '2', candidates: candidates.map(c => c.reference), reviewers: [guid(5)] })
  expect(view!.text()).toContain('业务批准尚未应用'); expect(view!.text()).toContain('已进入评审'); expect(view!.emitted('changed')).toHaveLength(1); expect(pendingIterationReview(scope)).toBeNull()
})
it('retains the exact lost-response key and recovers without resubmitting private contents', async () => {
  const save = api.submit.getMockImplementation()!; api.submit.mockImplementationOnce(async (...args) => { await save(...args); throw new Error('Connection lost') })
  await start(); await submit(); const pending = pendingIterationReview(scope)!; expect(pending.operationId).toBe(receipt!.operationId)
  expect(localStorage.getItem(`cp6_iteration_review_operation_v1:${scope.environmentId}:${scope.evidenceMode}:${scope.tenantId}:${scope.actorId}`)).not.toContain('Check all exact')
  api.operation.mockResolvedValueOnce(ok({ operationId: pending.operationId, state: 'UNKNOWN' })); await click('查询原评审操作'); expect(pendingIterationReview(scope)).toEqual(pending)
  api.operation.mockResolvedValueOnce(ok({ operationId: pending.operationId, state: 'COMMITTED', result: receipt })); await click('查询原评审操作'); expect(pendingIterationReview(scope)).toBeNull(); expect(api.submit).toHaveBeenCalledTimes(1)
})
it('超限响应丢失后只用同一迭代原键的确定拒绝清理待恢复记录', async () => {
  api.submit.mockRejectedValueOnce(new Error('响应丢失'))
  await start(); await submit()
  const pending = pendingIterationReview(scope)!
  const rejection = { operationId: pending.operationId, state: 'REJECTED', errorCode: 'ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE', iterationId: reference.id }
  api.operation.mockResolvedValueOnce(ok({ ...rejection, iterationId: guid(200) }))
  await click('查询原评审操作'); expect(pendingIterationReview(scope)).toEqual(pending)
  api.operation.mockResolvedValueOnce(ok(rejection))
  await click('查询原评审操作'); expect(pendingIterationReview(scope)).toBeNull()
  expect(view!.text()).toContain('送审快照超过上限，原操作已拒绝')
  expect(api.submit).toHaveBeenCalledTimes(1)
})
it('切换停写是写入前拒绝，提示恢复条件且不要求查询原决定', async () => {
  api.submit.mockRejectedValueOnce({ response: { status: 409, data: { message: 'ITERATION_REVIEW_ROUTE_PAUSED' } } })
  await start(); await submit()
  expect(view!.text()).toContain('审批路由已暂停，未发起送审。请在管理员恢复后重新读取迭代。')
  expect(view!.text()).not.toContain('查询原评审操作')
  expect(pendingIterationReview(scope)).toBeNull()
})
it('收到送审超限的 422 后清除原键', async () => {
  api.submit.mockRejectedValueOnce({ response: { status: 422, data: { message: 'ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE' } } })
  await start(); await submit()
  expect(api.submit).toHaveBeenCalledTimes(1)
  expect(pendingIterationReview(scope)).toBeNull()
  expect(api.operation).not.toHaveBeenCalled()
})
it('rejects an apparent business-approved receipt and retains recovery', async () => {
  const save = api.submit.getMockImplementation()!; api.submit.mockImplementationOnce(async (...args) => { const v = await save(...args); return ok({ ...v.data, submission: { ...v.data.submission, applicationState: 'APPLIED' } }) })
  await start(); await submit(); expect(pendingIterationReview(scope)).not.toBeNull(); expect(view!.text()).toContain('返回结果与原评审操作不一致')
})
it.each(['source', 'stage', 'version'])('blocks submission when the displayed %s is no longer eligible', async issue => {
  if (issue === 'source') context.candidates[0]!.sourceDrift = 'CHANGED'
  if (issue === 'stage') context.iteration.body.iteration!.stage = 'IN_REVIEW'
  if (issue === 'version') context.iteration.reference.digest = 'f'.repeat(64)
  await start(); expect((button('提交迭代评审').element.closest('fieldset') as HTMLFieldSetElement).disabled).toBe(true); await button('提交迭代评审').trigger('submit'); expect(api.submit).not.toHaveBeenCalled()
})
it('clears private candidates and ignores late responses after identity changes', async () => {
  let release!: (value: ReturnType<typeof ok<ReviewContext>>) => void; api.context.mockReturnValueOnce(new Promise(resolve => { release = resolve }))
  await start(); api.authenticated = false; localStorage.setItem(AUTH_EPOCH, 'second'); window.dispatchEvent(new Event(AUTH_EVENT)); release(ok(initial)); await flushPromises()
  expect(view!.text()).not.toContain('Private engineering'); expect(view!.text()).not.toContain('Complete source difference'); expect(api.submit).not.toHaveBeenCalled()
})
it('uses explicitly selected professional policy, dates and rejection disposition', async () => {
  await start(); await click('读取可用角色'); await field('要求编号 1').setValue('TECH'); await field('审查内容 1').setValue('Complete native sources'); await field('专业角色 1').setValue('73')
  await field('不通过处理').setValue('REJECT'); await field('评审规则生效时间').setValue('2026-10-28T09:00'); await field('评审规则截止时间').setValue('2026-10-29T09:00'); await field('评审规则登记原因').setValue('Professional policy')
  api.policy.mockImplementation(async (_id, _etag, input) => ok({ operationId: input.operationId, iterationId: reference.id, kind: 'POLICY', reference: policy.reference }))
  await button('保存评审规则').trigger('submit'); await flushPromises(); expect(api.policy.mock.calls[0]![2]).toMatchObject({ rejectDisposition: 'REJECT', separateAuthorAndReviewer: true, requirements: [{ code: 'TECH', description: 'Complete native sources', roleId: 73, minimumApprovals: 1 }] }); expect(pendingIterationReview(scope)).toBeNull()
})
it('respects independent write permissions', async () => { api.denied = ['plm-engineering-iteration:review-policy', 'plm-engineering-iteration:review-submit']; await start(); expect(view!.text()).not.toContain('保存评审规则'); expect(view!.text()).not.toContain('提交迭代评审') })

it('当前来源读权和权限版本同时约束整个候选集与在途原件', async () => {
  await start()
  expect(view!.text()).toContain('Complete source difference')
  let release!: (v: ReturnType<typeof ok<ReviewContext>>) => void
  api.context.mockReturnValueOnce(new Promise(resolve => { release = resolve }))
  await click('刷新送审状态')
  api.denied = ['quality-specification:query']
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  release(ok(initial))
  await flushPromises()
  expect(view!.text()).not.toContain('Complete source difference')
  await click('刷新送审状态')
  expect(view!.text()).not.toContain('Private independent review requirement')
  expect(api.submit).not.toHaveBeenCalled()
})
it('持锁核对期间记录变为只读时不登记送审原键', async () => {
  await start()
  let release!: (v: ReturnType<typeof ok<typeof scope>>) => void
  api.scope.mockReturnValueOnce(new Promise(resolve => { release = resolve }))
  await submit()
  await view!.setProps({ iteration: { ...doc, isCurrent: false } })
  release(ok(scope)); await flushPromises()
  expect(api.submit).not.toHaveBeenCalled()
  expect(pendingIterationReview(scope)).toBeNull()
})
it.each([[422,false],[409,false],[423,true],[503,true]])('送审 HTTP %i 后按确定性处理恢复键', async (status, keep) => {
  await start()
  api.submit.mockRejectedValueOnce({ response: { status } })
  await submit()
  expect(pendingIterationReview(scope) !== null).toBe(keep)
})

it('明确显示需求已有后继版本并保留本轮冻结输入', async () => {
  context.hasRequirementSuccessor = true
  await start()
  expect(view!.text()).toContain('需求集已有新版本')
  expect(view!.text()).toContain('输入版本 2')
  expect(api.submit).not.toHaveBeenCalled()
})

function round(n: number): ReviewDetail['submission'] {
  return { submissionId: guid(n), roundId: guid(n + 10), iteration: reference, policy: policy.reference,
    package: { ...reference, owner: 'Main.Plm.IterationReviewPackage.v1', id: guid(n) },
    snapshotDigest: reference.digest, dispatchState: 'PENDING', businessStage: 'IN_REVIEW', applicationState: 'NOT_RECEIVED' }
}
function issue(n: number, revision: string, text: string): ReviewContext['issues'][number] {
  return { id: guid(n), iterationId: reference.id, submissionId: guid(20), revision, text,
    target: { kind: 'PROCESS', candidate: null, path: null }, authorId: guid(6), responsibleId: guid(7),
    dueDate: '2026-12-01', severity: 'BLOCKING', state: 'OPEN', verifiedBy: null, responses: [] }
}
function frozenDetail(submission: ReviewDetail['submission'], issues: ReviewDetail['package']['issues']): ReviewDetail {
  return { requiredReadActions: initial.requiredReadActions, submission, package: { iteration: reference, issues,
    candidates: [], reviewers: [], reviewBasis: '原轮依据' }, snapshot: { aggregate: { aggregateDigest: reference.digest },
    binding: { technicalManifestDigest: null } }, originalSnapshot: '{}', originalSubmission: '{}' }
}
it.each(['新增', '修订', '移除'] as const)('送审后%s问题时，当前包和旧包各自保留冻结版本', async action => {
  const old = round(20), current = round(21)
  const snapshots = [issue(30, '1', '旧轮原文'), issue(30, '2', '本轮原文')]
  context.submissions = [old, current]
  context.iteration.body.iteration!.stage = 'IN_REVIEW'
  context.iteration.body.iteration!.currentReview = { submissionId: current.submissionId, roundId: current.roundId, bindingId: guid(90), package: current.package }
  context.issues = [snapshots[1]!]
  api.detail.mockImplementation(async (_: string, id: string) => {
    const index = id === old.submissionId ? 0 : 1
    return ok(frozenDetail(context.submissions[index]!, [snapshots[index]!]))
  })
  await start(true)
  expect(view!.find('[aria-label="本次送审包含的问题"]').exists()).toBe(false)
  if (action === '新增') context.issues.push(issue(31, '1', '后来新增'))
  if (action === '修订') context.issues = [issue(30, '3', '后来修改')]
  if (action === '移除') context.issues = []
  for (const index of [1, 0, 1]) {
    const buttons = view!.findAll('button').filter(b => b.text() === '查看冻结评审包')
    await buttons[index]!.trigger('click')
    await flushPromises()
    const frozen = view!.get('[aria-label="本次送审包含的问题"]')
    const changes = view!.get('[aria-label="送审后变化"]').text()
    expect(frozen.findAll('p').map(p => p.text())).toEqual([`${snapshots[index]!.text} · 版本 ${snapshots[index]!.revision}`])
    if (action === '新增') {
      expect(changes).toContain('新增：后来新增 · 版本 1')
      expect(changes.includes('修订：本轮原文')).toBe(index === 0)
    } else if (action === '修订') expect(changes).toContain(`修订：后来修改 · 版本 ${index + 1} → 3`)
    else expect(changes).toContain(`当前集合已移除：${snapshots[index]!.text} · 冻结版本 ${index + 1}`)
  }
})
it('冻结时无问题的包不采用当前新增问题，撤权后清除两份展示', async () => {
  const submission = round(20)
  context.submissions = [submission]
  context.issues = [issue(40, '1', '冻结后新增')]
  api.detail.mockResolvedValue(ok(frozenDetail(submission, [])))
  await start(true)
  await click('查看冻结评审包')
  expect(view!.get('[aria-label="本次送审包含的问题"]').text()).toContain('此包冻结时没有问题')
  expect(view!.get('[aria-label="送审后变化"]').text()).toContain('新增：冻结后新增')
  api.denied = ['quality-specification:query']
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  await flushPromises()
  expect(view!.text()).not.toContain('冻结后新增')
  expect(view!.find('[aria-label="本次送审包含的问题"]').exists()).toBe(false)
})
