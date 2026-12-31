<template>
  <section v-if="allowed" class="movement" :aria-label="t('拆合与取消')">
    <div class="tools">
      <button data-test="ledger" :disabled="busy" @click="readLedger">{{ t('查看来源账') }}</button>
      <template v-if="!pending && !closed">
        <button v-if="canMove" data-test="split" :disabled="busy" @click="open('split')">{{ t('拆分申请') }}</button>
        <button v-if="canMove" data-test="merge" :disabled="busy" @click="open('merge')">{{ t('合并申请') }}</button>
        <button v-if="canCancel" data-test="cancel-pr" :disabled="busy" @click="open('cancel')">{{ t('取消整单') }}</button>
      </template>
    </div>
    <div v-if="work && canCancel" class="work">
      <strong>{{ t('取消待办') }} · {{ work.commandId }}</strong>
      <p>{{ t('登记人') }} {{ work.registeredByName ?? t('姓名未登记，请联系采购负责人') }} · {{ work.registeredAt }}</p>
      <p>{{ t('等待采购订单执行方、后台处理方和来源占用方共同确认。未释放或返还前可撤回。') }}</p>
      <div class="tools">
        <button data-test="resume-cancel" :disabled="busy" @click="submit('RESUME')">{{ t('继续核对证明') }}</button>
        <button data-test="withdraw-cancel" :disabled="busy" @click="submit('WITHDRAW')">{{ t('撤回取消待办') }}</button>
      </div>
    </div>
    <div v-if="pending">
      <p>{{ t('原命令编号') }} · {{ pending.body.commandId }}</p>
      <button :disabled="busy" data-test="move-query" @click="recover">{{ t('核对原编号') }}</button>
      <button v-if="canEnd" :disabled="busy" data-test="move-end" @click="endUnobserved">{{ t('重新核对并结束旧稿') }}</button>
      <button v-if="retry && !work" :disabled="busy" data-test="move-retry" @click="submit()">{{ t('按原编号继续办理') }}</button>
    </div>
    <div v-else-if="mode" class="form">
      <p v-if="mode!=='cancel'">{{ t('每次最多处理 500 行。单张目标申请的审批快照上限为 256 KiB，预览时核对。') }}</p>
      <p v-if="mode==='cancel'">{{ t('确认取消整张申请。已转单的份额须由采购订单负责人处置。') }}</p>
      <label v-if="mode==='merge'">{{ t('其他申请单号或标识，多个用逗号分隔，合计最多 500 张') }}
        <input v-model="others" :disabled="busy" data-test="merge-ids" @input="invalidate">
      </label>
      <template v-if="mode==='split' && original">
        <p>{{ t('请逐份填写保留和转出的数量，整份移走时保留栏留空。') }}</p>
        <div v-for="l in original.lines" :key="l.prLineId" class="lines">
          <div v-for="s in l.sourceShares" :key="s.grantRef.id" class="allocation">
            <span><strong>{{ l.itemKey }} · {{ s.canonicalQuantity }} {{ l.uomCode }}</strong>
              <small>{{ t('来源根') }} · {{ s.rootKey }}</small></span>
            <label>{{ t('原单保留') }} <input v-model="amounts[uuid(s.grantRef.id)+'/retained']" :disabled="busy" data-test="retained" @input="invalidate"></label>
            <label>{{ t('转入新单') }} <input v-model="amounts[uuid(s.grantRef.id)+'/new']" :disabled="busy" data-test="new" @input="invalidate"></label>
          </div>
        </div>
      </template>
      <label>{{ t('办理原因') }} <input v-model="reason" data-test="move-reason" maxlength="500" :disabled="busy" @input="invalidate"></label>
      <div class="tools">
      <button v-if="mode!=='cancel'" :disabled="busy || !reason.trim()" data-test="move-preview" @click="preview">{{ t('预览拆合') }}</button>
      <button :disabled="busy" @click="reset">{{ t('放弃本次编辑') }}</button>
      </div>
      <div v-if="shown">
        <p>{{ t('预览有效至') }} {{ shown.expiresAt }} · {{ t('确认后需重新送审') }}</p>
        <p v-if="draft?.lines.some(l=>l.targets.some(t=>t.allocations.some(a=>!a.quantity.endsWith('00'))))" role="status">
          {{ t('拆合后有份额超过采购单的六位小数精度，不能直接转单。请调整数量或联系计量负责人。') }}
        </p>
        <div v-for="h in shown.headProjections" :key="h.targetHeadKey">
          <strong>{{ h.resultPrNo ?? t('新申请，确认时分配编号') }}</strong>
          <p v-for="l in h.projectedLines" :key="l.lineNo">{{ l.lineNo }} · {{ l.itemKey }} · {{ l.quantity }} {{ l.uomCode }} · {{ l.requiredDate }}</p>
        </div>
        <ol v-if="mapping.length">
          <li v-for="(row,index) in mapping" :key="index">
            {{ row.prNo }} · {{ row.lineNo }} · {{ row.item }} → {{ t('目标行') }} {{ row.target }}
            <span v-for="why in row.reasons" :key="why"> · {{ t(why) }}</span>
          </li>
        </ol>
        <p v-for="(r,i) in shown.conservation" :key="i">{{ r.rootKey }} · {{ t('授权量') }} {{ r.authorized }} · {{ t('拆合前后总量一致') }}</p>
      </div>
      <button v-if="mode==='cancel' || shown" :disabled="busy || !reason.trim()" data-test="move-confirm" @click="submit()">
        {{ t(mode==='cancel'?'确认取消':'确认拆合') }}
      </button>
    </div>
    <p v-if="notice" role="status">{{ t(notice) }}</p>
    <ul v-if="conflicts.length"><li v-for="(field,i) in conflicts" :key="i">{{ field }}</li></ul>
    <ul v-if="heads.length"><li v-for="h in heads" :key="h.targetHeadKey">
      <a :href="'?sourcePrId='+h.prId">{{ h.prNo }}</a> · {{ t('第') }} {{ h.businessRevision }} {{ t('版，待重新送审') }}
    </li></ul>
    <div v-if="ledger?.coverage==='COMPLETE'">
      <h4>{{ t('来源账') }} · {{ ledger.asOf }}</h4>
      <ul v-if="ledger.links?.length">
        <li v-for="(link,i) in ledger.links" :key="i">
          <a :href="'?sourcePrId='+uuid(link.source.prId)">{{ link.source.prNo }}</a> · {{ t('第') }} {{ link.source.businessRevision }} {{ t('版') }}
          {{ t(link.kind==='MERGE'?'合并至':'拆分至') }}
          <a :href="'?sourcePrId='+uuid(link.target.prId)">{{ link.target.prNo }}</a> · {{ t('第') }} {{ link.target.businessRevision }} {{ t('版') }}
        </li>
      </ul>
      <details v-for="(r,i) in ledger.roots" :key="i" open>
        <summary>{{ r.rootOwner }} · {{ r.rootKey }} · {{ t('代次') }} {{ r.generation }} · {{ r.authorized }} {{ r.canonicalUom }}</summary>
        <p>{{ t('空闲') }} {{ r.free }} · {{ t('占用') }} {{ r.protected }} · {{ t('执行') }} {{ r.executed }}
          · {{ t('未明') }} {{ r.unknown }} · {{ t('返还') }} {{ r.returned }} · {{ t('阻断') }} {{ r.blocked }}</p>
        <ul><li v-for="s in r.shares" :key="s.grantRef.id">
          <a :href="'?sourcePrId='+uuid(s.prId)">{{ s.prNo }}</a> · {{ t('第') }} {{ s.businessRevision }} {{ t('版') }}
          · {{ s.grantRef.id }} · {{ s.canonicalQuantity }} {{ s.canonicalUom }} · {{ t(states[s.state] ?? '未知') }}
          <span v-if="s.parentGrantRef"> · {{ t('父份额') }} {{ s.parentGrantRef.id }}</span>
          <span v-if="s.claimRef"> · {{ t('占用编号') }} {{ s.claimRef.id }}</span>
          <span v-if="s.executionRef"> · {{ t('执行编号') }} {{ s.executionRef.id }}</span>
        </li></ul>
      </details>
      <p v-for="r in ledger.claimRefs" :key="'claim-'+r.id">{{ t('占用记录') }} · {{ r.id }}</p>
      <p v-for="r in ledger.lineageRefs" :key="r.id">{{ t('拆合编号') }} · {{ r.id }}</p>
      <p v-for="r in ledger.dispositionRefs" :key="r.id">{{ t('处置编号') }} · {{ r.id }}</p>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp, PR_MOVEMENT_RECOVERY_PREFIX } from '@/auth/identity'
