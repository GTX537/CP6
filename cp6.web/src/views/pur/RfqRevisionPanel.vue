<template>
  <section class="rfq-revisions">
    <button type="button" :aria-expanded="open" data-test="toggle" @click="toggle">{{ t('询价修订与采购依据') }}</button>
    <div v-if="open" class="workspace">
      <div class="toolbar">
        <button v-if="options && hasCreate" data-test="new" @click="newDraft">{{ t('新建询价') }}</button>
        <button data-test="refresh" @click="refresh">{{ t('刷新修订列表') }}</button>
      </div>
      <p v-if="message" role="status">{{ t(message) }}</p>
      <section v-if="pending.length" :aria-label="t('原命令恢复')">
        <h3>{{ t('原命令恢复') }}</h3>
        <div v-for="p in pending" :key="p.key" class="toolbar">
          <code>{{ p.key }}</code>
          <span>{{ t(p.state==='UNKNOWN' ? '结果待确认' : '已确认本次未写入') }}</span>
          <button v-if="p.state==='UNKNOWN'" data-test="recover" @click="check(p)">{{ t('查询原结果') }}</button>
          <button v-else data-test="retry" @click="check(p,true)">{{ t('同键重试') }}</button>
          <button v-if="options?.capabilities.includes('pur-rfq:command.fence') && canFenceRfq(p)" data-test="fence"
            @click="seal(p)">{{ t('封闭未提交的本地命令') }}</button>
        </div>
      </section>
      <table v-if="rows.length">
        <thead><tr><th>{{ t('询价单号') }}</th><th>{{ t('原件类型') }}</th><th>{{ t('业务版本') }}</th><th>{{ t('站点') }}</th></tr></thead>
        <tbody><tr v-for="row in rows" :key="row.id">
          <td><button type="button" @click="select(row)">{{ row.rfqNo }}</button></td>
          <td>{{ t(rfqKinds[row.kind]?.[0] || row.kind) }}</td><td>{{ row.businessVersion }}</td><td>{{ row.siteKey }}</td>
        </tr></tbody>
      </table>
      <section v-if="detail">
        <h3>{{ detail.rfqNo }} · {{ t(rfqKinds[detail.kind]?.[0] || detail.kind) }} {{ detail.businessVersion }}</h3>
        <div class="toolbar"><button v-for="form in forms" :key="form.path+form.label" @click="edit(form)">{{ t(form.label) }}</button></div>
        <details><summary>{{ t('查看原件及状态记录') }}</summary><pre>{{ JSON.stringify({data:detail.data,states:detail.states},null,2) }}</pre></details>
      </section>
      <form v-if="editing" @submit.prevent="submit">
        <h3>{{ t(editing.label) }}</h3>
        <label v-for="field in fields" :key="field.key">{{ t(fieldNames[field.key] || field.key) }}
          <select v-if="field.key==='purpose' && editing.path==='rfqs'" :value="field.text" @change="change(field,$event)">
            <option value="MARKET">{{ t('市场调查') }}</option><option value="PROCUREMENT">{{ t('采购选择') }}</option>
          </select>
          <select v-else-if="field.key==='siteKey'" :value="field.text" @change="change(field,$event)">
            <option v-for="site in options?.sites" :key="site.siteKey" :value="site.siteKey">{{ site.legalEntityKey }} / {{ site.siteKey }} · {{ site.evidenceMode }}</option>
          </select>
          <textarea v-else-if="field.json" :name="field.key" :value="field.text" rows="4" @input="change(field,$event)" />
          <input v-else :name="field.key" :value="field.text" :readonly="field.readonly" @input="change(field,$event)" />
        </label>
        <div class="toolbar"><button type="submit" data-test="submit" :disabled="submitting || pending.some(p=>p.state==='UNKNOWN')">{{ t('提交') }}</button>
          <button type="button" data-test="cancel" @click="closeEditor">{{ t('取消编辑') }}</button></div>
      </form>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT } from '@/auth/identity'
