<template>
  <section class="replenish-planning">
    <h2>补货建议与登记</h2><p>按正式规则计算缺额。登记后立即计入未到量，库存搬运另行执行。</p>
    <p v-if="error" role="alert">{{ error }}</p><p v-if="notice" role="status">{{ notice }}</p>
    <button :disabled="busy" @click="reload">读取补货规则</button>
    <template v-if="context">
      <button v-if="context.scopes.some(s => s.draftOptions?.length)" :disabled="busy || !!pending" @click="draftOpen = !draftOpen">人工补货</button><ReplenishDraftPanel v-if="draftOpen && !pending" :context="context" />
      <p v-if="!context.scopes.length">当前没有可用的补货观察资料。</p>
      <div v-if="pending">
        <template v-if="pending.state === 'ROLLBACK'">
          <p>已确认回滚，本次没有新增登记。</p>
          <button v-if="allowed" :disabled="busy" @click="retry">按原请求重试</button>
          <button :disabled="busy" @click="edit">修改选择</button>
        </template>
        <template v-else>
          <p>{{ pending.state === 'CONFLICT' ? '原键对应的请求不同，请核对原操作。' : '上一笔操作结果待核。' }}</p>
          <button :disabled="busy || !readable" @click="recover">查询原操作</button>
        </template>
      </div>
      <fieldset :disabled="busy || !!pending || !allowed">
        <label>仓库<select v-model="scopeIndex" aria-label="补货仓库" @change="resetSelection"><option value="">请选择</option><option v-for="(s, i) in context.scopes" :key="s.scope.warehouseRef.id" :value="String(i)">{{ s.scope.warehouseRef.id }}</option></select></label>
        <template v-if="selectedScope">
          <p v-if="selectedScope.dataKind === 'SIMULATED'">当前使用模拟业务数据。</p>
          <label v-for="r in selectedScope.rules" :key="r.ref.id"><input v-model="ruleIds" type="checkbox" :value="r.ref.id" :aria-label="`规则 ${r.ref.id}`" @change="clearSuggestion" />{{ r.productRef.id }}：下限 {{ r.minQuantity.value }}，上限 {{ r.maxQuantity.value }}，单位 {{ r.baseUomRef.id }}</label>
          <button :disabled="!ruleIds.length" @click="suggest">计算补货建议</button>
        </template>
      </fieldset>
      <section v-if="suggestion"><h3>补货建议</h3>
        <p>观察版本 {{ suggestion.cutRef.version }} · {{ suggestion.cutRef.id }}</p>
        <table><thead><tr><th>选择</th><th>产品／目标</th><th>现量</th><th>未到量</th><th>有效位置</th><th>建议量</th><th>原因</th></tr></thead><tbody>
          <tr v-for="row in suggestion.rows" :key="row.lineKey"><td><input v-model="selectedLines" type="checkbox" :value="row.lineKey" :disabled="busy || !!pending || !row.allocationPlanRef || !allowed" :aria-label="`建议 ${row.lineKey}`" /></td><td>{{ row.productRef.id }}／{{ row.targetLocationRef.id }}</td><td>{{ amount(row.onHand) }}</td><td>{{ amount(row.openIncoming) }}</td><td>{{ amount(row.effectivePosition) }}</td><td>{{ amount(row.proposed) }}</td><td>{{ row.reasons.map(reasonName).join('；') }}</td></tr>
        </tbody></table>
        <details v-for="row in suggestion.rows" :key="`sources-${row.lineKey}`"><summary>{{ row.targetLocationRef.id }} 来源分配</summary><p v-for="source in row.sources" :key="source.sourceLocationRef.id">{{ source.sourceLocationRef.id }}：{{ source.quantity.value }} {{ source.quantity.uomRef.id }}</p></details>
        <button :disabled="busy || !!pending || !selectedLines.length || !allowed || !canRegister" @click="register">登记所选补货</button>
      </section>
      <section v-if="batch"><h3>已登记补货</h3><p>登记已提交，尚未派发或搬运库存。</p><ul><template v-for="item in batch.items" :key="item.lineKey"><li v-for="split in item.splits" :key="split.orderRef.id">订单 {{ split.orderRef.id }} · {{ split.quantity.value }} {{ split.quantity.uomRef.id }} · {{ split.outcome === 'EXISTING' ? '原有登记' : '已登记' }}</li></template></ul></section>
      <section v-if="batch && formalBatch">
        <h4>已登记的来源需求</h4>
        <button v-for="split in batch.items.flatMap(i => i.splits)" :key="split.splitKey"
          :disabled="busy || !readable || !!pending" @click="showDemand(split.orderRef)">查看订单 {{ split.orderRef.id }} 的来源</button>
        <div v-if="demand">
          <p>{{ demand.from.id }} 至 {{ demand.to.id }} · {{ amount(demand.quantity) }} · 尚未派发</p>
          <p v-for="span in demand.spans" :key="span.rootRef.id + '/' + span.from">{{ span.rootRef.id }} [{{ span.from }}, {{ span.to }})</p>
        </div>
      </section>
    </template>
  </section>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { replenishPlanningApi as api, repSelectionDigest, type RepContext, type RepSuggestion, type RepBatch, type RepPending, type RepQuantity, type RepSelection } from '@/api/wms/replenishPlanning'
