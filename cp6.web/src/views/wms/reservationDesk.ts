import { onBeforeUnmount, reactive, ref } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { reservationApi as api } from '@/api/wms/reservations'

type Data = Record<string, any>
type Step = 'register' | 'draft' | 'plan' | 'prepare' | 'commit' | 'drain' | 'expire' | 'cancel'
type Pending = {
  stamp: string; step: Step; key: string; hash: string; actionId?: string; requestId?: string
  producer?: string; reservationRequestId?: string; clientActionKey?: string; identity?: Data
  sourceRef?: Data; planRef?: Data; kind?: string; successorOf?: string
  reservationId?: string; claimId?: string; releaseDecisionRef?: Data; selectionHash?: string; proofRef?: Data; reasonHash?: string
}
const slot = 'cp6.rsv.unknown.v1'
type WriteRefusal = { command: Pending; cancellationCode?: string }
const writeRefusals = new EventTarget()
const releaseSteps = {draft:'RELEASE_PLAN',plan:'RELEASE_PLAN',prepare:'RELEASE_PREPARE',commit:'RELEASE_COMMIT',
  drain:'DRAIN',cancel:'CANCEL',expire:'EXPIRE'} as const
type Capability = typeof releaseSteps[keyof typeof releaseSteps]
function capability(step:Step, kind?:string) {
  if(step==='cancel' || step==='expire' || step==='drain')return releaseSteps[step]
  if(kind==='RELEASE_CLAIM' && step!=='register')return releaseSteps[step]
}
const uuid = /^[\da-f]{8}-[\da-f]{4}-[\da-f]{4}-[\da-f]{4}-[\da-f]{12}$/i
const digest = /^[\da-f]{64}$/
function present(obj: any, key: string): boolean {
  return !!obj && typeof obj === 'object' && Object.hasOwn(obj, key) &&
    typeof obj[key] === 'string' && obj[key].trim().length > 0
}
export function sameIdentifier(a: unknown, b: unknown) {
  return typeof a === 'string' && typeof b === 'string' && uuid.test(a) && uuid.test(b) &&
    !/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(a) && a.toLowerCase() === b.toLowerCase()
}
const same = (a: Data | undefined, b: Data | undefined, keys: string[]) =>
  keys.every(k => present(a, k) && present(b, k) && a![k] === b![k])
export const matchesReference = (a: Data | undefined, b: Data | undefined) =>
  same(a, b, ['owner', 'id', 'version', 'digest']) && digest.test(a!.digest)
function sameCancellation(sent:Pending, current:Pending | null) {
  return sent.step==='cancel' && current?.step==='cancel' && same(sent,current,['stamp','hash']) &&
    sameIdentifier(sent.key,current.key) && sameIdentifier(sent.requestId,current.requestId) &&
    sameIdentifier(sent.reservationId,current.reservationId) && sameIdentifier(sent.claimId,current.claimId) &&
    matchesReference(sent.releaseDecisionRef,current.releaseDecisionRef)
}
const units = (value: string) => {
  if (typeof value !== 'string' || !/^(0|[1-9]\d{0,12})(\.\d{1,8})?$/.test(value)) throw new Error('SCHEMA_INVALID')
  const [whole, fraction=''] = value.split('.')
  return BigInt(whole! + fraction.padEnd(8,'0'))
}
const quantity = (value: bigint) => (value / 100000000n).toString()+'.'+(value % 100000000n).toString().padStart(8,'0')
function normalizedSelection(s?: Data) {
  if(!s || !present(s,'kind') || !present(s,'quantity') || !['BACKED','UNBACKED'].includes(s.kind)) return
  const backed=s.kind==='BACKED', field=backed?'spans':'demandRanges'
  if(!Object.hasOwn(s,field) || Object.hasOwn(s,backed?'demandRanges':'spans') || !Array.isArray(s[field]) || !s[field].length) return
  let sum=0n
  const ranges=[]
  for(const x of s[field]) {
    if(!present(x,'from') || !present(x,'to') || (backed && (!present(x,'rootId') || !sameIdentifier(x.rootId,x.rootId))))return
    const from=units(x.from),to=units(x.to)
    if(to<=from)return
    sum+=to-from
    ranges.push([backed?x.rootId.toLowerCase():'UNBACKED',quantity(from),quantity(to)])
  }
  if(sum===units(s.quantity))return JSON.stringify([s.kind,quantity(sum),ranges.sort()])
}
export function matchesRelease(a:Data,b:Data) {
  if(!sameIdentifier(a?.reservationId,b?.reservationId) || !matchesReference(a?.releaseDecisionRef,b?.releaseDecisionRef))return false
  try {
    const original=normalizedSelection(a.selection)
    return !!original && original===normalizedSelection(b.selection)
  } catch { return false }
}
const samePlan = (a: Data | undefined, b: Data | undefined) =>
  same(a,b,['version','digest']) && digest.test(a!.digest) && sameIdentifier(a!.id,b!.id)
