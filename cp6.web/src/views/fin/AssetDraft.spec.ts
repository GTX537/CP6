// @vitest-environment jsdom
import { createApp, nextTick, type App } from 'vue'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import AssetCardView from './AssetCardView.vue'
import AssetCategoryView from './AssetCategoryView.vue'

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), stamp: 'sim' }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/api/fin/fin', () => ({ glAccountApi: { list: async () => ({ data: [] }) } }))
vi.mock('element-plus', () => ({ ElMessage: {}, ElMessageBox: {} }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'asset-auth', identityStamp: () => api.stamp }))

const first = 'aaaabcd1-ab56-44e9-a7bb-df52dbb3efc1'
const second = 'bbbbcde2-ab56-44e9-a7bb-df52dbb3efc2'
const scope = { tenantId: first, environmentId: second, legalEntityKey: 'SIM', ledgerKey: 'ONE', mode: 'REAL' }
const rejected = (issues: string[], code = 422) => ({
  code, issues, canPublish: false, canActivate: false, isExecutionPermit: false,
})
let app: App
let host: HTMLDivElement
beforeEach(() => {
  vi.resetAllMocks()
  host = document.createElement('div')
  document.body.appendChild(host)
  api.get.mockImplementation(async (url: string) => url.endsWith('/options')
    ? { choices: [{ contextToken: first, scope }, { contextToken: second, scope: { ...scope, ledgerKey: 'TWO' } }] }
    : { data: url.endsWith('category') ? [first, second].map(id => ({ id: id.toUpperCase(), code: id, name: '设备', defaultSalvageRate: 0.1 })) : [] })
  api.post.mockResolvedValue(rejected(['RECOGNITION_REQUIRED']))
})
afterEach(() => { app.unmount(); host.remove() })

