<template>
  <section v-if="allowed && (approved || pending)" class="conversion" :aria-label="t('转单预览')">
    <h4>{{ t('转单预览') }}</h4>
    <p>{{ t('每次最多选择 200 份空闲份额。预览不占用份额，也不创建采购单。') }}</p>
    <template v-if="pending">
      <p>{{ t('待核对的预览编号') }} · {{ pending.body.commandDraftId }}</p>
      <div class="actions">
        <button data-test="conversion-check" :disabled="busy" @click="recover">{{ t('查回原预览') }}</button>
        <button v-if="retry" data-test="conversion-retry" :disabled="busy" @click="send(true)">{{ t('按原编号重试') }}</button>
        <button v-if="canEnd" data-test="conversion-end" :disabled="busy" @click="end">{{ t('核对后结束旧稿') }}</button>
      </div>
    </template>
    <template v-else-if="options.length">
      <div class="actions">
        <label>{{ t('申请行和空闲份额') }}
          <select v-model="selected" data-test="commercial-line" @change="switchLine">
            <option v-for="o in options" :key="o.grantRef.id" :value="o.grantRef.id">{{ o.label }}</option>
          </select>
        </label>
        <label>{{ t('整份数量') }} <input data-test="commercial-quantity" v-model="amount" @input="editAmount"></label>
        <label>{{ t('供应商或依据编号') }} <input data-test="commercial-keyword" v-model="keyword" maxlength="128" @input="clearSearch"></label>
        <button data-test="commercial-search" :disabled="busy || !whole" @click="search(false)">{{ t('搜索商业依据') }}</button>
      </div>
      <p v-if="!whole">{{ t('请按整份数量查询。只采购一部分时，请先拆分份额并重新送审。') }}</p>
      <p v-else-if="inexact">{{ t('数量超过采购单可精确表示的六位小数，请联系计量负责人核对换算。') }}</p>
      <ul v-if="page">
        <li v-for="item in page.items" :key="item.commercialResolutionId">
          {{ item.supplierKey }} · {{ t(kindName[item.kind]) }} · {{ item.basisRef.id }} · {{ t('版本') }} {{ item.basisRef.version }}
          <template v-if="item.displayTerms.kind==='VALUE'"> · {{ item.displayTerms.value.currencyCode }} /
            {{ item.displayTerms.value.priceUom }} · {{ item.displayTerms.value.deliverySummary }}</template>
          <button data-test="commercial-detail" :disabled="busy" @click="openDetail(item)">{{ t('核对详情') }}</button>
          <span v-if="item.unavailableReason">{{ explain(item.unavailableReason) }}</span>
        </li>
      </ul>
      <button v-if="page?.nextCursor" data-test="commercial-next" :disabled="busy" @click="search(true)">{{ t('下一页') }}</button>
      <div v-if="detail" class="detail">
        <strong>{{ detail.supplierKey }} · {{ detail.siteKey }} · {{ t(kindName[detail.kind]) }}</strong>
        <p>{{ t('商业依据') }} {{ detail.basisRef.id }} · {{ t('版本') }} {{ detail.basisRef.version }}
          · {{ t('选择授权版本') }} {{ detail.authorizationRevision }}
          <template v-if="detail.validUntil"> · {{ t('有效至') }} {{ instant(detail.validUntil) }}</template></p>
        <p v-for="issue in detail.issues" :key="issue.field">{{ explain(issue.code) }}</p>
        <button v-if="detail.availability==='AVAILABLE'" data-test="commercial-add" :disabled="busy || inexact || chosen.length>=200"
          @click="add">{{ t('选用此依据') }}</button>
      </div>
      <ol v-if="chosen.length">
        <li v-for="entry in chosen" :key="entry.grant.grantRef.id">
          {{ label(entry.grant) }} · {{ entry.detail.supplierKey }} · {{ entry.detail.basisRef.id }}
          <button data-test="commercial-remove" :disabled="busy" @click="remove(entry.grant.grantRef.id)">{{ t('移除') }}</button>
        </li>
      </ol>
      <button v-if="chosen.length" data-test="conversion-preview" :disabled="busy" @click="send(false)">{{ t('预览分组') }}</button>
    </template>
    <p v-else>{{ t('没有可转单的空闲份额，请查看来源账。') }}</p>
    <p v-if="notice" role="status">{{ t(notice) }}</p>
    <article v-if="shown" data-test="conversion-result">
      <h5>{{ t('分组结果') }} · {{ t('仅供核对，有效至') }} {{ instant(shown.expiresAt) }}</h5>
      <p v-if="expired" role="status">{{ explain('PREVIEW_EXPIRED') }}</p>
      <p v-if="splitReasons.length">{{ t('分开采购的原因') }} · {{ splitReasons.map(x=>t(x)).join('、') }}</p>
      <div v-for="(g,i) in shown.groups" :key="g.previewGroupKey" class="group">
        <strong>{{ t('组') }} {{ i+1 }} · {{ g.supplierKey }} · {{ g.siteKey }}
          · {{ t(g.orderKind==='STANDARD'?'标准采购':'委外采购') }} · {{ t(g.eligible?'依据齐全':'待补依据') }}</strong>
        <p v-for="row in g.allocations" :key="row.grantRef.id">{{ label(row) }} · {{ t(kindName[row.commercialBasis.kind]) }}
          · {{ row.commercialBasis.basisRef.id }} · {{ t('版本') }} {{ row.commercialBasis.basisRef.version }}
          {{ termsFor(row) }}</p>
        <p v-for="issue in g.issues" :key="issue.field">{{ explain(issue.code) }}</p>
      </div>
    </article>
  </section>
  <PrConversionBatch :pr-id="prId" :revision="revision" :row-version="rowVersion" :site="site"
    :preview="allowed && approved && !expired ? shown : undefined" @consumed="shown=undefined;chosen=[]" />
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp, PR_CONVERSION_RECOVERY_PREFIX as prefix } from '@/auth/identity'
import { messages as movementReasons } from './prMovementReasons'
import PrConversionBatch from './PrConversionBatch.vue'
import { prConversion as api, type Candidate, type CandidatePage, type CommercialDetail, type GrantInput,
  type ConversionPreview, type PreviewInput, type Check } from '@/api/pur/prConversion'
