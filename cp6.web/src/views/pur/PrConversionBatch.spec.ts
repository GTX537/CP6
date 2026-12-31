// @vitest-environment jsdom
import {mount,flushPromises,enableAutoUnmount} from '@vue/test-utils'
import {createPinia,setActivePinia} from 'pinia'
import {createI18n} from 'vue-i18n'
import {afterEach,beforeEach,expect,it,vi} from 'vitest'
import {webcrypto} from 'node:crypto'
import {usePermissionStore} from '@/stores/permission'
import {AUTH_EVENT,newEpoch} from '@/auth/identity'
import type {ConversionBatch,ConversionOriginal,ConversionPreview,ConversionStart} from '@/api/pur/prConversion'
import {validBatch,validGroup,validVisible,originalMatches} from './prConversionBatch'
import PrConversionBatch from './PrConversionBatch.vue'
import fixture from './PrConversionBatch.fixture.json'
import directFixture from './PrDirectOrder.fixture.json'
import boundFixture from './PrBoundGroup.fixture.json'

const http=vi.hoisted(()=>({get:vi.fn(),post:vi.fn()}))
vi.mock('@/api/http',()=>({default:http}))
vi.mock('@/api/sys/rolePerm',()=>({rolePermApi:{myActions:vi.fn()}}))
const {view,read,result,start}=fixture as unknown as {view:ConversionPreview;read:ConversionOriginal;result:ConversionBatch;start:ConversionStart}
const site=view.groups[0]!.siteKey,pr=view.prId
const actions=['pur-pr:query','pur-pr:history.read','pur-pr:source.read','pur-pr:approval.read','pur-pr:commercial.read',
  'pur-pr:convert.execute','pur-pr:convert.recover','pur-po:query','pur-po:source.read','pur-po:commercial.read',
  'pur-po:command.read','pur-po:create.prepare','pur-po:create.execute']