import { AUTH_EVENT, identityStamp, requireIdentity } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { usePermissionStore } from '@/stores/permission'
import { matchesDecision, matchesDemand, planningFailure, same } from '@/api/wms/replenishDecision'
import type { RepSourceDemand, RepRef } from '@/api/wms/replenishPlanning'
import i18n from '@/i18n'
import ReplenishDraftPanel from './ReplenishDraftPanel.vue'
const draftOpen = ref(false)
const demand = ref<RepSourceDemand | null>(null), formalBatch = ref(false)
type Recovery = RepPending & { identityStamp: string; state: 'UNKNOWN' | 'ROLLBACK' | 'CONFLICT' }
const permissions = usePermissionStore()
const readable = computed(() => permissions.has('wms-replenish:query'))
const allowed = computed(() => readable.value && permissions.has('wms-replenish:generate') && !!context.value?.capabilities.includes('SUGGEST'))
const context = ref<RepContext | null>(null), suggestion = ref<RepSuggestion | null>(null), batch = ref<RepBatch | null>(null), pending = ref<Recovery | null>(null)
const canRegister = computed(() => !!context.value?.capabilities.includes('REGISTER_BATCH') && !!suggestion.value &&
  context.value.scopes.some(s => s.coverage === 'COMPLETE' && suggestion.value!.rows.every(row =>
    s.rules.some(r => same(r.ref,row.ruleRef) && same(r.productRef,row.productRef) &&
      same(r.baseUomRef,row.baseUomRef) && r.targetLocationRefs.some(t => same(t,row.targetLocationRef))))))
