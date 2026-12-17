import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { AUTH_EPOCH, AUTH_EVENT, identityStamp } from '@/auth/identity'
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
const content = { id: 'abcd1234-0000-4000-8000-000000000002', owner: 'Main.File.Content.v1', version: '1',
  hashAlgorithm: 'SHA256', digest: 'c'.repeat(64), byteLength: 3, mediaType: 'text/plain' }
const previous = 'abcd1234-0000-4000-8000-000000000003'
const fileRefusal = { response: { status: 409, data: { message: 'FILE_CONTENT_NOT_AVAILABLE' } } }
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

async function submitCopy(action: 'adopt-copy' | 'replace-copy') {
  view = mount(View)
  await flushPromises()
  await view.get('td > button').trigger('click')
  const form = view.get('fieldset > form')
  await form.get('select').setValue(action)
  const inputs = form.findAll('input')
  if (action === 'replace-copy') await inputs[0]!.setValue(previous)
  await inputs.at(-1)!.setValue(content.id)
  http.get.mockResolvedValueOnce({ data: { contentRef: content, availability: 'AVAILABLE' } })
  await form.trigger('submit')
  await flushPromises()
  expect(http.get).toHaveBeenCalledWith('/file-content/owner-v1/' + content.id, expect.anything())
  expect(http.post).toHaveBeenCalledTimes(1)
  const body = http.post.mock.calls[0]![1]
  expect(body).toMatchObject({ action, expectedTag: task.tag, taskId: id, copy: { content } })
  if (action === 'replace-copy') expect(body.copy.replaces).toBe(previous)
  return body
}

async function remount() {
  view!.unmount()
  view = mount(View)
  await flushPromises()
}

it.each(['adopt-copy', 'replace-copy'] as const)('%s 文件暂不可用，重挂后说明原因，解除后同键同体重试一次', async action => {
  http.post.mockRejectedValueOnce(fileRefusal)
  const body = await submitCopy(action)
  const original = JSON.stringify(body)
  expect(JSON.parse(sessionStorage.getItem(storage)!)).toEqual({ stamp: identityStamp(), state: 'RETRY',
    body: JSON.parse(original), reason: 'FILE_CONTENT_NOT_AVAILABLE' })
  expect(view!.text()).toContain('文件内容暂不可用')
  await remount()
  expect(view!.text()).toContain('文件内容暂不可用')
  expect(view!.find('[data-work-recover]').exists()).toBe(false)
  expect(http.get.mock.calls.some(([path]) => path.includes('/operations/'))).toBe(false)
  expect(http.post).toHaveBeenCalledTimes(1)
  let inFlight
  http.post.mockImplementationOnce(() => {
    inFlight = JSON.parse(sessionStorage.getItem(storage)!)
    return Promise.resolve({ ...receipt(body), action, outcome: action === 'adopt-copy' ? 'COPY_ADOPTED' : 'COPY_REPLACED',
      copy: { ...body.copy, taskId: id, status: 'ACTIVE' } })
  })
  await view!.get('[data-work-retry]').trigger('click')
  await flushPromises()
  expect(inFlight).toEqual({ stamp: identityStamp(), body: JSON.parse(original), state: 'UNKNOWN' })
  expect(http.post).toHaveBeenCalledTimes(2)
  expect(http.post.mock.calls[1]![0]).toBe(http.post.mock.calls[0]![0])
  expect(JSON.stringify(http.post.mock.calls[1]![1])).toBe(original)
  expect(view!.get('output').text()).toContain(body.copy.copyId)
  expect(sessionStorage.getItem(storage)).toBeNull()
})

it('放弃已回滚的副本后清空表单，下一次采用生成新键', async () => {
  http.post.mockRejectedValueOnce(fileRefusal)
  const body = await submitCopy('replace-copy')
  await view!.get('aside button:last-child').trigger('click')
  expect(sessionStorage.getItem(storage)).toBeNull()
  expect(view!.find('fieldset > form').exists()).toBe(false)
  expect(view!.text()).not.toContain('文件内容暂不可用')
  await view!.get('td > button').trigger('click')
  const form = view!.get('fieldset > form')
  expect(form.get('select').element.value).toBe('adopt-copy')
  await form.get('input').setValue(content.id)
  http.get.mockResolvedValueOnce({ data: { contentRef: content } })
  http.post.mockRejectedValueOnce(fileRefusal)
  await form.trigger('submit')
  await flushPromises()
  expect(http.post.mock.calls[1]![1].operationId).not.toBe(body.operationId)
})

