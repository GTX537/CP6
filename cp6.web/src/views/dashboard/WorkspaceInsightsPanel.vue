<template>
  <section class="insights" :aria-label="t('经营图表')">
    <template v-if="canReadProduction">
      <article class="card" data-insight="trend">
        <header class="card-head">
          <h2><el-icon class="i"><TrendCharts /></el-icon>{{ t('近 14 天产量') }}</h2>
          <small v-if="production">{{ t('良品合计') }} <b class="num">{{ quantity(goodTotal) }}</b></small>
        </header>
        <p v-if="!production" class="load-state" role="status">{{ stateText(productionState.status) }}</p>
        <p v-else-if="!goodTotal" class="load-state">{{ t('dashboard.noData') }}</p>
        <div v-else class="trend">
          <div class="plot">
            <span v-for="tick in 3" :key="tick" class="grid" :style="{ bottom: (tick - 1) * 50 + '%' }">
              <em class="num">{{ compact(trendMax * (tick - 1) / 2) }}</em>
            </span>
            <div class="slots">
              <div v-for="(day, index) in production.trend" :key="day.date" class="slot" tabindex="0" role="img"
                :aria-label="dayText(day)" @mouseenter="active = index" @mouseleave="active = -1" @focus="active = index" @blur="active = -1">
                <i v-if="day.goodQty > 0" :style="{ height: day.goodQty / trendMax * 100 + '%' }" />
                <div v-if="active === index" class="tip" :class="{ left: index > production.trend.length / 2 }">
                  <small>{{ day.date.slice(0, 10) }}</small>
                  <span><b class="num">{{ quantity(day.goodQty) }}</b> {{ t('良品') }}</span>
                  <span><b class="num">{{ quantity(day.defectQty) }}</b> {{ t('不良') }}</span>
                  <span><b class="num">{{ rateText(day) }}</b> {{ t('不良率') }}</span>
                </div>
              </div>
            </div>
          </div>
          <div class="days num"><span v-for="(day, index) in production.trend" :key="day.date">{{ index % 2 ? '' : shortDate(day.date) }}</span></div>
          <details class="table-view">
            <summary>{{ t('查看数据表') }}</summary>
            <table>
              <thead><tr><th>{{ t('日期') }}</th><th>{{ t('良品') }}</th><th>{{ t('不良') }}</th><th>{{ t('不良率') }}</th></tr></thead>
              <tbody>
                <tr v-for="day in production.trend" :key="day.date">
                  <td>{{ day.date.slice(0, 10) }}</td><td>{{ quantity(day.goodQty) }}</td><td>{{ quantity(day.defectQty) }}</td><td>{{ rateText(day) }}</td>
                </tr>
              </tbody>
            </table>
          </details>
        </div>
      </article>
    </template>

    <article class="card" data-insight="delivery">
      <header class="card-head"><h2><el-icon class="i"><Van /></el-icon>{{ t('未出货订单交期') }}</h2></header>
      <p v-if="!delivery" class="load-state" role="status">{{ stateText(deliveryState.status) }}</p>
      <DonutChart v-else :segments="deliverySegments" :center-label="t('未出货')">
        <template #empty><span>{{ t('dashboard.noData') }}</span></template>
      </DonutChart>
    </article>

    <template v-if="canReadProduction">
      <article class="card" data-insight="process">
        <header class="card-head">
          <h2><el-icon class="i"><SetUp /></el-icon>{{ t('工序进度') }}</h2>
          <div class="legend"><span v-for="part in processParts" :key="part.key"><i :style="{ background: part.color }" />{{ t(part.label) }}</span></div>
        </header>
        <p v-if="!production" class="load-state" role="status">{{ stateText(productionState.status) }}</p>
        <p v-else-if="!production.processes.length" class="load-state">{{ t('dashboard.noData') }}</p>
        <div v-else class="rows">
          <div v-for="row in production.processes" :key="row.processCd" class="row">
            <span class="name">{{ row.processName || row.processCd }}</span>
            <div class="stack" role="img" :aria-label="processText(row)" :title="processText(row)">
              <template v-for="part in processParts" :key="part.key">
                <i v-if="row[part.key] > 0" :style="{ flexGrow: row[part.key], background: part.color }" />
              </template>
            </div>
            <span class="value num">{{ row.completed }} / {{ row.completed + row.inProgress + row.notStarted }}</span>
          </div>
        </div>
      </article>

      <article class="card" data-insight="defects">
        <header class="card-head"><h2><el-icon class="i"><Warning /></el-icon>{{ t('不良数量排行') }}</h2></header>
        <p v-if="!production" class="load-state" role="status">{{ stateText(productionState.status) }}</p>
        <p v-else-if="!production.defects.length" class="load-state">{{ t('dashboard.noData') }}</p>
        <div v-else class="rows">
          <div v-for="row in production.defects" :key="row.categoryCd" class="row">
            <span class="name">{{ row.categoryName || row.categoryCd }}</span>
            <div class="stack plain"><i :style="{ width: (defectMax ? row.qty / defectMax * 100 : 0) + '%', background: 'var(--cp-chart-1)' }" /></div>
            <span class="value num">{{ quantity(row.qty) }}</span>
          </div>
        </div>
      </article>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { SetUp, TrendCharts, Van, Warning } from '@element-plus/icons-vue'
