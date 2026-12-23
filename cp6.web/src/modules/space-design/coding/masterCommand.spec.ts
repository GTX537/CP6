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
    const retirement = { ...master, publishedLocationCount: 1, changes: [{ ...change, logicalId: uuid(3),
      kind: 'SpaceLocationRevision', published: true, before: JSON.stringify({ LogicalId: uuid(3), LifecycleState: 0 }),
      after: JSON.stringify({ LogicalId: uuid(3), LifecycleState: 2 }), conflict: null }] }
    expect(checkMaster(scope, input, { ...retirement, publishedLocationCount: 0 })).toBe(false)
    if (!checkMaster(scope, input, retirement)) throw new Error('退役预览被拒绝')
    const approved = wrapper.vm.review(retirement)
    await wrapper.vm.$nextTick()
    expect(wrapper.text()).toContain('申请移除')
    expect(wrapper.text()).toContain('已发布 · 仓库绑定')
    await wrapper.get('input').setValue('隐藏此行')
    expect(wrapper.text()).toContain('已发布库位 1（隐藏 1）')
    await wrapper.findAll('button').at(-1)!.trigger('click')
    await expect(approved).resolves.toBe(true)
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

describe('没有登记时的恢复和重新预览', () => {
  const problem = (status: number, code: string, action?: string) =>
    ({ response: { status, data: { status, code, recovery: { action } } } })
  const missing = { response: { status: 404, data: { code: 404, message: 'RESOURCE_NOT_FOUND' } } }
  const registration = { modelVersionId: scope.version, floorLogicalId: scope.floor, commandBatchId: body.commandBatchId,
    registration: 'NOT_REGISTERED' }
  function open(post = vi.fn(), get = vi.fn().mockRejectedValue(missing), resolve = vi.fn().mockResolvedValue(registration)) {
    let state!: ReturnType<typeof useMasterCommand>
    const api = { post, get, resolve }
    const wrapper = mount(defineComponent({ setup() {
      state = useMasterCommand(ref(scope.version), ref(scope.floor), api)
      return () => h('div')
    } }))
    return { wrapper, state, post, get, resolve }
  }

  it.each([
    ['断网', new Error('模拟断网')], ['服务端异常', problem(500, 'INTERNAL_ERROR')],
    ['网关没有禁止缓存标记', new Error('命令响应缺少禁止缓存标记')],
  ])('%s 时刷新先查回，同体重试仅在核实未登记后可用', async (_, failure) => {
    const post = vi.fn().mockRejectedValueOnce(failure).mockResolvedValueOnce(expected)
    const first = open(post)
    await expect(first.state.send('coding', body, expected)).rejects.toBeTruthy()
    expect(() => first.state.discard()).toThrow()
    first.wrapper.unmount()
    const next = open(post)
    await expect(next.state.recover()).rejects.toBeTruthy()
    expect(next.get).toHaveBeenCalledOnce()
    expect(next.resolve).toHaveBeenCalledWith(scope, body.commandBatchId)
    expect(next.state.pending.value?.phase).toBe('UNREGISTERED')
    expect(next.state.pending.value?.body).toEqual(body)
    expect(post).toHaveBeenCalledOnce()
    expect(() => next.state.discard()).toThrow()
    await expect(next.state.retryUnregistered()).resolves.toEqual(expected)
    expect(post.mock.calls[1]).toEqual(post.mock.calls[0])
    expect(next.state.pending.value).toBeNull()
    next.wrapper.unmount()
  })

  it.each([
    problem(403, 'SPACE_PERMISSION_DENIED', 'request-access'),
    problem(503, 'SPACE_AUTHORITY_UNAVAILABLE'),
    problem(409, 'SPACE_COMMAND_CONFLICT', 'reload-floor-scene'),
    problem(409, 'SPACE_CODING_PROPOSAL_STALE', 'preview-location-codes-again'),
  ])('明确写前拒绝后保留输入，允许原样重发或换稿 %j', async error => {
    const vm = open(vi.fn().mockRejectedValueOnce(error).mockResolvedValueOnce(expected))
    await expect(vm.state.send('coding', body, expected)).rejects.toBeTruthy()
    expect(vm.state.pending.value?.phase).toBe('ROLLED_BACK')
    await vm.state.recover()
    expect(vm.post.mock.calls[1]).toEqual(vm.post.mock.calls[0])
    expect(vm.get).not.toHaveBeenCalled()
    vm.wrapper.unmount()
  })

  it.each([null, {}, { ...registration, registration: 'REGISTERED' }, { ...registration, floorLogicalId: uuid(77) },
    { ...registration, modelVersionId: '' }, { ...registration, commandBatchId: null }])(
    '404 后登记核对未通过仍保留原编号 %j', async reply => {
      const vm = open(vi.fn().mockRejectedValue(new Error('断线')), undefined, vi.fn().mockResolvedValue(reply))
      await expect(vm.state.send('coding', body, expected)).rejects.toBeTruthy()
      await expect(vm.state.recover()).rejects.toBeTruthy()
      expect(vm.state.pending.value?.phase).toBe('UNKNOWN')
      expect(() => vm.state.discard()).toThrow()
      expect(vm.post).toHaveBeenCalledOnce()
      vm.wrapper.unmount()
    })

  it('明确结束后保存原输入供比对，旧请求不能清新键，同身份刷新先查回', async () => {
    let finish!: (data: unknown) => void
    const post = vi.fn().mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
      .mockRejectedValueOnce(new Error('模拟中断'))
    const vm = open(post)
    const late = vm.state.send('coding', body, expected)
    await expect(vm.state.recover()).rejects.toBeTruthy()
    expect(vm.state.pending.value?.phase).toBe('UNREGISTERED')
    vm.wrapper.unmount()
    const next = open(post)
    expect(next.state.pending.value?.phase).toBe('UNKNOWN')
    await expect(next.state.recover()).rejects.toBeTruthy()
    expect(next.state.endUnregistered(() => false)).toBe(false)
    expect(next.state.pending.value?.body).toEqual(body)
    expect(next.state.endUnregistered(() => true)).toBe(true)
    expect(next.state.comparison.value).toEqual(body)
    const other = { ...body, commandBatchId: uuid(16) }
    await expect(next.state.send('coding', other, { ...expected, commandBatchId: uuid(16) })).rejects.toBeTruthy()
    finish(expected)
    await expect(late).rejects.toThrow()
    expect(next.state.pending.value?.body).toEqual(other)
    next.wrapper.unmount()
    const restored = open()
    expect(restored.state.pending.value?.body).toEqual(other)
    expect(restored.state.comparison.value).toEqual(body)
    session.stamp = '模拟身份 B'
    window.dispatchEvent(new Event('identity-change'))
    expect(restored.state.comparison.value).toBeNull()
    expect(restored.state.pending.value).toBeNull()
    restored.wrapper.unmount()
  })
})