import { canFenceRfq, fenceRfq, invalidateRfqDraft, recoverRfq, retryRfq, rfqFailure, rfqId, rfqPending, submitRfq, syncRfqIdentity, type RfqPending } from '@/auth/rfqRecovery'
import { rfqRevisions, type RfqOptions, type RfqSummary, type RfqDetail, type RfqReceipt } from '@/api/pur/rfqRevisions'
import { fieldNames, rfqForms, rfqKinds, type RfqForm } from './rfqRevisionForms'
const { t }=useI18n()
const open=ref(false), options=ref<RfqOptions>(), rows=ref<RfqSummary[]>([]), detail=ref<RfqDetail>(), editing=ref<RfqForm>()
const submitting=ref(false), message=ref(''), pending=rfqPending
const forms=computed(()=>options.value ? rfqForms(options.value,detail.value) : [])
const hasCreate=computed(()=>options.value && rfqForms(options.value).length>0)
interface Field {key:string; text:string; json:boolean; nullable:boolean; readonly:boolean}
const fields=ref<Field[]>([])
let seq=0
const errors: Record<string,string> = {
  RFQ_NOT_FOUND:'当前范围内未找到原件。请刷新权限与列表。',
  RFQ_RECEIPT_MISMATCH:'返回结果与原命令不符，请查询原结果。',
  RFQ_RESOLVE_ORIGINAL:'请先查询未确认命令的原结果。',
  RFQ_OUTCOME_UNKNOWN:'提交结果未知，请查询原结果。',
  RFQ_COMMAND_CONTENT_CONFLICT:'原键已绑定其他正文，请查询原结果。',
  TECHNICAL_RETRY:'事务已回滚，可以同键重试。',
  RFQ_INVALID_INPUT:'字段格式错误，请核对后提交。',
  RFQ_SHARE_CONFLICT:'来源份额与选定数量不符，请核对来源。',
  RFQ_SCOPE_CONFLICT:'发行或采购选择的来源范围已经改变，请核对替代明细。',
  RFQ_QUOTE_WITHDRAWN:'供应商已撤回这行报价，请重新选择。',
  RFQ_QUOTE_QUANTITY_UNPROVEN:'报价未说明可供数量，请补充供应商凭证。',
  RFQ_SUPPLIER_EVIDENCE_REQUIRED:'请提供涵盖本次撤回行的供应商凭证。',
  RFQ_FX_CONVERSION_REQUIRED:'缺少该币对的金额换算依据，请核对金额政策。',
  RFQ_SOURCE_INVALID:'来源对象或版本已变化，请重新核对。',
  PR_SHARE_SUPERSEDED:'申请已拆分或合并，请改用新申请。',
  RFQ_FEE_OCCURRENCE_CONFLICT:'费用发生项与商业组不一致，请核对报价。',
  RFQ_BINDING_CONFLICT:'来源范围前驱已变化，请刷新采购选择。',
  RFQ_VERSION_CONFLICT:'版本已变化，请刷新原件。',
  RFQ_TERMS_INCOMPLETE:'商业条款不完整，请补齐报价依据。',
  RFQ_APPROVAL_REJECTED:'审批已拒绝，请查看决定并处理拒绝原因。',
  RFQ_SUPPLIER_INELIGIBLE:'供应商当前不具备采购资格。',
  RFQ_TARGET_UNSUPPORTED:'订单适配方无法完整承接当前阶梯、费用或交期，请核对目标能力。',
  RFQ_PRICE_OVERLAP:'供应价格的期间和适用范围重叠，请提供准确的替代清单。',
  RFQ_NUMBER_POLICY_REQUIRED:'请核对本租户的询价采番规则。',
  RFQ_COMMAND_BUSY:'原命令仍在执行，请稍后查询原结果。',
  RFQ_COMMAND_ALREADY_OBSERVED:'原命令已有结果，请按原键查询。',
  RFQ_COMMAND_FENCED:'原命令已封闭，请查询原键确认。',
  RFQ_STATE_CONFLICT:'当前状态不允许此动作，请刷新原件。', RFQ_JSON_INVALID:'结构化字段格式有误，请核对后提交。',
}
function failure(error: unknown): string {
  const { code, status } = rfqFailure(error)
  const message = errors[code] ?? (status === 404 ? errors.RFQ_NOT_FOUND : undefined)
  if (message) return t(message)
  const fallback = status === 422 || status === 409 ? '业务校验未通过，请核对原件与输入。' : '操作暂不可用。'
  return t(fallback) + ' ' + code
}
function reset() { ++seq; submitting.value=false; editing.value=undefined; fields.value=[]; invalidateRfqDraft() }
function active(generation:number,stamp:string) { return open.value && generation===seq && stamp===syncRfqIdentity() }
function identityChange() { syncRfqIdentity(); reset(); message.value=''; options.value=undefined; rows.value=[]; detail.value=undefined; open.value=false }
onMounted(()=>{syncRfqIdentity();window.addEventListener(AUTH_EVENT,identityChange);window.addEventListener('storage',storageChange)})
function storageChange() { if (observedStamp!==syncRfqIdentity()) identityChange() }
let observedStamp=''
onUnmounted(()=>{++seq;window.removeEventListener(AUTH_EVENT,identityChange);window.removeEventListener('storage',storageChange)})
async function refresh() {
  reset(); detail.value=undefined; message.value=''; const n=seq, stamp=observedStamp=syncRfqIdentity()
  try {
    const [o,list]=await Promise.all([rfqRevisions.options(),rfqRevisions.records()])
    if (active(n,stamp)) { options.value=o; rows.value=list.items }
  } catch(e) { if (active(n,stamp)) {options.value=undefined;rows.value=[];message.value=failure(e)} }
}
function toggle() {open.value=!open.value; if (open.value) void refresh(); else {reset();rows.value=[];detail.value=undefined;message.value=''} }
async function select(row:RfqSummary) {
  reset(); detail.value=undefined; message.value=''
  const n=seq,stamp=syncRfqIdentity(),id=rfqId(row.id)
  if (!id || !rfqKinds[row.kind]) return
  try { const result=await rfqRevisions.detail(rfqKinds[row.kind]![1],id)
    if (active(n,stamp) && rfqId(result.id)===id && result.kind===row.kind) detail.value=result
  } catch(e) {if(active(n,stamp)) message.value=failure(e)}
}
const jsonKeys=new Set(['replacement','policyRef','replacementVoucherRef','amountPolicyRef','adapterContractRef','expectedDecisionApplicationRef'])
function edit(form:RfqForm) {
  reset(); message.value=''; editing.value=form
  fields.value=Object.entries(form.data).map(([key,value])=>{
    const json=value!==null && typeof value==='object' || jsonKeys.has(key)
    return {key,json,nullable:value===null,text:json ? JSON.stringify(value??null,null,2) : String(value??''),
      readonly:['expectedVersion','expectedBasisVersion','expectedDecisionVersion','expectedRfqVersion','buyerKey'].includes(key)}
  })
}
function newDraft() {if (options.value) {detail.value=undefined; const f=rfqForms(options.value)[0]; if(f) edit(f)} }
function closeEditor(){reset();message.value=''}
function change(field:Field,event:Event) {
  ++seq; submitting.value=false; invalidateRfqDraft(); message.value=''
  field.text=(event.target as HTMLInputElement).value
}
function definitive(result:RfqReceipt) {
  reset()
  if(result.outcome==='CANCELLED_NO_EFFECT'){message.value=t('已有凭据确认原命令未执行。');return}
  message.value=result.outcome==='REJECTED' ? t('已记录拒绝决定。')+' '+failure({response:{status:422,data:{code:result.errorCode}}}) :
    result.outcome==='ACCEPTED' ? '提交意图已记录，可查询采购组状态。' : '已保存原件。'
}
async function seal(p:RfqPending) {
  const n=++seq,stamp=syncRfqIdentity()
  try {const r=await fenceRfq(p);if(r && active(n,stamp)) definitive(r)}
  catch(e){if(active(n,stamp)) message.value=failure(e)}
}
async function submit() {
  const form=editing.value
  if (!form || submitting.value) return
  let raw:string
  try { raw=JSON.stringify(Object.fromEntries(fields.value.map(f=>[f.key,f.json ? JSON.parse(f.text) : f.nullable && !f.text ? null : f.text]))) }
  catch {message.value=errors.RFQ_JSON_INVALID!;return}
  const n=++seq,stamp=syncRfqIdentity();submitting.value=true
  try {
    const r=await submitRfq({action:form.access,kind:form.kind,effects:form.effects,method:form.method,path:form.path,existingId:form.existingId,raw})
    if (r && active(n,stamp)) {await refresh();if(open.value && stamp===syncRfqIdentity() && seq===n+1) definitive(r)}
  } catch(e){if(active(n,stamp)) message.value=failure(e)}
  finally {if(active(n,stamp)) submitting.value=false}
}
async function check(p:RfqPending,retry=false) {
  const n=++seq,stamp=syncRfqIdentity()
  try {const r=await (retry ? retryRfq(p) : recoverRfq(p));if(r && active(n,stamp)) {await refresh();if(active(n+1,stamp)) definitive(r)}}
  catch(e){if(active(n,stamp)) message.value=failure(e)}
}
</script>

<style scoped>
.rfq-revisions { margin-bottom: 1rem; }
.workspace { padding:1rem; border:1px solid var(--el-border-color); }
.toolbar { display:flex; flex-wrap:wrap; align-items:center; gap:.6rem; margin:.6rem 0; }
table { border-collapse:collapse; } th,td { text-align:left; padding:.4rem .85rem .4rem 0; }
form { max-width:52rem; } label { display:grid; grid-template-columns:minmax(8rem,14rem) 1fr; gap:.5rem; margin:.5rem 0; }
pre,textarea { white-space:pre-wrap; overflow-wrap:anywhere; } button { cursor:pointer; } code { overflow-wrap:anywhere; }
</style>
