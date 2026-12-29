<template>
  <section v-if="allowed" class="snapshot" aria-labelledby="snapshot-title">
    <header>
      <div>
        <h3 id="snapshot-title">固定库存报表</h3>
        <p>仅统计所选库存池。库存、运营单据各自冻结，跨来源不保证同一时刻。</p>
      </div>
      <button v-if="editable" type="button" :disabled="busy || !visiblePools.length" @click="useVisible">选入本页库存池</button>
    </header>
    <div v-if="pending" class="pending">
      <span>{{ pending.resource === 'reports' ? '报表' : '导出' }}原编号 <code>{{ pending.id }}</code></span>
      <span v-if="recovery === 'rejected'">已登记并确定拒绝，修改条件后可另建报表。</span>
      <span v-if="pending.resource === 'exports'">{{ pending.body.format }} · 原快照 {{ pending.body.reportId }}</span>
      <button type="button" data-test="recover" :disabled="busy || !mayRecover" @click="recover">
        {{ recovery === 'resume' ? '继续原请求' : recovery === 'retry' || recovery === 'edit' ? '原键同体重试' : '查回原结果' }}
      </button>
      <button v-if="canResolve" type="button" data-test="resolve" :disabled="busy || !mayRecover"
              @click="resolveRegistration">核对登记后修改</button>
      <button v-if="canDefer" type="button" data-test="defer" :disabled="busy" @click="defer">移入待查</button>
      <span v-if="!mayRecover">{{ reason('REPORT_PERMISSION_REQUIRED') }}</span>
      <button v-if="pending.resource === 'exports'" type="button" :disabled="busy"
              @click="open(pending.body.reportId)">查看导出原快照</button>
    </div>
    <section v-if="waiting.length" aria-label="待查编号">
      <h4>待查编号</h4>
      <p>结果未知，编号已保留，恢复权限后可再查。</p>
      <div v-for="op in waiting" :key="op.id" class="pending">
        <span>{{ op.resource === 'reports' ? '报表' : op.body.format + ' 导出' }} <code>{{ op.id }}</code></span>
        <button type="button" data-test="recheck" :disabled="busy || !canRead(op)" @click="recheck(op)">按原编号再查</button>
      </div>
    </section>
    <button v-if="!ready && notice" type="button" data-test="retry-scope" @click="restore()">重新查询身份和存档</button>
    <template v-if="editable">
      <form @submit.prevent="create">
        <label>报表内容
          <select v-model="definition" data-test="definition">
            <option value="STOCK_POSITION/1">库存与运营单据</option>
            <option value="WAREHOUSE_ANALYTICS/2">仓储分析（月报、ABC、库龄与呆滞、桥接健康）</option>
          </select>
        </label>
        <label>报表口径
          <select v-model="mode" data-test="mode">
            <option value="CURRENT">当前库存</option>
            <option v-if="historical" value="ORIGINAL_KNOWN">当时已知</option>
            <option v-if="historical" value="RESTATED">更正后重算</option>
          </select>
        </label>
        <label class="wide">库存池编号（多个用逗号分隔）
          <input v-model="poolText" data-test="pools" required placeholder="可从下方当前库存页选入" />
        </label>
        <label v-if="mode !== 'CURRENT'">业务截止时间（UTC）
          <input v-model="when" data-test="when" type="datetime-local" step="0.001" required />
        </label>
        <label v-if="mode === 'ORIGINAL_KNOWN'" class="wide">原报表编号
          <input v-model="previous" data-test="previous" required />
        </label>
        <label class="wide">已授权用途的库存切点编号
          <input v-model="cut" data-test="cut" :required="mode === 'RESTATED'" :placeholder="mode === 'RESTATED' ? '重算须先载入准确用途' : '留空则不评估可用量'" />
        </label>
        <button v-if="cut" type="button" :disabled="busy" @click="selectContext">核对用途</button>
        <button class="primary" type="submit" data-test="create" :disabled="busy || (!!cut && !context)">
          {{ recovery === 'rejected' ? '提交更正稿' : '生成报表' }}
        </button>
      </form>
      <p v-if="context">已核实 {{ context.requestedUse.action }} · {{ context.requestedUse.purposeRef.id }} · 版本 {{ context.requestedUse.purposeRef.version }}</p>
    </template>
    <form v-if="ready" @submit.prevent="open()">
      <label class="wide">按报表编号查回
        <input v-model="lookup" data-test="lookup" placeholder="已保存的报表编号" required />
      </label>
      <button type="submit" :disabled="busy">打开原快照</button>
    </form>
    <p v-if="notice" role="alert">{{ notice }}</p>
    <p v-if="busy" role="status">正在核对原件和当前权限…</p>
    <article v-if="page" data-test="snapshot">
      <header>
        <strong>{{ names[page.request.mode] }} · {{ page.state === 'READY_PARTIAL' ? '部分已知' : '完整' }}</strong>
        <code>{{ page.operationId }}</code>
      </header>
      <p>业务截止 {{ page.asOf }} · 库存观察 {{ page.source.observedAt }} · 共 {{ page.totalRows }} 行</p>
      <p v-if="page.reasons.length">{{ page.reasons.map(reason).join('，') }}</p>
      <ReportWarehouseAnalysis v-if="page.analysis" :value="page.analysis" :reason="reason" />
      <div class="grid">
        <table>
          <thead><tr><th>仓库 / 位置</th><th>产品 / 批次</th><th>货主</th><th>单位</th><th>数量</th><th>分配量</th><th>可用量</th><th>金额</th></tr></thead>
          <tbody>
            <tr v-for="row in page.rows" :key="[row.poolId,row.position,row.account].join(':')">
              <td>{{ row.warehouse }} / {{ row.location ?? names[row.position] }}</td>
              <td>{{ row.product }} / {{ row.lot || '无批次' }}</td>
              <td>{{ names[row.owner] ?? '未知' }} {{ row.ownerCode }}</td><td>{{ row.unit ?? '未知' }} {{ row.unitVersion }}</td>
              <td :title="reason(row.quantityReason)">{{ row.quantity ?? '未知' }}</td>
              <td :title="reason(row.controlReason)">{{ row.allocated ?? (row.position === 'LOCATION' ? '未知' : '不适用') }}</td>
              <td :title="reason(row.controlReason)">{{ row.free ?? (row.freeState === 'NOT_EVALUATED' ? '未评估' : '未知') }}</td>
              <td :title="reason(row.valueReason)">{{ row.value ?? '未知' }} {{ row.currency }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <p v-for="(total,i) in page.totals" :key="i">
        {{ names[total.owner] }} {{ total.ownerCode }} · {{ names[total.position] }}合计
        <strong>{{ total.quantity ?? '未知' }} {{ total.unit }}</strong>（版本 {{ total.unitVersion }}）
      </p>
      <details>
        <summary>运营单据 · {{ page.cardsObservedAt ?? '历史不可用' }}</summary>
        <p>按整仓统计。待审批属于未结盘点，不重复累加。</p>
        <p v-for="card in page.cards" :key="card.metric + card.warehouse">
          {{ card.warehouse }} {{ card.localDate }} {{ names[card.metric] }} · {{ card.count ?? '未知' }}
          {{ reason(card.reason) }}
        </p>
      </details>
      <details>
        <summary>来源与用途 · 第 {{ page.offset / 100 + 1 }} 页（共 {{ page.totalEvidence }} 条依据）</summary>
        <pre>{{ JSON.stringify({ definition: page.request.definition, context: page.request.context, stock: page.source }, null, 2) }}</pre>
        <details v-for="(item,i) in page.evidence" :key="i">
          <summary>{{ item.kind }} · {{ item.owner }} · {{ item.id }} · {{ item.signedQuantity }}</summary>
          <pre>{{ JSON.stringify(item, null, 2) }}</pre>
        </details>
      </details>
      <footer>
        <button type="button" :disabled="busy || page.offset === 0" @click="turn(-1)">上一页</button>
        <button type="button" :disabled="busy || !page.nextCursor" @click="turn(1)">下一页</button>
        <template v-if="canExport">
          <button type="button" data-test="csv" :disabled="busy || !editable" @click="generate('CSV')">生成完整 CSV</button>
          <button type="button" data-test="json" :disabled="busy || !editable" @click="generate('JSON')">生成完整 JSON</button>
        </template>
      </footer>
    </article>
    <div v-if="file && canExport" class="pending">
      <span>{{ file.format }} · {{ file.rowCount }} 行 · {{ file.byteCount }} 字节 · 有效至 {{ file.expiresAt }}</span>
      <button type="button" data-test="download" :disabled="busy || !editable" @click="download">校验并下载</button>
      <code>SHA-256 {{ file.sha256 }}</code>
    </div>
  </section>
</template>

<script setup lang="ts">
import { useReportAnalytics } from './useReportAnalytics'
import ReportWarehouseAnalysis from './ReportWarehouseAnalysis.vue'
const props = defineProps<{ visiblePools: string[] }>()
const { definition, poolText, mode, when, previous, cut, lookup, context, notice, busy, pending, page, file, recovery,
  allowed, historical, canExport, editable, mayRecover, canResolve, resolveRegistration,
  ready, restore, canDefer, defer, waiting, recheck, canRead,
  selectContext, create, recover, open, turn, generate, download, reason } = useReportAnalytics()
const names: Record<string,string> = {
  CURRENT:'当前库存', ORIGINAL_KNOWN:'当时已知', RESTATED:'更正后重算', SELF:'自有', CUSTOMER:'客户',
  VMI:'供应商寄售', SUPPLIER:'供应商', UNKNOWN:'未知', LOCATION:'仓内', TRANSIT:'在途', EXTERNAL:'外部存放',
  CONSUMED:'已消耗', VOID:'作废', INBOUND_PLANS_TODAY:'今日入库计划', SHIPPING_PLANS_TODAY:'今日发运计划',
  STOCKTAKES_OPEN:'未结盘点', STOCKTAKES_AWAITING_APPROVAL:'待审批盘点',
}
function useVisible() { poolText.value = props.visiblePools.join(', ') }
</script>

<style scoped>
.snapshot { margin: 0 0 20px; padding: 18px; border: 1px solid var(--el-border-color); border-radius: 8px; color: var(--el-text-color-primary); }
header, form, footer, .pending { display: flex; flex-wrap: wrap; align-items: end; gap: 12px; margin: 12px 0; }
header { align-items: center; justify-content: space-between; margin-top: 0; }
h3, p { margin: 0; }
p, label, summary { font-size: 14px; line-height: 1.8; }
p { color: var(--el-text-color-regular); }
label { display: grid; gap: 3px; }
.wide { flex: 1 1 260px; }
input, select, button { box-sizing: border-box; min-width: 0; background: var(--el-bg-color); color: inherit; padding: 7px 10px; border: 1px solid var(--el-border-color); border-radius: 5px; font: inherit; }
button, summary { cursor: pointer; }
button:disabled { opacity: .55; cursor: default; }
.primary { background: var(--el-color-primary); color: white; border-color: transparent; }
button:hover:not(:disabled) { border-color: var(--el-color-primary); }
article { margin-top: 16px; padding-top: 16px; border-top: 1px solid var(--el-border-color); }
.grid, pre { overflow: auto; max-height: 340px; margin: 12px 0; }
table { width: 100%; border-collapse: collapse; font-size: 14px; font-variant-numeric: tabular-nums; white-space: nowrap; }
td, th { padding: 9px 12px; text-align: left; border-bottom: 1px solid var(--el-border-color-lighter); }
th { background: var(--el-fill-color-light); position: sticky; top: 0; }
details { margin-top: 10px; overflow-wrap: anywhere; }
code { overflow-wrap: anywhere; }
[role=alert] { color: var(--el-color-danger); }
</style>
