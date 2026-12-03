import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { App } from 'vue'
import type { Router } from 'vue-router'

const calls = vi.hoisted(() => ({ actions: vi.fn() }))
vi.mock('./api/sys/rolePerm', () => ({ rolePermApi: { myActions: calls.actions } }))
vi.mock('./i18n', () => ({
  default: { install() {} }, initI18n: vi.fn(), prefetchNamespacesForPath: vi.fn(),
}))
vi.mock('./App.vue', () => ({ default: { template: '<div data-testid="mounted-app" />' } }))
vi.mock('./views/LoginView.vue', () => ({ default: {} }))
vi.mock('./views/LayoutView.vue', () => ({ default: {} }))
vi.mock('./views/dashboard/DashboardView.vue', () => ({ default: {} }))

let router: Router | undefined
async function start(path: string) {
  window.history.replaceState({}, '', path)
  router = (await import('./router')).default
  await import('./main')
  await router.isReady()
  expect(document.querySelector('[data-testid="mounted-app"]')).not.toBeNull()
  return router.currentRoute.value.path
}

beforeEach(() => {
  vi.resetModules()
  calls.actions.mockReset().mockResolvedValue([])
  localStorage.clear()
  sessionStorage.clear()
  document.body.innerHTML = '<div id="app"></div>'
})
afterEach(() => {
  const root = document.getElementById('app') as (HTMLElement & { __vue_app__?: App }) | null
  root?.__vue_app__?.unmount()
  router?.options.history.destroy()
  router = undefined
  window.history.replaceState({}, '', '/')
  document.body.innerHTML = ''
})

describe('应用启动时的权限预载', () => {
  it('登录页带有过期登录标记时仍挂载，且不请求权限', async () => {
    localStorage.setItem('cp6_authed', '1')
    expect(await start('/login?oidc_return=example')).toBe('/login')
    expect(calls.actions).not.toHaveBeenCalled()
  })

  it('已认证的工作区在初始导航中只预载一次权限', async () => {
    localStorage.setItem('cp6_authed', '1')
    localStorage.setItem('cp6_auth_epoch', 'current-epoch')
    localStorage.setItem('cp6_browser_auth_v1', JSON.stringify({ version: 1, epoch: 'current-epoch', phase: 'active' }))
    localStorage.setItem('userName', 'current-user')
    localStorage.setItem('menus', JSON.stringify([{ id: 1, routePath: '/dashboard' }]))
    expect(await start('/dashboard')).toBe('/dashboard')
    expect(calls.actions).toHaveBeenCalledOnce()
  })
})
