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
    <div v-if="retained && !editing && !context && !pending" class="warning">
      <p>{{ t('上次填写的操作原因') }} · {{ retained.reason }}</p>
      <template v-if="'content' in retained && editable">
        <p>{{ t('上次填写的备注') }} · {{ retained.content.remarks ?? t('无备注') }}</p>
        <template v-for="(m,i) in retained.content.lines" :key="i">
          <p v-if="m.kind==='EDIT_METADATA'">{{ i+1 }} · {{ m.requiredDate }} · {{ t(constraints[m.requiredDateConstraint] ?? '未知') }} · {{ describePrevious(m) }}</p>
          <p v-if="m.kind==='ADD_MANUAL'">{{ m.line.itemKey }} · {{ m.line.quantity }} {{ m.line.uomCode }} · {{ describePrevious(m.line) }}</p>
        </template>
      </template>
    </div>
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
          <span v-for="code in sourceIssues(line.prLineId)" :key="code" class="warning">{{ explain(code) }}</span>
          <label>{{ t('要求日期') }} <input v-model="edits[i]!.date" type="date" :disabled="busy"></label>
          <label>{{ t('交期约束') }} <select v-model="edits[i]!.constraint" :disabled="busy">
            <option v-for="(label,k) in constraints" :key="k" :value="k">{{ t(label) }}</option>
          </select></label>
          <label>{{ t('估价和建议供应商') }} <select v-model="edits[i]!.option" :disabled="busy">
            <option value="">{{ t('保留原值') }}</option>
            <option v-if="edits[i]!.previous" value="previous">{{ t('上次填写') }} · {{ describePrevious(edits[i]!.previous!) }}</option>
            <option v-for="o in compatible(line)" :key="o.optionKey" :value="o.optionKey">{{ describe(o) }}</option>
          </select></label>
        </template>
        <span v-else>{{ line.requiredDate }} · {{ t(constraints[line.requiredDateConstraint] ?? '未知') }} · {{ line.suggestedSupplierRef?.id ?? t('未建议供应商') }}</span>
      </div>
      <div v-if="editing" class="row">
        <button type="button" :disabled="busy" @click="loadOptions">{{ t('读取授权物料和估价') }}</button>
        <template v-if="options.length || previousAddition">
          <label>{{ t('新增人工行') }} <select v-model="extra" :disabled="busy">
            <option value="">{{ t('不新增') }}</option>
            <option v-if="previousAddition" value="previous">{{ t('上次填写') }} · {{ previousAddition.itemKey }} · {{ describePrevious(previousAddition) }}</option>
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
import { identityStamp, AUTH_EVENT, PR_CHANGE_RECOVERY_PREFIX } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import http from '@/api/http'
import { readSubject } from './prDecision'
import type { PrOption } from '@/api/pur/prSources'
import { matchesCheck, matchesMissing, matchesResult, reviewReasons, same, uuid, validContext, validIntent, validRevision, validValidation,
  type Checked, type Missing,
  type Context, type LineInput, type Mutation, type Pending, type Result, type Revision, type Validation } from './prRevision'

const props = defineProps<{ prId:string; revision:string; rowVersion?:string; issues?:Validation['issues'] }>()
const { t } = useI18n()
const perm = usePermissionStore()
const history = computed(() => perm.has('pur-pr:history.read'))
const editable = computed(() => history.value && perm.has('pur-pr:revise'))
const submitRight = computed(() => perm.has('pur-pr:approval.read') && perm.has('pur-pr:approval.submit'))
const constraints: Record<string,string> = { NONE:'无约束', REQUESTED:'期望日期', HARD:'硬约束', UNKNOWN:'未知' }
const messages: Record<string,string> = {
  ...reviewReasons,
  APPROVAL_SOURCE_MISSING:'审批来源尚未接入，暂不能送审。', NOT_CONFIGURED:'审批登记尚未完成，请联系管理员。',
  APPROVAL_AUTHORITY_CHANGED:'审批资格已变化，请重新校验。', DATE_UNKNOWN:'交期约束未知，请核实。',
  AUTHORITY_FENCE_UNAVAILABLE:'暂时无法核实权限，请稍后按原编号和原文重试。',
  HEADER_AUTHORITY_UNRESOLVED:'请刷新并保留原申请日期、申请人和部门。',
  FIELD_INVALID:'请检查行内容与技术依据。', REVISION_UNCHANGED:'申请内容没有变化。', DOCUMENT_NOT_DRAFT:'当前状态不支持修订或送审。',
  VERSION_CHANGED:'申请已变更，请刷新并核对差异后重新填写。', INTENT_PAYLOAD_CONFLICT:'编号已对应其他内容，请核对原件。',
  TECHNICAL_RETRY:'本次已回滚，可按原编号重试。', POLICY_CHANGED:'政策已变更，请重新校验。',
  PLAN_HEADER_AUTHORITY_UNRESOLVED:'不能放宽计划交期约束。', MANUAL_SOURCE_AUTHORITY_UNRESOLVED:'请重新核实人工来源授权。',
}
const explain = (code:string) => t(messages[code] ?? '请核实申请内容、来源和当前权限。')
const sourceIssues = (id:string) => (props.issues ?? []).filter(x=>uuid(x.prLineId)===uuid(id)
  && (x.code.startsWith('SOURCE_') || x.code==='ESTIMATE_STALE' || x.code==='SUPPLIER_STALE')).map(x=>x.code)
