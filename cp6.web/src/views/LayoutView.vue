<template>
  <el-container class="layout-root" :class="{ 'is-entering': enterFromLogin }">
    <!-- 桌面端：左侧菜单常驻 -->
    <div
      v-if="!isMobile"
      class="layout-sidebar-shell"
      :style="{ '--sidebar-width': `${sidebarWidth}px` }"
    >
      <el-aside width="100%" class="layout-aside cp-menu">
        <div class="cp-brand">
          <span class="cp-brand-logo">CP</span>
          <div><b>{{ $t('app.title') }}</b><small>MANUFACTURING</small></div>
        </div>
        <el-menu
          :default-active="currentRoute"
          @select="handleMenuSelect"
        >
          <menu-tree-item
            v-for="menu in menuTree"
            :key="menu.id"
            :node="menu"
          />
          <!-- 多租户合规 #5（T9）带外平台区入口：仅平台超管 + 非 impersonation 期显示（UX 闸；真闸在后端） -->
          <el-sub-menu v-if="showPlatformEntry" index="__platform__">
            <template #title>
              <el-icon><OfficeBuilding /></el-icon>
              <span>{{ $t('platform.title') }}</span>
            </template>
            <el-menu-item
              v-for="item in platformLinks"
              :key="item.path"
              :index="item.path"
            >
              {{ $t(item.label) }}
            </el-menu-item>
          </el-sub-menu>
        </el-menu>
        <div class="cp-env"><i />{{ $t('app.title') }} · v2.4</div>
      </el-aside>
      <div
        class="sidebar-resize-handle"
        :class="{ 'is-resizing': resizingSidebar }"
        role="separator"
        tabindex="0"
        aria-label="调整侧边栏宽度"
        aria-orientation="vertical"
        :aria-valuemin="SIDEBAR_MIN_WIDTH"
        :aria-valuemax="SIDEBAR_MAX_WIDTH"
        :aria-valuenow="sidebarWidth"
        title="拖动调整侧边栏宽度，双击恢复默认"
        @pointerdown="startSidebarResize"
        @keydown.left.prevent="resizeSidebarBy(-16)"
        @keydown.right.prevent="resizeSidebarBy(16)"
        @keydown.home.prevent="resetSidebarWidth"
        @dblclick="resetSidebarWidth"
      />
    </div>

    <!-- 手机端：抽屉式菜单 -->
    <el-drawer
      v-if="isMobile"
      v-model="drawerOpen"
      direction="ltr"
      :with-header="false"
      size="82%"
      class="layout-drawer"
    >
      <div class="drawer-content">
        <!-- 顶部：Logo + 用户信息 -->
        <div class="drawer-header">
          <div class="drawer-logo">{{ $t('app.title') }}</div>
          <div class="drawer-user">
            <el-icon :size="16"><User /></el-icon>
            <span>{{ nickName }}</span>
          </div>
        </div>

        <!-- 菜单（可滚动） -->
        <div class="drawer-menu-wrap cp-menu">
          <el-menu
            :default-active="currentRoute"
            @select="handleMenuSelect"
          >
            <menu-tree-item
              v-for="menu in menuTree"
              :key="menu.id"
              :node="menu"
            />
            <!-- 多租户合规 #5（T9）带外平台区入口（手机端抽屉） -->
            <el-sub-menu v-if="showPlatformEntry" index="__platform__">
              <template #title>
                <el-icon><OfficeBuilding /></el-icon>
                <span>{{ $t('platform.title') }}</span>
              </template>
              <el-menu-item
                v-for="item in platformLinks"
                :key="item.path"
                :index="item.path"
              >
                {{ $t(item.label) }}
              </el-menu-item>
            </el-sub-menu>
          </el-menu>
        </div>

        <!-- 底部：语言切换 + 退出 -->
        <div class="drawer-footer">
          <el-select
            v-model="currentLang"
            size="default"
            style="width: 100%; margin-bottom: 10px;"
            @change="onChangeLang"
          >
            <el-option
              v-for="item in langOptions"
              :key="item.value"
              :label="item.label"
              :value="item.value"
            />
          </el-select>
          <el-button
            type="danger"
            plain
            style="width: 100%;"
            :icon="SwitchButton"
            @click="handleLogout"
          >
            {{ $t('layout.logout') }}
          </el-button>
        </div>
      </div>
    </el-drawer>

    <!-- 右侧内容 -->
    <el-container class="layout-content">
      <el-header class="layout-header" :class="{ 'is-mobile': isMobile }">
        <!-- 手机端：左上汉堡菜单 -->
        <el-button
          v-if="isMobile"
          link
          class="hamburger-btn"
          @click="drawerOpen = true"
        >
          <el-icon :size="22"><Menu /></el-icon>
        </el-button>

        <span v-if="isMobile" class="layout-title-mobile">{{ pageTitle }}</span>
        <div class="layout-header-spacer" />

        <!-- 桌面端：完整的语言/用户/退出 -->
        <template v-if="!isMobile">
          <el-select v-model="currentLang" size="small" class="cp-lang" @change="onChangeLang">
            <el-option
              v-for="item in langOptions"
              :key="item.value"
              :label="item.label"
              :value="item.value"
            />
          </el-select>
          <NotificationBell />
          <div class="cp-me">
            <span class="cp-me-ava">{{ nickName ? nickName.charAt(0).toUpperCase() : '?' }}</span>
            <b>{{ nickName }}</b>
          </div>
          <el-button link class="cp-logout-btn" :title="$t('layout.logout')" @click="handleLogout">
            <el-icon :size="18"><SwitchButton /></el-icon>
          </el-button>
        </template>
      </el-header>
      <!-- 多租户合规 #5（T9）impersonation 全局横幅（带倒计时，R8）。imp 期间常驻顶部。 -->
      <ImpersonationBanner />
      <el-main class="layout-main" :class="{ 'is-workspace': isWorkspaceRoute }">
        <p v-if="navigationUnavailable" role="status">
          当前授权未就绪。
          <button class="btn" type="button" @click="readNavigation">重新检查授权</button>
        </p>
        <p v-else-if="noNavigation" role="status">当前没有可用菜单。</p>
        <RouterView v-if="!navigationUnavailable" :key="navigationIdentity" v-slot="{ Component }">
          <Transition :name="enterFromLogin ? 'route-enter' : 'fade'" mode="out-in">
            <component :is="Component" v-if="Component" />
          </Transition>
        </RouterView>
      </el-main>
    </el-container>
  </el-container>
