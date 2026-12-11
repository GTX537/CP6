import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { AUTH_EVENT } from '@/auth/identity'
import type { IqcTask } from '@/api/wms/iqcPurchase'
import { readIqcAttempt } from './iqcPurchaseRecovery'
import Workbench from './IqcPurchaseWorkbench.vue'

const mocks = vi.hoisted(() => ({
  identity: '隔离身份 A',
  api: { sites: vi.fn(), discover: vi.fn(), candidate: vi.fn(), task: vi.fn(), result: vi.fn(), send: vi.fn() },
}))

vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'simulated-iqc-identity', identityStamp: () => mocks.identity }))
vi.mock('@/api/wms/iqcPurchase', () => ({
  iqcPaths: { REGISTER: 'tasks', START: 'start', CANCEL: 'cancellations', ASSIGN: 'assignments' },
  iqcPurchase: mocks.api,
}))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (_: string, fallback: string) => fallback }) }))

const taskId = '10000000-0000-0000-0000-000000000001'
const secondId = '10000000-0000-0000-0000-000000000002'
const receiptId = '20000000-0000-0000-0000-000000000001'
const partId = '30000000-0000-0000-0000-000000000001'
const digest = 'a'.repeat(64)
const taskView = (id = taskId, state: IqcTask['executionState'] = 'ASSIGNED', revision = 2) => ({
  id, receiptId, partId, quantity: '40', unit: { id: 'EA' }, revision, etag: '"隔离任务强标签"',
  executionState: state, assignee: '40000000-0000-0000-0000-000000000001',
  program: { requirements: [] }, submission: null,
  snapshot: { state: 'INCOMPLETE', digest, verifiedSlots: 0, totalSlots: 40, slotEntries: [] },
})

let view: VueWrapper | undefined
function render() {
  view = mount(Workbench, {
    global: {
      directives: { loading: {} },
      stubs: {
        ElAlert: { props: ['title'], template: '<p>{{ title }}</p>' },
        ElButton: { props: ['disabled', 'nativeType'], template: '<button :type="nativeType || \'button\'" :disabled="disabled"><slot /></button>' },
        ElInput: { props: ['modelValue', 'disabled'], emits: ['update:modelValue'],
          template: '<input :disabled="disabled" :value="modelValue" @input="$emit(\'update:modelValue\', $event.target.value)" />' },
        ElTag: { template: '<span><slot /></span>' },
        ElOption: true, ElSelect: true, ElTable: true,
      },
    },
  })
  return view
}

function button(wrapper: VueWrapper, label: string) {
  const found = wrapper.findAll('button').find(control => control.text() === label)
  if (!found) throw new Error(`未找到按钮 ${label}`)
  return found
}

async function open(wrapper: VueWrapper, id: string) {
  await wrapper.get('form input').setValue(id)
  await wrapper.get('form').trigger('submit')
  await flushPromises()
}

describe('采购来料执行工作台', () => {
  beforeEach(() => {
    sessionStorage.clear()
    mocks.identity = '隔离身份 A'
    for (const mock of Object.values(mocks.api)) mock.mockReset()
    mocks.api.sites.mockResolvedValue([])
  })
  afterEach(() => { view?.unmount(); view = undefined })

  it('确认回滚后按原键重试，只有确认改稿才使用新键', async () => {
    mocks.api.task.mockResolvedValue(taskView())
    mocks.api.send.mockRejectedValue({ response: { status: 503, data: { code: 'TECHNICAL_RETRY' } } })
    const wrapper = render()
    await flushPromises()
    await open(wrapper, taskId)
    await button(wrapper, '开始执行').trigger('click')
    await wrapper.get('form input').setValue('原执行说明')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    const first = readIqcAttempt()
    expect(first?.body).toBe('{"expectedTaskRevision":2,"reason":"原执行说明"}')
    await button(wrapper, '按原键重试').trigger('click')
    await flushPromises()
    expect(mocks.api.send.mock.calls[1]).toEqual(mocks.api.send.mock.calls[0])
    await button(wrapper, '修改后重新提交').trigger('click')
    expect(readIqcAttempt()).toBeNull()
    await wrapper.get('form input').setValue('正确执行说明')
    mocks.api.send.mockImplementationOnce((action: string, _: string, id: string) => ({
      action, taskId, requestKey: id, receiptId, partId, state: 'IN_PROGRESS', revision: 3, observationSnapshotRef: digest,
    }))
    mocks.api.task.mockResolvedValueOnce(taskView(taskId, 'IN_PROGRESS', 3))
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(mocks.api.send.mock.calls[2]![2]).not.toBe(first?.key)
    expect(readIqcAttempt()).toBeNull()
    expect(wrapper.text()).toContain('执行中')
  })

  it('迟到的历史和原键回执无法应用到新对象或新身份', async () => {
    let acceptFirst!: (value: unknown) => void
    mocks.api.task.mockReturnValueOnce(new Promise(resolve => { acceptFirst = resolve }))
      .mockResolvedValueOnce(taskView(secondId, 'ASSIGNED'))
    const wrapper = render()
    await flushPromises()
    await open(wrapper, taskId)
    await open(wrapper, secondId)
    acceptFirst(taskView(taskId, 'CANCELLED'))
    await flushPromises()
    expect(wrapper.text()).toContain('已分派')
    expect(wrapper.text()).not.toContain('执行已取消')
    mocks.api.send.mockRejectedValueOnce({ response: { status: 503, data: { code: 'IQC_OUTCOME_UNKNOWN' } } })
    await button(wrapper, '开始执行').trigger('click')
    await wrapper.get('form input').setValue('执行说明')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    const attempt = readIqcAttempt()
    expect(attempt?.taskId).toBe(secondId)
    let acceptOriginal!: (value: unknown) => void
    mocks.api.result.mockReturnValueOnce(new Promise(resolve => { acceptOriginal = resolve }))
    await button(wrapper, '查询原结果').trigger('click')
    mocks.identity = '隔离身份 B'
    window.dispatchEvent(new Event(AUTH_EVENT))
    acceptOriginal({ action: 'START', taskId: secondId, requestKey: attempt?.key, receiptId, partId, state: 'IN_PROGRESS',
      revision: 3, observationSnapshotRef: digest })
    await flushPromises()
    expect(readIqcAttempt()).toBeNull()
    expect(mocks.api.task).toHaveBeenCalledTimes(2)
    expect(mocks.api.send).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).toContain('历史任务编号')
  })
})