function open(){
  const pinia=createPinia()
  setActivePinia(pinia)
  usePermissionStore().applyCurrent(actions)
  return mount(PrConversionBatch,{props:{prId:pr,site,revision:view.businessRevision,rowVersion:start.expectedRowVersion,preview:view},
    global:{plugins:[pinia,createI18n({legacy:false,locale:'zh-CN',missingWarn:false,fallbackWarn:false})]}})
}
enableAutoUnmount(afterEach)
beforeEach(()=>{
  localStorage.clear()
  vi.resetAllMocks()
  if(!crypto.subtle) Object.defineProperty(crypto,'subtle',{configurable:true,value:webcrypto.subtle})
  Object.defineProperty(navigator,'locks',{configurable:true,value:{
    request:async (_:string,__:unknown,fn:(l:object)=>Promise<void>)=>fn({})}})
  vi.spyOn(Date,'now').mockReturnValue(Date.parse(view.expiresAt)-60000)
  http.get.mockImplementation(async(url:string)=>url.endsWith('/conversion-batches')?{prId:pr,batches:[]}:
    url.includes('/commands/')?read:url.includes('/conversion-batches/')?result:
    url.includes('/conversion-groups/')?result.groups.find(g=>url.endsWith(g.groupId)):
    {prId:pr,rowVersion:start.expectedRowVersion,documentState:'APPROVED',approval:'APPLIED',businessRevision:view.businessRevision})
})
afterEach(()=>vi.restoreAllMocks())
it('真实批次响应核对完整原件，拒绝异组、空字段及错归属',()=>{
  expect(validBatch(result,pr.toUpperCase(),site,view)).toBe(true)
  expect(originalMatches(read,start.commandId.toUpperCase(),pr)).toBe(true)
  const first=result.groups[0]!
  expect(validGroup(result.groups[1]!,site,first)).toBe(false)
  function paths(value:unknown,p:string[]=[]):string[][]{
    return value && typeof value==='object'?Object.entries(value).flatMap(([k,v])=>paths(v,[...p,k])):[p]
  }
  for(const path of paths(result)){
    const copy=structuredClone(result)
    const parent=path.slice(0,-1).reduce((o,k)=>Reflect.get(o,k),copy as object)
    Reflect.deleteProperty(parent,path.at(-1)!)
    expect(validBatch(copy,pr,site,view),path.join('.')).toBe(false)
  }
  for(const value of [undefined,null,'','错归属']){
    const copy=structuredClone(result),other=structuredClone(view)
    const f=copy.groups[0]!.frozen
    if(f.kind!=='VALUE') throw new Error()
    const b=f.value.allocations[0]!.commercialBasis
    Reflect.set(b.selectionRef,'owner',value)
    expect(validBatch(copy,pr,site,view)).toBe(false)
    Reflect.set(other.groups[0]!.allocations[0]!.commercialBasis.selectionRef,'owner',value)
    expect(validBatch(copy,pr,site,other)).toBe(false)
  }
})
it('原编号查询实际组，再点继续时只发该组及其版本',async()=>{
  const p=open()
  await p.get('[data-test="conversion-original-id"]').setValue(start.commandId.toUpperCase())
  await p.get('form').trigger('submit')
  await vi.waitFor(()=>expect(p.findAll('.group')).toHaveLength(2))
  expect(http.post).not.toHaveBeenCalled()
  const second=result.groups[1]!
  http.post.mockResolvedValueOnce(second)
  await p.findAll('[data-test="group-resume"]')[1]!.trigger('click')
  await vi.waitFor(()=>expect(http.post).toHaveBeenCalledTimes(1))
  expect(http.post.mock.calls[0]![0]).toContain(second.groupId+'/resume')
  expect(http.post.mock.calls[0]![1]).toMatchObject({expectedGroupState:second.state,expectedGroupRowVersion:second.rowVersion})
  await flushPromises()
  expect(p.text()).toContain('补齐后继续原组')
  expect(p.text()).not.toContain('全部建单')
})
it('换申请后丢弃晚到的查询，恢复权限不能单独看原件',async()=>{
  const p=open()
  let finish!:(v:ConversionOriginal)=>void
  http.get.mockImplementationOnce(()=>new Promise(resolve=>{finish=resolve}))
  await p.get('[data-test="conversion-original-id"]').setValue(start.commandId)
  await p.get('form').trigger('submit')
  await p.setProps({prId:crypto.randomUUID()})
  finish(read)
  await flushPromises()
  expect(p.text()).not.toContain(result.batchId)
  usePermissionStore().applyCurrent(['pur-pr:convert.recover'])
  await flushPromises()
  expect(p.find('form').exists()).toBe(false)
})
it('直接执行已证回滚时按同键同体重试，重试 404 仍留原号',async()=>{
  const p=open()
  http.post.mockRejectedValueOnce({response:{status:503,data:{code:'TECHNICAL_RETRY'}}})
    .mockRejectedValueOnce({response:{status:404,data:{code:'NOT_FOUND'}}})
  await p.get('[data-test="conversion-start"]').trigger('click')
  await vi.waitFor(()=>expect(p.get('[data-test="batch-retry"]').attributes('disabled')).toBeUndefined())
  await p.get('[data-test="batch-retry"]').trigger('click')
  await flushPromises()
  expect(http.get.mock.calls.filter(c=>c[0].endsWith('/requests/'+pr))).toHaveLength(2)
  expect(p.text()).not.toContain('预览或申请已变更')
  expect(p.text()).not.toContain('本机存储不可用')
  expect(http.post.mock.calls[1]).toEqual(http.post.mock.calls[0])
  expect(p.find('[data-test="batch-recover"]').exists()).toBe(true)
  expect(p.find('[data-test="batch-retry"]').exists()).toBe(false)
})
it('另一组失答不挡新份额，原份额仍不能换键',async()=>{
  const subset=(i:number)=>({...view,groups:[view.groups[i]!]})
  const p=open()
  await p.setProps({preview:subset(0)})
  http.post.mockRejectedValueOnce(new Error('断线'))
  await p.get('[data-test="conversion-start"]').trigger('click')
  await flushPromises()
  expect(p.get('[data-test="conversion-start"]').attributes('disabled')).toBeDefined()
  await p.setProps({preview:subset(1)})
  expect(p.get('[data-test="conversion-start"]').attributes('disabled')).toBeUndefined()
  await p.setProps({preview:view})
  expect(p.get('[data-test="conversion-start"]').attributes('disabled')).toBeDefined()
})
it('未观察到不等于无效果，只有再次核实原预览已关闭才结束本机记录',async()=>{
  const p=open()
  http.post.mockRejectedValueOnce(new Error('断网'))
  await p.get('[data-test="conversion-start"]').trigger('click')
  await flushPromises()
  const body=http.post.mock.calls[0]![1]
  const missing={commandId:body.commandId,prId:pr,outcome:'NOT_OBSERVED',provesNoEffect:false,request:body,
    queryRef:'/api/pur/pr/v1/commands/'+body.commandId+'?prId='+pr}
  const ended={...missing,eligibility:'REJECTED',errorCode:'PREVIEW_EXPIRED',provesNoEffect:true}
  http.get.mockResolvedValue({kind:'COMMAND',result:missing})
  http.post.mockResolvedValueOnce(missing).mockResolvedValueOnce(ended).mockRejectedValueOnce(new Error('断网'))
    .mockResolvedValueOnce(ended).mockResolvedValueOnce(ended)
  async function click(name:string){
    await p.get('[data-test="'+name+'"]').trigger('click')
    await flushPromises()
  }
  await click('batch-recover')
  expect(p.find('[data-test="batch-end"]').exists()).toBe(false)
  await click('batch-recover')
  await click('batch-end')
  expect(p.find('[data-test="batch-recover"]').exists()).toBe(true)
  await click('batch-recover')
  await click('batch-end')
  expect(p.find('[data-test="batch-recover"]').exists()).toBe(false)
  expect(http.post.mock.calls.filter(c=>c[0].endsWith('/conversion-batches'))).toHaveLength(1)
})

