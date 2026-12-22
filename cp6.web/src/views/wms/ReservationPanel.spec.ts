import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { webcrypto } from 'node:crypto'
import { AUTH_EVENT } from '@/auth/identity'
import ReservationPanel from './ReservationPanel.vue'
import { matchesReference, matchesRelease, sameIdentifier } from './reservationDesk'

const api = vi.hoisted(() => ({ send: vi.fn(), get: vi.fn() }))
vi.mock('@/api/wms/reservations', () => ({ reservationApi: api }))
const proof = { owner: 'SALES', id: 'H17', version: '1', digest: 'a'.repeat(64) }
const requestId = 'aa000000-0000-4000-8000-000000000009'
const source = { producer: 'SALES', reservationRequestId: 'R-01', mode: 'BACKED_ONLY', requestedBaseQuantity: '30' }
const original = { requestId, source, sourceRef: proof, state: 'REGISTERED', reservationId: null }
let view: ReturnType<typeof mount>
function render() {
  view = mount(ReservationPanel, { attachTo:document.body, global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN' })] } })
}
async function loadSource() {
  for (const [key, value] of Object.entries(proof)) await view.get('[data-field="'+key+'"]').setValue(value)
  api.send.mockResolvedValueOnce({ reference: proof, request: source, canRegister: true })
  await view.get('[data-op="source"]').trigger('click')
  await flushPromises()
}
beforeEach(() => { vi.stubGlobal('crypto',webcrypto); sessionStorage.clear(); vi.resetAllMocks(); render() })
afterEach(() => { view.unmount(); sessionStorage.clear(); vi.unstubAllGlobals() })

describe('预留工作区', () => {
  const releaseId='65000000-0000-4000-8000-000000000032'
  const claimId='66000000-0000-4000-8000-000000000032'
  const releaseRef={...proof,id:'Only-10'}
  const rootId='a2000000-0000-4000-8000-000000000032'
  const span={rootId,from:'0.00000000',to:'10.00000000'}
  const selection={kind:'BACKED',quantity:'10.00000000',spans:[span]}
  const capabilities=(...names:string[])=>names.map(action=>({action,enabled:true,reasons:[]}))
  const detail={reservationId:releaseId,claimId,requestId,claimRevision:'1',source:{demandRef:proof},
    allowedActions:capabilities('CANCEL','RELEASE_PLAN','DRAIN','RELEASE_PREPARE','RELEASE_COMMIT'),
    current:{evaluatedAction:'ALLOCATE',validity:'RESTRICTED',reasonCodes:['ROUTE_POLICY_EXPIRED']},
    openDemand:[{demand:{from:'0',to:'15'},span:{...span,to:'15'}}],bindings:[],amounts:{openBacked:'30'}}
  async function openDetail(value:object=detail) {
    const controls=view.findAll('details input')
    await controls[0]!.setValue(source.producer)
    await controls[1]!.setValue(source.reservationRequestId)
    api.send.mockResolvedValueOnce({...original,reservationId:releaseId})
    api.get.mockResolvedValueOnce(value)
    await view.get('details button').trigger('click')
    await flushPromises()
    await view.get('[data-field="reason"]').setValue('仅处置十件')
  }
  async function disposition(value:object=detail) {
    await openDetail(value)
    await view.get('[data-field="decision"]').setValue(JSON.stringify(releaseRef))
    await view.get('[data-op="range"]').setValue(true)
    await view.get('[data-field="range-to"]').setValue('10')
    api.send.mockResolvedValueOnce({reservationId:releaseId,claimId,claimRevision:'1',selection,releaseDecisionRef:releaseRef,
      uses:[],complete:true})
    await view.get('[data-op="context"]').trigger('click')
    await flushPromises()
  }
  it('缺字段、空值、错误 Owner 和非有限数均不得匹配释放原件',()=>{
    const valid={selection,releaseDecisionRef:releaseRef,reservationId:releaseId}
    expect(matchesRelease(valid,valid)).toBe(true)
    for(const value of [null,undefined,'',NaN,Infinity]) {
      const broken={...valid,releaseDecisionRef:{...releaseRef,version:value}}
      expect(matchesRelease(broken,broken)).toBe(false)
      expect(matchesRelease(valid,broken)).toBe(false)
      const missing={...valid,selection:{...selection,spans:[{...span,rootId:value}]}}
      expect(matchesRelease(missing,missing)).toBe(false)
    }
    expect(matchesRelease({},{ })).toBe(false)
    expect(matchesRelease(valid,{...valid,releaseDecisionRef:{...releaseRef,owner:'OUT'}})).toBe(false)
    expect(matchesRelease(valid,{...valid,selection:{...selection,spans:[{...span,rootId:rootId.toUpperCase()}]}})).toBe(true)
  })
  it('路线过期可处置，围栏在途重挂载只查原键，未知不能生成释放计划',async ()=>{
    await disposition()
    api.send.mockImplementationOnce(async (_,body)=>({...releaseDraft,draftInput:body}))
    await view.get('[data-op="release"]').trigger('click')
    await vi.waitFor(()=>expect(view.find('[data-op="drain"]').exists()).toBe(true))
    api.send.mockReturnValueOnce(new Promise(()=>{}))
    await view.get('[data-op="drain"]').trigger('click')
    await vi.waitFor(()=>expect(api.send.mock.calls.at(-1)?.[0]).toContain('use-drain'))
    const key=api.send.mock.calls.at(-1)?.[2]
    view.unmount();render()
    expect(view.find('[data-op="drain"]').exists()).toBe(false)
    api.send.mockResolvedValueOnce({actionId,claimId,id:crypto.randomUUID(),gateRevision:'1',uses:[],
      pendingUseKeys:['原发运'],coverage:{state:'UNKNOWN'}})
    api.get.mockResolvedValueOnce(releaseDraft).mockResolvedValueOnce(detail)
    await view.get('[data-op="recover"]').trigger('click')
    await flushPromises()
    expect(api.send.mock.calls.at(-1)).toEqual(['operations/original',{commandKey:key}])
    expect(view.text()).toContain('原发运')
    expect(view.get('[data-op="plan"]').attributes('disabled')).toBeDefined()
    expect(api.send.mock.calls.filter(x=>x[0].endsWith('use-drain'))).toHaveLength(1)
  })
  it('已确认回滚同键重试，编辑区间后作废核对与重试键',async ()=>{
    await disposition()
    const rollback={response:{status:503,data:{commitKnowledge:'NO_NEW_EFFECT',code:'TECHNICAL_RETRY'}}}
    api.send.mockRejectedValueOnce(rollback)
    await view.get('[data-op="release"]').trigger('click')
    await vi.waitFor(()=>expect(view.find('[data-op="retry"]').exists()).toBe(true))
    const first=api.send.mock.calls.at(-1)
    api.send.mockRejectedValueOnce(rollback)
    await view.get('[data-op="retry"]').trigger('click')
    await vi.waitFor(()=>expect(api.send.mock.calls.filter(x=>x[0]==='action-drafts')).toHaveLength(2))
    expect(api.send.mock.calls.at(-1)).toEqual(first)
    await view.get('[data-field="range-to"]').setValue('8')
    expect(view.find('[data-op="retry"]').exists()).toBe(false)
    expect(view.find('[data-op="release"]').exists()).toBe(false)
  })
  it.each([['RESTRICTED','ROUTE_POLICY_EXPIRED'],['UNKNOWN','ROUTE_POLICY_UNAVAILABLE']])(
    '路由不可用时保留待分配量但禁用新分配 %s',async (validity,code)=>{
      const reservationId=crypto.randomUUID()
      const controls=view.findAll('details input')
      await controls[0]!.setValue(source.producer)
      await controls[1]!.setValue(source.reservationRequestId)
      api.send.mockResolvedValueOnce({...original,reservationId})
      api.get.mockResolvedValueOnce({reservationId,requestId,claimId:crypto.randomUUID(),claimRevision:'1',
        current:{evaluatedAction:'ALLOCATE',validity,reasonCodes:[code]},bindings:[],
        amounts:{reservedUnallocated:'30.00000000',openBacked:'30.00000000'}})
      await view.get('details button').trigger('click')
      await flushPromises()
      await view.get('[data-field="reason"]').setValue('复验')
      await view.get('input[inputmode="decimal"]').setValue('30')
      expect(view.text()).toContain(code)
      expect(view.text()).toContain('待分配30')
      expect(view.get('[data-op="allocate"]').attributes('disabled')).toBeDefined()
      expect(api.send).toHaveBeenCalledTimes(1)
    })

  const actionId='bb000000-0000-4000-8000-000000000001'
  const draftInput={kind:'RELEASE_CLAIM',reservationId:releaseId,selection,releaseDecisionRef:releaseRef,
    clientActionKey:'aa000000-0000-4000-8000-000000000003',reason:'仅处置十件'}
  const releaseDraft={actionId,requestId,reservationId:releaseId,claimId,kind:'RELEASE_CLAIM',revision:'1',
    state:'DRAFT',simulation:false,draftInput,identity:null,selectedPlanRef:null,sourceActionRef:null}
  const operation='cc000000-0000-4000-8000-000000000001'
  const planRef={id:'cc000000-0000-4000-8000-000000000002',version:'1',digest:'d'.repeat(64)}
  const intentRef={...planRef,id:'cc000000-0000-4000-8000-000000000003'}
  const noFurtherUseRef={...proof,owner:'WMS-RSV',id:'cc000000-0000-4000-8000-000000000004'}
  const sourceActionRef={...noFurtherUseRef,id:actionId}
  const releaseIdentity={locator:{producer:'WMS-RSV',executionKey:'rsv-action/'+actionId},writeKind:'CLAIM_RELEASE',
    businessSchema:'STK-ACTION-EFFECT-1',businessDigest:'b'.repeat(64)}
  const receipt={owner:'STOCK',id:operation,version:'1'}
  const stockResult={operationId:operation,status:'SUCCEEDED',commitKnowledge:'COMMITTED',simulation:false,
    currentReadPermission:true,locator:{...releaseIdentity.locator,commandKey:intentRef.id},
    result:{receipt,claimId,semanticDigest:releaseIdentity.businessDigest}}
  const originalResult={actionId,requestId,reservationId:releaseId,actionRevision:'4',identity:releaseIdentity,
    status:'SUCCEEDED',commitKnowledge:'COMMITTED',simulation:false,stockOperationId:operation,stockResult,
    rsvReceipt:{owner:'WMS-RSV',id:'cc000000-0000-4000-8000-000000000005',version:'1'},
    releaseOutcome:{selection,releaseDecisionRef:releaseRef,noFurtherUseRef,stockEvent:operation,stockReceipt:receipt,fenceState:'RELEASED'}}
  const originalPreparation={actionId,requestId,reservationId:releaseId,kind:'RELEASE_CLAIM',revision:'3',
    identity:releaseIdentity,selectedPlanRef:planRef,sourceActionRef,noFurtherUseRef,simulation:false,
    releaseSelection:selection,releaseDecisionRef:releaseRef,blockingReasons:[],
    stockPreparation:{identity:releaseIdentity,intentRef,authorityRef:sourceActionRef,inputKind:'CLAIM_RELEASE',
      input:{sourceActionRef,quantity:selection.quantity,spans:[span]},targetKey:'claim/'+claimId,canSubmit:true,
      coverage:{state:'COMPLETE'},simulation:false,blockingReasons:[]},
    nextCommand:{method:'POST',path:'/api/wms/reservations/v1/actions/'+actionId+'/commit',body:{intentRef,reason:draftInput.reason}}}
  const frozen={...releaseDraft,identity:releaseIdentity,selectedPlanRef:planRef,sourceActionRef,noFurtherUseRef,
    revision:'3',state:'PREPARED',originalPreparation}
  const done={...releaseDraft,identity:releaseIdentity,selectedPlanRef:planRef,sourceActionRef,noFurtherUseRef,
    revision:'4',state:'SUCCEEDED',originalResult}
  const after={...detail,claimRevision:'2',amounts:{openBacked:'20',releasedNet:'10'}}
  const hidden={response:{status:404,data:{code:404,message:'RESOURCE_NOT_FOUND'}}}
  const op=(name:string)=>view.find('[data-op="'+name+'"]')
  const blocked=(name:string)=>!op(name).exists() || op(name).attributes('disabled')!==undefined
  const click=(name:string)=>view.get('[data-op="'+name+'"]').trigger('click')

  it('只读对象即使已到期也不开放处置，未授权与禁用能力不发请求',async ()=>{
    await openDetail({...detail,current:{...detail.current,reasonCodes:['REQUEST_EXPIRED']},
      allowedActions:[{action:'CANCEL',enabled:false,reasons:['NOT_VISIBLE']}]})
    expect(view.text()).toContain('实存占用30')
    for(const name of ['cancel','expire','context','release'])expect(blocked(name)).toBe(true)
    expect(api.send).toHaveBeenCalledTimes(1)
  })
  it('取消途中明确隐藏拒绝清除旧对象，重挂载可切换来源',async ()=>{
    await disposition()
    api.send.mockRejectedValueOnce(hidden)
    await click('cancel')
    await vi.waitFor(()=>expect(view.text()).toContain('NOT_VISIBLE'))
    expect(view.text()).not.toContain(claimId)
    expect(view.text()).not.toContain(releaseId)
    expect(sessionStorage.getItem('cp6.rsv.unknown.v1')).toBeNull()
    view.unmount();render()
    expect(op('recover').exists()).toBe(false)
    expect(op('reset').exists()).toBe(true)
  })
  it('到期写入在途重挂后仍能识别同一写入的明确拒绝',async ()=>{
    await openDetail({...detail,current:{...detail.current,reasonCodes:['REQUEST_EXPIRED']},allowedActions:capabilities('EXPIRE')})
    let deny!:(e:unknown)=>void
    api.send.mockReturnValueOnce(new Promise((_,reject)=>{deny=reject}))
    await click('expire')
    await vi.waitFor(()=>expect(api.send.mock.calls.at(-1)?.[0]).toContain('expiry-dispositions'))
    view.unmount();render()
    expect(op('recover').exists()).toBe(true)
    deny(hidden)
    await vi.waitFor(()=>expect(op('reset').exists()).toBe(true))
    expect(op('recover').exists()).toBe(false)
    expect(api.send).toHaveBeenCalledTimes(2)
  })
  async function reopenDuringCancel() {
    await disposition()
    let rejectWrite!:(e:unknown)=>void
    api.send.mockReturnValueOnce(new Promise((_,reject)=>{rejectWrite=reject}))
    await click('cancel')
    await vi.waitFor(()=>expect(api.send.mock.calls.at(-1)?.[0]).toBe(releaseId+'/cancellations'))
    const commandKey=api.send.mock.calls.at(-1)![2]
    view.unmount();render()
    expect(op('recover').exists()).toBe(true)
    expect(op('cancel').exists()).toBe(false)
    expect(op('reset').exists()).toBe(false)
    return {rejectWrite,commandKey}
  }
  it('取消在途重开后原写明确拒绝，显示业务原因并忽略迟到的查询未命中',async ()=>{
    const {rejectWrite,commandKey}=await reopenDuringCancel()
    let miss!:(e:unknown)=>void
    api.send.mockReturnValueOnce(new Promise((_,reject)=>{miss=reject}))
    await click('recover')
    expect(api.send.mock.calls.at(-1)).toEqual(['operations/original',{commandKey}])
    rejectWrite({response:{status:409,data:{status:409,code:'RELEASE_DECISION_INVALID',
      commitKnowledge:'NO_NEW_EFFECT',recovery:{action:'CHECK_INPUT',canRetrySameCommand:false}}}})
    await flushPromises()
    expect(view.text()).toContain('处置决定与当前份额不符或已失效')
    expect(op('recover').exists()).toBe(false)
    expect(op('reset').exists()).toBe(true)
    expect(op('retry').exists()).toBe(false)
    expect(sessionStorage.getItem('cp6.rsv.unknown.v1')).toBeNull()
    miss(hidden)
    await flushPromises()
    expect(view.text()).toContain('RELEASE_DECISION_INVALID')
    expect(blocked('source')).toBe(false)
    expect(api.send.mock.calls.filter(x=>x[0].endsWith('/cancellations'))).toHaveLength(1)
  })
  it('取消在途重开后原写结果未知，查询未命中仍只保留原命令',async ()=>{
    const {rejectWrite,commandKey}=await reopenDuringCancel()
    rejectWrite({response:{status:503,data:{status:503,code:'RESULT_UNKNOWN',
      commitKnowledge:'UNKNOWN',recovery:{action:'LOOKUP_ORIGINAL',canRetrySameCommand:false}}}})
    await flushPromises()
    api.send.mockRejectedValueOnce(hidden)
    await click('recover')
    await flushPromises()
    expect(api.send.mock.calls.at(-1)).toEqual(['operations/original',{commandKey}])
    view.unmount();render()
    expect(view.text()).toContain(commandKey)
    expect(op('recover').exists()).toBe(true)
    expect(op('reset').exists()).toBe(false)
    expect(op('retry').exists()).toBe(false)
    expect(api.send.mock.calls.filter(x=>x[0].endsWith('/cancellations'))).toHaveLength(1)
  })
  it('真正未知时查询 404 不解除原键，重新挂载后只查原命令',async ()=>{
    await disposition()
    api.send.mockRejectedValueOnce({response:{status:503,data:{code:'RESULT_UNKNOWN',commitKnowledge:'UNKNOWN'}}})
    await click('cancel')
    await vi.waitFor(()=>expect(view.text()).toContain('RESULT_UNKNOWN'))
    const sent=api.send.mock.calls.at(-1)!
    for(let i=0;i<2;i++) {
      view.unmount();render()
      api.send.mockRejectedValueOnce(hidden)
      await click('recover')
      await flushPromises()
      expect(api.send.mock.calls.at(-1)).toEqual(['operations/original',{commandKey:sent[2]}])
      expect(op('reset').exists()).toBe(false)
      expect(op('recover').exists()).toBe(true)
    }
    expect(api.send.mock.calls.filter(x=>x[0].endsWith('/cancellations'))).toHaveLength(1)
  })
  it('计划人无关闭权不能围栏，刷新撤销准备资格后不可冻结',async ()=>{
    await disposition({...detail,allowedActions:capabilities('RELEASE_PLAN')})
    api.send.mockResolvedValueOnce(releaseDraft)
    await click('release')
    await vi.waitFor(()=>expect(view.text()).toContain(actionId))
    expect(blocked('drain')).toBe(true)
    async function refreshDetail(value:object) {
      api.get.mockResolvedValueOnce(value)
      await view.get('[data-op="refresh"]').trigger('click')
      await flushPromises()
    }
    await refreshDetail(detail)
    api.send.mockResolvedValueOnce({actionId,claimId,id:noFurtherUseRef.id,gateRevision:'1',pendingUseKeys:[],coverage:{state:'COMPLETE'}})
    await click('drain')
    await vi.waitFor(()=>expect(op('proof').exists()).toBe(true))
    api.get.mockResolvedValueOnce({schema:'RSV-NO-FURTHER-USE-1',claimId,releaseActionId:actionId,gateRevision:'1',
      complete:true,pendingUseKeys:[],selection,authorityRef:releaseRef})
    await click('proof')
    await flushPromises()
    api.send.mockResolvedValueOnce({actionId,requestId,reservationId:releaseId,kind:'RELEASE_CLAIM',planRef,
      candidates:[],selectedSpans:[span],canPrepare:true,releaseSelection:selection,releaseDecisionRef:releaseRef,noFurtherUseRef})
    await click('plan')
    await vi.waitFor(()=>expect(blocked('prepare')).toBe(false))
    await refreshDetail({...detail,allowedActions:capabilities('RELEASE_PLAN','DRAIN')})
    expect(blocked('prepare')).toBe(true)
  })
  it('同一决定甲已提交，乙迟到草案展示原动作和库存回执并刷新数量',async ()=>{
    await disposition()
    api.send.mockResolvedValueOnce(done)
    api.get.mockResolvedValueOnce(after)
    await click('release')
    await vi.waitFor(()=>expect(view.text()).toContain('已释放10'))
    expect(view.text()).toContain(actionId)
    expect(view.text()).toContain(operation)
    expect(view.text()).toContain('实存占用20')
    expect(op('drain').exists()).toBe(false)
    expect(op('commit').exists()).toBe(false)
    expect(api.send).toHaveBeenCalledTimes(3)
  })
  it('同一决定甲已准备，乙仅恢复原准备，按最新提交权操作',async ()=>{
    await disposition({...detail,allowedActions:capabilities('RELEASE_PLAN')})
    api.send.mockResolvedValueOnce(frozen)
    api.get.mockResolvedValueOnce({...detail,allowedActions:capabilities('RELEASE_PLAN')})
    await click('release')
    await vi.waitFor(()=>expect(view.text()).toContain('已冻结'))
    expect(blocked('commit')).toBe(true)
    expect(op('drain').exists()).toBe(false)
    api.get.mockResolvedValueOnce(detail)
    await click('refresh')
    await flushPromises()
    expect(blocked('commit')).toBe(false)
    api.send.mockResolvedValueOnce(originalResult)
    api.get.mockResolvedValueOnce(after)
    await click('commit')
    await vi.waitFor(()=>expect(view.text()).toContain('已释放10'))
    expect(api.send.mock.calls.at(-1)?.slice(0,2)).toEqual(['actions/'+actionId+'/commit',originalPreparation.nextCommand.body])
    expect(api.send).toHaveBeenCalledTimes(4)
  })
  it('同决定查回拒绝错版、错主体、缺原件、撤读或库存回执不一致，准确结果才结束待确认',async ()=>{
    await disposition()
    api.send.mockReturnValueOnce(new Promise(()=>{}))
    await click('release')
    await vi.waitFor(()=>expect(api.send.mock.calls.at(-1)?.[0]).toBe('action-drafts'))
    view.unmount();render()
    for(const data of [
      {...releaseDraft,revision:'3'}, {...frozen,revision:'1'}, {...frozen,originalPreparation:null},
      {...frozen,originalPreparation:{...originalPreparation,selectedPlanRef:{...planRef,version:'2'}}},
      {...done,revision:'3'}, {...done,originalResult:undefined}, {...done,claimId:rootId},
      {...done,originalResult:{...originalResult,actionId:rootId}},
      {...done,originalResult:{...originalResult,actionRevision:'3'}},
      {...done,originalResult:{...originalResult,releaseOutcome:{...originalResult.releaseOutcome,selection:null,releaseSelection:selection}}},
      {...done,originalResult:{...originalResult,releaseOutcome:{...originalResult.releaseOutcome,selection:{...selection,quantity:'12'}}}},
      {...done,originalResult:{...originalResult,identity:{...releaseIdentity,businessDigest:'e'.repeat(64)}}},
      {...done,originalResult:{...originalResult,releaseOutcome:{...originalResult.releaseOutcome,noFurtherUseRef:null}}},
      ...[{...stockResult,currentReadPermission:false},{...stockResult,result:null},
        ...[{},null,{...receipt,id:rootId},{...receipt,version:'2'},{...receipt,owner:'OUT'}]
          .map(receipt=>({...stockResult,result:{...stockResult.result,receipt}}))]
        .map(stockResult=>({...done,originalResult:{...originalResult,stockResult}}))
    ]) {
      api.send.mockResolvedValueOnce(data)
      await click('recover')
      await vi.waitFor(()=>expect(view.text()).toContain('RESULT_MISMATCH'))
      expect(op('recover').exists()).toBe(true)
      expect(view.text()).not.toContain('已提交')
      expect(op('drain').exists()).toBe(false)
    }
    api.send.mockResolvedValueOnce(done)
    api.get.mockResolvedValueOnce(after)
    await click('recover')
    await vi.waitFor(()=>expect(view.text()).toContain('已释放10'))
    expect(api.send.mock.calls.filter(x=>x[0]==='action-drafts')).toHaveLength(1)
  })
  const identity={locator:{producer:'WMS-RSV',executionKey:'rsv-action/'+actionId},writeKind:'CLAIM_CREATE',
    businessSchema:'STK-ACTION-EFFECT-1',businessDigest:'b'.repeat(64)}
  const rejected={actionId,requestId,identity,status:'REJECTED_FINAL',resultCode:'POOL_STALE',
    commitKnowledge:'NO_NEW_EFFECT',stockOperationId:null,stockResult:null,
    rsvReceipt:{owner:'WMS-RSV',id:'bb000000-0000-4000-8000-000000000002',version:'1'},simulation:false}
  async function ready() {
    await loadSource()
    api.send.mockResolvedValueOnce(original)
    await view.get('[data-op="register"]').trigger('click')
    await vi.waitFor(()=>expect(view.text()).toContain(requestId))
    await view.get('[data-field="reason"]').setValue('建立库存承诺')
    const draft={actionId,requestId,revision:'1',kind:'CREATE_CLAIM',state:'DRAFT',draftInput:{reason:'建立库存承诺'}}
    const planRef={id:crypto.randomUUID(),version:'1',digest:'b'.repeat(64)}
    const intentRef={...planRef,id:crypto.randomUUID()}
    api.send.mockResolvedValueOnce(draft)
    await view.get('[data-op="create"]').trigger('click')
    await vi.waitFor(()=>expect(view.find('[data-op="plan"]').exists()).toBe(true))
    api.send.mockResolvedValueOnce({...draft,planRef,candidates:[],selectedSpans:[],canPrepare:true})
    await view.get('[data-op="plan"]').trigger('click')
    await vi.waitFor(()=>expect(view.find('[data-op="prepare"]').exists()).toBe(true))
    api.send.mockResolvedValueOnce({...draft,identity,selectedPlanRef:planRef,simulation:false,
      stockPreparation:{identity,intentRef,input:{backing:[{}],grantedQuantity:'30'}},
      nextCommand:{method:'POST',path:'/api/wms/reservations/v1/actions/'+actionId+'/commit',
        body:{intentRef,reason:'建立库存承诺'}}})
    await view.get('[data-op="prepare"]').trigger('click')
    await vi.waitFor(()=>expect(view.find('[data-op="commit"]').exists()).toBe(true))
  }

  it('暂时冲突不能建立后继，已确认终态才允许手工创建并核对前驱',async ()=>{
    await ready()
    const data={identity,code:'POOL_STALE',commitKnowledge:'NO_NEW_EFFECT'}
    api.send.mockRejectedValueOnce({response:{status:409,data}})
    await view.get('[data-op="commit"]').trigger('click')
    await vi.waitFor(()=>expect(view.text()).toContain('POOL_STALE'))
    expect(view.find('[data-op="successor"]').exists()).toBe(false)
    const first=api.send.mock.calls.at(-1)
    api.send.mockRejectedValueOnce({response:{status:409,data:{...data,recovery:{action:'CREATE_SUCCESSOR'}}}})
    await view.get('[data-op="commit"]').trigger('click')
    await vi.waitFor(()=>expect(view.find('[data-op="successor"]').exists()).toBe(true))
    expect(api.send.mock.calls.at(-1)).toEqual(first)
    expect(view.find('[data-op="commit"]').exists()).toBe(false)
    expect(api.send).toHaveBeenCalledTimes(7)
    const next=crypto.randomUUID()
    api.send.mockResolvedValueOnce({requestId,kind:'CREATE_CLAIM',actionId:next,successorOf:actionId,state:'DRAFT',revision:'1'})
    await view.get('[data-field="changeReason"]').setValue('依当前余量重新选择')
    await view.get('[data-op="successor"]').trigger('click')
    await vi.waitFor(()=>expect(view.text()).toContain(next))
    expect(api.send.mock.calls.at(-1)?.[0]).toBe('action-drafts')
    expect(api.send.mock.calls.at(-1)?.[1]).toMatchObject({requestId,reason:'依当前余量重新选择'})
    expect(view.find('[data-op="plan"]').exists()).toBe(true)
    expect(api.send).toHaveBeenCalledTimes(8)
  })

  it('提交中刷新只查原键，未观察和错执行身份均不能开放后继',async ()=>{
    await ready()
    api.send.mockReturnValueOnce(new Promise(()=>{}))
    await view.get('[data-op="commit"]').trigger('click')
    await vi.waitFor(()=>expect(api.send).toHaveBeenCalledTimes(6))
    const originalKey=api.send.mock.calls.at(-1)?.[2]
    view.unmount();render()
    for(const data of [{lookupStatus:'NOT_OBSERVED',canInferNoEffect:false},
      {lookupStatus:'FOUND',result:{...rejected,actionId:crypto.randomUUID()}},
      {lookupStatus:'FOUND',result:{...rejected,identity:{...identity,businessDigest:'f'.repeat(64)}}}]){
      api.send.mockResolvedValueOnce(data)
      await view.get('[data-op="recover"]').trigger('click')
      await flushPromises()
      expect(view.find('[data-op="successor"]').exists()).toBe(false)
      expect(api.send.mock.calls.at(-1)).toEqual(['operations/lookup',{identity,commandKey:originalKey}])
    }
    api.send.mockResolvedValueOnce({lookupStatus:'FOUND',result:rejected})
    await view.get('[data-op="recover"]').trigger('click')
    await flushPromises()
    expect(view.find('[data-op="successor"]').exists()).toBe(true)
    expect(api.send.mock.calls.filter(c=>c[0].endsWith('/commit'))).toHaveLength(1)
  })

  it('登记在途重挂载后只查原键，身份切换丢弃恢复记录', async () => {
    await loadSource()
    let complete!: (r: unknown) => void
    api.send.mockReturnValueOnce(new Promise(resolve => { complete = resolve }))
    await view.get('[data-op="register"]').trigger('click')
    await flushPromises()
    await vi.waitFor(()=>expect(api.send.mock.calls.at(-1)?.[0]).toBe('requests'))
    view.unmount()
    render()
    expect(view.find('[data-op="register"]').exists()).toBe(false)
    api.send.mockResolvedValueOnce(original)
    await view.get('[data-op="recover"]').trigger('click')
    await flushPromises()
    expect(api.send.mock.calls.at(-1)?.[0]).toBe('requests/lookup')
    complete({ ...original, requestId: crypto.randomUUID() })
    await flushPromises()
    expect(view.text()).toContain(requestId)
    localStorage.setItem('userName', 'changed')
    window.dispatchEvent(new Event(AUTH_EVENT))
    expect(sessionStorage.getItem('cp6.rsv.unknown.v1')).toBeNull()
    await flushPromises()
    expect(view.text()).not.toContain(requestId)
  })
  it('明确技术回滚允许同键同体重试，编辑来源废弃旧键', async () => {
    await loadSource()
    api.send.mockRejectedValueOnce({response:{status:503,data:{code:'TECHNICAL_RETRY',commitKnowledge:'NO_NEW_EFFECT'}}})
    await view.get('[data-op="register"]').trigger('click')
    await flushPromises()
    await vi.waitFor(()=>expect(view.find('[data-op="retry"]').exists()).toBe(true))
    const first = api.send.mock.calls.at(-1)
    api.send.mockResolvedValueOnce(original)
    await view.get('[data-op="retry"]').trigger('click')
    await flushPromises()
    await vi.waitFor(()=>expect(view.text()).toContain(requestId))
    expect(api.send.mock.calls.at(-1)).toEqual(first)
    await view.get('[data-op="reset"]').trigger('click')
    await loadSource()
    api.send.mockResolvedValueOnce(original)
    await view.get('[data-op="register"]').trigger('click')
    await flushPromises()
    await vi.waitFor(()=>expect(view.text()).toContain(requestId))
    expect(api.send.mock.calls.at(-1)?.[2]).not.toBe(first?.[2])
  })
  it('忽略已切来源的迟到结果', async () => {
    let finish!: (r: unknown) => void
    api.send.mockReturnValueOnce(new Promise(resolve => { finish=resolve }))
    await loadSource()
    await view.get('[data-field="id"]').setValue('H18')
    finish({reference:proof,request:source,canRegister:true})
    await flushPromises()
    expect(view.find('[data-op="register"]').exists()).toBe(false)
  })
  it('引用字段两侧同缺、单侧缺、错 Owner 和非有限数均拒绝，UUID 按值比较', () => {
    for (const name of Object.keys(proof)) {
      const incomplete: Record<string,unknown> = {...proof}
      delete incomplete[name]
      expect(matchesReference(incomplete,incomplete)).toBe(false)
      expect(matchesReference(proof,incomplete)).toBe(false)
      expect(matchesReference(incomplete,proof)).toBe(false)
      for (const bad of [null, '', undefined, Infinity]) expect(matchesReference({...proof,[name]:bad},{...proof,[name]:bad})).toBe(false)
    }
    expect(matchesReference(proof,{...proof,owner:'OTHER'})).toBe(false)
    expect(sameIdentifier(requestId,requestId.toUpperCase())).toBe(true)
    expect(sameIdentifier(undefined,undefined)).toBe(false)
  })
})
