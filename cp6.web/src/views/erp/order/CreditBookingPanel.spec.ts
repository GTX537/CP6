import { afterEach, expect, it, vi } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import { identityStamp } from '@/auth/identity'
import { matchReceipt, sameCreditRef, type CreditIntent } from '@/api/fin/creditBooking'
import CreditBookingPanel from './CreditBookingPanel.vue'

const http = vi.hoisted(() => ({ post: vi.fn(), get: vi.fn() }))
vi.mock('@/api/http', () => ({ default: http }))
const order = crypto.randomUUID(), context = crypto.randomUUID(), id = crypto.randomUUID()
const reference = { owner: 'FIN-CREDIT', type: 'CreditEvaluation', id, version: '1', purpose: 'CREDIT_EVALUATION', digest: 'a'.repeat(64) }
const route = '/api/fin/credit/v1/reservations'
const key = 'cp6.credit.pending.v1'
const intent = (): CreditIntent => ({
  stamp: identityStamp(), command: crypto.randomUUID(), context, order, number: 'SIM-1', action: 'ORDER_CONFIRM',
  route, body: '', tag: null, retry: false,
})
let view: VueWrapper | undefined
afterEach(() => {
  view?.unmount()
  view = undefined
  sessionStorage.clear()
  localStorage.clear()
  vi.clearAllMocks()
})

it('信用引用两侧同缺、单侧缺、空串、错 Owner 均拒绝，UUID 按值比较', () => {
  for (const field of Object.keys(reference)) {
    const missing: Record<string, unknown> = { ...reference }
    delete missing[field]
    expect(sameCreditRef(missing, missing)).toBe(false)
    expect(sameCreditRef(missing, reference)).toBe(false)
    expect(sameCreditRef(reference, { ...reference, [field]: '' })).toBe(false)
    expect(sameCreditRef({ ...reference, [field]: null }, reference)).toBe(false)
  }
  expect(sameCreditRef(reference, { ...reference, owner: 'Sales' })).toBe(false)
  expect(sameCreditRef(reference, { ...reference, id: id.toUpperCase() })).toBe(true)
  expect(matchReceipt({}, {})).toBe(false)
})

