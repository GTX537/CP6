// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, ref } from 'vue'
import { mount } from '@vue/test-utils'
import { checkCoding, checkMaster, matchesResult, useMasterCommand, type PendingCommand, type MasterRequest } from './masterCommand'
import SpaceMasterReview from './SpaceMasterReview.vue'

const session = vi.hoisted(() => ({ stamp: '模拟身份 A' }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => session.stamp, AUTH_EVENT: 'identity-change' }))
const uuid = (n: number) => `abcdefab-1234-4234-8234-${String(n).padStart(12, '0')}`
const scope = { version: uuid(1), floor: uuid(2) }
const item = { locationLogicalId: uuid(3), rackLogicalId: uuid(4), rackCode: 'A', columnNo: 1, levelNo: 1, depthNo: 1,
  currentCode: 'OLD', proposedCode: 'Z-01', decision: 'modify', reason: 'rebuild', ruleId: uuid(5) }
const body = { schemaVersion: 1, commandBatchId: uuid(6), clientInstanceId: uuid(7), leaseId: uuid(8),
  mode: 'rebuild', expectedFloorRevision: 0, expectedContentRevision: 8, proposalHash: 'b'.repeat(64) }
const expected = { commandBatchId: body.commandBatchId, floorRevision: 1, versionContentRevision: 9,
  proposalHash: body.proposalHash, appliedCount: 1, appliedItems: [item], idempotentReplay: false }
const proposal = { schemaVersion: 1, modelVersionId: scope.version, floorLogicalId: scope.floor, mode: body.mode,
  baseFloorRevision: 0, baseContentRevision: 8, proposalHash: body.proposalHash, ruleSetHash: 'a'.repeat(64),
  changedCount: 1, protectedCount: 0, unchangedCount: 0, items: [item],
  rules: [{ ruleId: uuid(5), ruleName: '模拟编码', scopeType: 0, ruleHash: 'c'.repeat(64) }] }
const pending: PendingCommand = { ...scope, kind: 'coding', body, expected, stamp: session.stamp, phase: 'UNKNOWN' }
const copy = <T>(data: T): T => JSON.parse(JSON.stringify(data))
beforeEach(() => { sessionStorage.clear(); session.stamp = '模拟身份 A' })

