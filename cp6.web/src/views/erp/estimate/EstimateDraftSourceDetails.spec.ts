// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createI18n } from 'vue-i18n'
import EstimateDraftSourceDetails from './EstimateDraftSourceDetails.vue'

const { get } = vi.hoisted(() => ({ get: vi.fn() }))
vi.mock('@/api/http', () => ({ default: { get } }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/stores/permission', () => ({
  usePermissionStore: () => ({ loaded: true, has: () => true }),
}))

const first = '10000000-0000-4000-8000-000000000001'
const second = '10000000-0000-4000-8000-000000000002'
const payload = (estimateId: string, title: string) =>
  ({ code: 0, data: { estimateId, draftRevision: 2, body: { title, profile: 'GENERAL_MATERIAL' }, bindings: [] } })

function view(id: unknown = first) {
  return mount(EstimateDraftSourceDetails, {
    props: { estimateId: id, revision: '2' },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] },
  })
}

describe('估算来源详情', () => {
  beforeEach(() => {
    get.mockReset()
    localStorage.clear()
  })

  it('切换估算后丢弃迟到的成功响应', async () => {
    let finishFirst: (value: unknown) => void = () => undefined
    get
      .mockReturnValueOnce(new Promise(resolve => { finishFirst = resolve }))
      .mockResolvedValueOnce(payload(second, '当前资料'))
    const wrapper = view()
    await wrapper.setProps({ estimateId: second })
    await flushPromises()
    finishFirst(payload(first, '旧资料'))
    await flushPromises()
    expect(wrapper.text()).toContain('当前资料')
    expect(wrapper.text()).not.toContain('旧资料')
    wrapper.unmount()
  })

  it('响应缺估算标识时拒绝显示', async () => {
    const incoming = payload(first, '错误资料')
    get.mockResolvedValueOnce({ code: 0, data: { draftRevision: 2, body: incoming.data.body, bindings: [] } })
    const wrapper = view()
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toContain('估算来源响应不完整')
    expect(wrapper.text()).not.toContain('错误资料')
    wrapper.unmount()
  })

  it('意图与回包均没有估算标识时不应用资料', async () => {
    get.mockResolvedValueOnce({ code: 0, data: { draftRevision: 2 } })
    const wrapper = view(null)
    await flushPromises()
    expect(get).not.toHaveBeenCalled()
    expect(wrapper.get('[role="alert"]').text()).toContain('估算标识或草稿修订号无效')
    wrapper.unmount()
  })

  it('切换估算后丢弃迟到的失败响应', async () => {
    let failFirst: (failure: Error) => void = () => undefined
    get.mockReturnValueOnce(new Promise((_, reject) => { failFirst = reject }))
      .mockResolvedValueOnce(payload(second, '第二份资料'))
    const wrapper = view()
    await wrapper.setProps({ estimateId: second })
    await flushPromises()
    failFirst(new Error('原请求已失败'))
    await flushPromises()
    expect(wrapper.text()).toContain('第二份资料')
    expect(wrapper.find('[role="alert"]').exists()).toBe(false)
    wrapper.unmount()
  })
})