import http from '@/api/http'
import { cache, root } from './prDecision'
import { uuid, same, validRevision, validValidation, type Validation, type Revision } from './prRevision'
import { changed, details, messages, type Problem } from './prMovementReasons'
import { intent, mergePlan, validLedger, validPending, validPreview, validWork, query, matchMovement, type Handling, type CancelWork,
  type Pending, type Head, type Ledger, type Preview, type Result, type Intent } from './prMovement'

const props=defineProps<{prId:string;revision:string;rowVersion:string;state:string;cancelWork?:CancelWork|null;linked?:boolean}>()
const perm=usePermissionStore()
const {t}=useI18n()
const allowed=computed(()=>perm.loaded && ['query','source.read','history.read'].every(x=>perm.has('pur-pr:'+x)))
const canMove=computed(()=>perm.has('pur-pr:restructure'))
const canCancel=computed(()=>perm.has('pur-pr:cancel'))
const closed=computed(()=>!['DRAFT','REJECTED','APPROVED'].includes(props.state))
const states:Record<string,string>={FREE:'空闲',PROTECTED:'占用',EXECUTED:'已执行',UNKNOWN:'未明',RETURNED:'已返还',BLOCKED:'已阻断'}
const busy=ref(false), retry=ref(false), canEnd=ref(false), notice=ref(''), reason=ref(''), others=ref('')
const mode=ref<''|'split'|'merge'|'cancel'>('')
const amounts=ref<Record<string,string>>({})
const original=ref<Revision>(), shown=ref<Preview>(), draft=ref<Intent>(), ledger=ref<Ledger>()
const pending=ref<Pending>(), heads=ref<Head[]>([])
const mapping=ref<ReturnType<typeof mergePlan>>([]),conflicts=ref<string[]>([])
const latestWork=ref<{work:CancelWork;rowVersion:string}>()
const resolved=ref(false)
const work=computed(()=>resolved.value?undefined:latestWork.value?.work??props.cancelWork)
const unavailable='浏览器存储不可用，请恢复存储后刷新。'
const unknown='结果未明，请按原编号核对。'
const mismatch='结果与原申请不符，请保留原编号并核对。'
const locked='另一窗口正在办理，请先查回原编号。'
const key=(stamp:string)=>PR_MOVEMENT_RECOVERY_PREFIX+stamp+'/'+uuid(props.prId)
let generation=0
type Live=()=>boolean
const get=<T,>(path:string)=>http.get<unknown,T>(path,cache)
function saved(stamp:string) {
  const raw=localStorage.getItem(key(stamp))
  if(raw===null) return
  const p=JSON.parse(raw) as Pending
  if(!validPending(p) || p.stamp!==stamp || uuid(p.prId)!==uuid(props.prId)) throw new Error('STORAGE')
  return p
}
function invalidate(){ shown.value=undefined;draft.value=undefined;mapping.value=[];conflicts.value=[] }
function clear(){
  generation++;busy.value=false;notice.value='';pending.value=undefined;retry.value=false;canEnd.value=false
  latestWork.value=undefined;resolved.value=false
  ledger.value=undefined;heads.value=[];original.value=undefined;mode.value='';reason.value='';others.value='';amounts.value={};invalidate()
}
function reset(){
  clear()
  if(!allowed.value) return
  try { pending.value=saved(identityStamp()); if(pending.value) void recover();else if(props.linked) void readLedger() }
  catch { notice.value=unavailable }
}
function storage(e:StorageEvent){ if(!e.key || e.key.startsWith('cp6.pr.movement.')) reset() }
watch([()=>props.prId,()=>props.revision,()=>props.rowVersion,()=>props.state,()=>props.cancelWork?.commandId,allowed,canMove,canCancel],reset,{immediate:true,flush:'sync'})
onMounted(()=>{window.addEventListener(AUTH_EVENT,reset); window.addEventListener('storage',storage)})
onBeforeUnmount(()=>{clear();window.removeEventListener(AUTH_EVENT,reset);window.removeEventListener('storage',storage)})
async function run(work:(live:Live,stamp:string)=>Promise<void>){
  if(!allowed.value || busy.value) return
  const n=++generation
  let stamp:string
  try { stamp=identityStamp() } catch {notice.value=unavailable;return}
  const live=()=>generation===n && allowed.value && stamp===identityStamp()
  busy.value=true;notice.value='';conflicts.value=[]
  try {await work(live,stamp)}
  catch(e){
    if(!live()) return
    const err=e as {message?:string;response?:{data?:Problem;status?:number}}
    const data=err.response?.data
    if(data) conflicts.value=details(data)
    notice.value=err.message==='STORAGE'?unavailable:err.message==='STALE'?changed:
      messages[data?.code??'']??(err.message==='Network Error'?'网络连接异常，请恢复连接后重新核对。':
        pending.value?unknown:'操作未完成，请刷新并核对申请状态。')
  } finally { if(n===generation) busy.value=false }
}
async function lock(stamp:string,live:Live,work:()=>Promise<void>){
  if(!navigator.locks?.request){notice.value='浏览器不支持页面锁，请在支持页面锁的浏览器中继续。';return}
  await navigator.locks.request(key(stamp),{ifAvailable:true},async granted=>{
    if(!live()) return
    if(!granted){notice.value=locked;return}
    await work()
  })
}
function readLedger(){
  ledger.value=undefined
  return run(async live=>{
    const x=await get<Ledger>(root(props.prId)+'/source-ledger')
    if(!live()) return
    if(!validLedger(x,props.prId,props.revision)){notice.value=mismatch;return}
    if(x.coverage!=='COMPLETE'){notice.value='份额证据不完整，请等待来源负责人核实。';return}
    ledger.value=x
  })
}
async function revision(pr:string,n:string,rv:string){
  const v=await get<Revision>(root(pr)+'/revisions/'+n)
  if(!await validRevision(v,pr,n,n,rv)) throw new Error('STALE')
  return v
}
function open(kind:'split'|'merge'|'cancel'){
  clear();mode.value=kind
  if(kind==='split') return run(async live=>{
    const v=await revision(props.prId,props.revision,props.rowVersion)
    if(live()) original.value=v
  })
}
function preview(){
  invalidate()
  return run(async live=>{
    const first=await revision(props.prId,props.revision,props.rowVersion)
    if(!live()) return
    const versions=[first]
    if(mode.value==='merge'){
      const entries=others.value.split(/[,，]/).map(s=>s.trim())
      if(entries.length>=500 || entries.some(x=>!x)){notice.value='请填写其他申请单号，每次合并最多 500 张申请。';return}
      const ids=new Set([uuid(props.prId)])
      for(const entry of entries){
        let pr=uuid(entry)
        let match:Pick<Revision,'prId'|'prNo'|'businessRevision'|'rowVersion'>|undefined
        if(!pr){
          match=await get('/pur/pr/v1/requests/by-number?prNo='+encodeURIComponent(entry))
          if(!live()) return
          if(!match || match.prNo!==entry || !uuid(match.prId)) throw new Error('STALE')
          pr=uuid(match.prId)
        }
        if(ids.has(pr)){notice.value='申请重复，请检查单号或标识。';return}
        ids.add(pr)
        const v=await get<Validation>(root(pr)+'/validation')
        if(!live()) return
        if(!validValidation(v,pr,v.businessRevision,v.rowVersion)) throw new Error('STALE')
        const incoming=await revision(pr,v.businessRevision,v.rowVersion)
        if(!live()) return
        if(match && (match.prNo!==incoming.prNo || match.rowVersion!==incoming.rowVersion ||
          match.businessRevision!==incoming.businessRevision)) throw new Error('STALE')
        if(!same(v.contentDigest,incoming.contentDigest)) throw new Error('STALE')
        versions.push(incoming)
      }
    }
    const plan=versions.length>1?mergePlan(versions):[]
    const i=intent(versions,amounts.value,reason.value.trim(),plan)
    if(i.lines.length>500){notice.value='一次最多处理 500 行，请分批合并。';return}
    const p=await http.post<unknown,Preview>(root(props.prId)+'/restructure/preview',i,cache)
    if(!live()) return
    if(!validPreview(p,i,first,versions)){notice.value=mismatch;return}
    original.value=first;draft.value=i;shown.value=p;mapping.value=plan
  })
}
function make(stamp:string):Pending{
  const common={stamp,prId:uuid(props.prId),revision:props.revision,sent:true as const}
  const base={schema:'pur.pr/1.0' as const,commandId:crypto.randomUUID()}
  if(mode.value==='cancel') return {...common,kind:'cancel',body:{...base,reason:reason.value.trim(),expectedRowVersion:props.rowVersion}}
  const p=shown.value!, i=draft.value!
  return {...common,kind:'restructure/confirm',body:{...base,previewToken:p.previewToken,intentDigest:p.intentDigest,sourceHeads:i.sourceHeads},
    targets:i.targetHeads.map(t=>({key:t.targetHeadKey,id:t.kind==='NEW_PR'?null:t.prId}))}
}
function finish(p:Pending,result:Result){
  if(!same(saved(p.stamp),p)) {notice.value=changed;return}
  localStorage.removeItem(key(p.stamp))
  clear()
  heads.value='command' in result ? result.headResults??[] : []
  resolved.value=true
  if('command' in result) notice.value='拆合完成，请打开目标申请重新送审。'
  else notice.value=({
    CANCELLED:'申请已取消，请刷新查看。',LINES_CANCELLED:'指定行已取消，请刷新后核对剩余行。',
    CANCEL_ABANDONED:'原稿已结束，申请未取消。',CANCEL_WITHDRAWN:'待办已撤回，已恢复登记前的单据和审批状态，请刷新。',
    SHARES_RELEASED:'需求仍有效，已解除占用，请刷新。',
  } as Record<string,string>)[result.effect]??mismatch
}
async function handleWaiting(p:Pending,result:Result,live:Live){
  if(!result){notice.value=mismatch;return}
  const c='command' in result?result.command:result
  if(!c || uuid(c.commandId)!==uuid(p.body.commandId) || c.queryRef!=='/api'+query(p)
    || !Number.isFinite(Date.parse(c.recordedAt)) || typeof c.replayed!=='boolean'){notice.value=mismatch;return}
  if(p.kind==='cancel' && c.outcome==='PENDING' && c.effect==='CANCEL_PENDING' && uuid(c.resource?.id)===p.prId
    && c.resource?.kind==='REQUEST' && c.resource.businessRevision===p.revision && c.errorCode==='AWAITING_SOURCE_AND_PO_FENCE'){
    notice.value=messages.AWAITING_SOURCE_AND_PO_FENCE!
    if(!canCancel.value || work.value) return
    const current=await get<WorkHead>(root(p.prId))
    if(!live())return
    if(currentWork(current,p.prId,p.revision,c.commandId)) latestWork.value={work:current.cancelWork,rowVersion:current.rowVersion}
    else notice.value=changed
  } else if(c.outcome==='NOT_OBSERVED' && c.provesNoEffect===false && c.effect==='NONE_OBSERVED' &&
    c.resource===null && c.replayed===false && c.errorCode==='NOT_OBSERVED'){
    notice.value='暂未查到决定，不能据此认定未生效。请按原编号继续或核对后结束旧稿。'
    canEnd.value=p.kind==='cancel' && 'reason' in p.body
    retry.value=p.kind!=='cancel' || !p.ending
  } else notice.value=unknown
}
type WorkHead={prId:string;businessRevision:string;rowVersion:string;documentState:string;cancelWork:CancelWork}
function currentWork(head:WorkHead,pr:string,revision:string,id:string){
  return uuid(head?.prId)===uuid(pr) && head.businessRevision===revision && head.documentState==='CANCEL_PENDING' &&
    !!head.rowVersion && validWork(head.cancelWork) && uuid(head.cancelWork.commandId)===uuid(id)
}
// 拆合核实预览已失效。取消稿要先由服务端在原号下登记无效果，防止迟到请求生效。
function endUnobserved(){
  return run(async(live,stamp)=>lock(stamp,live,async()=>{
    const p=saved(stamp)
    if(!p || !same(p,pending.value)){notice.value=changed;return}
    const before=await get<{kind:string;result:Result}>(query(p))
    if(!live()) return
    const absent=(answer:typeof before)=>answer?.kind==='COMMAND' && answer.result && 'outcome' in answer.result
      && answer.result.outcome==='NOT_OBSERVED' && answer.result.provesNoEffect===false && answer.result.effect==='NONE_OBSERVED'
      && uuid(answer.result.commandId)===uuid(p.body.commandId) && answer.result.queryRef==='/api'+query(p)
      && answer.result.resource===null && answer.result.errorCode==='NOT_OBSERVED' && answer.result.replayed===false
      && Number.isFinite(Date.parse(answer.result.recordedAt))
    if(!absent(before)){notice.value=unknown;return}
    if(p.kind==='cancel'){
      if(!canCancel.value || !('reason' in p.body) || !same(saved(stamp),p)){notice.value=changed;return}
      const ending={...p,ending:true}
      try {
        localStorage.setItem(key(stamp),JSON.stringify(ending))
        if(!same(saved(stamp),ending)) throw new Error('STORAGE')
      } catch {notice.value=unavailable;return}
      pending.value=ending;retry.value=false;canEnd.value=false
      const body={schema:p.body.schema,commandId:p.body.commandId,action:'END',original:p.body}
      const result=await http.post<unknown,Result>(root(p.prId)+'/cancel',body,{...cache,headers:{'Idempotency-Key':body.commandId}})
      if(!live()) return
      if(!matchMovement(ending,result)){await handleWaiting(ending,result,live);return}
      await verifyWritten(ending,result,live)
      return
    }
    try {
      await http.post(root(p.prId)+'/commands/'+p.body.commandId+'/check',p.body,cache)
      if(live()) notice.value=unknown
      return
    } catch(e){
      if(!live())return
      const r=(e as {response?:{status:number;data?:{status:number;code:string}}}).response
      if(!r || r.status!==r.data?.status || !['412/VERSION_CHANGED','410/PREVIEW_EXPIRED','409/PREVIEW_ALREADY_CONSUMED']
        .includes(r.status+'/'+r.data.code)){notice.value=unknown;return}
    }
    const after=await get<typeof before>(query(p))
    if(!live())return
    if(!absent(after) || !same(saved(stamp),p)){notice.value=unknown;return}
    localStorage.removeItem(key(stamp));clear();notice.value='旧稿已失效，请刷新申请后重新办理。'
  }))
}
function recover(){
  return run(async(live,stamp)=>{
    const p=saved(stamp)
    if(!p){notice.value=changed;return}
    const answer=await get<{kind:string;result:Result}>(query(p))
    if(!live()) return
    if(!answer?.result || !['COMMAND','RESTRUCTURE'].includes(answer.kind)){notice.value=mismatch;return}
    if(!matchMovement(p,answer.result)){await handleWaiting(p,answer.result,live);return}
    if(answer.kind!==(p.kind==='cancel'?'COMMAND':'RESTRUCTURE')){notice.value=mismatch;return}
    const checked=await http.post<unknown,Result>(root(p.prId)+'/commands/'+p.body.commandId+'/check',p.body,cache)
    if(!live()) return
    if(!matchMovement(p,checked) || !same(checked,answer.result)){notice.value=mismatch;return}
    heads.value='command' in checked ? checked.headResults??[] : []
    notice.value='已查到原结果。'
    await lock(stamp,live,async()=>finish(p,checked))
  })
}
async function verifyWritten(p:Pending,result:Result,live:Live){
  const answer=await get<{kind:string;result:Result}>(query(p))
  if(!live())return
  const expected='command' in result ? {...result,command:{...result.command,replayed:true}} : {...result,replayed:true}
  if(answer?.kind!==(p.kind==='cancel'?'COMMAND':'RESTRUCTURE') || !matchMovement(p,answer.result) || !same(expected,answer.result)){
    notice.value=mismatch;return
  }
  finish(p,result)
}
function submit(action?:Handling){
  return run(async(live,stamp)=>lock(stamp,live,async()=>{
    const existing=pending.value
    const retrying=!!existing
    let p:Pending
    if(action){
      const registration=work.value
      if(!canCancel.value || !registration || !validWork(registration)) {notice.value=changed;return}
      const prId=uuid(props.prId),commandId=uuid(registration.commandId)
      if(existing && (existing.kind!=='cancel' || uuid(existing.body.commandId)!==commandId)){notice.value=changed;return}
      const head=await get<WorkHead>(root(prId))
      if(!live()) return
      if(!currentWork(head,prId,props.revision,commandId) || !same(registration,head.cancelWork) ||
        head.rowVersion!==(latestWork.value?.rowVersion??props.rowVersion)){notice.value=changed;return}
      p={kind:'cancel',prId,stamp,revision:props.revision,sent:true,body:{schema:'pur.pr/1.0',commandId,
        expectedRowVersion:head.rowVersion,action}}
      if(existing?.kind==='cancel'){
        const original='reason' in existing.body?existing.body:existing.registration
        if(original)p.registration=original
      }
    }else p=existing??make(stamp)
    if(!validPending(p) || p.stamp!==stamp || (p.kind==='cancel'?!canCancel.value:!canMove.value)){notice.value=changed;return}
    if(!retrying && !action){
      const versions=p.kind==='cancel'?[{prId:p.prId,expectedRowVersion:p.body.expectedRowVersion,expectedBusinessRevision:p.revision}]:p.body.sourceHeads
      for(const h of versions){
        const now=await get<{prId:string;rowVersion:string;businessRevision:string}>(root(h.prId))
        if(!live()) return
        if(uuid(now.prId)!==uuid(h.prId) || now.rowVersion!==h.expectedRowVersion || now.businessRevision!==h.expectedBusinessRevision)
          throw new Error('STALE')
      }
    }
    try {
      const old=saved(stamp)
      if(retrying?!same(existing,old):!!old){notice.value=changed;return}
      localStorage.setItem(key(stamp),JSON.stringify(p))
      if(!same(saved(stamp),p)) throw new Error('STORAGE')
    } catch {notice.value=unavailable;return}
    pending.value=p;retry.value=false;canEnd.value=false
    let result:Result
    try {result=await http.post<unknown,Result>(root(p.prId)+'/'+p.kind,p.body,{...cache,headers:{'Idempotency-Key':p.body.commandId}})}
    catch(e){
      if(!live()) return
      const response=(e as {response?:{status:number;data?:Problem}}).response
      const code=response?.data?.code
      if(!response || !code || response.data?.status!==response.status){notice.value=unknown;return}
      if(code==='TECHNICAL_RETRY'){retry.value=true;notice.value=messages[code]!;return}
      if(!retrying && !action && [400,404,409,410,412,422,428].includes(response.status) && code!=='INTENT_PAYLOAD_CONFLICT' && same(saved(stamp),p)){
        localStorage.removeItem(key(stamp));pending.value=undefined;invalidate()
      }
      conflicts.value=details(response.data)
      canEnd.value=retrying && (p.kind==='cancel' && 'reason' in p.body && [409,412,422].includes(response.status)
        || ['VERSION_CHANGED','PREVIEW_EXPIRED','PREVIEW_ALREADY_CONSUMED'].includes(code))
      notice.value=messages[code]??(pending.value?unknown:'办理未生效，请刷新原申请并核实办理条件。')
      return
    }
    if(!live()) return
    if(!result || !matchMovement(p,result)){await handleWaiting(p,result,live);return}
    await verifyWritten(p,result,live)
  }))
}
</script>

