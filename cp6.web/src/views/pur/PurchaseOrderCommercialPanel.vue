<template>
  <section>
    <button type="button" @click="toggle">{{ t(open ? '收起来源订单' : '来源订单与供应确认') }}</button>
    <div v-if="open">
      <p v-if="message" role="status">{{ t(message) }}</p>
      <div v-if="poPending && poPending.action !== 'work'" class="recovery">
        <span>{{ t(poPending.state==='UNKNOWN'?'提交结果待核':'原请求已回滚') }} · {{ poPending.key }}</span>
        <button type="button" @click="recover">{{ t('按原键查询') }}</button>
        <button v-if="poPending.state==='ROLLED_BACK'" type="button" @click="retry">{{ t('同键同体重试') }}</button>
        <button v-if="poPending.state==='UNKNOWN' && localPoFence(poPending.action) && options?.capabilities.includes('pur-po:command.fence')"
          type="button" @click="fence">{{ t('封闭尚未执行的本地请求') }}</button>
      </div>
      <form @submit.prevent="loadOrder">
        <label>{{ t('订单标识') }} <input v-model="orderKey" @input="changedTarget" /></label>
        <button>{{ t('查看订单') }}</button>
      </form>
      <form v-if="can('create') || can('prepare')" @submit.prevent="send(sourceAction)">
        <label>{{ t('建单来源') }} <select v-model="sourceAction" @change="changeSource">
          <option value="create">{{ t('已保护的询价组') }}</option>
          <option value="createAuthorized">{{ t('已批准的采购申请') }}</option>
        </select></label>
        <label>{{ t(sourceAction==='create'?'已保护的采购组':'准备单标识') }} <input v-model="group" @input="changeGroup" /></label>
        <template v-if="sourceAction==='createAuthorized'">
          <button type="button" @click="loadPreparation">{{ t('读取准备单') }}</button>
          <p v-if="prepared">{{ stateName(prepared.state) }} · {{ prepared.version }}</p>
          <label v-if="can('prepare')">{{ t('准备单内容') }} <textarea v-model="preparationDraft" rows="9" @input="changed"/></label>
          <button v-if="can('prepare') && !prepared" type="button" @click="send('prepare')">{{ t('新建准备单') }}</button>
          <button v-if="can('prepare') && prepared && prepared.state!=='CREATED'" type="button" @click="send('editPreparation')">{{ t('保存准备单') }}</button>
          <button v-if="can('prepare') && prepared && prepared.state!=='CREATED'" type="button" @click="send('validatePreparation')">{{ t('校验来源与商业依据') }}</button>
        </template>
        <label v-if="sourceAction==='create'">{{ t('冻结清单摘要') }} <input v-model="hash" @input="changed" /></label>
        <button v-if="can('create') && (sourceAction==='create' || prepared?.state==='VALIDATED')">{{ t('按来源创建订单') }}</button>
      </form>
      <article v-if="order">
        <h3>{{ order.poNo }}</h3>
        <p>{{ t('商业修订') }} {{ order.initialRevisionId }} · {{ stateName(order.state) }} · {{ stateName(order.confirmation) }}</p>
        <p>{{ t('商业摘要') }} <code>{{ order.contentHash }}</code></p>
        <p v-for="id in order.supplierCommitmentChanged" :key="id">{{ t('供应商已变更此前确认的回应') }} · {{ id }}</p>
        <table>
          <thead><tr><th>{{ t('物料') }}</th><th>{{ t('订单数量') }}</th><th>{{ t('阶梯单价') }}</th><th>{{ t('货款') }}</th><th>{{ t('分交期') }}</th></tr></thead>
          <tbody><tr v-for="line in order.content.lines" :key="line.id">
            <td>{{ line.itemKey }}</td><td>{{ line.quantity }} {{ line.uomCode }}</td>
            <td><div v-for="(tier,i) in line.appliedTiers" :key="i">{{ tier.appliedQty }} × {{ tier.unitPrice }}</div></td>
            <td>{{ line.goodsAmount }} {{ order.currency }}</td>
            <td><div v-for="s in line.schedules" :key="s.id">{{ s.quantity }} · {{ s.id }}</div></td>
          </tr></tbody>
        </table>
        <p v-for="rate in order.content.rates" :key="rate.selectionId">{{ t('冻结汇率') }} {{ rate.rate }}</p>
        <p v-for="tax in order.content.taxSnapshots" :key="tax.manifestRowId">
          {{ t('冻结税率') }} {{ tax.rate }} · {{ t('货款') }} {{ tax.goodsAmount }} {{ order.currency }}
          · {{ t('税码版本') }} {{ tax.versionRef.id }} / {{ tax.versionRef.version }}
        </p>
        <form v-if="available.length" @submit.prevent="send(action)">
          <label>{{ t('订单操作') }} <select :value="action" @change="selectAction(($event.target as HTMLSelectElement).value as PoAction)">
            <option v-for="item in available" :key="item" :value="item">{{ t(labels[item]) }}</option>
          </select></label>
          <label>{{ t('操作依据') }} <textarea v-model="draft" rows="9" @input="changed" /></label>
          <button>{{ t(labels[action]) }}</button>
        </form>
        <details><summary>{{ t('商业原件与操作记录') }}</summary><pre>{{ JSON.stringify(order, null, 2) }}</pre></details>
      </article>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { purchaseId as uuid } from '@/auth/purchaseId'
