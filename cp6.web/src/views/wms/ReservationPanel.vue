<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useReservationDesk } from './reservationDesk'

const d = useReservationDesk()
const { t } = useI18n({useScope:'local',messages:{'zh-CN':{
  QUALITY_BLOCKED:'质量状态已变化，请核对原背书和质量记录。',
  USE_FENCED:'所选份额已停止新使用，原占用仍受保护。',
  USE_FENCE_CHANGED:'关闭依据已更新，请查回原动作，核对最新围栏和来源决定。',
  USE_OUTCOME_UNKNOWN:'下游使用尚未查清，请按原执行键核对并重新检查围栏。',
  RELEASE_DECISION_INVALID:'处置决定与当前份额不符或已失效，请核对来源原件。',
  RELEASE_RANGE_CONFLICT:'所选区间已改变，请刷新未耗份额并核对决定。',
  CONSUMED_NOT_RELEASABLE:'所选范围含已耗份额，请核对真实发料结果。',
  REQUEST_EXPIRED:'预留已到期，新使用已停止，原占用仍保留。',
  RESERVATION_EXPIRED:'预留已到期，请登记处置事项。',
  RESERVATION_NOT_EXPIRED:'当前预留尚未到期。',
  SOURCE_CURRENT_UNKNOWN:'当前来源依据不完整，原占用仍保留。',
  STOCK_CLAIM_VERSION_CONFLICT:'预留版本已变化，请刷新并重新核对份额。',
  STOCK_RANGE_RESTRICTED:'所选区间已受限，原占用仍保留。',
  PLAN_APPROVAL_MISMATCH:'手选批准与当前方案不一致，请按本方案重新申请批准。',
  APPROVAL_REVOKED:'手选批准已撤销，不能提交。',
  DEMAND_SHARE_OVERLAP:'需求份额与已登记请求重叠，请检查原请求。',
  GRANT_EXCEEDED:'累计申请超过授权数量，需核实原额度。',
  REQUEST_CONTENT_CONFLICT:'同一来源编号的正文已改变，请核对原件。',
  STOCK_POOL_VERSION_CONFLICT:'库存行版本已变化，请核对原方案。',
  POOL_STALE:'库存或准入依据已变化，本次未提交。',
  CREATE_REJECTED_FINAL:'原库存方案已终止，没有占用库存。可为原请求另建后继草案。',
  ROUTE_POLICY_EXPIRED:'当前路由已过期，不能新分配。已背书数量保留。',
  ROUTE_POLICY_UNAVAILABLE:'缺少有效路由依据，暂不能分配。',
  ROUTE_POLICY_INACTIVE:'当前路由已停用，不能新分配。',
  ROUTE_POLICY_NOT_STARTED:'当前路由尚未生效，不能新分配。',
  ROUTE_INPUT_UNKNOWN:'路由条件缺少依据，暂不能分配。',
  NO_ROUTE:'没有符合条件的分配路线。',
  TECHNICAL_RETRY:'事务已回滚，可按原键重试。',
  RESULT_UNKNOWN:'尚未确认结果，请查询原操作。',
  RESULT_MISMATCH:'回执不匹配，已保留原操作。',
  SOURCE_UNKNOWN:'当前没有可核实的来源依据，请联系来源负责人。',
  NOT_VISIBLE:'记录不存在或当前不可访问，请核对权限后再查询。',
  STORAGE_UNAVAILABLE:'无法保存恢复信息，本次未发送。',
  SCHEMA_INVALID:'请检查引用、数量和输入格式。',
  SINGLE_LOT_UNSATISFIED:'同一批次不足，无法按当前策略分配。'
}}})
const note = computed(() => d.error || d.plan?.blockingReasons?.[0] || '')
const labels: Record<string,string> = {CREATE_CLAIM:'建立承诺', BACK_CLAIM:'实存背书', ALLOCATE_CLAIM:'分配已有占用',RELEASE_CLAIM:'释放未耗份额'}
const disposition: Record<string,string> = {NONE:'未登记处置',EXPIRED:'已到期，待登记',PENDING:'仍有未处置份额',DRAINING:'正在关闭下游使用',SETTLED:'已处置所选份额'}
const unavailable = computed(() => d.busy || !!d.pending)
const available = computed(() => d.reservation?.current?.evaluatedAction === 'ALLOCATE' &&
  d.reservation.current.validity === 'VALID' && d.reservation.current.reasonCodes?.length === 0)
