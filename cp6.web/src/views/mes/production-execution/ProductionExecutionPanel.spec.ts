import { mount, flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { currentContext, matchesExecution, type ExecutionCommand, type ExecutionReceipt } from '@/api/mes/productionExecution'
import { readExecution } from '@/auth/productionExecutionRecovery'
import ProductionExecutionPanel from './ProductionExecutionPanel.vue'

const state = vi.hoisted(() => ({
  stamp: 'demo-a', context: vi.fn(), record: vi.fn(), original: vi.fn(),
}))
vi.mock('@/auth/identity', () => ({ identityStamp: () => state.stamp, AUTH_EVENT: 'identity' }))
vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => true }) }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (s: string) => s }) }))
vi.mock('@/api/mes/productionExecution', async (real) => ({
  ...await real<typeof import('@/api/mes/productionExecution')>(),
  executionApi: state,
}))
const id = 'ac345dec-434b-4852-8c8d-80b6d97e1203'
const hash = 'a'.repeat(64)
const intent = {
  rootId: id, snapshotId: id, snapshotDigest: hash, releaseId: id, occurrenceId: id, processId: id,
  workOrderNo: 'WO-1', generation: id, identityDomain: id, expectedRevision: '1', evidenceDigest: hash,
  source: { owner: 'MES_SITE', id, version: '1', digest: hash }, action: 'REPORT', mode: 'CUMULATIVE',
  good: '100', defect: '0', occurredAt: '2026-12-12T09:00:00Z', priorGood: '0', priorDefect: '0', output: 'NONE', targets: [],
}
const command = { operationId: id, intent } as ExecutionCommand
const receipt = { ...command, revision: '2', good: '100', defect: '0', state: 'RUNNING', addedGood: '100', addedDefect: '0',
  outputs: [], materials: [] } as ExecutionReceipt
const context = { rootId: id, workOrderNo: 'WO-1', snapshotId: id, snapshotDigest: hash, releaseId: id, suspended: false,
  operations: [{ occurrenceId: id, processId: id, processCode: 'OP10', name: '裁切', state: 'RUNNING',
    revision: '1', good: '0', defect: '0', intent }] }
