import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { readPeriodCommand } from './periodCloseRecovery'
import PeriodCloseView from './PeriodCloseView.vue'

const { api, message } = vi.hoisted(() => ({
  api: { list: vi.fn(), preCloseCheck: vi.fn(), operate: vi.fn(), original: vi.fn() },
  message: { success: vi.fn(), error: vi.fn(), warning: vi.fn() },
}))
vi.mock('@/api/fin/fin', () => ({ periodApi: api }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('element-plus', () => ({ ElMessage: message, ElMessageBox: { confirm: async () => true } }))

const period = { id: 'ab989af0-d0f7-40d1-9e7b-208916904402', year: 2026, month: 6, fiscalYear: 2026, periodNo: 6, status: 0 }

function page(status = 0) {
  const row = { ...period, status }
  api.list.mockResolvedValue({ data: [row] })
  return mount(PeriodCloseView, {
    global: {
      directives: { permission: () => {}, loading: () => {} },
      stubs: {
        ElCard: { template: '<div><slot /></div>' },
        ElTable: { template: '<div><slot /></div>' },
        ElTableColumn: { data: () => ({ row }), template: '<div><slot :row="row" /></div>' },
        ElButton: { template: '<button><slot /></button>' },
        ElTag: { template: '<span><slot /></span>' },
      },
    },
  })
}

beforeEach(() => { vi.resetAllMocks(); localStorage.clear(); sessionStorage.clear() })

describe('会计期间页面', () => {
  it.each([[2, '已年结'], [3, '结账中']])('展示服务端状态 %s，隐藏不适用的月结操作', async (status, label) => {
    const wrapper = page(status)
    await flushPromises()
    expect(wrapper.text()).toContain(label)
    expect(wrapper.findAll('button').map(button => button.text())).not.toContain('结账')
    wrapper.unmount()
  })

  it('未知提交保留原键，点击查询以匹配原回执', async () => {
    api.operate.mockRejectedValue(new Error('连接中断'))
    const wrapper = page()
    await flushPromises()
    await wrapper.findAll('button').find(button => button.text() === '结账')!.trigger('click')
    await flushPromises()
    const command = readPeriodCommand()!
    expect(api.operate).toHaveBeenCalledWith(period.id, 'close', command.commandId)
    api.original.mockResolvedValue({ data: { ...command, status: 1 } })
    await wrapper.findAll('button').find(button => button.text() === '查询原结果')!.trigger('click')
    await flushPromises()
    expect(api.original).toHaveBeenCalledWith(period.id, command.commandId)
    expect(message.success).toHaveBeenCalledWith('已结账')
    expect(readPeriodCommand()).toBeUndefined()
    wrapper.unmount()
  })

  it('换身份后丢弃迟到的旧回执', async () => {
    let finish!: (data: unknown) => void
    api.operate.mockImplementation(() => new Promise(resolve => { finish = resolve }))
    const wrapper = page()
    await flushPromises()
    await wrapper.findAll('button').find(button => button.text() === '结账')!.trigger('click')
    await flushPromises()
    const command = readPeriodCommand()!
    localStorage.setItem(AUTH_EPOCH, 'new-login')
    window.dispatchEvent(new Event(AUTH_EVENT))
    finish({ data: { ...command, status: 1 } })
    await flushPromises()
    expect(message.success).not.toHaveBeenCalled()
    expect(readPeriodCommand()).toBeUndefined()
    wrapper.unmount()
  })
})
