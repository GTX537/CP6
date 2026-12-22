import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import TelemetryPanel from './TelemetryPanel.vue'
import { matchesReceipt, type Attempt, type Sensor } from './telemetry'

const mock = vi.hoisted(() => ({ stamp: '隔离主体', list: vi.fn(), history: vi.fn(), decide: vi.fn(), result: vi.fn() }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => mock.stamp, AUTH_EVENT: 'fixture-auth' }))
vi.mock('@/i18n/tOr', () => ({ useTOr: () => (_: string, value: string) => value }))
vi.mock('@/api/http', () => ({ default: { get: vi.fn(), post: vi.fn() } }))
vi.mock('./telemetry', async importOriginal => ({
  ...await importOriginal<typeof import('./telemetry')>(), telemetry: mock,
}))

const a = 'aaaaaaaa-0000-4000-8000-000000000001'
const b = 'bbbbbbbb-0000-4000-8000-000000000002'
const alarmId = 'cccccccc-0000-4000-8000-000000000003'
const trigger = 'dddddddd-0000-4000-8000-000000000004'
const policy = { policyId: 'fixture', revision: '1', severity: 'HIGH', low: '2', high: '8', unit: 'C' }
function sensor(stream = a, name = '隔离温度计'): Sensor {
  return { stream, sensor: name, mode: 'REAL', site: 'SITE', warehouse: 'W1', location: 'A1', unit: 'C',
    origin: '模拟来源', count: 1, knowledge: 'ACTIVE', quality: 'VALID', canAck: true, canRecover: true, canClose: false,
    current: { stream, mode: 'REAL', sensor: name, value: '0', readAt: '2026-01-02T00:00:00Z', receivedAt: '2026-01-02T00:00:01Z', unit: 'C' },
    policy, alarms: [{ alarmId, stream, mode: 'REAL', workflow: 'NEW', signal: 'ACTIVE',
      tag: `"IOT1:${stream}:${alarmId}:1"`, triggerReading: trigger, policy }] } as Sensor
}
const intent: Attempt = { stream: a, alarmId, operationId: b, tag: `"IOT1:${a}:${alarmId}:1"`, reason: '隔离确认',
  action: 'ACK', mode: 'REAL', policyId: 'fixture', policyRevision: '1', triggerReading: trigger, signal: 'ACTIVE' }
function receipt(input: Attempt) {
  return { ...input, state: 'COMMITTED', workflow: 'ACKNOWLEDGED', actor: a, recordedAt: '2026-01-02T00:00:00Z',
    resultTag: `"IOT1:${a}:${alarmId}:2"` }
}
let wrapper: VueWrapper
function render() { wrapper = mount(TelemetryPanel, { props: { mode: 'REAL' } }); return flushPromises() }
function pending<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>(done => { resolve = done })
  return { promise, resolve }
}
async function ack() {
  await wrapper.get('[data-action="ack"]').trigger('click')
  await wrapper.get('textarea').setValue('隔离确认')
  await wrapper.get('form').trigger('submit')
  await flushPromises()
}

