import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { baselineStorageKey } from '@/auth/baselineRecovery'
import { engineeringAuthorityEvent } from '@/auth/engineeringSourcePermissions'

const api = vi.hoisted(() => ({ session: vi.fn(), intent: vi.fn(), read: vi.fn(), check: vi.fn(), bind: vi.fn(), reserve: vi.fn(), close: vi.fn(), denied: [] as string[] }))
vi.mock('@/api/plm/releaseReservations', () => ({ reservationApi: api }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: (key: string) => !api.denied.includes(key) }) }))
const scope = { environmentId: '00000000-0000-4000-8000-000000000001', actorId: '00000000-0000-4000-8000-000000000002', tenantId: '00000000-0000-4000-8000-000000000003', evidenceMode: 'DEMO', fieldsWritable: true }
const intent = { executionRequestKey: 'EXEC-001', reservedRoot: 'root', requestDigest: 'a'.repeat(64) }
const channel = 'cp6_release_reservation_v1/' + baselineStorageKey(scope) + '/DEMO'
const limit = { profile: 'REL-UNIT-START-v1', maximum: '6', occurrenceId: 'op', boundary: '首次进入', objectScope: '批次', unit: '件' }
const authorization = { owner: 'Main.Plm.UseAuthorization.v1', id: '许可', version: '3', digest: 'b'.repeat(64) }
const mes = { state: 'PENDING', readActions: ['mes-work-order:query','space-site:query'],
  original: { identity: intent, actorId: scope.actorId, request: { executionRequestKey: 'EXEC-001', expectedScope: scope, scopeFrom: '0', scopeTo: '2', unit: '件',
    purpose: 'TRIAL', site: { id: '试制现场', version: '1' }, baseline: { id: '试制基线', version: '1' } } } }
const view = { intent, intentState: 'PENDING', closed: false, receipt: null, limits: [limit], meterOwner: '计量人', authorization,
  authorizationState: 'SIGNED', readActions: ['plm-release-use:query','审核来源:query'] }
const pin = { id: '预约', version: 1, inputDigest: 'c'.repeat(64) }
const receipt = { reference: pin, executionRequestKey: intent.executionRequestKey, reservedRoot: intent.reservedRoot,
  executionDigest: intent.requestDigest, authorization, shares: [{ limit, granted: '2', pending: '2', covered: '0', released: '0' }] }
