import { onBeforeUnmount, reactive, ref } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { reservationApi as api } from '@/api/wms/reservations'

type Data = Record<string, any>
type Step = 'register' | 'draft' | 'plan' | 'prepare' | 'commit'
type Pending = {
  stamp: string; step: Step; key: string; hash: string; actionId?: string; requestId?: string
  producer?: string; reservationRequestId?: string; clientActionKey?: string; identity?: Data
  sourceRef?: Data; planRef?: Data; kind?: string; successorOf?: string
}
const slot = 'cp6.rsv.unknown.v1'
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
    if (sameIdentifier(p.key,p.key) && digest.test(p.hash) && ['register','draft','plan','prepare','commit'].includes(p.step)) return p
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
  let commitKey: ReturnType<typeof crypto.randomUUID> | undefined
  const pending = ref<Pending | null>(restore())
  const retry = ref<(() => Promise<void>)>()
  let epoch = 0, stamp = identityStamp(), alive = true
  const active = (n: number) => alive && n === epoch && stamp === identityStamp()
  function clearAction() {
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
  window.addEventListener(AUTH_EVENT, changed)
  window.addEventListener('storage', changed)
  onBeforeUnmount(() => {
    alive = false; epoch++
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
    } catch (e) { if (active(n)) error.value = reason(e) }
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
    const id = result.value?.reservationId ?? request.value?.reservationId ?? prepared.value?.reservationId ?? action.value?.reservationId
    if (!sameIdentifier(id,id)) return
    const req = request.value?.requestId ?? result.value?.requestId ?? prepared.value?.requestId ?? action.value?.requestId
    reservation.value = undefined
    await read(()=>api.get(id),x=>{
      requireMatch(sameIdentifier(x.reservationId,id) && sameIdentifier(req,x.requestId) &&
        sameIdentifier(x.claimId,x.claimId) && present(x,'claimRevision') && x.amounts && x.current)
      reservation.value = x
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
    if (p.step === 'register') {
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
  async function send(step: Step,path: string,body: Data,extra: Partial<Pending>,key=crypto.randomUUID()) {
    if (busy.value || pending.value) return
    const n=++epoch, raw=JSON.stringify(body)
    busy.value=true; error.value=''; retry.value=undefined
    let sending = false
    try {
      const hash=await fingerprint(raw)
      if (!active(n)) return
      const p: Pending={stamp,key,step,hash,...extra}
      // 只保存查回定位与摘要。敏感正文留在内存，发送前必须能持久化 UNKNOWN。
      sessionStorage.setItem(slot,JSON.stringify(p))
      pending.value=p; sending=true
      const x=await api.send(path,JSON.parse(raw),key)
      if (!active(n) || pending.value?.key!==key) return
      accept(p,x)
      finish(p)
      if (step==='commit' && !rejected.value) await refresh()
    } catch(e: any) {
      if(!active(n))return
      const code=reason(e)
      if(!sending) { error.value='STORAGE_UNAVAILABLE'; return }
      const problem=e?.response?.data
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
      if(p.step==='register') data=await api.send('requests/lookup',{producer:p.producer,reservationRequestId:p.reservationRequestId})
      else if(p.step==='draft') data=await api.send('action-drafts/lookup',{clientActionKey:p.clientActionKey,targetRequestId:p.requestId})
      else if(p.step==='commit') {
        const lookup=await api.send('operations/lookup',{identity:p.identity,commandKey:p.key})
        if(lookup.lookupStatus!=='FOUND') throw new Error('RESULT_UNKNOWN')
        data=lookup.result
      } else {
        requireMatch(sameIdentifier(p.actionId,p.actionId))
        data=await api.send('actions/'+p.actionId+'/recover',{step:'LOOKUP_ORIGINAL',expectedActionRevision:'1',reason:'查询原操作'},p.key)
      }
      if(!active(n) || pending.value?.key!==p.key) return
      accept(p,data); finish(p)
      if(p.step==='commit' && !rejected.value) await refresh()
      else if(p.step==='plan' || p.step==='prepare') {
        await read(()=>api.get('actions/'+p.actionId),x=>{
          requireMatch(sameIdentifier(x.actionId,p.actionId) && sameIdentifier(x.requestId,p.requestId))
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
    let manualSelection=null
    try { if(form.manual.trim()) manualSelection=JSON.parse(form.manual) }
    catch { error.value='SCHEMA_INVALID'; return }
    return send('plan','actions/'+a.actionId+'/plans',{clientPlanKey:crypto.randomUUID(),expectedActionRevision:a.revision,
      expectedClaimRevision:a.kind==='CREATE_CLAIM'?null:reservation.value?.claimRevision,policyRef:null,manualSelection},
      {requestId:a.requestId,actionId:a.actionId,kind:a.kind})
  }
  function prepare() {
    const a=action.value!, planRef=plan.value!.planRef
    let manualSelectionApproval=null
    try { if(form.approval.trim()) manualSelectionApproval=JSON.parse(form.approval) }
    catch { error.value='SCHEMA_INVALID'; return }
    return send('prepare','actions/'+a.actionId+'/preparations',{planRef,expectedActionRevision:a.revision,
      manualSelectionApproval,reason:a.draftInput.reason},{requestId:a.requestId,actionId:a.actionId,planRef})
  }
  function commit() {
    const p=prepared.value!
    commitKey ??= crypto.randomUUID()
    return send('commit','actions/'+p.actionId+'/commit',p.nextCommand.body,
      {requestId:p.requestId,actionId:p.actionId,identity:p.identity},commitKey)
  }
  function edit() { if (!pending.value) {retry.value=undefined; error.value=''} }
  return reactive({form,source,request,reservation,action,plan,prepared,result,rejected,error,busy,pending,retry,
    load,find,register,draft,choose,prepare,commit,refresh,recover,reset,edit})
}
