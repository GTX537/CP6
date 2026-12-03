<template>
  <section class="policy-panel" :aria-label="tr('检验计划与策略')">
    <p v-if="context">{{ tr('证据模式') }} {{ context.evidenceMode }} · {{ tr('目录版本') }} {{ context.catalog }}</p>
    <p v-if="issue || recovery.error.value" role="alert">{{ explain(issue || recovery.error.value) }}</p>
    <div v-for="saved in recovery.pending.value" :key="saved.intent.command.operationId" class="actions">
      <code>{{ saved.intent.command.operationId }}</code>
      <button @click="recover(saved, false)">{{ tr('查询原操作') }}</button>
      <button v-if="saved.retry" @click="recover(saved, true)">{{ tr('按原键及原正文重试') }}</button>
    </div>
    <div class="actions">
      <button @click="load">{{ tr('刷新质量目录') }}</button>
      <label>{{ tr('独立质量规格') }}
        <select :value="specIndex" @change="chooseSpec(Number(($event.target as HTMLSelectElement).value))">
          <option value="-1">{{ tr('请选择') }}</option>
          <option v-for="(s,i) in specs" :key="s.version.reference.id" :value="i">{{ s.version.body.name }} · {{ s.version.reference.version }}</option>
        </select>
      </label>
    </div>
    <template v-if="selectedSpec">
      <p>{{ selectedSpec.version.body.site.id }} · {{ selectedSpec.version.body.stage }} · {{ selectedSpec.version.body.purposes.join('、') }}</p>
      <ul><li v-for="r in selectedSpec.version.body.requirements" :key="r.id">{{ r.characteristic }} · {{ r.method }} · {{ r.mandatory && !r.waivable ? tr('必须检验且不可豁免') : tr(r.applicability) }}</li></ul>
      <div class="actions">
        <button v-for="k in kinds" :key="k" @click="newDraft(k)">{{ tr(labels[k]) }}</button>
      </div>
      <table v-if="rows.length">
        <thead><tr><th>{{ tr('名称') }}</th><th>{{ tr('类型') }}</th><th>{{ tr('版本') }}</th><th>{{ tr('状态') }}</th></tr></thead>
        <tbody><tr v-for="row in rows" :key="row.reference.id + '/' + row.reference.version">
          <td><button @click="selectRow(row)">{{ row.original.input.name }}</button></td>
          <td>{{ tr(names[row.original.kind]) }}</td><td>{{ row.reference.version }}</td><td>{{ stateLabel(row.original.state) }}</td>
        </tr></tbody>
      </table>
      <div v-if="editor" class="editor">
        <label>{{ tr('名称') }} <input v-model="name" :disabled="!editable" maxlength="120" /></label>
        <label>{{ tr('质量决定') }}
          <select v-model="mode" :disabled="!editable || kind==='PLAN'">
            <option v-if="kind!=='GROUND'" value="REQUIRED">{{ tr('要求检验') }}</option>
            <option v-if="kind!=='PLAN'" value="NONE">{{ tr('逐项不适用') }}</option>
            <option v-if="kind!=='PLAN'" value="EXEMPT">{{ tr('逐项专业豁免') }}</option>
          </select>
        </label>
        <template v-if="editable">
          <label v-if="kind!=='POLICY'">{{ tr('专业批准原件') }}
            <select v-model="termIndex"><option :value="-1">{{ tr('待补充') }}</option>
              <option v-for="o in terms" :key="o.reference.id" :value="options.indexOf(o)">{{ o.original.purpose }} · {{ o.reference.id }}</option>
            </select>
          </label>
          <template v-if="kind==='POLICY' ? linkIndex < 0 : termIndex < 0">
            <label>{{ tr('总体单位') }} <select v-model="unitIndex">
              <option :value="-1">{{ tr('请选择') }}</option>
              <option v-for="(u,i) in units" :key="u.reference.id" :value="i">{{ u.profile.code }} · {{ u.profile.name }}</option>
            </select><button @click="loadUnits">{{ tr('查找单位') }}</button></label>
            <label>{{ tr('用途') }} <select v-model="purpose"><option v-for="p in selectedSpec.version.body.purposes" :key="p">{{ p }}</option></select></label>
            <label>{{ tr('有效起始') }} <input type="datetime-local" v-model="from" /></label>
            <label>{{ tr('有效截止') }} <input type="datetime-local" v-model="until" /></label>
          </template>
          <label v-if="kind!=='POLICY'">{{ tr('技术依据') }}
            <select v-model="technicalKey"><option value="">{{ tr('待补充') }}</option>
              <option v-for="o in technical" :key="o.reference.id" :value="o.reference.id">{{ o.reference.owner }} · {{ tr('技术不适用') }} · {{ o.reference.id }}</option>
              <option v-for="b in baselines" :key="b.reference.id" :value="b.reference.id">{{ tr('冻结工程基线') }} · {{ b.reference.id }}</option>
            </select>
            <button @click="loadBaselines">{{ tr('查找工程基线') }}</button>
          </label>
          <label v-if="kind==='POLICY'">{{ tr(mode==='REQUIRED' ? '冻结计划' : '已批准依据') }}
            <select v-model="linkIndex"><option :value="-1">{{ tr('请选择') }}</option>
              <option v-for="r in linkable" :key="r.reference.id + r.reference.version" :value="rows.indexOf(r)">{{ r.original.input.name }} · {{ r.reference.version }}</option>
            </select>
          </label>
        </template>
        <p v-if="selected?.original.packet">{{ tr('送审包摘要') }} <code>{{ selected.original.packet.inputDigest }}</code></p>
        <p v-if="selected?.original.approval">{{ tr('独立批准人') }} {{ selected.original.approval.actor }}</p>
        <label>{{ tr('操作原因') }} <input v-model="reason" maxlength="2000" /></label>
        <div class="actions">
          <button v-if="selected" @click="validateSaved">{{ tr('核验已保存版本') }}</button>
          <button v-for="action in actions" :key="action" :disabled="recovery.busy.value" @click="submit(action)">{{ tr(actionNames[action]) }}</button>
          <button v-if="selected?.original.approval" @click="successor">{{ tr('新建后继版本') }}</button>
          <button @click="closeEditor">{{ tr('关闭编辑') }}</button>
        </div>
      </div>
    </template>
    <div v-if="inspection.workOrderNo" class="actions">
      <button @click="resolve">{{ tr('解析本工单的当前策略') }}</button>
      <span v-if="preview">{{ preview.resolution.reason ? explain(preview.resolution.reason) : tr(preview.resolution.mode) }}</span>
      <button v-if="preview?.resolution.mode==='REQUIRED'" :disabled="recovery.busy.value" @click="adopt">{{ tr('采用计划并保存待检记录') }}</button>
    </div>
    <table v-if="preview?.taskContext">
      <caption>{{ tr('检验总体') }} {{ preview.taskContext.populationQuantity }} · {{ tr('来源分段') }} {{ preview.taskContext.mapping.partKey }} · {{ tr('任务族目录版本') }} {{ preview.taskContext.directoryRevision }}</caption>
      <thead><tr><th>{{ tr('叶内拟用范围') }}</th><th>{{ tr('永久坐标范围') }}</th></tr></thead>
      <tbody><tr><td>{{ formatRanges(preview.taskContext.localRanges) }}</td><td>{{ formatRanges(preview.taskContext.canonicalRanges) }}</td></tr></tbody>
    </table>
    <p v-for="r in preview?.resolution.sampling || []" :key="r.requirementId">{{ r.requirementId }} · {{ tr(r.kind) }} · {{ r.requiredCount ?? tr('仅指定测点') }}</p>
  </section>
