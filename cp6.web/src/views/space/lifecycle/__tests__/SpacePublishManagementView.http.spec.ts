// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, RouterLinkStub } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { AxiosError, type InternalAxiosRequestConfig } from 'axios'
import ElementPlus, { ElMessage, ElMessageBox, ElSelect, type Action } from 'element-plus'
import http from '@/api/http'
import i18n from '@/i18n'
import router from '@/router'
import SpacePublishManagementView from '../SpacePublishManagementView.vue'

vi.mock('vue-router', () => ({ useRoute: () => ({ query: { siteId: 's1' } }) }))
vi.mock('@/router', () => ({ default: { push: vi.fn() } }))

const originalAdapter = http.defaults.adapter
const modelPath = '/sites/s1/model'
const retryPath = '/publish-attempts/a1/retry'
const failed = { id: 'a1', status: 'FailedNoEffect', summary: '第一次失败' }
const replies: Record<string, unknown> = {
  '/space/site': { data: ['s1', 's2'].map(id => ({ id, siteCode: id, siteName: id })) },
  [modelPath]: { siteId: 's1', mode: '旧站模型', currentPublishedVersionId: 'v1' },
  '/sites/s1/versions': { items: [
    { id: 'v3', status: 'Ready', versionNo: '3' },
    { id: 'v0', status: 'Superseded', versionNo: '0' },
  ] },
  '/sites/s1/publish-attempts': { items: [failed, { id: 'a2', status: 'Completed' }] },
  '/sites/s2/model': { siteId: 's2', mode: '新站模型' },
  '/sites/s2/versions': { items: [] },
  '/sites/s2/publish-attempts': { items: [] },
  '/versions/v3/validations': { validation: { id: 'val1' } },
  '/validations/val1': { status: 'Passed' },
  '/versions/v3/publish-preview': { validationRunId: 'val1', planHash: 'plan', publishable: true },
  '/publish-attempts/a1': failed,
  '/publish-attempts/a2': { id: 'a2', status: 'Completed', summary: '后选的活动详情' },
  '/versions/v0/republish': { republish: { id: 'r1' } },
}

// 只在适配层延迟指定请求。失败带回原配置，经过真实的请求和响应拦截器。
function intercept(path: string) {
  const requests: InternalAxiosRequestConfig[] = []
  let release!: (reply: { status: number, data: unknown }) => void
  const pending = new Promise<{ status: number, data: unknown }>(resolve => { release = resolve })
  http.defaults.adapter = async config => {
    const url = config.url!.replace('/space/design/v1', '')
    let reply = { status: 200, data: replies[url] }
    if (url === path) {
      requests.push(config)
      reply = await pending
    } else if (!Object.hasOwn(replies, url)) {
      throw new Error('未预期的请求 ' + url)
    }
    const response = { ...reply, config, headers: {}, statusText: '' }
    if (reply.status >= 400) throw new AxiosError('请求失败', undefined, config, undefined, response)
    return response
  }
  return { requests, release }
}

function mountView() {
  return mount(SpacePublishManagementView, {
    global: {
      plugins: [createPinia(), i18n, ElementPlus],
      directives: { permission: { mounted: () => undefined } },
      stubs: { RouterLink: RouterLinkStub },
    },
    attachTo: document.body,
  })
}

let view: ReturnType<typeof mountView>
async function click(label: string) {
  await view.findAll('button').find(button => button.text() === label)!.trigger('click')
  await flushPromises()
}

async function openRetry() {
  await view.get('.activity-item').trigger('click')
  await flushPromises()
  await click('人工重试')
}

async function submitRetry() {
  await openRetry()
  await view.get('textarea').setValue('重新核对')
  await click('确认重试')
}

async function startAction(path: string) {
  if (path.startsWith('/sites/')) return
  if (path === retryPath) return submitRetry()
  if (path === '/publish-attempts/a1') {
    await view.get('.activity-item').trigger('click')
  } else if (path.includes('republish')) {
    await click('选择历史版本')
    view.findAllComponents(ElSelect).at(-1)!.vm.$emit('update:modelValue', 'v0')
    await view.get('.dialog-form textarea').setValue('已核实')
    await view.get('.dialog-form input[type=checkbox]').setValue(true)
    await click('启动回退')
  } else {
    await click('开始验证')
    if (path === '/versions/v3/publish-attempts') {
      await view.get('.risk-check input').setValue(true)
      await click('启动生产发布')
    }
  }
  await flushPromises()
}

