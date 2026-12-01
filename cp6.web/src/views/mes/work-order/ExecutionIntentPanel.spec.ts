import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import Panel from './ExecutionIntentPanel.vue'
import { baselineStorageKey } from '@/auth/baselineRecovery'
import type { ExecutionRequest } from '@/api/mes/executionIntents'

const api = vi.hoisted(() => ({ scope: vi.fn(), read: vi.fn(), check: vi.fn(), register: vi.fn(), close: vi.fn(), releases: vi.fn(), denied: [] as string[] }))
vi.mock('@/api/mes/executionIntents', async () => {
  const { baselineResponse, baselineStorageKey } = await import('@/auth/baselineRecovery')
  return { loadExecutionIntentClient: async () => ({ ...api, response: baselineResponse, storageKey: baselineStorageKey }) }
})
vi.mock('@/api/plm/engineeringBaselines', () => ({ baselineApi: { releases: api.releases } }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: (key: string) => !api.denied.includes(key) }) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
const id = (n: number) => '00000000-0000-4000-8000-' + String(n).padStart(12, '0')
const scope = { environmentId: id(1), tenantId: id(2), actorId: id(3), evidenceMode: 'DEMO' }
const channel = 'cp6_mes_execution_v1/' + baselineStorageKey(scope) + '/DEMO'
const baseline = { owner: 'Main.Plm.EngineeringBaseline.v1', id: id(4), version: '1', digest: 'a'.repeat(64) }
const site = { ...baseline, owner: 'Main.Space.PhysicalSiteIdentity.v1', id: id(5) }
const command = { operationId: id(6), baseline, technicalManifestDigest: 'b'.repeat(64), purpose: 'TRIAL', targetRefs: [site] }
const source = { dispatch: { ...scope, command }, dispatchDigest: 'c'.repeat(64), readActions: ['plm-engineering-baseline:query', 'source:query'] }
const ok = <T,>(data: T) => ({ code: 0, data })
const pending = (key: string) => ok({ state: 'PENDING', original: { actorId: scope.actorId, identity: { executionRequestKey: key,
  reservedRoot: id(7), requestDigest: 'd'.repeat(64) }, request: { executionRequestKey: key, baseline, scopeFrom: '0', scopeTo: '1', unit: 'EA' } },
  readActions: ['mes-work-order:query', 'space-site:query'] })