</template>
<script setup lang="ts">
import { computed, onMounted, onBeforeUnmount, ref, watch } from 'vue'
import { AUTH_EVENT } from '@/auth/identity'
import { useTOr } from '@/i18n/tOr'
import { qualityApi, type QualityView } from '@/api/mes/qualitySpecification'
import { baselineApi, type BaselineView } from '@/api/plm/engineeringBaselines'
import { uomApi, type UomVersion } from '@/api/erp/uomProfiles'
import { policyApi, type PolicyContext, type PolicyKind, type PolicyMode, type PolicyView, type PolicyInput, type PolicyCommand, type SourceOption, type Preview, type Binding } from '@/api/mes/qualityPolicy'
import { policyError, policyUuid, taskBasis, useQualityPolicyRecovery } from '@/auth/qualityPolicyRecovery'
import type { QualityInspectionDto } from '@/types/mes/mes'
const props=defineProps<{ inspection: QualityInspectionDto }>()
const emit=defineEmits<{ adopted:[inspectionNo:string,workOrderNo:string,previousNo:string|null] }>()
const tr=useTOr(), recovery=useQualityPolicyRecovery()
const formatRanges = (ranges: { from: string; to: string }[]) => ranges.map(r => `[${r.from}, ${r.to})`).join(' ∪ ')
const messages: Record<string,string> = {
  FAMILY_CURRENT_UNAVAILABLE:'缺少完整任务族目录，请取得专业任务来源后重新解析。',
  FAMILY_OBLIGATION_OPEN:'该范围仍有待检义务，请查看专业任务的当前处置。',
  QAP_MAPPED_COMMAND_REQUIRED:'该工单已登记来源映射，请重新解析工单后提交。',
  COORDINATE_NOT_AUTHORIZED:'拟用坐标超出获准范围，请核对来源分段。',
  SCOPE_NOT_COVERED:'当前有效范围未覆盖全部拟用坐标，请重新核对来源。',
  EFFECT_MAPPING_UNAVAILABLE:'缺少来源或效果映射原件，请核对分段及当前版本。',
  EFFECT_MAPPING_INCOMPLETE:'登记映射没有完整覆盖来源分段，请核对当前映射。',
  QAP_LOCK_PLAN_REQUIRED:'同笔业务的资源集合已变化，请重新解析全部分段。',
  QAP_EFFECT_NOT_AUTHORIZED:'当前证据不能授权这项业务，请核对处置及允许的用途。',
  CONSUMER_RESULT_REQUIRED:'缺少本次业务的原回执，事务已回滚。',
  FAMILY_PROOF_INCOMPLETE:'任务族成员或义务证据不完整，请联系任务负责人。',
  DEV_CLAIM_SCOPE_MISMATCH:'实际使用的坐标超出偏离份额，请核对准入范围。',
  DEV_CLAIM_NOT_CONFIRMED:'偏离份额尚未确认，请核对原预约及全部签章。',
  QAP_MAPPED_COMMAND_REQUIRED:'此工单已登记分段，请重新解析并按当前分段保存。',
  CONSUMER_RESULT_MISMATCH:'业务结果与拟用范围不一致，本次保存已回滚。',
  NO_RULE:'没有覆盖该工单的启用策略，请检查适用范围。',CONFLICT:'多条策略同时适用，请由质量负责人处理冲突。',
  RULE_OVERLAP:'该范围与已启用策略相交，请核对后继关系。',INCOMPLETE_RULE_SET:'当前无法核实全部可能适用的规则。',
  TECHNICAL_NA_UNPROVEN:'请取得产品主数据或工程签发的技术不适用原件。',QUALITY_REQUIREMENTS_INCOMPLETE:'请核对独立规格的完整要求和当前控制版本。',
  MANDATORY_NOT_WAIVABLE:'本规格有不可豁免的必检项，请编制检验计划。',UNSUPPORTED_BUDGET:'该依据含累计额度，当前合同无法批准。',
  EXPECTED_MISMATCH:'版本已变化，请刷新并核对后重新提交。',INDEPENDENT_APPROVAL_REQUIRED:'请由另一位有权人员审核送审包。',
  TECHNICAL_RETRY:'事务已回滚，可以按同一键和正文重试。',OPERATIONS_OUTCOME_UNKNOWN:'提交结果待确认，请查询原操作。',
  QAP_CHECK_ORIGINAL:'请先查询待确认的原操作。',QAP_ORIGINAL_UNCONFIRMED:'当前无法读取原结果，请保留原键继续查询。',
  QAP_RESPONSE_MISMATCH:'返回的结果与本次提交不符，请保留原键核查。',PROFESSIONAL_BASIS_MISSING:'请取得专业标准或豁免依据的准确原件。',
  QAP_SOURCE_UNAVAILABLE:'该工单没有可用的策略来源登记。',QAP_SOURCE_MISMATCH:'工单产品、厂区、阶段或数量与登记原件不符。',
  QAP_MEASUREMENT_RECEIPT_REQUIRED:'此入口仅登记待检，请由专业任务记录实测与结论。',NOT_FOUND_OR_NOT_VISIBLE:'当前没有可读取的原件。',
  PLAN_MISSING:'请选择冻结计划。',GROUND_MISSING:'请选择已批准的依据。',QAP_INPUT_INVALID:'请补齐名称、选定依据和操作原因。',
  QAP_READ_FAILED:'读取失败，请重新读取当前对象。',QAP_AUTH_CHANGED:'登录身份已改变，请刷新质量目录。',
  QAP_SAVED_VALID:'已保存版本的来源和专业要求通过当前核验。'
  ,TECHNICAL_NA_AUTHORITY_UNREGISTERED:'当前环境尚未登记该技术不适用签发方，请由签发方提供准确原件和控制头。'
  ,ACTION_FORBIDDEN:'当前动作权限不足，请核对授权。',OBJECT_FORBIDDEN:'当前范围无权操作该对象。'
  ,QAP_COMMAND_INVALID:'请核对命令字段与原因。',QAP_SCOPE_INVALID:'阶段、来源或有效范围不匹配。'
  ,PLAN_NOT_FROZEN:'请选择当前有效的冻结计划。',GROUND_NOT_APPROVED:'请选择当前有效的已批准依据。'
  ,UNSUPPORTED_PLAN:'抽样算法或参数与批准标准不符。',PLAN_COVERAGE_GAP:'抽样表没有连续覆盖全部获准总体。'
  ,MEMBER_SET_INCOMPLETE:'请核对完整物理成员集合。',QAP_PROFESSIONAL_HISTORY_PROTECTED:'既有专业实测须由任务负责人订正。'
  ,SAME_KEY_DIFFERENT_PAYLOAD:'此键已有其他正文，请核查原结果。',QAP_ORIGINAL_COMMAND_REQUIRED:'已登记工单须通过当前计划的待检入口写入。'
}
const explain=(code:string) => tr('quality.policy.'+code,messages[code] || tr('请按返回原因核对输入与当前权限。')+' '+code)
const kinds:PolicyKind[]=['PLAN','GROUND','POLICY']
const labels={ PLAN:'新建检验计划',GROUND:'新建豁免依据',POLICY:'新建检验策略' },names={ PLAN:'计划',GROUND:'依据',POLICY:'策略' }
const actionNames={ CREATE:'保存新版本',REVISE:'保存修订',SUBMIT:'送审',APPROVE:'独立批准',RETURN:'退回',FREEZE:'冻结',ACTIVATE:'启用',SUSPEND:'暂停',RESUME:'恢复',WITHDRAW:'撤回' }
const states:Record<string,string>={ DRAFT:'草稿',IN_REVIEW:'评审中',RETURNED:'已退回',APPROVED:'已批准',FROZEN:'已冻结',ACTIVE:'已启用',SUSPENDED:'已暂停',WITHDRAWN:'已撤回' }
const stateLabel=(s:string)=>tr(states[s] || s)
const context=ref<PolicyContext>(),specs=ref<QualityView[]>([]),specIndex=ref(-1),options=ref<SourceOption[]>([]),rows=ref<PolicyView[]>([]),baselines=ref<BaselineView[]>([])
const selectedSpec=computed(()=>specs.value[specIndex.value]),selected=ref<PolicyView>(),previous=ref<PolicyView>(),preview=ref<Preview>(),issue=ref('')
const units=ref<UomVersion[]>([]),unitIndex=ref(-1),purpose=ref(''),from=ref(''),until=ref('')
const kind=ref<PolicyKind>('PLAN'),mode=ref<PolicyMode>('REQUIRED'),name=ref(''),reason=ref(''),technicalKey=ref(''),termIndex=ref(-1),linkIndex=ref(-1),editor=ref(false),objectId=ref('')
const editable=computed(()=>!selected.value || ['DRAFT','RETURNED'].includes(selected.value.original.state))
const technical=computed(()=>options.value.filter(o=>o.schema==='QAP-REQ-TECHNICAL-NA-1'))
const terms=computed(()=>options.value.filter(o=>o.schema===(kind.value==='PLAN'?'QAP-STANDARD-1':'QAP-GROUND-BASIS-1')))
const linkable=computed(()=>rows.value.filter(r=>r.original.input.mode===mode.value && r.original.state===(mode.value==='REQUIRED'?'FROZEN':'APPROVED') && r.original.kind===(mode.value==='REQUIRED'?'PLAN':'GROUND')))
const actions=computed<(keyof typeof actionNames)[]>(()=>{
  const s=selected.value?.original.state,k=kind.value
  if(!s)return ['CREATE']
  if(s==='DRAFT'||s==='RETURNED')return k==='GROUND'?['REVISE','APPROVE']:['REVISE','SUBMIT']
  if(s==='IN_REVIEW')return ['APPROVE','RETURN']
  if(s==='APPROVED')return k==='PLAN'?['FREEZE','WITHDRAW']:k==='POLICY'?['ACTIVATE','WITHDRAW']:['WITHDRAW']
  if(s==='ACTIVE'||s==='FROZEN')return ['SUSPEND','WITHDRAW']
  return s==='SUSPENDED' ? k==='POLICY'?['RESUME','WITHDRAW']:['WITHDRAW'] : []
})
function invalidate(channel:string){recovery.replaceDraft(channel);issue.value=''}
function closeEditor(){invalidate('catalog');editor.value=false;selected.value=undefined;previous.value=undefined;objectId.value='';name.value='';reason.value='';technicalKey.value='';termIndex.value=-1;linkIndex.value=-1;unitIndex.value=-1;from.value='';until.value='';purpose.value=selectedSpec.value?.version.body.purposes[0] || ''}
function clear(){closeEditor();recovery.clearContext();context.value=undefined;specs.value=[];specIndex.value=-1;options.value=[];rows.value=[];baselines.value=[];preview.value=undefined}
function newDraft(k:PolicyKind){closeEditor();kind.value=k;mode.value=k==='GROUND'?'NONE':'REQUIRED';objectId.value=crypto.randomUUID();editor.value=true;invalidate(k+'/'+objectId.value)}
function selectRow(row:PolicyView){
  closeEditor();selected.value=row;kind.value=row.original.kind;mode.value=row.original.input.mode;name.value=row.original.input.name;objectId.value=row.reference.id;editor.value=true
  const input=row.original.input;technicalKey.value=input.bindings[0]?.technicalNa?.id || input.bindings[0]?.baseline?.id || ''
  termIndex.value=options.value.findIndex(o=>o.reference.digest===input.professionalTerms?.digest && policyUuid(o.reference.id)===policyUuid(input.professionalTerms?.id || ''))
  const link=input.plan || input.ground;linkIndex.value=rows.value.findIndex(r=>link && r.reference.version===link.version && r.reference.digest===link.digest && policyUuid(r.reference.id)===policyUuid(link.id))
  invalidate(row.original.kind+'/'+policyUuid(row.reference.id)+'/'+row.reference.version)
}
function successor(){const old=selected.value;if(!old)return;selectRow(old);selected.value=undefined;previous.value=old;invalidate('successor/'+policyUuid(old.reference.id))}
watch([mode,name,reason,technicalKey,termIndex,linkIndex,unitIndex,purpose,from,until],()=>invalidate(kind.value+'/'+policyUuid(objectId.value)),{flush:'sync'})
watch(()=>props.inspection,()=>{preview.value=undefined;invalidate('inspection/'+props.inspection.workOrderNo)},{deep:true,flush:'sync'})
async function read<T>(request:()=>Promise<{data:T}>,apply:(v:T)=>void){
  const token=recovery.capture()
  try{const r=await request();if(recovery.current(token)){apply(r.data);return true}}catch(e){if(recovery.current(token))issue.value=policyError(e)}
  return false
}
async function load(){clear();if(await read(policyApi.context,c=>{context.value=c;recovery.configure(c)}))await read(()=>qualityApi.list(),v=>{specs.value=v})}
async function chooseSpec(i:number){
  closeEditor();specIndex.value=i;rows.value=[];options.value=[];baselines.value=[]
  const s=selectedSpec.value;if(!s)return;invalidate('spec/'+policyUuid(s.version.reference.id))
  await Promise.all([read(()=>policyApi.catalog(s.version.reference.id),v=>{rows.value=v}),read(()=>policyApi.options(s.version.reference),v=>{options.value=v})])
}
async function loadBaselines(){invalidate('baselines/'+policyUuid(objectId.value));await read(()=>baselineApi.list(),v=>{baselines.value=v.filter(b=>policyUuid(b.original.check.input.productRef?.id || '')===policyUuid(selectedSpec.value?.version.body.product.id || ''))})}
async function loadUnits(){invalidate('units/'+policyUuid(objectId.value));await read(()=>uomApi.list(),v=>{units.value=v.filter(u=>u.isCurrent && u.profile.enabled)})}
function buildInput():PolicyInput {
  const spec=selectedSpec.value!,term=options.value[termIndex.value],link=rows.value[linkIndex.value]
  const origin = (selected.value ?? previous.value)?.original.input
  const first = origin?.bindings[0]
  const priorTechnical = first?.technicalNa ?? first?.baseline
  const keepTechnical = !technicalKey.value ? !priorTechnical : !!priorTechnical && policyUuid(priorTechnical.id) === policyUuid(technicalKey.value)
  const base = baselines.value.find(b => policyUuid(b.reference.id) === policyUuid(technicalKey.value))
  const na = technical.value.find(o => policyUuid(o.reference.id) === policyUuid(technicalKey.value))
  const evidence = first && keepTechnical
    ? { baseline: first.baseline, technicalNa: first.technicalNa, technicalNaControl: first.technicalNaControl,
        dispatchId: first.dispatchId, useAuthorization: first.useAuthorization }
    : { baseline: base?.reference ?? null, technicalNa: na?.reference ?? null, technicalNaControl: na?.control ?? null,
        dispatchId: null, useAuthorization: null }
  const oldTerms = origin?.professionalTerms
  const keepTerms = !term || oldTerms && oldTerms.owner === term.reference.owner && oldTerms.version === term.reference.version &&
    oldTerms.digest === term.reference.digest && policyUuid(oldTerms.id) === policyUuid(term.reference.id)
  let bindings:Binding[]
  if(kind.value==='POLICY' && link){if(!linkable.value.includes(link))throw Error(mode.value==='REQUIRED'?'PLAN_MISSING':'GROUND_MISSING');bindings=link.original.input.bindings}
  else if (origin && first && keepTechnical && keepTerms) bindings = origin.bindings
  else if (term) {
    bindings = [{ scope: term.original.authorizedScope, specification: spec.version.reference, specificationControl: spec.controlReference,
      ...evidence }, ...(origin?.bindings.slice(1) ?? [])]
  } else if (origin && first) {
    bindings = [{ ...first, ...evidence }, ...origin.bindings.slice(1)]
  } else {
    const u=units.value[unitIndex.value],s=spec.version.body
    const sourceKinds:Record<string,string>={IQC:'PURCHASE_RECEIPT',IPQC:'OPERATION',FQC:'OUTPUT',TRIAL_INSPECTION:'TRIAL_OUTPUT'}
    const sourceKind=sourceKinds[s.stage]
    if(!sourceKind || !u || !purpose.value || !from.value || !until.value)throw Error('QAP_INPUT_INVALID')
    bindings=[{scope:{product:s.product,site:s.site,stage:s.stage,sourceKind,purpose:purpose.value,populationUnit:u.reference,
      minimum:'0',maximum:null,from:new Date(from.value).toISOString(),until:new Date(until.value).toISOString(),supplier:null,supplierNotApplicable:null},
      specification:spec.version.reference,specificationControl:spec.controlReference,...evidence}]
  }
  if(!name.value.trim())throw Error('QAP_INPUT_INVALID')
  return {name:name.value,mode:mode.value,bindings,professionalTerms:kind.value==='POLICY'?null:term?.reference || null,
    characteristics:kind.value==='PLAN'?term?.original.characteristics || null:null,decisions:kind.value==='GROUND'?term?.original.decisions || null:null,
    plan:kind.value==='POLICY'&&mode.value==='REQUIRED'?link?.reference || null:null,ground:kind.value==='POLICY'&&mode.value!=='REQUIRED'?link?.reference || null:null}
}
async function submit(action:string){
  issue.value='';if(!context.value||!reason.value.trim()){issue.value='QAP_INPUT_INVALID';return}
  try{
    const r=selected.value,p=previous.value?.reference
    const body:Omit<PolicyCommand,'operationId'>={kind:kind.value,objectId:objectId.value,version:r?.reference.version || (p?.version || 0)+1,action,
      expected:r?.expected || {draft:0,control:0,catalog:context.value.catalog},previous:p || null,
      reviewPacketId:action==='RETURN'||action==='APPROVE'?r?.original.packet?.id || null:null,
      input:action==='CREATE'||action==='REVISE'?buildInput():null,reason:reason.value}
    const result=await recovery.submit({type:'policy',command:{...body,operationId:recovery.operation(body)}})
    if(result && 'reference' in result){context.value.catalog=result.catalog;await chooseSpec(specIndex.value);const row=rows.value.find(x=>policyUuid(x.reference.id)===policyUuid(result.reference.id) && x.reference.version===result.reference.version);if(row)selectRow(row)}
  }catch(e){issue.value=policyError(e)}
}
async function resolve(){invalidate('preview/'+props.inspection.workOrderNo);preview.value=undefined;await read(()=>policyApi.preview(props.inspection.workOrderNo),v=>{preview.value=v})}
async function validateSaved(){
  const selectedRef=selected.value?.reference
  if(!selectedRef)return
  invalidate('validate/'+policyUuid(selectedRef.id))
  await read(()=>policyApi.validate(selectedRef.id,selectedRef.version),v=>{
    if(!v?.reference || policyUuid(v.reference.id)!==policyUuid(selectedRef.id) || v.reference.version!==selectedRef.version ||
      v.reference.revision!==selectedRef.revision || v.reference.digest!==selectedRef.digest)throw Error('QAP_RESPONSE_MISMATCH')
    issue.value=v.complete?'QAP_SAVED_VALID':v.reason || 'QAP_INPUT_INVALID'
  })
}
async function adopt(){
  const p=preview.value;if(!p?.resolution.policy)return
  const body={ inspection:JSON.parse(JSON.stringify(props.inspection)) as QualityInspectionDto, inspectionNo:props.inspection.inspectionNo || null,
    expectedSource:p.sourceRevision,expectedCatalog:p.resolution.catalog,policy:p.resolution.policy,
    ...(p.taskContext ? { expectedTaskContext:p.contextStamp } : {}) }
  if(p.taskContext && !p.contextStamp){issue.value='EFFECT_MAPPING_UNAVAILABLE';return}
  const result=await recovery.submit({type:'inspection',workOrderId:p.workOrderId,taskBasis:p.taskContext ? taskBasis(p.taskContext) : undefined,
    directory:p.taskContext ? {revision:p.taskContext.directoryRevision,digest:p.taskContext.directoryDigest} : undefined,
    command:{...body,operationId:recovery.operation(body)}})
  if(result && 'inspectionNo' in result)emit('adopted',result.inspectionNo,body.inspection.workOrderNo,body.inspectionNo)
}
async function recover(row:(typeof recovery.pending.value)[number],retry:boolean){
  const r=await recovery.recover(row,retry);if(!r)return
  if('inspectionNo' in r && row.intent.type==='inspection')
    emit('adopted',r.inspectionNo,row.intent.command.inspection.workOrderNo,row.intent.command.inspectionNo)
  else if('reference' in r)await load()
}
function identityChange(){clear();issue.value='QAP_AUTH_CHANGED'}
onMounted(()=>{window.addEventListener(AUTH_EVENT,identityChange);void load()})
onBeforeUnmount(()=>{invalidate('unmounted');window.removeEventListener(AUTH_EVENT,identityChange)})
</script>
<style scoped>
.policy-panel { display: grid; gap: .85rem; padding: 1rem 0; }
.actions, .editor { display: flex; flex-wrap: wrap; gap: .65rem; align-items: center; }
.editor { border-block: 1px solid var(--el-border-color); padding: .75rem 0; }
label { display: inline-flex; align-items: center; gap: .4rem; }
th,td { text-align: start; padding: .36rem .5rem; } code { overflow-wrap: anywhere; }
</style>
