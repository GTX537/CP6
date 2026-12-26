<template>
  <div class="workspace-toolbar">
    <WorkspacePreferencesPanel @visible="visibleMetrics = $event" />
    <a v-if="crmEntry?.availability === 'READY'" class="workspace-crm" :href="crmEntry.target" target="_blank" rel="noopener noreferrer">
      {{ t('打开 CRM 工作区') }} ({{ crmEntry.host }})
    </a>
    <span v-else-if="crmEntry?.availability === 'NOT_REGISTERED'" class="workspace-crm-state">{{ t('CRM 工作区未登记') }}</span>
  </div>
  <section class="workspace-metrics" :aria-label="t('授权范围指标')">
    <article v-for="key in visibleMetrics" :key="key" :data-metric="key">
      <CpStatCard :label="t('dashboard.' + key)" :value="metricValue(key) ?? '—'" :tone="tone(key)" sub=" ">
        <template #icon><el-icon><component :is="metricLook[key].icon" /></el-icon></template>
        <template #sub>
          <template v-if="availability(key) === 'READY' && cards[key]?.queryRef">
            <RouterLink class="metric-link" :to="metricDetailsLink(cards[key]!.queryRef!)">{{ t('查看口径与明细') }}</RouterLink>
            <time v-if="cards[key]?.asOfUtc" class="metric-time num" :datetime="cards[key]!.asOfUtc!"
              :title="t('更新于') + ' ' + formatTime(cards[key]?.asOfUtc)">{{ shortTime(cards[key]?.asOfUtc) }}</time>
          </template>
          <template v-else>
            <span>{{ t(stateLabel(availability(key))) }}</span>
            <button v-if="availability(key) !== 'LOADING'" class="metric-retry" type="button" @click="refreshCard(key)">{{ t('重新读取') }}</button>
          </template>
        </template>
      </CpStatCard>
    </article>
  </section>
</template>

<script setup lang="ts">
import { onMounted, onUnmounted, reactive, ref, type Component } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { Box, CircleCheck, Goods, SetUp, ShoppingBag, ShoppingCart, Stamp, Van } from '@element-plus/icons-vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { metricKeys, metricDetailsLink, metricStateLabel as stateLabel, workspaceMetricsApi, type MetricState, type MetricKey, type WorkspaceCard, type WorkspaceCrmEntry } from '@/api/sys/workspaceMetrics'
import CpStatCard from '@/components/templates/CpStatCard.vue'
import { dashboardLane } from './dashboardRequestLane'
import WorkspacePreferencesPanel from './WorkspacePreferencesPanel.vue'
const { t, locale } = useI18n()
type Tone = 'brand' | 'info' | 'warn' | 'danger'
/** attention：数值大于零时需要处理，卡片改用提醒色。 */
const metricLook: Record<MetricKey, { icon: Component; tone: Tone; attention?: Tone }> = {
  todayOrders: { icon: ShoppingCart, tone: 'info' },
  monthOrders: { icon: ShoppingBag, tone: 'brand' },
  activeWorkOrders: { icon: SetUp, tone: 'info' },
  monthCompleted: { icon: CircleCheck, tone: 'brand' },
  pendingOutbound: { icon: Van, tone: 'info', attention: 'warn' },
  stockWarnings: { icon: Box, tone: 'brand', attention: 'danger' },
  pendingApprovals: { icon: Stamp, tone: 'brand', attention: 'warn' },
  totalProducts: { icon: Goods, tone: 'brand' },
}
const crmEntry = ref<WorkspaceCrmEntry>()
let crmRequest: AbortController | undefined
const visibleMetrics = ref<readonly MetricKey[]>(metricKeys)
const cards = reactive<Partial<Record<MetricKey, WorkspaceCard>>>({})
const states = reactive<Partial<Record<MetricKey, MetricState>>>({})
const requests = new Map<MetricKey, AbortController>()
const now = ref(Date.now())
let stamp = identityStamp()
let refreshTimer = 0
const renewBeforeMs = 12_000

function fresh(card: WorkspaceCard | undefined, state: MetricState): MetricState {
  const deadline = Date.parse(card?.staleAfterUtc ?? '')
  if (state === 'READY' && (!Number.isFinite(deadline) || now.value >= deadline)) return 'STALE'
  return state
}
function availability(key: MetricKey) {
  return fresh(cards[key], states[key] ?? 'LOADING')
}
function metricValue(key: MetricKey) {
  return availability(key) === 'READY' ? cards[key]?.value ?? null : null
}
function tone(key: MetricKey): Tone {
  const look = metricLook[key]
  return look.attention && (metricValue(key) ?? 0) > 0 ? look.attention : look.tone
}
function shortTime(utc: string | null | undefined) {
  return utc ? new Date(utc).toLocaleTimeString(locale.value, { hour: '2-digit', minute: '2-digit' }) : ''
}
function formatTime(utc: string | null | undefined) {
  return utc ? new Date(utc).toLocaleString(locale.value) : '—'
}

