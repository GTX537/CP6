<template>
  <section class="revision" :aria-label="t('修订和送审')" :aria-busy="busy">
    <div class="actions">
      <button type="button" data-test="validate" :disabled="busy" @click="validate">{{ t('校验送审条件') }}</button>
      <template v-if="history">
        <label>{{ t('版本') }} <input v-model="selected" inputmode="numeric" size="5"></label>
        <button type="button" :disabled="busy" @click="read(selected)">{{ t('查看原版') }}</button>
        <button v-if="editable && !pending" type="button" data-test="edit" :disabled="busy" @click="read(revision,true)">{{ t('修订申请') }}</button>
      </template>
    </div>
    <p v-if="message" role="status">{{ t(message) }}</p>
    <p v-if="warning" class="warning">{{ t('待寻源。此提醒不能作为转单依据。') }}</p>
    <ul v-if="check"><li v-for="code in check.blockers" :key="code">{{ explain(code) }}</li></ul>
    <template v-if="pending">
      <p>{{ t('上次操作待核对，请按原编号查回。') }} {{ pending.body.commandId }}</p>
      <button data-test="recover" type="button" :disabled="busy" @click="recover">{{ t('查回原结果') }}</button>
      <button v-if="retryable" data-test="retry" type="button" :disabled="busy" @click="send(pending)">{{ t('按原编号和原文重试') }}</button>
      <button v-if="canEnd" type="button" :disabled="busy" @click="end">{{ t('重新核实并结束本次操作') }}</button>
    </template>
    <template v-if="view">
      <h4>{{ view.prNo }} · {{ t('第') }} {{ view.businessRevision }} {{ t('版') }}</h4>
      <p>{{ view.requestDate }} · {{ view.requesterRef?.id ?? t('未指定申请人') }} · {{ view.departmentRef?.id ?? t('未指定部门') }}</p>
      <p v-if="view.differences.length">{{ t('与当前版本不同') }} · {{ view.differences.map(fieldLabel).join('、') }}</p>
      <label v-if="editing">{{ t('备注') }} <textarea v-model="remarks" maxlength="500" :disabled="busy" /></label>
      <p v-else>{{ view.remarks ?? t('无备注') }}</p>
      <div v-for="(line,i) in view.lines" :key="line.prLineId" class="row">
        <b>{{ line.lineNo }} · {{ line.itemKey }} · {{ line.quantity }} {{ line.uomCode }}</b>
        <span>{{ line.purpose }} · {{ line.technicalBasis.evidenceRef?.id ?? t('缺少技术依据') }}</span>
        <template v-if="editing && edits[i]">
          <label>{{ t('要求日期') }} <input v-model="edits[i]!.date" type="date" :disabled="busy"></label>
          <label>{{ t('交期约束') }} <select v-model="edits[i]!.constraint" :disabled="busy">
            <option v-for="(label,k) in constraints" :key="k" :value="k">{{ t(label) }}</option>
          </select></label>
          <label>{{ t('估价和建议供应商') }} <select v-model="edits[i]!.option" :disabled="busy">
            <option value="">{{ t('保留原值') }}</option>
            <option v-for="o in compatible(line)" :key="o.optionKey" :value="o.optionKey">{{ describe(o) }}</option>
          </select></label>
        </template>
        <span v-else>{{ line.requiredDate }} · {{ t(constraints[line.requiredDateConstraint] ?? '未知') }} · {{ line.suggestedSupplierRef?.id ?? t('未建议供应商') }}</span>
      </div>
      <div v-if="editing" class="row">
        <button type="button" :disabled="busy" @click="loadOptions">{{ t('读取授权物料和估价') }}</button>
        <template v-if="options.length">
          <label>{{ t('新增人工行') }} <select v-model="extra" :disabled="busy">
            <option value="">{{ t('不新增') }}</option>
            <option v-for="o in options" :key="o.optionKey" :value="o.optionKey">{{ describe(o) }}</option>
          </select></label>
          <label v-if="extra">{{ t('数量') }} <input v-model="quantity" inputmode="decimal" :disabled="busy"></label>
        </template>
      </div>
    </template>
    <div v-if="!pending && (editing || context)" class="actions">
      <label>{{ t('操作原因') }} <input v-model="reason" data-test="reason" maxlength="500" :disabled="busy"></label>
      <button v-if="editing" data-test="save" type="button" :disabled="busy || !reason.trim()" @click="save">{{ t('保存新修订') }}</button>
      <button v-else-if="context && submitRight" data-test="submit" type="button" :disabled="busy || !reason.trim()" @click="submit">{{ t('送审') }}</button>
      <button type="button" :disabled="busy" @click="reset">{{ t('取消编辑') }}</button>
    </div>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp, AUTH_EVENT } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import http from '@/api/http'