const direct=directFixture as unknown as {
  preview:ConversionPreview;start:ConversionStart;batch:ConversionBatch;partial:ConversionBatch;pending:ConversionBatch;complete:ConversionBatch
}
function listed(b:ConversionBatch){
  return {prId:b.prId,batches:[{batchId:b.batchId,businessRevision:b.businessRevision,createdAt:b.createdAt,groups:b.groups}]}
}
it('R2 刷新和换设备从申请找回已建单和未明组，只续办后者',async()=>{
  http.get.mockImplementation(async(url:string)=>url.endsWith('/conversion-batches')?listed(direct.pending):
    direct.pending.groups.find(g=>url.endsWith(g.groupId)))
  const p=open()
  await p.setProps({prId:direct.preview.prId,preview:undefined,site:direct.preview.groups[0]!.siteKey})
  await flushPromises()
  expect(p.text()).toContain(direct.pending.batchId)
  expect(p.text()).toContain(direct.pending.groups.find(g=>g.state==='SUCCEEDED')!.poNo)
  expect(p.findAll('[data-test="group-resume"]')).toHaveLength(1)
  expect(p.find('[data-test="group-end"]').exists()).toBe(false)
  expect(http.post).not.toHaveBeenCalled()
  usePermissionStore().applyCurrent(actions.filter(a=>a!=='pur-pr:convert.recover'))
  await flushPromises()
  expect(p.find('[data-test="group-resume"]').exists()).toBe(false)
  usePermissionStore().applyCurrent(actions.filter(a=>a!=='pur-po:query'))
  await flushPromises()
  expect(p.text()).not.toContain(direct.pending.batchId)
})
it.each(['网络中断','TECHNICAL_RETRY'])('R2 续办%s后刷新只查，点击才按原组原号原文重试',async cause=>{
  const g=result.groups[0]!
  http.get.mockImplementation(async(url:string)=>url.endsWith('/conversion-batches')?listed(result):
    url.includes('/commands/')?{kind:'COMMAND',result:{commandId:url.split('/').at(-1),outcome:'NOT_OBSERVED',provesNoEffect:false,
      queryRef:'/api'+url+'?prId='+pr}}:g)
  http.post.mockRejectedValueOnce(cause==='网络中断'?new Error(cause):{response:{status:503,data:{code:cause}}})
    .mockResolvedValueOnce(g)
  const p=open()
  await flushPromises()
  await p.get('[data-test="group-resume"]').trigger('click')
  await flushPromises()
  p.unmount()
  const q=open()
  await flushPromises()
  expect(http.post).toHaveBeenCalledTimes(1)
  expect(q.text()).toContain(http.post.mock.calls[0]![1].commandId)
  await q.get('[data-test="group-retry"]').trigger('click')
  await flushPromises()
  expect(http.post.mock.calls[1]).toEqual(http.post.mock.calls[0])
  expect(q.find('[data-test="batch-recover"]').exists()).toBe(false)
})
it('R2 未占用组通过原版本结束，另一组仍可办',async()=>{
  const g=result.groups[0]!
  http.get.mockImplementation(async(url:string)=>url.endsWith('/conversion-batches')?listed(result):g)
  const p=open()
  usePermissionStore().applyCurrent([...actions,'pur-po:command.fence'])
  await flushPromises()
  http.post.mockResolvedValueOnce({...g,state:'REJECTED_NO_EFFECT',errorCode:'CANCELLED_NO_EFFECT'})
  await p.get('[data-test="group-end"]').trigger('click')
  await flushPromises()
  expect(http.post.mock.calls[0]![0]).toContain(g.groupId+'/end-unclaimed')
  expect(http.post.mock.calls[0]![1]).toMatchObject({operation:'END_UNCLAIMED',expectedGroupRowVersion:g.rowVersion})
  expect(p.findAll('[data-test="group-resume"]')).toHaveLength(1)
  expect(p.text()).toContain('已确认本组未建单')
})
it('R2 同组改版后不重发旧稿，二次核对未登记才结束本机记录',async()=>{
  const g=result.groups[0]!
  let current=g
  http.get.mockImplementation(async(url:string)=>url.endsWith('/conversion-batches')?listed(result):
    url.includes('/commands/')?{kind:'COMMAND',result:{commandId:url.split('/').at(-1),outcome:'NOT_OBSERVED',
      provesNoEffect:false,queryRef:'/api'+url+'?prId='+pr}}:current)
  http.post.mockRejectedValueOnce(new Error('失答'))
  const p=open()
  await flushPromises()
  await p.get('[data-test="group-resume"]').trigger('click')
  await flushPromises()
  current={...g,rowVersion:result.groups[1]!.rowVersion}
  await p.get('[data-test="group-retry"]').trigger('click')
  await flushPromises()
  expect(http.post).toHaveBeenCalledTimes(1)
  await p.get('[data-test="batch-recover"]').trigger('click')
  await flushPromises()
  await p.get('[data-test="batch-end"]').trigger('click')
  await flushPromises()
  expect(p.find('[data-test="batch-recover"]').exists()).toBe(false)
  expect(http.post).toHaveBeenCalledTimes(1)
})
it('R2 续办在途重挂、同号多次、撤权与重登不能套用旧结果',async()=>{
  const g=result.groups[0]!
  let finish!:(group:typeof g)=>void
  http.get.mockImplementation(async(url:string)=>url.endsWith('/conversion-batches')?listed(result):
    url.includes('/commands/')?{kind:'COMMAND',result:{commandId:url.split('/').at(-1),outcome:'NOT_OBSERVED',
      provesNoEffect:false,queryRef:'/api'+url+'?prId='+pr}}:g)
  http.post.mockImplementationOnce(()=>new Promise(resolve=>{finish=resolve}))
    .mockRejectedValueOnce({response:{status:503,data:{code:'TECHNICAL_RETRY'}}})
    .mockRejectedValueOnce({response:{status:404,data:{code:'NOT_FOUND'}}})
  const p=open()
  await flushPromises()
  await p.get('[data-test="group-resume"]').trigger('click')
  await flushPromises()
  const id=http.post.mock.calls[0]![1].commandId
  expect(p.text()).toContain(id)
  p.unmount()
  const q=open()
  await flushPromises()
  expect(http.post).toHaveBeenCalledTimes(1)
  for(let i=0;i<2;i++){
    await q.get('[data-test="group-retry"]').trigger('click')
    await flushPromises()
    expect(http.post.mock.calls[i+1]).toEqual(http.post.mock.calls[0])
    expect(q.text()).toContain(id)
  }
  usePermissionStore().applyCurrent(actions.filter(a=>a!=='pur-pr:convert.recover'))
  await flushPromises()
  expect(q.find('[data-test="group-retry"]').exists()).toBe(false)
  http.get.mockResolvedValue({prId:pr,batches:[]})
  newEpoch()
  window.dispatchEvent(new Event(AUTH_EVENT))
  finish(g)
  await flushPromises()
  expect(q.text()).not.toContain(id)
  expect(q.text()).not.toContain(g.groupId)
  expect(http.post).toHaveBeenCalledTimes(3)
})
it('R2 可见组按申请逐字段核对，禁止同组重复或两侧同缺',()=>{
  const page=listed(result)
  expect(validVisible(page,pr.toUpperCase(),site)).toBe(true)
  expect(validVisible(page,crypto.randomUUID(),site)).toBe(false)
  for(const key of ['batchId','businessRevision','createdAt','groups']){
    const changed=structuredClone(page)
    Reflect.deleteProperty(changed.batches[0]!,key)
    expect(validVisible(changed,pr,site)).toBe(false)
  }
  const changed=structuredClone(page)
  changed.batches[0]!.groups.push(changed.batches[0]!.groups[0]!)
  expect(validVisible(changed,pr,site)).toBe(false)
  const both=structuredClone(result.groups[0]!)
  Reflect.deleteProperty(both,'rowVersion')
  expect(validGroup(both,site,both)).toBe(false)
  expect(validGroup(both,site,result.groups[0])).toBe(false)
})
it('R2 份额冲突指出命中的可见批次，不把无关批次当成占用者',async()=>{
  const p=open()
  await flushPromises()
  const unrelated=crypto.randomUUID()
  const known=listed(result).batches[0]!
  http.get.mockImplementation(async(url:string)=>url.endsWith('/conversion-batches')?
    {prId:pr,batches:[{...known,groups:[result.groups[0]]},{...known,batchId:unrelated,groups:[result.groups[1]]}]}:
    {prId:pr,rowVersion:start.expectedRowVersion,documentState:'APPROVED',approval:'APPLIED',businessRevision:view.businessRevision})
  await p.setProps({preview:{...view,groups:[view.groups[0]!]}})
  http.post.mockRejectedValueOnce({response:{status:409,data:{code:'SOURCE_BUDGET_EXCEEDED'}}})
  await p.get('[data-test="conversion-start"]').trigger('click')
  await flushPromises()
  expect(p.get('[data-test="related-batches"]').text()).toContain(result.batchId)
  expect(p.get('[data-test="related-batches"]').text()).not.toContain(unrelated)
})
const refusals=[
  [400,'FIELD_INVALID',true],[404,'NOT_FOUND',false],[403,'NOT_AUTHORIZED',false],
  [409,'INTENT_PAYLOAD_CONFLICT',false],[409,'SOURCE_VERSION_CONFLICT',true],
  [409,'GROUP_EFFECT_NOT_EXCLUDED',true],[412,'VERSION_CHANGED',true],
  [422,'PO_AUTHORIZATION_NOT_CURRENT',true],[503,'TECHNICAL_RETRY',false],
  [503,'OPERATIONS_OUTCOME_UNKNOWN',false],[503,'OWNER_PARTICIPANT_UNPROVEN',false],
] as const
for(const afterLoss of [false,true]) it.each(refusals)('R2 原编号去留 '+(afterLoss?'曾经失答':'首次发送')+' %i %s',
  async(status,code,definite)=>{
    const g=result.groups[0]!
    http.get.mockImplementation(async(url:string)=>url.endsWith('/conversion-batches')?listed(result):
      url.includes('/commands/')?{kind:'COMMAND',result:{commandId:url.split('/').at(-1),outcome:'NOT_OBSERVED',
        provesNoEffect:false,queryRef:'/api'+url+'?prId='+pr}}:g)
    if(afterLoss) http.post.mockRejectedValueOnce(new Error('模拟中断'))
    http.post.mockRejectedValueOnce({response:{status,data:{code}}})
    const p=open()
    await flushPromises()
    await p.get('[data-test="group-resume"]').trigger('click')
    await flushPromises()
    if(afterLoss){
      await p.get('[data-test="group-retry"]').trigger('click')
      await flushPromises()
      expect(http.post.mock.calls[1]).toEqual(http.post.mock.calls[0])
    }
    expect(http.post).toHaveBeenCalledTimes(afterLoss?2:1)
    expect(p.find('[data-test="batch-recover"]').exists()).toBe(afterLoss || !definite)
    expect(p.get('[role="status"]').text().length).toBeGreaterThan(0)
  })
