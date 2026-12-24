// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, ref } from 'vue'
import { flushPromises, mount } from '@vue/test-utils'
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
const target = () => ({ tenantId: uuid(50), actorId: session.stamp.startsWith('模拟身份 A') ? uuid(51) : uuid(52),
  modelVersionId: scope.version, floorLogicalId: scope.floor, floorRevision: 0, contentRevision: 8 })
const context = vi.fn(async () => target())
beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  session.stamp = '模拟身份 A'
  context.mockReset().mockImplementation(async () => target())
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: vi.fn(async (_key, _options, run) => run({})),
  } })
})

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
    const master = { ...proposal, commandBatchId: uuid(6), publishedLocationCount: 0,
      changes: [{ ...change, published: false }], expected: result }
    expect(checkMaster(scope, input, { ...proposal, commandBatchId: uuid(6), changes: [change], expected: result })).toBe(false)
    expect(checkMaster(scope, input, { ...master, changes: [change] })).toBe(false)
    expect(checkMaster(scope, input, { ...master, publishedLocationCount: undefined })).toBe(false)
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
        state = useMasterCommand(ref(scope.version), ref(scope.floor), { context, post, get: vi.fn(), resolve: vi.fn() })
        return () => h('div')
      } }))
      await expect(state.send('coding', body, expected)).rejects.toBeTruthy()
      expect(state.pending.value?.phase).toBe(phase)
      await state.discard()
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
        state = useMasterCommand(ref(scope.version), ref(scope.floor), { context, post, get, resolve: vi.fn() })
        return () => h('button', { onClick: () => state.send('coding', body, expected) }, '确认')
      } }))
      return { wrapper, state }
    }
    const first = open()
    await flushPromises()
    await first.wrapper.trigger('click')
    await flushPromises()
    expect(first.state.pending.value?.phase).toBe('UNKNOWN')
    first.wrapper.unmount()
    const restored = open()
    await flushPromises()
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
      state = useMasterCommand(ref(scope.version), ref(scope.floor), { context, post, get: vi.fn(), resolve: vi.fn() })
      return () => h('div')
    } }))
    await expect(state.send('coding', body, expected)).rejects.toBeTruthy()
    expect(state.pending.value?.phase).toBe('ROLLED_BACK')
    await state.recover()
    expect(post.mock.calls[0]).toEqual(post.mock.calls[1])
    let resolve!: (data: unknown) => void
    post.mockImplementationOnce(() => new Promise(done => { resolve = done }))
    const late = state.send('coding', body, expected)
    await flushPromises()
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
    registration: 'NOT_REGISTERED', assessment: 'ALLOWED_NOW' }
  function open(post = vi.fn(), get = vi.fn().mockRejectedValue(missing), resolve = vi.fn().mockResolvedValue(registration)) {
    let state!: ReturnType<typeof useMasterCommand>
    const api = { context, post, get, resolve }
    const wrapper = mount(defineComponent({ setup() {
      state = useMasterCommand(ref(scope.version), ref(scope.floor), api)
      return () => h('div')
    } }))
    return { wrapper, state, post, get, resolve }
  }

  it('原窗口提交已经落地但回包在途，另一窗口持有同一原号应能只读查回匹配结果', async () => {
    const held = new Set<string>()
    const request = vi.fn(async (name: string, options: LockOptions, run: (value: unknown) => Promise<unknown>) => {
      if (held.has(name)) {
        expect(options.ifAvailable).toBe(true)
        return run(null)
      }
      held.add(name)
      try { return await run({ name }) } finally { held.delete(name) }
    })
    Object.defineProperty(navigator, 'locks', { configurable: true, value: { request } })
    let deliver!: () => void
    let committed = false
    const first = open(vi.fn(async () => {
      committed = true
      return new Promise(resolve => { deliver = () => resolve(expected) })
    }))
    const sending = first.state.send('coding', body, expected)
    await flushPromises()
    expect(committed).toBe(true)
    expect(held.size).toBe(1)
    context.mockResolvedValueOnce({ ...target(), floorRevision: 1, contentRevision: 9 })
    const second = open(vi.fn(), vi.fn().mockResolvedValue(expected))
    try {
      await flushPromises()
      expect(second.state.pending.value?.body).toEqual(body)
      expect(matchesResult(second.state.pending.value!, expected)).toBe(true)
      const saved = localStorage.getItem(localStorage.key(0)!)
      const answer = await second.state.recover().catch(err => err.message)
      expect({ reads: second.get.mock.calls.length, matches: answer === expected,
        writes: second.post.mock.calls.length, notice: second.state.notice.value, held: held.size })
        .toEqual({ reads: 1, matches: true, writes: 0, notice: '', held: 1 })
      expect(localStorage.getItem(localStorage.key(0)!)).toBe(saved)
      expect(second.state.pending.value?.body).toEqual(body)
      expect(second.state.verifiedPending.value).toBe(true)
    } finally {
      deliver()
      await sending.catch(() => undefined)
      first.wrapper.unmount()
      second.wrapper.unmount()
    }
  })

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
    await flushPromises()
    await expect(next.state.recover()).rejects.toBeTruthy()
    expect(next.get).toHaveBeenCalledOnce()
    expect(next.resolve).toHaveBeenCalledWith(scope, body.commandBatchId, body)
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
    await flushPromises()
    await expect(vm.state.recover()).rejects.toBeTruthy()
    expect(vm.state.pending.value?.phase).toBe('UNREGISTERED')
    vm.wrapper.unmount()
    const next = open(post)
    await flushPromises()
    expect(next.state.pending.value?.phase).toBe('UNKNOWN')
    await expect(next.state.recover()).rejects.toBeTruthy()
    expect(await next.state.endUnregistered(() => false)).toBe(false)
    expect(next.state.pending.value?.body).toEqual(body)
    expect(await next.state.endUnregistered(() => true)).toBe(true)
    expect(next.state.comparison.value).toEqual(body)
    const other = { ...body, commandBatchId: uuid(16) }
    await expect(next.state.send('coding', other, { ...expected, commandBatchId: uuid(16) })).rejects.toBeTruthy()
    finish(expected)
    await expect(late).rejects.toThrow()
    expect(next.state.pending.value?.body).toEqual(other)
    next.wrapper.unmount()
    const restored = open()
    await flushPromises()
    expect(restored.state.pending.value?.body).toEqual(other)
    expect(restored.state.comparison.value).toEqual(body)
    session.stamp = '模拟身份 B'
    window.dispatchEvent(new Event('identity-change'))
    expect(restored.state.comparison.value).toBeNull()
    expect(restored.state.pending.value).toBeNull()
    restored.wrapper.unmount()
  })

  async function lost() {
    const vm = open(vi.fn().mockRejectedValueOnce(new Error('断网')))
    await expect(vm.state.send('coding', body, expected)).rejects.toThrow('断网')
    return vm
  }

  it.each(['新编号', '同号新序号', '同号异体', '换人', '请求过期'])('只读查回迟到时遇到%s，不能清除存档', async change => {
    const vm = await lost()
    const name = localStorage.key(0)!
    const stored = JSON.parse(localStorage.getItem(name)!)
    let finish!: (result: unknown) => void
    vm.get.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    const reading = vm.state.recover()
    await flushPromises()
    expect(vm.get).toHaveBeenCalledOnce()
    if (change === '新编号') stored.body.commandBatchId = uuid(87)
    if (change === '同号新序号') stored.sequence = uuid(88)
    if (change === '同号异体') stored.body.proposalHash = 'f'.repeat(64)
    if (change === '换人') session.stamp = '模拟身份 B'
    if (change === '请求过期') vm.state.ticket()
    const latest = JSON.stringify(stored)
    localStorage.setItem(name, latest)
    finish(expected)
    await expect(reading).rejects.toThrow()
    expect(localStorage.getItem(name)).toBe(latest)
    expect(vm.post).toHaveBeenCalledOnce()
    vm.wrapper.unmount()
  })

  it('查回成功只在清档时取锁，锁内发现新编号就保留', async () => {
    const vm = await lost()
    const name = localStorage.key(0)!
    const stored = JSON.parse(localStorage.getItem(name)!)
    const latest = JSON.stringify({ ...stored, sequence: uuid(88), body: { ...body, commandBatchId: uuid(87) } })
    vm.get.mockResolvedValueOnce(expected)
    const request = vi.fn(async (_key, _options, run) => {
      expect(vm.get).toHaveBeenCalledOnce()
      localStorage.setItem(name, latest)
      return run({})
    })
    Object.defineProperty(navigator, 'locks', { configurable: true, value: { request } })
    await expect(vm.state.recover()).rejects.toThrow()
    expect(request).toHaveBeenCalledOnce()
    expect(localStorage.getItem(name)).toBe(latest)
    await flushPromises()
    expect(vm.state.pending.value?.body).toEqual({ ...body, commandBatchId: uuid(87) })
    vm.wrapper.unmount()
  })

  it('锁占用时 404 后可只读核对并查回，重发和本人结束仍互斥', async () => {
    const vm = await lost()
    const name = localStorage.key(0)!
    const saved = localStorage.getItem(name)
    const request = vi.fn(async (_key, _options, run) => run(null))
    Object.defineProperty(navigator, 'locks', { configurable: true, value: { request } })
    await expect(vm.state.recover()).rejects.toBeTruthy()
    expect(vm.state.pending.value?.phase).toBe('UNREGISTERED')
    expect(request).not.toHaveBeenCalled()
    await expect(vm.state.retryUnregistered()).rejects.toThrow('页面锁')
    expect(await vm.state.endUnregistered(() => true)).toBe(false)
    expect(vm.resolve).toHaveBeenCalledOnce()
    vm.resolve.mockResolvedValueOnce({ ...registration, registration: 'REGISTERED', assessment: 'MATCH' })
    vm.get.mockRejectedValueOnce(missing).mockResolvedValueOnce(expected)
    await expect(vm.state.recover()).resolves.toEqual(expected)
    expect(localStorage.getItem(name)).toBe(saved)
    expect(vm.state.verifiedPending.value).toBe(true)
    expect(vm.state.notice.value).toBe('')
    expect(vm.post).toHaveBeenCalledOnce()
    Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: vi.fn(async (_k, _o, run) => run({})) } })
    vm.get.mockResolvedValueOnce(expected)
    await expect(vm.state.recover()).resolves.toEqual(expected)
    expect(localStorage.getItem(name)).toBeNull()
    expect(vm.state.verifiedPending.value).toBe(false)
    vm.wrapper.unmount()
  })

  it('来源准入无法判断时不开放重发和结束', async () => {
    const vm = await lost()
    vm.resolve.mockResolvedValueOnce({ ...registration, assessment: 'UNKNOWN' })
    await expect(vm.state.recover()).rejects.toThrow('无法判断')
    expect(vm.state.pending.value?.phase).toBe('UNKNOWN')
    expect(() => vm.state.retryUnregistered()).toThrow()
    expect(await vm.state.endUnregistered(() => true)).toBe(false)
    vm.wrapper.unmount()
  })

  it.each(['序号', '正文'])('查回之前核实存档%s，不发送遭改动的原请求', async field => {
    const vm = await lost()
    const saved = localStorage.getItem(localStorage.key(0)!)
    if (field === '序号') vm.state.pending.value!.sequence = uuid(95)
    else vm.state.pending.value!.body.proposalHash = 'c'.repeat(64)
    await expect(vm.state.recover()).rejects.toThrow('已变化')
    expect(vm.get).not.toHaveBeenCalled()
    expect(localStorage.getItem(localStorage.key(0)!)).toBe(saved)
    vm.wrapper.unmount()
  })

  it('交班后本人换登录轮次回来仍能处理原编号，另一人看不到', async () => {
    const vm = await lost()
    session.stamp = '模拟身份 B'
    window.dispatchEvent(new Event('identity-change'))
    expect(vm.state.pending.value).toBeNull()
    await flushPromises()
    expect(vm.state.pending.value).toBeNull()
    session.stamp = '模拟身份 A 第二次'
    window.dispatchEvent(new Event('identity-change'))
    await flushPromises()
    expect(vm.state.pending.value?.body).toEqual(body)
    expect(vm.post).toHaveBeenCalledOnce()
    vm.wrapper.unmount()
  })

  it('关窗重开只查回，租户不同不能续办，当前身份的旧存档可迁入', async () => {
    const vm = await lost()
    vm.wrapper.unmount()
    sessionStorage.clear()
    context.mockResolvedValueOnce({ ...target(), tenantId: uuid(53) })
    const other = open()
    await flushPromises()
    expect(other.state.pending.value).toBeNull()
    other.wrapper.unmount()
    const next = open()
    await flushPromises()
    expect(next.state.pending.value?.body).toEqual(body)
    next.get.mockResolvedValueOnce(expected)
    await next.state.recover()
    expect(next.post).not.toHaveBeenCalled()
    next.wrapper.unmount()
    sessionStorage.setItem('cp6.space.master.v1.' + scope.version + '.' + scope.floor, JSON.stringify(pending))
    const migrated = open()
    await flushPromises()
    expect(migrated.state.pending.value?.body).toEqual(body)
    migrated.wrapper.unmount()
    sessionStorage.clear()
    const reopened = open()
    await flushPromises()
    expect(reopened.state.pending.value?.body).toEqual(body)
    reopened.wrapper.unmount()
  })

  it('此前未知后收到异体冲突，须查实同号异体才允许放弃', async () => {
    const vm = await lost()
    await expect(vm.state.recover()).rejects.toBeTruthy()
    vm.post.mockRejectedValueOnce(problem(409, 'SPACE_COMMAND_CONFLICT', 'create-new-command-batch'))
    await expect(vm.state.retryUnregistered()).rejects.toBeTruthy()
    expect(vm.state.pending.value?.phase).toBe('UNKNOWN')
    vm.get.mockResolvedValueOnce({ ...expected, proposalHash: 'c'.repeat(64) })
    vm.resolve.mockResolvedValueOnce({ ...registration, registration: 'REGISTERED', assessment: 'DIFFERENT' })
    await expect(vm.state.recover()).rejects.toBeTruthy()
    expect(vm.state.pending.value?.phase).toBe('CONFLICT')
    await vm.state.discard()
    expect(vm.state.pending.value).toBeNull()
    vm.wrapper.unmount()
  })

  it('核对后原请求才登记，点结束时重新核对并转查回', async () => {
    const vm = await lost()
    await expect(vm.state.recover()).rejects.toBeTruthy()
    expect(vm.state.pending.value?.phase).toBe('UNREGISTERED')
    vm.resolve.mockResolvedValue({ ...registration, registration: 'REGISTERED', assessment: 'MATCH' })
    expect(await vm.state.endUnregistered(() => true)).toBe(false)
    expect(vm.resolve).toHaveBeenCalledTimes(2)
    expect(vm.get).toHaveBeenCalledTimes(2)
    expect(vm.state.pending.value?.phase).toBe('UNKNOWN')
    expect(vm.state.comparison.value).toBeNull()
    vm.wrapper.unmount()
  })

  it.each(['断线', '404', '换人', '换号', '过期', '对象不符'])('确认结束时%s不能清除原编号', async fault => {
    const vm = await lost()
    await expect(vm.state.recover()).rejects.toBeTruthy()
    vm.resolve.mockImplementationOnce(async () => {
      if (fault === '断线') throw new Error('断线')
      if (fault === '404') throw missing
      if (fault === '换人') {
        session.stamp = '模拟身份 B'
        window.dispatchEvent(new Event('identity-change'))
      }
      if (fault === '过期') vm.state.ticket()
      if (fault === '换号') return { ...registration, commandBatchId: uuid(42) }
      if (fault === '对象不符') return { ...registration, floorLogicalId: uuid(43) }
      return registration
    })
    expect(await vm.state.endUnregistered(() => true)).toBe(false)
    vm.wrapper.unmount()
    session.stamp = '模拟身份 A'
    const restored = open()
    await flushPromises()
    expect(restored.state.pending.value?.body).toEqual(body)
    expect(restored.state.comparison.value).toBeNull()
    restored.wrapper.unmount()
  })

  const failures = [
    ['写前拒绝', problem(400, 'SPACE_REQUEST_INVALID'), 'ROLLED_BACK'],
    ['异体冲突', problem(409, 'SPACE_COMMAND_CONFLICT', 'create-new-command-batch'), 'CONFLICT'],
    ['确定回滚', problem(503, 'TECHNICAL_RETRY'), 'ROLLED_BACK'],
    ['权限暂不可用', problem(503, 'SPACE_AUTHORITY_UNAVAILABLE'), 'ROLLED_BACK'],
    ['短暂冲突', problem(409, 'SPACE_COMMAND_CONFLICT', 'retry-command-batch'), 'ROLLED_BACK'],
    ['服务失败', problem(500, 'INTERNAL_ERROR'), 'UNKNOWN'],
    ['断线', new Error('断线'), 'UNKNOWN'],
    ['撤读权', missing, 'UNKNOWN'],
    ['撤编辑权', problem(403, 'SPACE_PERMISSION_DENIED', 'request-access'), 'ROLLED_BACK'],
    ['来源变化', problem(409, 'SPACE_SOURCE_PREDECESSOR_CONFLICT'), 'ROLLED_BACK'],
    ['正式引用变化', problem(409, 'SPACE_LOCATION_REFERENCED'), 'ROLLED_BACK'],
    ['来源上限', problem(409, 'SPACE_SOURCE_REVISION_EXHAUSTED'), 'ROLLED_BACK'],
    ['前驱变化', problem(409, 'SPACE_FLOOR_REVISION_CONFLICT'), 'ROLLED_BACK'],
    ['摘要过期', problem(409, 'SPACE_CODING_PROPOSAL_STALE'), 'ROLLED_BACK'],
    ['租约过期', problem(409, 'SPACE_EDIT_LEASE_LOST'), 'ROLLED_BACK'],
  ] as const
  for (const retry of [false, true]) {
    it.each(failures)((retry ? '未知后重发' : '首次发送') + '遇到%s，按原结果去留', async (_, error, firstPhase) => {
      const vm = retry ? await lost() : open()
      vm.post.mockRejectedValueOnce(error)
      if (retry) await expect(vm.state.recover()).rejects.toBeTruthy()
      await expect(retry ? vm.state.retryUnregistered() : vm.state.send('coding', body, expected)).rejects.toBeTruthy()
      const phase = retry ? 'UNKNOWN' : firstPhase
      expect(vm.state.pending.value?.phase).toBe(phase)
      if (phase === 'UNKNOWN') expect(() => vm.state.discard()).toThrow()
      vm.wrapper.unmount()
      sessionStorage.clear()
      const next = open()
      await flushPromises()
      expect(next.state.pending.value?.phase).toBe(phase)
      if (phase !== 'UNKNOWN') {
        await next.state.discard()
        expect(next.state.pending.value).toBeNull()
      } else {
        next.get.mockResolvedValueOnce(expected)
        await expect(next.state.recover()).resolves.toEqual(expected)
        expect(next.post).not.toHaveBeenCalled()
      }
      next.wrapper.unmount()
    })
    it((retry ? '未知后重发' : '首次发送') + '已登记同体经完整核对后清除', async () => {
      const vm = retry ? await lost() : open()
      if (retry) await expect(vm.state.recover()).rejects.toBeTruthy()
      vm.post.mockResolvedValueOnce({ ...expected, idempotentReplay: true })
      await (retry ? vm.state.retryUnregistered() : vm.state.send('coding', body, expected))
      expect(vm.state.pending.value).toBeNull()
      vm.wrapper.unmount()
    })
  }

  it('其他标签已办结且清空存档，取锁后重读目标拒绝旧预览', async () => {
    const vm = open()
    await flushPromises()
    context.mockResolvedValueOnce({ ...target(), contentRevision: 9 })
    await expect(vm.state.send('coding', body, expected)).rejects.toThrow('已变化')
    expect(vm.post).not.toHaveBeenCalled()
    vm.wrapper.unmount()
  })

  it('其他标签登记与清除均同步，旧页不能覆盖新存档', async () => {
    const old = open()
    await flushPromises()
    const vm = await lost()
    await expect(old.state.send('coding', { ...body, commandBatchId: uuid(99) }, expected)).rejects.toThrow()
    expect(old.post).not.toHaveBeenCalled()
    window.dispatchEvent(new StorageEvent('storage', { key: localStorage.key(0) }))
    await flushPromises()
    expect(old.state.pending.value?.body).toEqual(body)
    vm.get.mockResolvedValueOnce(expected)
    await vm.state.recover()
    window.dispatchEvent(new StorageEvent('storage', { key: null }))
    await flushPromises()
    expect(old.state.pending.value).toBeNull()
    old.wrapper.unmount()
    vm.wrapper.unmount()
  })

  it.each(['锁', '存储', '查询'])('%s不可用时独立提示且不发送', async fault => {
    const vm = open()
    await flushPromises()
    if (fault === '锁') Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    if (fault === '存储') vi.spyOn(Storage.prototype, 'setItem').mockImplementationOnce(() => { throw new Error() })
    if (fault === '查询') context.mockRejectedValueOnce(new Error())
    try {
      await expect(vm.state.send('coding', body, expected)).rejects.toThrow(fault)
      expect(vm.post).not.toHaveBeenCalled()
    } finally { vi.restoreAllMocks(); vm.wrapper.unmount() }
  })
  it.each(['SPACE_PERMISSION_DENIED', 'SPACE_VERSION_CONFLICT', 'SPACE_SOURCE_PREDECESSOR_CONFLICT',
    'SPACE_LOCATION_REFERENCED', 'SPACE_CODING_PROPOSAL_STALE'])('当前拒绝 %s 不推断历史，结束仍要重新核对', async code => {
    const vm = await lost()
    vm.resolve.mockResolvedValue({ ...registration, assessment: 'WOULD_REJECT', reason: code })
    await expect(vm.state.recover()).rejects.toBeTruthy()
    expect(vm.state.reason.value).toBe(code)
    expect(vm.state.pending.value?.phase).toBe('UNREGISTERED')
    expect(await vm.state.endUnregistered(() => true)).toBe(true)
    expect(vm.resolve).toHaveBeenCalledTimes(2)
    expect(vm.state.pending.value).toBeNull()
    expect(vm.state.comparison.value).toEqual(body)
    vm.wrapper.unmount()
  })

  it.each(['modelVersionId', 'floorLogicalId', 'commandBatchId', 'registration', 'assessment', 'reason'])(
    '登记核对缺少 %s 不开放结束', async field => {
      const vm = await lost()
      vm.resolve.mockResolvedValueOnce({ ...registration, assessment: 'WOULD_REJECT', reason: 'SPACE_PERMISSION_DENIED',
        [field]: undefined })
      await expect(vm.state.recover()).rejects.toBeTruthy()
      expect(vm.state.pending.value?.phase).toBe('UNKNOWN')
      expect(vm.state.notice.value).toContain('查询失败')
      vm.wrapper.unmount()
    })

  it('确认后登记在途超过时限，只能重新查回', async () => {
    const vm = await lost()
    await expect(vm.state.recover()).rejects.toBeTruthy()
    const time = Date.now()
    const now = vi.spyOn(Date, 'now').mockReturnValue(time)
    try {
      vm.resolve.mockImplementationOnce(async () => { now.mockReturnValue(time + 31000); return registration })
      expect(await vm.state.endUnregistered(() => true)).toBe(false)
      expect(vm.state.pending.value?.phase).toBe('UNKNOWN')
      expect(vm.state.notice.value).toContain('查询失败')
    } finally { now.mockRestore(); vm.wrapper.unmount() }
  })

  it('点结束前已登记且查回同体，只显示已核对结果，不重办', async () => {
    const vm = await lost()
    await expect(vm.state.recover()).rejects.toBeTruthy()
    vm.resolve.mockResolvedValueOnce({ ...registration, registration: 'REGISTERED', assessment: 'MATCH' })
    vm.get.mockResolvedValueOnce(expected)
    expect(await vm.state.endUnregistered(() => true)).toBe(false)
    expect(vm.state.pending.value).toBeNull()
    expect(vm.state.comparison.value).toBeNull()
    expect(vm.post).toHaveBeenCalledOnce()
    vm.wrapper.unmount()
  })

  it('同身份的另一个楼层可独立处理，核对时切楼层不能清原号', async () => {
    const vm = await lost()
    vm.wrapper.unmount()
    const floor = ref(scope.floor)
    context.mockImplementation(async () => ({ ...target(), floorLogicalId: floor.value }))
    const resolve = vi.fn().mockResolvedValueOnce(registration).mockImplementationOnce(async () => {
      floor.value = uuid(33)
      return registration
    })
    const post = vi.fn().mockResolvedValue(expected)
    let state!: ReturnType<typeof useMasterCommand>
    const wrapper = mount(defineComponent({ setup() {
      state = useMasterCommand(ref(scope.version), floor, { context, post, get: vi.fn().mockRejectedValue(missing), resolve })
      return () => h('div')
    } }))
    await flushPromises()
    await expect(state.recover()).rejects.toBeTruthy()
    expect(await state.endUnregistered(() => true)).toBe(false)
    await flushPromises()
    expect(state.pending.value).toBeNull()
    await state.send('coding', body, expected)
    floor.value = scope.floor
    await flushPromises()
    expect(state.pending.value?.body).toEqual(body)
    expect(state.pending.value?.phase).toBe('UNKNOWN')
    wrapper.unmount()
  })

  it('旧页无存档，排队后发现另一页已办结，不能以旧前驱新发', async () => {
    const vm = open()
    await flushPromises()
    const queued = vi.fn(async (_key, _options, run) => {
      context.mockResolvedValueOnce({ ...target(), floorRevision: 1 })
      return run({})
    })
    Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: queued } })
    await expect(vm.state.send('coding', body, expected)).rejects.toThrow('已变化')
    expect(queued).toHaveBeenCalledOnce()
    expect(vm.post).not.toHaveBeenCalled()
    vm.wrapper.unmount()
  })

  for (const retry of [false, true]) {
    it.each(['404', '迟到登记', '断线', '换人', '过期'])((retry ? '重发后' : '首次发送后') + '结束遇%s保留原号', async fault => {
      const vm = await lost()
      await expect(vm.state.recover()).rejects.toBeTruthy()
      if (retry) {
        vm.post.mockRejectedValueOnce(problem(403, 'SPACE_PERMISSION_DENIED'))
        await expect(vm.state.retryUnregistered()).rejects.toBeTruthy()
        await expect(vm.state.recover()).rejects.toBeTruthy()
      }
      vm.resolve.mockImplementationOnce(async () => {
        if (fault === '404') throw missing
        if (fault === '迟到登记') return { ...registration, registration: 'REGISTERED', assessment: 'MATCH' }
        if (fault === '断线') throw new Error('断线')
        if (fault === '换人') {
          session.stamp = '模拟身份 B'
          window.dispatchEvent(new Event('identity-change'))
        }
        if (fault === '过期') vm.state.ticket()
        return registration
      })
      expect(await vm.state.endUnregistered(() => true)).toBe(false)
      vm.wrapper.unmount()
      session.stamp = '模拟身份 A 新轮次'
      const restored = open()
      await flushPromises()
      expect(restored.state.pending.value?.body).toEqual(body)
      expect(restored.state.pending.value?.phase).toBe('UNKNOWN')
      expect(restored.post).not.toHaveBeenCalled()
      restored.wrapper.unmount()
    })
  }
})
