import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import ResourceFactPanel from './ResourceFactPanel.vue'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'

const api = vi.hoisted(() => ({ timeline: vi.fn(), write: vi.fn(), read: vi.fn(), resume: vi.fn() }))
vi.mock('@/api/mes/resourceFacts', () => ({ resourceFacts: () => api }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (value: string) => value }) }))

const machineId = 'c3807a61-e83d-4d2a-ab7a-49acc86dad01'
const intentId = 'c3807a61-e83d-4d2a-ab7a-49acc86dad02'
const evidenceId = 'c3807a61-e83d-4d2a-ab7a-49acc86dad03'

function open() {
  return mount(ResourceFactPanel, {
    props: { machineId, canRegister: true, canEnd: true, canResolve: true, canRecover: true },
    global: {
      directives: { loading: () => undefined },
      stubs: {
        ElForm: { template: '<form><slot /></form>' },
        ElFormItem: { template: '<label><slot /></label>' },
        ElInput: { props: ['modelValue'], emits: ['update:modelValue'],
          template: '<input :value="modelValue" @input="$emit(\'update:modelValue\', $event.target.value)" />' },
        ElButton: { props: ['disabled'], template: '<button :disabled="disabled"><slot /></button>' },
        ElSelect: { template: '<div><slot /></div>' },
        ElOption: true, ElTable: true, ElTableColumn: true,
      },
    },
  })
}

const pending = (commandId: string) => ({ machineId, commandId, intentId, evidenceId,
  lookupState: 'IN_PROGRESS', intentState: 'READY', retryMode: 'QUERY_RESULT', commandResult: null })
const complete = (commandId: string) => ({ ...pending(commandId), lookupState: 'TERMINAL', intentState: 'COMPLETED',
  commandResult: { machineId, commandId, intentId, evidenceId, status: 'COMMITTED', decisionOutcome: 'APPLIED', errorCode: null } })

async function submit(panel: ReturnType<typeof open>) {
  await panel.get('input').setValue('2026-12-12T08:00:00+08:00')
  await panel.get('form').trigger('submit')
  await flushPromises()
}

async function click(panel: ReturnType<typeof open>, title: string) {
  await panel.findAll('button').find(button => button.text() === title)!.trigger('click')
  await flushPromises()
}

beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  api.timeline.mockResolvedValue({ machineId, timelineVersion: '0', facts: [], conflicts: [] })
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: async (_name: string, _options: unknown, next: (lock: object) => Promise<unknown>) => next({}),
  } })
})

describe('设备运行停机事实', () => {
  it('收到 202 后继续使用原键且只在已应用后确认事实', async () => {
    api.write.mockImplementationOnce((_path, commandId) => Promise.resolve(pending(commandId)))
    const panel = open()
    await flushPromises()
    await submit(panel)
    const key = api.write.mock.calls[0]![1]
    expect(panel.text()).toContain('观察已收到，事实尚未确认')
    expect(panel.find('form').exists()).toBe(false)
    api.read.mockResolvedValueOnce(pending(key))
    api.resume.mockResolvedValueOnce(complete(key))
    await click(panel, '查原命令并续办')
    expect(api.read).toHaveBeenCalledWith(key)
    expect(api.resume).toHaveBeenCalledWith(intentId)
    expect(api.write).toHaveBeenCalledTimes(1)
    expect(panel.text()).toContain('事实已确认')
    panel.unmount()
  })

  it('结果未知的请求在刷新后仍只查询原键', async () => {
    api.write.mockRejectedValueOnce(new Error('模拟响应丢失'))
    const first = open()
    await flushPromises()
    await submit(first)
    const key = api.write.mock.calls[0]![1]
    first.unmount()
    const panel = open()
    await flushPromises()
    api.read.mockResolvedValueOnce({ ...complete(key), machineId: evidenceId })
    await click(panel, '查原命令并续办')
    expect(panel.text()).toContain('回执与原命令不一致')
    expect(panel.find('form').exists()).toBe(false)
    expect(api.write).toHaveBeenCalledTimes(1)
    expect(api.resume).not.toHaveBeenCalled()
    panel.unmount()
  })

  it('确认回滚后同键同体重试，返回编辑后才换键', async () => {
    const rejected = { response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } }
    api.write.mockRejectedValue(rejected)
    const panel = open()
    await flushPromises()
    await submit(panel)
    await click(panel, '按原键重试')
    expect(api.write.mock.calls[1]).toEqual(api.write.mock.calls[0])
    await click(panel, '返回编辑')
    await submit(panel)
    expect(api.write.mock.calls[2]![1]).not.toBe(api.write.mock.calls[0]![1])
    panel.unmount()
  })

  it('换身份后不接受在途回执', async () => {
    let resolve: (value: unknown) => void = () => undefined
    api.write.mockReturnValueOnce(new Promise(done => { resolve = done }))
    const panel = open()
    await flushPromises()
    await submit(panel)
    const key = api.write.mock.calls[0]![1]
    localStorage.setItem(AUTH_EPOCH, '模拟身份切换')
    window.dispatchEvent(new Event(AUTH_EVENT))
    resolve(complete(key))
    await flushPromises()
    expect(panel.text()).not.toContain('事实已确认')
    expect(localStorage.getItem(`cp6.resourceFacts.v1.${machineId}`)).toBeNull()
    panel.unmount()
  })
})