import { orderApi } from '@/api/erp/order'
import { mesDashboardApi } from '@/api/mes/mes'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import type { DailyTrendDto, ProcessProgressDto } from '@/types/mes/mes'
import DonutChart from './components/DonutChart.vue'
import { dashboardLane } from './dashboardRequestLane'
import { createDashboardLoader, parseUnshipped, type LoadStatus } from './dashboardLoadState'
import { axisMax, defectRate, parseProductionInsights, productionInsightPermission } from './workspaceInsights'

const { t, locale } = useI18n()
const permission = usePermissionStore()
const canReadProduction = computed(() => permission.has(productionInsightPermission))
const active = ref(-1)

const productionLoader = createDashboardLoader(parseProductionInsights)
const deliveryLoader = createDashboardLoader(value => {
  const [all, overdue] = (value as unknown[]).map(parseUnshipped)
  // 两次读取之间订单可能变化，不能让未超期数变成负数。
  return { total: Math.max(all!.total, overdue!.total), overdue: overdue!.total }
})
const productionState = productionLoader.state
const deliveryState = deliveryLoader.state
const production = computed(() => productionState.value.data)
const delivery = computed(() => deliveryState.value.data)

const goodTotal = computed(() => production.value?.trend.reduce((sum, day) => sum + day.goodQty, 0) ?? 0)
const trendMax = computed(() => axisMax(Math.max(0, ...(production.value?.trend.map(day => day.goodQty) ?? []))))
const defectMax = computed(() => Math.max(0, ...(production.value?.defects.map(row => row.qty) ?? [])))
const deliverySegments = computed(() => delivery.value ? [
  { label: t('未超期'), value: delivery.value.total - delivery.value.overdue, color: 'var(--cp-chart-1)' },
  { label: t('dashboard.unshipped.overdue'), value: delivery.value.overdue, color: 'var(--cp-danger)' },
] : [])
const processParts = [
  { key: 'completed', label: '已完成', color: 'var(--cp-chart-1)' },
  { key: 'inProgress', label: '进行中', color: 'var(--cp-warn)' },
  { key: 'notStarted', label: '未开始', color: 'var(--cp-faint)' },
] as const

const quantity = (value: number) => value.toLocaleString(locale.value)
const compact = (value: number) => new Intl.NumberFormat(locale.value, { notation: 'compact', maximumFractionDigits: 1 }).format(value)
const shortDate = (date: string) => date.slice(5, 10).replace('-', '/')
function rateText(day: DailyTrendDto) {
  const rate = defectRate(day)
  return rate === null ? '—' : rate.toFixed(2) + '%'
}
function dayText(day: DailyTrendDto) {
  return `${day.date.slice(0, 10)} ${t('良品')} ${quantity(day.goodQty)}, ${t('不良')} ${quantity(day.defectQty)}, ${t('不良率')} ${rateText(day)}`
}
function processText(row: ProcessProgressDto) {
  return `${row.processName || row.processCd}: ` + processParts.map(part => `${t(part.label)} ${row[part.key]}`).join(', ')
}
function stateText(status: LoadStatus) {
  if (status === 'loading') return `${t('加载')}…`
  return status === 'forbidden' ? t('当前无权查看') : t('来源暂不可用')
}

let stamp = identityStamp()
const sameIdentity = () => stamp === identityStamp()
function loadProduction() {
  if (!canReadProduction.value) return productionLoader.invalidate()
  return productionLoader.load(() => Promise.all([
    dashboardLane(() => mesDashboardApi.dailyTrend(14)), dashboardLane(() => mesDashboardApi.processProgress()), dashboardLane(() => mesDashboardApi.defectTop5()),
  ]), sameIdentity)
}
function loadDelivery() {
  const query = { page: 1, pageSize: 1, sortField: 'deliveryDate', sortOrder: 'asc' } as const
  return deliveryLoader.load(() => Promise.all([
    dashboardLane(() => orderApi.searchUnshipped({ ...query })), dashboardLane(() => orderApi.searchUnshipped({ ...query, onlyOverdue: true })),
  ]), sameIdentity)
}
function refresh() {
  if (localStorage.getItem('cp6_authed') !== '1') return
  void loadProduction()
  void loadDelivery()
}
function updateContext() {
  if (sameIdentity()) return
  stamp = identityStamp()
  productionLoader.invalidate()
  deliveryLoader.invalidate()
  refresh()
}
watch(canReadProduction, () => { void loadProduction() })
onMounted(() => {
  window.addEventListener(AUTH_EVENT, updateContext)
  window.addEventListener('storage', updateContext)
  refresh()
})
onUnmounted(() => {
  window.removeEventListener(AUTH_EVENT, updateContext)
  window.removeEventListener('storage', updateContext)
  productionLoader.dispose()
  deliveryLoader.dispose()
})
defineExpose({ refresh })
</script>