import type { PrOption } from '@/api/pur/prSources'
import { matchesResult, same, uuid, validContext, validIntent, validRevision, validValidation,
  type Context, type LineInput, type Mutation, type Pending, type Result, type Revision, type Validation } from './prRevision'

const props = defineProps<{ prId:string; revision:string; rowVersion?:string }>()
const { t } = useI18n()
const perm = usePermissionStore()
const history = computed(() => perm.has('pur-pr:history.read'))
const editable = computed(() => history.value && perm.has('pur-pr:revise'))
const submitRight = computed(() => perm.has('pur-pr:approval.read') && perm.has('pur-pr:approval.submit'))
const constraints: Record<string,string> = { NONE:'无约束', REQUESTED:'期望日期', HARD:'硬约束', UNKNOWN:'未知' }
const messages: Record<string,string> = {
  APPROVAL_SOURCE_MISSING:'审批来源尚未接入，暂不能送审。', NOT_CONFIGURED:'审批登记尚未完成，请联系管理员。',
  NOT_AUTHORIZED:'当前无送审权限，请核对授权。', APPROVAL_AUTHORITY_EXPIRED:'审批资格已过期，请重新核实。',
  INDEPENDENT_APPROVER_REQUIRED:'需要独立审批人。', TECHNICAL_BASIS_UNRESOLVED:'技术依据或变更影响尚未核实。',
  SUPPLY_BASIS_REQUIRED:'采购政策要求提供供应证明。', SUPPLY_POLICY_UNKNOWN:'供应政策未明确，暂不能送审。',
  SHARE_NOT_MOVABLE:'份额已受保护、已执行或去向未明，请核对来源。', DATE_UNKNOWN:'交期约束未知，请核实。',
  FIELD_INVALID:'请检查行内容与技术依据。', REVISION_UNCHANGED:'申请内容没有变化。', DOCUMENT_NOT_DRAFT:'当前状态不支持修订或送审。',
  VERSION_CHANGED:'申请已变更，请刷新并核对差异后重新填写。', INTENT_PAYLOAD_CONFLICT:'编号已对应其他内容，请核对原件。',
  TECHNICAL_RETRY:'本次已回滚，可按原编号重试。', POLICY_CHANGED:'政策已变更，请重新校验。', SOURCE_UNREGISTERED:'来源登记已失效。',
  PLAN_HEADER_AUTHORITY_UNRESOLVED:'不能放宽计划交期约束。', MANUAL_SOURCE_AUTHORITY_UNRESOLVED:'请重新核实人工来源授权。',
}
const explain = (code:string) => t(messages[code] ?? '请核实申请内容、来源和当前权限。')
const fieldLabel = (field:string) => t(({ remarks:'备注',lines:'申请行',requestDate:'申请日期' } as Record<string,string>)[field] ?? '申请头')
const selected = ref(props.revision)
const view = ref<Revision>()
const check = ref<Validation>()
const context = ref<Context>()
const warning = computed(() => check.value?.warnings.includes('SOURCING_REQUIRED'))
const pending = ref<Pending>()
const busy = ref(false), editing = ref(false), retryable = ref(false), canEnd = ref(false)
const message = ref(''), reason = ref(''), remarks = ref(''), extra = ref(''), quantity = ref('')
const edits = ref<{date:string;constraint:string;option:string}[]>([])
type Option = PrOption & { fieldProjection: { kind:'VALUE';value:Omit<LineInput,'clientLineKey'|'purpose'|'quantity'|'requiredDate'|'requiredDateConstraint'|'suggestedSupplierRef'> & { supplierRef:LineInput['suggestedSupplierRef'] } } }
const options = ref<Option[]>([])
const root = () => '/pur/pr/v1/requests/' + uuid(props.prId)
let generation = 0
const storedKey = (stamp:string) => 'cp6.pr.change.v1/' + stamp + '/' + uuid(props.prId)
const unavailable = '浏览器存储不可用，请恢复本机存储后查回。'
const failed = '查询失败，请检查网络和权限后查回原编号。'
const mismatch = '返回内容不完整或与本次申请不符，请重新查回。'
const noLock = '浏览器不支持页面锁，请在支持页面锁的浏览器中继续。'
const occupied = '另一窗口正在办理，本页可查回，稍后再清理编号。'
const cache = {
  handleErrorLocally:true,
  transformResponse: [(data:unknown,headers:Record<string,string>) => {
    if (!/(^|,)\s*no-store\s*(,|$)/i.test(headers?.['cache-control'] ?? '')) throw new Error('NO_STORE_REQUIRED')
    return typeof data === 'string' ? JSON.parse(data) : data
  }],
}
const get = <T,>(url:string) => http.get<unknown,T>(url,cache)
function readSaved(stamp:string) {
  try {
    const raw = localStorage.getItem(storedKey(stamp))
    if (!raw) return
    const value: Pending = JSON.parse(raw)
    if (value.stamp !== stamp || uuid(value.prId) !== uuid(props.prId) || !validIntent(value)) throw new Error('INVALID')
    return value
  } catch { throw new Error('STORAGE') }
}
function reset() {
  generation++
  busy.value = editing.value = retryable.value = canEnd.value = false
  context.value = check.value = view.value = pending.value = undefined
  reason.value = remarks.value = extra.value = quantity.value = message.value = ''
  selected.value = props.revision
  options.value = []
  edits.value = []
  try { pending.value = readSaved(identityStamp()) } catch { message.value = unavailable }
}
function storage(e:StorageEvent) { if (e.key === null || e.key === storedKey(identityStamp())) reset() }
watch([() => props.prId,() => props.revision,() => props.rowVersion,history,editable,submitRight],reset,{immediate:true,flush:'sync'})
onMounted(() => { window.addEventListener(AUTH_EVENT,reset); window.addEventListener('storage',storage) })
onBeforeUnmount(() => { generation++; window.removeEventListener(AUTH_EVENT,reset); window.removeEventListener('storage',storage) })

