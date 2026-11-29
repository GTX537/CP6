import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import type { ToolInstanceView } from '@/api/wms/toolInstances'
import type { ToolAssociationProposal, ToolAssociationDecision, ToolAssociationView } from '@/api/wms/toolAssociations'
const api = vi.hoisted(() => ({ scope: vi.fn(), candidates: vi.fn(), list: vi.fn(), read: vi.fn(), propose: vi.fn(), decide: vi.fn(), operation: vi.fn(), allowed: new Set<string>() }))
vi.mock('@/api/wms/toolInstances', () => ({ toolInstanceApi: api }))
vi.mock('@/api/wms/toolAssociations', () => ({ toolAssociationApi: api, associationEtag: (v: ToolAssociationView) => `"tool-association:${v.subject.proposalId}:${v.revision}"` }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ has: (key: string) => api.allowed.has(key) }) }))
import View from './ToolAssociationPanel.vue'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { pendingToolAssociation } from '@/auth/toolAssociationRecovery'
const scope = { tenantId: '10000000-0000-4000-8000-000000000001', actorId: '20000000-0000-4000-8000-000000000002' }
const id = '30000000-0000-4000-8000-000000000003', proposalId = '40000000-0000-4000-8000-000000000004', roundId = '50000000-0000-4000-8000-000000000005'
const reference = { owner: 'Main.Wms.ToolInstance.v1' as const, id, version: '7', digest: 'a'.repeat(64) }
const technical = { owner: 'Main.Plm.ToolSpecification.v1', id: '60000000-0000-4000-8000-000000000006', version: '9', digest: 'b'.repeat(64) }
const selected = { tenantId: scope.tenantId, reference, etag: '"original-native"', source: { status: 0 }, isCurrent: true } as ToolInstanceView
const candidate = { technical, native: { owner: 'Main.Erp.PlateMoldSource.v1', id: technical.id, version: '4', digest: 'c'.repeat(64) }, baseCode: 'BASE1', number: 'Exact raw e\u0301', businessRevision: 7, requirements: { technicalRequirements: 'Exact technical text', documentRequirements: 'Original DOC pending' }, technicalState: 'DRAFT', approval: 'NOT_REQUESTED' }
const relation = { subject: { tenantId: scope.tenantId, proposalId, technical, physical: reference, baseCode: 'BASE1', number: candidate.number, businessRevision: 7, scope: { purpose: 'Test private scope', productApplicability: 'A', processApplicability: 'Cut', configurationApplicability: 'A' } }, subjectDigest: 'd'.repeat(64), revision: '2', controlRevision: '1', generation: '1', roundId, state: 'UNKNOWN', lastKnownState: 'UNKNOWN', everConfirmed: false, currentKnowledge: 'UNKNOWN', unresolvedRoles: ['PHYSICAL_INSTANCE_ASSOCIATION'], engineering: { owner: 'Main.Plm.ToolInstanceConformance.v1' }, physical: null, asOf: '2026-10-27T00:00:00Z', notExecutionPermit: true, isCurrent: true } as ToolAssociationView
const ok = <T>(data: T) => ({ code: 0, data })
const receipt = (body: ToolAssociationProposal | ToolAssociationDecision) => ({ operationId: body.operationId, objectId: id, proposalId: body.proposalId, kind: 'TOOL_ASSOCIATION', version: '3', digest: 'e'.repeat(64), applied: true, outcome: 'UNKNOWN', roundId, generation: '1', notExecutionPermit: true })
let view: VueWrapper | undefined
async function click(text: string) { const button = view!.findAll('button').find(b => b.text() === text); expect(button, text).toBeDefined(); await button!.trigger('click'); await flushPromises() }
async function open() { view = mount(View, { props: { scope, selected } }); await flushPromises() }
async function prepare() {
  await open(); await view!.get('input[aria-label="完整工程编号"]').setValue(candidate.number); await view!.get('input[aria-label="业务修订号"]').setValue('7'); await click('查找准确工程版本')
  await view!.get('select[aria-label="技术来源"]').setValue(technical.id)
  for (const label of ['关联产品范围', '关联工艺范围', '关联配置范围', '关联用途', '关联理由']) await view!.get(`textarea[aria-label="${label}"]`).setValue(`Private ${label}`)
  await view!.get('input[aria-label="关联生效起日"]').setValue('2026-10-27')
}
async function submit() { await view!.get('form').trigger('submit'); await flushPromises() }
async function readRelation() { await click('读取当前关联'); await click(`BASE1 / ${candidate.number} · Rev 7 · 技术版本 9`) }
beforeEach(() => {
  vi.resetAllMocks(); localStorage.clear(); localStorage.setItem(AUTH_EPOCH, 'one'); api.allowed = new Set(['wms-plate-mold:engineering-link', 'plm-tool-specification:instance-associate', 'wms-plate-mold:query', 'plm-tool-specification:query', 'erp-plate-mold:query', 'plm-engineering-product:query'])
  api.scope.mockResolvedValue(ok(scope)); api.candidates.mockResolvedValue(ok([candidate])); api.list.mockResolvedValue(ok([relation])); api.read.mockResolvedValue(ok(relation))
  api.propose.mockImplementation(async (_id: string, _etag: string, body: ToolAssociationProposal) => ok(receipt(body)))
  api.decide.mockImplementation(async (_engineering: boolean, _etag: string, body: ToolAssociationDecision) => ok(receipt(body)))
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_key: string, _opts: unknown, fn: (lock: object | null) => unknown) => fn({}) } })
})
afterEach(() => { view?.unmount(); view = undefined })
it('chooses exact No/Rev and submits original technical and physical references with native If-Match', async () => {
  await prepare(); await submit(); expect(api.candidates).toHaveBeenCalledWith(id, candidate.number, 7, undefined)
  expect(api.propose.mock.calls[0]!.slice(0, 2)).toEqual([id, selected.etag]); expect(api.propose.mock.calls[0]![2]).toMatchObject({ technical, physical: reference, scope: { effectiveFrom: '2026-10-27T00:00:00Z', effectiveTo: null }, supersedes: null })
  expect(pendingToolAssociation(scope)).toBeNull(); await submit(); expect(api.propose).toHaveBeenCalledTimes(1); expect(view!.text()).toContain('技术批准尚未取得')
})
it('continues a qualified page explicitly and selects the exact source from the next page', async () => {
  const second = {
    ...candidate,
    baseCode: 'BASE-FULL-SECOND',
    technical: { ...technical, id: proposalId, version: '11', digest: 'f'.repeat(64) },
    native: { ...candidate.native, id: proposalId, version: '8' },
  }
  api.candidates.mockResolvedValueOnce({ ...ok([candidate]), nextCursor: technical.id })
    .mockResolvedValueOnce({ ...ok([second]), nextCursor: null })
  await prepare()
  await click('读取下一批工程候选')
  expect(api.candidates).toHaveBeenLastCalledWith(id, candidate.number, 7, technical.id)

  const source = view!.get('select[aria-label="技术来源"]')
  expect((source.element as HTMLSelectElement).value).toBe('')
  expect(source.text()).not.toContain('技术版本 9')
  expect(source.text()).toContain('BASE-FULL-SECOND / Exact raw e\u0301 / Rev 7 / 技术版本 11 · 草稿')
  expect(view!.findAll('button').some(b => b.text() === '读取下一批工程候选')).toBe(false)
  await submit()
  expect(api.propose).not.toHaveBeenCalled()

  await source.setValue(proposalId)
  await submit()
  expect(api.propose.mock.calls[0]![2]).toMatchObject({ technical: second.technical, physical: reference })
})
it('clears candidates and continuation on an exact query change even when the query changes back', async () => {
  api.candidates.mockResolvedValueOnce({ ...ok([candidate]), nextCursor: technical.id })
  await prepare()
  const revision = view!.get('input[aria-label="业务修订号"]')
  await revision.setValue('8')
  await revision.setValue('7')
  expect(view!.get('select[aria-label="技术来源"]').findAll('option')).toHaveLength(1)
  expect(view!.findAll('button').some(b => b.text() === '读取下一批工程候选')).toBe(false)
  await submit()
  expect(api.propose).not.toHaveBeenCalled()
})
it('does not substitute a newer candidate after a query changes', async () => {
  await prepare(); await view!.get('input[aria-label="业务修订号"]').setValue('8'); await submit(); expect(api.propose).not.toHaveBeenCalled(); expect(view!.find('select').text()).not.toContain('技术版本 9')
})
it('确定性 412 保留输入和原版本，清除未提交原键且不自动重发', async () => {
  api.propose.mockRejectedValue({ response: { status: 412 } }); await prepare(); await submit()
  expect(pendingToolAssociation(scope)).toBeNull(); expect(JSON.stringify(localStorage)).not.toContain('Private'); expect(view!.text()).toContain('输入和原版本已保留')
  expect(api.propose).toHaveBeenCalledTimes(1); expect((view!.get('select[aria-label="技术来源"]').element as HTMLSelectElement).value).toBe(technical.id)
  expect((view!.get('textarea[aria-label="关联理由"]').element as HTMLTextAreaElement).value).toBe('Private 关联理由')
})
it('requires the independent engineering action and sends one exact round to the chosen Owner', async () => {
  api.allowed.delete('plm-tool-specification:instance-associate'); await open(); await readRelation(); expect(view!.findAll('button').some(b => b.text() === '工程确认对应')).toBe(false)
  await view!.get('textarea[aria-label="关联确认依据"]').setValue('Physical inspection on this exact pair'); await click('实物确认对应')
  expect(api.decide.mock.calls[0]![0]).toBe(false); expect(api.decide.mock.calls[0]![2]).toMatchObject({ proposalId, roundId, subjectDigest: relation.subjectDigest, expectedControlRevision: '1', expectedGeneration: '1', decision: 'CONFIRM' })
  expect(view!.text()).not.toContain('双方已确认对应'); expect(view!.text()).toContain('本方操作已保存')
})
it('recovery rejects another proposal and retains unknown operations after identity changes', async () => {
  api.propose.mockRejectedValue(new Error('lost response')); await prepare(); await submit(); const pending = pendingToolAssociation(scope)!, body = api.propose.mock.calls[0]![2]
  api.operation.mockResolvedValue(ok({ operationId: pending.operationId, state: 'COMMITTED', result: { ...receipt(body), proposalId } })); await click('查询原关联操作'); expect(pendingToolAssociation(scope)).not.toBeNull()
  api.operation.mockResolvedValue(ok({ operationId: pending.operationId, state: 'COMMITTED', result: receipt(body) })); await click('查询原关联操作'); expect(pendingToolAssociation(scope)).toBeNull(); expect(api.propose).toHaveBeenCalledTimes(1)
  localStorage.setItem(AUTH_EPOCH, 'two'); window.dispatchEvent(new Event(AUTH_EVENT)); await flushPromises(); expect(view!.text()).not.toContain('Private')
})