describe('发布管理真实拦截器', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    i18n.global.locale.value = 'zh-CN'
    i18n.global.setLocaleMessage('zh-CN', { 'E-SPACE-301': '版本已发生变化' })
    vi.spyOn(ElMessage, 'error').mockImplementation(() => ({ close: vi.fn() }))
    vi.spyOn(ElMessage, 'success').mockImplementation(() => ({ close: vi.fn() }))
    const dialogs: { alert: (...args: Parameters<typeof ElMessageBox.alert>) => Promise<Action> } = ElMessageBox
    vi.spyOn(dialogs, 'alert').mockResolvedValue('confirm')
  })

  afterEach(() => {
    view.unmount()
    document.body.innerHTML = ''
    http.defaults.adapter = originalAdapter
    vi.restoreAllMocks()
  })

  it.each([
    modelPath, '/sites/s1/versions', '/sites/s1/publish-attempts',
    '/versions/v3/validations', '/validations/val1', '/versions/v3/publish-preview',
    '/versions/v3/publish-attempts', '/publish-attempts/a1', retryPath,
    '/versions/v0/republish', '/republishes/r1',
  ])('切站后旧请求失败不提示 %s', async path => {
    const { requests, release } = intercept(path)
    view = mountView()
    await flushPromises()
    await startAction(path)
    expect(requests).toHaveLength(1)
    view.findComponent(ElSelect).vm.$emit('update:modelValue', 's2')
    await flushPromises()
    expect(view.text()).toContain('新站模型')
    release({ status: 500, data: { message: 'E-SPACE-301' } })
    await flushPromises()
    expect(ElMessage.error).not.toHaveBeenCalled()
    expect(ElMessageBox.alert).not.toHaveBeenCalled()
    expect(view.text()).toContain('新站模型')
  })

  it.each([
    [{ message: 'E-SPACE-301', title: '未完成' }, '版本已发生变化'],
    [{ message: 'E-SPACE-999', title: '模型读取失败' }, '模型读取失败'],
    [{ title: '服务不可用' }, '服务不可用'],
    [{ message: '请先更新模型' }, '请先更新模型'],
    [{}, '请求失败'],
  ] as const)('当前失败只提示一次，%o 对应文案为 %s', async (data, expected) => {
    const { release } = intercept(modelPath)
    view = mountView()
    release({ status: 500, data })
    await flushPromises()
    expect(ElMessage.error).toHaveBeenCalledExactlyOnceWith(expected)
    expect(ElMessageBox.alert).not.toHaveBeenCalled()
  })

  it.each([
    [{ code: 'E-SPACE-301', title: '未完成' }, '版本已发生变化'],
    [{ code: 'SPACE_READ_DENIED', title: '无法读取' }, '无法读取'],
    [{ code: 'SPACE_READ_DENIED', detail: '请向管理员申请权限' }, '请向管理员申请权限'],
  ] as const)('空间问题详情没有 message 时按业务码和说明显示一次 %o', async (data, expected) => {
    const { release } = intercept(modelPath)
    view = mountView()
    release({ status: 403, data })
    await flushPromises()
    expect(ElMessage.error).toHaveBeenCalledExactlyOnceWith(expected)
  })

  it.each([[409, 'warning'], [422, 'error']] as const)('%i 只弹业务对话框', async (status, type) => {
    const { release } = intercept('/versions/v3/validations')
    view = mountView()
    await flushPromises()
    release({ status, data: { code: 'SPACE_VERSION_CONFLICT', detail: '版本变化', recoveryAction: '刷新' } })
    await click('开始验证')
    expect(ElMessageBox.alert).toHaveBeenCalledExactlyOnceWith('版本变化\n\n建议：刷新', 'SPACE_VERSION_CONFLICT', { type })
    expect(ElMessage.error).not.toHaveBeenCalled()
  })

  it('读取 401 无法恢复时仍由共享层跳转并提示一次', async () => {
    const { release } = intercept(modelPath)
    view = mountView()
    release({ status: 401, data: {} })
    await flushPromises()
    expect(router.push).toHaveBeenCalledExactlyOnceWith('/login')
    expect(ElMessage.error).toHaveBeenCalledExactlyOnceWith('登录已过期，请重新登录')
  })

  it('写入 401 不重放，当前页仍提示一次', async () => {
    const { requests, release } = intercept('/versions/v3/validations')
    view = mountView()
    await flushPromises()
    release({ status: 401, data: { message: '请重新登录' } })
    await click('开始验证')
    expect(requests).toHaveLength(1)
    expect(router.push).not.toHaveBeenCalled()
    expect(ElMessage.error).toHaveBeenCalledExactlyOnceWith('请重新登录')
  })

  it('人工重试在途关闭并打开其他详情，成功清原因和编号，保留后选详情', async () => {
    const { requests, release } = intercept(retryPath)
    view = mountView()
    await flushPromises()
    await submitRetry()
    expect(requests).toHaveLength(1)
    await click('取消')
    await view.findAll('.activity-item')[1]!.trigger('click')
    await flushPromises()
    expect(view.text()).toContain('后选的活动详情')
    release({ status: 200, data: { attempt: failed } })
    await flushPromises()
    expect(view.text()).toContain('后选的活动详情')
    expect(ElMessage.success).not.toHaveBeenCalled()
    await openRetry()
    expect.soft(view.get<HTMLTextAreaElement>('textarea').element.value).toBe('')
    await view.get('textarea').setValue('重新核对')
    await click('确认重试')
    expect(requests).toHaveLength(2)
    const keys = requests.map(request => request.headers.get('Idempotency-Key'))
    expect(keys).toEqual([expect.stringMatching(/^space-publish-retry-/), expect.stringMatching(/^space-publish-retry-/)])
    expect(keys[1]).not.toEqual(keys[0])
  })
})
