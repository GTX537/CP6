<template>
  <section class="fulfilment" v-if="allowed || pending">
    <button type="button" @click="toggle" :aria-expanded="open">{{ t(open ? '收起履约工作' : '变更、取消与供应延期') }}</button>
    <div v-if="open" class="panel">
      <p role="status" v-if="message">{{ t(message) }}</p>
      <div v-if="pending" class="recovery">
        <p>{{ t(pending.state === 'UNKNOWN' ? '结果待核，只能查询原键' : '本次请求未生效，可在条件恢复后重试或重新选择订单') }}</p>
        <code>{{ pending.key }}</code>
        <button type="button" :disabled="busy" @click="recover">{{ t('按原键查询') }}</button>
        <template v-if="pending.state === 'ROLLED_BACK' && canRetry">
          <button type="button" :disabled="busy" @click="retry">{{ t('同键同体重试') }}</button>
          <button type="button" :disabled="busy" @click="edit">{{ t('修改原请求') }}</button>
        </template>
        <button v-if="pending.state === 'ROLLED_BACK'" type="button" :disabled="busy" @click="reselect">{{ t('放弃原稿并重新选择') }}</button>
      </div>
      <form v-if="allowed" @submit.prevent="load">
        <label>{{ t('已发行订单标识') }}<input v-model.trim="orderId" :disabled="!!pending" required @input="clear" /></label>
        <button :disabled="!!pending">{{ t('读取履约范围') }}</button>
      </form>
      <template v-if="view">
        <p>{{ t('发行凭证') }} <code>{{ view.releaseId }}</code></p>
        <div class="scroll">
          <table>
            <thead><tr>
              <th>{{ t('来源份额') }}</th><th>{{ t('分交期') }}</th><th>{{ t('原量') }}</th>
              <th>{{ t('有效量') }}</th><th>{{ t('已收') }}</th><th>{{ t('在途') }}</th>
              <th>{{ t('来源已处置') }}</th><th>{{ t('超执行量') }}</th><th>{{ t('可用量') }}</th><th>{{ t('状态') }}</th>
            </tr></thead>
            <tbody><tr v-for="row in view.items" :key="row.portionId">
              <td><label><input type="checkbox" v-model="selected" :value="row.portionId" :disabled="!!pending || !selectable(row)" @change="changed" />
                <code>{{ row.portionId }}</code></label></td>
              <td><code>{{ row.scheduleId }}</code></td>
              <td>{{ row.initial }} {{ row.uomCode }}</td><td>{{ row.effective }}</td>
              <td>{{ row.received }}</td><td>{{ row.inTransit }}</td><td>{{ row.disposed }}</td>
              <td>{{ row.overExecution ?? t('待核') }}</td><td>{{ row.available ?? t('待核') }}</td><td>{{ label(row.state) }}</td>
            </tr></tbody>
          </table>
        </div>
        <details v-if="view.paths.length"><summary>{{ t('收货与在途原结果') }}</summary>
          <p v-for="path in view.paths" :key="path.receiptId">
            <code>{{ path.receiptId }}</code> · {{ label(path.state) }} · {{ t('原键数') }} {{ path.aliases.length }}
            <span v-if="path.stockOperation"> · {{ t('库存原件') }} <code>{{ path.stockOperation }}</code></span>
          </p>
        </details>
        <form v-if="view.actions.length" @submit.prevent="submit">
          <fieldset :disabled="!!pending || busy">
            <legend>{{ t('仅处理勾选的来源份额') }}</legend>
            <label>{{ t('操作') }}
              <select v-model="kind" @change="changeKind">
                <option v-for="action in view.actions" :key="action" :value="action">{{ label(action) }}</option>
              </select>
            </label>
            <div v-for="item in chosen" :key="item.portionId" class="entry">
              <code>{{ item.portionId }}</code>
              <label>{{ t('申请数量') }}<input :aria-label="t('申请数量')" required inputmode="decimal" v-model.trim="draft[item.portionId]!.quantity" @input="changed" /></label>
              <template v-if="kind === 'DELAY' || kind === 'CHANGE'">
                <div v-for="(line, index) in draft[item.portionId]!.deliveries" :key="index">
                  <label>{{ t('新交期') }}<input type="date" v-model="line.date" required @input="changed" /></label>
                  <label v-if="kind === 'CHANGE'">{{ t('分配量') }}<input v-model.trim="line.quantity" inputmode="decimal" required @input="changed" /></label>
                  <button v-if="index" type="button" @click="split(item, index)">{{ t('移除交期') }}</button>
                </div>
                <button v-if="kind === 'CHANGE'" type="button" @click="split(item)">{{ t('增加交期') }}</button>
              </template>
            </div>
            <label>{{ t('原因') }}<input v-model.trim="reason" required maxlength="1000" @input="changed" /></label>
            <button :disabled="!chosen.length">{{ t('登记履约工作') }}</button>
          </fieldset>
        </form>
        <article v-for="work in view.works" :key="work.workId">
          <h4>{{ label(work.kind) }} · {{ label(work.phase) }}</h4>
          <code>{{ work.workId }}</code>
          <p>{{ t('商业结果') }} {{ label(work.outcome) }} · {{ t('来源处置') }} {{ label(work.sourceState) }}</p>
          <p v-if="work.reasonCode">{{ t(errors[work.reasonCode] ?? '请核对原件和审批依据') }}</p>
          <p v-if="work.applicationId">{{ t('应用凭证') }} <code>{{ work.applicationId }}</code></p>
          <p v-if="work.successorRevisionId">{{ t('后继修订待确认') }} <code>{{ work.successorRevisionId }}</code></p>
          <template v-if="canResume(work)">
            <button :disabled="!!pending || busy" @click="advance(work,'RESUME')">{{ t('核对原结果并继续') }}</button>
            <button v-if="work.phase !== 'CLEANUP_PENDING'" :disabled="!!pending || busy" @click="advance(work,'ABANDON')">{{ t('停止应用并核对清理') }}</button>
          </template>
        </article>
      </template>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { purchaseId as uuid } from '@/auth/purchaseId'