</template>

<script setup lang="ts">
import { ref, computed, onMounted, onBeforeUnmount, watch } from 'vue'
import { useRoute, useRouter, RouterView } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { Menu, User, SwitchButton, OfficeBuilding } from '@element-plus/icons-vue'
import { langOptions, changeLang } from '@/i18n'
import { addDynamicRoutes, resetRoutes } from '@/router'
import { authApi } from '@/api/sys/auth'
import { workspaceMetricsApi } from '@/api/sys/workspaceMetrics'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { useBreakpoint } from '@/composables/useBreakpoint'
import MenuTreeItem from '@/components/MenuTreeItem.vue'
import ImpersonationBanner from '@/components/ImpersonationBanner.vue'
import NotificationBell from '@/views/oa/notification/NotificationBell.vue'
import { usePlatformStore } from '@/stores/platform'
import { detachedWorkspaceTarget, isDetachedWorkspacePath } from '@/utils/workspaceNavigation'

const { locale, t, te } = useI18n()
const route = useRoute()
const router = useRouter()
const { isMobile } = useBreakpoint()
const platformStore = usePlatformStore()

const permissions = usePermissionStore()
const navigationUnavailable = ref(false)
const noNavigation = ref(false)
const navigationIdentity = ref(identityStamp())
let navigationVersion = ''
let navigationRequest: AbortController | undefined

