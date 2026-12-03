import { createHash, webcrypto } from 'node:crypto'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { engineeringAuthorityEvent } from '@/auth/engineeringSourcePermissions'
import View from './DeviationClaimView.vue'

const mocks = vi.hoisted(() => ({ dev: vi.fn(), rel: vi.fn(), intent: vi.fn(), read: vi.fn(), preview: vi.fn(), claim: vi.fn(),
  denied: [] as string[] }))
vi.mock('@/api/plm/engineeringDeviation', () => ({ deviation: { session: mocks.dev } }))
vi.mock('@/api/plm/releaseReservations', () => ({ reservationApi: { session: mocks.rel, intent: mocks.intent } }))
vi.mock('@/api/plm/deviationClaims', () => ({ deviationClaims: mocks }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: (k: string) => !mocks.denied.includes(k) }) }))
const s = { environmentId: 'env', tenantId: 'tenant', actorId: 'actor', evidenceMode: 'DEMO', fieldsWritable: true }
const channel = 'cp6_dev_claim_v1/env/tenant/actor/DEMO'
const intent = { executionRequestKey: 'SIM-1', reservedRoot: 'root', requestDigest: 'a'.repeat(64) }
const policy = { scopeId: 'scope', policyNumber: 2, decisionDigest: 'd'.repeat(64) }
const reservation = { id: 'rel', version: 1, inputDigest: 'e'.repeat(64) }
const command = { intent, reservation, limits: [policy] }
const limit = { policy, position: '模拟差异位置', meter: { event: '受限材料实际投入', unit: 'kg' }, total: '10', used: '1', held: '2', maximumExposure: '3' }
const readActions = ['工程来源:query', 'plm-engineering-deviation:query']
const inputDigest = createHash('sha256').update(JSON.stringify(command)).digest('hex')
const pointer = { key: intent.executionRequestKey, digest: inputDigest }
const confirmed = { readActions, inputDigest, receipt: { state: 'HELD', executionRequestKey: pointer.key, reservedRoot: 'root',
  executionDigest: intent.requestDigest, reservation, limits: [limit], seals: [{ claimId: '原占额', policy, inputDigest }] } }