<style scoped>
.insights { --cp-chart-1: #0FA3AF; display: grid; grid-template-columns: minmax(0, 1.62fr) minmax(0, 1fr); gap: 18px; }
.card { display: flex; flex-direction: column; min-width: 0; background: var(--cp-card); border-radius: var(--cp-r-lg); box-shadow: var(--cp-shadow-1); }
.card-head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 8px 12px; padding: 16px 20px; border-bottom: 1px solid var(--cp-line-soft); }
.card-head h2 { display: flex; align-items: center; gap: 9px; margin: 0; color: var(--cp-ink); font-size: var(--cp-fs-lg); font-weight: 800; }
.card-head .i { color: var(--cp-brand-deep); font-size: 16px; }
.card-head small { color: var(--cp-muted); font-size: var(--cp-fs-xs); font-weight: 700; }
.card-head small b { color: var(--cp-ink); }
.card > :last-child:not(.card-head) { margin-block: auto; }
.load-state { margin: 0; padding: 32px 20px; color: var(--cp-muted); text-align: center; }

.trend { padding: 26px 20px 14px; }
.plot { position: relative; height: 168px; margin-left: 44px; }
.grid { position: absolute; inset-inline: 0; border-top: 1px solid var(--cp-line); }
.grid em { position: absolute; right: calc(100% + 8px); top: -8px; color: var(--cp-text); font-size: var(--cp-fs-2xs); font-style: normal; white-space: nowrap; }
.slots { position: absolute; inset: 0; display: flex; }
.slot { position: relative; flex: 1; display: flex; align-items: flex-end; justify-content: center; outline: none; }
.slot > i { width: min(24px, 62%); border-radius: 4px 4px 0 0; background: var(--cp-chart-1); transition: filter var(--cp-t-fast); }
.slot:hover > i, .slot:focus-visible > i { filter: brightness(1.12); }
.slot:focus-visible { background: var(--cp-brand-bg); }
.tip { position: absolute; z-index: 2; left: 70%; top: 0; display: grid; gap: 3px; padding: 9px 12px; border-radius: var(--cp-r-sm); background: var(--cp-card); box-shadow: var(--cp-shadow-2); color: var(--cp-text); font-size: var(--cp-fs-xs); white-space: nowrap; pointer-events: none; }
.tip.left { left: auto; right: 70%; }
.tip b { color: var(--cp-ink); font-size: var(--cp-fs-base); }
.days { display: flex; margin: 7px 0 0 44px; color: var(--cp-text); font-size: var(--cp-fs-2xs); }
.days span { flex: 1; text-align: center; white-space: nowrap; }
.table-view { margin-top: 10px; font-size: var(--cp-fs-xs); }
.table-view summary { width: max-content; color: var(--cp-brand-deep); cursor: pointer; font-weight: 700; }
.table-view table { width: 100%; margin-top: 8px; border-collapse: collapse; font-variant-numeric: tabular-nums; }
.table-view :is(th, td) { padding: 5px 8px; border-bottom: 1px solid var(--cp-line-soft); text-align: right; }
.table-view :is(th, td):first-child { text-align: left; }

.legend { display: flex; flex-wrap: wrap; gap: 6px 14px; color: var(--cp-text); font-size: var(--cp-fs-xs); font-weight: 700; }
.legend span { display: inline-flex; align-items: center; gap: 6px; }
.legend i { width: 9px; height: 9px; border-radius: 2.5px; }
.rows { display: grid; gap: 16px; padding: 20px; }
.row { display: grid; grid-template-columns: 7.5em minmax(0, 1fr) 5.5em; align-items: center; gap: 12px; font-size: var(--cp-fs-base); }
.name { overflow: hidden; color: var(--cp-ink); font-weight: 700; text-overflow: ellipsis; white-space: nowrap; }
.stack { display: flex; gap: 2px; height: 12px; }
.stack i { flex: 0 1 0; min-width: 3px; }
.stack i:last-child { border-radius: 0 4px 4px 0; }
.stack.plain i { flex: none; }
.value { color: var(--cp-ink); font-weight: 800; text-align: right; }

@media (max-width: 1180px) { .insights { grid-template-columns: minmax(0, 1fr); } }
@media (max-width: 767px) { .row { grid-template-columns: 5.5em minmax(0, 1fr) 4.8em; gap: 8px; } }
</style>