const allocationBlocked = computed(() => (d.action?.kind === 'ALLOCATE_CLAIM' ||
  d.prepared?.kind === 'ALLOCATE_CLAIM') && !available.value)
const display = (v: unknown) => typeof v === 'string' ? v.replace(/(\.\d*?)0+$/, '$1').replace(/\.$/,'') : '未知'
</script>

<template>
  <section class="reservation" aria-label="库存预留">
    <header>
      <h3>库存预留与分配</h3>
      <button v-if="!d.pending" data-op="reset" @click="d.reset">切换来源</button>
    </header>
    <p v-if="note" role="alert">{{ t(note, '当前操作未完成，请核对来源和准入状态。') }}（{{ note }}）</p>
    <button v-if="d.retry" data-op="retry" :disabled="unavailable" @click="d.retry()">按原键同体重试</button>
    <p v-if="d.busy" role="status">正在核对原件…</p>
    <div v-if="d.pending">
      <p>原操作尚未确认，暂不能重新提交。操作键 {{ d.pending.key }}</p>
      <button :disabled="d.busy" data-op="recover" @click="d.recover">查询原操作</button>
    </div>
    <template v-else>
      <form v-if="!d.request && !d.action && !d.prepared && !d.result && !d.reservation && !d.rejected" @submit.prevent="d.load">
        <p>填写正式 H17 请求的引用。登记后不会扣减可用库存。</p>
        <div class="row">
          <label>来源 Owner<input data-field="owner" v-model.trim="d.form.owner" @input="d.reset" required /></label>
          <label>原件标识<input data-field="id" v-model.trim="d.form.id" @input="d.reset" required /></label>
          <label>版本<input data-field="version" v-model.trim="d.form.version" @input="d.reset" required /></label>
          <label class="digest">摘要<input data-field="digest" v-model.trim="d.form.digest" @input="d.reset" required /></label>
          <button data-op="source" :disabled="d.busy">核对来源</button>
        </div>
        <div v-if="d.source" class="row">
          <span>{{ d.source.request.producer }} / {{ d.source.request.reservationRequestId }}</span>
          <strong>请求 {{ display(d.source.request.requestedBaseQuantity) }}</strong>
          <span>{{ d.source.request.mode === 'BACKED_ONLY' ? '实存承诺' : '获准延后背书' }}</span>
          <button type="button" data-op="register" :disabled="d.busy || !d.source.canRegister" @click="d.register">登记请求</button>
        </div>
        <details><summary>按来源编号查回已登记请求</summary>
          <div class="row">
            <label>来源方<input v-model.trim="d.form.producer" @input="d.reset" /></label>
            <label>请求编号<input v-model.trim="d.form.number" @input="d.reset" /></label>
            <button type="button" :disabled="d.busy || !d.form.producer || !d.form.number" @click="d.find">查回请求</button>
          </div>
        </details>
      </form>
      <p v-if="d.request">请求 {{ d.request.requestId }} · {{ d.request.source.reservationRequestId }} · 请求量 {{ display(d.request.source.requestedBaseQuantity) }}</p>
      <p v-if="d.result" role="status">已提交 {{ d.result.identity.writeKind }} · 动作 {{ d.result.actionId }} · 库存操作 {{ d.result.stockOperationId }}</p>
      <button v-if="d.request?.reservationId || d.result?.reservationId || d.action?.reservationId || d.prepared?.reservationId"
        data-op="refresh" :disabled="d.busy" @click="d.refresh">刷新预留详情</button>
      <template v-if="d.reservation">
        <p>预留 {{ d.reservation.reservationId }} · 当前效力 {{ d.reservation.current.validity }} {{ d.reservation.current.reasonCodes?.join('、') }}</p>
        <p v-for="code in d.reservation.current.reasonCodes" :key="code">{{ t(code, '请核对当前准入依据。') }}</p>
        <dl>
          <div v-for="(name, key) in { granted:'原接受',unbacked:'尚未背书',openBacked:'实存占用',reservedUnallocated:'待分配',allocatedUnpicked:'已分配',consumedNet:'已耗',releasedNet:'已释放' }" :key="key">
            <dt>{{ name }}</dt><dd>{{ display(d.reservation.amounts[key]) }}</dd>
          </div>
        </dl>
        <p v-for="b in d.reservation.bindings" :key="b.bindingId + b.spans[0].rootId + b.spans[0].from">
          {{ b.lotId || '不跟批' }} · 库位 {{ b.locationId }} · {{ b.state }} · {{ b.allocationId || '尚未分配' }}
        </p>
        <p v-if="d.reservation.dispositionState">{{ disposition[d.reservation.dispositionState] }} · 已登记使用 {{ d.reservation.downstreamUseCoverage?.registered ?? '未知' }}</p>
      </template>
      <div v-if="d.rejected" class="row">
        <span>已拒绝的原动作 {{ d.rejected.actionId }} · 未新增占用</span>
        <label>重新规划原因<input data-field="changeReason" v-model.trim="d.form.reason" @input="d.edit" maxlength="1000" /></label>
        <button data-op="successor" :disabled="d.busy || !d.form.reason" @click="d.draft('CREATE_CLAIM')">关联原动作并新建草案</button>
      </div>
      <div v-else-if="!d.action && !d.prepared && (d.request || d.reservation)" class="row">
        <label>操作原因<input data-field="reason" v-model.trim="d.form.reason" @input="d.edit" maxlength="1000" /></label>
        <button v-if="d.request && !d.request.reservationId && !d.result" data-op="create" :disabled="d.busy || !d.form.reason" @click="d.draft('CREATE_CLAIM')">建立承诺草案</button>
        <template v-if="d.reservation">
          <label>本次数量<input inputmode="decimal" v-model.trim="d.form.quantity" @input="d.edit" /></label>
          <button :disabled="!available || d.busy || !d.form.reason || !d.form.quantity || display(d.reservation.amounts.unbacked)==='0'" @click="d.draft('BACK_CLAIM')">背书草案</button>
          <button data-op="allocate" :disabled="!available || d.busy || !d.form.reason || !d.form.quantity || display(d.reservation.amounts.reservedUnallocated)==='0'" @click="d.draft('ALLOCATE_CLAIM')">分配草案</button>
        </template>
      </div>
      <details v-if="d.reservation && !d.action && !d.prepared && (d.can('CANCEL') || d.can('EXPIRE') || d.can('RELEASE_PLAN'))" class="disposition">
        <summary>停止使用与释放未耗份额</summary>
        <template v-if="d.can('CANCEL') || d.can('RELEASE_PLAN')">
        <p>按来源决定勾选区间。起点计入，终点不计入。背书与未背书份额须分开处置。</p>
        <div class="row" v-for="(range,i) in d.ranges" :key="i">
          <label class="pick"><input type="checkbox" data-op="range" v-model="range.chosen" @change="d.editRange" />
            {{ range.rootId ? '库存根 '+range.rootId : '未背书需求' }} [{{ display(range.left) }}, {{ display(range.right) }})</label>
          <template v-if="range.chosen">
            <label>起点<input data-field="range-from" v-model.trim="range.from" inputmode="decimal" @input="d.editRange" /></label>
            <label>终点<input data-field="range-to" v-model.trim="range.to" inputmode="decimal" @input="d.editRange" /></label>
          </template>
        </div>
        <label>独立释放决定或取消变更引用（JSON）
          <textarea data-field="decision" v-model.trim="d.decision" @input="d.editRange" placeholder="填写来源原件的 owner、id、version 和 digest" />
        </label>
        </template>
        <div class="row">
          <button v-if="d.can('RELEASE_PLAN')" data-op="context" :disabled="d.busy || !d.decision" @click="d.inspect">核对释放范围</button>
          <button v-if="d.can('CANCEL')" data-op="cancel" :disabled="d.busy || !d.decision || !d.form.reason" @click="d.stop(false)">按取消变更停止所选使用</button>
          <button v-if="d.can('EXPIRE')" data-op="expire"
            :disabled="d.busy || !d.form.reason" @click="d.stop(true)">登记到期事项，保留占用</button>
        </div>
        <template v-if="d.context && d.can('RELEASE_PLAN')">
          <p>拟释放 {{ display(d.context.selection.quantity) }} · 涉及 {{ d.context.uses.length }} 项使用 · {{ d.context.complete?'参与者齐全，仍需围栏复核':'参与者未核齐，不能释放' }}</p>
          <p v-for="u in d.context.uses" :key="u.useId">{{ u.input.producer }} · {{ u.input.executionIdentity.id }} · {{ u.input.legs.length }} 段</p>
          <button data-op="release" :disabled="d.busy || !d.form.reason" @click="d.release">建立释放草案</button>
        </template>
      </details>
      <template v-if="d.action && !d.prepared && (d.action.kind!=='RELEASE_CLAIM' || d.action.state==='DRAFT' && d.action.revision==='1')">
        <p>{{ labels[d.action.kind] }} · 动作 {{ d.action.actionId }}</p>
        <p v-if="d.action.successorOf">原动作 {{ d.action.successorOf }} 已终止，请重新核对当前候选。</p>
        <template v-if="d.action.kind==='RELEASE_CLAIM'">
          <p>处置决定 {{ d.action.draftInput.releaseDecisionRef.id }} · 数量 {{ display(d.action.draftInput.selection.quantity) }}</p>
          <button data-op="drain" :disabled="d.busy || !d.can('DRAIN')" @click="d.drain">围栏所选份额并核查全部使用</button>
          <template v-if="d.drainResult">
            <p>围栏版本 {{ d.drainResult.gateRevision }} · {{ d.drainResult.coverage.state==='COMPLETE'?'已核查，待确认证明':'尚未完成，保留占用' }}</p>
            <p v-for="key in d.drainResult.pendingUseKeys" :key="key">待核原执行键 {{ key }}</p>
            <button data-op="proof" :disabled="d.busy || !d.can('RELEASE_PLAN')" @click="d.checkProof">核对不再使用证明</button>
            <p v-if="d.proof">全部使用已查清，提交前将再次核对。</p>
          </template>
        </template>
        <label v-else>手选区间（可选，按批准的 Root 区间 JSON 数组填写）
          <textarea v-model.trim="d.form.manual" :disabled="d.busy" @input="d.editManual" />
        </label>
        <button data-op="plan" :disabled="d.busy || allocationBlocked || d.action.kind==='RELEASE_CLAIM' && (!d.proof || !d.can('RELEASE_PLAN'))" @click="d.choose">生成候选方案</button>
        <template v-if="d.plan">
          <p>方案 {{ d.plan.planRef.digest }} · 已选 {{ display(d.plan.selectedBaseQuantity) }} · 缺口 {{ display(d.plan.unfilledQuantity) }}</p>
          <div class="scroll" v-if="d.plan.candidates.length">
            <table><thead><tr><th>仓序</th><th>库位 / 批次</th><th>库存根及区间</th><th>质量</th><th>本次选择</th><th>排除依据</th></tr></thead>
              <tbody><tr v-for="c in d.plan.candidates" :key="c.candidateKey">
                <td>{{ c.routeRank }}</td><td>{{ c.locationId }} / {{ c.lotId || '不跟批' }}</td>
                <td>{{ c.span.rootId }} [{{ display(c.span.from) }}, {{ display(c.span.to) }})</td>
                <td>{{ c.quality }}</td><td>{{ display(c.selectedQuantity) }}</td><td>{{ c.reasons.join('、') }}</td>
              </tr></tbody>
            </table>
          </div>
          <label v-if="d.form.manual">本方案手选批准原文（JSON）<textarea v-model.trim="d.form.approval" @input="d.edit" /></label>
          <button data-op="prepare" :disabled="d.busy || allocationBlocked || !d.plan.canPrepare || (!!d.form.manual && !d.form.approval) ||
            d.action.kind==='RELEASE_CLAIM' && !d.can('RELEASE_PREPARE')" @click="d.prepare">冻结方案，不扣库存</button>
        </template>
      </template>
      <template v-if="d.prepared">
        <p>已冻结 {{ d.prepared.selectedPlanRef.digest }} · 动作 {{ d.prepared.actionId }}</p>
        <p v-if="d.prepared.kind==='ALLOCATE_CLAIM'">本次仅分配原占用 {{ display(d.prepared.stockPreparation.input.quantity) }}，不再扣减库存。</p>
        <p v-else-if="d.prepared.kind==='RELEASE_CLAIM'">仅释放所选未耗份额 {{ display(d.prepared.stockPreparation.input.quantity) }}。实物、质量冻结和原接受量保持不变。</p>
        <p v-else-if="d.prepared.stockPreparation.input.backing?.length===0">逻辑承诺 {{ display(d.prepared.stockPreparation.input.grantedQuantity) }}，尚未占用实货。</p>
        <p v-else>本次新增实存占用 {{ display(d.prepared.stockPreparation.input.quantity ?? d.prepared.stockPreparation.input.grantedQuantity) }}。分配需单独操作。</p>
        <button data-op="commit" :disabled="d.busy || allocationBlocked ||
          d.prepared.kind==='RELEASE_CLAIM' && !d.can('RELEASE_COMMIT')" @click="d.commit">确认{{ labels[d.prepared.kind] }}</button>
      </template>
    </template>
  </section>