it.each([
  ['传输中断', new Error('连接中断')],
  ['异体冲突', { response: { status: 409, data: { message: 'WORK_OPERATION_CONFLICT' } } }],
  ['其他冲突', { response: { status: 409, data: { message: 'OTHER' } } }],
  ['提交未知', { response: { status: 503, data: { message: 'OPERATIONS_OUTCOME_UNKNOWN' } } }],
  ['状态码不符', { response: { status: 503, data: fileRefusal.response.data } }],
])('%s 后重挂，原键查询返回 404 或文件冲突仍不可重投或放弃', async (_, failure) => {
  http.post.mockRejectedValueOnce(failure)
  const body = await submitCopy('replace-copy')
  http.get.mockRejectedValueOnce({ response: { status: 404 } })
  await remount()
  expect(http.get).toHaveBeenLastCalledWith(expect.stringContaining('/operations/' + body.operationId))
  http.get.mockRejectedValueOnce(fileRefusal)
  await view!.get('[data-work-recover]').trigger('click')
  await flushPromises()
  expect(view!.get('aside').findAll('button')).toHaveLength(1)
  expect(view!.get('[data-work-recover]').text()).toContain('按原键查询')
  expect(JSON.parse(sessionStorage.getItem(storage)!)).toEqual({ stamp: identityStamp(), state: 'UNKNOWN', body })
  expect(http.post).toHaveBeenCalledTimes(1)
})

it('在途替换卸载后，原页面迟到的文件拒绝不能放开新页面的 UNKNOWN', async () => {
  let reject!: (error: unknown) => void
  http.post.mockImplementationOnce(() => new Promise((_resolve, fail) => { reject = fail }))
  const body = await submitCopy('replace-copy')
  const raw = sessionStorage.getItem(storage)!
  expect(JSON.parse(raw)).toEqual({ stamp: identityStamp(), state: 'UNKNOWN', body })
  http.get.mockRejectedValueOnce({ response: { status: 404 } })
  await remount()
  reject(fileRefusal)
  await flushPromises()
  expect(http.get).toHaveBeenLastCalledWith(expect.stringContaining('/operations/' + body.operationId))
  expect(sessionStorage.getItem(storage)).toBe(raw)
  expect(view!.find('[data-work-retry]').exists()).toBe(false)
  expect(view!.get('[data-work-recover]').text()).toBe('按原键查询')
  expect(http.post).toHaveBeenCalledTimes(1)
})

it('分派收到同名文件拒绝不能推断已回滚', async () => {
  http.post.mockRejectedValueOnce(fileRefusal)
  await assign()
  expect(JSON.parse(sessionStorage.getItem(storage)!).state).toBe('UNKNOWN')
  expect(view!.get('[data-work-recover]').text()).toBe('按原键查询')
  expect(view!.find('[data-work-retry]').exists()).toBe(false)
})

it('执行 ID 只按合法 UUID 值匹配，保留未领取的全零哨兵', () => {
  const base = { taskId: id, executionVersion: 0, action: 'assign', operationId: crypto.randomUUID(),
    expectedTag: task.tag, assignedTo: 'price-owner' }
  const result = receipt(base)
  expect(matchesWorkReceipt({ ...base, executionId: id.toUpperCase() },
    { ...result, task: { ...result.task, executionId: id } })).toBe(true)
  expect(matchesWorkReceipt({ ...base, executionId: task.executionId }, result)).toBe(true)
  expect(matchesWorkReceipt({ ...base, executionId: id }, result)).toBe(false)
})

it('执行 ID 单缺、双缺、空值、同为非法格式或继承字段都不能匹配', () => {
  const base = { taskId: id, executionVersion: 0, action: 'assign', operationId: crypto.randomUUID(),
    expectedTag: task.tag, assignedTo: 'price-owner' }
  const body = { ...base, executionId: task.executionId }
  const result = receipt(body)
  const missing = { ...result, task: { ...result.task } as Partial<typeof result.task> }
  delete missing.task.executionId
  expect(matchesWorkReceipt(base, result)).toBe(false)
  expect(matchesWorkReceipt(body, missing)).toBe(false)
  expect(matchesWorkReceipt(base, missing)).toBe(false)
  expect(matchesWorkReceipt(Object.assign(Object.create({ executionId: task.executionId }), base), result)).toBe(false)
  for (const executionId of ['', ' ', null, undefined, 'wrong', id.replaceAll('-', ''), 42]) {
    expect(matchesWorkReceipt({ ...body, executionId }, { ...result, task: { ...task, executionId, assignedTo: body.assignedTo } })).toBe(false)
  }
})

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