const open = () => mount(ProductionExecutionPanel, { props: { no: 'WO-1' } })
beforeEach(() => {
  sessionStorage.clear()
  state.stamp = 'demo-a'
  vi.resetAllMocks()
  state.context.mockResolvedValue(context)
})
describe('工序执行', () => {
  it('原键、对象和现场依据逐项核对，拒绝单侧及双侧缺失', () => {
    expect(matchesExecution(command, { ...receipt, operationId: id.toUpperCase() })).toBe(true)
    for (const name of Object.keys(intent)) {
      const broken = { ...intent, [name]: undefined }
      expect(matchesExecution(command, { ...receipt, intent: broken })).toBe(false)
      expect(matchesExecution({ ...command, intent: broken }, { ...receipt, intent: broken })).toBe(false)
    }
    for (const name of ['owner', 'id', 'version', 'digest']) {
      for (const value of [undefined, null, '', '错误']) {
        const broken = { ...intent, source: { ...intent.source, [name]: value } }
        expect(matchesExecution(command, { ...receipt, intent: broken })).toBe(false)
        expect(matchesExecution({ ...command, intent: broken }, { ...receipt, intent: broken })).toBe(false)
      }
    }
    expect(matchesExecution(command, { ...receipt, state: 'ENDED' })).toBe(false)
    expect(matchesExecution(command, { ...receipt, revision: '1' })).toBe(false)
    expect(matchesExecution(command, { ...receipt, addedGood: '99' })).toBe(false)
  })
  it('材料目标逐项匹配原承接和转移依据，不用数量合计推定目标', () => {
    const target = { obligationId: id, binding: { ref: { owner: 'MAT', id, version: '1' }, digest: hash },
      applicationId: id, selector: 'PROCESSED', basisDomainId: id }
    const i = { ...intent, targets: [target] }
    const material = { ...target, basis: { ...intent.source, owner: 'MES_EXEC' }, previous: null, quantity: '100' }
    const r = { ...receipt, intent: i, materials: [material] }
    expect(matchesExecution(r, r)).toBe(true)
    expect(matchesExecution(r, { ...r, materials: [] })).toBe(false)
    expect(matchesExecution(r, { ...r, materials: [{ ...material, applicationId: crypto.randomUUID() }] })).toBe(false)
    const wrong = { ...target, binding: { ...target.binding, ref: { ...target.binding.ref, owner: 'MES_WO' } } }
    expect(matchesExecution(r, { ...r, intent: { ...i, targets: [wrong] } })).toBe(false)
    expect(matchesExecution(r, { ...r, materials: [{ ...material, ...wrong }] })).toBe(false)
    const noDomain = { ...target, basisDomainId: '' }
    const invalid = { ...r, intent: { ...i, targets: [noDomain] } }
    expect(matchesExecution(invalid, invalid)).toBe(false)
    expect(matchesExecution(r, { ...r, materials: [{ ...material, ...noDomain }] })).toBe(false)
  })
  it('同域两目标共享版本及前驱，不同域不能互用依据', () => {
    const other = crypto.randomUUID()
    const targets = [id, other].map(obligationId => ({
      obligationId, applicationId: crypto.randomUUID(), basisDomainId: id, selector: 'PROCESSED',
      binding: { ref: { owner: 'MAT', id: obligationId, version: '1' }, digest: hash },
    }))
    const previous = { ...intent.source, owner: 'MES_EXEC' }
    const basis = { ...previous, version: '2', digest: 'b'.repeat(64) }
    const materials = targets.map(m => ({ ...m, basis, previous, quantity: '100' }))
    const r = { ...receipt, intent: { ...intent, targets }, materials }
    expect(matchesExecution(r, r)).toBe(true)
    const [a, b] = [materials[0]!, materials[1]!]
    expect(matchesExecution(r, { ...r, materials: [a, { ...b, basis: { ...basis, digest: hash } }] })).toBe(false)
    expect(matchesExecution(r, { ...r, materials: [a, { ...b, previous: { ...previous, digest: basis.digest } }] })).toBe(false)
    const separate = { ...targets[1]!, basisDomainId: other }
    const independent = { ...r, intent: { ...r.intent, targets: [targets[0]!, separate] },
      materials: [a, { ...b, ...separate, basis: { ...basis, id: other }, previous: { ...previous, id: other } }] }
    expect(matchesExecution(independent, independent)).toBe(true)
    expect(matchesExecution(independent, { ...independent, materials: [a, { ...b, ...separate }] })).toBe(false)
  })
  it('写前落盘，未返回就重挂仅允许原键查询，迟到旧响应无效', async () => {
    let finish!: (r: ExecutionReceipt) => void
    state.record.mockImplementation(() => new Promise(resolve => { finish = resolve }))
    const first = open()
    await flushPromises()
    await first.get('[data-exec-action]').trigger('click')
    const sent = state.record.mock.calls[0]![0]
    first.unmount()
    const second = open()
    await flushPromises()
    expect(second.find('[data-exec-action]').exists()).toBe(false)
    finish({ ...receipt, ...sent })
    await flushPromises()
    state.original.mockResolvedValue({ ...receipt, ...sent })
    await second.get('[data-exec-recover]').trigger('click')
    await flushPromises()
    expect(state.original).toHaveBeenCalledWith(id, sent.operationId)
    expect(state.record).toHaveBeenCalledTimes(1)
    expect(second.text()).toContain('已确认')
    expect(second.find('[data-exec-action]').exists()).toBe(false)
    second.unmount()
  })
})