</template>

<style scoped>
.reservation { padding: 16px; margin: 12px 0; border: 1px solid var(--el-border-color,#ccd4dc); border-radius: 6px; overflow-wrap: anywhere; }
header, .row, dl { display:flex; align-items:end; flex-wrap:wrap; gap:12px; margin-bottom:12px; }
header { justify-content:space-between; align-items:center; }
h3, dd { margin:0; }
dl div { min-width:86px; }
dt { font-size:13px; color:var(--el-text-color-secondary,#536372); }
dd { font-weight:600; font-variant-numeric:tabular-nums; }
label { display:grid; gap:5px; font-size:13px; }
.digest { flex:1; min-width:180px; }
.disposition { border-top:1px solid var(--el-border-color,#ccd4dc); padding-top:12px; margin-top:8px; }
.pick { display:flex; align-items:center; flex-wrap:wrap; }
.disposition input[inputmode] { width:9rem; }
input, textarea, button { border:1px solid var(--el-border-color,#ccd4dc); border-radius:4px; padding:8px; color:inherit; background:var(--el-bg-color,#fff); }
textarea { min-height:54px; margin-bottom:10px; }
button, summary { cursor:pointer; }
button { color:var(--el-color-primary,#135899); }
button:disabled { opacity:.5; cursor:not-allowed; }
[role=alert] { color:var(--el-color-danger,#ab3128); }
.scroll { overflow:auto; margin-bottom:12px; }
table { width:100%; text-align:left; min-width:700px; font-size:13px; }
th,td { border-bottom:1px solid var(--el-border-color,#ccd4dc); padding:7px; }
</style>