type Live = () => boolean
async function run(work:(current:Live,stamp:string)=>Promise<void>) {
  if (busy.value) return
  const n=++generation
  const stamp=identityStamp()
  const current=()=>n===generation && identityStamp()===stamp
  busy.value=true
  message.value=''
  try { await work(current,stamp) }
  catch (e) {
    if (current()) message.value = e instanceof Error && e.message === 'STORAGE' ? unavailable
      : e instanceof Error && e.message === 'MISMATCH' ? mismatch : failed
  } finally { if (current()) busy.value=false }
}
async function locked(stamp:string,work:()=>Promise<void>,current:Live) {
  if (!navigator.locks?.request) { message.value=[message.value,noLock].filter(Boolean).join(' '); return }
  await navigator.locks.request(storedKey(stamp),{ifAvailable:true},async lock => {
    if (!current()) return
    if (!lock) { message.value=[message.value,occupied].filter(Boolean).join(' '); return }
    await work()
  })
}
async function inspect() {
  const v=await get<Validation>(root()+'/validation')
  if (!validValidation(v,props.prId,props.revision,props.rowVersion ?? '')) throw new Error('MISMATCH')
  return v
}
function validate() {
  reset()
  return run(async current=>{
    const v=await inspect()
    if (!current()) return
    check.value=v
    if (!v.canSubmit || !submitRight.value || pending.value) return
    const c=await get<Context>(root()+'/approval-context')
    if (!current()) return
    if (!validContext(c,v)) throw new Error('MISMATCH')
    context.value=c
  })
}
async function exact(n:string) {
  const v=await get<Revision>(root()+'/revisions/'+encodeURIComponent(n))
  if (!await validRevision(v,props.prId,n,props.revision,props.rowVersion ?? '')) throw new Error('MISMATCH')
  return v
}
function read(n:string,edit=false) {
  reset()
  selected.value=n
  return run(async current=>{
    const v=await exact(n)
    if (!current()) return
    view.value=v
    editing.value=edit && !pending.value && editable.value && n===props.revision
    remarks.value=v.remarks ?? ''
    edits.value=v.lines.map(l=>({ date:l.requiredDate ?? '',constraint:l.requiredDateConstraint,option:'' }))
  })
}
function loadOptions() {
  return run(async current=>{
    const v=view.value!
    const picks:Option[]=[]
    let cursor:string|null=null
    do {
      const page:{items:PrOption[];nextCursor:string|null}=await http.get<unknown,{items:PrOption[];nextCursor:string|null}>('/pur/pr/v1/lookups/manual-create',
        { ...cache,params:{kind:'ITEM',legalEntityKey:v.legalEntityKey,siteKey:v.siteKey,cursor,pageSize:50} })
      if (!current()) return
      for (const o of page.items) {
        if (o.availability !== 'AVAILABLE' || o.fieldProjection.kind !== 'VALUE') continue
        const value=o.fieldProjection.value
        if (!o.optionKey || !value.itemKey || !value.uomCode || !value.technicalBasis?.purpose
          || value.technicalBasis.siteKey !== v.siteKey || value.technicalBasis.itemKey !== value.itemKey || !value.estimate)
          throw new Error('MISMATCH')
        picks.push(o as Option)
      }
      cursor=page.nextCursor
    } while (cursor)
    options.value=picks
  })
}
const compatible=(line:Revision['lines'][number])=>options.value.filter(o=>o.fieldProjection.value.itemKey===line.itemKey
  && o.fieldProjection.value.uomCode===line.uomCode && same(o.fieldProjection.value.technicalBasis,line.technicalBasis))