it.each([
  { scenario: '技术重试', error: { response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } }, notice: '请先查询原操作' },
  { scenario: '丢失应答', error: new Error('连接中断，提交应答未知'), notice: '提交应答未知' },
])('$scenario 只保存三个原标识，从面板查询和关闭均不重发关联', async ({ error, notice }) => {
  await prepare()
  api.propose.mockRejectedValue(error)
  await submit()
  const command = api.propose.mock.calls[0]![2]
  const key = `cp6_tool_association_operation_v1:${scope.tenantId}:${scope.actorId}`
  const original = { objectId: id, operationId: command.operationId, proposalId: command.proposalId }
  expect(JSON.parse(localStorage.getItem(key)!)).toEqual(original)
  expect(pendingToolAssociation(scope)).toEqual(original)
  expect(JSON.stringify(localStorage)).not.toContain('Private')
  expect(view!.get('[role=alert]').text()).toContain(notice)

  api.operation.mockResolvedValueOnce(ok({ operationId: command.operationId, state: 'UNKNOWN' }))
  await click('查询原关联操作')
  expect(pendingToolAssociation(scope)).toEqual(original)
  api.operation.mockResolvedValueOnce(ok({ operationId: command.operationId, state: 'CLOSED' }))
  await click('结束未提交关联操作')
  expect(api.operation.mock.calls).toEqual([[command.operationId, false], [command.operationId, true]])
  expect(localStorage.getItem(key)).toBeNull()
  expect(view!.get('[role=status]').text()).toContain('未提交操作已结束')
  expect(api.propose).toHaveBeenCalledTimes(1)
  expect(api.decide).not.toHaveBeenCalled()
})