const sameIdentity = (a: Data | undefined,b: Data | undefined) =>
  same(a,b,['writeKind','businessSchema','businessDigest']) && a!.businessSchema === 'STK-ACTION-EFFECT-1' &&
  digest.test(a!.businessDigest) && same(a!.locator,b!.locator,['producer','executionKey']) && a!.locator.producer === 'WMS-RSV'

function restore(): Pending | null {
  const raw = sessionStorage.getItem(slot)
  if (!raw) return null
  try {
    const p = JSON.parse(raw)
    if (p.stamp !== identityStamp()) { sessionStorage.removeItem(slot); return null }
    if (sameIdentifier(p.key,p.key) && digest.test(p.hash) && ['register','draft','plan','prepare','commit','drain','expire','cancel'].includes(p.step)) return p
  } catch { /* 损坏的记录保留并阻止发起另一份写入。 */ }
  return {stamp:identityStamp(),step:'commit',key:'',hash:''}
}
function requireMatch(ok: unknown): asserts ok {
  if (!ok) throw new Error('RESULT_MISMATCH')
}
async function fingerprint(body: string) {
  const bytes = await crypto.subtle.digest('SHA-256',new TextEncoder().encode(body))
  return Array.from(new Uint8Array(bytes), x=>x.toString(16).padStart(2,'0')).join('')
}