function open() {
  const pinia = createPinia()
  usePermissionStore(pinia).applyCurrent(['fin-cost:query', 'fin-cost:credit-exposure-read', 'fin-cost:credit-result-read',
    'fin-cost:credit-evaluate', 'fin-cost:credit-reserve'])
  view = mount(CreditBookingPanel, {
    props: { number: 'SIM-1', draftRevision: 1 },
    global: { plugins: [pinia, createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': {} } })] },
  })
  return view
}

it('重试发出前先保存未知状态，卸载重挂只能查原键，迟到请求无效', async () => {
  const saved = intent()
  saved.retry = true
  saved.body = JSON.stringify({ commandId: saved.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  sessionStorage.setItem(key, JSON.stringify(saved))
  let resolve!: (value: unknown) => void
  http.post.mockImplementationOnce(() => {
    expect(JSON.parse(sessionStorage.getItem(key)!).retry).toBe(false)
    return new Promise(done => { resolve = done })
  })
  const first = open()
  await first.get('[data-credit="retry"]').trigger('click')
  await flushPromises()
  expect(http.post).toHaveBeenCalledTimes(1)
  first.unmount()
  const second = open()
  expect(second.find('[data-credit="retry"]').exists()).toBe(false)
  http.get.mockRejectedValueOnce({ response: { status: 404 } })
  await second.get('[data-credit="recover"]').trigger('click')
  await flushPromises()
  expect(http.get.mock.calls[0]?.[0]).toContain(saved.command)
  resolve({})
  await flushPromises()
  expect(http.post).toHaveBeenCalledTimes(1)
  expect(JSON.parse(sessionStorage.getItem(key)!).body).toBe(saved.body)
  expect(second.text()).toContain('待确认')
})

it('切换身份后不显示上一身份的原键', () => {
  sessionStorage.setItem(key, JSON.stringify({ ...intent(), stamp: 'previous' }))
  expect(open().find('[data-credit="recover"]').exists()).toBe(false)
  expect(sessionStorage.getItem(key)).toBeNull()
})

it('明确回滚可以同键同体重试，真实异体冲突仅可核原键', async () => {
  const saved = intent()
  saved.retry = true
  saved.body = JSON.stringify({ commandId: saved.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  sessionStorage.setItem(key, JSON.stringify(saved))
  http.post.mockRejectedValueOnce({ response: { status: 503, data: { code: 'TECHNICAL_RETRY' } } })
    .mockRejectedValueOnce({ response: { status: 409, data: { code: 'COMMAND_KEY_REUSED' } } })
  const form = open()
  await form.get('[data-credit="retry"]').trigger('click')
  await flushPromises()
  expect(form.text()).toContain('事务已回滚')
  expect(JSON.parse(sessionStorage.getItem(key)!).retry).toBe(true)
  await form.get('[data-credit="retry"]').trigger('click')
  await flushPromises()
  expect(http.post.mock.calls.map(call => call[1])).toEqual([saved.body, saved.body])
  expect(form.find('[data-credit="retry"]').exists()).toBe(false)
  expect(form.get('[data-credit="recover"]').text()).toContain('查询原结果')
  expect(JSON.parse(sessionStorage.getItem(key)!).command).toBe(saved.command)
})

it('临时暂停不写终态，确认回滚后改稿放弃旧键', async () => {
  const saved = intent()
  saved.retry = true
  saved.body = JSON.stringify({ commandId: saved.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  sessionStorage.setItem(key, JSON.stringify(saved))
  http.post.mockRejectedValueOnce({ response: { status: 409, data: { code: 'CREDIT_WRITER_INACTIVE' } } })
  const form = open()
  await form.get('[data-credit="retry"]').trigger('click')
  await flushPromises()
  expect(form.text()).toContain('尚未启用')
  expect(JSON.parse(sessionStorage.getItem(key)!).retry).toBe(true)
  await form.findAll('button').find(button => button.text().includes('改稿'))!.trigger('click')
  expect(sessionStorage.getItem(key)).toBeNull()
})

it('旧对象的写请求迟到时保留原键，页面不应用旧响应', async () => {
  const saved = intent()
  saved.retry = true
  saved.body = JSON.stringify({ commandId: saved.command, evaluationRef: reference, exceptionId: null, supersedes: null })
  sessionStorage.setItem(key, JSON.stringify(saved))
  let reject!: (e: unknown) => void
  http.post.mockImplementationOnce(() => new Promise((_, fail) => { reject = fail }))
  const form = open()
  await form.get('[data-credit="retry"]').trigger('click')
  await form.setProps({ number: 'SIM-2', draftRevision: 2 })
  reject({ response: { status: 412, data: { code: 'ORDER_CHANGED' } } })
  await flushPromises()
  expect(form.text()).not.toContain('依据已变化')
  expect(form.find('[data-credit="recover"]').exists()).toBe(true)
  expect(JSON.parse(sessionStorage.getItem(key)!).command).toBe(saved.command)
})

it('无选项读权时不显示订单入口，保留原结果读权可继续恢复', async () => {
  const form = open()
  expect(form.text()).not.toContain('读取信用选项')
  usePermissionStore().applyCurrent(['fin-cost:query', 'fin-cost:credit-exposure-read', 'fin-cost:credit-result-read',
    'fin-cost:credit-options-read'])
  await flushPromises()
  expect(form.text()).toContain('读取信用选项')
  usePermissionStore().applyCurrent(['fin-cost:query', 'fin-cost:credit-exposure-read', 'fin-cost:credit-result-read'])
  await flushPromises()
  expect(form.text()).not.toContain('读取信用选项')
})