it.each([
  { status: 409, data: { message: 'TECHNICAL_RETRY' } },
  { status: 409, data: { message: 'OPERATIONS_OUTCOME_UNKNOWN' } },
  { status: 409, headers: { 'retry-after': '1' } },
])('共享拒绝判定保留带可重试信号的 4xx 原键', async response => {
  await prepare()
  api.propose.mockRejectedValue({ response })
  await submit()
  expect(pendingToolAssociation(scope)?.operationId).toBe(api.propose.mock.calls[0]![2].operationId)
  expect(api.propose).toHaveBeenCalledTimes(1)
})
it('clears private state on revoked authority and ignores late responses for another instance', async () => {
  await prepare(); api.list.mockRejectedValue({ response: { status: 403 } }); await click('读取当前关联'); expect(view!.emitted('authority-denied')).toHaveLength(1); expect(view!.text()).not.toContain('Exact technical text')
  let resolve!: (value: unknown) => void; api.list.mockReturnValue(new Promise(r => { resolve = r })); await click('读取当前关联'); await view!.setProps({ selected: { ...selected, reference: { ...reference, id: proposalId } } }); resolve(ok([relation])); await flushPromises(); expect(view!.text()).not.toContain('Test private scope')
})

it.each(['wms-plate-mold:query', 'plm-tool-specification:query', 'erp-plate-mold:query', 'plm-engineering-product:query'])('缺少 %s 时不读取或展示关联数据', async key => {
  api.allowed.delete(key); await open()
  expect(view!.find('section').exists()).toBe(false)
  expect(api.list).not.toHaveBeenCalled(); expect(api.candidates).not.toHaveBeenCalled()
})

