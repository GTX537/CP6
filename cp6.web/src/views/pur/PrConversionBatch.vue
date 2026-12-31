<template>
  <section v-if="readable" class="batch" :aria-label="t('采购转单记录')">
    <div v-if="preview && canExecute">
      <p>{{ t('执行后将按组创建采购订单。建单不代表收货，未明组只按原编号核对。') }}</p>
      <button data-test="conversion-start" :disabled="busy || overlaps(preview) || !preview.groups.every(g=>g.eligible)"
        @click="start">{{ t('确认转采购单') }}</button>
    </div>
    <h4>{{ t('采购转单记录') }}</h4>
    <button data-test="batch-list" :disabled="busy" @click="listAgain">{{ t('查看本申请可见的转单组') }}</button>
    <p v-if="listIssue" role="status">{{ t(listIssue) }}</p>
    <p v-for="p in pending" :key="p.body.commandId">
      {{ t('待核对原命令') }} · {{ p.body.commandId }}
      <button :disabled="busy" data-test="batch-recover" @click="recover(p.body.commandId)">{{ t('只查原结果') }}</button>
      <button v-if="p.group && canRecover && (!ending(p) || canEnd)" :disabled="busy" data-test="group-retry"
        @click="retryGroup(p)">{{ t(ending(p)?'核对原号并重试结束':'核对原号并重试续办') }}</button>
      <button v-if="endable===p.body.commandId" :disabled="busy" data-test="batch-end" @click="end(p)">{{ t('再次核对后结束本机记录') }}</button>
      <button v-if="p.rolledBack && canExecute && !p.group && preview && 'previewToken' in p.body && p.body.previewToken===preview.previewToken"
        :disabled="busy" data-test="batch-retry" @click="submit(p,preview)">{{ t('已回滚，按原号重试') }}</button>
    </p>
    <form @submit.prevent="recover(originalId)">
      <label>{{ t('原命令编号') }} <input data-test="conversion-original-id" v-model.trim="originalId" @input="editOriginal" /></label>
      <button data-test="conversion-original" :disabled="busy || !uuid(originalId)" @click.prevent="recover(originalId)">{{ t('按原号查询') }}</button>
    </form>
    <p v-if="notice" role="status">{{ t(notice) }}</p>
    <p v-if="related.length" data-test="related-batches">
      {{ t('与所选份额对应的可见批次') }} · {{ related.join('、') }}
    </p>
    <template v-if="batch">
      <p>{{ t('批次') }} {{ batch.batchId }} · {{ t(states[batch.state]!) }} · {{ t('第') }} {{ batch.businessRevision }} {{ t('版') }}</p>
      <button data-test="batch-refresh" :disabled="busy" @click="refresh">{{ t('刷新批次') }}</button>
    </template>
    <article v-for="g in groups" :key="g.groupId" class="group">
      <p v-if="!batch && !single">{{ t('批次') }} {{ batchOf(g) }}</p>
      <h5>{{ g.frozen.kind==='VALUE'?g.frozen.value.supplierKey:'' }} · {{ t(states[g.state]!) }}</h5>
      <p>{{ t('组编号') }} {{ g.groupId }} · {{ t(g.identityBindingState==='BOUND'?'已绑定':'尚未绑定') }}</p>
      <p v-if="g.preparationId">{{ t('准备单') }} {{ g.preparationId }}</p>
      <p v-if="g.creationKey">{{ t('创建键') }} {{ g.creationKey }}</p>
      <p v-if="g.claimBundleRef.kind==='VALUE'">{{ t('来源保护凭据') }} {{ g.claimBundleRef.value.id }}</p>
      <ol>
        <li v-for="s in g.transportSteps" :key="s.transportCommandKey">
          {{ t(stepNames[s.step]!) }} · {{ t(stepStates[s.state]!) }} · {{ s.transportCommandKey }}
        </li>
      </ol>
      <template v-if="g.frozen.kind==='VALUE'">
        <p v-for="r in g.frozen.value.allocations" :key="r.grantRef.id">{{ t('份额') }} {{ r.grantRef.id }} · {{ r.quantity }} {{ r.uomCode }}
          · {{ r.commercialBasis.basisRef.id }} · {{ t('版本') }} {{ r.commercialBasis.basisRef.version }}</p>
      </template>
      <p v-if="g.errorCode">{{ t(reasons[g.errorCode]??'请采购负责人核对该组原件和办理权限。') }} · {{ g.errorCode }}</p>
      <p v-if="g.state==='UNKNOWN'">{{ t('请按上方未明步骤的原号核对。查不到结果时，联系采购订单负责人核实原命令，不能换号重建。') }}</p>
      <template v-if="g.possibleEffectGrantRefs.kind==='VALUE' && g.frozen.kind==='VALUE'">
        <p v-for="r in g.frozen.value.allocations" :key="'held-'+r.grantRef.id">{{ t('仍受保护') }} · {{ r.quantity }} {{ r.uomCode }}</p>
        <p>{{ t('请勿重复采购。若确认要终止，请采购申请负责人和采购订单负责人补齐覆盖整组及全部创建路径的终止证明，再按原组核对。缺任一证明仍保留占用，其他组可继续办理。') }}</p>
      </template>
      <template v-if="g.poId && g.poLines.kind==='VALUE'">
        <a :href="'/pur/po?poId='+uuid(g.poId)" target="_blank" rel="noopener">{{ t('查看采购单') }} {{ g.poNo }}</a>
        <button type="button" :disabled="busy" @click="order(g)">{{ t('核对采购单摘要') }}</button>
        <p v-for="l in g.poLines.value" :key="l.executionEffectId">{{ t('采购行') }} {{ l.poLineId }} · {{ t('份额') }} {{ l.grantRef.id }} · {{ l.quantity }} {{ l.sourceUom }}</p>
        <p v-if="summary?.id===g.poId">{{ summary.supplier }} · {{ summary.currency }} · {{ t('订单状态') }} {{ summary.state }}</p>
      </template>
      <button data-test="group-read" :disabled="busy" @click="readGroup(g)">{{ t('查原组') }}</button>
      <button v-if="canRecover && !['SUCCEEDED','REJECTED_NO_EFFECT'].includes(g.state)" :disabled="busy || pending.some(p=>p.group===uuid(g.groupId))"
        data-test="group-resume" @click="resume(g)">{{ t(g.state==='UNKNOWN'?'按原步骤核对':'继续办理本组') }}</button>
      <p v-else-if="!['SUCCEEDED','REJECTED_NO_EFFECT'].includes(g.state)">{{ t('请有转单执行、恢复和采购单办理权限的采购负责人接手。') }}</p>
      <template v-if="unclaimed(g)">
        <button v-if="canEnd" data-test="group-end" :disabled="busy || pending.some(p=>p.group===uuid(g.groupId))"
          @click="resume(g,true)">{{ t('结束未占用组并封闭原命令') }}</button>
        <p v-else>{{ t('如需结束本组，请联系有转单续办和采购命令封闭权的采购负责人。') }}</p>
      </template>
    </article>
  </section>
