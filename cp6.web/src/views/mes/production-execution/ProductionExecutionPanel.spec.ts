import { mount, flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { matchesExecution, type ExecutionCommand, type ExecutionReceipt } from '@/api/mes/productionExecution'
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
const context = { rootId: id, workOrderNo: 'WO-1', snapshotId: id, snapshotDigest: hash, releaseId: id,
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
      applicationId: id, selector: 'PROCESSED' }
    const i = { ...intent, targets: [target] }
    const material = { ...target, basis: { ...intent.source, owner: 'MES_EXEC' }, previous: null, quantity: '100' }
    const r = { ...receipt, intent: i, materials: [material] }
    expect(matchesExecution(r, r)).toBe(true)
    expect(matchesExecution(r, { ...r, materials: [] })).toBe(false)
    expect(matchesExecution(r, { ...r, materials: [{ ...material, applicationId: crypto.randomUUID() }] })).toBe(false)
    const wrong = { ...target, binding: { ...target.binding, ref: { ...target.binding.ref, owner: 'MES_WO' } } }
    expect(matchesExecution(r, { ...r, intent: { ...i, targets: [wrong] } })).toBe(false)
    expect(matchesExecution(r, { ...r, materials: [{ ...material, ...wrong }] })).toBe(false)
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
    expect(matchesExecution(r, { ...r, outputs: [] })).toBe(false)
    expect(matchesExecution(r, { ...r, good: '99' })).toBe(false)
    for (const name of ['id', 'version', 'owner', 'digest']) {
      for (const invalid of [null, undefined, '', '错']) {
        expect(matchesExecution(r, { ...r, outputs: [{ ...output, basis: { ...output.basis, [name]: invalid } }] })).toBe(false)
      }
    }
  })
})