describe('编码确认与命令恢复', () => {
  it('复核货架拖动时核对象和位置全体，筛选隐藏冲突也不能确认', async () => {
    const input: MasterRequest = { layout: { schemaVersion: 1, commandBatchId: uuid(6), clientInstanceId: uuid(7),
      leaseId: uuid(8), expectedFloorRevision: 0, expectedContentRevision: 8,
      commands: [{ type: 'DeleteRack', targetLogicalId: uuid(4), commandId: uuid(9), deleteObject: { cascade: true } }] } }
    const revision = { logicalId: uuid(4), revisionId: uuid(10), lifecycleState: 'RemoveRequested', rowVersion: 'AAAAAA==' }
    const result = { commandBatchId: uuid(6), versionContentRevision: 9, floorRevision: 1,
      idempotentReplay: false, appliedCommands: [{ type: 'DeleteRack', commandId: uuid(9), targetLogicalId: uuid(4) }],
      affectedRacks: [{ revision, x: 1200 }], affectedRackLevels: [], affectedLocations: [], affectedZones: [], affectedAisles: [] }
    const change = { kind: 'SpaceRackRevision', logicalId: uuid(4), before: JSON.stringify({ LogicalId: uuid(4), X: 0 }),
      after: JSON.stringify({ LogicalId: uuid(4), X: 1200 }), reference: 'wms-bound', conflict: 'protected-location' }
    const master = { ...proposal, commandBatchId: uuid(6), changes: [change], expected: result }
    if (!checkMaster(scope, input, master)) throw new Error('合法预览被拒绝')
    const record: PendingCommand = { ...pending, kind: 'master', body: { ...input, proposalHash: master.proposalHash }, expected: result }
    expect(matchesResult(record, result)).toBe(true)
    for (const invalid of [{ ...revision, logicalId: uuid(2) }, { ...revision, revisionId: uuid(2) }, { ...revision, rowVersion: '' }]) {
      expect(matchesResult(record, { ...result, affectedRacks: [{ revision: invalid, x: 1200 }] })).toBe(false)
    }
    const wrapper = mount(SpaceMasterReview, { global: { stubs: {
      ElDialog: { template: '<div><slot /><slot name="footer" /></div>' },
      ElButton: { template: '<button><slot /></button>' },
    } } })
    const confirmation = wrapper.vm.review(master)
    await wrapper.vm.$nextTick()
    await wrapper.get('input').setValue('隐藏此行')
    expect(wrapper.text()).toContain('冲突 1（隐藏 1）')
    expect(wrapper.findAll('button').at(-1)?.attributes('disabled')).toBeDefined()
    await wrapper.get('button').trigger('click')
    await expect(confirmation).resolves.toBe(false)
    wrapper.unmount()
  })

  it.each([['retry-command-batch', 'ROLLED_BACK'], ['create-new-command-batch', 'CONFLICT']])(
    '409 按恢复动作区分临时冲突和异体冲突 %s', async (action, phase) => {
      const post = vi.fn().mockRejectedValue({ response: { status: 409, data: { code: 'SPACE_COMMAND_CONFLICT', recovery: { action } } } })
      let state!: ReturnType<typeof useMasterCommand>
      const wrapper = mount(defineComponent({ setup() {
        state = useMasterCommand(ref(scope.version), ref(scope.floor), { post, get: vi.fn() })
        return () => h('div')
      } }))
      await expect(state.send('coding', body, expected)).rejects.toBeTruthy()
      expect(state.pending.value?.phase).toBe(phase)
      state.discard()
      expect(state.pending.value).toBeNull()
      wrapper.unmount()
    })

  it('逐个校验结果字段，字符串标识按 UUID 值比较', () => {
    expect(checkCoding(scope, body, proposal)).toBe(true)
    expect(checkCoding(scope, body, { ...proposal, changedCount: 0 })).toBe(false)
    expect(matchesResult(pending, { ...expected, commandBatchId: body.commandBatchId.toUpperCase(), idempotentReplay: true })).toBe(true)
    for (const node of [expected, item]) {
      for (const key of Object.keys(node)) {
        if (key === 'idempotentReplay') continue
        const changed = copy(expected)
        const target = (node === item ? changed.appliedItems[0] : changed) as Record<string, unknown>
        target[key] = typeof target[key] === 'number' ? Number(target[key]) + 1 : '错误内容'
        expect(matchesResult(pending, changed), key).toBe(false)
      }
    }
    for (const bad of [undefined, null, '', NaN]) {
      const changed = { ...expected, appliedItems: [{ ...item, rackLogicalId: bad }] }
      expect(matchesResult(pending, changed)).toBe(false)
      expect(matchesResult({ ...pending, expected: changed }, changed)).toBe(false)
    }
  })

  it('请求在途卸载后，只用原键查回，迟到的响应不能清另一条请求', async () => {
    const post = vi.fn(() => new Promise<unknown>(() => {}))
    const get = vi.fn().mockResolvedValueOnce({ ...expected, appliedCount: 0 }).mockResolvedValueOnce(expected)
    function open() {
      let state!: ReturnType<typeof useMasterCommand>
      const wrapper = mount(defineComponent({ setup() {
        state = useMasterCommand(ref(scope.version), ref(scope.floor), { post, get })
        return () => h('button', { onClick: () => state.send('coding', body, expected) }, '确认')
      } }))
      return { wrapper, state }
    }
    const first = open()
    await first.wrapper.trigger('click')
    expect(first.state.pending.value?.phase).toBe('UNKNOWN')
    first.wrapper.unmount()
    const restored = open()
    expect(restored.state.pending.value?.body).toEqual(body)
    await expect(restored.state.recover()).rejects.toThrow()
    expect(restored.state.pending.value?.phase).toBe('UNKNOWN')
    await expect(restored.state.recover()).resolves.toEqual(expected)
    expect(restored.state.pending.value).toBeNull()
    expect(post).toHaveBeenCalledTimes(1)
    expect(get).toHaveBeenCalledTimes(2)
    restored.wrapper.unmount()
  })

  it('换身份作废在途请求，明确回滚可以同键重试', async () => {
    const post = vi.fn().mockRejectedValueOnce({ response: { status: 503, data: { code: 'TECHNICAL_RETRY' } } })
      .mockResolvedValueOnce(expected)
    let state!: ReturnType<typeof useMasterCommand>
    const wrapper = mount(defineComponent({ setup() {
      state = useMasterCommand(ref(scope.version), ref(scope.floor), { post, get: vi.fn() })
      return () => h('div')
    } }))
    await expect(state.send('coding', body, expected)).rejects.toBeTruthy()
    expect(state.pending.value?.phase).toBe('ROLLED_BACK')
    await state.recover()
    expect(post.mock.calls[0]).toEqual(post.mock.calls[1])
    let resolve!: (data: unknown) => void
    post.mockImplementationOnce(() => new Promise(done => { resolve = done }))
    const late = state.send('coding', body, expected)
    session.stamp = '模拟身份 B'
    window.dispatchEvent(new Event('identity-change'))
    resolve(expected)
    await expect(late).rejects.toThrow()
    expect(state.pending.value).toBeNull()
    wrapper.unmount()
  })
})