it('权限版本事件清空已读数据并丢弃同对象的迟到响应', async () => {
  await prepare(); await readRelation(); expect(view!.text()).toContain('Test private scope')
  let complete!: (result: unknown) => void
  api.list.mockReturnValue(new Promise(resolve => { complete = resolve }))
  await click('读取当前关联')
  window.dispatchEvent(new Event('cp6-workspace-authority-changed')); await flushPromises()
  complete(ok([relation])); await flushPromises()
  expect(view!.text()).not.toContain('Test private scope'); expect(view!.text()).not.toContain('Exact technical text')
  expect((view!.get('textarea[aria-label="关联理由"]').element as HTMLTextAreaElement).value).toBe('')
})

it('选中历史实例时，在写入恢复键前拒绝提案', async () => {
  await prepare(); await view!.setProps({ selected: { ...selected, isCurrent: false } }); await submit()
  expect(api.propose).not.toHaveBeenCalled(); expect(pendingToolAssociation(scope)).toBeNull()
})

it('等待范围回查期间撤回写权，不发送命令且不留下恢复键', async () => {
  await prepare(); let complete!: (result: unknown) => void
  api.scope.mockReturnValue(new Promise(resolve => { complete = resolve }))
  await submit(); api.allowed.delete('wms-plate-mold:engineering-link'); complete(ok(scope)); await flushPromises()
  expect(api.propose).not.toHaveBeenCalled(); expect(pendingToolAssociation(scope)).toBeNull()
})

it.each([400, 401, 403, 404, 409, 412, 422, 428])('确定性 %s 不保留未提交原键', async status => {
  await prepare(); api.propose.mockRejectedValue({ response: { status } }); await submit()
  expect(api.propose).toHaveBeenCalledTimes(1); expect(pendingToolAssociation(scope)).toBeNull()
})

it.each([408, 423, 425, 429, 503])('未知或可重试 %s 保留原键，不重复提交', async status => {
  await prepare(); api.propose.mockRejectedValue({ response: { status } }); await submit(); await submit()
  expect(api.propose).toHaveBeenCalledTimes(1); expect(pendingToolAssociation(scope)).not.toBeNull()
})

it('当前实例停用后仍可明确撤回旧关联，但不能确认对应或提出新关联', async () => {
  await open(); await view!.setProps({ selected: { ...selected, source: { ...selected.source, status: 2 } } }); await readRelation()
  await view!.get('textarea[aria-label="关联确认依据"]').setValue('实物停用，明确终结旧关联')
  expect(view!.findAll('button').find(b => b.text() === '实物确认对应')!.attributes('disabled')).toBeDefined()
  await click('实物撤回对应')
  expect(api.decide.mock.calls[0]![2].decision).toBe('WITHDRAW'); expect(pendingToolAssociation(scope)).toBeNull()
  expect(api.propose).not.toHaveBeenCalled()
})