let wrapper: VueWrapper
async function open() {
  const { default: View } = await import('./ReleaseReservationView.vue')
  wrapper = mount(View, { props: { purposeNames: { TRIAL: '试制' } } })
  await flushPromises()
}
beforeEach(() => {
  vi.resetAllMocks(); api.denied = []; localStorage.clear()
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_: string, __: unknown, fn: () => unknown) => fn() } })
  api.session.mockResolvedValue(scope); api.intent.mockResolvedValue(mes); api.read.mockResolvedValue(view)
  api.check.mockResolvedValue({ inputDigest: pin.inputDigest, readActions: view.readActions })
  api.bind.mockResolvedValue({ inputDigest: pin.inputDigest, readActions: view.readActions })
  api.reserve.mockResolvedValue({ inputDigest: pin.inputDigest, receipt, readActions: view.readActions })
})
afterEach(() => { wrapper?.unmount(); vi.useRealTimers() })
async function lookup() {
  await open(); await wrapper.get('input[aria-label="MES 原执行键"]').setValue(intent.executionRequestKey)
  await wrapper.get('form').trigger('submit'); await flushPromises()
}
async function click(label: string) {
  const button = wrapper.findAll('button').find(b => b.text() === label)
  expect(button?.attributes('disabled')).toBeUndefined()
  await button!.trigger('click'); await flushPromises()
}
it('按原执行份额登记，现场与技术读权共同约束原件', async () => {
  await lookup()
  expect(wrapper.text()).toContain('试制现场'); expect(wrapper.text()).toContain('试制基线')
  await wrapper.get('input[aria-label="申请量 1"]').setValue('2')
  await click('登记预约')
  const command = { intent, authorization, meterOwner: '计量人', measures: [{ ...limit, maximum: '2' }] }
  expect(api.bind).toHaveBeenCalledExactlyOnceWith(command)
  expect(api.reserve).toHaveBeenCalledExactlyOnceWith(JSON.stringify(command))
  api.denied.push('审核来源:query'); window.dispatchEvent(new Event(engineeringAuthorityEvent)); await flushPromises()
  expect(wrapper.text()).not.toContain('首次进入')
  expect(wrapper.text()).not.toContain('试制现场')
})
it('写前字段权变化不登记原键', async () => {
  await lookup(); await wrapper.get('input[aria-label="申请量 1"]').setValue('2')
  api.session.mockResolvedValue({ ...scope, fieldsWritable: false }); await click('登记预约')
  expect(localStorage.getItem(channel)).toBeNull(); expect(api.reserve).not.toHaveBeenCalled()
})
it.each(['reserve','close'])('两种写入口的确定拒绝只清同一条恢复记录，未知保留，%s', async action => {
  for (const status of [409, 503, 0]) {
    if (wrapper?.exists()) wrapper.unmount()
    localStorage.clear()
    api.read.mockResolvedValue(action === 'close' ? { ...view, receipt } : view)
    const reject = async () => { throw status ? { response: { status } } : new Error('断网') }
    api[action as 'reserve' | 'close'].mockImplementation(reject)
    await lookup()
    if (action === 'reserve') await wrapper.get('input[aria-label="申请量 1"]').setValue('2')
    await click(action === 'reserve' ? '登记预约' : '封闭后续准入')
    if (status === 409) expect(localStorage.getItem(channel)).toBeNull()
    else expect(localStorage.getItem(channel)).toContain(intent.executionRequestKey)
  }
})
it('自动恢复在前置意图读取失败后退避，重试后按原三元组查预约', async () => {
  vi.useFakeTimers()
  localStorage.setItem(channel, JSON.stringify({ key: intent.executionRequestKey, action: 'reserve' }))
  api.intent.mockRejectedValueOnce(new Error('网络未恢复')); api.read.mockResolvedValue({ ...view, receipt })
  await open(); expect(api.read).not.toHaveBeenCalled()
  await vi.advanceTimersByTimeAsync(6000); await flushPromises()
  expect(api.read).toHaveBeenCalledWith(intent); expect(wrapper.text()).toContain('预约')
})
it.each([
  { scenario: '404 清除匹配的恢复记录', status: 404, newerKey: false, clear: true },
  { scenario: '迟到的 404 保留另一标签页保存的原键', status: 404, newerKey: true, clear: false },
  { scenario: '503 保留原键', status: 503, newerKey: false, clear: false },
  { scenario: '断网保留原键', status: 0, newerKey: false, clear: false },
])('查询原预约时 $scenario', async ({ status, newerKey, clear }) => {
  const pending = JSON.stringify({ key: intent.executionRequestKey, action: 'reserve' })
  const saved = newerKey ? JSON.stringify({ key: '另一原键', action: 'reserve' }) : pending
  localStorage.setItem(channel, pending)
  let reject!: (error: unknown) => void
  api.read.mockReturnValueOnce(new Promise((_, fail) => { reject = fail }))
  await open()
  expect(api.read).toHaveBeenCalledExactlyOnceWith(intent)
  if (newerKey) localStorage.setItem(channel, saved)
  reject(status ? { response: { status } } : new Error('断网'))
  await flushPromises()
  expect(localStorage.getItem(channel)).toBe(clear ? null : saved)
  expect(wrapper.get('input[aria-label="MES 原执行键"]').element).toHaveProperty('disabled', !clear)
})
it.each(['reserve', 'close'])('另一标签页保存的新键不被本次拒绝清除，%s', async action => {
  api.read.mockResolvedValue(action === 'close' ? { ...view, receipt } : view)
  const other = JSON.stringify({ key: '另一原键', action: 'reserve' })
  api[action as 'reserve' | 'close'].mockImplementation(async () => {
    localStorage.setItem(channel, other)
    throw { response: { status: 409 } }
  })
  await lookup()
  if (action === 'reserve') await wrapper.get('input[aria-label="申请量 1"]').setValue('2')
  await click(action === 'reserve' ? '登记预约' : '封闭后续准入')
  expect(localStorage.getItem(channel)).toBe(other)
})
it('封闭被拒后继续核实先前结果未知的登记', async () => {
  const earlier = JSON.stringify({ key: intent.executionRequestKey, action: 'reserve' })
  localStorage.setItem(channel, earlier); api.close.mockRejectedValue({ response: { status: 412 } })
  await open(); await click('封闭后续准入')
  expect(localStorage.getItem(channel)).toBe(earlier)
})
it('固定请求的回执丢失后按原键恢复并逐字节继续占额', async () => {
  await lookup(); await wrapper.get('input[aria-label="申请量 1"]').setValue('2')
  api.bind.mockRejectedValueOnce(new Error('提交回执丢失')); await click('登记预约')
  expect(api.reserve).not.toHaveBeenCalled()
  expect(localStorage.getItem(channel)).toContain(intent.executionRequestKey)
  wrapper.unmount()
  const body = JSON.stringify(api.bind.mock.calls[0]![0], null, 2) + '\n'
  api.read.mockResolvedValueOnce({ ...view, binding: { inputDigest: pin.inputDigest, body } })
    .mockResolvedValue({ ...view, receipt })
  await open(); expect(wrapper.text()).toContain('已申请 2')
  await click('按原请求继续占额')
  expect(api.bind).toHaveBeenCalledTimes(1); expect(api.reserve).toHaveBeenCalledExactlyOnceWith(body)
  expect(localStorage.getItem(channel)).toBeNull()
})
it('预检响应到达前撤掉来源权限，页面丢弃响应且不固定请求', async () => {
  await lookup(); await wrapper.get('input[aria-label="申请量 1"]').setValue('2')
  let finish!: (value: unknown) => void
  api.check.mockReturnValue(new Promise(resolve => { finish = resolve }))
  await click('登记预约')
  api.denied.push('审核来源:query'); window.dispatchEvent(new Event(engineeringAuthorityEvent))
  finish({ inputDigest: pin.inputDigest, readActions: view.readActions }); await flushPromises()
  expect(localStorage.getItem(channel)).toBeNull(); expect(api.bind).not.toHaveBeenCalled()
  expect(wrapper.text()).not.toContain('首次进入')
})