export function useReservationDesk() {
  const form = reactive({owner:'',id:'',version:'',digest:'',producer:'',number:'',reason:'',quantity:'',approval:'',manual:''})
  const source = ref<Data>(), request = ref<Data>(), reservation = ref<Data>(), action = ref<Data>(), plan = ref<Data>()
  const prepared = ref<Data>(), result = ref<Data>(), error = ref(''), busy = ref(false)
  const rejected = ref<Data>()
  const decision=ref(''), context=ref<Data>(), drainResult=ref<Data>(), proof=ref<Data>()
  const ranges=ref<Array<{chosen:boolean; rootId?:string; from:string; to:string; left:string; right:string}>>([])
  let commitKey: ReturnType<typeof crypto.randomUUID> | undefined
  const pending = ref<Pending | null>(restore())
  const retry = ref<(() => Promise<void>)>()
  let epoch = 0, stamp = identityStamp(), alive = true
  const active = (n: number) => alive && n === epoch && stamp === identityStamp()
  function can(name:Capability) {
    const detail=reservation.value, current=prepared.value ?? action.value
    if(!detail || !Array.isArray(detail.allowedActions) || stamp!==identityStamp())return false
    if(current && (!sameIdentifier(detail.reservationId,current.reservationId) ||
      !sameIdentifier(detail.requestId,current.requestId) || current.claimId && !sameIdentifier(detail.claimId,current.claimId)))return false
    const matches=detail.allowedActions.filter((x:Data)=>x?.action===name)
    return matches.length===1 && matches[0].enabled===true && Array.isArray(matches[0].reasons) && !matches[0].reasons.length
  }
  function clearAction() {
    context.value = drainResult.value = proof.value = undefined
    ranges.value=[]; decision.value=''
    action.value = plan.value = prepared.value = undefined
    rejected.value = undefined; commitKey = undefined
    form.manual = form.approval = form.quantity = form.reason = ''
    retry.value = undefined
  }
  function reset() {
    if (pending.value) return
    epoch++; busy.value = false; error.value = ''
    clearAction()
    source.value = request.value = reservation.value = result.value = undefined
  }
  function changed() {
    const next = identityStamp()
    if (next === stamp) return
    stamp = next; pending.value = null; reset()
    for (const k of Object.keys(form) as (keyof typeof form)[]) form[k] = ''
    pending.value = restore()
  }
  function loseAccess() {
    reset()
    for(const k of Object.keys(form) as (keyof typeof form)[])form[k]=''
    error.value='NOT_VISIBLE'
  }
  function refused(event:Event) {
    const {command:p,cancellationCode}=(event as CustomEvent<WriteRefusal>).detail
    if(stamp!==identityStamp() || stamp!==p.stamp)return
    if(cancellationCode) {
      if(!sameCancellation(p,pending.value))return
      // 重开后可能已发起原键查询。迟到的未命中不能覆盖原写入的确定答复。
      epoch++
      finish(p)
      error.value=cancellationCode
      return
    }
    if(pending.value?.key!==p.key)return
    finish(p)
    loseAccess()
  }
  writeRefusals.addEventListener('denied',refused)
  window.addEventListener(AUTH_EVENT, changed)
  window.addEventListener('storage', changed)
  onBeforeUnmount(() => {
    alive = false; epoch++
    writeRefusals.removeEventListener('denied',refused)
    window.removeEventListener(AUTH_EVENT, changed)
    window.removeEventListener('storage', changed)
  })
  function reason(e: any) {
    const r = e?.response?.data
    return typeof r?.code === 'string' ? r.code : e?.response?.status === 404 ? 'NOT_VISIBLE' :
      e?.message === 'RESULT_MISMATCH' ? 'RESULT_MISMATCH' : 'RESULT_UNKNOWN'
  }
  async function read(task: () => Promise<Data>, apply: (x: Data) => void) {
    if (pending.value || busy.value) return
    const n = ++epoch
    busy.value = true; error.value = ''
    try {
      const x = await task()
      if (active(n)) apply(x)
    } catch (e) {
      if(active(n)) {
        if(reason(e)==='NOT_VISIBLE')loseAccess()
        else error.value=reason(e)
      }
    }
    finally { if (active(n)) busy.value = false }
  }
  function setRequest(x: Data) {
    requireMatch(sameIdentifier(x.requestId,x.requestId) && present(x.source,'producer') && present(x.source,'reservationRequestId'))
    request.value = x
  }
  function load() {
    reset()
    const ref = {owner:form.owner,id:form.id,version:form.version,digest:form.digest}
    if (!matchesReference(ref,ref)) { error.value = 'SCHEMA_INVALID'; return }
    return read(()=>api.send('source-requests/lookup',{sourceRequestRef:ref}),x=>{
      requireMatch(matchesReference(ref,x.reference) && x.request?.producer === ref.owner && present(x.request,'reservationRequestId'))
      source.value = x
    })
  }
  async function find() {
    reset()
    const input = { producer:form.producer, reservationRequestId:form.number }
    await read(()=>api.send('requests/lookup',input),x=>{
      requireMatch(same(x.source,input,['producer','reservationRequestId']))
      setRequest(x)
    })
    if (request.value?.reservationId) await refresh()
  }
  async function refresh() {
    if(pending.value || busy.value)return
    const id = result.value?.reservationId ?? request.value?.reservationId ?? prepared.value?.reservationId ?? action.value?.reservationId ?? reservation.value?.reservationId
    if (!sameIdentifier(id,id)) return
    const req = request.value?.requestId ?? result.value?.requestId ?? prepared.value?.requestId ?? action.value?.requestId ?? reservation.value?.requestId
    const claim=reservation.value?.claimId ?? action.value?.claimId ?? prepared.value?.claimId ?? result.value?.stockResult?.result?.claimId
    reservation.value = undefined
    await read(()=>api.get(id),x=>{
      requireMatch(sameIdentifier(x.reservationId,id) && sameIdentifier(req,x.requestId) &&
        sameIdentifier(x.claimId,claim ?? x.claimId) && present(x,'claimRevision') && x.amounts && x.current)
      reservation.value = x
      context.value=undefined
      ranges.value=(x.openDemand ?? []).map((m:Data)=>{
        const range=m.span ?? m.demand
        return {chosen:false,rootId:m.span?.rootId,from:range.from,to:range.to,left:range.from,right:range.to}
      })
    })
  }
  function rejectPlan(p: Pending) {
    clearAction()
    rejected.value = { actionId:p.actionId, requestId:p.requestId }
    error.value = 'CREATE_REJECTED_FINAL'
  }
  function rejectionMatches(p: Pending, identity: Data | undefined) {
    return p.step==='commit' && sameIdentifier(p.actionId,p.actionId) && sameIdentifier(p.requestId,p.requestId) &&
      sameIdentity(p.identity,identity) && identity?.writeKind==='CLAIM_CREATE' &&
      identity.locator.executionKey==='rsv-action/'+p.actionId
  }
  function accept(p: Pending, x: Data) {
    if (p.step==='drain') {
      requireMatch(sameIdentifier(p.actionId,x.actionId) && sameIdentifier(p.claimId,x.claimId) &&
        sameIdentifier(x.id,x.id) && present(x,'gateRevision') && Array.isArray(x.pendingUseKeys) &&
        ['UNKNOWN','COMPLETE'].includes(x.coverage?.state))
      drainResult.value=x;proof.value=plan.value=prepared.value=undefined;commitKey=undefined
    } else if(p.step==='expire' || p.step==='cancel') {
      requireMatch(sameIdentifier(p.reservationId,x.reservationId) && sameIdentifier(p.claimId,x.claimId) &&
        sameIdentifier(x.id,x.id) && present(x,'revision') && x.kind===(p.step==='expire'?'EXPIRY_DISPOSITION':'BLOCK_NEW_USE') &&
        (p.step==='expire' || matchesReference(p.releaseDecisionRef,x.basis)))
      clearAction()
    } else if (p.step === 'register') {
      requireMatch(matchesReference(p.sourceRef,x.sourceRef) && same(p,x.source,['producer','reservationRequestId']))
      setRequest(x)
    } else if (p.step === 'draft') {
      requireMatch(sameIdentifier(p.requestId,x.requestId) && sameIdentifier(x.actionId,x.actionId) && same(p,x,['kind']))
      if (p.successorOf) requireMatch(sameIdentifier(p.successorOf,x.successorOf) &&
        !sameIdentifier(p.successorOf,x.actionId) && x.state==='DRAFT')
      rejected.value=undefined; commitKey=undefined
      action.value = x; plan.value = prepared.value = undefined
    } else if (p.step === 'plan') {
      requireMatch(sameIdentifier(p.actionId,x.actionId) && sameIdentifier(p.requestId,x.requestId) && same(p,x,['kind']) &&
        samePlan(x.planRef,x.planRef) && Array.isArray(x.candidates) && Array.isArray(x.selectedSpans))
      plan.value = x; prepared.value = undefined; form.approval = ''
    } else if (p.step === 'prepare') {
      requireMatch(sameIdentifier(p.actionId,x.actionId) && sameIdentifier(p.requestId,x.requestId) &&
        samePlan(p.planRef,x.selectedPlanRef) && samePlan(x.stockPreparation?.intentRef,x.nextCommand?.body?.intentRef) &&
        x.nextCommand.method === 'POST' && x.nextCommand.path === '/api/wms/reservations/v1/actions/'+p.actionId+'/commit' &&
        sameIdentity(x.identity,x.stockPreparation.identity) && x.identity.locator.executionKey === 'rsv-action/'+p.actionId &&
        present(x.nextCommand.body,'reason') && x.simulation === false)
      prepared.value = x; commitKey=undefined
    } else if (x.status==='REJECTED_FINAL') {
      requireMatch(rejectionMatches(p,x.identity) && sameIdentifier(p.actionId,x.actionId) &&
        sameIdentifier(p.requestId,x.requestId) && x.resultCode==='POOL_STALE' &&
        x.commitKnowledge==='NO_NEW_EFFECT' && x.stockOperationId===null && x.stockResult===null &&
        x.rsvReceipt?.owner==='WMS-RSV' && present(x.rsvReceipt,'id') && present(x.rsvReceipt,'version') &&
        x.simulation===false)
      rejectPlan(p)
    } else {
      requireMatch(sameIdentifier(p.actionId,x.actionId) && sameIdentifier(p.requestId,x.requestId) &&
        sameIdentity(p.identity,x.identity) && x.status === 'SUCCEEDED' && x.commitKnowledge === 'COMMITTED' &&
        sameIdentifier(x.stockOperationId,x.stockResult?.operationId) && sameIdentifier(x.reservationId,x.reservationId) &&
        x.stockResult?.status === 'SUCCEEDED' && x.rsvReceipt?.owner === 'WMS-RSV' &&
        present(x.rsvReceipt,'id') && present(x.rsvReceipt,'version') && x.simulation === false)
      clearAction(); result.value = x
    }
  }

  function finish(p: Pending) {
    if (restore()?.key === p.key) sessionStorage.removeItem(slot)
    pending.value = null; busy.value = false; retry.value = undefined
  }
  async function verifyRelease(p:Pending,x:Data) {
    if(p.kind!=='RELEASE_CLAIM' || p.step==='drain')return
    requireMatch(x)
    const value=p.step==='commit'?x.releaseOutcome:p.step==='draft'?x.draftInput:x
    requireMatch(value && sameIdentifier(p.reservationId,x.reservationId) &&
      matchesReference(p.releaseDecisionRef,value.releaseDecisionRef))
    const normalized=normalizedSelection(p.step==='draft' || p.step==='commit'?value.selection:value.releaseSelection)
    requireMatch(normalized && p.selectionHash===await fingerprint(normalized))
    if(p.step==='prepare' || p.step==='commit')requireMatch(p.proofRef?.owner==='WMS-RSV' &&
      matchesReference(p.proofRef,value.noFurtherUseRef) && sameIdentifier(p.proofRef.id,p.proofRef.id) &&
      x.identity?.writeKind==='CLAIM_RELEASE' && x.identity.locator?.executionKey==='rsv-action/'+p.actionId)
    if(p.step==='prepare') {
      const stock=x.stockPreparation, input=stock?.input
      requireMatch(x.revision==='3' && x.kind===p.kind && x.sourceActionRef?.owner==='WMS-RSV' &&
        sameIdentifier(x.sourceActionRef.id,p.actionId) && x.sourceActionRef.version==='1' &&
        matchesReference(x.sourceActionRef,stock?.authorityRef) && matchesReference(x.sourceActionRef,input?.sourceActionRef) &&
        stock.intentRef?.version==='1' && sameIdentifier(p.claimId,p.claimId) &&
        stock.inputKind==='CLAIM_RELEASE' && stock.targetKey==='claim/'+p.claimId && stock.simulation===false &&
        stock.canSubmit===true && stock.coverage?.state==='COMPLETE' &&
        Array.isArray(stock.blockingReasons) && !stock.blockingReasons.length && Array.isArray(x.blockingReasons) && !x.blockingReasons.length &&
        same(input,value.releaseSelection,['quantity']) && Array.isArray(input.spans) &&
        (value.releaseSelection.kind==='UNBACKED' ? !input.spans.length :
          normalizedSelection({kind:'BACKED',quantity:input.quantity,spans:input.spans})===normalized))
    }
    if(p.step==='commit') {
      const stock=x.stockResult, receipt=stock?.result?.receipt
      requireMatch(x.actionRevision==='4' && value.fenceState==='RELEASED' && x.rsvReceipt?.version==='1' &&
        sameIdentifier(x.rsvReceipt.id,x.rsvReceipt.id) && value.stockReceipt?.owner==='STOCK' &&
        value.stockReceipt.version==='1' && sameIdentifier(value.stockReceipt.id,x.stockOperationId) &&
        sameIdentifier(value.stockEvent,x.stockOperationId) && sameIdentifier(receipt?.id,x.stockOperationId) &&
        same(receipt,value.stockReceipt,['owner','version']) && sameIdentifier(stock.result.claimId,p.claimId) &&
        stock.result.semanticDigest===p.identity?.businessDigest && stock.commitKnowledge==='COMMITTED' &&
        stock.currentReadPermission===true && stock.simulation===false &&
        same(stock.locator,p.identity?.locator,['producer','executionKey']) && sameIdentifier(stock.locator.commandKey,stock.locator.commandKey))
    }
  }

  // 同一决定可以有多个客户端草案键。只接受原动作的实际阶段，并复用正常准备、提交的回执校验。
  async function responseFor(p:Pending,x:Data):Promise<[Pending,Data]> {
    await verifyRelease(p,x)
    if(p.kind!=='RELEASE_CLAIM' || p.step!=='draft')return [p,x]
    const draft=x.draftInput
    requireMatch(sameIdentifier(x.requestId,p.requestId) && sameIdentifier(x.claimId,p.claimId) &&
      sameIdentifier(x.actionId,x.actionId) && (!p.actionId || sameIdentifier(p.actionId,x.actionId)) &&
      x.kind===p.kind && x.simulation===false && draft.kind===p.kind && sameIdentifier(draft.reservationId,p.reservationId) &&
      present(draft,'reason') && p.reasonHash===await fingerprint(draft.reason))
    if(x.state==='DRAFT') {
      requireMatch(x.revision==='1' && x.identity===null && x.selectedPlanRef===null && x.sourceActionRef===null &&
        x.originalResult==null && x.originalPreparation==null)
      return [p,x]
    }
    const prepared=x.state==='PREPARED' && x.revision==='3'
    requireMatch(prepared || x.state==='SUCCEEDED' && x.revision==='4')
    const original=prepared?x.originalPreparation:x.originalResult
    requireMatch(original && (prepared?x.originalResult:x.originalPreparation)==null &&
      sameIdentity(x.identity,original.identity) && x.identity.locator.executionKey==='rsv-action/'+x.actionId &&
      samePlan(x.selectedPlanRef,x.selectedPlanRef) && x.selectedPlanRef.version==='1' &&
      matchesReference(x.sourceActionRef,x.sourceActionRef) && x.sourceActionRef.owner==='WMS-RSV' &&
      sameIdentifier(x.sourceActionRef.id,x.actionId) && x.sourceActionRef.version==='1')
    if(prepared)requireMatch(matchesReference(x.sourceActionRef,original.sourceActionRef))
    const originalIntent:Pending={...p,step:prepared?'prepare':'commit',actionId:x.actionId,identity:x.identity,
      planRef:x.selectedPlanRef,proofRef:x.noFurtherUseRef}
    await verifyRelease(originalIntent,original)
    return [originalIntent,prepared?{...original,claimId:p.claimId}:original]
  }
  async function send(step: Step,path: string,body: Data,extra: Partial<Pending>,key=crypto.randomUUID()) {
    if (busy.value || pending.value) return
    const required=capability(step,extra.kind)
    if(required && !can(required))return
    const n=++epoch, raw=JSON.stringify(body)
    busy.value=true; error.value=''; retry.value=undefined
    let sending: Pending | undefined
    try {
      const hash=await fingerprint(raw)
      if (!active(n)) return
      const p: Pending={stamp,key,step,hash,...extra}
      if(p.kind==='RELEASE_CLAIM') {
        const intent=step==='draft'?body:action.value?.draftInput ?? prepared.value
        const selected=normalizedSelection(intent?.selection ?? intent?.releaseSelection)
        requireMatch(selected && matchesReference(intent?.releaseDecisionRef,intent?.releaseDecisionRef))
        p.claimId=reservation.value?.claimId
        if(p.step==='draft')p.reasonHash=await fingerprint(body.reason)
        p.selectionHash=await fingerprint(selected)
        if(!active(n))return
        p.releaseDecisionRef=intent!.releaseDecisionRef
        p.reservationId=intent!.reservationId ?? action.value?.reservationId
        p.proofRef=plan.value?.noFurtherUseRef ?? prepared.value?.noFurtherUseRef
      }
      // 只保存查回定位与摘要。敏感正文留在内存，发送前必须能持久化 UNKNOWN。
      sessionStorage.setItem(slot,JSON.stringify(p))
      pending.value=p; sending=p
      const x=await api.send(path,JSON.parse(raw),key)
      const [resolved,value]=await responseFor(p,x)
      if (!active(n) || pending.value?.key!==key) return
      accept(resolved,value)
      finish(p)
      if ((resolved.step==='commit' && !rejected.value) || step==='expire' || step==='cancel' ||
        step==='draft' && resolved.step==='prepare') await refresh()
    } catch(e: any) {
      const problem=e?.response?.data
      // 仅原写请求的标准隐藏拒绝表示本次未写入。查询 404、网关错误和丢回包均不解除 UNKNOWN。
      if(required && sending && e?.response?.status===404 && problem?.code===404 &&
        problem.message==='RESOURCE_NOT_FOUND' && problem.commitKnowledge==null && stamp===identityStamp() &&
        pending.value?.key===key && restore()?.key===key) {
        sessionStorage.removeItem(slot)
        writeRefusals.dispatchEvent(new CustomEvent<WriteRefusal>('denied',{detail:{command:pending.value}}))
        return
      }
      // 只转交原取消写入的业务拒绝。可重试回滚、已落决定和未决仍走各自的恢复路径。
      if(!alive && sending?.step==='cancel' && sending.stamp===identityStamp() &&
        e?.response?.status===409 && problem?.commitKnowledge==='NO_NEW_EFFECT' &&
        problem.recovery?.action==='CHECK_INPUT' && problem.recovery.canRetrySameCommand===false &&
        present(problem,'code') && problem.code!=='TECHNICAL_RETRY' && problem.code!=='RESULT_UNKNOWN' &&
        sameCancellation(sending,restore())) {
        sessionStorage.removeItem(slot)
        writeRefusals.dispatchEvent(new CustomEvent<WriteRefusal>('denied',{
          detail:{command:sending,cancellationCode:problem.code}
        }))
        return
      }
      if(!active(n))return
      const code=reason(e)
      if(!sending) { error.value='STORAGE_UNAVAILABLE'; return }
      if(problem?.recovery?.action==='CREATE_SUCCESSOR') {
        const p=pending.value
        if(!p || p.key!==key || e.response.status!==409 || code!=='POOL_STALE' ||
          problem.commitKnowledge!=='NO_NEW_EFFECT' || !rejectionMatches(p,problem.identity)) {
          error.value='RESULT_MISMATCH'; return
        }
        rejectPlan(p); finish(p); return
      }
      if (problem?.commitKnowledge==='NO_NEW_EFFECT' && pending.value?.key===key) {
        finish(pending.value)
        if(code==='TECHNICAL_RETRY') retry.value=()=>send(step,path,JSON.parse(raw),extra,key)
      }
      error.value=code
      if(code==='ROUTE_POLICY_UNAVAILABLE' && !pending.value && reservation.value) {
        await refresh()
      }
    } finally { if(active(n))busy.value=false }
  }

  async function recover() {
    const p=pending.value
    if(!p || busy.value || !p.key) return
    const n=++epoch
    busy.value=true; error.value=''
    try {
      let data: Data
      if(p.step==='drain' || p.step==='cancel' || p.step==='expire') data=await api.send('operations/original',{commandKey:p.key})
      else if(p.step==='register') data=await api.send('requests/lookup',{producer:p.producer,reservationRequestId:p.reservationRequestId})
      else if(p.step==='draft') data=await api.send('action-drafts/lookup',{clientActionKey:p.clientActionKey,targetRequestId:p.requestId})
      else if(p.step==='commit') {
        const lookup=await api.send('operations/lookup',{identity:p.identity,commandKey:p.key})
        if(lookup.lookupStatus!=='FOUND') throw new Error('RESULT_UNKNOWN')
        data=lookup.result
      } else {
        requireMatch(sameIdentifier(p.actionId,p.actionId))
        data=await api.send('actions/'+p.actionId+'/recover',{step:'LOOKUP_ORIGINAL',expectedActionRevision:'1',reason:'查询原操作'},p.key)
      }
      const [resolved,value]=await responseFor(p,data)
      if(!active(n) || pending.value?.key!==p.key) return
      accept(resolved,value); finish(p)
      if(p.step==='expire' || p.step==='cancel') {
        reservation.value={reservationId:p.reservationId,requestId:p.requestId}
        await refresh()
        return
      }
      if(resolved.step==='commit' && !rejected.value) { await refresh(); return }
      else if(p.step==='plan' || p.step==='prepare' || p.step==='drain') {
        await read(()=>api.get('actions/'+p.actionId),x=>{
          requireMatch(sameIdentifier(x.actionId,p.actionId) && sameIdentifier(x.requestId,p.requestId) &&
            (p.step!=='drain' || x.kind==='RELEASE_CLAIM' && sameIdentifier(x.reservationId,p.reservationId)))
          action.value=x
        })
      }
      if(p.step!=='commit' && (action.value?.reservationId || prepared.value?.reservationId)) await refresh()
    } catch(e) { if(active(n))error.value=reason(e) }
    finally { if(active(n))busy.value=false }
  }
  function register() {
    const s=source.value!
    return send('register','requests',{sourceRequestRef:s.reference,clientRegistrationKey:crypto.randomUUID()},
      {sourceRef:s.reference,producer:s.request.producer,reservationRequestId:s.request.reservationRequestId})
  }
  function draft(kind: string) {
    const clientActionKey=crypto.randomUUID(), requestId=rejected.value?.requestId ?? request.value?.requestId ?? reservation.value?.requestId
    const target=kind==='CREATE_CLAIM'?{requestId}:{reservationId:reservation.value?.reservationId,quantity:form.quantity}
    return send('draft','action-drafts',{kind,...target,clientActionKey,reason:form.reason},
      {requestId,clientActionKey,kind,successorOf:rejected.value?.actionId})
  }
  function choose() {
    const a=action.value!
    if(a.kind==='RELEASE_CLAIM' && (a.state!=='DRAFT' || !proof.value || !can('RELEASE_PLAN')))return
    let manualSelection=null
    try { if(form.manual.trim()) manualSelection=JSON.parse(form.manual) }
    catch { error.value='SCHEMA_INVALID'; return }
    return send('plan','actions/'+a.actionId+'/plans',{clientPlanKey:crypto.randomUUID(),expectedActionRevision:a.revision,
      expectedClaimRevision:a.kind==='CREATE_CLAIM'?null:reservation.value?.claimRevision,policyRef:null,manualSelection},
      {requestId:a.requestId,actionId:a.actionId,kind:a.kind})
  }
  function prepare() {
    const a=action.value!, planRef=plan.value!.planRef
    if(a.kind==='RELEASE_CLAIM' && (a.state!=='DRAFT' || !can('RELEASE_PREPARE')))return
    let manualSelectionApproval=null
    try { if(form.approval.trim()) manualSelectionApproval=JSON.parse(form.approval) }
    catch { error.value='SCHEMA_INVALID'; return }
    return send('prepare','actions/'+a.actionId+'/preparations',{planRef,expectedActionRevision:a.revision,
      manualSelectionApproval,reason:a.draftInput.reason},{requestId:a.requestId,actionId:a.actionId,planRef,kind:a.kind})
  }
  function commit() {
    const p=prepared.value!
    if(p.kind==='RELEASE_CLAIM' && !can('RELEASE_COMMIT'))return
    commitKey ??= crypto.randomUUID()
    return send('commit','actions/'+p.actionId+'/commit',p.nextCommand.body,
      {requestId:p.requestId,actionId:p.actionId,identity:p.identity,kind:p.kind},commitKey)
  }
  function edit() {
    if(pending.value)return
    epoch++;busy.value=false;retry.value=undefined;error.value='';commitKey=undefined
  }
  function editRange() { edit();context.value=undefined }
  function editManual() { edit();plan.value=undefined;form.approval='' }
  function releaseInput() {
    const v=reservation.value!, ref=JSON.parse(decision.value)
    requireMatch(matchesReference(ref,ref) && ref.owner===v.source?.demandRef?.owner)
    const chosen=ranges.value.filter(x=>x.chosen), backed=!!chosen[0]?.rootId
    requireMatch(chosen.length && chosen.every(x=>!!x.rootId===backed && units(x.from)>=units(x.left) &&
      units(x.from)<units(x.to) && units(x.to)<=units(x.right)))
    const total=chosen.reduce((q,x)=>q+units(x.to)-units(x.from),0n)
    const intervals=chosen.map(x=>({...(backed?{rootId:x.rootId}:{}),from:quantity(units(x.from)),to:quantity(units(x.to))}))
    const selection={kind:backed?'BACKED':'UNBACKED',quantity:quantity(total),[backed?'spans':'demandRanges']:intervals}
    requireMatch(normalizedSelection(selection))
    return {reservationId:v.reservationId,releaseDecisionRef:ref,selection}
  }
  function inspect() {
    if(!can('RELEASE_PLAN'))return
    editRange()
    try {
      const x=releaseInput(), v=reservation.value!
      return read(()=>api.send(x.reservationId+'/release-context',{selection:x.selection,releaseDecisionRef:x.releaseDecisionRef}),data=>{
        requireMatch(matchesRelease(x,data) && sameIdentifier(v.claimId,data.claimId) && same(v,data,['claimRevision']) &&
          Array.isArray(data.uses) && typeof data.complete==='boolean')
        context.value=data
      })
    } catch { error.value='SCHEMA_INVALID' }
  }
  function release() {
    if(!can('RELEASE_PLAN'))return
    const v=reservation.value!
    try {
      const input=releaseInput(), clientActionKey=crypto.randomUUID()
      requireMatch(context.value && matchesRelease(input,context.value))
      return send('draft','action-drafts',{kind:'RELEASE_CLAIM',...input,clientActionKey,reason:form.reason},
        {requestId:v.requestId,clientActionKey,kind:'RELEASE_CLAIM'})
    } catch { error.value='SCHEMA_INVALID' }
  }
  function stop(expiry:boolean) {
    if(!can(expiry?'EXPIRE':'CANCEL'))return
    const v=reservation.value!
    try {
      const x=expiry?undefined:releaseInput()
      const body=x?{changeRef:x.releaseDecisionRef,selection:x.selection,reason:form.reason}:{reason:form.reason}
      return send(expiry?'expire':'cancel',v.reservationId+(expiry?'/expiry-dispositions':'/cancellations'),body,
        {requestId:v.requestId,reservationId:v.reservationId,claimId:v.claimId,releaseDecisionRef:x?.releaseDecisionRef})
    } catch { error.value='SCHEMA_INVALID' }
  }
  function drain() {
    const a=action.value!
    if(!can('DRAIN') || a.state!=='DRAFT' || a.revision!=='1')return
    proof.value=plan.value=undefined;commitKey=undefined
    return send('drain','actions/'+a.actionId+'/use-drain',{expectedActionRevision:a.revision,reason:a.draftInput.reason},
      {requestId:a.requestId,actionId:a.actionId,claimId:reservation.value?.claimId,reservationId:a.reservationId})
  }
  function checkProof() {
    if(!can('RELEASE_PLAN'))return
    const a=action.value!, gate=drainResult.value!
    proof.value=undefined
    return read(()=>api.get('actions/'+a.actionId+'/no-further-use'),x=>{
      requireMatch(x.schema==='RSV-NO-FURTHER-USE-1' && sameIdentifier(a.actionId,x.releaseActionId) &&
        sameIdentifier(gate.claimId,x.claimId) && same(gate,x,['gateRevision']) && Array.isArray(x.pendingUseKeys) &&
        matchesRelease({...a.draftInput,reservationId:a.reservationId},
          {reservationId:a.reservationId,selection:x.selection,releaseDecisionRef:x.authorityRef}))
      if(x.complete!==true || x.pendingUseKeys.length){error.value='USE_OUTCOME_UNKNOWN';return}
      proof.value=x
    })
  }
  return reactive({form,source,request,reservation,action,plan,prepared,result,rejected,error,busy,pending,retry,
    decision,ranges,context,drainResult,proof,can,inspect,release,stop,drain,checkProof,editRange,editManual,
    load,find,register,draft,choose,prepare,commit,refresh,recover,reset,edit})
}