describe('登记遥测', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    sessionStorage.clear()
    mock.stamp = '隔离主体'
    for (const fn of [mock.list, mock.history, mock.result, mock.decide]) fn.mockReset()
    mock.list.mockResolvedValue([sensor(), sensor(b, '另一传感器')])
  })
  afterEach(() => { wrapper?.unmount(); vi.useRealTimers() })

  it('同缺、单侧缺、错误动作、对象、版本和终态均拒绝，UUID 按值比较', () => {
    expect(matchesReceipt(intent, { ...receipt(intent), alarmId: alarmId.toUpperCase() })).toBe(true)
    for (const field of Object.keys(intent)) {
      const missing = { ...intent, [field]: undefined }
      expect(matchesReceipt(missing, receipt(missing))).toBe(false)
      for (const value of [null, '', undefined, NaN]) {
        expect(matchesReceipt(intent, { ...receipt(intent), [field]: value })).toBe(false)
      }
    }
    for (const invalid of [{ resultTag: intent.tag }, { workflow: 'CLOSED' }, { mode: 'SIMULATION' },
      { stream: b }, { policyRevision: '2' }, { action: 'CLOSE' }, { state: 'UNKNOWN' }, { actor: null }])
      expect(matchesReceipt(intent, { ...receipt(intent), ...invalid })).toBe(false)
  })

  it('在途刷新只查原键，空结果不重投，原结果成功不重复提交', async () => {
    const post = pending<unknown>()
    mock.decide.mockReturnValue(post.promise)
    await render()
    await ack()
    const sent = mock.decide.mock.calls[0]![0] as Attempt
    expect(sessionStorage.getItem('cp6.telemetry.v1')).toContain(sent.operationId)
    wrapper.unmount()
    mock.result.mockRejectedValueOnce({ response: { status: 404 } })
    await render()
    expect(wrapper.find('[data-action="ack"]').exists()).toBe(false)
    expect(mock.result).toHaveBeenCalledTimes(1)
    mock.result.mockResolvedValue(receipt(sent))
    await wrapper.get('[data-action="recover"]').trigger('click')
    await flushPromises()
    expect(mock.decide).toHaveBeenCalledTimes(1)
    expect(sessionStorage.getItem('cp6.telemetry.v1')).toBeNull()
    const sensors = wrapper.findAll('article')
    expect(sensors[0]!.find('[data-action="ack"]').exists()).toBe(false)
    expect(sensors[1]!.find('[data-action="ack"]').exists()).toBe(true)
    post.resolve(receipt(sent))
    await flushPromises()
    expect(mock.decide).toHaveBeenCalledTimes(1)
  })

  it('确定回滚同体同键，改稿换键，写前冲突可刷新，换身份清理', async () => {
    mock.decide.mockRejectedValue({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    await render()
    await ack()
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mock.decide.mock.calls[1]![0]).toEqual(mock.decide.mock.calls[0]![0])
    await wrapper.get('textarea').setValue('隔离改稿')
    mock.decide.mockRejectedValueOnce({ response: { status: 409, data: { message: 'TELEMETRY_ACTION_UNAVAILABLE' } } })
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mock.decide.mock.calls[2]![0].operationId).not.toBe(mock.decide.mock.calls[0]![0].operationId)
    expect(wrapper.text()).toContain('刷新')
    expect(mock.result).not.toHaveBeenCalled()
    mock.stamp = '主体二'
    window.dispatchEvent(new Event('fixture-auth'))
    await flushPromises()
    expect(wrapper.find('textarea').exists()).toBe(false)
    expect(sessionStorage.getItem('cp6.telemetry.v1')).toBeNull()
  })

  it('取消与切换对象作废草稿，异模式响应不可用，迟返不能覆盖新模式', async () => {
    await render()
    await wrapper.findAll('[data-action="ack"]')[0]!.trigger('click')
    await wrapper.get('textarea').setValue('未发送原因')
    await wrapper.get('form [type="button"]').trigger('click')
    expect(wrapper.find('textarea').exists()).toBe(false)
    await wrapper.findAll('[data-action="ack"]')[0]!.trigger('click')
    await wrapper.get('textarea').setValue('原对象')
    await wrapper.findAll('[data-action="ack"]')[1]!.trigger('click')
    expect((wrapper.get('textarea').element as HTMLTextAreaElement).value).toBe('')
    const old = pending<unknown>()
    mock.list.mockReturnValueOnce(old.promise)
    await wrapper.get('[data-action="refresh"]').trigger('click')
    await wrapper.setProps({ mode: 'SIMULATION' })
    await flushPromises()
    old.resolve([sensor(a, '原对象')])
    await flushPromises()
    expect(wrapper.text()).toContain('STALE')
    expect(wrapper.text()).not.toContain('原对象')
    expect(wrapper.find('textarea').exists()).toBe(false)
    expect(mock.decide).not.toHaveBeenCalled()
  })

  it('历史切换、过期轮询、失联和卸载不会串数据或重复计时', async () => {
    const old = pending<unknown>(), poll = pending<unknown>()
    mock.history.mockReturnValueOnce(old.promise).mockResolvedValueOnce({ stream: b, mode: 'REAL', cut: b, items: [], total: 0 })
    await render()
    expect(wrapper.text()).toContain('0 C')
    await wrapper.findAll('[data-action="history"]')[0]!.trigger('click')
    await wrapper.findAll('[data-action="history"]')[1]!.trigger('click')
    old.resolve({ stream: a, mode: 'REAL', cut: a, total: 1, items: [{ eventId: '迟到历史', policy }] })
    await flushPromises()
    expect(wrapper.text()).not.toContain('迟到历史')
    mock.list.mockReturnValueOnce(poll.promise).mockResolvedValueOnce([sensor(b, '新快照')])
    await vi.advanceTimersByTimeAsync(30000)
    await wrapper.get('[data-action="refresh"]').trigger('click')
    await flushPromises()
    poll.resolve([sensor(a, '过期快照')])
    await flushPromises()
    expect(wrapper.text()).toContain('新快照')
    expect(wrapper.text()).not.toContain('过期快照')
    mock.list.mockRejectedValueOnce(new Error('模拟断连'))
    await vi.advanceTimersByTimeAsync(30000)
    await flushPromises()
    expect(wrapper.text()).toContain('STALE')
    expect(wrapper.text()).toContain('新快照')
    expect(wrapper.find('[data-action="ack"]').exists()).toBe(false)
    wrapper.unmount()
    expect(vi.getTimerCount()).toBe(0)
  })
})