const busy = ref(false), error = ref(''), notice = ref(''), scopeIndex = ref(''), ruleIds = ref<string[]>([]), selectedLines = ref<string[]>([])
const selectedScope = computed(() => scopeIndex.value === '' ? null : context.value!.scopes[Number(scopeIndex.value)])
let generation = 0, live = true
const key = () => `cp6_rep_v1:${context.value!.environmentId}:${context.value!.tenantId}:${context.value!.actorId}`
const amount = (q: RepQuantity | null) => q ? `${q.value} ${q.uomRef.id}` : '未知'
const reasonName = (s: string) => i18n.global.t(({ READY: '可登记', NO_NEED: '无需补货', NO_MOVABLE_SOURCE: '没有可移动来源', NO_FULL_MULTIPLE: '不足一个补货批量', COMPLETE_CUT_REQUIRED: '观察资料不完整', INCOMING_CONFLICT: '未到范围版本冲突', CAPACITY_UNKNOWN: '容量未知', CAPACITY_INSUFFICIENT: '容量不足', CAPACITY_CONVERSION_UNKNOWN: '容量换算未知' }[s] || '需核对补货资料'))
function clearSuggestion() { suggestion.value = null; selectedLines.value = []; batch.value = null; demand.value = null; formalBatch.value = false }
function resetSelection() { ruleIds.value = []; clearSuggestion() }
async function run(work: (check: () => void) => Promise<void>) {
  if (busy.value) return
  const stamp = identityStamp(), epoch = generation; busy.value = true; error.value = ''; notice.value = ''
  const check = () => { requireIdentity(stamp); if (!live || epoch !== generation || !authenticationCanRead()) throw new Error('当前身份已变化。') }
  try { check(); await work(check) } catch (e: any) {
    if (live && epoch === generation && stamp === identityStamp() && authenticationCanRead()) {
      if ([401,403,404].includes(e?.response?.status)) {
        clearSuggestion(); scopeIndex.value = ''; ruleIds.value = []; draftOpen.value = false
        if (context.value) context.value = { ...context.value, scopes:[], capabilities:[] }
      }
      error.value = e?.response ? '当前无法读取补货资料，请核对权限后重查。' : e?.message || '补货操作失败。'
    }
  }
  finally { if (live && epoch === generation) busy.value = false }
}
async function reload() { await run(async check => {
  const c = await api.context(); check(); context.value = c; scopeIndex.value = ''; resetSelection()
  const record = readSaved()
  if (record && record.identityStamp !== identityStamp()) {
    if (record.identityStamp) localStorage.removeItem(key())
    else throw new Error('旧记录缺少身份标记，请核对原操作。')
    pending.value = null
  } else pending.value = record
}) }
function apply(p: RepPending, result: RepSuggestion | RepBatch) {
  clearSuggestion()
  if (p.kind === 'suggest') suggestion.value = result as RepSuggestion
  else {
    formalBatch.value = selectedScope.value?.dataKind === 'OBSERVED' || !!context.value?.scopes.every(s => s.dataKind === 'OBSERVED')
    batch.value = result as RepBatch; notice.value = '补货登记已提交，未到量已计入。'
  }
}
async function showDemand(order: RepRef) { await run(async check => {
  const currentBatch = batch.value
  if (!readable.value || !currentBatch || pending.value) return
  demand.value = null
  const value = await api.demand(order.id); check()
  if (!readable.value || batch.value !== currentBatch || !matchesDemand(currentBatch,order,value))
    throw new Error('来源需求与原订单不符，请重新核对。')
  demand.value = value
}) }
async function locked(check: () => void, work: () => Promise<void>) {
  if (!navigator.locks?.request) throw new Error('浏览器不支持多页面提交协调。')
  await navigator.locks.request(key(), { mode: 'exclusive', ifAvailable: true }, async lock => { check(); if (!lock) throw new Error('另一页面正在提交。'); await work() })
}
function readSaved(): Recovery | null {
  const raw = localStorage.getItem(key())
  return raw ? JSON.parse(raw) : null
}
function save(p: Recovery | null) {
  if (p) localStorage.setItem(key(), JSON.stringify(p))
  else localStorage.removeItem(key())
  pending.value = p
}
function current() {
  const saved = readSaved()
  if (!saved || saved.identityStamp !== identityStamp() || JSON.stringify(saved) !== JSON.stringify(pending.value))
    throw new Error('待核操作已变化，请重新读取。')
  return saved
}
function accept(p: RepPending, result: RepSuggestion | RepBatch) {
  current()
  if (!matchesDecision(p, result)) throw new Error('回执与原请求不符，请查询原操作。')
  save(null); apply(p, result)
}
async function send(p: RepPending, check: () => void) {
  if (!allowed.value || (p.kind === 'batch' && !context.value?.capabilities.includes('REGISTER_BATCH'))) throw new Error('没有补货操作权限。')
  save({ ...p, state:'UNKNOWN', identityStamp:identityStamp() })
  let result: RepSuggestion | RepBatch
  try {
    result = p.kind === 'suggest' ? await api.suggest(p.body) : await api.generate(p.body)
  } catch (e: any) {
    check()
    const saved = current(), failure = planningFailure(e)
    save(failure.state === 'REJECTED' ? null : { ...saved, state:failure.state })
    throw new Error(i18n.global.t(failure.message))
  }
  check()
  if (!readable.value) throw new Error('查询权限已变化。')
  accept(p, result)
}
async function submit(p: RepPending, check: () => void) { await locked(check, async () => {
  if (localStorage.getItem(key())) throw new Error('请先确认上一笔操作结果。')
  check(); await send(p, check)
}) }
async function suggest() { await run(async check => {
  if (!allowed.value || !selectedScope.value) throw new Error('请选择有权补货范围。')
  const scope = selectedScope.value, rules = scope.rules.filter(x => ruleIds.value.includes(x.ref.id))
  const targets = [...new Map(rules.flatMap(x => x.targetLocationRefs).map(x => [JSON.stringify(x), x])).values()]
  await submit({ kind: 'suggest', body: { command: { commandKey: crypto.randomUUID(), expectedRevision: null, reason: '用户计算补货建议' }, scope: scope.scope, ruleRefs: rules.map(x => x.ref), targetLocationRefs: targets } }, check)
}) }
async function register() { await run(async check => {
  if (!allowed.value || !canRegister.value || pending.value) throw new Error('没有登记权限或原规则已变化。')
  const s = suggestion.value!, selectedPlans: RepSelection[] = s.rows.filter(x => selectedLines.value.includes(x.lineKey)).map(x => ({ lineKey: x.lineKey, allocationPlanRef: x.allocationPlanRef! }))
  const selectionDigest = await repSelectionDigest(selectedPlans); check()
  await submit({ kind: 'batch', body: { command: { commandKey: crypto.randomUUID(), expectedRevision: null, reason: '用户确认补货登记' }, suggestionRef: s.ref, selectedPlans, selectionDigest } }, check)
}) }
async function retry() { await run(async check => { await locked(check, async () => {
  const p = current()
  if (p.state === 'ROLLBACK') await send(p,check)
}) }) }
async function edit() { await run(async check => { await locked(check, async () => {
  if (current().state !== 'ROLLBACK') return
  save(null); scopeIndex.value = ''; resetSelection()
}) }) }
async function recover() { await run(async check => { await locked(check, async () => {
  const p = current()
  if (!readable.value || p.state === 'ROLLBACK') return
  const result = await api.planningOperation(p.body.command.commandKey); check(); current()
  if (!readable.value || !result.commandKey || result.commandKey !== p.body.command.commandKey) throw new Error('原操作不匹配。')
  if (result.state === 'COMMITTED' && result.result) { accept(p,result.result); notice.value = '已找回原操作结果。' }
  else notice.value = '原操作结果仍待核，请稍后按原键查询。'
}) }) }
function identityChanged() {
  generation++; busy.value = false
  if (context.value && pending.value && pending.value.identityStamp !== identityStamp() &&
      localStorage.getItem(key()) === JSON.stringify(pending.value)) localStorage.removeItem(key())
  context.value = null; pending.value = null; scopeIndex.value = ''; draftOpen.value = false; resetSelection(); error.value = ''; notice.value = ''
}
onMounted(() => { window.addEventListener(AUTH_EVENT, identityChanged); void reload() })
onBeforeUnmount(() => { live = false; generation++; window.removeEventListener(AUTH_EVENT, identityChanged) })
</script>
<style scoped>
.replenish-planning { margin: 1rem 0; padding: 1rem; border: 1px solid #ccd4df; border-radius: .5rem; }
fieldset { display: flex; flex-wrap: wrap; gap: .8rem; margin: 1rem 0; } table { width: 100%; border-collapse: collapse; } th, td { padding: .5rem; text-align: left; border-bottom: 1px solid #ddd; } button { margin: .3rem; } [role=alert] { color: #a32121; } [role=status] { color: #176a3b; }
</style>