async function readNavigation() {
  if (localStorage.getItem('cp6_authed') !== '1') return
  navigationRequest?.abort()
  const request = new AbortController()
  navigationRequest = request
  const stamp = identityStamp()
  try {
    const current = await workspaceMetricsApi.navigation(request.signal)
    if (navigationRequest !== request || stamp !== identityStamp() || request.signal.aborted) return
    const menus = JSON.stringify(current.menus)
    const version = current.menuVersion + '/' + current.policyVersion
    const changed = navigationVersion !== version
    // 首次取得版本不代表权限发生变化，由监听方决定是否需要重读。
    const initial = navigationVersion === ''
    const routesChanged = localStorage.getItem('menus') !== menus
    if (changed || navigationUnavailable.value) permissions.applyCurrent(current.actionKeys)
    navigationVersion = version
    navigationUnavailable.value = false
    noNavigation.value = current.menus.length === 0
    if (routesChanged) {
      localStorage.setItem('menus', menus)
      loadMenuTreeFromStorage()
      const active = router.currentRoute.value.fullPath
      addDynamicRoutes(current.menus)
      const target = router.resolve(active)
      if (target.matched.length) await router.replace(active)
      else if (current.menus.some(menu => menu.routePath)) await router.replace('/')
    } else {
      loadMenuTreeFromStorage()
    }
    if (changed) window.dispatchEvent(new CustomEvent('cp6-workspace-authority-changed', { detail: { initial } }))
  } catch {
    if (navigationRequest !== request || stamp !== identityStamp() || request.signal.aborted) return
    navigationUnavailable.value = true
    noNavigation.value = false
    menuTree.value = []
    permissions.reset()
  } finally {
    if (navigationRequest === request) navigationRequest = undefined
  }
}

function checkNavigationIdentity() {
  const stamp = identityStamp()
  if (navigationIdentity.value === stamp) return
  navigationRequest?.abort()
  navigationIdentity.value = stamp
  navigationVersion = ''
  navigationUnavailable.value = true
  noNavigation.value = false
  menuTree.value = []
  permissions.reset()
  void readNavigation()
}

// 多租户合规 #5（T9）带外平台区入口：仅平台超管 + 非 impersonation 期显示（imp 期间挂起平台权 E-SEC-034）。
const showPlatformEntry = computed(() => platformStore.isPlatformAdmin && !platformStore.impersonating)
const platformLinks = [
  { path: '/platform/tenant', label: 'platform.tenant.title' },
  { path: '/platform/admin', label: 'platform.admin.title' },
  { path: '/platform/impersonation', label: 'platform.impersonation.title' },
  { path: '/platform/audit', label: 'platform.audit.title' },
  { path: '/platform/gdpr', label: 'platform.gdpr.title' }
]
function handleMenuSelect(path: string) {
  drawerOpen.value = false
  if (!path || path.startsWith('__')) return
  const detachedTarget = detachedWorkspaceTarget(path)
  if (detachedTarget) {
    window.open(router.resolve(detachedTarget).href, '_blank', 'noopener,noreferrer')
    return
  }
  void router.push(path)
}
const currentRoute = computed(() => route.path)
const isWorkspaceRoute = computed(() => isDetachedWorkspacePath(route.path))
const nickName = ref(localStorage.getItem('nickName') || '')
const menuTree = ref<any[]>([])
const currentLang = ref(locale.value)
const drawerOpen = ref(false)
const enterFromLogin = ref(false)
const SIDEBAR_DEFAULT_WIDTH = 238
const SIDEBAR_MIN_WIDTH = 220
const SIDEBAR_MAX_WIDTH = 420
const SIDEBAR_WIDTH_STORAGE_KEY = 'cp6_sidebar_width'
const sidebarWidth = ref(SIDEBAR_DEFAULT_WIDTH)
const resizingSidebar = ref(false)
let resizeStartX = 0
let resizeStartWidth = SIDEBAR_DEFAULT_WIDTH

function clampSidebarWidth(width: number) {
  return Math.min(SIDEBAR_MAX_WIDTH, Math.max(SIDEBAR_MIN_WIDTH, Math.round(width)))
}

function persistSidebarWidth() {
  localStorage.setItem(SIDEBAR_WIDTH_STORAGE_KEY, String(sidebarWidth.value))
}

function handleSidebarResize(event: PointerEvent) {
  sidebarWidth.value = clampSidebarWidth(resizeStartWidth + event.clientX - resizeStartX)
}

function stopSidebarResize() {
  if (!resizingSidebar.value) return
  resizingSidebar.value = false
  document.body.classList.remove('is-resizing-sidebar')
  window.removeEventListener('pointermove', handleSidebarResize)
  window.removeEventListener('pointerup', stopSidebarResize)
  window.removeEventListener('pointercancel', stopSidebarResize)
  persistSidebarWidth()
}

