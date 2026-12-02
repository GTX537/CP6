import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import View from './EngineeringDeviationPolicyView.vue'

const api = vi.hoisted(() => ({ session: vi.fn(), list: vi.fn(), read: vi.fn(), command: vi.fn(), operation: vi.fn(), assess: vi.fn() }))
vi.mock('@/api/plm/engineeringDeviation', () => ({ deviation: api }))
const session = { environmentId: 'env', tenantId: 'tenant', actorId: 'actor', authorityVersion: '1', fieldsWritable: true }
const grants = ['plm-engineering-deviation:query', 'plm-engineering-deviation:propose', 'plm-engineering-revision:query']
const key = 'cp6_deviation_v1:env:tenant:actor'
const original = { operationId: 'op', scopeId: 'scope', sourceId: 'source', action: 'PROPOSE', version: 1 }
let wrapper: VueWrapper | undefined
let beforeLock: (() => void) | null
beforeEach(() => {
  setActivePinia(createPinia()); usePermissionStore().applyCurrent(grants)
  vi.resetAllMocks(); localStorage.clear(); beforeLock = null
  api.session.mockResolvedValue(session); api.list.mockResolvedValue([]); api.operation.mockResolvedValue({ state: 'UNKNOWN' })
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: (_: string, __: object, run: (lock: object) => unknown) => { beforeLock?.(); return run({}) }
  } })
})
afterEach(() => { wrapper?.unmount(); localStorage.clear() })
async function open() { wrapper = mount(View); await flushPromises(); return wrapper }
async function send() {
  await wrapper!.get('form > label input').setValue('真实时点及范围已核对')
  await wrapper!.get('form').trigger('submit')
  await flushPromises()
}

it('加载先查原键，回执未知期间保留原键并阻止第二笔', async () => {
  localStorage.setItem(key, JSON.stringify(original))
  await open(); expect(api.operation).toHaveBeenCalledWith('op', undefined)
  await send(); expect(api.command).not.toHaveBeenCalled(); expect(JSON.parse(localStorage.getItem(key)!)).toEqual(original)
})
it('写前重新核可写性，字段只读及锁等待中的撤权都不会登记原键', async () => {
  api.session.mockResolvedValueOnce({ ...session, fieldsWritable: false })
  await open(); await send(); expect(localStorage.getItem(key)).toBeNull()
  window.dispatchEvent(new Event('cp6-workspace-authority-changed')); await flushPromises()
  beforeLock = () => usePermissionStore().applyCurrent(grants.filter(k => !k.endsWith(':propose')))
  await send(); expect(api.command).not.toHaveBeenCalled(); expect(localStorage.getItem(key)).toBeNull()
})
it('确定拒绝清除本次原键，失联保留，重载按原回执确认版本', async () => {
  await open(); api.command.mockRejectedValueOnce({ response: { status: 422 } })
  await send(); expect(api.command).toHaveBeenCalledTimes(1); expect(localStorage.getItem(key)).toBeNull()
  api.command.mockRejectedValueOnce(new Error('失联')); await send()
  const saved = JSON.parse(localStorage.getItem(key)!)
  api.operation.mockResolvedValue({ state: 'COMMITTED', result: { ...saved, event: saved.action } })
  wrapper!.unmount(); await open()
  expect(api.operation).toHaveBeenCalledWith(saved.operationId,undefined); expect(localStorage.getItem(key)).toBeNull()
  expect(api.read).toHaveBeenCalledWith(saved.scopeId,undefined)
})
it('来源读权撤销立即清展示，迟到的旧列表不会恢复', async () => {
  let complete!: (ids: string[]) => void
  api.list.mockImplementationOnce(() => new Promise(r => { complete = r }))
  await open(); usePermissionStore().applyCurrent(grants.filter(k => !k.startsWith('plm-engineering-revision')))
  window.dispatchEvent(new Event('cp6-workspace-authority-changed')); complete(['原范围标识']); await flushPromises()
  expect(wrapper!.text()).not.toContain('原范围标识'); expect(wrapper!.find('form').exists()).toBe(false)
})
it('回执版本不符保留原键，关闭后可登记下一笔', async () => {
  localStorage.setItem(key, JSON.stringify(original))
  api.operation.mockResolvedValueOnce({ state:'COMMITTED', result: { ...original, version:7, event:'PROPOSE' } })
  await open(); expect(localStorage.getItem(key)).toBeTruthy()
  api.operation.mockResolvedValueOnce({ state:'CLOSED' })
  await wrapper!.findAll('button').find(b => b.text().includes('封闭'))!.trigger('click'); await flushPromises()
  expect(api.operation).toHaveBeenCalledWith('op',{ scopeId:'scope', sourceId:'source', action:'PROPOSE' }); expect(localStorage.getItem(key)).toBeNull()
})

it('核对过程中改变站点，迟到结果不能使新组合显示匹配', async () => {
  api.list.mockResolvedValue(['scope'])
  api.read.mockResolvedValue({ scopeId: 'scope', version: 1 })
  let reply!: (value: object) => void
  api.assess.mockImplementationOnce(() => new Promise(r => { reply = r }))
  await open()
  await wrapper!.get('nav select').setValue('scope'); await flushPromises()
  const panel = wrapper!.get('section details')
  const site = panel.findAll('label').find(label => label.text().includes('站点'))!.get('input')
  await site.setValue('上海')
  await panel.get('button').trigger('click')
  await site.setValue('苏州')
  reply({ devScopeMatches: true, effectivePolicyNumber: 1, effectiveBalance: '6', executionAuthorized: false })
  await flushPromises()
  expect(panel.text()).not.toContain('匹配生效政策')
  expect(api.assess.mock.calls[0]![1].site).toBe('上海')
  api.assess.mockResolvedValueOnce({ devScopeMatches: false })
  await panel.get('button').trigger('click'); await flushPromises()
  expect(panel.text()).toContain('当前 DEV 范围或效力不满足')
  api.assess.mockResolvedValueOnce({ devScopeMatches: false, effectivePolicyNumber: 3, effectiveBalance: '-3' })
  await panel.get('button').trigger('click'); await flushPromises()
  expect(panel.text()).toContain('扣除全部未结占额后的余额为 -3')
})
it('事后草案改为事前申请时，发送的正文清除已隐藏的实际时点', async () => {
  await open()
  const form = wrapper!.get('form')
  const kind = form.findAll('select').find(field => field.find('option[value="CONCESSION"]').exists())!
  await kind.setValue('CONCESSION')
  const fields = form.findAll('label')
  await fields.find(label => label.text()==='原不符合编号')!.get('input').setValue('NCR-1')
  await fields.find(label => label.text()==='实际发生时间')!.get('input').setValue('2026-11-20T12:00')
  await fields.find(label => label.text()==='发现时间')!.get('input').setValue('2026-11-20T13:00')
  await kind.setValue('DEVIATION')
  api.command.mockRejectedValueOnce({ response: {status: 422} })
  await send()
  expect(api.command.mock.calls[0]![0].proposal).toMatchObject({ kind: 'DEVIATION', nonconformance: null, occurredAt: null, discoveredAt: null })
})
