import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, shallowMount } from '@vue/test-utils'
import View from './KitView.vue'
import Planning from './KitPlanning.vue'
import { AUTH_EPOCH, AUTH_EVENT, identityStamp } from '@/auth/identity'
import { kitPlanning as service, states, type KitCommand, type KitOriginal } from '@/api/wms/kitPlanning'
import { kitOwner, kitBaseline, matches, pendingRecord, sameRef } from './kitPlanRecovery'

const api = vi.hoisted(() => ({ searchMastersOwner: vi.fn() }))
vi.mock('@/api/wms/kitting', () => ({ kittingApi: api }))
vi.mock('@/api/wms/kitPlanning', async importOriginal => ({
  ...await importOriginal<typeof import('@/api/wms/kitPlanning')>(),
  kitPlanning: { list: vi.fn(), read: vi.fn(), options: vi.fn(), command: vi.fn(), original: vi.fn(), select: vi.fn(), preview: vi.fn() },
}))
vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('@/i18n', () => ({ default: { global: { t: (s: string) => s } } }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => true }) }))
const plans = vi.mocked(service)
const reference = (owner = kitOwner) => ({ owner, id: crypto.randomUUID(), version: '1', digest: 'a'.repeat(64) })
const product = { reference: reference('Main.Wms.InventoryIdentity.v1'), label: '模拟套件', baseline: reference(kitBaseline) }
const material = { reference: reference('Main.Wms.InventoryIdentity.v1'), label: '模拟组件', baseline: null }
const command = (): KitCommand => ({ operationId: crypto.randomUUID(), objectId: crypto.randomUUID(), action: 'DEFINE',
  reason: '保存模拟配方', definition: { product: product.reference, baseline: product.baseline, sku: 'K', name: '模拟成套',
    components: [material.reference], substitutions: [] }, expected: null, departmentId: null, order: null })
function reply(c: KitCommand): KitOriginal {
  return { command: structuredClone(c), result: { operationId: c.operationId, objectId: c.objectId,
    action: c.action, reference: { ...reference(), id: c.objectId }, state: states[c.action],
    effect: 'NO_QUANTITY_EFFECT', inputDigest: 'b'.repeat(64) } }
}
let view: ReturnType<typeof mount> | undefined
const button = (name: string) => view!.findAll('button').find(b => b.text() === name)!
async function form() {
  view = mount(Planning)
  await flushPromises()
  await button('新建配方').trigger('click')
  await flushPromises()
  await view.get('[data-test=sku]').setValue('K')
  await view.get('[data-test=name]').setValue('模拟成套')
  await view.get('[data-test=product]').setValue(product.reference.id)
  await view.get('[data-test=components]').setValue([material.reference.id])
  await view.get('[data-test=reason]').setValue('保存模拟配方')
}
beforeEach(() => {
  sessionStorage.clear(); localStorage.clear()
  plans.list.mockResolvedValue([])
  plans.options.mockResolvedValue({ products: [product, material], units: [], locations: [], pools: [], departments: [], allowsUnbound: true })
})
afterEach(() => { view?.unmount(); view = undefined; vi.resetAllMocks() })

it('在旧记录之外提供独立的套件计划入口', async () => {
  const wrapper = shallowMount(View, { global: { stubs: {
    CpPageShell: { template: '<main><slot /></main>' }, ElTable: true, ElTableColumn: true
  }, config: { warnHandler: () => {} } } })
  await flushPromises()
  expect(wrapper.find('kit-planning-stub').exists()).toBe(true)
  wrapper.unmount()
})

it('原件逐项比对标识、版本、动作、状态和完整正文，两侧同缺也拒绝', () => {
  const intent = command()
  const ok = reply(intent)
  ok.command.objectId = ok.command.objectId.toUpperCase()
  ok.result.reference.id = ok.result.reference.id.toUpperCase()
  expect(matches(intent, ok)).toBe(true)
  for (const field of ['owner','id','version','digest']) {
    for (const value of [undefined, null, '', 'other']) {
      const copy = reply(intent)
      ;(copy.command.definition!.baseline as any)[field] = value
      expect(matches(intent, copy)).toBe(false)
      expect(sameRef(copy.command.definition!.baseline, copy.command.definition!.baseline, kitBaseline)).toBe(false)
    }
    const left = structuredClone(intent), right = reply(left)
    delete (left.definition!.baseline as any)[field]
    delete (right.command.definition!.baseline as any)[field]
    expect(matches(left, right)).toBe(false)
  }
  for (const field of ['action','state','objectId','operationId','effect','reference','inputDigest']) {
    const response = reply(intent)
    delete (response.result as any)[field]
    expect(matches(intent, response)).toBe(false)
  }
  for (const change of [{ action: 'CANCEL' }, { state: 'APPROVED' }, { objectId: crypto.randomUUID() },
    { reference: { ...ok.result.reference, version: '2' } }]) {
    expect(matches(intent, { ...ok, result: { ...ok.result, ...change } } as KitOriginal)).toBe(false)
  }
})