</template>

<script setup lang="ts">
import {computed,onBeforeUnmount,onMounted,ref,watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {usePermissionStore} from '@/stores/permission'
import {AUTH_EVENT,identityStamp,PR_BATCH_RECOVERY_PREFIX as prefix} from '@/auth/identity'
import {prConversion as api,type ConversionBatch,type ConversionGroup,type ConversionPreview,type VisibleConversions} from '@/api/pur/prConversion'
import {commercialOrders,type PoCommercialView} from '@/api/pur/commercialOrders'
import {messages} from './prMovementReasons'
import {uuid,same} from './prRevision'
import {states,validBatch,validGroup,validCommand,validVisible,originalMatches,type StoredCommand} from './prConversionBatch'

const props=defineProps<{prId:string;site:string;revision:string;rowVersion:string;preview?:ConversionPreview}>()
const emit=defineEmits<{consumed:[]}>()
const {t}=useI18n(),perm=usePermissionStore()
const pr=computed(()=>uuid(props.prId))
const readable=computed(()=>perm.loaded && ['pur-pr:query','pur-pr:source.read','pur-pr:approval.read','pur-pr:history.read',
  'pur-pr:commercial.read','pur-po:query','pur-po:source.read','pur-po:commercial.read'].every(x=>perm.has(x)))
const canExecute=computed(()=>readable.value && ['pur-pr:convert.execute','pur-po:command.read','pur-po:create.prepare',
  'pur-po:create.execute'].every(x=>perm.has(x)))
const canRecover=computed(()=>canExecute.value && perm.has('pur-pr:convert.recover'))
const canEnd=computed(()=>canRecover.value && perm.has('pur-po:command.fence'))
const batch=ref<ConversionBatch>(),single=ref<ConversionGroup>(),summary=ref<PoCommercialView>()
const visible=ref<VisibleConversions['batches']>([]),listIssue=ref('')
const groups=computed(()=>single.value?[single.value]:batch.value?.groups??visible.value.flatMap(b=>b.groups))
const batchOf=(g:ConversionGroup)=>visible.value.find(b=>b.groups.some(x=>uuid(x.groupId)===uuid(g.groupId)))?.batchId
const unclaimed=(g:ConversionGroup)=>g.claimBundleRef.kind==='EMPTY' && !g.poId &&
  !['SUCCEEDED','REJECTED_NO_EFFECT'].includes(g.state) && g.transportSteps[2]?.attempt===0
const ending=(p:StoredCommand)=>'operation' in p.body && p.body.operation==='END_UNCLAIMED'
const originalId=ref(''),pending=ref<StoredCommand[]>([]),busy=ref(false),notice=ref('')
const endable=ref('')
const stepNames:Record<string,string>={PREPARATION:'准备',VALIDATE:'校验',CREATE_ORDER:'创建采购单'}
const stepStates:Record<string,string>={NOT_SENT:'未发送',SENT:'已发送',UNKNOWN:'未明',SUCCEEDED:'已确认',REJECTED:'已拒绝'}
const reasons:Record<string,string>={...messages,
  OWNER_PARTICIPANT_UNPROVEN:'请采购订单负责人核实准备单解析、采购授权包和来源控制原件，并请供应商及财税负责人核实资格，补齐后继续原组。',
  CANCELLED_NO_EFFECT:'已确认本组未建单，原记录保留。需求仍有效时可重新选择份额并分组。',
  PO_REVOKE_UNPROVEN:'请采购订单负责人核实终止权限、创建键、全部份额和终止证明的有效期。',
  PO_NOT_FOUND:'请采购订单负责人核实原命令及当前读权。未查到不能证明没有建单。',
  GROUP_IDENTITY_CONFLICT:'组与采购单原件不一致，请采购订单负责人核对原创建键和完整行清单。',
  SOURCE_BUDGET_EXCEEDED:'份额已被占用，请查看本申请可见的转单组，按份额核对批次。若无对应组，请联系询价或采购申请负责人。',
  GROUP_EFFECT_NOT_EXCLUDED:'无法排除占用或建单，请按原组核对。已建单请联系采购订单负责人正式取消。',
  PO_SOURCE_AUTHORIZATION_REQUIRED:'请采购订单负责人确认是否签发授权。如决定放弃，可结束未占用组。',
  PO_COMMAND_FENCED:'采购命令已封闭，请按原组核实封闭结果。',
  TECHNICAL_RETRY:'本次操作中断，请核对原号后重试。仍无结果请联系采购负责人。',
  COMMERCIAL_BASIS_UNRESOLVED:'请采购员补齐有效商业依据后重新预览。',
  PO_AUTHORIZATION_NOT_CURRENT:'采购授权已到期，请采购订单负责人核对原授权。'}
const mismatch='回执与原命令或组不符，请保留编号并核对原件。'
const unknown='转单结果未明，请按原命令编号查回，不要重复提交。'
const storageIssue='本机存储不可用，请恢复浏览器存储后按原号核对。'
let generation=0,stamp=''
const root=()=>prefix+stamp+'/'+pr.value+'/'
const key=(p:StoredCommand)=>root()+(p.group??'start/'+p.body.commandId)
const grants=(v:ConversionPreview)=>v.groups.flatMap(g=>g.allocations.map(r=>uuid(r.grantRef.id)))
const related=computed(()=>{
  if(!props.preview || notice.value!==reasons.SOURCE_BUDGET_EXCEEDED) return []
  const selected=new Set(grants(props.preview))
  return visible.value.filter(b=>b.groups.some(g=>g.state!=='REJECTED_NO_EFFECT' && g.frozen.kind==='VALUE' &&
    g.frozen.value.allocations.some(r=>selected.has(uuid(r.grantRef.id))))).map(b=>b.batchId)
})
function overlaps(v:ConversionPreview,except?:string){
  const selected=new Set(grants(v))
  return pending.value.some(p=>!p.group && p.body.commandId!==except && p.grants.some(x=>selected.has(x)))
}
function invalidate(){generation++;busy.value=false;notice.value='';summary.value=undefined;endable.value=''}
function editOriginal(){invalidate();single.value=undefined;batch.value=undefined;visible.value=[]}
function load(){
  try{
    const records=Object.keys(localStorage).filter(k=>k.startsWith(root())).map(k=>{
      const p=JSON.parse(localStorage.getItem(k)!) as StoredCommand
      if(!p || p.stamp!==stamp || p.pr!==pr.value || p.sent!==true || (p.group!==null && !uuid(p.group))
        || !Array.isArray(p.grants) || (!p.group && !p.grants.length) || !p.grants.every(id=>uuid(id)===id)
        || key(p)!==k || !validCommand(p.body,p.group!==null)) throw new Error()
      return p
    })
    pending.value=records
    return true
  }catch{notice.value=storageIssue;return false}
}
function reset(){
  invalidate();batch.value=undefined;single.value=undefined;pending.value=[];originalId.value=''
  visible.value=[];listIssue.value=''
  if(!readable.value) return
  try{stamp=identityStamp()}catch{notice.value=storageIssue;return}
  if(load() && pending.value[0]) void recover(pending.value[0].body.commandId)
  void listVisible()
}
async function listVisible(){
  const id=pr.value,n=generation
  if(!readable.value || !id) return
  const live=()=>n===generation && id===pr.value && readable.value && stamp===identityStamp()
  try{
    const page=await api.batches(id)
    if(!live()) return
    if(!validVisible(page,id,props.site)){listIssue.value=mismatch;return}
    visible.value=page.batches
    listIssue.value=''
  }catch{
    if(live()){visible.value=[];listIssue.value='暂时无法读取转单组，请刷新或联系采购负责人核对申请和原件读权。'}
  }
}
function listAgain(){
  invalidate();batch.value=undefined;single.value=undefined;visible.value=[]
  void listVisible()
}
function updateGroup(g:ConversionGroup){
  visible.value=visible.value.map(b=>({...b,groups:b.groups.map(x=>uuid(x.groupId)===uuid(g.groupId)?g:x)}))
  if(batch.value) refresh()
  else if(single.value || !batchOf(g)) single.value=g
}
function changed(){try{if(stamp!==identityStamp()) reset()}catch{reset()}}
function storage(e:StorageEvent){if(!e.key || e.key.startsWith(root())) reset();else changed()}
type Live=()=>boolean
async function act(fn:(live:Live)=>Promise<void>){
  if(!readable.value || !pr.value) return
  invalidate();busy.value=true
  const n=generation,id=pr.value
  const live=()=>generation===n && readable.value && pr.value===id && stamp===identityStamp()
  try{await fn(live)}
  catch(e){
    if(!live()) return
    const err=e as {response?:{status?:number;data?:{code?:string}}}
    if(err.response?.status===403 || err.response?.status===404){
      batch.value=undefined;single.value=undefined;visible.value=[]
      notice.value='请采购负责人核实当前申请、采购单和原件读权，恢复后按原号查回。'
      await listVisible()
      return
    }
    if(err.response?.data?.code==='SOURCE_BUDGET_EXCEEDED'){
      batch.value=undefined;single.value=undefined
      await listVisible()
      if(!live()) return
    }
    notice.value=reasons[err.response?.data?.code??'']??(pending.value.length?unknown:'查询失败，请核对原编号和当前查看权限。')
  }finally{if(n===generation) busy.value=false}
}
async function locked(group:string|null,live:Live,fn:()=>Promise<void>){
  if(!navigator.locks?.request){notice.value='浏览器不支持页面锁，请换用支持页面锁的浏览器。';return}
  await navigator.locks.request(root()+(group??'start'),{ifAvailable:true},async lock=>{
    if(!live()) return
    if(!lock){notice.value='另一窗口尚在办理。可以查询原结果，稍后再核对存档。';return}
    if(load()) await fn()
  })
}
function clear(p:StoredCommand){
  if(!load() || !pending.value.some(x=>same(x,p))) return
  try{localStorage.removeItem(key(p));load()}catch{notice.value=storageIssue}
}
function show(b:ConversionBatch){batch.value=b;single.value=undefined}
async function mayEnd(p:StoredCommand){
  if(p.group && 'expectedGroupRowVersion' in p.body && validCommand(p.body,true)){
    // 组版本只前进。先读已提交的新版本，再核对原登记；只结束本机旧版本命令，不改变服务端份额。
    const current=await api.group(p.group)
    if(!validGroup(current,props.site) || uuid(current.groupId)!==p.group || current.rowVersion===p.body.expectedGroupRowVersion) return false
    const saved=await api.original(p.pr,p.body.commandId)
    return saved?.kind==='COMMAND' && saved.result?.outcome==='NOT_OBSERVED' &&
      uuid(saved.result.commandId)===p.body.commandId && saved.result.queryRef==='/api/pur/pr/v1/commands/'+p.body.commandId+'?prId='+p.pr
  }
  if(p.group!==null || !('previewToken' in p.body) || !validCommand(p.body,false)) return false
  const r=await api.checkStart(p.pr,p.body)
  return !!r && 'provesNoEffect' in r && r.provesNoEffect===true && r.outcome==='NOT_OBSERVED' &&
    r.eligibility==='REJECTED' && (r.errorCode==='PREVIEW_ALREADY_CONSUMED' || r.errorCode==='PREVIEW_EXPIRED') &&
    uuid(r.commandId)===uuid(p.body.commandId) && uuid(r.prId)===p.pr && same(r.request,p.body)
    && r.queryRef==='/api/pur/pr/v1/commands/'+uuid(p.body.commandId)+'?prId='+p.pr
}
function end(p:StoredCommand){
  if(endable.value!==p.body.commandId) return
  void act(async live=>locked(p.group,live,async()=>{
    if(!pending.value.some(x=>same(x,p))) return
    const ok=await mayEnd(p)
    if(!live()) return
    if(!ok){notice.value=unknown;return}
    clear(p)
    notice.value=p.group?'已结束本机旧版本记录，服务端组和占用不变。':'原预览已失效，已结束本机未登记记录。其他批次不变。'
  }))
}
async function recover(value:string){
  const id=uuid(value)
  if(!id) return
  await act(async live=>{
    const p=pending.value.find(x=>uuid(x.body.commandId)===id)
    const saved=await api.original(pr.value,id)
    if(!live()) return
    if(p && saved?.kind==='COMMAND' && saved.result?.outcome==='NOT_OBSERVED' && uuid(saved.result.commandId)===id){
      const closed=await mayEnd(p)
      if(!live()) return
      if(closed){endable.value=id;notice.value=p.group?'原组版本已变更，旧命令未登记。可再次核对后结束本机记录。':'原命令未登记，原预览已失效。可再次核对后结束本机记录。'}
      else notice.value=p.group?'尚未查到原命令，可核对原号并重试本组。仍无结果请联系采购订单负责人，不能换号重建。':'尚未查到原命令，不能据此断定未生效。请稍后核对原号。'
      return
    }
    if(!originalMatches(saved,id,pr.value,p)){notice.value=unknown;return}
    const resource=saved.result.resource!
    if(resource.kind==='CONVERSION_BATCH'){
      const result=await api.batch(uuid(resource.id))
      if(!live()) return
      if(!validBatch(result,pr.value,props.site) || uuid(result.batchId)!==uuid(resource.id)
        || result.businessRevision!==resource.businessRevision){notice.value=mismatch;return}
      show(result)
    }else{
      const result=await api.group(uuid(resource.id))
      if(!live()) return
      const previous=groups.value.find(g=>uuid(g.groupId)===uuid(resource.id))
      if(!validGroup(result,props.site,previous) || uuid(result.groupId)!==uuid(resource.id) ||
        (p && ending(p) && result.state!=='REJECTED_NO_EFFECT')){notice.value=mismatch;return}
      if(batchOf(result)) updateGroup(result)
      else {single.value=result;batch.value=undefined}
    }
    originalId.value=id
    if(p) await locked(p.group,live,async()=>clear(p))
  })
}
function refresh(){
  const b=batch.value
  if(!b) return
  void act(async live=>{
    const next=await api.batch(b.batchId)
    if(!live()) return
    if(!validBatch(next,pr.value,props.site) || !same(b.manifestDigest,next.manifestDigest) || uuid(b.batchId)!==uuid(next.batchId)
      || b.groups.length!==next.groups.length || !next.groups.every((g,i)=>validGroup(g,props.site,b.groups[i]))){notice.value=mismatch;return}
    show(next)
  })
}
function readGroup(g:ConversionGroup){
  void act(async live=>{
    const next=await api.group(g.groupId)
    if(!live()) return
    if(!validGroup(next,props.site,g)){notice.value=mismatch;return}
    updateGroup(next)
  })
}
function order(g:ConversionGroup){
  void act(async live=>{
    const result=await commercialOrders.order(uuid(g.poId))
    if(!live()) return
    if(!uuid(result?.id) || uuid(result.id)!==uuid(g.poId) || result.poNo!==g.poNo || !result.state ||
      g.frozen.kind!=='VALUE' || result.supplier!==g.frozen.value.supplierKey || !result.currency){notice.value=mismatch;return}
    summary.value=result
  })
}
function start(){
  const v=props.preview
  if(!v || !canExecute.value || !v.groups.every(g=>g.eligible)) return
  submit({stamp,pr:pr.value,group:null,sent:true,grants:grants(v),body:{schema:'pur.pr/1.0',commandId:crypto.randomUUID(),
    previewToken:uuid(v.previewToken),intentDigest:v.intentDigest,expectedRowVersion:props.rowVersion}},v)
}
function resume(g:ConversionGroup,stop=false){
  if(!canRecover.value || (stop && (!canEnd.value || !unclaimed(g)))) return
  submit({stamp,pr:pr.value,group:uuid(g.groupId),sent:true,grants:[],body:{schema:'pur.pr/1.0',commandId:crypto.randomUUID(),
    expectedGroupState:g.state,expectedGroupRowVersion:g.rowVersion,...(stop?
      {operation:'END_UNCLAIMED' as const,reason:'结束未占用组并封闭原命令'}:{reason:'核对原步骤并继续本组'})}},undefined,g)
}
function retryGroup(p:StoredCommand){
  if(!p.group || !canRecover.value || !validCommand(p.body,true)) return
  submit(p,undefined,groups.value.find(g=>uuid(g.groupId)===p.group),true)
}
function submit(p:StoredCommand,v?:ConversionPreview,g?:ConversionGroup,repeat=false){
  void act(async live=>locked(p.group,live,async()=>{
    if(!validCommand(p.body,!!p.group) || !canExecute.value || (p.group && !canRecover.value) || (ending(p) && !canEnd.value)) return
    if(p.group && 'expectedGroupRowVersion' in p.body){
      if(repeat && !pending.value.some(x=>same(x,p))) return
      const current=await api.group(p.group)
      if(!live()) return
      if(!validGroup(current,props.site,g) || uuid(current.groupId)!==p.group){notice.value=mismatch;return}
      if(repeat){
        const saved=await api.original(p.pr,p.body.commandId)
        if(!live()) return
        if(originalMatches(saved,p.body.commandId,p.pr,p)){
          const latest=await api.group(p.group)
          if(!live()) return
          if(!validGroup(latest,props.site,current)){notice.value=mismatch;return}
          clear(p);updateGroup(latest);return
        }
        if(saved?.kind!=='COMMAND' || saved.result?.outcome!=='NOT_OBSERVED' ||
          uuid(saved.result.commandId)!==p.body.commandId || saved.result.queryRef!=='/api/pur/pr/v1/commands/'+p.body.commandId+'?prId='+p.pr){
          notice.value=unknown;return
        }
      }
      if(current.state!==p.body.expectedGroupState || current.rowVersion!==p.body.expectedGroupRowVersion || (g && !same(current,g))){
        updateGroup(current);notice.value='组状态已变，请重新查询。';return
      }
      g=current
    }else{
      const current=await api.current(pr.value)
      if(!live()) return
      if(!v || props.preview!==v || uuid(current?.prId)!==pr.value || current.documentState!=='APPROVED'
        || current.approval!=='APPLIED' || current.rowVersion!==props.rowVersion || current.businessRevision!==v.businessRevision
        || Date.parse(v.expiresAt)<=Date.now()){notice.value='预览或申请已变更，请重新核对。';return}
    }
    if(!live() || !load() || !canExecute.value || (ending(p) && !canEnd.value) ||
      (g && (!canRecover.value || pending.value.some(x=>x.group===p.group && x.body.commandId!==p.body.commandId)))) return
    if(v && overlaps(v,p.body.commandId)) return
    const retry=repeat || p.rolledBack===true
    if(retry && !pending.value.some(x=>same(x,p))) return
    p={stamp:p.stamp,pr:p.pr,group:p.group,grants:p.grants,body:p.body,sent:true}
    try{localStorage.setItem(key(p),JSON.stringify(p))}catch{notice.value=storageIssue;return}
    if(!load() || !pending.value.some(x=>same(x,p))){notice.value=storageIssue;return}
    originalId.value=p.body.commandId
    try{
      if('previewToken' in p.body){
        const result=await api.start(pr.value,p.body)
        if(!live() || props.preview!==v) return
        if(!validBatch(result,pr.value,props.site,v)){notice.value=mismatch;return}
        show(result);emit('consumed')
      }else{
        const result=await api.resume(p.group!,p.body)
        if(!live() || !canRecover.value || (ending(p) && !canEnd.value)) return
        if(!validGroup(result,props.site,g) || uuid(result.groupId)!==p.group ||
          (ending(p) && result.state!=='REJECTED_NO_EFFECT')){notice.value=mismatch;return}
        clear(p);updateGroup(result);return
      }
      clear(p)
    }catch(e){
      if(!live()) return
      const response=(e as {response?:{status?:number;data?:{code?:string}}}).response
      const code=response?.data?.code??''
      if(response?.status===503 && code==='TECHNICAL_RETRY' && load() && pending.value.some(x=>same(x,p))){
        try{localStorage.setItem(key(p),JSON.stringify({...p,rolledBack:true}));load()}catch{notice.value=storageIssue;return}
      }else if(!retry && response?.status && ([400,412,422].includes(response.status) ||
          response.status===409 && code==='GROUP_EFFECT_NOT_EXCLUDED' ||
        response.status===409 && ['PREVIEW_ALREADY_CONSUMED','PREVIEW_MISMATCH','SOURCE_BUDGET_EXCEEDED','PR_APPROVAL_REQUIRED',
          'SOURCE_VERSION_CONFLICT','SOURCE_VERSION_CHANGED'].includes(code))) clear(p)
      throw e
    }
  }))
}
watch([pr,()=>props.rowVersion,()=>props.revision,()=>props.site,readable],reset,{immediate:true})
onMounted(()=>{window.addEventListener(AUTH_EVENT,changed);window.addEventListener('storage',storage)})
onBeforeUnmount(()=>{invalidate();window.removeEventListener(AUTH_EVENT,changed);window.removeEventListener('storage',storage)})
</script>
<style scoped>
.batch {border-top:1px solid var(--el-border-color);padding:12px 0;overflow-wrap:anywhere}
.batch h4,.batch h5,.batch p {margin:6px 0}
.batch input,.batch button {min-height:32px;max-width:100%;margin:4px;padding:4px 8px;border:1px solid var(--el-border-color);border-radius:4px;background:var(--el-bg-color);color:inherit}
.batch input {width:320px}
.batch button:enabled {cursor:pointer}
.group {border-left:3px solid var(--el-color-primary);padding:8px 12px;margin:10px 0;background:var(--el-fill-color-light)}
</style>