function startSidebarResize(event: PointerEvent) {
  if (event.button !== 0) return
  event.preventDefault()
  resizeStartX = event.clientX
  resizeStartWidth = sidebarWidth.value
  resizingSidebar.value = true
  document.body.classList.add('is-resizing-sidebar')
  window.addEventListener('pointermove', handleSidebarResize)
  window.addEventListener('pointerup', stopSidebarResize)
  window.addEventListener('pointercancel', stopSidebarResize)
}

function resizeSidebarBy(delta: number) {
  sidebarWidth.value = clampSidebarWidth(sidebarWidth.value + delta)
  persistSidebarWidth()
}

function resetSidebarWidth() {
  sidebarWidth.value = SIDEBAR_DEFAULT_WIDTH
  persistSidebarWidth()
}

// 从路由找出页面标题，手机端 header 显示
const pageTitle = computed(() => {
  const path = route.path
  // 平铺所有菜单查找路径
  function find(list: any[]): string | null {
    for (const it of list) {
      if (it.routePath === path) {
        return te('nav.' + it.id) ? t('nav.' + it.id) : it.menuName
      }
      if (it.children?.length) {
        const found = find(it.children)
        if (found) return found
      }
    }
    return null
  }
  return find(menuTree.value) || t('app.title')
})

// 路由变化时自动关闭抽屉
watch(() => route.path, () => {
  drawerOpen.value = false
})

async function onChangeLang(lang: string) {
  await changeLang(lang)
}

function buildTree(list: any[], parentId: number | null = null): any[] {
  return list
    .filter((item) => item.parentId === parentId)
    .map((item) => ({
      ...item,
      children: buildTree(list, item.id)
    }))
    .filter((item) => item.routePath || item.children?.length)
}

function loadMenuTreeFromStorage() {
  const menusStr = localStorage.getItem('menus')
  if (!menusStr) {
    menuTree.value = []
    return
  }
  menuTree.value = buildTree(JSON.parse(menusStr))
}

onMounted(() => {
  const storedSidebarWidth = Number(localStorage.getItem(SIDEBAR_WIDTH_STORAGE_KEY))
  if (Number.isFinite(storedSidebarWidth) && storedSidebarWidth > 0) {
    sidebarWidth.value = clampSidebarWidth(storedSidebarWidth)
  }

  loadMenuTreeFromStorage()
  window.addEventListener('cp6-menu-updated', readNavigation)
  window.addEventListener('focus', readNavigation)
  window.addEventListener(AUTH_EVENT, checkNavigationIdentity)
  window.addEventListener('storage', checkNavigationIdentity)
  void readNavigation()

  if (sessionStorage.getItem('cp6-login-transition') === 'pending') {
    enterFromLogin.value = true
    window.setTimeout(() => {
      enterFromLogin.value = false
      sessionStorage.removeItem('cp6-login-transition')
    }, 1100)
  }
})

onBeforeUnmount(() => {
  stopSidebarResize()
  navigationRequest?.abort()
  window.removeEventListener('cp6-menu-updated', readNavigation)
  window.removeEventListener('focus', readNavigation)
  window.removeEventListener(AUTH_EVENT, checkNavigationIdentity)
  window.removeEventListener('storage', checkNavigationIdentity)
})

async function handleLogout() {
  // Invalidation is immediate; unresolved server closure stays visible in the shared recovery boundary.
  try { await authApi.logout() } catch { /* Keep the original recovery record. */ }
  router.push('/login')
}

</script>

<style scoped>
.layout-root {
  height: 100vh;
  height: 100dvh;
  background:
    radial-gradient(1000px 520px at 92% -8%, rgba(43, 212, 205, .10), transparent 55%),
    var(--cp-bg);
}