it('服务端已绑定、部分成功和成功样本逐组匹配原凭据，不能缺失执行标识或换单',()=>{
  const p=direct.preview,site=p.groups[0]!.siteKey
  for(const batch of [direct.batch,direct.partial,direct.pending,direct.complete]){
    expect(validBatch(batch,p.prId,site,p),batch.state).toBe(true)
    for(const [i,g] of batch.groups.entries()){
      expect(validGroup(g,site,direct.batch.groups[i])).toBe(true)
      if(g.identityBindingState!=='BOUND')continue
      for(const field of ['preparationVersion','manifestHash','controlUseRef','authorizedBundleRef','authorizedBundleHash',
        'contractRef','evidenceMode','poAuthorizedBundleCanonicalBytesBase64']){
        const changed=structuredClone(g)
        if(changed.frozen.kind!=='VALUE')throw Error('未取得绑定原件')
        Reflect.deleteProperty(changed.frozen.value,field)
        expect(validGroup(changed,site,changed),field).toBe(false)
        expect(validGroup(changed,site,g),field).toBe(false)
      }
      if(g.state!=='SUCCEEDED')continue
      for(const field of ['poLineId','poId','poNo','executionEffectId','quantity','grantRef','sourceUom','commercialPayloadHash']){
        const changed=structuredClone(g)
        if(changed.poLines.kind!=='VALUE')throw Error('未取得真实采购行')
        Reflect.deleteProperty(changed.poLines.value[0]!,field)
        expect(validGroup(changed,site,changed),field).toBe(false)
        expect(validGroup(changed,site,g),field).toBe(false)
      }
      const replaced=structuredClone(g)
      if(replaced.poLines.kind!=='VALUE')throw Error('缺少采购行')
      replaced.poId=crypto.randomUUID()
      replaced.poLines.value[0]!.poId=replaced.poId
      expect(validGroup(replaced,site,g)).toBe(false)
    }
  }
  expect(validBatch({...direct.pending,state:'PARTIAL'},p.prId,site,p)).toBe(false)
  expect(validBatch({...direct.partial,state:'PENDING'},p.prId,site,p)).toBe(false)
})
it('打开真实采购单链接，未明组指明受保护量、办理人和终止出口',async()=>{
  const p=open()
  await p.setProps({prId:direct.preview.prId,preview:direct.preview,site:direct.preview.groups[0]!.siteKey,
    revision:direct.preview.businessRevision,rowVersion:direct.start.expectedRowVersion})
  vi.mocked(Date.now).mockReturnValue(Date.parse(direct.preview.expiresAt)-60000)
  http.get.mockResolvedValue({prId:direct.preview.prId,rowVersion:direct.start.expectedRowVersion,
    documentState:'APPROVED',approval:'APPLIED',businessRevision:direct.preview.businessRevision})
  http.post.mockResolvedValueOnce(direct.pending)
  await p.get('[data-test="conversion-start"]').trigger('click')
  await vi.waitFor(()=>expect(p.text()).toContain(direct.pending.batchId))
  const g=direct.pending.groups.find(g=>g.state==='SUCCEEDED')!
  expect(p.get('a').attributes('href')).toBe('/pur/po?poId='+g.poId)
  expect(p.get('a').text()).toContain(g.poNo)
  expect(p.text()).toContain('40.00000000 EA')
  expect(p.text()).toContain('终止证明')
  expect(p.text()).toContain('采购申请负责人')
  expect(p.findAll('[data-test="group-resume"]')).toHaveLength(1)
})

