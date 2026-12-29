<template>
  <section data-test="analysis" aria-label="仓储分析">
    <h4>库存月报</h4>
    <p>按各站点当月首日到业务截止时点统计。仅含所选库存池，调拨在调出、调入池分别列示。退货计入入库，更正计入有符号调整。</p>
    <p v-for="c in value.calendars" :key="c.warehouse">
      {{ c.warehouse }} · {{ c.day ?? reason(c.reason) }} {{ c.zone }} {{ c.revision }}
    </p>
    <div class="grid"><table>
      <thead><tr><th>仓库 / 产品</th><th>货主 / 单位（版）</th><th>月初</th><th>入库</th><th>其中退货</th><th>出库</th><th>调拨净额</th><th>调整</th><th>期末</th><th>差异说明</th></tr></thead>
      <tbody><tr v-for="m in value.months" :key="m.poolId">
        <td :title="m.poolId">{{ m.warehouse }} / {{ m.product }}</td>
        <td>{{ m.ownerCode ?? m.owner }} / {{ m.unit ?? '未知' }} {{ m.unitVersion }}</td>
        <td v-for="(n,i) in [m.opening,m.inbound,m.returns,m.outbound,m.transferNet,m.adjustment,m.closing]" :key="i">{{ n ?? '未知' }}</td>
        <td>{{ reason(m.reason) }}</td>
      </tr></tbody>
    </table></div>
    <details open>
      <summary>ABC 分级 · {{ value.algorithm }}</summary>
      <p>数量按货主、基本单位和版本分组。频次按实际出库发生去重，同分按产品所属方和编号排序。含末项累计占比不超过 80% 为 A，不超过 95% 为 B，其余为 C。单品占 100% 时为 C。仅供分析。</p>
      <div class="grid"><table>
        <thead><tr><th>指标</th><th>产品</th><th>货主 / 单位（版）</th><th>得分</th><th>累计</th><th>分母</th><th>名次</th><th>等级或原因</th></tr></thead>
        <tbody><tr v-for="(r,i) in value.abc" :key="i">
          <td>{{ r.metric === 'QUANTITY' ? '出库量' : '出库频次' }}</td>
          <td>{{ r.product }} · {{ r.productOwner }} / {{ r.productId }}</td>
          <td>{{ r.ownerCode ?? r.owner ?? '跨单位' }} {{ r.unit }} {{ r.unitVersion }}</td>
          <td>{{ r.score ?? '未知' }}</td><td>{{ r.cumulative ?? '—' }}</td><td>{{ r.denominator ?? '未知' }}</td>
          <td>{{ r.rank ?? '—' }}</td><td>{{ r.grade ?? reason(r.state) }}</td>
        </tr></tbody>
      </table></div>
    </details>
    <details>
      <summary>原始库龄与呆滞 · 共 {{ value.totalRanges }} 段</summary>
      <p>按原始入管日计算库龄。搬动和需求消费分别判断，达到 {{ value.idleDays }} 天列为呆滞。随库存依据一起翻页。</p>
      <div class="grid"><table>
        <thead><tr><th>仓库 / 产品</th><th>原根与区间</th><th>数量</th><th>库龄</th><th>当前位置停留</th><th>搬动呆滞</th><th>消费呆滞</th></tr></thead>
        <tbody><tr v-for="(r,i) in value.ranges" :key="i">
          <td>{{ pools.get(r.poolId)?.warehouse }} / {{ pools.get(r.poolId)?.product }}</td>
          <td>{{ r.rootId }} [{{ r.from }}, {{ r.to }})</td><td>{{ r.quantity }} {{ pools.get(r.poolId)?.unit }}</td>
          <td :title="r.receivedAt ?? ''">{{ buckets[r.bucket] }} {{ days(r.ageDays) }}</td>
          <td :title="r.enteredAt ?? ''">{{ days(r.locationDays) || '未知' }}</td><td>{{ idle(r.handlingIdle) }}</td>
          <td :title="r.demandAt ?? ''">{{ idle(r.demandIdle) }}</td>
        </tr></tbody>
      </table></div>
    </details>
    <details>
      <summary>桥接健康 · 最近 30 天</summary>
      <p>创建窗口 [{{ bridge.start }}, {{ bridge.end }})，状态观察于 {{ bridge.observedAt ?? '未知' }}。运输成功不能证明业务成功，人工补偿不计成功。</p>
      <p v-for="[label,rate] in rates" :key="label">{{ label }} ·
        {{ rate.rate === null ? reason(rate.state) : rate.numerator + ' / ' + rate.denominator + '（比率 ' + rate.rate + '）' }}
      </p>
      <p>失败待重试 {{ bridge.failedRetryQueue ?? '未知' }}，待处理 {{ bridge.pending ?? '未知' }}，在途 {{ bridge.inFlight ?? '未知' }}，死信 {{ bridge.dead ?? '未知' }}，应用未知 {{ bridge.applicationUnknown ?? '未知' }}</p>
      <p v-if="bridge.cut">来源 {{ bridge.schema }} · {{ bridge.cut }} · {{ bridge.digest }}</p>
      <p v-if="bridge.recent.length">最近样本（最多 10 条）</p>
      <p v-for="e in bridge.recent" :key="e.id">{{ e.createdAt }} · {{ e.id }} · {{ e.transport }} / {{ e.application }}</p>
    </details>
  </section>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import type { WarehouseAnalysis } from '@/types/wms/reportAnalytics'
const props = defineProps<{ value: WarehouseAnalysis; reason: (code: string | null) => string }>()
const pools = computed(() => new Map(props.value.months.map(m => [m.poolId,m])))
const bridge = computed(() => props.value.bridge)
const rates = computed(() => [['运输成功',bridge.value.transport],['业务成功',bridge.value.business],['应用成功',bridge.value.application]] as const)
const buckets: Record<string,string> = { D0_30:'0–30 天', D31_60:'31–60 天', D61_90:'61–90 天', OVER_90:'超过 90 天', UNKNOWN:'来源未知', FUTURE_ANOMALY:'日期在未来' }
const idle = (v: boolean | null) => v === null ? '未知' : v ? '是' : '否'
const days = (v: number | null) => v === null ? '' : v + ' 天'
</script>

<style scoped>
h4, details { margin: 14px 0 6px; }
summary { cursor: pointer; font-weight: 600; }
p { margin: 4px 0; line-height: 1.7; color: var(--el-text-color-regular); overflow-wrap: anywhere; }
.grid { overflow: auto; max-height: 340px; }
table { width: 100%; border-collapse: collapse; font-variant-numeric: tabular-nums; white-space: nowrap; }
td, th { padding: 8px 12px; text-align: right; border-bottom: 1px solid var(--el-border-color-lighter); }
td:first-child, th:first-child { text-align: left; }
th { position: sticky; top: 0; background: var(--el-fill-color-light); }
</style>
