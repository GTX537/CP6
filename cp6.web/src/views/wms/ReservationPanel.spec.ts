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
  const detail={reservationId:releaseId,claimId,requestId,claimRevision:'1',source:{demandRef:proof},
    current:{evaluatedAction:'ALLOCATE',validity:'RESTRICTED',reasonCodes:['ROUTE_POLICY_EXPIRED']},
    openDemand:[{demand:{from:'0',to:'15'},span:{...span,to:'15'}}],bindings:[],amounts:{openBacked:'30'}}
  async function disposition() {
    const controls=view.findAll('details input')
    await controls[0]!.setValue(source.producer)
    await controls[1]!.setValue(source.reservationRequestId)
    api.send.mockResolvedValueOnce({...original,reservationId:releaseId})
    api.get.mockResolvedValueOnce(detail)
    await view.get('details button').trigger('click')
    await flushPromises()
    await view.get('[data-field="reason"]').setValue('仅处置十件')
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
    api.send.mockImplementationOnce(async (_,body)=>({kind:'RELEASE_CLAIM',actionId,requestId,reservationId:releaseId,
      revision:'1',state:'DRAFT',draftInput:body}))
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
    api.get.mockResolvedValueOnce({actionId,requestId,reservationId:releaseId,kind:'RELEASE_CLAIM',
      revision:'1',draftInput:{selection,releaseDecisionRef:releaseRef,reason:'仅处置十件'}}).mockResolvedValueOnce(detail)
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
