import { beforeEach, afterEach, it, expect, vi } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
const api = vi.hoisted(() => ({ scope: vi.fn(), list: vi.fn(), read: vi.fn(), choices: vi.fn(), freeze: vi.fn(), cancel: vi.fn(), cancelOperation: vi.fn(), successor: vi.fn(), operation: vi.fn(), usage: vi.fn(), diff: vi.fn(), iterations: vi.fn(), releases: vi.fn(), requestRelease: vi.fn(), releaseReceipt: vi.fn(), sites: vi.fn(), authenticated: true, denied: [] as string[] }))
vi.mock('@/api/plm/engineeringBaselines', () => ({ baselineApi: api }))
vi.mock('@/api/plm/engineeringIteration', () => ({ engineeringIterationApi: { list: api.iterations, sites: api.sites } }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: (key: string) => !api.denied.includes(key), loadMyActions: vi.fn() }) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => api.authenticated }))
import View from './EngineeringBaselinesView.vue'
import { baselineStorageKey, pendingBaseline, type PendingBaseline } from '@/auth/baselineRecovery'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`, ref = (owner: string, n: number) => ({ owner, id: id(n), version: '1', digest: 'a'.repeat(64) }), ok = <T,>(data: T) => ({ code: 0, data })
const scope = { environmentId: id(1), tenantId: id(2), actorId: id(3), evidenceMode: 'DEMO' }, revision = ref('Main.Plm.EngineeringRevision.v1', 5), candidate = ref('Main.Plm.EngineeringCandidateDraft.v1', 6), baseline = ref('Main.Plm.EngineeringBaseline.v1', 7)
const check = { command: { revision, candidate, expectedEtag: id(10) }, input: { configuration: { reference: ref('Main.Plm.EngineeringConfigurationDraft.v1', 11) } }, manifest: { originalJson: 'precise native technical original', digest: 'b'.repeat(64) }, state: 'PASS' }
const choice = { readActions: ['plm-engineering-baseline:query', 'plm-engineering-revision:query'], iterationId: id(4), submission: { submissionId: id(12), roundId: id(13), package: { ...ref('Main.Plm.IterationReviewPackage.v1', 12), digest: 'c'.repeat(64) } }, application: { businessStage: 'REVIEW_APPROVED', decision: 'APPROVED', receipt: { receiptId: id(14), application: 'APPLIED', outcomeCode: 'ITERATION_APPROVED' } }, candidates: [{ isCurrent: true, sourceDrift: 'UNCHANGED', reference: ref('Main.Plm.IterationCandidate.v1', 15), original: { definition: { title: '准确方案', engineeringRevision: revision, engineeringCandidate: candidate, technicalSource: check, sourceCheck: ref('Main.Plm.EngineeringSourceCheck.v1', 16) } } }] }
const view = { canStartSuccessor: true, readActions: ['plm-engineering-baseline:query', 'plm-engineering-revision:query'], reference: baseline, original: { ...scope, manifest: { digest: 'b'.repeat(64) }, frozenAt: '2026-10-28T12:00:00Z', command: { revision, expectedEtag: id(10) }, revision: { revisionCode: 'ENG-42' }, outputApplicability: 'NOT_APPLICABLE_BY_APPROVED_POLICY' }, originalJson: 'exact historical baseline original', outputBinding: null, sourceStatus: 'CHANGED', changes: ['CHECK_POLICY_CHANGED'], state: 'FROZEN', release: 'NOT_REQUESTED', verification: 'NOT_REQUESTED' }
const receipt = (operationId: string) => ({ operationId, baseline, originalOperationId: operationId, state: 'ACCEPTED', technicalManifestDigest: 'b'.repeat(64), outputBindingDigest: null, resultIntentId: id(17) })
let wrapper: VueWrapper | undefined
const button = (name: string) => wrapper!.findAll('button').find(x => x.text() === name)!
async function click(name: string) { await button(name).trigger('click'); await flushPromises() }
async function selectCandidate() { wrapper = mount(View); await flushPromises(); await wrapper.get('form').trigger('submit'); await flushPromises(); await wrapper.get('[aria-label="实际迭代"]').setValue(id(4)); await flushPromises(); await wrapper.get('[aria-label="准确评审候选"]').setValue('0'); await wrapper.get('[aria-label="冻结原因"]').setValue('Exact approved original') }
beforeEach(() => {
  vi.resetAllMocks(); localStorage.clear(); localStorage.setItem(AUTH_EPOCH, 'one'); api.authenticated = true; api.denied = []
  api.scope.mockResolvedValue(ok(scope)); api.list.mockResolvedValue(ok([view])); api.read.mockResolvedValue(ok(view)); api.choices.mockResolvedValue(ok([choice])); api.iterations.mockResolvedValue(ok([{ isCurrent: true, missing: [], tenantId: scope.tenantId, requiredReadActions: ['plm-engineering-iteration:query'], reference: { id: id(4) }, body: { name: '真实迭代', number: 'ITER-42' } }]))
  api.freeze.mockImplementation(async c => ok(receipt(c.operationId))); api.usage.mockResolvedValue(ok([{ readActions: view.readActions, owner: 'REL/VER/WO/SCHED', status: 'UNKNOWN', references: [], reason: 'Not yet adopted' }]))
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_: string, __: unknown, work: (lock: object) => unknown) => work({}) } })
})
afterEach(() => { wrapper?.unmount(); wrapper = undefined; vi.useRealTimers() })
it('submits the actual applied round, both exact candidates and independent technical and review digests', async () => {
  await selectCandidate(); await click('冻结准确候选'); expect(api.freeze).toHaveBeenCalledOnce()
  expect(api.freeze.mock.calls[0]![0]).toMatchObject({ iterationId: id(4), sourceCandidate: choice.candidates[0]!.reference, revision, engineeringCandidate: candidate, reviewSubmissionId: id(12), reviewRoundId: id(13), applicationReceiptId: id(14), technicalManifestDigest: 'b'.repeat(64), reviewPackageDigest: 'c'.repeat(64), expectedEtag: id(10), configuration: check.input.configuration.reference })
  expect(pendingBaseline(scope)).toBeNull(); expect(api.read).toHaveBeenCalledWith(baseline.id); expect(wrapper!.text()).toContain('exact historical baseline original')
})
it('does not allow merely received approval to freeze before actual application', async () => {
  api.choices.mockResolvedValue(ok([{ ...choice, application: { ...choice.application, receipt: null } }])); await selectCandidate()
  expect(button('冻结准确候选').attributes('disabled')).toBeDefined(); await click('冻结准确候选'); expect(api.freeze).not.toHaveBeenCalled()
})
it('已应用的评审仍展示历史依据，来源漂移后冻结按钮不可用', async () => {
  api.choices.mockResolvedValue(ok([{ ...choice, candidates: choice.candidates.map(c => ({ ...c, sourceDrift: 'CHANGED' })) }]))
  await selectCandidate()
  expect(wrapper!.text()).toContain('来源已变化或待核对')
  expect(button('冻结准确候选').attributes('disabled')).toBeDefined()
  await click('冻结准确候选')
  expect(api.freeze).not.toHaveBeenCalled()
})
it('打开后的来源变化在提交前刷新预览并保留原检查', async () => {
  await selectCandidate()
  api.choices.mockResolvedValue(ok([{ ...choice, candidates: choice.candidates.map(c => ({ ...c, sourceDrift: 'CHANGED' })) }]))
  await click('冻结准确候选')
  expect(api.freeze).not.toHaveBeenCalled()
  expect(pendingBaseline(scope)).toBeNull()
  expect(wrapper!.text()).toContain('冻结预览已更新')
  expect(wrapper!.text()).toContain('precise native technical original')
})
it('recovers a lost freeze response by the original key, rejecting wrong owners without resending', async () => {
  await selectCandidate(); api.freeze.mockRejectedValue(new Error('Lost response')); await click('冻结准确候选'); const p = pendingBaseline(scope)!
  expect(JSON.stringify(localStorage)).not.toContain('precise native'); api.operation.mockResolvedValue(ok({ operationId: p.operationId, state: 'COMMITTED', result: { ...receipt(p.operationId), baseline: { ...baseline, owner: 'Other' } } }))
  await click('查询原操作'); expect(pendingBaseline(scope)).toEqual(p)
  api.read.mockResolvedValue(ok(frozenOriginal(p.operationId)))
  api.operation.mockResolvedValue(ok({ operationId: p.operationId, state: 'COMMITTED', result: receipt(p.operationId) })); await click('查询原操作'); expect(pendingBaseline(scope)).toBeNull(); expect(api.freeze).toHaveBeenCalledOnce()
})
it('preserves unknown state and reuses a durable cancellation key when its response is lost', async () => {
  await selectCandidate(); api.freeze.mockRejectedValue(new Error('Lost')); await click('冻结准确候选'); const p = pendingBaseline(scope)!
  api.operation.mockResolvedValue(ok({ operationId: p.operationId, state: 'UNKNOWN' })); await click('查询原操作'); expect(pendingBaseline(scope)).toEqual(p)
  api.cancel.mockRejectedValueOnce(new Error('Cancel response lost')); await click('结束未提交操作'); const saved = pendingBaseline(scope)!
  api.cancel.mockImplementation(async (operationId, targetOperationId) => ok({ operationId, targetOperationId, outcome: { operationId: targetOperationId, state: 'CLOSED' } })); await click('结束未提交操作')
  expect(api.cancel.mock.calls[1]![0]).toBe(saved.cancelOperationId); expect(pendingBaseline(scope)).toBeNull(); expect(api.freeze).toHaveBeenCalledOnce()
})
it('shows historical freeze separately from changed source qualification and unknown downstream coverage', async () => {
  wrapper = mount(View); await flushPromises(); await wrapper.findAll('button').find(x => x.text().includes('ENG-42'))!.trigger('click'); await flushPromises(); await click('读取引用情况')
  expect(wrapper.text()).toContain('冻结：已固定'); expect(wrapper.text()).toContain('已有变化'); expect(wrapper.text()).toContain('覆盖范围未知'); expect(wrapper.text()).toContain('exact historical baseline original')
})
it('uses the selected baseline original for successor creation with its own recoverable operation', async () => {
  wrapper = mount(View); await flushPromises(); await wrapper.findAll('button').find(x => x.text().includes('ENG-42'))!.trigger('click'); await flushPromises(); await wrapper.get('[aria-label="后继设计原因"]').setValue('New work')
  api.successor.mockImplementation(async operationId => ok({ operationId, parentBaseline: baseline, revision: { ...revision, version: '2' }, candidate: { ...candidate, version: '2' }, etag: id(20) })); await click('开始后继设计')
  expect(api.successor.mock.calls[0]![1]).toEqual(view); expect(pendingBaseline(scope)).toBeNull()
})
it('discards late private responses after identity changes and keeps the original recovery namespace', async () => {
  await selectCandidate(); let release!: (v: any) => void; api.freeze.mockImplementation(() => new Promise(resolve => { release = resolve }))
  await button('冻结准确候选').trigger('click'); await flushPromises(); const p = pendingBaseline(scope)!
  api.authenticated = false; localStorage.setItem(AUTH_EPOCH, 'two'); window.dispatchEvent(new Event(AUTH_EVENT)); release(ok(receipt(p.operationId))); await flushPromises()
  expect(wrapper!.text()).not.toContain('precise native'); expect(wrapper!.text()).not.toContain('工程基线已固定'); expect(pendingBaseline(scope)).toEqual(p)
})
it('blocks writes when browser locks are unavailable or the freeze action is absent', async () => {
  await selectCandidate(); Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined }); await click('冻结准确候选'); expect(api.freeze).not.toHaveBeenCalled(); expect(pendingBaseline(scope)).toBeNull()
  wrapper!.unmount(); api.denied = ['plm-engineering-baseline:freeze']; wrapper = mount(View); await flushPromises(); expect(wrapper.text()).not.toContain('冻结准确候选')
})

it('确定拒绝清除原键，技术重试保留原键，冻结动作被撤回时不登记', async () => {
  await selectCandidate()
  api.freeze.mockRejectedValueOnce({ response: { status: 412 } })
  await click('冻结准确候选')
  expect(pendingBaseline(scope)).toBeNull()
  api.freeze.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
  await click('冻结准确候选')
  expect(pendingBaseline(scope)?.action).toBe('FREEZE')
})

it('按对象检查迭代和后继，并在权限版本变化时清除待显示的数据', async () => {
  api.read.mockResolvedValue(ok({ ...view, canStartSuccessor: false }))
  api.iterations.mockResolvedValue(ok([{ tenantId: scope.tenantId, reference: { id: id(4) }, requiredReadActions: ['hidden:query'], body: { name: '已撤权的迭代' } }]))
  api.denied = ['hidden:query']
  wrapper = mount(View); await flushPromises()
  await wrapper.get('form').trigger('submit'); await flushPromises()
  expect(wrapper.text()).not.toContain('已撤权的迭代')
  await wrapper.findAll('button').find(x => x.text().includes('ENG-42'))!.trigger('click'); await flushPromises()
  expect(wrapper.text()).not.toContain('开始后继设计')
  api.denied.push('plm-engineering-revision:query')
  window.dispatchEvent(new Event('cp6-workspace-authority-changed')); await flushPromises()
  expect(wrapper.text()).not.toContain('exact historical baseline original')
})

it('分别显示用途委托与真实发布关联，响应丢失按原委托键恢复', async () => {
  const site = ref('Main.Space.PhysicalSiteIdentity.v1', 41)
  const dispatch = { environmentId: scope.environmentId, tenantId: scope.tenantId, evidenceMode: scope.evidenceMode,
    command: { operationId: id(43), baseline, purpose: 'TRIAL', targetRefs: [site] } }
  const row = { dispatch, dispatchDigest: 'd'.repeat(64), link: null, readActions: [...view.readActions, 'space-site:query'] }
  api.sites.mockResolvedValue(ok([{ reference: site, code: 'A', enabled: true }]))
  api.releases.mockResolvedValue(ok([row]))
  wrapper = mount(View); await flushPromises()
  await wrapper.findAll('button').find(x => x.text().includes('ENG-42'))!.trigger('click'); await flushPromises()
  await click('查询委托记录')
  expect(wrapper.text()).toContain('等待 REL 回执')
  api.releaseReceipt.mockResolvedValue(ok(row))
  await click('核对发布回执')
  expect(wrapper.text()).toContain('REL 尚未返回')
  await click('查找目标场所')
  await wrapper.find('form select:not([multiple])').setValue('TRIAL')
  await wrapper.get('select[multiple]').setValue([site.id])
  api.requestRelease.mockRejectedValueOnce(new Error('模拟回执丢失'))
  expect(button('提交用途委托').attributes('disabled')).toBeUndefined()
  await wrapper.findAll('form').find(form => form.find('select[multiple]').exists())!.trigger('submit')
  await flushPromises()
  const pending = pendingBaseline(scope)!
  expect(pending.action).toBe('RELEASE')
  expect(api.requestRelease.mock.calls[0]![0]).toEqual({ operationId: pending.operationId, baseline, technicalManifestDigest: 'b'.repeat(64), purpose: 'TRIAL', targetRefs: [site] })
  api.operation.mockResolvedValue(ok({ operationId: pending.operationId, state: 'COMMITTED', result: { operationId: pending.operationId, baseline, dispatchDigest: row.dispatchDigest } }))
  await click('查询原操作')
  expect(api.operation).toHaveBeenCalledWith(pending.operationId, 'RELEASE', false)
  expect(pendingBaseline(scope)).toBeNull()
  expect(api.requestRelease).toHaveBeenCalledOnce()
})

it('历史迭代仍可查阅，冻结前避免登记原键', async () => {
  api.iterations.mockResolvedValue(ok([{ isCurrent: false, missing: [], tenantId: scope.tenantId,
    requiredReadActions: ['plm-engineering-iteration:query'], reference: { id: id(4) }, body: { name: '历史迭代', number: 'ITER-42' } }]))
  await selectCandidate()
  expect(button('冻结准确候选').attributes('disabled')).toBeDefined()
  await click('冻结准确候选')
  expect(api.freeze).not.toHaveBeenCalled()
  expect(pendingBaseline(scope)).toBeNull()
})

const sourceCandidate = choice.candidates[0]!.reference
function frozenOriginal(originalId: string) {
  return { ...view, original: { ...view.original, command: { ...view.original.command, operationId: originalId, sourceCandidate } } }
}
function register(p: PendingBaseline) {
  localStorage.setItem(baselineStorageKey(scope), JSON.stringify(p))
}
const freezeKey = { operationId: id(50), action: 'FREEZE', parentId: sourceCandidate.id } as const
const successorKey = { operationId: id(51), action: 'SUCCESSOR', parentId: baseline.id } as const
const releaseKey = { operationId: id(52), action: 'RELEASE', parentId: baseline.id } as const
const cancelKey = { ...freezeKey, cancelOperationId: id(53) }
const closed = (operationId: string) => ({ operationId, state: 'CLOSED' })
const committed = <T,>(operationId: string, result: T) => ({ operationId, state: 'COMMITTED', result })
const recoveries = [
  { name: '冻结', record: freezeKey, reply: committed(freezeKey.operationId, { ...receipt(freezeKey.operationId), originalOperationId: id(54) }) },
  { name: '后继', record: successorKey, reply: committed(successorKey.operationId, { operationId: successorKey.operationId, parentBaseline: baseline, revision, candidate, etag: id(20) }) },
  { name: '用途委托', record: releaseKey, reply: committed(releaseKey.operationId, { operationId: releaseKey.operationId, baseline, dispatchDigest: 'd'.repeat(64) }) },
  { name: '取消', record: cancelKey, reply: committed(cancelKey.cancelOperationId, { operationId: cancelKey.cancelOperationId, targetOperationId: freezeKey.operationId, outcome: closed(freezeKey.operationId) }) },
]
function queryFor(p: PendingBaseline) { return p.cancelOperationId ? api.cancelOperation : api.operation }
function expectQuery(p: PendingBaseline) {
  if (p.cancelOperationId) expect(api.cancelOperation).toHaveBeenCalledWith(p.cancelOperationId)
  else expect(api.operation).toHaveBeenCalledWith(p.operationId, p.action, false)
  expect(api.freeze).not.toHaveBeenCalled()
  expect(api.successor).not.toHaveBeenCalled()
  expect(api.cancel).not.toHaveBeenCalled()
  expect(api.requestRelease).not.toHaveBeenCalled()
}
for (const entry of recoveries) {
  const p: PendingBaseline = entry.record
  for (const listFails of [false, true]) {
    for (const denied of [false, true]) {
      it(`刷新恢复${entry.name}原键，列表${listFails ? '首次 503' : '成功'}、原键${denied ? '确定拒绝' : '返回终态'}`, async () => {
        register(p)
        if (listFails) api.list.mockRejectedValueOnce({ response: { status: 503 } })
        const query = queryFor(p)
        if (denied) query.mockRejectedValueOnce({ response: { status: 422 } })
        else query.mockResolvedValueOnce(ok(entry.reply))
        api.read.mockResolvedValue(ok(frozenOriginal(id(54))))
        wrapper = mount(View)
        await flushPromises()
        expect(api.list).toHaveBeenCalledWith(1)
        expectQuery(p)
        if (denied && p.cancelOperationId) {
          expect(pendingBaseline(scope)).toEqual(freezeKey)
          expect(wrapper.get('[aria-label="冻结原因"]').attributes('disabled')).toBeDefined()
        } else {
          expect(pendingBaseline(scope)).toBeNull()
          expect(wrapper.text()).toContain(denied ? '原操作已被拒绝' : p.cancelOperationId ? '未提交操作已结束' : '原操作已提交')
        }
      })
    }
  }
  it(`刷新后${entry.name}原键在 503 和未决期间锁写并退避，确认后停止`, async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    register(p)
    const query = queryFor(p)
    query.mockRejectedValueOnce({ response: { status: 503 } })
      .mockResolvedValueOnce(ok({ operationId: p.cancelOperationId ?? p.operationId, state: 'UNKNOWN' }))
      .mockResolvedValueOnce(ok(entry.reply))
    api.read.mockResolvedValue(ok(frozenOriginal(id(54))))
    wrapper = mount(View)
    await flushPromises()
    for (const [count, delay] of [[1, 5000], [2, 10000]] as const) {
      expect(query).toHaveBeenCalledTimes(count)
      expectQuery(p)
      expect(pendingBaseline(scope)).toEqual(p)
      expect(wrapper.get('[aria-label="冻结原因"]').attributes('disabled')).toBeDefined()
      await vi.advanceTimersByTimeAsync(delay - 1)
      expect(query).toHaveBeenCalledTimes(count)
      await vi.advanceTimersByTimeAsync(1)
      await flushPromises()
    }
    expect(pendingBaseline(scope)).toBeNull()
    expect(wrapper.get('[aria-label="冻结原因"]').attributes('disabled')).toBeUndefined()
    await vi.advanceTimersByTimeAsync(60000)
    expect(query).toHaveBeenCalledTimes(3)
  })
}

it.each([successorKey, releaseKey])('后继或委托结束后刷新，以原动作键只读查询 CLOSED（$action）', async p => {
  register(p)
  api.operation.mockResolvedValue(ok(closed(p.operationId)))
  wrapper = mount(View)
  await flushPromises()
  expectQuery(p)
  expect(pendingBaseline(scope)).toBeNull()
  expect(wrapper.text()).toContain('未提交操作已结束')
})

it.each([successorKey, releaseKey])('手动结束 $action 被拒后仍按原键查提交结果', async p => {
  register(p)
  api.operation.mockResolvedValueOnce(ok({ operationId: p.operationId, state: 'UNKNOWN' }))
    .mockRejectedValueOnce({ response: { status: 403 } })
    .mockResolvedValueOnce(ok(closed(p.operationId)))
  wrapper = mount(View)
  await flushPromises()
  await click('结束未提交操作')
  expect(api.operation).toHaveBeenCalledWith(p.operationId, p.action, true)
  expect(pendingBaseline(scope)).toEqual(p)
  await click('查询原操作')
  expect(pendingBaseline(scope)).toBeNull()
  expectQuery(p)
})

it('带重试标记的 409 与错误基线回执都保留用途原键，手动刷新继续核对同一请求', async () => {
  register(releaseKey)
  const release = { operationId: releaseKey.operationId, baseline, dispatchDigest: 'd'.repeat(64) }
  api.operation.mockRejectedValueOnce({ response: { status: 409, headers: { 'retry-after': '5' } } })
    .mockResolvedValueOnce(ok(committed(releaseKey.operationId, { ...release, baseline: { ...baseline, id: id(60) } })))
    .mockResolvedValueOnce(ok(committed(releaseKey.operationId, release)))
  wrapper = mount(View)
  await flushPromises()
  expect(pendingBaseline(scope)).toEqual(releaseKey)
  await click('刷新')
  expect(pendingBaseline(scope)).toEqual(releaseKey)
  await click('刷新')
  expect(pendingBaseline(scope)).toBeNull()
  expectQuery(releaseKey)
})

it('列表挂起时仍恢复，取消键被拒绝后只保留冻结目标并按冻结原键确认', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  register(cancelKey)
  let listReady!: (rows: unknown) => void
  api.list.mockImplementationOnce(() => new Promise(resolve => { listReady = resolve }))
  api.cancelOperation.mockRejectedValueOnce({ response: { status: 412 } })
  api.operation.mockResolvedValueOnce(ok(closed(freezeKey.operationId)))
  wrapper = mount(View)
  await flushPromises()
  expect(pendingBaseline(scope)).toEqual(freezeKey)
  await vi.advanceTimersByTimeAsync(5000)
  await flushPromises()
  expectQuery(freezeKey)
  expect(pendingBaseline(scope)).toBeNull()
  expect(wrapper.text()).toContain('未提交操作已结束')
  listReady(ok([view]))
  await flushPromises()
})

it('取消查询命中迟到冻结时，核对实际候选、取消键、冻结目标和原件', async () => {
  register(cancelKey)
  const result = { operationId: cancelKey.cancelOperationId, targetOperationId: freezeKey.operationId,
    outcome: committed(freezeKey.operationId, receipt(freezeKey.operationId)) }
  api.cancelOperation.mockResolvedValueOnce(ok(committed(cancelKey.cancelOperationId, { ...result, targetOperationId: id(60) })))
    .mockResolvedValue(ok(committed(cancelKey.cancelOperationId, result)))
  const original = frozenOriginal(freezeKey.operationId)
  api.read.mockResolvedValueOnce(ok({ ...original, original: { ...original.original, command: { ...original.original.command, sourceCandidate: { ...sourceCandidate, id: id(60) } } } }))
    .mockResolvedValueOnce(ok(original))
  wrapper = mount(View)
  await flushPromises()
  expect(pendingBaseline(scope)).toEqual(cancelKey)
  expect(api.read).not.toHaveBeenCalled()
  await click('查询原操作')
  expect(pendingBaseline(scope)).toEqual(cancelKey)
  await click('查询原操作')
  expect(pendingBaseline(scope)).toBeNull()
  expectQuery(cancelKey)
})

it.each(['actorId', 'tenantId', 'environmentId', 'evidenceMode'] as const)('核对服务器范围时发现 %s 已变，保留原键且不查询', async field => {
  register(releaseKey)
  api.scope.mockResolvedValueOnce(ok(scope)).mockResolvedValue(ok({ ...scope, [field]: field === 'evidenceMode' ? 'REAL' : id(61) }))
  wrapper = mount(View)
  await flushPromises()
  expect(api.operation).not.toHaveBeenCalled()
  expect(pendingBaseline(scope)).toEqual(releaseKey)
  expect(wrapper.get('[aria-label="冻结原因"]').attributes('disabled')).toBeDefined()
})

it('换身份后旧查询的确定拒绝不能清除原范围，也不能覆盖新范围或启动旧退避', async () => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  register(releaseKey)
  let reject!: (e: unknown) => void
  api.operation.mockImplementationOnce(() => new Promise((_, fail) => { reject = fail }))
  wrapper = mount(View)
  await flushPromises()
  const next = { ...scope, actorId: id(62) }
  api.scope.mockResolvedValue(ok(next))
  localStorage.setItem(AUTH_EPOCH, '新身份')
  window.dispatchEvent(new Event(AUTH_EVENT))
  reject({ response: { status: 403 } })
  await flushPromises()
  expect(pendingBaseline(scope)).toEqual(releaseKey)
  expect(pendingBaseline(next)).toBeNull()
  expect(wrapper.text()).not.toContain('原操作结果待确认')
  expect(wrapper.text()).not.toContain('原操作已被拒绝')
  await vi.advanceTimersByTimeAsync(60000)
  expect(api.operation).toHaveBeenCalledOnce()
})

it('跨页更换同号记录的对象或取消键后，迟到的拒绝与终态不能清理新记录', async () => {
  register(releaseKey)
  let reject!: (e: unknown) => void
  api.operation.mockImplementationOnce(() => new Promise((_, fail) => { reject = fail }))
  wrapper = mount(View)
  await flushPromises()
  const changed = { ...releaseKey, parentId: id(63) }
  register(changed)
  reject({ response: { status: 422 } })
  await flushPromises()
  expect(pendingBaseline(scope)).toEqual(changed)
  wrapper.unmount()
  register(cancelKey)
  let finish!: (r: unknown) => void
  api.cancelOperation.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  wrapper = mount(View)
  await flushPromises()
  const nextCancel = { ...cancelKey, cancelOperationId: id(64) }
  register(nextCancel)
  finish(ok(committed(cancelKey.cancelOperationId, { operationId: cancelKey.cancelOperationId, targetOperationId: freezeKey.operationId, outcome: closed(freezeKey.operationId) })))
  await flushPromises()
  expect(pendingBaseline(scope)).toEqual(nextCancel)
  expect(wrapper.text()).not.toContain('未提交操作已结束')
})