it('真实绑定提交后仍可读原组，尚未占用，也不显示订单',async()=>{
  const {preview,bound}=boundFixture as unknown as {preview:ConversionPreview;bound:ConversionBatch}
  const site=preview.groups[0]!.siteKey
  expect(validBatch(bound,preview.prId,site,preview)).toBe(true)
  const group=bound.groups.find(g=>g.state==='BOUND')!
  expect(group.identityBindingState).toBe('BOUND')
  expect(group.claimBundleRef.kind).toBe('EMPTY')
  expect(group.transportSteps[2]!.state).toBe('NOT_SENT')
  const p=open()
  await p.setProps({prId:preview.prId,preview,site,revision:preview.businessRevision})
  vi.mocked(Date.now).mockReturnValue(Date.parse(preview.expiresAt)-60000)
  http.get.mockResolvedValue({prId:preview.prId,rowVersion:start.expectedRowVersion,
    documentState:'APPROVED',approval:'APPLIED',businessRevision:preview.businessRevision})
  http.post.mockResolvedValueOnce(bound)
  await p.get('[data-test="conversion-start"]').trigger('click')
  await vi.waitFor(()=>expect(p.text()).toContain(bound.batchId))
  expect(p.text()).toContain('已绑定')
  expect(p.text()).toContain(group.creationKey)
  expect(p.text()).not.toContain('来源保护凭据')
  expect(p.find('a').exists()).toBe(false)
})