import { createPoDraft, poError, poPending, syncPoIdentity } from '@/auth/poRecovery'
import { commercialOrders, type WorkItem, type WorkRecord, type WorkView } from '@/api/pur/commercialOrders'

const { t } = useI18n()
const names: Record<string,string> = {
  CANCEL:'取消剩余量', CHANGE:'变更分交期', DELAY:'供应延期', RECEIVING_CLOSE:'关闭收货', PROCUREMENT_CLOSE:'关闭采购执行',
  OPEN:'可申请', HELD:'已保护', CLOSED:'已关闭', DISPUTED:'有争议', UNKNOWN:'待核原结果', FENCED:'已停止准入',
  REQUESTED:'已登记', DRAINING:'等待原件', SUCCEEDED:'已完成', REJECTED:'已拒绝', ABANDONED:'已放弃',
  CLEANUP_PENDING:'待核清理', POSTED:'已入库', SEALED_NO_EFFECT:'已封闭，无效果', REGISTERED:'已登记收货',
  APPLIED:'已应用', NOT_APPLIED:'未应用', CONFIRMED:'已确认', PENDING:'待确认', NOT_REQUIRED:'无需处置',
  AWAITING_APPROVAL:'待审批', STOPPED_BEFORE_EXECUTION:'执行前已停止',
}
const errors: Record<string,string> = {
  PO_NOT_FOUND:'当前范围内未找到原件。', TECHNICAL_RETRY:'事务已回滚，可以同键同体重试。',
  PO_OWNER_ATOMICITY_UNAVAILABLE:'当前缺少原子事务条件，已禁止执行。请在条件恢复后重试，或修改原请求。',
  PO_WRITE_CATALOG_UNPROVEN:'写入保护尚未核实，请在保护恢复后重试。', AUTHORITY_FENCE_UNAVAILABLE:'暂时无法核实权限，请在权限恢复后重试。',
  PO_WORK_SCOPE_INVALID:'请重新核对所选份额和操作范围。', RFQ_INVALID_DECIMAL:'请核对数量及小数位数。',
  RFQ_INVALID_INPUT:'请核对请求标识、字段和日期。', PO_COMMAND_KEY_REQUIRED:'原命令键无效，请重新填写申请。',
  PO_WORK_ALREADY_APPLIED:'工作已应用，请重新读取。', PO_WORK_CLOSED:'工作已结束，请重新读取。',
  PO_EVIDENCE_SUPERSEDED:'原件已有后继，请重新读取。', PO_PROOF_CHANGED:'审批依据已变化，请重新读取。',
  PO_SOURCE_UNPROVEN:'请核实原来源及授权。', PO_GR_SCOPE_UNPROVEN:'请核实收货分片和原登记。',
  PO_SOURCE_CONFLICT:'来源处置存在差异，请核对原件。', PO_SUPPLY_PREDECESSOR_UNPROVEN:'请核对前次供应通知。',
  PO_RECEIPT_TIME_AMBIGUOUS:'收货时间与取消时间无法区分先后，请核对单据。',
  PO_OUTCOME_UNKNOWN:'提交结果待核，请保留原键。', PO_RECEIPT_MISMATCH:'回执与原意图不符，请按原键查询。',
  PO_COMMAND_CONTENT_CONFLICT:'该键已关联其他原文，请核对原键。', PO_SCOPE_DISPUTED:'事实存在争议，请核对来源和到货原件。',
  PO_WORK_HELD_OR_DISPUTED:'份额已被保护或存在争议，请刷新履约范围。', PO_PROOF_PENDING:'等待适用的专业证明，暂未应用。',
  PO_INBOUND_PENDING:'尚有在途原结果待核，保护继续有效。', PO_CLEANUP_PENDING:'等待无效果证明，继续保留保护。',
  PO_WORK_VERSION_CONFLICT:'工作版本已变化，请重新读取。', PO_REVISION_CONFLICT:'原订单版本已变化，请重新读取。',
  PO_QUANTITY_CHANGED:'实际余量不足，请重新核对数量。', PO_RECORDED_PO_QUANTITY_CHANGED:'原申请已被拒绝，实际余量不足。',
  PO_TRANSFER_MISMATCH:'交期分配量必须与申请量相等。', PO_INVALID_INPUT:'请核对订单标识、数量和日期。',
  PO_WORK_PROOF_CONFLICT:'专业证明与原申请不符，请核对范围和原件。', PO_ACK_SUPERSEDED:'供应商回应已变更，请刷新后核对。',
  PO_APPROVAL_PENDING:'尚未取得本次审批依据，未关闭收货准入。',
  PO_RECEIVING_NOT_CLOSED:'请先核对收货关闭和剩余量。', PO_RESOLVE_ORIGINAL:'上笔操作待核，请先查回原结果。',
}
const label = (name:string) => t(names[name] ?? '待核')
const allowed = ref(false), open = ref(false), busy = ref(false)
const message = ref(''), orderId = ref(''), reason = ref(''), kind = ref('')
const selected = ref<string[]>([]), view = ref<WorkView>()
type Entry = { quantity:string; deliveries:{quantity:string;date:string}[] }
const draft = ref<Record<string,Entry>>({})
const pending = computed(() => poPending.value?.action === 'work' ? poPending.value : null)
const chosen = computed(() => view.value?.items.filter(i => selected.value.includes(i.portionId)) ?? [])
const recovery = createPoDraft()
let generation = 0
let capabilities:string[] = []
const actionCode:Record<string,string> = { CANCEL:'cancel.apply',CHANGE:'change.apply',DELAY:'supply.delay',RECEIVING_CLOSE:'receiving.close',PROCUREMENT_CLOSE:'procurement.close' }
const canRetry = computed(() => {
  if (!pending.value || !allowed.value) return false
  try { return capabilities.includes('pur-po:'+actionCode[JSON.parse(pending.value.raw).kind]) } catch { return false }
})
function selectable(row:WorkItem) { return kind.value === 'PROCUREMENT_CLOSE' ? row.state === 'CLOSED' : row.state === 'OPEN' }
function canResume(work:WorkRecord) {
  return view.value?.actions.includes(work.kind) && ['AWAITING_APPROVAL','REQUESTED','DRAINING','UNKNOWN','CLEANUP_PENDING'].includes(work.phase)
}
function changed() { generation++; recovery.invalidate(); message.value=''; busy.value=false }
function clear() { changed(); view.value=undefined; selected.value=[]; reason.value=''; draft.value={}; kind.value='' }
function changeKind() { changed(); selected.value=[]; reason.value=''; initialise() }
function initialise() {
  draft.value=Object.fromEntries((view.value?.items ?? []).map(row=>[row.portionId,
    {quantity:row.available ?? '0',deliveries:[{quantity:row.available ?? '',date:''}]}]))
}
function split(item:WorkItem,index?:number) {
  changed()
  const entries=draft.value[item.portionId]!.deliveries
  if (index===undefined) entries.push({quantity:'',date:''})
  else entries.splice(index,1)
}
function ticket() {
  const current=++generation, stamp=identityStamp()
  return ()=>current===generation && identityStamp()===stamp
}
function report(error:unknown) {
  const code=poError(error)
  if (code==='PO_NOT_FOUND') { clear(); orderId.value='' }
  message.value=pending.value?.state==='UNKNOWN' && code!=='PO_COMMAND_CONTENT_CONFLICT' && code!=='PO_RECEIPT_MISMATCH'
    ? errors.PO_OUTCOME_UNKNOWN! : errors[code] ?? '无法确认结果，请核对当前权限和原件。'
}
async function init() {
  syncPoIdentity()
  clear(); allowed.value=false; capabilities=[]; orderId.value=''; open.value=!!pending.value
  const current=ticket()
  try {
    const options=await commercialOrders.options()
    if (!current()) return
    capabilities=options.canWriteCommercial ? options.capabilities : []
    allowed.value=['work.read','command.read'].every(name=>options.capabilities.includes('pur-po:'+name))
    if (pending.value?.state==='UNKNOWN' && recovery.canResume(pending.value)) await recover()
  } catch(error) { if(current()) report(error) }
}
function toggle() { clear(); open.value=!open.value; if(open.value && pending.value?.state==='UNKNOWN') void recover() }
async function load() {
  const id=uuid(orderId.value)
  if (!id || pending.value) { message.value='请核对订单标识、数量和日期。'; return }
  clear()
  const current=ticket()
  try {
    const value=await commercialOrders.fulfilment(id)
    if (!current() || !open.value || uuid(orderId.value)!==id || uuid(value.orderId)!==id || !uuid(value.revisionId) || !uuid(value.releaseId)) return
    view.value={...value,actions:value.actions.filter(k=>Object.hasOwn(actionCode,k) && capabilities.includes('pur-po:'+actionCode[k]))}
    kind.value=view.value.actions[0] ?? ''
    initialise()
    return view.value
  } catch(error) { if(current()) report(error) }
}
async function execute(run:()=>Promise<string|undefined>) {
  if (busy.value) return
  const current=ticket()
  busy.value=true
  try {
    const id=await run()
    if (!current() || !open.value || !id) return
    orderId.value=id
    await load()
  } catch(error) { if(current()) report(error) }
  finally { if(current()) busy.value=false }
}
function submit() {
  if (!view.value || !chosen.value.length || !view.value.actions.includes(kind.value) || pending.value || !reason.value) return
  const target=view.value
  const items=chosen.value.map(({scheduleId,portionId})=>{
    const {quantity,deliveries}=draft.value[portionId]!
    return {scheduleId,portionId,quantity,deliveries:kind.value==='CHANGE'?deliveries:
      kind.value==='DELAY'?[{quantity,date:deliveries[0]!.date}]:[]}
  })
  const raw=JSON.stringify({operation:'START',kind:kind.value,workId:crypto.randomUUID(),revisionId:target.revisionId,
    expectedVersion:target.version,reason:reason.value,items})
  return execute(()=>recovery.submit('work',target.orderId,raw))
}
function advance(work:WorkRecord,operation:'RESUME'|'ABANDON') {
  if (!view.value || !canResume(work) || pending.value) return
  const target=view.value
  const raw=JSON.stringify({operation,kind:work.kind,workId:work.workId,revisionId:target.revisionId,
    expectedVersion:work.version,reason:reason.value || (operation==='RESUME'?'核对原结果':'停止最终应用'),items:[]})
  return execute(()=>recovery.submit('work',target.orderId,raw))
}
function recover() { const p=pending.value; if (p) return execute(()=>recovery.query(p)) }
function retry() { const p=pending.value; if (p && canRetry.value) return execute(()=>recovery.retry(p)) }
function reselect() {
  if (!busy.value && pending.value && recovery.editRolledBack(pending.value)) { clear(); orderId.value='' }
}
async function edit() {
  const saved=pending.value
  if (busy.value || !saved || !canRetry.value || !recovery.editRolledBack(saved)) return
  orderId.value=saved.target
  const loaded=await load()
  if (!loaded || loaded!==view.value || saved.stamp!==identityStamp() || uuid(loaded.orderId)!==uuid(saved.target)) return
  const original=JSON.parse(saved.raw)
  if (original.operation!=='START' || uuid(original.revisionId)!==uuid(loaded.revisionId) || !loaded.actions.includes(original.kind)) return
  kind.value=original.kind
  reason.value=original.reason
  for (const row of original.items) {
    if (!Object.hasOwn(draft.value,row.portionId)) continue
    selected.value.push(row.portionId)
    draft.value[row.portionId]={quantity:row.quantity,deliveries:row.deliveries}
  }
}
onMounted(()=>{ window.addEventListener(AUTH_EVENT,init); void init() })
onUnmounted(()=>{ generation++; recovery.dispose(); window.removeEventListener(AUTH_EVENT,init) })
</script>

<style scoped>
.fulfilment { margin: 1rem 0; color: var(--el-text-color-primary) }
.panel { margin-top: .75rem; padding: 1rem; border: 1px solid var(--el-border-color); border-radius: 6px }
form, fieldset, .entry, .entry div, .recovery { display: flex; flex-wrap: wrap; gap: .75rem; align-items: end; margin: .75rem 0 }
label { display: grid; gap: .25rem }
fieldset { min-width: 0; border: 0; padding: 0 }
input, select, button { font: inherit; padding: .4rem .6rem; border: 1px solid var(--el-border-color); border-radius: 4px; background: var(--el-bg-color); color: inherit }
button:not(:disabled) { cursor: pointer; color: var(--el-color-primary) }
button:disabled { opacity: .6 }
.scroll { overflow-x: auto }
table { border-collapse: collapse; width: 100% }
th, td { text-align: left; padding: .5rem; border-bottom: 1px solid var(--el-border-color-lighter); white-space: nowrap }
td label { display: flex; align-items: center }
code { overflow-wrap: anywhere }
article { border-top: 1px solid var(--el-border-color); padding: .5rem 0 }
.recovery { padding: .75rem; background: var(--el-color-warning-light-9); align-items: center }
</style>
