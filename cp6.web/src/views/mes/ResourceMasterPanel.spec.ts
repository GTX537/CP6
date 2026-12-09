import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import ResourceMasterPanel from './ResourceMasterPanel.vue'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'

const api = vi.hoisted(() => ({ read: vi.fn(), patch: vi.fn(), result: vi.fn(), close: vi.fn() }))
vi.mock('@/api/mes/resourceWrites', () => ({ machineResourceWrites: () => api }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (value: string) => value }) }))

const id = '20000000-0000-4000-8000-000000000001'
const alternate = '20000000-0000-4000-8000-000000000002'
const observed = {
  resource: { id, kind: 'MACHINE', version: '1', digest: 'a'.repeat(64) }, writeToken: 'rwt1.fixture.confirmed',
  axes: { master: '1', capability: '0', assignment: '0', control: '0' }, lifecycle: 'UNKNOWN', masterName: '模拟设备',
  currentWorkCenterId: null, siteId: null,
  capabilities: null, allowedActions: { editMaster: true },
}

function open() {
  return mount(ResourceMasterPanel, {
    props: { resourceId: id, canEdit: true },
    global: { stubs: {
      ElAlert: { props: ['title'], template: '<p>{{ title }}</p>' },
      ElForm: { template: '<form><slot /></form>' },
      ElFormItem: { template: '<label><slot /></label>' },
      ElInput: { props: ['modelValue'], emits: ['update:modelValue'],
        template: '<input :value="modelValue" @input="$emit(\'update:modelValue\', $event.target.value)" />' },
      ElButton: { props: ['disabled'], template: '<button :disabled="disabled"><slot /></button>' },
    } },
  })
}

beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: async (_name: string, _options: unknown, next: (lock: object) => Promise<unknown>) => next({}),
  } })
  api.read.mockResolvedValue(observed)
})

describe('设备资料操作恢复', () => {
  it('保留资料和能力版本显示，同时服从当前服务端只读权限', async () => {
    api.read.mockResolvedValueOnce({ ...observed, allowedActions: { editMaster: false } })
    const panel = open()
    await flushPromises()
    expect(panel.text()).toContain('资料版本')
    expect(panel.text()).toContain('能力版本')
    expect(panel.find('form').exists()).toBe(false)
    expect(api.patch).not.toHaveBeenCalled()
    panel.unmount()
  })

  it('丢失确认时只查询原键，忽略另一设备的回执，同键封闭后才允许再次编辑', async () => {
    api.patch.mockRejectedValueOnce(new Error('模拟回包丢失'))
    const panel = open()
    await flushPromises()
    await panel.get('input').setValue('模拟改名')
    await panel.get('form').trigger('submit')
    await flushPromises()
    const operation = api.patch.mock.calls[0]?.[0] as string
    expect(operation).toBeTruthy()
    expect(panel.find('input').exists()).toBe(false)
    api.result.mockResolvedValueOnce({ operationId: operation, resourceId: alternate, kind: 'MACHINE', state: 'CLOSED' })
    await panel.findAll('button').find(button => button.text() === '查询原命令结果')!.trigger('click')
    await flushPromises()
    expect(api.result).toHaveBeenCalledWith(operation)
    expect(panel.find('input').exists()).toBe(false)
    api.close.mockResolvedValueOnce({ operationId: operation, resourceId: id, kind: 'MACHINE', state: 'CLOSED' })
    await panel.findAll('button').find(button => button.text() === '未提交时封闭原命令')!.trigger('click')
    await flushPromises()
    expect(api.close).toHaveBeenCalledWith(operation)
    expect(api.patch).toHaveBeenCalledTimes(1)
    expect(panel.get('input').element.value).toBe('模拟设备')
    panel.unmount()
  })

  it('确认回滚后沿用同键同体，主动重新读取后再编辑才生成新键', async () => {
    const failure = { response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } }
    api.patch.mockRejectedValue(failure)
    const panel = open()
    await flushPromises()
    await panel.get('input').setValue('模拟同体')
    await panel.get('form').trigger('submit')
    await flushPromises()
    const first = api.patch.mock.calls[0]
    await panel.findAll('button').find(button => button.text() === '按原命令重试')!.trigger('click')
    await flushPromises()
    expect(api.patch.mock.calls[1]).toEqual(first)
    await panel.findAll('button').find(button => button.text() === '重新读取资源')!.trigger('click')
    await flushPromises()
    await panel.get('input').setValue('模拟新稿')
    await panel.get('form').trigger('submit')
    await flushPromises()
    expect(api.patch.mock.calls[2]?.[0]).not.toBe(first?.[0])
    expect(api.patch.mock.calls[2]?.[2]).toEqual({ name: '模拟新稿' })
    panel.unmount()
  })

  it('切换身份后不应用尚未到达的资源详情', async () => {
    let complete: (value: unknown) => void = () => undefined
    api.read.mockReturnValueOnce(new Promise(resolve => { complete = resolve }))
    const panel = open()
    await flushPromises()
    localStorage.setItem(AUTH_EPOCH, '模拟其他身份')
    window.dispatchEvent(new Event(AUTH_EVENT))
    complete(observed)
    await flushPromises()
    expect(panel.find('input').exists()).toBe(false)
    expect(panel.text()).not.toContain('模拟设备')
    panel.unmount()
  })
})