function button(name: string) {
  const item = host.querySelector<HTMLButtonElement>(`[data-asset="${name}"]`)
  expect(item, name).toBeTruthy()
  return item!
}
async function set(name: string, value: string) {
  const input = host.querySelector<HTMLInputElement | HTMLSelectElement>(`[name="${name}"]`)!
  input.value = value
  input.dispatchEvent(new Event(input.tagName === 'SELECT' ? 'change' : 'input', { bubbles: true }))
  await nextTick()
}
async function open(category = false) {
  app = createApp(category ? AssetCategoryView : AssetCardView)
  app.component('ElTable', { render: () => null })
  app.config.warnHandler = () => {}
  app.directive('permission', {})
  app.directive('loading', {})
  app.mount(host)
  button('open').click()
  await vi.waitFor(() => expect(host.querySelectorAll('[name="book"] option')).toHaveLength(3))
  await set('book', first)
  await set('category', first)
}
it('卡片独立预检保留金额文本、显式零和明确继承，缺认可不可激活', async () => {
  await open()
  await set('originalValue', '99999999999999999999.00000001')
  await set('salvageMode', 'RATE')
  await set('salvage', '0')
  button('check').click()
  await vi.waitFor(() => expect(host.textContent).toContain('缺少认可事实或无新账务政策'))
  expect(host.textContent).toContain('不可激活')
  expect(api.post.mock.calls[0]![1]).toMatchObject({ categoryId: first, scope, salvageMode: 'RATE', salvageRate: '0',
    originalValue: '99999999999999999999.00000001' })
  await set('salvageMode', 'INHERIT')
  button('check').click()
  expect(api.post.mock.calls[1]![1].salvageRate).toBeUndefined()
  expect(api.post.mock.calls[1]![1].salvageMode).toBe('INHERIT')
  expect(api.post.mock.calls.map(call => call[0])).toEqual(Array(2).fill('/fin/asset-draft/v1/card/precheck'))
})
it('类别只预检，核对版本后提示环和不可发布，旧头不自动重试', async () => {
  await open(true)
  await set('parent', first)
  api.post.mockResolvedValueOnce({ ...rejected(['HEAD_REQUIRED'], 428), currentHead: 'observed' })
    .mockResolvedValueOnce(rejected(['PARENT_CYCLE'])).mockResolvedValueOnce(rejected(['HEAD_STALE'], 412))
  button('check').click()
  await vi.waitFor(() => expect(host.textContent).toContain('父链成环'))
  expect(host.textContent).toContain('不可发布')
  expect(api.post.mock.calls[1]!.slice(0, 2)).toEqual(['/fin/asset-draft/v1/category/precheck',
    expect.objectContaining({ expectedHead: 'observed', id: first, parentId: first })])
  button('check').click()
  await vi.waitFor(() => expect(host.textContent).toContain('版本已变化'))
  expect(api.post).toHaveBeenCalledTimes(3)
})
it.each(['book', 'category', 'close', 'identity', 'edit', 'unmount'])('迟到的成功和失败不可越过 %s 切换', async change => {
  await open()
  let finish!: (result: unknown) => void
  api.post.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  button('check').click()
  if (change === 'book' || change === 'category') await set(change, second)
  if (change === 'edit') await set('originalValue', '90')
  if (change === 'close') button('close').click()
  if (change === 'identity') { api.stamp += 'x'; window.dispatchEvent(new Event('asset-auth')) }
  if (change === 'unmount') { app.unmount(); await open() }
  finish({ ...rejected(['HEAD_REQUIRED'], 428), currentHead: 'old' })
  await nextTick()
  await nextTick()
  expect(api.post).toHaveBeenCalledTimes(1)
  expect(host.textContent).not.toContain('缺少认可事实或无新账务政策')
})
it('切换类别后旧失败不覆盖新诊断，暂时拒绝可重新预检', async () => {
  await open()
  let fail!: () => void
  api.post.mockImplementationOnce(() => new Promise((_, reject) => { fail = () => reject(new Error()) }))
    .mockResolvedValueOnce(rejected(['TEMPORARY'], 409)).mockResolvedValueOnce(rejected(['LAST_PERIOD_REQUIRED']))
  button('check').click()
  await set('category', second)
  button('check').click()
  await vi.waitFor(() => expect(host.textContent).toContain('请重新预检'))
  button('check').click()
  await vi.waitFor(() => expect(host.textContent).toContain('缺少最后履行期'))
  fail()
  await nextTick()
  expect(host.textContent).toContain('缺少最后履行期')
  expect(host.textContent).not.toContain('预检请求失败')
})

const centerId = 'fc951181-4636-4e07-9189-84dce018c992'

it('撤权后重新预检不保留上一次可见的成本中心', async () => {
  await open()
  api.post.mockResolvedValueOnce({ ...rejected(['RECOGNITION_REQUIRED']), observedCenterId: centerId })
    .mockRejectedValueOnce({ response: { status: 404 } })
  button('check').click()
  await vi.waitFor(() => expect(host.textContent).toContain(centerId))
  button('check').click()
  await vi.waitFor(() => expect(host.textContent).toContain('对象不存在或不可见'))
  expect(host.textContent).not.toContain(centerId)
  expect(host.textContent).not.toContain('当日观察到的成本中心')
})

it('换账套后丢弃携带成本中心的迟到二次预检结果', async () => {
  await open()
  let finish!: (result: unknown) => void
  api.post.mockResolvedValueOnce({ ...rejected(['HEAD_REQUIRED'], 428), currentHead: 'observed' })
    .mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    .mockResolvedValueOnce(rejected(['MACHINE_INTERVAL_CONFLICT']))
  button('check').click()
  await vi.waitFor(() => expect(api.post).toHaveBeenCalledTimes(2))
  await set('book', second)
  await set('category', first)
  button('check').click()
  await vi.waitFor(() => expect(host.textContent).toContain('同一机器对应多个有效成本中心'))
  finish({ ...rejected(['RECOGNITION_REQUIRED']), observedCenterId: centerId })
  await nextTick()
  await nextTick()
  expect(host.textContent).not.toContain(centerId)
  expect(host.textContent).toContain('同一机器对应多个有效成本中心')
})
