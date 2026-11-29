import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { defineComponent, h, nextTick, reactive, ref } from 'vue'
import type { ReviewDetail } from '@/api/plm/iterationReview'
import type { BusinessGrantCommand, IssueCommand } from '@/api/plm/iterationReviewActions'
const api = vi.hoisted(() => ({ context: vi.fn(), issues: vi.fn(), issue: vi.fn(), apply: vi.fn(), withdraw: vi.fn(), businessGrants: vi.fn(), grantBusiness: vi.fn(), tasks: vi.fn(), decide: vi.fn(), operation: vi.fn(), decisionOperation: vi.fn(), reviewers: vi.fn(), scope: vi.fn(), list: vi.fn(), read: vi.fn(), authenticated: true, denied: [] as string[] }))
vi.mock('@/api/plm/iterationReviewActions', () => ({ iterationReviewActions: api }))
vi.mock('@/api/plm/iterationReview', () => ({ iterationReviewApi: api }))
vi.mock('@/api/plm/engineeringIteration', () => ({ engineeringIterationApi: api }))
vi.mock('@/api/plm/controlledDocument', () => ({ documentApi: api }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: (key: string) => !api.denied.includes(key) }) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => api.authenticated }))
import Panel from './IterationReviewActionsPanel.vue'
import { pendingIterationAction } from '@/auth/iterationReviewActionRecovery'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`
const scope = { environmentId: id(99), evidenceMode: 'DEMO' as const, tenantId: id(1), actorId: id(2) }, ok = <T,>(data: T) => ({ code: 0, data })
const candidate = { owner: 'Main.Plm.IterationCandidate.v1', id: id(8), version: '2', digest: 'a'.repeat(64) }
const detail = { submission: { submissionId: id(4), roundId: id(5) }, package: { iteration: { id: id(3) }, reviewers: [id(6)], candidates: [{ reference: candidate, original: { definition: { title: 'Exact native candidate' } } }] } } as unknown as ReviewDetail
const receipt = { receiptId: id(7), submissionId: id(4), producerOwner: 'Main.Plm.EngineeringIteration.v1', action: 'PLM_ITER_REVIEW_DECISION', application: 'BLOCKED', outcomeCode: 'BLOCKED_OPEN_ISSUES', receiptRevision: '1', subject: { subjectId: id(5) } }
let view: VueWrapper | undefined
it('只有有效的本轮验证委托可代评审人核销，写入保留委托人和准确问题版本', async () => {
  api.issues.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), etag: '"i"',
    issues: [{ id: id(20), submissionId: id(4), text: '尺寸复核', severity: 'BLOCKING', state: 'RESPONDED',
      revision: '2', authorId: id(11), responsibleId: id(12), target: { kind: 'PROCESS' },
      responses: [{ id: id(21), actorId: id(12), text: '提供测量依据', evidence: [], correctiveNote: false }] }] }))
  const grant = { grantId: id(15), submissionId: detail.submission.submissionId, grantorId: id(6), delegateId: scope.actorId, enabled: true, fromUtc: '2020-01-01Z', toUtc: '2090-01-01Z' }
  api.businessGrants.mockResolvedValueOnce(ok([{ ...grant, actions: ['review-apply'] }]))
    .mockResolvedValueOnce(ok([{ ...grant, actions: ['review-issue-verify'] }]))
  await start()
  await click('读取本轮业务委派')
  await field('业务委托人').setValue(id(6))
  expect(button('独立验证关闭')).toBeUndefined()
  await click('读取本轮业务委派')
  await click('独立验证关闭')
  await field('问题处理内容').setValue('准确位置已核对')
  await field('问题处理原因').setValue('按本轮授权验证')
  api.issue.mockImplementation(async (_id, _etag, cmd: IssueCommand) => ok({ operationId: cmd.operationId, iterationId: id(3),
    issue: { id: cmd.issueId, iterationId: id(3), submissionId: cmd.submissionId, revision: '3' } }))
  await button('保存问题处理').trigger('submit')
  await flushPromises()
  expect(api.issue).toHaveBeenCalledWith(id(3), '"i"', expect.objectContaining({ action: 'VERIFY', expectedRevision: '2', issueId: id(20) }), id(6))
  expect(pendingIterationAction(scope)).toBeNull()
})
const button = (s: string) => view!.findAll('button').find(v => v.text() === s)!
const field = (s: string) => view!.get(`[aria-label="${s}"]`)
async function click(s: string) { await button(s).trigger('click'); await flushPromises() }
async function start(round = detail) { view = mount(Panel, { props: { iterationId: id(3), detail: round, submissions: [round.submission], currentSubmission: id(4), scope } }); await flushPromises() }
beforeEach(() => {
  vi.resetAllMocks(); localStorage.clear(); localStorage.setItem(AUTH_EPOCH, 'first'); api.authenticated = true; api.denied = []
  api.scope.mockResolvedValue(ok(scope)); api.context.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), submissionId: id(4), etag: '"application-original"', businessStage: 'IN_REVIEW', controlRowVersion: 'AAAAAAAAAAE=', decision: 'APPROVED', receipt: null })); api.issues.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), etag: '"issues-original"', issues: [] })); api.tasks.mockResolvedValue([]); api.reviewers.mockResolvedValue(ok([{ id: id(2), name: 'Author' }, { id: id(6), name: 'Independent reviewer' }]))
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_a: string, _b: unknown, action: (lock: object) => unknown) => action({}) } })
})
afterEach(() => { view?.unmount(); view = undefined })

function verificationRound(listed: boolean): ReviewDetail {
  return { ...detail, package: { ...detail.package, reviewers: listed ? [scope.actorId] : [id(6)] } }
}
const grantCheckbox = (label: string) => view!.findAll('label').find(w => w.text() === label)!.get('input')
async function prepareVerificationGrant() {
  api.businessGrants.mockResolvedValue(ok([]))
  const round = reactive(verificationRound(true))
  await start(round)
  await grantCheckbox('允许撤回').setValue(false)
  await grantCheckbox('允许独立验证问题').setValue(true)
  await field('业务受托人').setValue(id(6))
  await field('业务委派生效时间').setValue('2026-11-02T10:00')
  await field('业务委派结束时间').setValue('2026-11-03T10:00')
  await field('业务委派原因').setValue('委托核对本轮试验依据')
  return round
}

it.each([
  { action: false, listed: true }, { action: true, listed: false }, { action: false, listed: false },
])('原键登记前复核授权人资格：动作 $action、冻结名单 $listed', async ({ action, listed }) => {
  const round = await prepareVerificationGrant()
  let resume!: (value: ReturnType<typeof ok<typeof scope>>) => void
  api.scope.mockReturnValueOnce(new Promise(resolve => { resume = resolve }))
  api.grantBusiness.mockRejectedValue(new Error('拒绝响应丢失'))
  const writes = vi.spyOn(Storage.prototype, 'setItem')
  try {
    await button('保存业务授权').trigger('submit')
    await flushPromises()
    expect(api.scope).toHaveBeenCalledTimes(1)
    if (!action) api.denied.push('plm-engineering-iteration:review-issue-verify')
    if (!listed) round.package.reviewers.splice(0)
    view!.vm.$forceUpdate()
    await nextTick()
    expect(grantCheckbox('允许独立验证问题').element.disabled).toBe(true)
    expect(button('保存业务授权').element.disabled).toBe(true)
    resume(ok(scope))
    await flushPromises()
    expect(writes).not.toHaveBeenCalled()
    expect(api.grantBusiness).not.toHaveBeenCalled()
    expect(pendingIterationAction(scope)).toBeNull()
  } finally { writes.mockRestore() }
})

it.each(['成功', '403', '403 时原键已更换', '503', '拒绝响应丢失'])('合格评审人授予核销权限后按原键处理：%s', async outcome => {
  await prepareVerificationGrant()
  expect(grantCheckbox('允许独立验证问题').element.disabled).toBe(false)
  let recorded: ReturnType<typeof pendingIterationAction> = null
  api.grantBusiness.mockImplementation(async (_iteration: string, command: BusinessGrantCommand) => {
    recorded = pendingIterationAction(scope)
    if (outcome === '成功') return ok({ operationId: command.operationId, grant: {
      iterationId: id(3), submissionId: id(4), grantorId: scope.actorId, grantId: id(40) } })
    if (outcome === '403 时原键已更换') {
      const key = Object.keys(localStorage).find(k => localStorage.getItem(k) === JSON.stringify(recorded))!
      localStorage.setItem(key, JSON.stringify({ ...recorded, operationId: id(41) }))
    }
    if (outcome === '拒绝响应丢失') throw new Error(outcome)
    throw { response: { status: outcome === '503' ? 503 : 403 } }
  })
  await button('保存业务授权').trigger('submit')
  await flushPromises()
  expect(api.grantBusiness).toHaveBeenCalledExactlyOnceWith(id(3), expect.objectContaining({
    delegateId: id(6), submissionId: id(4), actions: ['review-issue-verify'], enabled: true,
  }))
  expect(recorded).toMatchObject({ operationId: api.grantBusiness.mock.calls[0]![1].operationId, submissionId: id(4), kind: 'BUSINESS_GRANT' })
  expect(view!.emitted('changed')?.length ?? 0).toBe(outcome === '成功' ? 1 : 0)
  if (outcome === '成功' || outcome === '403') expect(pendingIterationAction(scope)).toBeNull()
  else if (outcome === '403 时原键已更换') expect(pendingIterationAction(scope)?.operationId).toBe(id(41))
  else expect(pendingIterationAction(scope)).toEqual(recorded)
})

it('不在冻结名单的原授权人仍可按原版本撤销本人的核销委托', async () => {
  const grant = { grantId: id(40), version: id(41), revision: '1', grantorId: scope.actorId, delegateId: id(6),
    submissionId: id(4), iterationId: id(3), enabled: true, actions: ['review-issue-verify'],
    fromUtc: '2026-11-02T10:00:00Z', toUtc: '2026-11-03T10:00:00Z' }
  api.businessGrants.mockResolvedValue(ok([grant]))
  api.grantBusiness.mockImplementation(async (_iteration, command) => ok({ operationId: command.operationId, grant: { ...grant, enabled: false } }))
  await start()
  await click('读取本轮业务委派')
  expect(grantCheckbox('允许独立验证问题').element.disabled).toBe(true)
  await field('业务委派原因').setValue('撤销本人的旧授权')
  await click('撤销授权')
  expect(api.grantBusiness).toHaveBeenCalledExactlyOnceWith(id(3), expect.objectContaining({
    grantId: grant.grantId, expectedVersion: grant.version, actions: grant.actions, enabled: false }))
  expect(pendingIterationAction(scope)).toBeNull()
})
it('keeps a committed application result when its changed event makes the parent temporarily busy', async () => {
  const parentBusy = ref(false), applied = { ...receipt, application: 'APPLIED', outcomeCode: 'ITERATION_APPROVED', receiptRevision: '2' }
  api.apply.mockImplementation(async (_id, _etag, command) => {
    api.context.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), submissionId: id(4), businessStage: 'REVIEW_APPROVED', decision: 'APPROVED', receipt: applied }))
    return ok({ operationId: command.operationId, objectId: id(3), receipt: applied })
  })
  view = mount(defineComponent({ setup: () => () => h(Panel, { iterationId: id(3), detail, submissions: [detail.submission], currentSubmission: id(4), scope, disabled: parentBusy.value, onChanged: () => { parentBusy.value = true } }) }))
  await flushPromises(); await field('迭代批准应用原因').setValue('Apply then refresh parent')
  await button('应用本轮审批决定').trigger('submit'); await flushPromises()
  expect(parentBusy.value).toBe(true)
  expect(view.find('[role="alert"]').exists()).toBe(false)
  expect(view.text()).toContain('回执版本 2'); expect(view.text()).toContain('当前业务阶段：评审批准')
  expect(pendingIterationAction(scope)).toBeNull()
  parentBusy.value = false; await flushPromises()
  expect(view.text()).toContain('回执版本 2'); expect(api.apply).toHaveBeenCalledTimes(1)
})
it('creates exact round business authorization and retains only original recovery identifiers after a lost response', async () => {
  api.businessGrants.mockResolvedValue(ok([])); api.grantBusiness.mockRejectedValue(new Error('lost grant acknowledgement'))
  await start(); await field('业务受托人').setValue(id(6)); await field('业务委派生效时间').setValue('2026-11-02T10:00'); await field('业务委派结束时间').setValue('2026-11-03T10:00'); await field('业务委派原因').setValue('Private exact-round authorization')
  await button('保存业务授权').trigger('submit'); await flushPromises()
  expect(api.grantBusiness).toHaveBeenCalledTimes(1); expect(api.grantBusiness.mock.calls[0]?.[1]).toMatchObject({ submissionId: id(4), delegateId: id(6), fromUtc: '2026-11-02T10:00:00.000Z', actions: ['review-withdraw'], grantId: null })
  const pending = pendingIterationAction(scope)!; expect(pending.kind).toBe('BUSINESS_GRANT'); expect(JSON.stringify(localStorage)).not.toContain('Private exact-round authorization')
  api.operation.mockResolvedValue(ok({ operationId: pending.operationId, state: 'UNKNOWN' })); await click('查询原处理结果'); expect(pendingIterationAction(scope)).toEqual(pending); expect(api.grantBusiness).toHaveBeenCalledTimes(1)
})
it('requires explicit withdrawal reauthorization and links its new command to the exact blocked predecessor', async () => {
  api.context.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), submissionId: id(4), etag: '"current"', businessStage: 'IN_DESIGN', controlRowVersion: 'AAAAAAAAAAI=', decision: null, receipt: null,
    withdrawalAuthorizations: [{ commandId: id(30), previousCommandId: null, state: 'BLOCKED', actualHandlerId: id(6), requesterId: id(2), grantId: id(31), grantRevision: '1' }] }))
  api.businessGrants.mockResolvedValue(ok([{ grantId: id(32), submissionId: detail.submission.submissionId, grantorId: id(6), delegateId: scope.actorId, enabled: true, fromUtc: '2000-01-01T00:00:00Z', toUtc: '2100-01-01T00:00:00Z', actions: ['review-withdraw'] }]))
  api.withdraw.mockRejectedValue(new Error('lost new command')); await start(); expect(api.withdraw).not.toHaveBeenCalled(); await click('读取本轮业务委派'); await field('业务委托人').setValue(id(6)); await field('撤回重新授权原因').setValue('Current new authority')
  await button('以当前身份明确重新授权撤回').trigger('submit'); await flushPromises()
  expect(api.withdraw).toHaveBeenCalledTimes(1); expect(api.withdraw.mock.calls[0]?.slice(0, 3)).toEqual([id(3), id(4), 'AAAAAAAAAAI=']); expect(api.withdraw.mock.calls[0]?.slice(4)).toEqual([id(6), id(30)])
  expect(pendingIterationAction(scope)).toMatchObject({ kind: 'WITHDRAWAL', targetId: id(30) }); expect(view!.text()).not.toContain('实际操作人')
})
it('uses the separate explicit application authorization endpoint only after the user requests it', async () => {
  api.context.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), submissionId: id(4), etag: '"blocked"', businessStage: 'IN_REVIEW', decision: 'APPROVED', receipt }))
  api.apply.mockRejectedValue(new Error('unknown explicit authorization')); await start(); expect(api.apply).not.toHaveBeenCalled(); await field('迭代批准应用原因').setValue('Take current responsibility'); await click('以当前身份明确重新授权应用')
  expect(api.apply).toHaveBeenCalledTimes(1); expect(api.apply.mock.calls[0]?.[2]).toMatchObject({ expectedReceiptId: id(7), reason: 'Take current responsibility' }); expect(api.apply.mock.calls[0]?.[4]).toBe(true)
})
it('creates a blocking issue at the selected exact candidate and assigned project member', async () => {
  api.issue.mockImplementation(async (_id, _etag, c: IssueCommand) => ok({ operationId: c.operationId, iterationId: id(3), issue: { id: c.issueId, iterationId: id(3), submissionId: c.submissionId, revision: '1' } }))
  await start(); await click('登记评审问题'); await field('评审问题位置').setValue(id(8)); await field('候选字段路径').setValue('/definition/changeSummary'); await field('问题责任人').setValue(id(6)); await field('问题截止日期').setValue('2026-11-01'); await field('问题处理内容').setValue('Clarify source'); await field('问题处理原因').setValue('Independent review'); await button('保存问题处理').trigger('submit'); await flushPromises()
  expect(api.issue.mock.calls[0]?.slice(0, 2)).toEqual([id(3), '"issues-original"']); expect(api.issue.mock.calls[0]?.[2]).toMatchObject({ action: 'CREATE', target: { kind: 'CANDIDATE', candidate, path: '/definition/changeSummary' }, responsibleId: id(6), dueDate: '2026-11-01' }); expect(pendingIterationAction(scope)).toBeNull()
})
it('retains a lost application result and recovers BLOCKED without resubmission or false approval', async () => {
  api.apply.mockRejectedValueOnce(new Error('Connection lost')); await start(); await field('迭代批准应用原因').setValue('Apply exact round'); await button('应用本轮审批决定').trigger('submit'); await flushPromises(); const p = pendingIterationAction(scope)!
  api.operation.mockResolvedValueOnce(ok({ operationId: p.operationId, state: 'COMMITTED', result: { operationId: p.operationId, objectId: id(3), receipt } })); api.context.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), submissionId: id(4), businessStage: 'IN_REVIEW', decision: 'APPROVED', receipt })); await click('查询原处理结果')
  expect(api.apply).toHaveBeenCalledTimes(1); expect(pendingIterationAction(scope)).toBeNull(); expect(view!.text()).toContain('待解除阻塞'); expect(view!.text()).not.toContain('业务应用：已应用')
})
it('uses the actual control row version and only the human command/reason for withdrawal', async () => {
  api.withdraw.mockImplementation(async (_id, _submission, _version, c) => ok({ operationId: c.commandId, iterationId: id(3), state: 'WITHDRAWN', transportCommandId: id(11), appliedReceipt: null, fact: { ownerCommandId: c.commandId, owner: 'Main.Plm.EngineeringIteration.v1', submissionId: id(4), subject: { subjectId: id(5) }, scope, actor: { actualHandlerId: scope.actorId } } }))
  await start(); await field('迭代撤回原因').setValue('Correct exact package'); await button('撤回本轮评审').trigger('submit'); await flushPromises()
  expect(api.withdraw.mock.calls[0]?.slice(0, 3)).toEqual([id(3), id(4), 'AAAAAAAAAAE=']); expect(Object.keys(api.withdraw.mock.calls[0]?.[3]).sort()).toEqual(['commandId', 'reason']); expect(pendingIterationAction(scope)).toBeNull()
})
it('hides independent verification from the author or responder and respects write permissions', async () => {
  api.issues.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), etag: '"i"', issues: [{ id: id(20), submissionId: id(4), text: 'Private issue', severity: 'BLOCKING', state: 'RESPONDED', responsibleId: scope.actorId, authorId: id(6), target: { kind: 'PROCESS' }, responses: [{ id: id(21), actorId: scope.actorId, text: 'Response', evidence: [], correctiveNote: false }] }] })); api.denied = ['plm-engineering-iteration:review-withdraw', 'plm-engineering-iteration:review-apply']; await start()
  expect(view!.text()).not.toContain('独立验证关闭'); expect(view!.text()).not.toContain('撤回本轮评审'); expect(view!.text()).not.toContain('应用本轮审批决定')
})
it('discards late private content after identity changes', async () => {
  let release!: (v: unknown) => void; api.context.mockReturnValueOnce(new Promise(resolve => { release = resolve })); await start(); api.authenticated = false; localStorage.setItem(AUTH_EPOCH, 'second'); window.dispatchEvent(new Event(AUTH_EVENT)); release(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), submissionId: id(4), businessStage: 'IN_REVIEW', decision: 'APPROVED' })); await flushPromises()
  expect(view!.text()).not.toContain('当前业务阶段'); expect(api.issues).not.toHaveBeenCalled(); expect(api.apply).not.toHaveBeenCalled()
})
it('submits the original native task versions and explicit professional comment', async () => {
  const task = { taskId: id(25), instanceId: id(26), taskStatus: 0, instanceStatus: 0, taskRowVersion: 'task-v1', instanceRowVersion: 'instance-v1' }
  api.tasks.mockResolvedValue([{ submissionId: id(4), iterationId: id(3), task }]); api.decide.mockImplementation(async (_task, c) => ({ commandId: c.commandId, state: 'COMPLETED', result: { voteId: id(27), decisionId: null, task }, queryRef: `/api/oa/tasks/decision-commands/${c.commandId}` }))
  await start(); await field('迭代评审待办').setValue(id(25)); await field('迭代评审结论').setValue('reject'); await field('迭代专业意见').setValue('Exact technical gap identified'); await button('提交专业评审').trigger('submit'); await flushPromises()
  expect(api.decide).toHaveBeenCalledWith(id(25), expect.objectContaining({ decision: 'reject', comment: 'Exact technical gap identified', taskRowVersion: 'task-v1', instanceRowVersion: 'instance-v1' })); expect(pendingIterationAction(scope)).toBeNull()
})
it('re-reads the exact controlled document before attaching it to the original issue response', async () => {
  const issue = { id: id(20), iterationId: id(3), submissionId: id(4), revision: '9007199254740993', text: 'Clarify clearance', severity: 'BLOCKING', state: 'OPEN', responsibleId: scope.actorId, authorId: id(6), target: { kind: 'PROCESS' }, responses: [] }
  const document = { tenantId: scope.tenantId, reference: { owner: 'Main.Plm.ControlledDocument.v1', id: id(28), version: '4', digest: 'b'.repeat(64) }, body: { name: 'Exact source proof' }, state: 'APPROVED', readiness: 'CONTROLLED' }
  api.issues.mockResolvedValue(ok({ requiredReadActions: ['plm-engineering-iteration:query'], iterationId: id(3), etag: '"issues-original"', issues: [issue] })); api.list.mockResolvedValue(ok([document])); api.read.mockResolvedValue(ok(document)); api.issue.mockImplementation(async (_id, _etag, c) => ok({ operationId: c.operationId, iterationId: id(3), issue: { ...issue, revision: '9007199254740994' } }))
  await start(); await click('答复问题'); await click('查找证据文件'); await click('采用准确版本'); await field('问题处理内容').setValue('See approved evidence'); await field('问题处理原因').setValue('Answer original concern'); await button('保存问题处理').trigger('submit'); await flushPromises()
  expect(api.read).toHaveBeenCalledWith(id(28), '4'); expect(api.issue.mock.calls[0]?.[2]).toMatchObject({ action: 'RESPOND', issueId: id(20), expectedRevision: '9007199254740993', evidence: [document.reference] }); expect(pendingIterationAction(scope)).toBeNull()
})

it('等待原范围复核时切换为只读，不登记业务应用原键', async () => {
  await start()
  let release!: (value: ReturnType<typeof ok<typeof scope>>) => void
  api.scope.mockReturnValueOnce(new Promise(resolve => { release = resolve }))
  await field('迭代批准应用原因').setValue('核对本轮证据')
  await button('应用本轮审批决定').trigger('submit')
  await flushPromises()
  await view!.setProps({ readOnly: true })
  release(ok(scope))
  await flushPromises()
  expect(api.apply).not.toHaveBeenCalled()
  expect(pendingIterationAction(scope)).toBeNull()
})