let wrapper: VueWrapper
beforeEach(() => {
  vi.resetAllMocks(); mocks.denied = []; localStorage.clear()
  vi.stubGlobal('crypto', webcrypto)
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_: string, run: () => unknown) => run() } })
  mocks.dev.mockResolvedValue(s); mocks.rel.mockResolvedValue(s); mocks.read.mockResolvedValue(null)
  mocks.intent.mockResolvedValue({ state: 'PENDING', readActions, original: { identity: intent, actorId: s.actorId, request: { expectedScope: s } } })
  mocks.preview.mockResolvedValue({ command, limits: [limit], readActions }); mocks.claim.mockResolvedValue(confirmed)
})
afterEach(() => { wrapper?.unmount(); vi.useRealTimers(); vi.unstubAllGlobals() })
async function open() { wrapper = mount(View); await flushPromises() }
async function lookup() {
  await open(); await wrapper.get('input').setValue(pointer.key); await wrapper.get('form').trigger('submit'); await flushPromises()
}
async function submit() { await wrapper.get('section > button').trigger('click') }
it('完整份额和原键只登记一次，权限版本变化清除原件', async () => {
  await lookup(); expect(wrapper.text()).toContain(limit.position); await submit()
  await vi.waitFor(() => expect(wrapper.text()).toContain('占额原件 原占额'))
  expect(mocks.claim).toHaveBeenCalledExactlyOnceWith(JSON.stringify(command))
  expect(localStorage.getItem(channel)).toBeNull()
  mocks.denied.push('工程来源:query'); window.dispatchEvent(new Event(engineeringAuthorityEvent)); await flushPromises()
  expect(wrapper.text()).not.toContain(limit.position)
})
it.each(['dev','rel'] as const)('写前复核 %s 字段，无权时不登记原键', async (owner) => {
  await lookup(); mocks[owner].mockResolvedValue({ ...s, fieldsWritable: false }); await submit()
  await vi.waitFor(() => expect(mocks[owner]).toHaveBeenCalledTimes(2))
  expect(localStorage.getItem(channel)).toBeNull(); expect(mocks.claim).not.toHaveBeenCalled()
})
it('已提交的限额拒绝显示原因，按原键取回同一决定', async () => {
  const denied = { ...confirmed, receipt: { ...confirmed.receipt, state: 'REJECTED', reason: 'DEV_CLAIM_LIMIT_EXCEEDED', seals: [] } }
  mocks.claim.mockResolvedValue(denied)
  await lookup(); await submit()
  await vi.waitFor(() => expect(wrapper.text()).toContain('超过剩余限额'))
  expect(localStorage.getItem(channel)).toBeNull()
  mocks.read.mockResolvedValue(denied); await wrapper.get('form').trigger('submit'); await flushPromises()
  expect(wrapper.text()).toContain('全部限制均未新增占额')
  expect(mocks.claim).toHaveBeenCalledOnce()
})
it.each([409,503,0])('按同一份载荷区分确定拒绝和待恢复结果 %s', async status => {
  mocks.claim.mockRejectedValue(status ? { response: { status } } : new Error('断网'))
  await lookup(); await submit(); await vi.waitFor(() => expect(mocks.claim).toHaveBeenCalledOnce())
  expect(localStorage.getItem(channel)).toBe(status === 409 ? null : JSON.stringify(pointer))
  if (status === 409) expect(wrapper.get('[role="status"]').text()).toContain('请重新预览当前限制')
})
it.each([
  [409, 'DEV_CLAIM_POLICY_INACTIVE', '偏离政策已停用或当前未生效'],
  [412, 'DEV_CLAIM_LIMIT_SET_CHANGED', '适用的偏离限制已变化'],
  [409, 'REL_RESERVATION_CLOSED', '原预约已封闭'],
  [409, 'EXECUTION_INTENT_NOT_PENDING', 'MES 原意图已离开待执行状态'],
])('写入原决定前的拒绝 %s %s 显示原因并允许重新预览', async (status, code, reason) => {
  mocks.claim.mockRejectedValueOnce({ response: { status, data: { code: status, message: code } } })
  await lookup(); await submit()
  const notice = wrapper.get('[role="status"]')
  await vi.waitFor(() => expect(notice.text()).toContain(reason))
  expect(notice.text()).toContain('请重新预览当前限制')
  expect(notice.text()).not.toContain('按原键查看决定')
  expect(localStorage.getItem(channel)).toBeNull()
  expect(wrapper.find('section > button').exists()).toBe(false)
  expect(mocks.read).toHaveBeenCalledOnce()

  const repreview = wrapper.get('form button')
  expect(repreview.text()).toBe('重新预览当前限制')
  expect(repreview.attributes('disabled')).toBeUndefined()
  await wrapper.get('form').trigger('submit'); await flushPromises()
  expect(mocks.preview).toHaveBeenCalledTimes(2)
  expect(mocks.claim).toHaveBeenCalledOnce()
})
it('原键已有决定的 409 保留原键查询入口', async () => {
  mocks.claim.mockRejectedValueOnce({ response: {
    status: 409, data: { code: 409, message: 'ORIGINAL_OPERATION_INPUT_CONFLICT' },
  } })
  await lookup(); await submit()
  await vi.waitFor(() => expect(wrapper.get('[role="status"]').text()).toContain('请按原键查看决定'))
  expect(localStorage.getItem(channel)).toBeNull()
  mocks.read.mockResolvedValueOnce(confirmed)
  await wrapper.get('form').trigger('submit'); await flushPromises()
  expect(mocks.read).toHaveBeenLastCalledWith(pointer.key)
  expect(wrapper.text()).toContain('占额原件 原占额')
})
it('迟到的确定拒绝保留另一标签页原键', async () => {
  const other = JSON.stringify({ key: 'SIM-2', digest: 'b'.repeat(64) })
  mocks.claim.mockImplementation(() => { localStorage.setItem(channel,other); throw { response: { status: 412 } } })
  await lookup(); await submit(); await vi.waitFor(() => expect(mocks.claim).toHaveBeenCalledOnce())
  expect(localStorage.getItem(channel)).toBe(other)
})
it('前置来源失联后按原键退避，同体未观察仍保留原占额查询', async () => {
  vi.useFakeTimers(); localStorage.setItem(channel,JSON.stringify(pointer)); mocks.intent.mockRejectedValueOnce(new Error('断网'))
  await open(); expect(mocks.read).toHaveBeenCalledOnce(); expect(localStorage.getItem(channel)).toBe(JSON.stringify(pointer))
  mocks.read.mockResolvedValue(confirmed); await vi.advanceTimersByTimeAsync(6000); await flushPromises()
  expect(wrapper.text()).toContain('占额原件 原占额'); expect(localStorage.getItem(channel)).toBeNull()
})