let wrapper: VueWrapper
beforeEach(() => {
  vi.resetAllMocks(); api.denied = []; localStorage.clear()
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_: string, __: unknown, cb: () => unknown) => cb() } })
  api.scope.mockResolvedValue(ok(scope)); api.releases.mockResolvedValue(ok([source]))
  api.check.mockImplementation(async (body: ExecutionRequest) => ok({ executionRequestKey: body.executionRequestKey, requestDigest: 'd'.repeat(64) }))
  api.register.mockImplementation(async (body: ExecutionRequest) => pending(body.executionRequestKey))
})
afterEach(() => { wrapper?.unmount(); vi.useRealTimers() })
async function open() { wrapper = mount(Panel); await flushPromises() }
async function select() {
  await open()
  const sourceForm = wrapper.findAll('form')[1]!
  await sourceForm.get('input').setValue(baseline.id); await sourceForm.trigger('submit'); await flushPromises()
  const form = wrapper.findAll('form')[2]!
  await form.findAll('select')[0]!.setValue(command.operationId)
  await form.findAll('select')[1]!.setValue(site.id)
  await form.findAll('input')[1]!.setValue('9007199254740.12345678')
  await form.findAll('input')[2]!.setValue('EA')
  return form
}
it('登记前再查可写性，并保留十进制原文、预留根与关闭条件', async () => {
  const form = await select()
  await form.trigger('submit'); await flushPromises()
  const key = localStorage.getItem(channel)!
  expect(api.register).toHaveBeenCalledWith(expect.objectContaining({ executionRequestKey: key, scopeTo: '9007199254740.12345678', site }))
  expect(wrapper.text()).toContain('已登记，等待准入')
  const closed = pending(key); closed.data.state = 'CLOSED'; api.close.mockResolvedValue(closed)
  await wrapper.findAll('button').find(b => b.text() === '永久关闭此意图')!.trigger('click'); await flushPromises()
  expect(api.close).toHaveBeenCalledWith(closed.data.original.identity); expect(wrapper.text()).toContain('已永久关闭')
})
it('保存原键前撤销写权不发送，确定拒绝只清匹配的键', async () => {
  const form = await select()
  api.scope.mockImplementationOnce(async () => { api.denied.push('mes-work-order:add'); return ok(scope) })
  await form.trigger('submit'); await flushPromises()
  expect(api.register).not.toHaveBeenCalled(); expect(localStorage.getItem(channel)).toBeNull()
  api.denied = []
  api.register.mockRejectedValueOnce({ response: { status: 412 } })
  await form.trigger('submit'); await flushPromises()
  expect(localStorage.getItem(channel)).toBeNull()
  api.register.mockImplementationOnce(async () => { localStorage.setItem(channel, id(10)); throw { response: { status: 409 } } })
  await form.trigger('submit'); await flushPromises()
  expect(localStorage.getItem(channel)).toBe(id(10))
})
it.each([
  { scenario: '确定拒绝释放匹配原键', error: { response: { status: 403 } }, replace: false, expected: null },
  { scenario: '确定拒绝保留另一标签页的新键', error: { response: { status: 403 } }, replace: true, expected: id(10) },
  { scenario: '断网保留原键', error: new Error('模拟断网'), replace: false, expected: id(9) },
  { scenario: '服务端 503 保留原键', error: { response: { status: 503 } }, replace: false, expected: id(9) },
])('手动查到 PENDING 后关闭，$scenario', async ({ error, replace, expected }) => {
  const key = id(9)
  const view = pending(key)
  api.read.mockResolvedValue(view)
  await open()
  const form = wrapper.get('form')
  const input = form.get('input')
  await input.setValue(key)
  await form.trigger('submit')
  await flushPromises()
  expect(wrapper.text()).toContain('已登记，等待准入')
  expect(localStorage.getItem(channel)).toBeNull()

  let savedAtClose: string | null = null
  api.close.mockImplementationOnce(async () => {
    savedAtClose = localStorage.getItem(channel)
    if (replace) localStorage.setItem(channel, id(10))
    throw error
  })
  await wrapper.findAll('button').find(b => b.text() === '永久关闭此意图')!.trigger('click')
  await flushPromises()
  expect(api.close).toHaveBeenCalledExactlyOnceWith(view.data.original.identity)
  expect(savedAtClose).toBe(key)
  expect(localStorage.getItem(channel)).toBe(expected)
  expect(input.element.value).toBe(expected ?? '')
  expect(input.element.disabled).toBe(expected !== null)
})
it('来源权限版本变化清除缓存；作用域读取失败时退避并按原键恢复', async () => {
  vi.useFakeTimers(); localStorage.setItem(channel, id(9))
  api.scope.mockRejectedValueOnce(new Error('模拟暂不可用')); api.read.mockResolvedValue(pending(id(9)))
  await open(); expect(api.read).not.toHaveBeenCalled()
  await vi.advanceTimersByTimeAsync(5000); await flushPromises()
  expect(api.read).toHaveBeenCalledWith(id(9)); expect(wrapper.text()).toContain(id(7))
  api.denied.push('space-site:query'); window.dispatchEvent(new Event('cp6-workspace-authority-changed')); await flushPromises()
  expect(wrapper.text()).not.toContain(id(7)); expect(localStorage.getItem(channel)).toBe(id(9))
})
it('用途委托全部来源读权和未知提交恢复独立核验', async () => {
  const form = await select()
  api.register.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
  await form.trigger('submit'); await flushPromises()
  const key = localStorage.getItem(channel)!
  expect(key).toBeTruthy(); expect(api.register).toHaveBeenCalledTimes(1)
  api.read.mockResolvedValue(pending(key)); wrapper.unmount(); await open()
  expect(api.read).toHaveBeenCalledWith(key); expect(wrapper.text()).toContain(id(7))
  localStorage.clear(); api.denied.push('source:query')
  window.dispatchEvent(new Event('cp6-workspace-authority-changed')); await flushPromises()
  const sourceForm = wrapper.findAll('form')[1]!
  await sourceForm.get('input').setValue(baseline.id); await sourceForm.trigger('submit'); await flushPromises()
  expect(wrapper.text()).not.toContain(command.operationId)
})