import { same, uuid } from './prRevision'
import { matchesPreview, validPage, validDetail, validGrant, validInput, type Chosen, type Pending } from './prConversion'

type Line={prLineId:string;lineNo:number;itemKey:string;uomCode:string;sources:{grantId:string;state:string;quantity:string}[]}
const props=defineProps<{prId:string;revision:string;rowVersion:string;site:string;approved:boolean;lines:Line[]}>()
const { t }=useI18n()
const perm=usePermissionStore()
const allowed=computed(()=>perm.loaded && ['pur-pr:query','pur-pr:approval.read','pur-pr:source.read','pur-pr:history.read',
  'pur-pr:commercial.read','pur-pr:convert.prepare','pur-po:query','pur-po:source.read','pur-po:commercial.read'].every(x=>perm.has(x)))
const options=computed(()=>props.lines.flatMap(l=>l.sources.filter(s=>s.state==='FREE').map((s,i)=>({
  prLineId:uuid(l.prLineId),grantRef:{owner:'Main Procurement',id:uuid(s.grantId),version:'1'},quantity:s.quantity,uomCode:l.uomCode,
  label:l.lineNo+' · '+l.itemKey+' · '+t('份额')+' '+(i+1)+' · '+s.quantity+' '+l.uomCode
}))).filter(validGrant))
const selected=ref(''),amount=ref(''),keyword=ref(''),notice=ref('')
const current=computed(()=>options.value.find(x=>x.grantRef.id===selected.value))
const whole=computed(()=>!!current.value && current.value.quantity===amount.value)
const inexact=computed(()=>whole.value && !amount.value.endsWith('00'))
const busy=ref(false),retry=ref(false),canEnd=ref(false)
const page=ref<CandidatePage>(),detail=ref<CommercialDetail>(),chosen=ref<Chosen[]>([])
const pending=ref<Pending>(),shown=ref<ConversionPreview>()
const expired=ref(false)
const instant=(value:string)=>new Date(value).toLocaleString('zh-CN',{hour12:false})
const splitReasons=computed(()=>{
  const groups=shown.value?.groups.filter(x=>x.eligible)??[]
  if(groups.length<2) return []
  const terms=groups.flatMap(g=>g.allocations).flatMap(row=>{
    const display=chosen.value.find(x=>x.grant.grantRef.id===uuid(row.grantRef.id))?.detail.displayTerms
    return display?.kind==='VALUE'?[display.value]:[]
  })
  const reasons:string[]=[]
  const compare=(values:string[],reason:string)=>{if(new Set(values).size>1) reasons.push(reason)}
  compare(groups.map(x=>x.supplierKey),'供应商不同')
  compare(groups.map(x=>x.siteKey),'站点不同')
  compare(groups.map(x=>uuid(x.buyerKey)),'买方不同')
  compare(groups.map(x=>x.orderKind),'订单类别不同')
  compare(terms.map(x=>x.currencyCode),'币种不同')
  compare(terms.map(x=>x.deliverySummary.replace(/^\d{4}-\d{2}-\d{2} · /,'')),'付款或交付条件不同')
  return reasons.length?reasons:['各组的定价、税、交付或技术条件不兼容，请核对各行商业依据。']
})
watch(shown,(preview,_,cleanup)=>{
  expired.value=false
  if(!preview) return
  const remaining=Date.parse(preview.expiresAt)-Date.now()
  if(remaining<=0){expired.value=true;return}
  const timer=window.setTimeout(()=>{expired.value=true},remaining)
  cleanup(()=>window.clearTimeout(timer))
},{flush:'sync'})
const kindName={PRICE_VERSION:'正式价格',RFQ_QUOTE:'询价报价',AUTHORIZED_EXCEPTION:'授权例外'}
const messages:Record<string,string>={
  ...movementReasons,
  SOURCE_UNREGISTERED:'来源未登记或登记已失效，请联系来源负责人核实。',
  SOURCE_VERSION_CHANGED:'来源版本已变更，请联系计划负责人核对原始分配。',
  COMMERCIAL_ORIGINAL_UNAVAILABLE:'商业原件缺失或格式异常，请联系商业依据负责人补齐原件。',
  COMMERCIAL_BASIS_UNRESOLVED:'请采购员补齐有效报价或价格版本，并请财务核对币种、税和舍入政策后重新选用。',
  DELIVERY_UNPROVEN:'请采购员核对交付日期和硬交期要求。',TECHNICAL_BASIS_UNRESOLVED:'请技术负责人补齐当前用途和版本依据。',
  QUANTITY_NOT_EXACT:'数量不能精确换算，请联系计量负责人。',CURSOR_EXPIRED:'候选已变化，请从第一页重新搜索。',
  PR_APPROVAL_REQUIRED:'批准已失效或正在撤销，请刷新申请并核对审批进度。',WHOLE_GRANT_REQUIRED:'请先拆分份额并重新批准，再按整份选择。',
  SOURCE_VERSION_CONFLICT:'份额已变化或被占用，请刷新申请并查看来源账。',VERSION_CHANGED:'申请已换版，请刷新后重新选择。',
  COMMERCIAL_SELECTION_MISMATCH:'选择与当前份额不一致，请重新搜索。',PREVIEW_EXPIRED:'预览已过期，请重新核对商业依据。',
  PREVIEW_MISMATCH:'依据或授权已经变化，请重新核对申请和商业依据。',PREVIEW_ALREADY_CONSUMED:'原预览已被使用，请查看原转单进度。',
  INTENT_PAYLOAD_CONFLICT:'预览编号已登记其他内容，请先核对原稿。',NOT_FOUND:'当前范围内未找到申请或商业依据，请核实权限后重查。',
  COMMERCIAL_SEARCH_TOO_BROAD:'候选超过 1000 项，请填写供应商或依据编号缩小搜索范围。',TECHNICAL_RETRY:'本次已回滚，请按原编号重试。',
}
const mismatch='返回内容与当前选择不符，请重新核对。'
const unavailable='浏览器存储不可用，请恢复存储后再核对原预览。'
const locked='另一窗口正在办理，请稍后核对原预览。'
const unknown='预览结果未明，请恢复连接后查回原预览。'
const explain=(code:string)=>t(messages[code]??'请核实当前依据和申请状态。')
const label=(row:GrantInput)=>options.value.find(x=>x.grantRef.id===uuid(row.grantRef.id))?.label??(row.quantity+' '+row.uomCode)
function termsFor(row:GrantInput){
  const terms=chosen.value.find(x=>x.grant.grantRef.id===uuid(row.grantRef.id))?.detail.displayTerms
  return terms?.kind==='VALUE'?' · '+terms.value.currencyCode+' · '+terms.value.deliverySummary:''
}
function grant():GrantInput{
  const {prLineId,grantRef,quantity,uomCode}=current.value!
  return {prLineId,grantRef,quantity,uomCode}
}
let generation=0
let activeStamp=''
const unreadable=ref(false)
const key=(stamp:string)=>prefix+stamp+'/'+uuid(props.prId)
function read(stamp:string){
  try{
    const data=localStorage.getItem(key(stamp))
    if(data===null) return
    const p=JSON.parse(data) as Pending
    if(!p || !p.sent || p.stamp!==stamp || uuid(p.prId)!==uuid(props.prId) || !validInput(p.body)) throw new Error()
    return p
  }catch{throw new Error('STORAGE')}
}
function clearSearch(){
  generation++;busy.value=false;page.value=undefined;detail.value=undefined;notice.value='';shown.value=undefined
}
function switchLine(){clearSearch();amount.value=current.value?.quantity??'';keyword.value=''}
function remove(id:string){chosen.value=chosen.value.filter(x=>uuid(x.grant.grantRef.id)!==uuid(id));shown.value=undefined}
function editAmount(){clearSearch();remove(selected.value)}
function reset(){
  const hadSelection=chosen.value.length>0 || !!shown.value
  chosen.value=[];selected.value=options.value[0]?.grantRef.id??'';switchLine()
  retry.value=false;canEnd.value=false;pending.value=undefined;unreadable.value=false
  if(hadSelection) notice.value='身份、权限或申请已变化，已清除原选择，请重新核对。'
  if(!allowed.value) return
  try {activeStamp=identityStamp();pending.value=read(activeStamp)} catch {notice.value=unavailable;return}
  if(pending.value) void recover()
}
type Live=()=>boolean
async function run(work:(live:Live,stamp:string,pr:string)=>Promise<void>){
  if(!allowed.value || busy.value) return
  const n=++generation,pr=uuid(props.prId)
  let stamp:string
  try {stamp=identityStamp()} catch {notice.value=unavailable;return}
  const live=()=>n===generation && allowed.value && stamp===identityStamp() && pr===uuid(props.prId)
  busy.value=true;notice.value=''
  try {await work(live,stamp,pr)}
  catch(e){
    if(!live()) return
    const err=e as {message?:string;response?:{status?:number;data?:{code?:string}}}
    const status=err.response?.status
    if(status===403 || status===404){chosen.value=[];page.value=undefined;detail.value=undefined;shown.value=undefined}
    notice.value=err.message==='STORAGE'?unavailable:messages[err.response?.data?.code??'']??
      (pending.value?unknown:status?'无法核实申请或商业依据，请联系采购负责人核对。':'查询中断，请检查网络后重试。')
  }finally{if(n===generation) busy.value=false}
}
function search(next:boolean){
  if(!whole.value || pending.value) return
  const cursor=next?page.value?.nextCursor:null,snapshot=next?page.value?.snapshotId:undefined
  const original=grant()
  clearSearch()
  void run(async(live,_,pr)=>{
    const result=await api.search(pr,{...original,search:keyword.value.trim()||null,cursor:cursor??null,pageSize:20})
    if(!live()) return
    if(!validPage(result,props.site,snapshot)){notice.value=mismatch;return}
    page.value=result
    if(!result.items.length) notice.value=messages.COMMERCIAL_BASIS_UNRESOLVED!
  })
}
function openDetail(item:Candidate){
  detail.value=undefined;shown.value=undefined
  void run(async(live,_,pr)=>{
    const result=await api.detail(pr,uuid(item.commercialResolutionId))
    if(!live()) return
    if(!validDetail(result,item,props.site)){notice.value=mismatch;return}
    detail.value=result
  })
}
function add(){
  const d=detail.value
  if(!whole.value || !d || d.availability!=='AVAILABLE' || chosen.value.length>=200) return
  if(d.validUntil && Date.parse(d.validUntil)<=Date.now()){clearSearch();notice.value=messages.PREVIEW_EXPIRED!;return}
  remove(selected.value)
  chosen.value.push({grant:grant(),detail:d})
  clearSearch()
}
async function lock(stamp:string,live:Live,work:()=>Promise<void>){
  if(!navigator.locks?.request){notice.value='浏览器不支持页面锁，请换用支持页面锁的浏览器办理。';return}
  await navigator.locks.request(key(stamp),{ifAvailable:true},async granted=>{
    if(!live()) return
    if(!granted){notice.value=locked;return}
    await work()
  })
}
function clearSaved(p:Pending){
  if(!same(read(p.stamp),p)) {reset();return}
  try{localStorage.removeItem(key(p.stamp))}catch{throw new Error('STORAGE')}
  pending.value=undefined;canEnd.value=false;retry.value=false
}
async function apply(v:ConversionPreview,p:Pending,live:Live){
  if(!await matchesPreview(v,p.prId,p.body,props.site,chosen.value)){
    if(live()) notice.value=mismatch
    return false
  }
  if(!live()) return false
  if(p.body.expectedBusinessRevision!==props.revision || p.body.expectedRowVersion!==props.rowVersion || !props.approved){
    notice.value=messages.VERSION_CHANGED!;return false
  }
  shown.value=v
  return true
}
function input():PreviewInput{
  return {commandDraftId:crypto.randomUUID(),expectedBusinessRevision:props.revision,expectedRowVersion:props.rowVersion,
    allocations:chosen.value.map(({grant,detail})=>({...grant,commercialSelection:{
      commercialResolutionId:uuid(detail.commercialResolutionId),selectionRef:{...detail.selectionRef,id:uuid(detail.selectionRef.id)}
    }}))}
}
function send(again:boolean){
  if(!props.approved || (again ? !retry.value || !pending.value : !!pending.value || !chosen.value.length)) return
  void run(async(live,stamp,pr)=>lock(stamp,live,async()=>{
    const p=again?pending.value!:{stamp,prId:pr,body:input(),sent:true as const}
    const current=await api.current(pr)
    if(!live()) return
    const old=read(stamp)
    if(again?!same(old,p):old!==undefined){reset();return}
    if(!validInput(p.body) || uuid(current?.prId)!==pr || current.businessRevision!==p.body.expectedBusinessRevision
      || current.rowVersion!==p.body.expectedRowVersion || current.approval!=='APPLIED' || current.documentState!=='APPROVED'){
      chosen.value=[];detail.value=undefined;page.value=undefined;notice.value=messages.VERSION_CHANGED!;return
    }
    if(!again){
      try{localStorage.setItem(key(stamp),JSON.stringify(p))}catch{throw new Error('STORAGE')}
      if(!same(read(stamp),p)) throw new Error('STORAGE')
      pending.value=p
    }
    shown.value=undefined;retry.value=false;canEnd.value=false
    try{
      const result=await api.preview(pr,p.body)
      if(live() && await apply(result,p,live) && live()) clearSaved(p)
    }catch(e){
      if(!live()) return
      const err=e as {response?:{status?:number;data?:{code?:string}}}
      const status=err.response?.status
      if(!again && (status===400 || status===404 || status===412 || status===422)) clearSaved(p)
      if(err.response?.data?.code==='TECHNICAL_RETRY') retry.value=true
      throw e
    }
  }))
}
function outcome(answer:Check){
  if(!answer || !Object.hasOwn(answer,'state') || !Object.hasOwn(answer,'preview') || !Object.hasOwn(answer,'code')) return ''
  if(answer.state==='RECORDED' && answer.preview && answer.code===null) return 'FOUND'
  if(answer.preview!==null) return ''
  if(answer.state==='NOT_RECORDED' && answer.code===null) return 'MISSING'
  if(typeof answer.code!=='string' || !answer.code.trim()) return ''
  if(answer.state==='REJECTED') return 'REJECTED'
  if(answer.state==='RECORDED' && ['PREVIEW_EXPIRED','PREVIEW_ALREADY_CONSUMED','PREVIEW_MISMATCH','VERSION_CHANGED',
    'PR_APPROVAL_REQUIRED','WHOLE_GRANT_REQUIRED','SOURCE_VERSION_CONFLICT','INTENT_PAYLOAD_CONFLICT',
    'COMMERCIAL_SELECTION_MISMATCH','SOURCE_POLICY_MISMATCH','SOURCE_UNREGISTERED','SOURCE_VERSION_CHANGED',
    'SOURCE_VERIFICATION_RESTRICTED','FIELD_INVALID','COMMERCIAL_BASIS_UNRESOLVED'].includes(answer.code)) return 'STALE'
  return ''
}
function denied(e:unknown){
  const status=(e as {response?:{status?:number}})?.response?.status
  return status===403 || status===404
}
function recover(){
  const p=pending.value
  if(!p) return
  retry.value=false;canEnd.value=false;unreadable.value=false
  void run(async(live,stamp,pr)=>{
    if(p.stamp!==stamp || !same(read(stamp),p)){reset();return}
    let answer:Check
    try {answer=await api.check(pr,p.body)}
    catch(e){
      if(!live() || !denied(e)) throw e
      chosen.value=[];detail.value=undefined;page.value=undefined;shown.value=undefined
      unreadable.value=true;canEnd.value=true
      notice.value='原预览不可读，无法判断是否登记。预览不会占用或建单，可再次核对后结束本机旧稿。'
      return
    }
    if(!live()) return
    const state=outcome(answer)
    if(state==='FOUND'){
      if(await apply(answer.preview!,p,live)) await lock(stamp,live,async()=>clearSaved(p))
      return
    }
    if(!state){notice.value=mismatch;return}
    canEnd.value=true
    retry.value=state==='MISSING' && props.approved && p.body.expectedRowVersion===props.rowVersion
    notice.value=state==='MISSING'?'尚未登记，可按原编号重试或再次核对后结束旧稿。':
      messages[answer.code!]??'该稿无法继续，请核对后结束旧稿并重新选择。'
  })
}
function end(){
  const p=pending.value
  if(!p || !canEnd.value) return
  void run(async(live,stamp,pr)=>lock(stamp,live,async()=>{
    if(!same(read(stamp),p)){reset();return}
    let answer:Check
    try {answer=await api.check(pr,p.body)}
    catch(e){
      if(!live() || !unreadable.value || !denied(e)) throw e
      clearSaved(p);clearSearch();notice.value='仅结束本机预览，未变更服务端原件。'
      return
    }
    if(!live()) return
    const state=outcome(answer)
    if(state==='FOUND'){
      if(await apply(answer.preview!,p,live)) clearSaved(p)
    }else if(state==='MISSING' || state==='REJECTED' || state==='STALE'){
      clearSaved(p);chosen.value=[];clearSearch();notice.value='旧稿已结束，请重新选择商业依据。'
    }else notice.value=mismatch
  }))
}
function loginChanged(){
  try {if(activeStamp!==identityStamp() || !allowed.value) reset()} catch {reset()}
}
function storage(e:StorageEvent){if(!e.key || e.key===key(activeStamp)) reset();else loginChanged()}
watch([()=>uuid(props.prId),()=>props.revision,()=>props.rowVersion,()=>props.site,()=>props.approved,
  ()=>JSON.stringify(options.value),allowed],reset,{immediate:true})
onMounted(()=>{window.addEventListener(AUTH_EVENT,loginChanged);window.addEventListener('storage',storage)})
onBeforeUnmount(()=>{generation++;window.removeEventListener(AUTH_EVENT,loginChanged);window.removeEventListener('storage',storage)})
</script>

<style scoped>
.conversion { border-top:1px solid var(--el-border-color); padding:12px 0; }
.conversion h4,.conversion h5,.conversion p { margin:6px 0; }
.actions { display:flex; gap:10px; flex-wrap:wrap; align-items:end; }
.actions label { display:grid; gap:4px; max-width:100%; }
.actions select,.actions input,.conversion button { min-height:32px; max-width:100%; border-radius:4px;
  border:1px solid var(--el-border-color); background:var(--el-bg-color); color:inherit; padding:4px 8px; }
.conversion button:enabled { cursor:pointer; color:var(--el-color-primary); }
.conversion button:disabled { opacity:.6; }
.conversion li { margin:6px 0; overflow-wrap:anywhere; }
.group,.detail { padding:8px 12px; margin:8px 0; border-left:3px solid var(--el-color-primary); background:var(--el-fill-color-light); overflow-wrap:anywhere; }
</style>