/* ===== 桌面侧栏：悬浮式浅色 ===== */
.layout-sidebar-shell {
  position: relative;
  flex: 0 0 var(--sidebar-width);
  width: var(--sidebar-width);
  height: 100%;
  min-width: 0;
}
.layout-aside {
  display: flex;
  flex-direction: column;
  width: 100%;
  height: 100%;
  padding: 12px 10px;
  overflow-x: hidden;
  overflow-y: auto;
  scrollbar-gutter: stable;
  background: transparent;
  box-shadow: none;
  transition: transform 0.65s cubic-bezier(0.22, 1, 0.36, 1), opacity 0.65s ease;
}
.layout-content {
  min-width: 0;
}
.sidebar-resize-handle {
  position: absolute;
  z-index: 20;
  top: 0;
  right: -5px;
  width: 10px;
  height: 100%;
  cursor: col-resize;
  touch-action: none;
  outline: none;
}
.sidebar-resize-handle::after {
  position: absolute;
  top: 12px;
  bottom: 12px;
  left: 4px;
  width: 2px;
  border-radius: 1px;
  background: var(--cp-brand);
  content: '';
  opacity: 0;
  transition: opacity .16s ease, box-shadow .16s ease;
}
.sidebar-resize-handle:hover::after,
.sidebar-resize-handle:focus-visible::after,
.sidebar-resize-handle.is-resizing::after {
  opacity: .72;
  box-shadow: 0 0 8px rgba(20, 184, 196, .32);
}
:global(body.is-resizing-sidebar) {
  cursor: col-resize;
  user-select: none;
}
.cp-brand {
  display: flex;
  align-items: center;
  gap: 11px;
  padding: 4px 10px 20px;
}
.cp-brand-logo {
  width: 36px;
  height: 36px;
  border-radius: 11px;
  background: var(--cp-brand-grad);
  box-shadow: var(--cp-brand-glow);
  display: grid;
  place-items: center;
  color: #fff;
  font-weight: 800;
  font-size: 15px;
  letter-spacing: .5px;
  flex-shrink: 0;
}
.cp-brand b {
  color: var(--cp-ink);
  font-size: 16px;
  font-weight: 800;
  letter-spacing: .3px;
}
.cp-brand small {
  display: block;
  font-size: 9.5px;
  color: var(--cp-muted);
  letter-spacing: 2px;
  font-weight: 700;
}
.cp-env {
  margin-top: 10px;
  padding: 11px 14px;
  border-radius: var(--cp-r-md);
  background: rgba(255, 255, 255, .6);
  border: 1px solid var(--cp-line);
  font-size: 11.5px;
  color: var(--cp-muted);
  display: flex;
  align-items: center;
  gap: 8px;
  font-weight: 700;
  flex-shrink: 0;
}
.cp-env i {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--cp-ok);
  box-shadow: 0 0 6px var(--cp-ok);
}

/* 浅色菜单（桌面侧栏 + 移动抽屉共用） */
.cp-menu :deep(.el-menu) {
  background: transparent;
  border-right: none;
  flex: none;
  min-height: auto;
  overflow: visible;
}
.cp-menu :deep(.el-menu-item),
.cp-menu :deep(.el-sub-menu__title) {
  color: var(--cp-text);
  font-weight: 700;
  font-size: 13.5px;
  border-radius: var(--cp-r-md);
  margin: 2px 0;
  height: 42px;
}
.cp-menu :deep(.el-menu-item:hover),
.cp-menu :deep(.el-sub-menu__title:hover) {
  background: var(--cp-brand-bg);
  color: var(--cp-ink);
}
.cp-menu :deep(.el-menu-item.is-active) {
  background: var(--cp-brand-grad);
  color: #fff;
  box-shadow: var(--cp-brand-glow);
}
.cp-menu :deep(.el-sub-menu .el-menu) {
  background: transparent;
}

/* ===== 顶栏：毛玻璃 ===== */
.layout-header {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 12px 24px;
  background: rgba(242, 250, 251, .72);
  backdrop-filter: blur(14px);
  -webkit-backdrop-filter: blur(14px);
  border-bottom: 1px solid var(--cp-line);
  transition: transform 0.55s cubic-bezier(0.22, 1, 0.36, 1), opacity 0.55s ease, box-shadow 0.35s ease;
}
.layout-header.is-mobile {
  position: sticky;
  top: 0;
  z-index: 10;
  box-shadow: var(--cp-shadow-2);
}
.layout-header-spacer {
  flex: 1;
}
.layout-title-mobile {
  font-weight: 600;
  font-size: 16px;
  color: var(--cp-ink);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  flex: 1;
  min-width: 0;
}
.hamburger-btn {
  padding: 0 4px;
  flex-shrink: 0;
}

/* 语言切换胶囊 */
.cp-lang {
  width: 130px;
}
.cp-lang :deep(.el-select__wrapper) {
  border-radius: 11px;
  box-shadow: var(--cp-shadow-1);
  font-weight: 800;
  color: var(--cp-text);
}
.cp-lang :deep(.el-select__wrapper:hover) {
  border-color: var(--cp-brand);
}