<style scoped>
.movement { margin: 16px 0; padding: 14px 0; border-block: 1px solid var(--el-border-color, #d9e2ef); overflow-wrap: anywhere; }
.tools, .form { display: flex; gap: 10px; align-items: center; flex-wrap: wrap; }
.form { margin-top: 12px; align-items: flex-start; flex-direction: column; }
.form p { margin: 4px 0; }
.lines { width: 100%; }
.allocation { display: grid; grid-template-columns: minmax(220px, 1fr) repeat(2, minmax(140px, 210px)); gap: 12px;
  padding: 12px; align-items: center; background: var(--el-fill-color-light, #f5f8fb); border-radius: 5px; }
.allocation + .allocation { margin-top: 8px; }
small { display: block; color: var(--el-text-color-secondary, #536885); margin-top: 4px; }
label { min-width: 0; max-width: 100%; }
.form > label { width: min(480px, 100%); }
input { width: 100%; box-sizing: border-box; margin-top: 4px; padding: 7px 9px; color: inherit;
  background: var(--el-bg-color, white); border: 1px solid var(--el-border-color, #b8c7d9); border-radius: 4px; }
button { padding: 7px 12px; cursor: pointer; background: var(--el-bg-color, white); color: var(--el-color-primary, #125cab);
  border: 1px solid var(--el-color-primary-light-5, #abc7e9); border-radius: 4px; }
button:hover:enabled { background: var(--el-color-primary-light-9, #ecf5ff); }
button[data-test="cancel-pr"] { color: var(--el-color-danger, #a92f2a); border-color: var(--el-color-danger-light-5, #ebc0bf); }
button[data-test="move-confirm"]:enabled { background: var(--el-color-primary, #125cab); color: white; }
button:disabled { cursor: not-allowed; opacity: .55; }
@media (max-width: 740px) {
  .allocation { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  .allocation span { grid-column: 1 / -1; }
}
</style>