const fieldLabel = (field:string) => t(({ remarks:'备注',lines:'申请行',requestDate:'申请日期' } as Record<string,string>)[field] ?? '申请头')
const selected = ref(props.revision)
const view = ref<Revision>()
const check = ref<Validation>()
const context = ref<Context>()
const warning = computed(() => check.value?.warnings.includes('SOURCING_REQUIRED'))
const pending = ref<Pending>()
const retained = ref<Pending['body']>()
const busy = ref(false), editing = ref(false), retryable = ref(false), canEnd = ref(false)
const message = ref(''), reason = ref(''), remarks = ref(''), extra = ref(''), quantity = ref('')
type Edit = Extract<Mutation,{kind:'EDIT_METADATA'}>
const edits = ref<{date:string;constraint:string;option:string;previous?:Edit}[]>([])
const previousAddition=ref<LineInput>()
type Option = PrOption & { fieldProjection: { kind:'VALUE';value:Omit<LineInput,'clientLineKey'|'purpose'|'quantity'|'requiredDate'|'requiredDateConstraint'|'suggestedSupplierRef'> & { supplierRef:LineInput['suggestedSupplierRef'] } } }
const options = ref<Option[]>([])
const root = () => '/pur/pr/v1/requests/' + uuid(props.prId)
let generation = 0
const storedKey = (stamp:string) => PR_CHANGE_RECOVERY_PREFIX + stamp + '/' + uuid(props.prId)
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
  previousAddition.value=undefined
  retained.value=undefined
  try {
    pending.value = readSaved(identityStamp())
    retryable.value=pending.value?.resume==='retry'
  } catch { message.value = unavailable }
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
      : e instanceof Error && e.message === 'VERSION_CHANGED' ? explain('VERSION_CHANGED')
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
  if (uuid(v?.prId)===uuid(props.prId) && (v.businessRevision!==props.revision || v.rowVersion!==props.rowVersion))
    throw new Error('VERSION_CHANGED')
  if (!validValidation(v,props.prId,props.revision,props.rowVersion ?? '')) throw new Error('MISMATCH')
  return v
}
function validate() {
  const prior=retained.value
  reset()
  if (prior && 'policyLocator' in prior) {
    retained.value=prior
    reason.value=prior.reason
  }
  return run(async current=>{
    const v=await inspect()
    if (!current()) return
    check.value=v
    if (!v.canSubmit || !submitRight.value || pending.value) return
    const c=await get<Context>(root()+'/approval-context')
    if (!current()) return
    if (!validContext(c,v)) throw new Error('MISMATCH')
    await readSubject(c)
    if (!current()) return
    context.value=c
  })
}
async function exact(n:string) {
  const v=await get<Revision>(root()+'/revisions/'+encodeURIComponent(n))
  if (uuid(v?.prId)===uuid(props.prId) && (v.currentRevision!==props.revision || v.rowVersion!==props.rowVersion))
    throw new Error('VERSION_CHANGED')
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
function describePrevious(v:Edit|LineInput) {
  return [v.estimate.kind==='KNOWN' ? v.estimate.amount+' '+v.estimate.currencyCode+'/'+v.estimate.priceUom : t('无确定估价'),
    v.suggestedSupplierRef?.id ?? t('未建议供应商')].join(' · ')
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
    if (e.option==='previous' && e.previous) return {...e.previous,requiredDate:e.date || null,requiredDateConstraint:e.constraint}
    const choice=compatible(l).find(o=>o.optionKey===e.option)?.fieldProjection.value
    if (!choice && (e.date || null)===l.requiredDate && e.constraint===l.requiredDateConstraint)
      return {kind:'KEEP',prLineId:l.prLineId}
    return {kind:'EDIT_METADATA',prLineId:l.prLineId,requiredDate:e.date || null,requiredDateConstraint:e.constraint,
      estimate:choice?.estimate ?? l.estimate,suggestedSupplierRef:choice ? choice.supplierRef : l.suggestedSupplierRef}
  })
  const value=options.value.find(o=>o.optionKey===extra.value)?.fieldProjection.value
  if (extra.value==='previous' && previousAddition.value)
    lines.push({kind:'ADD_MANUAL',line:{...previousAddition.value,quantity:quantity.value}})
  if (value) lines.push({kind:'ADD_MANUAL',line:{ clientLineKey:crypto.randomUUID(),itemKey:value.itemKey,uomCode:value.uomCode,
    quantity:quantity.value,technicalBasis:value.technicalBasis,purpose:value.technicalBasis.purpose,estimate:value.estimate,
    suggestedSupplierRef:value.supplierRef,requiredDate:null,requiredDateConstraint:'NONE' }})
  return send({kind:'revisions',prId:uuid(props.prId),stamp:identityStamp(),sent:true,round:null,
    body:{...base(),content:{requesterRef:v.requesterRef,departmentRef:v.departmentRef,requestDate:v.requestDate,
      remarks:remarks.value || null,lines}}})
}
// 所有存档写入都在同一身份和申请的锁内进行。发送之前先撤回重试资格。
function storePending(p:Pending, resume?:Pending['resume']) {
  const next={...p}
  if (resume) next.resume=resume
  else delete next.resume
  try { localStorage.setItem(storedKey(p.stamp),JSON.stringify(next)) } catch { throw new Error('STORAGE') }
  if (!same(readSaved(p.stamp),next)) throw new Error('STORAGE')
  pending.value=next
  retryable.value=resume==='retry'
  canEnd.value=false
  return next
}
function clearSaved(p:Pending, keepDraft=false) {
  if (!same(readSaved(p.stamp),p)) throw new Error('MISMATCH')
  try { localStorage.removeItem(storedKey(p.stamp)) } catch { throw new Error('STORAGE') }
  pending.value=undefined
  retained.value=keepDraft ? p.body : undefined
  editing.value=retryable.value=canEnd.value=false
  if (keepDraft) {
    editing.value=p.kind==='revisions' && !!view.value && editable.value
    reason.value=p.body.reason
    return
  }
  context.value=view.value=check.value=undefined
  reason.value=''
}
function restoreRevision(p:Pending, v:Revision) {
  if (!('content' in p.body)) return
  const content=p.body.content
  view.value=v
  remarks.value=content.remarks ?? ''
  edits.value=v.lines.map(l=>{
    const previous=content.lines.find((m):m is Edit=>m.kind==='EDIT_METADATA' && uuid(m.prLineId)===uuid(l.prLineId))
    const metadata=previous ?? l
    const changed=previous && (!same(previous.estimate,l.estimate) || !same(previous.suggestedSupplierRef,l.suggestedSupplierRef))
    return {date:metadata.requiredDate ?? '',constraint:metadata.requiredDateConstraint,
      previous:changed ? previous : undefined,option:changed ? 'previous' : ''}
  })
  previousAddition.value=content.lines.find(m=>m.kind==='ADD_MANUAL')?.line
  extra.value=previousAddition.value ? 'previous' : ''
  quantity.value=previousAddition.value?.quantity ?? ''
  editing.value=true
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
function definitive(status:number,code:string) {
  if (status===503) return code==='NOT_CONFIGURED'
  return [400,403,404,409,412,422].includes(status) && !['INTENT_PAYLOAD_CONFLICT','OPERATIONS_OUTCOME_UNKNOWN'].includes(code)
}
function send(p:Pending) {
  if (!validIntent(p)) { message.value='请核对操作原因、日期、数量及来源。'; return }
  const retry=!!pending.value
  if (retry && (!retryable.value || !same(pending.value,p))) return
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
        await readSubject(c)
        if (!current()) return
      } else {
        const doc=await exact(props.revision)
        if (!current()) return
        if (!same(doc,view.value)) throw new Error('MISMATCH')
      }
      if (readSaved(stamp)) { message.value=occupied; return }
    }
    p=storePending(p)
    editing.value=false
    let r:Result
    try {
      r=await http.post<unknown,Result>(root()+'/'+p.kind,p.body,{...cache,headers:{'Idempotency-Key':p.body.commandId}})
    } catch (e) {
      if (!current()) return
      const error=refusal(e)
      const code=error?.code
      if (!error || !code) { message.value=failed; return }
      if (!same(readSaved(stamp),p)) throw new Error('MISMATCH')
      if (error.status===503 && (code==='TECHNICAL_RETRY' || code==='AUTHORITY_FENCE_UNAVAILABLE'))
        storePending(p,'retry')
      else if (definitive(error.status!,code)) {
        if (retry) storePending(p,'rejected')
        else clearSaved(p,true)
      }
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
  const r=await get<{kind:string;result:Result|Missing}>('/pur/pr/v1/commands/'+p.body.commandId+'?prId='+p.prId)
  if (r?.kind!=='COMMAND') throw new Error('MISMATCH')
  if (r.result && 'request' in r.result && matchesResult(p,r.result)) return true
  if (!r.result || !('provesNoEffect' in r.result) || !matchesMissing(p,r.result)) throw new Error('MISMATCH')
  return false
}
async function checkOriginal(p:Pending) {
  try {
    const r=await http.post<unknown,Result|Checked>(root()+'/commands/'+p.body.commandId+'/check',p.body,cache)
    if (r && 'resource' in r && matchesResult(p,r)) return 'REGISTERED'
    if (!r || !('eligibility' in r) || !matchesCheck(p,r)) throw new Error('MISMATCH')
    return 'NOT_OBSERVED'
  } catch (e) {
    const error=refusal(e)
    if (error?.status===412 && error.code==='VERSION_CHANGED') {
      if (error.currentRowVersion && /^[A-Za-z0-9+/]{10}[AEIMQUYcgkosw048]=$/.test(error.currentRowVersion)
        && error.currentRowVersion!==p.body.expectedRowVersion) return 'VERSION_CHANGED'
      throw new Error('MISMATCH')
    }
    // 不把查回时的不可读、异体冲突或暂时故障认成未登记。
    if (error?.code && [400,409,412,422,503].includes(error.status!) && definitive(error.status!,error.code))
      return 'REFUSED'
    throw e
  }
}
function recover() {
  const p=pending.value
  if (!p) return
  return run(async (current,stamp)=>{
    retryable.value=canEnd.value=false
    const found=await lookup(p)
    if (!current()) return
    const status=found ? 'REGISTERED' : await checkOriginal(p)
    if (!current()) return
    if (status==='REGISTERED') {
      success(p)
      await locked(stamp,async ()=>{ clearSaved(p); success(p) },current)
      return
    }
    if (status==='VERSION_CHANGED' || p.resume==='rejected') {
      canEnd.value=true
      message.value=status==='VERSION_CHANGED' ? '原编号未登记，版本已变化。可重新核实后结束。'
        : '重试已被拒绝，尚未观察到登记。请再次核实后结束本次操作。'
      return
    }
    message.value='尚未观察到登记，可按原编号和原文重试。'
    await locked(stamp,async ()=>{
      if (!same(readSaved(stamp),p)) throw new Error('MISMATCH')
      storePending(p,'retry')
    },current)
  })
}
function end() {
  const p=pending.value
  if (!p || !canEnd.value) return
  return run(async (current,stamp)=>locked(stamp,async ()=>{
    if (!same(readSaved(stamp),p)) throw new Error('MISMATCH')
    if (await lookup(p)) { if (current()) { clearSaved(p); success(p) }; return }
    if (!current()) return
    const status=await checkOriginal(p)
    if (!current()) return
    if (status==='REGISTERED') { clearSaved(p); success(p); return }
    if (status!=='VERSION_CHANGED' && p.resume!=='rejected') throw new Error('MISMATCH')
    const keep=status!=='VERSION_CHANGED'
    const revision=keep && p.kind==='revisions' && editable.value ? await exact(p.body.expectedBusinessRevision) : undefined
    if (!current()) return
    if (await lookup(p)) { if (current()) { clearSaved(p); success(p) }; return }
    if (!current()) return
    clearSaved(p,keep)
    if (revision) restoreRevision(p,revision)
    if (!keep && p.resume==='rejected') retained.value=p.body
    message.value=keep ? '已核实原编号未登记，本次操作已结束。请核对填写内容。' : '原编号已结束，请刷新后重新填写。'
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