describe('执行恢复边界', () => {
  it('计量写前拒绝保留原因，重挂可按原体重试也可退出重读', async () => {
    state.record.mockRejectedValue({ response: { status: 409, data: { code: 409, message: 'EXEC_METER_UNPROVEN' } } })
    const panel = open()
    await flushPromises()
    await panel.get('[data-exec-action]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('计量限制')
    expect(readExecution('WO-1')?.state).toBe('REJECTED')
    panel.unmount()
    const again = open()
    await flushPromises()
    expect(again.text()).toContain('计量限制')
    await again.get('[data-exec-retry]').trigger('click')
    await flushPromises()
    expect(state.record.mock.calls[1]![0]).toEqual(state.record.mock.calls[0]![0])
    await again.get('[data-exec-discard]').trigger('click')
    await flushPromises()
    expect(readExecution('WO-1')).toBeNull()
    expect(again.find('[data-exec-action]').exists()).toBe(true)
    again.unmount()
  })
  it.each([[409, 'OTHER_CONFLICT'], [503, 'OPERATIONS_OUTCOME_UNKNOWN'], [409, 'TECHNICAL_RETRY']])(
    '未知响应 %i %s 查无结果也只保留原键', async (status, message) => {
      state.record.mockRejectedValue({ response: { status, data: { code: status, message } } })
      state.original.mockRejectedValue({ response: { status: 404, data: { code: 404, message: 'RESOURCE_NOT_FOUND' } } })
      const panel = open()
      await flushPromises()
      await panel.get('[data-exec-action]').trigger('click')
      await flushPromises()
      const sent = state.record.mock.calls[0]![0]
      await panel.get('[data-exec-recover]').trigger('click')
      await flushPromises()
      expect(readExecution('WO-1')).toMatchObject({ state: 'UNKNOWN', command: sent })
      expect(panel.find('[data-exec-discard]').exists()).toBe(false)
      expect(panel.find('[data-exec-retry]').exists()).toBe(false)
      expect(state.record).toHaveBeenCalledTimes(1)
      panel.unmount()
    })
  it('原键查回成功后单列当前暂停，执行中的旧回执不授予新动作', async () => {
    state.record.mockRejectedValue(new Error('模拟提交失联'))
    const panel = open()
    await flushPromises()
    await panel.get('[data-exec-action]').trigger('click')
    await flushPromises()
    const sent = state.record.mock.calls[0]![0]
    state.original.mockResolvedValue({ ...receipt, ...sent })
    const paused = { ...context, suspended: true, operations: [
      { ...context.operations[0]!, revision: '2', good: '100', intent: null }] }
    expect(currentContext('WO-1', { ...context, suspended: true })).toBe(false)
    state.context.mockResolvedValue(paused)
    await panel.get('[data-exec-recover]').trigger('click')
    await flushPromises()
    expect(panel.get('[data-exec-original]').text()).toContain('执行中')
    expect(panel.get('[data-exec-suspended]').text()).toContain('暂停')
    expect(panel.text()).not.toContain('暂无可确认的现场依据')
    expect(panel.find('[data-exec-action]').exists()).toBe(false)
    expect(readExecution('WO-1')).toBeNull()
    state.context.mockResolvedValue({ ...paused, suspended: false })
    await panel.get('header button').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('暂无可确认的现场依据')
    expect(panel.find('[data-exec-suspended]').exists()).toBe(false)
    panel.unmount()
  })
  it('初次产出若返回合法的第二版，提交和查回均不能清掉原键', async () => {
    const end = { ...intent, action: 'COMPLETE', mode: 'NONE', good: '0', priorGood: '100', output: id }
    state.context.mockResolvedValue({ ...context, operations: [{ ...context.operations[0], good: '100', intent: end }] })
    const wrongVersion = (c: ExecutionCommand) => ({ ...receipt, ...c, state: 'ENDED', addedGood: '0',
      outputs: [{ occurrenceId: id, outputId: id, quantity: '100', unit: 'EA',
        basis: { ...intent.source, id: c.operationId, owner: 'MES-EXEC', version: '2' } }] })
    state.record.mockImplementation(async c => wrongVersion(c))
    const panel = open()
    await flushPromises()
    await panel.get('[data-exec-action]').trigger('click')
    await flushPromises()
    const sent = state.record.mock.calls[0]![0]
    state.original.mockResolvedValue(wrongVersion(sent))
    await panel.get('[data-exec-recover]').trigger('click')
    await flushPromises()
    expect(readExecution('WO-1')).toMatchObject({ state: 'UNKNOWN', command: sent })
    expect(panel.find('[data-exec-discard]').exists()).toBe(false)
    expect(state.record).toHaveBeenCalledTimes(1)
    panel.unmount()
  })
  it('两次确认回滚可原体重试，主动放弃后新现场原件分配新键', async () => {
    state.record.mockRejectedValueOnce({ response: { status: 503, data: { code: 503, message: 'TECHNICAL_RETRY' } } })
      .mockRejectedValueOnce({ response: { status: 409, data: { code: 409, message: 'WORK_ORDER_EXECUTION_SUSPENDED' } } })
      .mockImplementationOnce(() => new Promise(() => {}))
    const wrapper = open()
    await flushPromises()
    await wrapper.get('[data-exec-action]').trigger('click')
    await flushPromises()
    await wrapper.get('[data-exec-retry]').trigger('click')
    await flushPromises()
    expect(state.record.mock.calls[1]![0]).toEqual(state.record.mock.calls[0]![0])
    expect(wrapper.text()).toContain('已暂停')
    const next = { ...intent, evidenceDigest: 'b'.repeat(64) }
    state.context.mockResolvedValue({ ...context, operations: [{ ...context.operations[0], intent: next }] })
    await wrapper.get('[data-exec-discard]').trigger('click')
    await flushPromises()
    await wrapper.get('[data-exec-action]').trigger('click')
    expect(state.record.mock.calls[2]![0].operationId).not.toBe(state.record.mock.calls[0]![0].operationId)
    expect(state.record.mock.calls[2]![0].intent).toEqual(next)
    wrapper.unmount()
  })
  it('真实异体冲突和无法识别的拒绝不允许再提交', async () => {
    state.record.mockRejectedValue({ response: { status: 409, data: { code: 409, message: 'ORIGINAL_OPERATION_INPUT_CONFLICT' } } })
    state.original.mockResolvedValue(receipt)
    const wrapper = open()
    await flushPromises()
    await wrapper.get('[data-exec-action]').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('其他正文')
    await wrapper.get('[data-exec-recover]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-exec-retry]').exists()).toBe(false)
    expect(wrapper.find('[data-exec-discard]').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('已确认')
    wrapper.unmount()
  })
  it('切换工单后迟到的成功和失败均无效，换身份丢弃未决', async () => {
    let fail!: (e: unknown) => void
    state.record.mockImplementation(() => new Promise((_, reject) => { fail = reject }))
    const wrapper = open()
    await flushPromises()
    await wrapper.get('[data-exec-action]').trigger('click')
    await wrapper.setProps({ no: 'WO-2' })
    await flushPromises()
    fail({ response: { status: 409, data: { code: 409, message: 'WORK_ORDER_EXECUTION_SUSPENDED' } } })
    await flushPromises()
    expect(wrapper.text()).not.toContain('已暂停')
    expect(wrapper.find('[data-exec-action]').exists()).toBe(false)
    await wrapper.setProps({ no: 'WO-1' })
    expect(wrapper.find('[data-exec-recover]').exists()).toBe(true)
    state.stamp = 'demo-b'
    window.dispatchEvent(new Event('identity'))
    await flushPromises()
    expect(wrapper.find('[data-exec-recover]').exists()).toBe(false)
    expect(wrapper.find('[data-exec-action]').exists()).toBe(true)
    wrapper.unmount()
  })
  it('旧读取迟到及状态不匹配时不显示可提交动作', async () => {
    let finish!: (v: unknown) => void
    state.context.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    const wrapper = open()
    await wrapper.setProps({ no: 'WO-2' })
    finish(context)
    await flushPromises()
    expect(wrapper.find('[data-exec-action]').exists()).toBe(false)
    state.context.mockResolvedValue({ ...context, operations: [{ ...context.operations[0], state: 'ENDED' }] })
    await wrapper.setProps({ no: 'WO-1' })
    await flushPromises()
    expect(wrapper.find('[data-exec-action]').exists()).toBe(false)
    wrapper.unmount()
  })
  it('无效存储阻止写，拒绝缺字段或错归属的最终依据', async () => {
    sessionStorage.setItem('cp6-mes-execution-v1:WO-1', '{')
    const wrapper = open()
    await flushPromises()
    expect(wrapper.find('[data-exec-action]').exists()).toBe(false)
    expect(state.record).not.toHaveBeenCalled()
    wrapper.unmount()
    const end = { ...intent, action: 'COMPLETE', mode: 'NONE', good: '0', priorGood: '100', output: id }
    const output = { occurrenceId: id, outputId: id, basis: { ...intent.source, owner: 'MES-EXEC' }, quantity: '100', unit: 'EA' }
    const r = { ...receipt, intent: end, outputs: [output], addedGood: '0', state: 'ENDED' }
    expect(matchesExecution(r, r)).toBe(true)
    expect(matchesExecution(r, { ...r, outputs: [{ ...output, basis: { ...output.basis, version: '2' } }] })).toBe(false)
    expect(matchesExecution(r, { ...r, outputs: [] })).toBe(false)
    expect(matchesExecution(r, { ...r, good: '99' })).toBe(false)
    for (const name of ['id', 'version', 'owner', 'digest']) {
      for (const invalid of [null, undefined, '', '错']) {
        expect(matchesExecution(r, { ...r, outputs: [{ ...output, basis: { ...output.basis, [name]: invalid } }] })).toBe(false)
      }
    }
  })
})
