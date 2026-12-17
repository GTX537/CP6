import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import View from './MobileWork.vue'
import { matchesWorkReceipt } from './mobileWork'

const http = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }))
vi.mock('@/api/http', () => ({ default: http }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => true }) }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))

const id = 'deadbeef-0000-4000-8000-000000000001'
const task = { id, tag: 'MW3:' + id + ':1:' + 'a'.repeat(32), status: 'PENDING', source: { kind: 'MOVE', warehouseCd: 'W1' },
  executionVersion: 0, executionId: '00000000-0000-0000-0000-000000000000' }
const storage = 'cp6.mobile.work.v3'
let view: ReturnType<typeof mount> | undefined
beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  http.post.mockReset()
  http.get.mockReset().mockResolvedValue([task])
})
afterEach(() => view?.unmount())

async function assign() {
  view = mount(View)
  await flushPromises()
  await view.get('[data-work-assignee]').setValue('price-owner')
  await view.get('[data-work-assign]').trigger('click')
  await flushPromises()
}

function receipt(body: any) {
  return { action: 'assign', operationId: body.operationId.toUpperCase(), expectedTag: body.expectedTag,
    outcome: 'RECORDED', task: { ...task, id: id.toUpperCase(), assignedTo: body.assignedTo, tag: 'MW3:' + id + ':2:' + 'b'.repeat(32) } }
}

it('发出前保存原意图，未收到响应就重挂时只能查原键，丢弃旧页面的迟到结果', async () => {
  let finish!: (result: unknown) => void
  http.post.mockImplementationOnce((_path, body) => {
    expect(JSON.parse(sessionStorage.getItem(storage)!)).toMatchObject({ body, state: 'UNKNOWN' })
    return new Promise(resolve => { finish = resolve })
  })
  await assign()
  const body = http.post.mock.calls[0]![1]
  view!.unmount()
  http.get.mockRejectedValueOnce({ response: { status: 404 } })
  view = mount(View)
  await flushPromises()
  expect(http.get).toHaveBeenCalledWith(expect.stringContaining('/operations/' + body.operationId))
  finish(receipt(body))
  await flushPromises()
  expect(sessionStorage.getItem(storage)).toBeTruthy()
  expect(http.post).toHaveBeenCalledTimes(1)
  http.get.mockResolvedValueOnce(receipt(body))
  await view.get('[data-work-recover]').trigger('click')
  await flushPromises()
  expect(sessionStorage.getItem(storage)).toBeNull()
  expect(http.post).toHaveBeenCalledTimes(1)
})

it.each([[409, 'WORK_PAUSED'], [503, 'TECHNICAL_RETRY']])('确认回滚后允许同键同体重试 %s', async (status, message) => {
  http.post.mockRejectedValueOnce({ response: { status, data: { message } } })
  await assign()
  const body = http.post.mock.calls[0]![1]
  http.post.mockResolvedValueOnce(receipt(body))
  await view!.get('[data-work-retry]').trigger('click')
  await flushPromises()
  expect(http.post.mock.calls[1]![1]).toEqual(body)
  expect(sessionStorage.getItem(storage)).toBeNull()
})

it('异体冲突不会重投，身份切换即清除旧响应和恢复材料', async () => {
  http.post.mockRejectedValueOnce({ response: { status: 409, data: { message: 'WORK_OPERATION_CONFLICT' } } })
  await assign()
  expect(view!.find('[data-work-retry]').exists()).toBe(false)
  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(sessionStorage.getItem(storage)).toBeNull()
  expect(http.post).toHaveBeenCalledTimes(1)
})

it('原键、动作、任务、强标签和领取对象逐字段比较，单侧或两侧同缺都拒绝', () => {
  const body = { taskId: id, executionVersion: 0, executionId: task.executionId, action: 'assign', operationId: crypto.randomUUID(), expectedTag: task.tag, assignedTo: 'price-owner' }
  expect(matchesWorkReceipt(body, receipt(body))).toBe(true)
  for (const invalid of [undefined, null, '', 'different']) {
    for (const field of ['action', 'operationId', 'expectedTag']) {
      const bad = { ...receipt(body), [field]: invalid }
      expect(matchesWorkReceipt(body, bad)).toBe(false)
      expect(matchesWorkReceipt({ ...body, [field]: invalid }, bad)).toBe(false)
    }
    expect(matchesWorkReceipt(body, { ...receipt(body), task: { ...receipt(body).task, id: invalid } })).toBe(false)
  }
})

it('副本只接受准确 FILE 引用，单侧或双侧缺字段、错误 Owner 均拒绝', async () => {
  const { matchesFile } = await import('./mobileWork')
  const file = { id, owner: 'Main.File.Content.v1', version: '1', hashAlgorithm: 'SHA256', digest: 'a'.repeat(64), byteLength: 1, mediaType: 'text/plain' }
  expect(matchesFile(file, { ...file, id: id.toUpperCase() })).toBe(true)
  for (const key of Object.keys(file)) {
    const absent: Record<string, unknown> = { ...file }
    delete absent[key]
    expect(matchesFile(absent, absent)).toBe(false)
    expect(matchesFile(file, absent)).toBe(false)
    for (const bad of ['', null, undefined, NaN]) {
      const other = { ...file, [key]: bad }
      expect(matchesFile(other, other)).toBe(false)
      expect(matchesFile(other, file)).toBe(false)
    }
  }
  const wrong = { ...file, owner: 'wrong' }
  expect(matchesFile(wrong, wrong)).toBe(false)
})

it('网关已领取时暂停确认未写入，不能把暂停键当成待查的打印键', async () => {
  http.get.mockResolvedValue([{ ...task, status: 'IN_PROGRESS', print: { jobNo: 'J1', physical: 'UNPROVEN', gateway: 'UNKNOWN' } }])
  http.post.mockRejectedValueOnce({ response: { status: 409, data: { message: 'WORK_QUERY_ORIGINAL_ONLY' } } })
  view = mount(View)
  await flushPromises()
  await view.get('[aria-label="暂停原因"]').setValue('交班')
  await view.get('td form').trigger('submit')
  await flushPromises()
  expect(http.post).toHaveBeenCalledTimes(1)
  expect(sessionStorage.getItem(storage)).toBeNull()
  expect(view.text()).toContain('原打印作业')
  expect(view.find('[data-work-recover]').exists()).toBe(false)
})
