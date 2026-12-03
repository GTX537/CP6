import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { reactive } from 'vue'
import LocationDraftView from './LocationDraftView.vue'
import { locationDraftKey, pendingLocationDraft, locationId } from '@/auth/locationDraftRecovery'
import { AUTH_EPOCH, AUTH_EVENT, newEpoch } from '@/auth/identity'
import type { LocationDraftCommand, LocationDraftContext } from '@/api/wms/locationDraft'
const mock = vi.hoisted(() => ({ scope: vi.fn(), context: vi.fn(), list: vi.fn(), create: vi.fn(), operation: vi.fn(), authenticated: true, permissions: null as any, route: null as any }))
vi.mock('@/api/wms/locationDraft', () => ({ locationDraftApi: mock }))
vi.mock('@/api/wms/transferEnvironment', () => ({ transferEnvironmentApi: {} }))
vi.mock('vue-router', () => ({ useRoute: () => mock.route }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => mock.permissions }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => mock.authenticated }))
const id = (n: number) => `10000000-0000-4000-8000-${String(n).padStart(12, '0')}`
const scope = { tenantId: id(1), actorId: id(2), warehouseId: id(3) }
const context: LocationDraftContext = { scope, creation: { ...scope, authorityVersion: 'a1', allowsUnbound: true, departments: [] }, siteRef: { owner: 'Main.Space.PhysicalSiteIdentity.v1', id: id(4), version: '1', digest: 'a'.repeat(64) }, policy: { reference: { owner: 'Main.Wms.LocationHierarchy.v1', id: id(5), version: '2', digest: 'b'.repeat(64) }, original: { ...scope, enabled: true, rootLevels: [1], edges: [{ parentLevel: 1, childLevel: 4 }], reason: 'Explicit' }, originalJson: '{}' }, hierarchyRevision: '7', fenceCapability: 'Main.Wms.LocationInitialization.DraftWarehouse.v1', barcodeSource: 'UNAVAILABLE' }
const ok = <T>(data: T) => ({ code: 0, data })
let view: VueWrapper | undefined
const click = async (text: string) => { await view!.findAll('button').find(b => b.text() === text)!.trigger('click'); await flushPromises() }
async function render() { view = mount(LocationDraftView, { global: { stubs: { RouterLink: { template: '<a><slot /></a>' } } } }); await flushPromises() }
async function save() {
  for (const [label, value] of [['库位编码', 'ZONE'], ['库位名称', 'Private name'], ['层级', '1'], ['父节点', 'root']]) await view!.get(`[aria-label="${label}"]`).setValue(value)
  await view!.get('form').trigger('submit'); await flushPromises()
}
// 两个组件同时挂载，localStorage 始终共享；复制页签时仅复制一次 sessionStorage。
async function duplicateTab() {
  const a = view!, native = sessionStorage
  const bStorage: Storage = Object.create({
    getItem(this: Storage, key: string) { return Object.hasOwn(this, key) ? this[key] : null },
    setItem(this: Storage, key: string, value: string) { this[key] = String(value) },
    removeItem(this: Storage, key: string) { delete this[key] },
  })
  for (const key of Object.keys(native)) bStorage.setItem(key, native.getItem(key)!)
  vi.stubGlobal('sessionStorage', bStorage)
  await render()
  const b = view!
  return {
    a() { vi.stubGlobal('sessionStorage', native); view = a },
    b() { vi.stubGlobal('sessionStorage', bStorage); view = b },
    close() { b.unmount(); vi.unstubAllGlobals(); view = a },
  }
}
const result = (operationId: string) => ({ operationId, warehouseId: scope.warehouseId, locationId: id(6), siteId: id(4), businessRevision: '1', hierarchyRevision: '8', etag: '"AAAAAAAAAAE="', effect: 'CREATED_QUARANTINED_DRAFT' })
beforeEach(() => {
  vi.resetAllMocks(); localStorage.clear(); sessionStorage.clear(); mock.authenticated = true; localStorage.setItem(AUTH_EPOCH, 'session'); mock.route = reactive({ params: { id: scope.warehouseId } })
  mock.permissions = reactive({ loaded: true, add: true, abandon: true, has(key: string) { return key.endsWith(':add') ? this.add : this.abandon } })
  mock.scope.mockResolvedValue(ok(scope)); mock.context.mockResolvedValue(ok(structuredClone(context))); mock.list.mockResolvedValue(ok([]))
  mock.create.mockImplementation((_w: string, c: LocationDraftCommand) => Promise.resolve(ok(result(c.operationId))))
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_k: string, _o: unknown, action: (lock: object) => unknown) => action({}) } })
})
afterEach(() => { view?.unmount(); view = undefined })
describe('quarantined location drafts', () => {
  it('requires explicit level and parent and sends current policy and hierarchy predecessors', async () => {
    await render(); expect(view!.get('[aria-label="层级"]').element).toHaveProperty('value', ''); expect(view!.get('[aria-label="父节点"]').element).toHaveProperty('value', 'unset')
    await save(); expect(mock.create).toHaveBeenCalledWith(scope.warehouseId, { operationId: expect.any(String), authorityVersion: 'a1', departmentId: null, expectedPolicyVersion: '2', expectedHierarchyRevision: '7', locationCode: 'ZONE', locationName: 'Private name', parentLocationId: null, locationLevel: 1, barcode: null })
    expect(pendingLocationDraft(scope)).toBeNull(); expect(view!.text()).toContain('尚未核定'); expect(view!.text()).toContain('尚未启用')
  })
  it('uses only visible draft parent identities allowed by the explicit cross-level edge', async () => {
    mock.list.mockResolvedValue(ok([{ id: id(10), warehouseId: scope.warehouseId, code: 'PARENT', level: 1, canReadName: true, name: null, businessRevision: '1' }, { id: id(11), warehouseId: scope.warehouseId, code: 'INELIGIBLE', level: 2 }]))
    await render(); await view!.get('[aria-label="层级"]').setValue('4'); expect(view!.get('[aria-label="父节点"]').text()).toContain('PARENT'); expect(view!.get('[aria-label="父节点"]').text()).not.toContain('INELIGIBLE'); expect(view!.get('[aria-label="父节点"]').text()).not.toContain('根节点')
    await view!.get('[aria-label="库位编码"]').setValue('CHILD'); await view!.get('[aria-label="父节点"]').setValue(id(10)); await view!.get('form').trigger('submit'); await flushPromises(); expect(mock.create.mock.calls[0]![1].parentLocationId).toBe(id(10))
  })
  it('keeps only a UUID after lost ACK and never resends UNKNOWN', async () => {
    mock.create.mockRejectedValue(new Error('lost')); await render(); await save(); const operationId = pendingLocationDraft(scope)!
    expect(operationId).toMatch(/^[0-9a-f-]{36}$/); expect(JSON.stringify(localStorage)).not.toContain('Private')
    mock.operation.mockResolvedValue(ok({ operationId, warehouseId: scope.warehouseId, state: 'UNKNOWN' })); await click('查询原操作'); expect(pendingLocationDraft(scope)).toBe(operationId); expect(mock.create).toHaveBeenCalledTimes(1)
    mock.operation.mockResolvedValue(ok({ operationId, warehouseId: scope.warehouseId, state: 'CLOSED' })); await click('关闭未提交原操作'); expect(pendingLocationDraft(scope)).toBeNull(); expect(mock.create).toHaveBeenCalledTimes(1)
  })
  it('recovers with query permission after add revocation and refuses receipts for another warehouse', async () => {
    localStorage.setItem(locationDraftKey(scope), id(8)); mock.permissions.add = false; await render(); expect(mock.context).not.toHaveBeenCalled()
    mock.operation.mockResolvedValue(ok({ operationId: id(8), warehouseId: id(99), state: 'CLOSED' })); await click('查询原操作'); expect(pendingLocationDraft(scope)).toBe(id(8))
    mock.operation.mockResolvedValue(ok({ operationId: id(8), warehouseId: scope.warehouseId, state: 'COMMITTED', result: result(id(8)) })); await click('查询原操作'); expect(pendingLocationDraft(scope)).toBeNull(); expect(mock.create).not.toHaveBeenCalled()
  })
  it.each(['actor', 'tenant', 'warehouse', 'authority', 'policy', 'hierarchy'])('rejects changed %s before creating a new intent', async kind => {
    await render(); const next = structuredClone(context)
    if (kind === 'authority') next.creation.authorityVersion = 'new'
    else if (kind === 'actor') next.scope.actorId = id(99)
    else if (kind === 'tenant') next.scope.tenantId = id(99)
    else if (kind === 'warehouse') next.scope.warehouseId = id(99)
    else if (kind === 'policy') next.policy.reference.version = '3'
    else next.hierarchyRevision = '8'
    mock.context.mockResolvedValue(ok(next)); await save(); expect(mock.create).not.toHaveBeenCalled(); expect(pendingLocationDraft(scope)).toBeNull()
  })
  it('requires browser exclusion and preserves malformed recovery evidence', async () => {
    await render(); Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined }); await save(); expect(mock.create).not.toHaveBeenCalled()
    localStorage.setItem(locationDraftKey(scope), '{bad'); await click('重新载入'); expect(localStorage.getItem(locationDraftKey(scope))).toBe('{bad'); expect(view!.text()).toContain('原操作记录异常')
  })
  it.each([401, 403, 404])('clears private rows on %s', async status => {
    mock.list.mockResolvedValue(ok([{ id: id(6), warehouseId: scope.warehouseId, code: 'ZONE', canReadName: true, name: 'Private saved' }])); await render(); expect(view!.text()).toContain('Private saved')
    mock.list.mockRejectedValueOnce({ response: { status } }); await click('重新载入'); expect(view!.text()).not.toContain('Private saved')
  })
  it('ignores late responses after identity or warehouse changes', async () => {
    await render(); let done!: (r: unknown) => void; mock.list.mockImplementationOnce(() => new Promise(resolve => { done = resolve })); void click('重新载入'); await flushPromises()
    mock.route.params.id = id(99); await flushPromises(); done(ok([{ id: id(6), name: 'Late private', canReadName: true }])); await flushPromises(); expect(view!.text()).not.toContain('Late private')
    mock.authenticated = false; localStorage.setItem(AUTH_EPOCH, 'changed'); window.dispatchEvent(new Event(AUTH_EVENT)); await flushPromises(); expect(view!.find('fieldset').exists()).toBe(false)
  })
  const rollback = { response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } }
  it('拒绝整页错误仓库的结果，前置列表失败后不查询原键', async () => {
    localStorage.setItem(locationDraftKey(scope), id(18))
    mock.list.mockResolvedValue(ok([{ id: id(9), warehouseId: id(8), code: 'PRIVATE-CROSS-WAREHOUSE' }]))
    await render()
    expect(view!.text()).not.toContain('PRIVATE-CROSS-WAREHOUSE')
    expect(view!.text()).toContain('列表与当前仓库不一致')
    expect(mock.operation).not.toHaveBeenCalled()
    expect(pendingLocationDraft(scope)).toBe(id(18))
  })
  it('确认回滚后跨重载还原完整正文，并按同键同体提交', async () => {
    mock.create.mockRejectedValueOnce(rollback)
    await render(); await save()
    const original = mock.create.mock.calls[0]![1]
    expect(view!.get('[role="alert"]').text()).toContain('事务已回滚')
    expect(JSON.parse(sessionStorage.getItem(locationDraftKey(scope))!).command).toEqual(original)
    view!.unmount(); view = undefined; await render()
    expect(view!.get('[aria-label="库位名称"]').element).toHaveProperty('value', original.locationName)
    await view!.get('form').trigger('submit'); await flushPromises()
    expect(mock.create.mock.calls[1]![1]).toEqual(original)
    expect(sessionStorage.getItem(locationDraftKey(scope))).toBeNull()
  })
  it.each([403, 404])('同体重试的范围预检返回 %s 后，手动重新载入再保存使用新键', async status => {
    mock.create.mockRejectedValueOnce(rollback)
    await render(); await save()
    const original = mock.create.mock.calls[0]![1] as LocationDraftCommand
    expect(pendingLocationDraft(scope)).toBe(original.operationId)
    expect(view!.get('[role="alert"]').text()).toContain('事务已回滚')

    mock.scope.mockRejectedValueOnce({ response: { status } })
    await view!.get('form').trigger('submit'); await flushPromises()
    expect(view!.find('form').exists()).toBe(false)
    expect(mock.create).toHaveBeenCalledTimes(1)

    await click('重新载入')
    expect(view!.get('[aria-label="库位编码"]').element).toHaveProperty('value', '')
    expect(pendingLocationDraft(scope)).toBeNull()
    expect(sessionStorage.getItem(locationDraftKey(scope))).toBeNull()
    await save()
    expect(mock.create).toHaveBeenCalledTimes(2)
    const next = mock.create.mock.calls[1]![1] as LocationDraftCommand
    expect(next.operationId).not.toBe(original.operationId)
    expect(next).toEqual({ ...original, operationId: next.operationId })
  })
  it.each([403, 404])('A 预检 %s 后重新载入并用新键保存，B 确认丢失的原键仍可查询', async status => {
    mock.create.mockRejectedValueOnce(rollback)
    await render(); await save()
    const original = mock.create.mock.calls[0]![1] as LocationDraftCommand, key = locationDraftKey(scope)
    const tabs = await duplicateTab()
    try {
      tabs.a()
      mock.scope.mockRejectedValueOnce({ response: { status } })
      await view!.get('form').trigger('submit'); await flushPromises()
      expect(view!.find('form').exists()).toBe(false)
      expect(mock.create).toHaveBeenCalledTimes(1)

      tabs.b()
      mock.create.mockRejectedValueOnce(new Error('B 提交确认丢失'))
      await view!.get('form').trigger('submit'); await flushPromises()
      expect(mock.create.mock.calls[1]![1]).toEqual(original)
      const bBody = sessionStorage.getItem(key)
      expect(JSON.parse(bBody!)).toMatchObject({ command: original, retryable: false })

      tabs.a()
      expect(JSON.parse(sessionStorage.getItem(key)!)).toMatchObject({ command: original, retryable: true })
      await click('重新载入')
      expect(localStorage.getItem(key)).toBe(original.operationId)
      expect(sessionStorage.getItem(key)).toBeNull()
      expect(view!.get('[aria-label="库位编码"]').element).toHaveProperty('value', '')
      mock.create.mockRejectedValueOnce(new Error('A 新稿提交确认丢失'))
      await save()
      const fresh = mock.create.mock.calls[2]![1] as LocationDraftCommand
      expect(fresh.operationId).not.toBe(original.operationId)
      expect(pendingLocationDraft(scope)).toBe(fresh.operationId)

      tabs.b()
      expect(sessionStorage.getItem(key)).toBe(bBody)
      mock.operation.mockResolvedValueOnce(ok({ operationId: original.operationId, warehouseId: scope.warehouseId, state: 'UNKNOWN' }))
      await click('查询原操作')
      expect(mock.operation).toHaveBeenCalledExactlyOnceWith(scope.warehouseId, original.operationId, false)
      expect(pendingLocationDraft(scope)).toBe(original.operationId)
      mock.operation.mockResolvedValueOnce(ok({ operationId: original.operationId, warehouseId: scope.warehouseId,
        state: 'COMMITTED', result: result(original.operationId) }))
      await click('查询原操作')
      expect(localStorage.getItem(key)).toBeNull()

      tabs.a()
      expect(pendingLocationDraft(scope)).toBe(fresh.operationId)
      mock.operation.mockResolvedValueOnce(ok({ operationId: fresh.operationId, warehouseId: scope.warehouseId, state: 'CLOSED' }))
      await click('关闭未提交原操作')
      expect(mock.operation).toHaveBeenLastCalledWith(scope.warehouseId, fresh.operationId, true)
      expect(pendingLocationDraft(scope)).toBeNull()
      expect(mock.create).toHaveBeenCalledTimes(3)
    } finally { tabs.close() }
  })
  it.each([false, true])('复制后 B 是否再次确认回滚（%s），A 重载只作废自己那一代', async retryInB => {
    mock.create.mockRejectedValueOnce(rollback)
    await render(); await save()
    const original = mock.create.mock.calls[0]![1] as LocationDraftCommand, key = locationDraftKey(scope)
    const tabs = await duplicateTab()
    try {
      if (retryInB) {
        mock.create.mockRejectedValueOnce(rollback)
        await view!.get('form').trigger('submit'); await flushPromises()
        expect(mock.create.mock.calls[1]![1]).toEqual(original)
      }
      tabs.a()
      await click('重新载入')
      expect(sessionStorage.getItem(key)).toBeNull()
      expect(localStorage.getItem(key)).toBe(retryInB ? original.operationId : null)
      await save()
      expect(mock.create.mock.lastCall![1].operationId).not.toBe(original.operationId)
      tabs.b()
      expect(pendingLocationDraft(scope)).toBe(retryInB ? original.operationId : null)
      if (retryInB) {
        await view!.get('form').trigger('submit'); await flushPromises()
        expect(mock.create.mock.lastCall![1]).toEqual(original)
      }
    } finally { tabs.close() }
  })
  it('旧页签只有回滚正文且共享定位器无代次时保留原键并只查询', async () => {
    mock.create.mockRejectedValueOnce(rollback)
    await render(); await save()
    const key = locationDraftKey(scope), original = mock.create.mock.calls[0]![1] as LocationDraftCommand
    const saved = JSON.parse(sessionStorage.getItem(key)!)
    delete saved.attempt
    sessionStorage.setItem(key, JSON.stringify(saved))
    localStorage.removeItem(key + ':attempt')
    mock.operation.mockRejectedValueOnce({ response: { status: 404 } })
    await click('重新载入')
    expect(mock.operation).toHaveBeenCalledExactlyOnceWith(scope.warehouseId, original.operationId, false)
    expect(pendingLocationDraft(scope)).toBe(original.operationId)
    expect(view!.find('form').exists()).toBe(false)
    expect(mock.create).toHaveBeenCalledTimes(1)
  })
  it('其他页签关闭原操作后确认丢失，创建时的回滚代次不能清除待查原键', async () => {
    mock.create.mockRejectedValueOnce(rollback)
    await render(); await save()
    const original = mock.create.mock.calls[0]![1] as LocationDraftCommand, key = locationDraftKey(scope)
    const tabs = await duplicateTab()
    try {
      sessionStorage.removeItem(key)
      mock.operation.mockRejectedValueOnce({ response: { status: 404 } })
      await click('重新载入')
      mock.operation.mockRejectedValueOnce(new Error('关闭确认丢失'))
      await click('关闭未提交原操作')
      expect(mock.operation).toHaveBeenLastCalledWith(scope.warehouseId, original.operationId, true)
      tabs.a()
      await click('重新载入')
      expect(localStorage.getItem(key)).toBe(original.operationId)
      tabs.b()
      mock.operation.mockResolvedValueOnce(ok({ operationId: original.operationId, warehouseId: scope.warehouseId, state: 'CLOSED' }))
      await click('查询原操作')
      expect(mock.operation).toHaveBeenLastCalledWith(scope.warehouseId, original.operationId, false)
      expect(pendingLocationDraft(scope)).toBeNull()
      expect(mock.create).toHaveBeenCalledTimes(1)
    } finally { tabs.close() }
  })
  it('手动重新载入时按原键查询 UNKNOWN，并保留原正文直到找回回执', async () => {
    mock.create.mockRejectedValueOnce(new Error('模拟提交确认丢失'))
    await render(); await save()
    const key = locationDraftKey(scope), operationId = pendingLocationDraft(scope)!
    const body = sessionStorage.getItem(key)
    expect(operationId).toBe(mock.create.mock.calls[0]![1].operationId)
    expect(body).toBeTruthy()
    mock.operation.mockRejectedValueOnce({ response: { status: 404 } })

    await click('重新载入')
    expect(mock.operation).toHaveBeenCalledExactlyOnceWith(scope.warehouseId, operationId, false)
    expect(pendingLocationDraft(scope)).toBe(operationId)
    expect(sessionStorage.getItem(key)).toBe(body)
    expect(view!.find('form').exists()).toBe(false)

    mock.operation.mockResolvedValueOnce(ok({ operationId, warehouseId: scope.warehouseId, state: 'COMMITTED', result: result(operationId) }))
    await click('查询原操作')
    expect(mock.operation).toHaveBeenNthCalledWith(2, scope.warehouseId, operationId, false)
    expect(pendingLocationDraft(scope)).toBeNull()
    expect(sessionStorage.getItem(key)).toBeNull()
    expect(mock.create).toHaveBeenCalledTimes(1)
  })
  it.each(['修改', '重载', '下一页', '上一页', '切仓', '换身份'])('%s 由实际组件入口作废已回滚草稿的键', async path => {
    mock.list.mockResolvedValue(ok(Array.from({ length: 50 }, (_, i) => ({
      id: id(i + 9), warehouseId: scope.warehouseId, code: String(i), level: 1, businessRevision: '1'
    }))))
    await render()
    if (path === '上一页') await click('下一页')
    mock.create.mockRejectedValueOnce(rollback); await save()
    const original = pendingLocationDraft(scope)
    expect(original).toBeTruthy()
    if (path === '修改') await view!.get('[aria-label="库位名称"]').setValue('新草稿')
    else if (path === '重载') await click('重新载入')
    else if (path === '下一页' || path === '上一页') await click(path)
    else if (path === '切仓') { mock.route.params.id = id(42); await flushPromises() }
    else { localStorage.setItem(AUTH_EPOCH, 'changed'); window.dispatchEvent(new Event(AUTH_EVENT)); await flushPromises() }
    expect(pendingLocationDraft(scope)).toBeNull()
    expect(sessionStorage.getItem(locationDraftKey(scope))).toBeNull()
    if (path === '修改') {
      await view!.get('form').trigger('submit'); await flushPromises()
      expect(mock.create.mock.calls[1]![1].operationId).not.toBe(original)
    }
  })
  it('写决定前业务拒绝提示修改编码，隐去的历史回执保持原键', async () => {
    mock.create.mockRejectedValueOnce({ response: { status: 409, data: { message: 'DUPLICATE_CODE' } } })
    await render(); await save()
    expect(view!.get('[role="alert"]').text()).toContain('修改编码')
    expect(pendingLocationDraft(scope)).toBeNull()
    expect(view!.text()).not.toContain('查询原操作')
    mock.create.mockRejectedValueOnce({ response: { status: 404, data: { message: 'LOCATION_ORIGINAL_NOT_FOUND' } } })
    await save()
    const original = pendingLocationDraft(scope)
    mock.operation.mockRejectedValue({ response: { status: 404 } })
    await click('重新载入')
    expect(pendingLocationDraft(scope)).toBe(original)
    expect(view!.text()).toContain('查询原操作')
    expect(mock.create).toHaveBeenCalledTimes(2)
  })
  it('未知结果保持原正文，换登录身份清除该身份的待查记录', async () => {
    mock.create.mockRejectedValueOnce(new Error('lost'))
    await render(); await save()
    const key = locationDraftKey(scope)
    const p = JSON.parse(sessionStorage.getItem(key)!)
    expect(p.command.operationId).toBe(pendingLocationDraft(scope))
    expect(p.command.locationName).toBe('Private name')
    expect(p.retryable).toBe(false)
    mock.authenticated = false
    localStorage.setItem(AUTH_EPOCH, 'new-user')
    window.dispatchEvent(new Event(AUTH_EVENT)); await flushPromises()
    expect(localStorage.getItem(key)).toBeNull()
    expect(sessionStorage.getItem(key)).toBeNull()
    expect(view!.find('fieldset').exists()).toBe(false)
  })
  it('离开库位页面后退出登录也清除恢复正文', async () => {
    mock.create.mockRejectedValueOnce(new Error('lost'))
    await render(); await save()
    view!.unmount(); view = undefined
    newEpoch()
    expect(localStorage.getItem(locationDraftKey(scope))).toBeNull()
    expect(sessionStorage.getItem(locationDraftKey(scope))).toBeNull()
  })
  it.each(['成功', '失败'])('原键已切换时丢弃迟到的%s响应', async kind => {
    let finish!: () => void
    mock.create.mockImplementationOnce((_w: string, body: LocationDraftCommand) => new Promise((resolve, reject) => {
      finish = () => kind === '成功' ? resolve(ok(result(body.operationId))) : reject(rollback)
    }))
    await render(); await save()
    const next = 'abcdef01-2345-4321-8234-000000000000'
    localStorage.setItem(locationDraftKey(scope), next); finish(); await flushPromises()
    expect(pendingLocationDraft(scope)).toBe(next)
    expect(view!.find('[role="alert"]').exists()).toBe(false)
    expect(view!.text()).not.toContain('库位草稿已保存')
  })
  it('按 UUID 值接受历史原键和关联对象，原请求格式维持既有合同', async () => {
    const original = 'abcdef01-2345-4321-8234-000000000000'
    localStorage.setItem(locationDraftKey(scope), '{' + original.toUpperCase() + '}')
    expect(locationId('{' + original.toUpperCase() + '}')).toBe(original)
    mock.operation.mockResolvedValue(ok({ operationId: original.replaceAll('-', ''), warehouseId: scope.warehouseId,
      state: 'COMMITTED', result: { ...result(original.toUpperCase()), siteId: '{' + id(4) + '}' } }))
    await render()
    expect(mock.operation).toHaveBeenCalledWith(scope.warehouseId, original, false)
    expect(pendingLocationDraft(scope)).toBeNull()
  })
})