import { createPoDraft, localPoFence, poError, poPending, syncPoIdentity } from '@/auth/poRecovery'
import { commercialOrders, poActions, type CommercialOptions, type CommercialPreparation, type PoAction, type PoCommercialView } from '@/api/pur/commercialOrders'

const {t}=useI18n()
const recovery = createPoDraft()
const states:Record<string,string>={DRAFT:'草稿',VALIDATED:'已校验',CREATED:'已建单',ACTIVE:'已发行',
  NOT_CONFIRMED:'尚未确认',PARTIAL:'部分确认',CONFIRMED:'已确认',DISPUTED:'供应商承诺有争议'}
const stateName=(key:string)=>t(states[key]??key)
const open=ref(false), options=ref<CommercialOptions>(), order=ref<PoCommercialView>()
const orderKey=ref(''), group=ref(''), hash=ref(''), draft=ref(''), message=ref('')
const sourceAction=ref<'create'|'createAuthorized'>('create')
const prepared=ref<CommercialPreparation>(),preparationDraft=ref('')
let draftKey=crypto.randomUUID()
const action=ref<PoAction>('approval')
let sequence=0
const labels:Record<PoAction,string>={work:'履约工作',create:'按来源创建订单',createAuthorized:'按已批准申请建单',prepare:'新建准备单',editPreparation:'保存准备单',validatePreparation:'校验来源与商业依据',approval:'提交订单审批',release:'发行订单',acknowledge:'登记供应商回应',confirm:'确认分交期'}
const errors:Record<string,string>={
  PR_SHARE_SUPERSEDED:'申请已拆分或合并，请改用新申请。',
  PO_RECEIPT_MISMATCH:'回执与原请求不符，请保留原键查询。',PO_INVALID_INPUT:'请核对标识、摘要和业务字段。',
  PO_RESOLVE_ORIGINAL:'上笔提交结果待核，请按原键查询。',PO_OUTCOME_UNKNOWN:'提交结果待核，请保留原键。',
  TECHNICAL_RETRY:'本次事务已回滚，可以同键同体重试。',PO_NOT_FOUND:'当前范围内未找到原件。',
  PO_ACK_SUPERSEDED:'供应商回应已发生变化，请重新读取当前回应。',PO_SCHEDULE_ACCEPTANCE_INCOMPLETE:'供应商尚未完整接受该分交期。',
  PO_DELIVERY_CONFLICT:'承诺日期与约定冲突，请核对交期条款。',PO_APPROVAL_POLICY_MISSING:'请核对审批依据及适用范围。',
  PO_RECORDED_PO_DELIVERY_CONFLICT:'交期冲突的决定已记录。请在订单记录中查看原评估。',
  PO_RECORDED_PO_DELIVERY_UNRESOLVED:'交期依据不足的决定已记录。请在订单记录中查看原评估。',
  PO_FENCED_NO_EFFECT:'原本地请求已封闭，未产生业务效果。',PO_COMMAND_ALREADY_OBSERVED:'原请求已有结果，请按原键查看。',
  PO_CREATION_FENCED:'来源已封闭。已记录该组未建单的最终凭证。',
  PO_COMMAND_CONTENT_CONFLICT:'原键已被占用，请按原键查询。',PO_REVISION_CONFLICT:'订单版本已变化，请重新读取。',
}
function report(error:unknown) { const code=poError(error); message.value=errors[code] ?? (code+' · '+t('请核对订单及原业务依据。')) }
function can(a:PoAction) {
  return !!options.value?.canWriteCommercial && options.value.capabilities.includes('pur-po:'+poActions[a].capability)
    && (a!=='release' || options.value.capabilities.includes('pur-po:attachment.disclose'))
}
const available=computed(()=> (order.value?.state==='DRAFT'?['approval','release']:['acknowledge','confirm']).filter(a=>can(a as PoAction)) as PoAction[])
function changed() { sequence++; draftKey=crypto.randomUUID();recovery.invalidate(); message.value='' }
function changedTarget() { changed(); order.value=undefined; draft.value='' }
function selectAction(a:PoAction) {
  changed(); action.value=a
  if(!order.value) {draft.value='';return}
  const o=order.value
  const evidence=(owner:string)=>({owner,id:'',version:''})
  const approval=[...o.events].reverse().find(e=>e.kind==='APPROVAL_RECORDED')
  const ack=[...o.events].reverse().find(e=>e.kind==='SUPPLIER_RESPONSE_RECORDED')
  const heads=(o.responseHeads??[]).filter(h=>h.state==='CURRENT' && h.acknowledgementId===ack?.id && h.response?.response==='ACCEPTED')
  const inputs={
    work:{},
    create:{},createAuthorized:{},prepare:{},editPreparation:{},validatePreparation:{},approval:{subjectKind:'PO_RELEASE',subjectId:o.initialRevisionId,expectedVersion:o.revisionVersion,policyRef:evidence('PO_RELEASE_POLICY'),reason:'',replacesSubmissionId:approval?.id??null},
    release:{expectedOrderVersion:o.version,expectedRevisionVersion:o.revisionVersion,approvalSubmissionId:approval?.id??'',recipientKey:'',disclosureEvidenceRef:evidence('PO_DISCLOSURE')},
    acknowledge:{revisionId:o.initialRevisionId,releasedContentHash:o.contentHash,supplierAcknowledgementRef:evidence('PO_SUPPLIER_RESPONSE'),
      lines:o.content.lines.flatMap(l=>l.schedules.map(s=>({scheduleId:s.id,quantity:s.quantity,uomCode:l.uomCode,response:'ACCEPTED',proposedDelivery:null,reason:null}))),notes:null},
    confirm:{expectedOrderVersion:o.version,revisionId:o.initialRevisionId,acknowledgementId:ack?.id??'',expectedAcknowledgementVersion:ack?.version??'',
      scheduleIds:heads.map(h=>h.scheduleId),expectedResponseHeads:heads.map(h=>({scheduleId:h.scheduleId,headId:h.headId,expectedHeadRevision:h.headRevision,responseRef:h.response!.responseRef})),confirmationPolicyRef:evidence('PO_CONFIRMATION_POLICY')},
  }
  draft.value=JSON.stringify(inputs[a],null,2)
}
function ticket() { const n=++sequence, stamp=identityStamp(); return ()=>open.value && sequence===n && identityStamp()===stamp }
async function loadOrder() {
  const id=uuid(orderKey.value)
  if(!id){report(new Error('PO_INVALID_INPUT'));return}
  changedTarget()
  const live=ticket()
  try{const result=await commercialOrders.order(id); if(live() && uuid(result.id)===id){order.value=result;selectAction(available.value[0]??'approval')}}
  catch(e){if(live())report(e)}
}
async function loadPreparation() {
  const id=uuid(group.value)
  if(!id){report(new Error('PO_INVALID_INPUT'));return}
  const live=ticket()
  try {
    const result=await commercialOrders.preparation(id)
    if(live() && uuid(result.id)===id){changed();prepared.value=result;preparationDraft.value=JSON.stringify(result.input,null,2)}
  } catch(e){if(live())report(e)}
}
async function execute(run:()=>Promise<string|undefined>,a:PoAction) {
  const live=ticket()
  try{const id=await run();if(live() && id){
    if(poActions[a].kind==='PREPARATION'){sourceAction.value='createAuthorized';group.value=id;await loadPreparation()}
    else{orderKey.value=id;await loadOrder()}
  }}
  catch(e){if(live())report(e)}
}
async function send(a:PoAction) {
  const id=uuid(a==='prepare'?draftKey:poActions[a].kind==='PREPARATION' || poActions[a].kind==='ORDER'?group.value:order.value?.id)
  if(!can(a) || !id){report(new Error('PO_INVALID_INPUT'));return}
  let raw=draft.value
  try{
    if(a==='create')raw=JSON.stringify({canonicalGroupKey:id,manifestHash:hash.value})
    if(a==='prepare')raw=preparationDraft.value
    if(a==='editPreparation')raw=JSON.stringify({...JSON.parse(preparationDraft.value),expectedVersion:prepared.value?.version})
    if(a==='validatePreparation')raw=JSON.stringify({expectedVersion:prepared.value?.version})
    if(a==='createAuthorized')raw=JSON.stringify({expectedVersion:prepared.value?.version,expectedValidatedSnapshotHash:prepared.value?.validatedSnapshotHash})
  }catch{report(new Error('PO_INVALID_INPUT'));return}
  await execute(()=>recovery.submit(a,id,raw,order.value?.initialRevisionId),a)
}
function recover(){const p=poPending.value;if(p)void execute(()=>recovery.query(p),p.action)}
function retry(){const p=poPending.value;if(p)void execute(()=>recovery.retry(p),p.action)}
function fence(){const p=poPending.value;if(p)void execute(()=>recovery.fence(p),p.action)}
function changeGroup(){
  changed()
  prepared.value=undefined
  const sites=options.value?.sites
  preparationDraft.value=JSON.stringify({siteKey:sites?.length===1?(sites[0]?.siteKey??''):'',buyerKey:options.value?.actorKey??'',
    supplierKey:null,orderKind:'STANDARD',orderDate:'',title:null,remarks:null,lines:[]},null,2)
}
function changeSource(){changeGroup();group.value='';hash.value=''}
function reset(){changedTarget();changeSource();sourceAction.value='create';orderKey.value='';options.value=undefined}
async function show(linkedOrder?:string){
  const live=ticket()
  try {
    const value=await commercialOrders.options()
    if(!live()) return
    options.value=value
    if(linkedOrder){
      orderKey.value=linkedOrder
      await loadOrder()
      return
    }
    const pending=poPending.value
    if(pending?.state==='UNKNOWN' && pending.action!=='work' && recovery.canResume(pending)) recover()
  }
  catch(e){if(live())report(e)}
}
function toggle(){open.value=!open.value;reset();if(open.value)void show()}
function identity(){syncPoIdentity();reset();if(open.value)void show()}
onMounted(()=>{
  syncPoIdentity()
  window.addEventListener(AUTH_EVENT,identity)
  const ids=new URLSearchParams(window.location.search).getAll('poId')
  const linked=ids.length===1 && uuid(ids[0]!)
  if(linked){open.value=true;void show(linked)}
})
onUnmounted(()=>{sequence++;recovery.dispose();window.removeEventListener(AUTH_EVENT,identity)})
</script>
<style scoped>
section {margin-block:1rem}
form,.recovery {display:flex;flex-wrap:wrap;align-items:end;gap:.75rem;margin-block:1rem}
label {display:grid;gap:.25rem} textarea {min-width:min(36rem,75vw)}
th,td {text-align:left;padding:.4rem} pre {overflow:auto}
</style>
