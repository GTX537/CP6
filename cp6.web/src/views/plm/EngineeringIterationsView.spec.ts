import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
const f = vi.hoisted(() => ({ scope: vi.fn(), list: vi.fn(), creationContext: vi.fn(), read: vi.fn(), save: vi.fn(), operation: vi.fn(), members: vi.fn(), sites: vi.fn(), readLegacy: vi.fn(), setList: vi.fn(), setRead: vi.fn(), documentList: vi.fn(), documentRead: vi.fn(), download: vi.fn(), authenticated: true, denied: [] as string[] }))
const impacts = vi.hoisted(() => ({ iteration: vi.fn(), difference: vi.fn(), assess: vi.fn() }))
vi.mock('@/api/plm/requirementImpact', async original => ({ ...await original<any>(), requirementImpactApi: impacts }))
vi.mock('@/api/plm/engineeringIteration', async original => ({ ...await original<any>(), engineeringIterationApi: f }))
vi.mock('@/api/plm/requirementSet', () => ({ requirementSetApi: { list: f.setList, read: f.setRead } }))
vi.mock('@/api/plm/controlledDocument', () => ({ documentApi: { list: f.documentList, read: f.documentRead, download: f.download } }))
vi.mock('@/api/plm/engineeringRevisions', () => ({ revisionApi: { readLegacy: f.readLegacy } }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: (key: string) => !f.denied.includes(key) }) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => f.authenticated }))
import Page from './EngineeringIterationsView.vue'
import { pendingEngineeringIteration } from '@/auth/engineeringIterationRecovery'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`
const scope = { environmentId: id(99), evidenceMode: 'DEMO' as const, tenantId: id(1), actorId: id(2) }
const ref = (n: number, owner = 'Main.Plm.EngineeringIteration.v1') => ({ owner, id: id(n), version: '1', digest: 'a'.repeat(64) })
const ok = <T,>(data: T) => ({ code: 0, data })
const project = () => ({ requiredReadActions: ['plm-engineering-iteration:query'], reference: ref(7), etag: id(70), body: { kind: 'PROJECT', name: 'Exact project', number: 'PRJ0001', project: { state: 'ACTIVE', definition: { name: 'Exact project', ownerId: scope.actorId, members: [scope.actorId, id(3)], site: null, product: null, objective: 'Project goal', startDate: '2026-10-01', endDate: '2026-12-31', milestones: [] } }, iteration: null }, missing: [], originalJson: '{}' })
const set = () => ({ requiredReadActions: ['plm-requirement-set:query', 'plm-engineering-requirement:query'], reference: ref(9, 'Main.Plm.RequirementSet.v1'), state: 'APPROVED', body: { name: 'Approved fixed set' }, missing: [] })
const iteration = () => ({ requiredReadActions: ['plm-engineering-iteration:query', 'plm-requirement-set:query', 'plm-engineering-requirement:query'], reference: ref(8), etag: id(80), body: { kind: 'ITERATION', name: 'Native iteration', number: 'ITER0001', project: null, iteration: { projectId: id(7), projectReference: ref(7), plan: { name: 'Native iteration', ownerId: scope.actorId, goal: 'Accurate design', startDate: '2026-10-28', endDate: '2026-11-30' }, stage: 'IN_DESIGN', holdState: 'NORMAL', planVersion: '3', inputVersion: '2', input: { proof: { requirementSet: set().reference }, adoptedAt: '2026-10-28', requirementSetOriginal: 'Exact original requirement' }, tasks: [] as any[] } }, sourceDrift: 'UNCHANGED', missing: [], progress: { confirmedWeight: '0', plannedWeight: '0', percent: null }, originalJson: '{}' })
let value = iteration(), view: VueWrapper | undefined
const button = (text: string) => view!.findAll('button').find(x => x.text() === text)!
async function click(text: string) { await button(text).trigger('click'); await flushPromises() }
async function start() { view = mount(Page); await flushPromises() }
async function openIteration() { await start(); await click('打开项目'); await click('打开迭代') }
const setActions = ['plm-requirement-set:query', 'plm-engineering-requirement:query']
function impactResult(extra: string[] = [], name = '已核对的影响') {
  const adopted = set().reference, candidate = { ...adopted, version: '2' }
  return { requiredReadActions: ['plm-engineering-iteration:query', ...setActions, ...extra], iteration: value.reference,
    cases: [{ name, iteration: value.reference, adopted, inputVersion: '2', planVersion: '3', state: 'PENDING',
      case: { id: id(39), adopted, candidate, recordedAt: '2026-11-29' } }] }
}
function differenceResult(extra: string[] = []) {
  const before = set().reference
  return { requiredReadActions: [...setActions, ...extra], before, after: { ...before, version: '2' },
    changes: [{ requirementId: null, area: 'SET', item: 'name', change: 'CHANGED', before: '"原版名称"', after: '"后继独有差异"' }] }
}
beforeEach(() => {
  vi.resetAllMocks(); localStorage.clear(); localStorage.setItem(AUTH_EPOCH, 'first'); f.authenticated = true; f.denied = []; value = iteration()
  f.scope.mockResolvedValue(ok(scope)); f.list.mockImplementation((kind: string) => Promise.resolve(ok(kind === 'PROJECT' ? [project()] : [value])))
  f.read.mockImplementation((n: string) => Promise.resolve(ok(n === id(7) ? project() : value)))
  f.creationContext.mockResolvedValue(ok({ ...scope, authorityVersion: 'current-authority', allowsUnbound: true, departments: [] }))
  f.members.mockResolvedValue(ok([{ id: scope.actorId, name: 'Owner' }, { id: id(3), name: 'Independent reviewer' }]))
  f.setList.mockResolvedValue(ok([set()])); f.setRead.mockResolvedValue(ok(set())); f.save.mockRejectedValue(new Error('Response lost'))
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_key: string, _options: unknown, action: (lock: object) => unknown) => action({}) } })
})
afterEach(() => { view?.unmount(); view = undefined })
it('saves a project using current creation authority and preserves a minimal recovery record after response loss', async () => {
  await start(); await click('新建项目'); await view!.get('[aria-label="项目名称"]').setValue('New native project'); await view!.get('[aria-label="操作原因"]').setValue('Create approved scope')
  await click('查找成员'); await view!.get('[aria-label="添加成员"]').setValue(id(3)); await click('加入项目')
  await button('保存项目').trigger('submit'); await flushPromises()
  expect(f.save).toHaveBeenCalledTimes(1); expect(f.save.mock.calls[0]![0]).toMatchObject({ action: 'CREATE_PROJECT', expectedAuthorityVersion: 'current-authority', project: { members: [scope.actorId, id(3)] } })
  expect(pendingEngineeringIteration(scope)).not.toBeNull(); expect(view!.text()).toContain('上次保存结果尚未确认'); expect(JSON.stringify(localStorage)).not.toContain('New native project')
})
it('creates from an explicitly read exact approved requirement version and does not submit an unavailable version', async () => {
  await start(); await click('打开项目'); await click('新建迭代'); await click('查找需求集'); await view!.get('[aria-label="需求集"]').setValue(id(9)); await view!.get('[aria-label="需求集版本"]').setValue('1')
  f.setRead.mockResolvedValueOnce(ok({ ...set(), state: 'DRAFT' })); await click('核对并选取需求集'); expect(button('创建迭代').attributes('disabled')).toBeDefined()
  await click('核对并选取需求集'); expect(f.setRead).toHaveBeenLastCalledWith(id(9), '1'); await view!.get('[aria-label="操作原因"]').setValue('Capture accurate source'); await view!.get('[aria-label="无父基线原因"]').setValue('First product')
  await button('创建迭代').trigger('submit'); await flushPromises(); expect(f.save.mock.calls[0]![0]).toMatchObject({ action: 'CREATE_ITERATION', requirementSet: set().reference, projectId: id(7), origin: { type: 'NEW_PRODUCT', noParentReason: 'First product' } })
  expect(f.save.mock.calls[0]![0]).not.toHaveProperty('approved')
})
it('keeps task weights as exact text and sends a task command without overwriting adopted inputs', async () => {
  await openIteration(); await click('添加计划任务'); const weight = '100000000000000000000000000000.000000000000000000001'
  await view!.get('[aria-label="任务标题"]').setValue('Verify native deliverable'); await view!.get('[aria-label="任务权重"]').setValue(weight); await view!.get('[aria-label="任务确认者"]').setValue(id(3)); await view!.get('[aria-label="操作原因"]').setValue('Explicit plan weight')
  await button('保存任务计划').trigger('submit'); await flushPromises(); expect(f.save.mock.calls[0]![0]).toMatchObject({ action: 'SAVE_TASK', expectedVersion: '1', expectedEtag: id(80), task: { weight, confirmerId: id(3) } }); expect(f.save.mock.calls[0]![0]).not.toHaveProperty('requirementSet')
})
it('requires real available file contents before selecting task deliverables', async () => {
  value.body.iteration.tasks = [{ plan: { id: id(12), title: 'Drawing', ownerId: scope.actorId, confirmerId: id(3), weight: '1' }, state: 'IN_PROGRESS', deliverables: [] }]
  const document = { reference: ref(13, 'Main.Plm.ControlledDocument.v1'), body: { name: 'Exact drawing' }, contentStatus: [{ availability: 'HELD' }] }
  f.documentList.mockResolvedValue(ok([document])); f.documentRead.mockResolvedValue(ok(document)); await openIteration(); await click('选择交付物'); await click('查找文档'); await view!.get('[aria-label="交付文档"]').setValue(id(13)); await click('核对并加入交付物')
  expect(view!.text()).toContain('文件当前不可用'); expect(button('提交任务交付').attributes('disabled')).toBeDefined(); expect(f.save).not.toHaveBeenCalled()
})
it('shows source drift and disables execution while held without treating progress as release', async () => {
  value.body.iteration.holdState = 'HELD'; value.sourceDrift = 'CHANGED'; value.progress = { confirmedWeight: '1', plannedWeight: '1', percent: '100.00' } as any
  await openIteration(); expect(view!.text()).toContain('来源已变化'); expect(view!.text()).toContain('100.00%'); expect(view!.text()).toContain('设计中'); expect(button('添加计划任务').attributes('disabled')).toBeDefined(); expect(view!.text()).toContain('核对来源并恢复'); expect(view!.text()).not.toContain('关闭迭代')
})
it('offers confirmation and return only to the assigned confirmer and retains exact deliverables for inspection', async () => {
  value.body.iteration.tasks = [{ plan: { id: id(12), title: 'Drawing', ownerId: id(3), confirmerId: scope.actorId, weight: '1', acceptance: 'Read original drawing' }, state: 'SUBMITTED', deliverables: [ref(13, 'Main.Plm.ControlledDocument.v1')] }]
  const doc = { reference: ref(13, 'Main.Plm.ControlledDocument.v1'), body: { name: 'Controlled original', source: { ownerName: 'Drawing Owner', organization: 'Design', sourceVersion: 'A', acquisitionBasis: 'Actual file' }, contents: [] }, contentStatus: [] }
  f.documentRead.mockResolvedValue(ok(doc)); await openIteration(); await click('查看准确交付物'); expect(f.documentRead).toHaveBeenCalledWith(id(13), '1'); expect(view!.text()).toContain('Controlled original')
  await view!.get('[aria-label="操作原因"]').setValue('Clarify missing basis'); await click('退回补充交付'); expect(f.save.mock.calls[0]![0]).toMatchObject({ action: 'RETURN_TASK', taskId: id(12) })
})
it('discards a delayed private member response after identity changes', async () => {
  let resolve!: (value: unknown) => void
  f.members.mockReturnValueOnce(new Promise(done => { resolve = done })); await start(); await click('新建项目'); await click('查找成员')
  f.authenticated = false; localStorage.setItem(AUTH_EPOCH, 'second'); window.dispatchEvent(new Event(AUTH_EVENT)); resolve(ok([{ id: id(3), name: 'Obsolete private member' }])); await flushPromises()
  expect(view!.text()).not.toContain('Obsolete private member'); expect(view!.find('[aria-label="项目名称"]').exists()).toBe(false); expect(f.save).not.toHaveBeenCalled()
})
it('does not offer create for query-only permission and clears selected data on current authorization failure', async () => {
  f.denied = ['plm-engineering-iteration:add', 'plm-engineering-iteration:edit']; await start(); expect(view!.text()).not.toContain('新建项目'); await click('打开项目'); f.read.mockRejectedValueOnce({ response: { status: 403 } }); await click('打开迭代'); expect(view!.text()).not.toContain('Exact project'); expect(view!.find('[aria-label="项目名称"]').exists()).toBe(false)
})

it('按固定权重显示工作进度，独立显示技术验证；零分母使用未知标记', async () => {
  await openIteration()
  expect(view!.text()).toMatch(/工作进度\s*—/)
  expect(view!.text()).toMatch(/技术验证\s*未知/)
  value.progress = { confirmedWeight: '3', plannedWeight: '3', percent: '100.00' } as any
  Object.assign(value, { verification: { state: 'FAIL', evidence: ref(42, 'VER') } })
  await click('打开迭代')
  expect(view!.text()).toMatch(/工作进度\s*100.00%/)
  expect(view!.text()).toMatch(/技术验证\s*未通过/)
})

it('权限版本改变时立即清除当前、历史、输入和待返回的原件', async () => {
  await openIteration()
  let finish!: (result: unknown) => void
  f.read.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
  await click('读取历史原件')
  expect(view!.text()).toContain('Exact original requirement')
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  finish(ok({ ...value, originalJson: '过期私有原件' }))
  await flushPromises()
  for (const text of ['Exact original requirement', 'Native iteration', '过期私有原件']) expect(view!.text()).not.toContain(text)
})

it.each(['space-site:query', 'plm-engineering-requirement:query', 'file-content:query'])(
  '没有原件要求的 %s 时保留可读项目并隐藏依赖原件的迭代', async key => {
    f.denied = [key]
    Object.assign(value, { requiredReadActions: ['plm-engineering-iteration:query', key] })
    await start()
    await click('打开项目')
    expect(view!.text()).toContain('Exact project')
    expect(view!.text()).not.toContain('Native iteration')
  },
)

it('缺少文件读取权限时不能使用文档选择器', async () => {
  f.denied = ['file-content:query']
  value.body.iteration.tasks = [{ plan: { id: id(12), title: '交付', ownerId: scope.actorId, confirmerId: id(3), weight: '1' }, state: 'IN_PROGRESS', deliverables: [] }]
  await openIteration()
  expect(button('选择交付物')).toBeUndefined()
  expect(f.documentList).not.toHaveBeenCalled()
})

it('选取需求集时按该行原来源的读权过滤，并重新核对准确版', async () => {
  const restricted = { ...set(), body: { name: '受限原件需求集' }, requiredReadActions: [...set().requiredReadActions, 'file-content:query'] }
  f.denied = ['file-content:query']
  await openIteration()
  f.setList.mockResolvedValueOnce(ok([restricted]))
  await click('查找需求集')
  expect(view!.text()).not.toContain('受限原件需求集')
  await click('查找需求集')
  await view!.get('[aria-label="需求集"]').setValue(id(9))
  f.setRead.mockResolvedValueOnce(ok(restricted))
  await click('核对并选取需求集')
  expect(view!.text()).not.toContain('受限原件需求集')
  expect(button('显式替换已采用输入').attributes('disabled')).toBeDefined()
})

it('普通刷新保留项目筛选，撤权时清除筛选值', async () => {
  await start()
  await view!.get('[aria-label="项目搜索"]').setValue('工程范围')
  await click('刷新')
  expect(f.list).toHaveBeenLastCalledWith('PROJECT', undefined, '工程范围', 1)
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  await flushPromises()
  expect((view!.get('[aria-label="项目搜索"]').element as HTMLInputElement).value).toBe('')
})

it('历史复核只采用已从原 Owner 读回且属于该产品的准确引用', async () => {
  const product = ref(21, 'Main.Plm.EngineeringProduct.v1'), evidence = ref(22, 'Main.Plm.EngineeringLegacyReference.v1')
  const selectedProject = project()
  Object.assign(selectedProject.body.project.definition, { product })
  f.read.mockResolvedValue(ok(selectedProject))
  f.readLegacy.mockResolvedValue(ok({ reference: evidence, original: { registration: { product, sourceRecordRef: '原始档案', evidenceGaps: ['旧试验缺件'] } } }))
  await start()
  await click('打开项目')
  await click('新建迭代')
  await click('查找需求集')
  await view!.get('[aria-label="需求集"]').setValue(id(9))
  await click('核对并选取需求集')
  await view!.get('[aria-label="迭代起源"]').setValue('LEGACY_REVIEW')
  expect(button('创建迭代').attributes('disabled')).toBeDefined()
  await view!.get('[aria-label="历史来源编号"]').setValue(evidence.id)
  await click('核对历史原件')
  expect(view!.text()).toContain('旧试验缺件')
  await view!.get('[aria-label="操作原因"]').setValue('开始当前工程复核')
  await button('创建迭代').trigger('submit')
  await flushPromises()
  expect(f.save.mock.calls[0]![0].origin).toEqual({ type: 'LEGACY_REVIEW', legacyRef: evidence })
})

for (const stage of ['影响', '差异', '评估后刷新'] as const) {
  it.each(['erp-uom-profile:query', 'plm-controlled-document:query'])(
    `${stage}响应返回时逐结果复核后继独有读权 %s`, async key => {
      await openIteration()
      let finish!: (result: unknown) => void
      const delayed = new Promise(resolve => { finish = resolve })
      if (stage !== '影响') {
        impacts.iteration.mockResolvedValueOnce(ok(impactResult()))
        await click('核对后继影响')
        expect(view!.text()).toContain('已核对的影响')
      }
      if (stage === '差异') {
        impacts.difference.mockReturnValueOnce(delayed)
        await click('查看准确前后差异')
        expect(impacts.difference).toHaveBeenCalledOnce()
      } else {
        impacts.iteration.mockReturnValueOnce(delayed)
        if (stage === '影响') await click('核对后继影响')
        else {
          impacts.assess.mockImplementation(async c => ok({ operationId: c.operationId, objectId: value.reference.id,
            kind: 'ITERATION', version: value.reference.version, digest: value.reference.digest }))
          await click('评估此迭代影响')
          await view!.get('[aria-label="影响评估依据"]').setValue('已核对原输入')
          await button('登记影响评估').trigger('submit')
          await flushPromises()
          await click('确认评估')
          expect(impacts.assess).toHaveBeenCalledOnce()
          expect(impacts.iteration).toHaveBeenCalledTimes(2)
        }
      }
      f.denied = [key]
      finish(ok(stage === '差异' ? differenceResult([key]) : impactResult([key], '后继独有影响')))
      await flushPromises()
      expect(view!.get('[role="alert"]').text()).toContain('无权读取本次影响结果')
      for (const item of ['后继独有影响', '后继独有差异', '已核对的影响']) expect(view!.text()).not.toContain(item)
    })
}

it('权限版本事件清除已显示的影响和差异，重新获权后也丢弃旧请求', async () => {
  await openIteration()
  const key = 'erp-uom-profile:query'
  impacts.iteration.mockResolvedValueOnce(ok(impactResult([key])))
  await click('核对后继影响')
  impacts.difference.mockResolvedValueOnce(ok(differenceResult([key])))
  await click('查看准确前后差异')
  expect(view!.text()).toContain('后继独有差异')
  let finish!: (result: unknown) => void
  impacts.difference.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
  await click('查看准确前后差异')
  f.denied = [key]
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  await flushPromises()
  expect(view!.text()).not.toContain('已核对的影响')
  f.denied = []
  finish(ok(differenceResult([key])))
  await flushPromises()
  expect(view!.text()).not.toContain('后继独有差异')
})