it('首次真实服务形状的明确拒绝允许改稿，关闭重开后只提交新正文', async () => {
  await form()
  plans.command.mockRejectedValueOnce({ response: { status: 422, data: { code: 422, message: 'KIT_MAPPING_UNPROVEN' } } })
  await button('确认新建配方').trigger('click'); await flushPromises()
  expect(view!.text()).toContain('库存产品与冻结配方不匹配')
  expect(pendingRecord()).toBeNull()
  const prior = plans.command.mock.calls[0]![0]
  await view!.get('[data-test=name]').setValue('修改后的配方')
  plans.command.mockImplementation(async c => reply(c))
  await button('确认新建配方').trigger('click'); await flushPromises()
  const second = plans.command.mock.calls[1]![0]
  expect(second.operationId).not.toBe(prior.operationId)
  expect(second.definition?.name).toBe('修改后的配方')
  expect(view!.text()).toContain('已保存')
  expect(view!.find('[data-test=confirm]').exists()).toBe(false)
  await button('新建配方').trigger('click'); await flushPromises()
  await button('关闭草稿').trigger('click')
  expect(view!.find('[data-test=confirm]').exists()).toBe(false)
  expect(plans.command).toHaveBeenCalledTimes(2)
})

it('请求在途刷新只查原键，未命中和残缺回执不解锁，迟到成功不覆盖新页', async () => {
  await form()
  let finish!: (r: KitOriginal) => void
  plans.command.mockImplementationOnce(c => {
    expect(pendingRecord()).toEqual({ state: 'UNKNOWN', stamp: identityStamp(), command: c })
    return new Promise(resolve => { finish = resolve })
  })
  await button('确认新建配方').trigger('click')
  const c = plans.command.mock.calls[0]![0]
  view!.unmount()
  plans.original.mockRejectedValueOnce({ response: { status: 404, data: { code: 404, message: 'RESOURCE_NOT_FOUND' } } })
  view = mount(Planning); await flushPromises()
  expect(plans.original).toHaveBeenCalledWith(c.operationId)
  expect(pendingRecord()?.command).toEqual(c)
  finish(reply(c)); await flushPromises()
  expect(pendingRecord()?.state).toBe('UNKNOWN')
  const damaged = reply(c); delete (damaged.result as any).state
  plans.original.mockResolvedValueOnce(damaged)
  await button('查原键').trigger('click'); await flushPromises()
  expect(pendingRecord()?.state).toBe('UNKNOWN')
  plans.original.mockResolvedValueOnce(reply(c))
  await button('查原键').trigger('click'); await flushPromises()
  expect(pendingRecord()).toBeNull()
  expect(plans.command).toHaveBeenCalledTimes(1)
})

it('确认回滚保留原键重试，暂拒可改，异体冲突不能重发', async () => {
  await form()
  plans.command.mockRejectedValueOnce({ response: { status: 503, data: { code: 503, message: 'TECHNICAL_RETRY' } } })
  await button('确认新建配方').trigger('click'); await flushPromises()
  const c = plans.command.mock.calls[0]![0]
  expect(pendingRecord()?.state).toBe('RETRY')
  plans.command.mockRejectedValueOnce({ response: { status: 409, data: { code: 409, message: 'KIT_STATE_CONFLICT' } } })
  await button('同键重试').trigger('click'); await flushPromises()
  expect(plans.command.mock.calls[1]![0]).toEqual(c)
  expect(pendingRecord()).toBeNull()
  plans.command.mockRejectedValueOnce({ response: { status: 409, data: { code: 409, message: 'KIT_COMMAND_CONFLICT' } } })
  await button('确认新建配方').trigger('click'); await flushPromises()
  expect(pendingRecord()?.state).toBe('UNKNOWN')
  expect(button('查原键').exists()).toBe(true)
})

it('换身份立即丢弃未决和迟到错误', async () => {
  await form()
  let fail!: (e: Error) => void
  plans.command.mockImplementationOnce(() => new Promise((_, reject) => { fail = reject }))
  await button('确认新建配方').trigger('click')
  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID()); window.dispatchEvent(new Event(AUTH_EVENT))
  fail(Error('模拟断线')); await flushPromises()
  expect(pendingRecord()).toBeNull()
  expect(view!.text()).not.toContain('暂未核实')
  expect(view!.find('[data-test=confirm]').exists()).toBe(false)
})