/** background：续读期间保留仍在有效期内的数字，读取失败或无权时才清除。 */
async function refreshCard(key: MetricKey, background = false) {
  if (background && requests.has(key)) return
  const keep = background && availability(key) === 'READY'
  requests.get(key)?.abort()
  const request = new AbortController()
  requests.set(key, request)
  const identity = identityStamp()
  if (!keep) {
    states[key] = 'LOADING'
    delete cards[key]
  }
  try {
    const result = await dashboardLane(() => workspaceMetricsApi.getCard(key, request.signal), request.signal)
    if (request.signal.aborted || requests.get(key) !== request || identity !== identityStamp()) return
    if (result.definition.key !== key || result.definition.version !== '1' ||
        (result.availability === 'READY' && (!Number.isSafeInteger(result.value) || Number(result.value) < 0 || !result.queryRef))) {
      states[key] = 'UNAVAILABLE'
      return
    }
    now.value = Date.now()
    cards[key] = result
    states[key] = result.availability
  } catch {
    if (!request.signal.aborted && requests.get(key) === request && identity === identityStamp()) {
      states[key] = 'UNAVAILABLE'
      delete cards[key]
    }
  } finally {
    if (requests.get(key) === request) requests.delete(key)
  }
}
function refresh() {
  if (localStorage.getItem('cp6_authed') !== '1') return
  void Promise.all(metricKeys.map(key => refreshCard(key)))
}
function renew(keys: readonly MetricKey[] = metricKeys) {
  if (localStorage.getItem('cp6_authed') !== '1') return
  void Promise.all(keys.map(key => refreshCard(key, true)))
}
/** 页面可见时，在到期前续读一次；隐藏页面不请求，回到前台时由 focus 续读。 */
function renewExpiring() {
  if (document.visibilityState !== 'visible') return
  const expiring = metricKeys.filter(key => availability(key) === 'READY' && Date.parse(cards[key]?.staleAfterUtc ?? '') - now.value <= renewBeforeMs)
  if (expiring.length) renew(expiring)
}

async function readCrmEntry() {
  if (localStorage.getItem('cp6_authed') !== '1') return
  crmRequest?.abort()
  const request = new AbortController()
  crmRequest = request
  const expected = identityStamp()
  try {
    const result = await workspaceMetricsApi.crmEntry(request.signal)
    if (request !== crmRequest || request.signal.aborted || expected !== identityStamp()) return
    if (result.featureRef !== 'CRM.Workspace') return
    if (result.availability === 'READY') {
      const target = new URL(result.target)
      if (target.protocol !== 'https:' || target.host !== result.host || target.pathname !== '/crm' ||
          target.username || target.password || target.search || target.hash) return
    }
    crmEntry.value = result
  } catch {
    if (request === crmRequest) crmEntry.value = undefined
  }
}

function updateContext() {
  const next = identityStamp()
  if (next === stamp) return
  stamp = next
  reset()
  refresh()
  void readCrmEntry()
}
function reset() {
  crmRequest?.abort()
  crmRequest = undefined
  crmEntry.value = undefined
  requests.forEach(request => request.abort())
  requests.clear()
  for (const key of metricKeys) {
    delete cards[key]
    delete states[key]
  }
}
function menuUpdated(event: Event) {
  // 首次取得菜单版本时，刚发出的读取已按当前权限核对，不重复请求。
  if (event instanceof CustomEvent && event.detail?.initial) return
  requests.forEach(request => request.abort())
  refresh()
}
function onFocus() {
  if (stamp !== identityStamp()) return updateContext()
  now.value = Date.now()
  renew()
}
onMounted(() => {
  window.addEventListener(AUTH_EVENT, updateContext)
  window.addEventListener('storage', updateContext)
  window.addEventListener('focus', onFocus)
  window.addEventListener('cp6-menu-updated', menuUpdated)
  window.addEventListener('cp6-workspace-authority-changed', menuUpdated)
  refreshTimer = window.setInterval(() => { now.value = Date.now(); renewExpiring() }, 1000)
  refresh()
  void readCrmEntry()
})
onUnmounted(() => {
  window.removeEventListener(AUTH_EVENT, updateContext)
  window.removeEventListener('storage', updateContext)
  window.removeEventListener('focus', onFocus)
  window.removeEventListener('cp6-menu-updated', menuUpdated)
  window.removeEventListener('cp6-workspace-authority-changed', menuUpdated)
  window.clearInterval(refreshTimer)
  reset()
})
defineExpose({ refresh, renew })
</script>

<style scoped>
.workspace-toolbar { display: flex; flex-wrap: wrap; align-items: flex-start; justify-content: space-between; gap: 10px 16px; }
.workspace-crm, .workspace-crm-state { padding: 8px 0; font-size: var(--cp-fs-xs); font-weight: 700; }
.workspace-crm { color: var(--cp-brand-deep); }
.workspace-crm-state { color: var(--cp-muted); }
.workspace-metrics { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 16px; }
.metric-link { color: var(--cp-brand-deep); font-weight: 800; text-decoration: none; }
.metric-link:hover { text-decoration: underline; }
.metric-time { margin-left: auto; }
.metric-retry { margin-left: auto; padding: 0; border: 0; background: none; color: var(--cp-brand-deep); font: inherit; font-weight: 800; cursor: pointer; }
@media (max-width: 1180px) { .workspace-metrics { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
