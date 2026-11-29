import { mount } from '@vue/test-utils'
import { describe, it, expect } from 'vitest'
import Panel from './RequirementImpactPanel.vue'
import type { ImpactContext, ImpactConsumer, ImpactHandoff } from '@/api/plm/requirementImpact'
const reference = (version: string) => ({ owner: 'Main.Plm.RequirementSet.v1', id: 'set', version, digest: 'a'.repeat(64) })
const setReadActions = ['plm-engineering-requirement:query', 'plm-requirement-set:query']
const iterationReadActions = ['plm-engineering-iteration:query', ...setReadActions]
const row = (): ImpactConsumer => ({ iteration: { ...reference('3'), id: 'iteration', owner: 'Main.Plm.EngineeringIteration.v1' }, name: '实际工程迭代', adopted: reference('1'), inputVersion: '1', planVersion: '2', stage: 'IN_DESIGN', state: 'PENDING', case: { id: 'case', requestId: 'request', candidate: reference('2'), capturedIteration: { ...reference('3'), id: 'iteration' }, adopted: reference('1'), inputVersion: '1', capturedPlanVersion: '2', capturedStage: 'IN_DESIGN', actorId: 'source-owner', recordedAt: '2026-11-04T10:00:00Z', assessment: null } })
const source = (): ImpactContext => ({ candidate: reference('2'), coverage: 'CURRENT_MAIN_ITERATION_ONLY', etag: 'context', request: null, consumers: [row()] })
const click = async (w: ReturnType<typeof mount>, label: string) => { await w.findAll('button').find(b => b.text() === label)!.trigger('click') }
describe('actual requirement impact decisions', () => {
  it('只有外部采用方时按各自交接原件展示判据前后值、新增和移除项', () => {
    const original = reference('1'), candidate = reference('2')
    const use = { consumer: { owner: 'SIMULATED.VER', id: '试验计划', version: '1', digest: 'b'.repeat(64) }, adopted: original, use: '复核原计划' }
    const criterion = { id: 'torque', kind: 'QUANTITATIVE', object: '紧固件', conditions: '室温', methodRequirement: '扭矩试验',
      lower: '11.125', lowerInclusive: true, upper: '18.000', upperInclusive: true, proposedUnit: 'N·m', unitBasis: '原要求条款', precision: '0.001' }
    const intent: ImpactHandoff['intent'] = { operationId: 'original-request', action: 'REQUEST', candidate, adoption: use, reason: '准确判据发生变化', changes: [
      { requirementId: 'req-1', area: 'CRITERION', item: 'torque', change: 'CHANGED', before: JSON.stringify(criterion), after: JSON.stringify({ ...criterion, lower: '12.875' }) },
      { requirementId: 'req-2', area: 'MEMBERSHIP', item: 'member', change: 'ADDED', before: null, after: JSON.stringify(original) }
    ] }
    const workOrder = { ...use, consumer: { ...use.consumer, owner: 'SIMULATED.WO', id: '活动工单' } }
    const removal: ImpactHandoff['intent'] = { ...intent, adoption: workOrder, changes: [
      { requirementId: 'req-3', area: 'CRITERION', item: 'source', change: 'REMOVED', before: JSON.stringify('旧工单要求'), after: null }
    ] }
    const w = mount(Panel, { props: { disabled: false, canWrite: false, candidateVersion: '2', source: {
      ...source(), consumers: [], coverage: 'REGISTERED_OWNERS_AND_MAIN_ITERATION', otherAdoptions: [use, workOrder],
      handoffs: [{ intent, receipt: null }, { intent: removal, receipt: { original: workOrder.consumer, state: 'RECEIVED' } }]
    } } })
    const [ver, wo] = w.findAll('details')
    expect(ver!.get('summary').text()).toContain('试验计划')
    const [torque, added] = ver!.findAll('article')
    expect(torque!.text()).toContain('torque')
    const [before, after] = torque!.findAll('pre').map(el => el.text())
    expect(before).toContain('下限：11.125')
    expect(after).toContain('下限：12.875')
    expect(after).toContain('上限：18.000')
    expect(added!.findAll('pre')[0]!.text()).toBe('无此项')
    expect(added!.findAll('pre')[1]!.text()).toContain(original.digest)
    expect(wo!.get('summary').text()).toContain('活动工单')
    expect(wo!.get('article > p').text()).toContain('source')
    expect(wo!.findAll('pre').map(el => el.text())).toEqual(['旧工单要求', '无此项'])
    expect(w.emitted('difference')).toBeUndefined()
    w.unmount()
  })

  it('renders precise criterion values without numeric conversion and only offers withdrawal for an older draft', () => {
    const current = source(); current.isCurrent = false; current.candidateState = 'DRAFT'; current.request = { id: 'request', action: 'REQUEST', actorId: 'source-owner', reason: 'Original impact', recordedAt: '2026-11-04T10:00:00Z' }
    const exact = '100000000000000000000000000.0000000000000000000002'
    const w = mount(Panel, { props: { source: current, disabled: false, canWrite: true, difference: { requiredReadActions: setReadActions, before: reference('1'), after: reference('2'), changes: [{ requirementId: 'requirement', area: 'CRITERION', item: 'force', change: 'ADDED', before: null, after: JSON.stringify({ upper: exact, upperInclusive: false }) }] } } })
    expect(w.text()).toContain(`上限：${exact}`); expect(w.text()).toContain('包含上限：否')
    expect(w.findAll('button').some(b => b.text() === '发起影响请求')).toBe(false); expect(w.findAll('button').some(b => b.text() === '撤回此影响请求')).toBe(true); w.unmount()
  })
  it('cancel makes no request; confirmation preserves the explicit request basis', async () => {
    const w = mount(Panel, { props: { source: source(), disabled: false, canWrite: true } })
    await w.get('[aria-label="影响请求依据"]').setValue('核对更改对当前产品设计的影响')
    await w.get('form').trigger('submit'); await click(w, '取消'); expect(w.emitted('request')).toBeUndefined()
    await w.get('form').trigger('submit'); await click(w, '确认发起')
    expect(w.emitted('request')![0]).toEqual(['REQUEST', '核对更改对当前产品设计的影响'])
    expect(w.text()).toContain('外部系统和其他业务链不在此查询范围'); w.unmount()
  })
  it('readiness records a plan only; permission loss discards unconfirmed assessment', async () => {
    const value = row(), w = mount(Panel, { props: { iteration: { requiredReadActions: iterationReadActions, iteration: value.iteration, cases: [value] }, disabled: false, canWrite: true } })
    await click(w, '评估此迭代影响'); await w.get('[aria-label="影响结论"]').setValue('READY_TO_ADOPT')
    await w.get('[aria-label="影响评估依据"]').setValue('批准后由原迭代命令替换输入'); await w.get('form').trigger('submit')
    await w.setProps({ canWrite: false }); expect(w.find('[aria-label="确认影响评估"]').exists()).toBe(false); expect(w.emitted('assess')).toBeUndefined()
    await w.setProps({ canWrite: true }); await click(w, '评估此迭代影响')
    await w.get('[aria-label="影响结论"]').setValue('READY_TO_ADOPT'); await w.get('[aria-label="影响评估依据"]').setValue('新版批准后采用')
    await w.get('form').trigger('submit'); await click(w, '确认评估')
    expect(w.emitted('assess')![0]).toEqual([value, 'READY_TO_ADOPT', '新版批准后采用']); expect(value.adopted.version).toBe('1'); w.unmount()
  })
  it('按准确历史版登记撤销意图并区分待回执和迭代已接收', async () => {
    const original = reference('1'), use = { consumer: { owner: 'SIMULATED.WO', id: '工单-A', version: 'W1', digest: 'b'.repeat(64) }, adopted: original, use: '活动工单' }
    const intent = { operationId: 'original-request', action: 'PROPOSE_WITHDRAWAL' as const, candidate: original, adoption: use, reason: '撤销原版', changes: [] }
    const w = mount(Panel, { props: { source: { ...source(), candidate: original, candidateState: 'APPROVED', isCurrent: false,
      coverage: 'REGISTERED_OWNERS_AND_MAIN_ITERATION', handoffs: [{ intent, receipt: null }] }, disabled: false, canWrite: true } })
    expect(w.text()).toContain('待采用方回执')
    await w.get('[aria-label="影响请求依据"]').setValue('原工单待处置')
    await click(w, '登记原版撤销与处置申请')
    expect(w.emitted('request')![0]).toEqual(['PROPOSE_WITHDRAWAL', '原工单待处置'])
    await w.setProps({ source: null, iteration: { requiredReadActions: iterationReadActions, iteration: row().iteration, cases: [], withdrawalRequests: [{ intent, receipt: { original: use.consumer, state: 'RECEIVED' } }] } })
    expect(w.text()).toContain('已收到，待评估')
    expect(w.text()).toContain('原采用 1')
    w.unmount()
  })

})