/* 用户胶囊 */
.cp-me {
  display: flex;
  align-items: center;
  gap: 10px;
  background: var(--cp-card);
  border: 1px solid var(--cp-line);
  border-radius: 22px;
  padding: 4px 14px 4px 4px;
  box-shadow: var(--cp-shadow-1);
  flex-shrink: 0;
}
.cp-me-ava {
  width: 30px;
  height: 30px;
  border-radius: 50%;
  background: var(--cp-brand-grad);
  display: grid;
  place-items: center;
  color: #fff;
  font-size: 12px;
  font-weight: 800;
  flex-shrink: 0;
}
.cp-me b {
  color: var(--cp-ink);
  font-size: 13px;
  white-space: nowrap;
}

/* 登出图标按钮 */
.cp-logout-btn {
  width: 37px;
  height: 37px;
  border-radius: 11px;
  background: var(--cp-card);
  border: 1px solid var(--cp-line);
  display: grid;
  place-items: center;
  color: var(--cp-muted);
  box-shadow: var(--cp-shadow-1);
  transition: .15s;
  flex-shrink: 0;
}
.cp-logout-btn:hover {
  color: var(--cp-danger);
  transform: translateY(-1px);
}

.layout-main {
  background:
    radial-gradient(circle at top right, rgba(20, 184, 196, .12), transparent 24%),
    linear-gradient(180deg, var(--cp-bg), var(--cp-bg-hover));
  transition: transform 0.7s cubic-bezier(0.22, 1, 0.36, 1), opacity 0.7s ease, filter 0.7s ease;
}
.layout-main.is-workspace {
  min-height: 0;
  padding: 0 !important;
  overflow: hidden;
}

.layout-root.is-entering .layout-aside {
  transform: translateX(-18px);
  opacity: 0;
}

.layout-root.is-entering .layout-header {
  transform: translateY(-18px);
  opacity: 0;
  box-shadow: none;
}

.layout-root.is-entering .layout-main {
  transform: translateY(22px) scale(0.985);
  opacity: 0;
  filter: blur(10px);
}

/* 抽屉内部 */
.drawer-content {
  display: flex;
  flex-direction: column;
  height: 100%;
  background: var(--cp-card);
}
.drawer-header {
  padding: 16px;
  padding-top: calc(20px + env(safe-area-inset-top, 0px));
  border-bottom: 1px solid var(--cp-line);
}
.drawer-logo {
  color: var(--cp-ink);
  font-size: 18px;
  font-weight: bold;
  margin-bottom: 6px;
}
.drawer-user {
  color: var(--cp-text);
  font-size: 13px;
  display: flex;
  align-items: center;
  gap: 6px;
}
.drawer-menu-wrap {
  flex: 1;
  overflow-y: auto;
  min-height: 0;
}
.drawer-footer {
  padding: 12px 16px;
  padding-bottom: calc(12px + env(safe-area-inset-bottom, 0px));
  background: var(--cp-bg-hover);
  border-top: 1px solid var(--cp-line);
}

:deep(.route-enter-enter-active),
:deep(.route-enter-leave-active),
:deep(.fade-enter-active),
:deep(.fade-leave-active) {
  transition: opacity 0.28s ease, transform 0.4s ease, filter 0.4s ease;
}

:deep(.route-enter-enter-from) {
  opacity: 0;
  transform: translateY(26px) scale(0.985);
  filter: blur(12px);
}

:deep(.route-enter-leave-to),
:deep(.fade-leave-to) {
  opacity: 0;
}

:deep(.fade-enter-from) {
  opacity: 0;
  transform: translateY(10px);
}

@media (prefers-reduced-motion: reduce) {
  .layout-aside,
  .layout-header,
  .layout-main,
  :deep(.route-enter-enter-active),
  :deep(.route-enter-leave-active),
  :deep(.fade-enter-active),
  :deep(.fade-leave-active) {
    transition: none !important;
  }
}
</style>

<style>
/* 全局：抽屉内部去掉默认 padding */
.layout-drawer .el-drawer__body {
  padding: 0;
  background: var(--cp-card);
}
</style>
