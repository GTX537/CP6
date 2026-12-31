// @vitest-environment jsdom
import {mount,flushPromises,enableAutoUnmount} from '@vue/test-utils'
import {createPinia,setActivePinia} from 'pinia'
import {createI18n} from 'vue-i18n'
import {afterEach,beforeEach,expect,it,vi} from 'vitest'
import {webcrypto} from 'node:crypto'
import {usePermissionStore} from '@/stores/permission'
import type {ConversionBatch,ConversionOriginal,ConversionPreview,ConversionStart} from '@/api/pur/prConversion'
import {validBatch,validGroup,originalMatches} from './prConversionBatch'
import PrConversionBatch from './PrConversionBatch.vue'
import fixture from './PrConversionBatch.fixture.json'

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
  http.get.mockImplementation(async(url:string)=>url.includes('/commands/')?read:url.includes('/conversion-batches/')?result:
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
  expect(http.get.mock.calls.length).toBe(2)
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