function describe(o:Option) {
  const v=o.fieldProjection.value
  return [o.label,v.technicalBasis.purpose,v.estimate.kind==='KNOWN' ? v.estimate.amount+' '+v.estimate.currencyCode+'/'+v.estimate.priceUom : t('无确定估价'),
    v.supplierRef?.id ?? t('未建议供应商')].join(' · ')
}
const base = () => ({ schema:'pur.pr/1.0',commandId:crypto.randomUUID(),expectedRowVersion:props.rowVersion ?? '',
  expectedBusinessRevision:props.revision,reason:reason.value })
function submit() {
  if (!context.value || !submitRight.value) return
  return send({ body:{...base(),policyLocator:context.value.policyLocator},round:context.value.round,
    kind:'submit',stamp:identityStamp(),sent:true,prId:uuid(props.prId) })
}
function save() {
  const v=view.value
  if (!v || !editing.value || !editable.value) return
  const lines:Mutation[]=v.lines.map((l,i)=>{
    const e=edits.value[i]!
    const choice=compatible(l).find(o=>o.optionKey===e.option)?.fieldProjection.value
    if (!choice && (e.date || null)===l.requiredDate && e.constraint===l.requiredDateConstraint)
      return {kind:'KEEP',prLineId:l.prLineId}
    return {kind:'EDIT_METADATA',prLineId:l.prLineId,requiredDate:e.date || null,requiredDateConstraint:e.constraint,
      estimate:choice?.estimate ?? l.estimate,suggestedSupplierRef:choice ? choice.supplierRef : l.suggestedSupplierRef}
  })
  const value=options.value.find(o=>o.optionKey===extra.value)?.fieldProjection.value
  if (value) lines.push({kind:'ADD_MANUAL',line:{ clientLineKey:crypto.randomUUID(),itemKey:value.itemKey,uomCode:value.uomCode,
    quantity:quantity.value,technicalBasis:value.technicalBasis,purpose:value.technicalBasis.purpose,estimate:value.estimate,
    suggestedSupplierRef:value.supplierRef,requiredDate:null,requiredDateConstraint:'NONE' }})
  return send({kind:'revisions',prId:uuid(props.prId),stamp:identityStamp(),sent:true,round:null,
    body:{...base(),content:{requesterRef:v.requesterRef,departmentRef:v.departmentRef,requestDate:v.requestDate,
      remarks:remarks.value || null,lines}}})
}
function clearSaved(p:Pending) {
  if (!same(readSaved(p.stamp),p)) throw new Error('MISMATCH')
  try { localStorage.removeItem(storedKey(p.stamp)) } catch { throw new Error('STORAGE') }
  pending.value=undefined
  editing.value=retryable.value=canEnd.value=false
  context.value=view.value=check.value=undefined
  reason.value=''
}
function success(p:Pending) {
  message.value=p.kind==='submit' ? '已送审，审批结果尚未应用。请刷新查看当前状态。' : '已保存新修订，请刷新查看当前版本。'
}
type Failure = { response?: { status?:number;data?:{ code?:string;status?:number;currentRowVersion?:string;differences?:string[] } } }
function refusal(e:unknown) {
  const r=(e as Failure)?.response
  if (!r?.status || r.status!==r.data?.status || !r.data.code) return
  return r.data
}
function send(p:Pending) {
  if (!validIntent(p)) { message.value='请核对操作原因、日期、数量及来源。'; return }
  const retry=!!pending.value
  return run(async (current,stamp)=>locked(stamp,async ()=>{
    if (p.stamp!==stamp || !same(readSaved(stamp) ?? null,retry ? p : null)) { message.value=occupied; return }
    if (!retry) {
      if (p.kind==='submit') {
        const v=await inspect()
        if (!current()) return
        const c=await get<Context>(root()+'/approval-context')
        if (!current()) return
        if (!validContext(c,v) || !same({...c,asOf:null},{...context.value,asOf:null})
          || !same({...v,checkedAt:null},{...check.value,checkedAt:null})) throw new Error('MISMATCH')
      } else {
        const doc=await exact(props.revision)
        if (!current()) return
        if (!same(doc,view.value)) throw new Error('MISMATCH')
      }
      if (readSaved(stamp)) { message.value=occupied; return }
      try { localStorage.setItem(storedKey(stamp),JSON.stringify(p)) } catch { throw new Error('STORAGE') }
      if (!same(readSaved(stamp),p)) throw new Error('STORAGE')
      pending.value=p
      editing.value=false
    }
    retryable.value=canEnd.value=false
    let r:Result
    try {
      r=await http.post<unknown,Result>(root()+'/'+p.kind,p.body,{...cache,headers:{'Idempotency-Key':p.body.commandId}})
    } catch (e) {
      if (!current()) return
      const error=refusal(e)
      const code=error?.code
      if (!error || !code) { message.value=failed; return }
      if (code==='TECHNICAL_RETRY') retryable.value=true
      else if (!retry && [400,403,404,409,412,422,503].includes(error.status!)
        && !['INTENT_PAYLOAD_CONFLICT','AUTHORITY_FENCE_UNAVAILABLE','OPERATIONS_OUTCOME_UNKNOWN'].includes(code)) clearSaved(p)
      message.value=explain(code)
      if (code==='VERSION_CHANGED' && error.differences?.length) message.value+=' '+error.differences.map(fieldLabel).join('、')
      return
    }
    if (!current()) return
    if (!matchesResult(p,r)) { message.value=r?.outcome==='UNKNOWN' ? failed : mismatch; return }
    clearSaved(p)
    success(p)
  },current))
}
async function lookup(p:Pending) {
  const r=await get<{kind:string;result:Result & {provesNoEffect?:boolean}}>('/pur/pr/v1/commands/'+p.body.commandId+'?prId='+p.prId)
  if (r?.kind!=='COMMAND') throw new Error('MISMATCH')
  if (matchesResult(p,r.result)) return true
  if (r.result?.outcome!=='NOT_OBSERVED' || uuid(r.result.commandId)!==uuid(p.body.commandId)
    || r.result.provesNoEffect!==false || r.result.effect!=='NONE_OBSERVED') throw new Error('MISMATCH')
  return false
}
async function rejected(p:Pending) {
  try {
    const r=await http.post<unknown,Result>(root()+'/commands/'+p.body.commandId+'/check',p.body,cache)
    if (matchesResult(p,r)) return 'REGISTERED'
    if (r?.outcome!=='NOT_OBSERVED' || !same(r.request,p.body) || uuid(r.prId)!==p.prId || r.commandId!==p.body.commandId)
      throw new Error('MISMATCH')
    return ''
  } catch (e) {
    const error=refusal(e)
    // 只有单调版本已经前进，才排除迟到原文随后成功的可能。
    if (error?.status===412 && error.code==='VERSION_CHANGED' && error.currentRowVersion
      && error.currentRowVersion!==p.body.expectedRowVersion) return 'VERSION_CHANGED'
    throw e
  }
}
function recover() {
  const p=pending.value
  if (!p) return
  return run(async (current,stamp)=>{
    const found=await lookup(p)
    if (!current()) return
    if (found) {
      success(p)
      await locked(stamp,async ()=>{ clearSaved(p); success(p) },current)
      return
    }
    const status=await rejected(p)
    if (!current()) return
    canEnd.value=status==='VERSION_CHANGED'
    message.value=canEnd.value ? '原编号未登记，版本已变化。可重新核实后结束。'
      : status==='REGISTERED' ? '原编号刚刚登记，请再次查回。' : '尚未观察到结果，请稍后继续查回。'
  })
}
function end() {
  const p=pending.value
  if (!p || !canEnd.value) return
  return run(async (current,stamp)=>locked(stamp,async ()=>{
    if (await lookup(p)) { if (current()) { clearSaved(p); success(p) }; return }
    if (!current() || await rejected(p)!=='VERSION_CHANGED' || !current()) return
    if (await lookup(p)) { if (current()) { clearSaved(p); success(p) }; return }
    if (current()) { clearSaved(p); message.value='原编号已结束，请刷新后重新填写。' }
  },current))
}
</script>

<style scoped>
.revision { border-block: 1px solid var(--el-border-color-light); padding: 14px 0; margin: 14px 0 }
.actions,.row { display:flex; align-items:center; flex-wrap:wrap; gap:12px; margin:8px 0 }
.row { border-top:1px solid var(--el-border-color-lighter); padding-top:10px }
input,textarea,select,button { padding:6px 9px; font:inherit; color:inherit; background:var(--el-bg-color); border:1px solid var(--el-border-color); border-radius:4px; max-width:100% }
button:enabled { color:var(--el-color-primary); cursor:pointer }
button:disabled { opacity:.6 }
.warning { border-left:4px solid var(--el-color-warning); padding:10px; font-weight:600 }
</style>
