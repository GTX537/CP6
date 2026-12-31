// @vitest-environment jsdom
import { mount, enableAutoUnmount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, afterEach, expect, it, vi } from 'vitest'
import { webcrypto } from 'node:crypto'
import { createI18n } from 'vue-i18n'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, newEpoch } from '@/auth/identity'
import type { CandidatePage, CommercialDetail, ConversionPreview, PreviewInput } from '@/api/pur/prConversion'
import { commercialResponse } from '@/api/pur/prConversion'
import { validDetail, validPage, matchesPreview, intentHash } from './prConversion'
import PrConversion from './PrConversion.vue'
import sample from './PrConversion.fixture.json'

const http=vi.hoisted(()=>({get:vi.fn(),post:vi.fn()}))
vi.mock('@/api/http',()=>({default:http}))
vi.mock('@/api/sys/rolePerm',()=>({rolePermApi:{myActions:vi.fn()}}))
const {page,detail,other,intent,view}=sample as unknown as {page:CandidatePage;detail:CommercialDetail;other:CommercialDetail;intent:PreviewInput;view:ConversionPreview}
const permissions=['pur-pr:query','pur-pr:history.read','pur-pr:source.read','pur-pr:approval.read',
  'pur-pr:convert.prepare','pur-pr:commercial.read','pur-po:query','pur-po:source.read','pur-po:commercial.read']
const props={prId:view.prId.toUpperCase(),revision:view.businessRevision,rowVersion:intent.expectedRowVersion,site:detail.siteKey,
  approved:true,lines:intent.allocations.map((a,i)=>({prLineId:a.prLineId,lineNo:i+1,itemKey:'轴承',uomCode:a.uomCode,
    sources:[{grantId:a.grantRef.id,state:'FREE',quantity:a.quantity}]}))}
const original={prId:view.prId,businessRevision:props.revision,rowVersion:props.rowVersion,documentState:'APPROVED',approval:'APPLIED'}
const saved=()=>Object.keys(localStorage).find(k=>k.startsWith('cp6.pr.conversion.v1/'))
const checks=()=>http.post.mock.calls.filter(([url])=>url.endsWith('previews/check'))
const writes=()=>http.post.mock.calls.filter(([url])=>url.endsWith('conversion-previews'))
function open(){
  const pinia=createPinia()
  setActivePinia(pinia)
  usePermissionStore().applyCurrent(permissions)
  return mount(PrConversion,{props,global:{plugins:[pinia,
    createI18n({legacy:false,locale:'zh-CN',missingWarn:false,fallbackWarn:false})]}})
}
type Page=ReturnType<typeof open>
async function click(p:Page,name:string){
  await p.get('[data-test="'+name+'"]').trigger('click')
  await flushPromises()
}
async function choose(p:Page){
  await click(p,'commercial-search')
  await click(p,'commercial-detail')
  await click(p,'commercial-add')
}
async function response(input:PreviewInput){
  const result=structuredClone(view)
  result.intentDigest.value=await intentHash(input)
  result.groups=result.groups.filter(g=>input.allocations.some(x=>x.grantRef.id===g.allocations[0]!.grantRef.id))
  return result
}
function second(){
  const {sourceOwner,authorizationRevision,selectionAuthorityRef,issues,isExecutionPermit,...item}=other
  return {...page,items:[item]}
}
enableAutoUnmount(afterEach)
beforeEach(()=>{
  vi.resetAllMocks()
  localStorage.clear()
  if(!crypto.subtle) Object.defineProperty(crypto,'subtle',{configurable:true,value:webcrypto.subtle})
  Object.defineProperty(navigator,'locks',{configurable:true,value:{
    request:async (_:string,__:unknown,fn:(l:object)=>Promise<void>)=>fn({})}})
  vi.spyOn(Date,'now').mockReturnValue(Date.parse(page.asOf))
  http.get.mockImplementation(async(url:string)=>url.includes('/commercial-resolutions/')?
    (url.endsWith(other.commercialResolutionId)?other:detail):original)
  http.post.mockImplementation(async(url:string,body:PreviewInput & {prLineId?:string})=>{
    if(url.endsWith('/search')) return body.prLineId===props.lines[1]!.prLineId?second():page
    if(url.endsWith('/check')) return {state:'RECORDED',code:null,preview:await response(body)}
    return response(body)
  })
})
afterEach(()=>vi.restoreAllMocks())

it.each([200,400,404,409,412,422,503])('状态 %i 的成功和失败正文都要求禁止存储',status=>{
  const body=JSON.stringify({status})
  expect(commercialResponse(body,{'cache-control':'no-store, no-cache'})).toEqual({status})
  expect(()=>commercialResponse(body,{'cache-control':'private'})).toThrow('NO_STORE_REQUIRED')
})

it('服务端序列化原件按整份比对，选两行只送选择引用，预览不授执行权',async()=>{
  expect(validPage(page,props.site)).toBe(true)
  expect(validDetail(detail,page.items[0]!,props.site)).toBe(true)
  expect(await matchesPreview(view,view.prId,intent,props.site)).toBe(true)
  const p=open()
  await choose(p)
  await p.get('[data-test="commercial-line"]').setValue(props.lines[1]!.sources[0]!.grantId)
  await choose(p)
  await click(p,'conversion-preview')
  await vi.waitFor(()=>expect(p.find('[data-test="conversion-result"]').exists()).toBe(true))
  expect(p.findAll('.group')).toHaveLength(2)
  expect(p.text()).toContain('付款或交付条件不同')
  expect(writes()[0]![1].allocations).toEqual(intent.allocations)
  expect(JSON.stringify(writes()[0]![1])).not.toMatch(/mappingRef|commercialBasis|targetPayload|paymentTerms/)
  expect(saved()).toBeUndefined()
})
it('原预览过期仍可核对，但须提示重新选择',async()=>{
  const p=open()
  await choose(p)
  http.post.mockImplementationOnce(async (_url:string,b:PreviewInput)=>({...await response(b),expiresAt:page.asOf}))
  await click(p,'conversion-preview')
  await vi.waitFor(()=>expect(p.text()).toContain('预览已过期'))
  expect(p.find('[data-test="conversion-result"]').exists()).toBe(true)
  expect(saved()).toBeUndefined()
})
it('跨页只接受当前快照，误选另一行详情和迟到查询均不得选用',async()=>{
  const p=open()
  http.post.mockResolvedValueOnce({...page,nextCursor:'next',coverage:'PARTIAL'})
  await click(p,'commercial-search')
  http.post.mockResolvedValueOnce({...page,snapshotId:crypto.randomUUID()})
  await click(p,'commercial-next')
  expect(p.text()).toContain('不符')
  await click(p,'commercial-search')
  http.get.mockResolvedValueOnce(other)
  await click(p,'commercial-detail')
  expect(p.find('[data-test="commercial-add"]').exists()).toBe(false)
  let finish!:(v:CandidatePage)=>void
  http.post.mockImplementationOnce(()=>new Promise(r=>{finish=r}))
  await click(p,'commercial-search')
  await p.get('[data-test="commercial-line"]').setValue(props.lines[1]!.sources[0]!.grantId)
  finish(page)
  await flushPromises()
  expect(p.find('[data-test="commercial-detail"]').exists()).toBe(false)
})
it('改量、换版、撤字段动作和换身份使旧选择失效，七位尾数不能预览',async()=>{
  const p=open()
  await choose(p)
  await p.get('[data-test="commercial-quantity"]').setValue('1.00000001')
  expect(p.find('[data-test="conversion-preview"]').exists()).toBe(false)
  expect(p.get('[data-test="commercial-search"]').attributes('disabled')).toBeDefined()
  await p.setProps({lines:[{...props.lines[0]!,sources:[{...props.lines[0]!.sources[0]!,quantity:'1.00000001'}]}]})
  expect(p.text()).toContain('六位小数')
  await p.setProps({lines:props.lines})
  await choose(p)
  await p.setProps({revision:'3'})
  expect(p.find('[data-test="conversion-preview"]').exists()).toBe(false)
  await choose(p)
  newEpoch()
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(p.find('[data-test="conversion-preview"]').exists()).toBe(false)
  await choose(p)
  usePermissionStore().applyCurrent(permissions.filter(x=>x!=='pur-po:commercial.read'))
  await flushPromises()
  expect(p.text()).not.toContain(detail.supplierKey)
})
it('预览未回包卸载，同身份只查回，其他身份看不到，页面锁被占仍可展示已核对结果',async()=>{
  const p=open()
  await choose(p)
  http.post.mockImplementationOnce(()=>new Promise(()=>{}))
  await click(p,'conversion-preview')
  const key=saved()!
  expect(JSON.parse(localStorage.getItem(key)!)).toMatchObject({sent:true,body:writes()[0]![1]})
  p.unmount()
  Object.defineProperty(navigator,'locks',{configurable:true,value:{
    request:async (_:string,__:unknown,fn:(l:null)=>Promise<void>)=>fn(null)}})
  const next=open()
  await vi.waitFor(()=>expect(next.find('[data-test="conversion-result"]').exists()).toBe(true))
  expect(checks()).toHaveLength(1)
  expect(writes()).toHaveLength(1)
  expect(saved()).toBe(key)
  newEpoch()
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(next.text()).not.toContain(detail.supplierKey)
  expect(saved()).toBeUndefined()
})
it('丁二 同身份续期和等值刷新保留选择，换人作废并提示',async()=>{
  const p=open()
  await choose(p)
  window.dispatchEvent(new Event(AUTH_EVENT))
  await p.setProps({lines:structuredClone(props.lines)})
  expect(p.find('[data-test="conversion-preview"]').exists()).toBe(true)
  newEpoch()
  await flushPromises()
  expect(p.find('[data-test="conversion-preview"]').exists()).toBe(false)
  expect(p.text()).toContain('已清除')
})
it.each([['SOURCE_POLICY_MISMATCH','采购负责人'],['SOURCE_UNREGISTERED','来源负责人'],
  ['SOURCE_VERSION_CHANGED','计划负责人'],['SOURCE_VERIFICATION_RESTRICTED','申请人'],
  ['FIELD_INVALID','数量'],['COMMERCIAL_ORIGINAL_UNAVAILABLE','商业依据负责人']])('丁二 来源拒绝 %s 给出办理方向',async(code,reason)=>{
  const p=open()
  http.post.mockRejectedValueOnce({response:{status:422,data:{code}}})
  await click(p,'commercial-search')
  expect(p.text()).toContain(reason)
})
it('丁二 未明后读权已失，可再次核实后放弃无效果的预览',async()=>{
  const p=open()
  await choose(p)
  http.post.mockRejectedValueOnce(new Error('断线'))
  await click(p,'conversion-preview')
  const denied={response:{status:404,data:{code:'NOT_FOUND'}}}
  http.post.mockRejectedValueOnce(denied).mockRejectedValueOnce(denied)
  await click(p,'conversion-check')
  expect(saved()).toBeDefined()
  await click(p,'conversion-end')
  expect(saved()).toBeUndefined()
  expect(writes()).toHaveLength(1)
})
it('两侧同缺与单侧缺失均拒绝，逐个移除服务端返回的必需叶子',async()=>{
  function paths(value:unknown,prefix:string[]=[]):string[][]{
    return value && typeof value==='object'?Object.entries(value).flatMap(([k,v])=>paths(v,[...prefix,k])):[prefix]
  }
  function missing<T>(value:T,path:string[]){
    const copy=structuredClone(value)
    const owner=path.slice(0,-1).reduce((o,k)=>Reflect.get(o,k),copy as object)
    Reflect.deleteProperty(owner,path[path.length-1]!)
    return copy
  }
  for(const path of paths(view)){
    expect(await matchesPreview(missing(view,path),view.prId,intent,props.site),path.join('.')).toBe(false)
  }
  for(const path of paths(detail)){
    const first=missing(detail,path)
    expect(validDetail(first,page.items[0]!,props.site),path.join('.')).toBe(false)
    if(Object.hasOwn(page.items[0]!,path[0]!)) expect(validDetail(first,missing(page.items[0]!,path),props.site)).toBe(false)
  }
  for(const field of ['prLineId','quantity','uomCode','grantRef']){
    const broken=missing(intent,['allocations','0',field])
    const i=view.groups.findIndex(g=>g.allocations[0]!.prLineId===intent.allocations[0]!.prLineId)
    expect(await matchesPreview(view,view.prId,broken,props.site)).toBe(false)
    expect(await matchesPreview(missing(view,['groups',String(i),'allocations','0',field]),view.prId,broken,props.site)).toBe(false)
  }
})
it('网络中断后重试遇到撤权，保留原编号；再核对未登记才允许结束',async()=>{
  const p=open()
  await choose(p)
  http.post.mockRejectedValueOnce(new Error('断网'))
  await click(p,'conversion-preview')
  const key=saved()!
  const missing={state:'NOT_RECORDED',code:null,preview:null}
  http.post.mockResolvedValueOnce(missing)
  await click(p,'conversion-check')
  http.post.mockRejectedValueOnce({response:{status:404,data:{code:'NOT_FOUND'}}})
  await click(p,'conversion-retry')
  expect(writes()[0]![1]).toEqual(writes()[1]![1])
  expect(saved()).toBe(key)
  http.post.mockResolvedValueOnce(missing).mockResolvedValueOnce(missing)
  await click(p,'conversion-check')
  await click(p,'conversion-end')
  expect(checks()).toHaveLength(3)
  expect(saved()).toBeUndefined()
})
it('等待页面锁后先重读当前版本，另一窗口已换版就不再发出',async()=>{
  const p=open()
  await choose(p)
  http.get.mockResolvedValueOnce({...original,rowVersion:'AAAAAAAAAAE='})
  await click(p,'conversion-preview')
  expect(writes()).toHaveLength(0)
  expect(saved()).toBeUndefined()
  expect(p.text()).toContain('换版')
})
it.each([
  [400,'FIELD_INVALID',false],[404,'NOT_FOUND',false],[412,'VERSION_CHANGED',false],
  [422,'COMMERCIAL_SELECTION_MISMATCH',false],[409,'INTENT_PAYLOAD_CONFLICT',true],
  [503,'TECHNICAL_RETRY',true],[503,'OPERATIONS_OUTCOME_UNKNOWN',true],
] as const)('首次拒绝 %i %s 和未明后的拒绝分别保留编号',async(status,code,keep)=>{
  const rejected={response:{status,data:{code}}}
  const p=open()
  await choose(p)
  http.post.mockRejectedValueOnce(rejected)
  await click(p,'conversion-preview')
  expect(!!saved()).toBe(keep)
  p.unmount()
  localStorage.clear()
  const q=open()
  await choose(q)
  http.post.mockRejectedValueOnce(new Error('断线'))
  await click(q,'conversion-preview')
  const key=saved()
  http.post.mockResolvedValueOnce({state:'NOT_RECORDED',code:null,preview:null})
  await click(q,'conversion-check')
  http.post.mockRejectedValueOnce(rejected)
  await click(q,'conversion-retry')
  expect(saved()).toBe(key)
  expect(writes().at(-1)![1]).toEqual(writes().at(-2)![1])
})
it.each(['PREVIEW_EXPIRED','PREVIEW_MISMATCH','VERSION_CHANGED','INTENT_PAYLOAD_CONFLICT','PR_APPROVAL_REQUIRED'])(
  '原件已登记但 %s 时，核实两次后才能结束旧稿',async code=>{
    const p=open()
    await choose(p)
    http.post.mockRejectedValueOnce(new Error('断线'))
    await click(p,'conversion-preview')
    const key=saved()
    const reply={state:'RECORDED',code,preview:null}
    http.post.mockResolvedValueOnce(reply).mockRejectedValueOnce(new Error('断线'))
    await click(p,'conversion-check')
    await click(p,'conversion-end')
    expect(saved()).toBe(key)
    http.post.mockResolvedValueOnce(reply)
    await click(p,'conversion-end')
    expect(saved()).toBeUndefined()
    expect(writes()).toHaveLength(1)
  })
it('页面锁、存储和查回分别失败时，不发送新稿，不清未明记录',async()=>{
  const p=open()
  await choose(p)
  const locks=navigator.locks
  Object.defineProperty(navigator,'locks',{configurable:true,value:undefined})
  await click(p,'conversion-preview')
  expect(p.text()).toContain('不支持页面锁')
  Object.defineProperty(navigator,'locks',{configurable:true,value:locks})
  const blocked=vi.spyOn(Storage.prototype,'setItem').mockImplementation(()=>{throw new Error('不可用')})
  try{
    await click(p,'conversion-preview')
    expect(p.text()).toContain('存储不可用')
    expect(writes()).toHaveLength(0)
  }finally{blocked.mockRestore()}
  http.post.mockRejectedValueOnce(new Error('断线')).mockResolvedValueOnce({state:'REJECTED',code:'VERSION_CHANGED',preview:null})
  await click(p,'conversion-preview')
  await click(p,'conversion-check')
  expect(p.find('[data-test="conversion-end"]').exists()).toBe(true)
  expect(writes()).toHaveLength(1)
})
it('换身份清掉旧存档，迟到的预览回包不再采用',async()=>{
  const p=open()
  await choose(p)
  let finish!:(v:ConversionPreview)=>void
  http.post.mockImplementationOnce(()=>new Promise(r=>{finish=r}))
  await click(p,'conversion-preview')
  expect(saved()).toBeDefined()
  const result=await response(writes()[0]![1])
  newEpoch()
  window.dispatchEvent(new Event(AUTH_EVENT))
  finish(result)
  await flushPromises()
  expect(saved()).toBeUndefined()
  expect(p.find('[data-test="conversion-result"]').exists()).toBe(false)
})
it('丁二 执行前存原命令，失答重挂只查，换身份清理且本人能输入原号',async()=>{
  const p=open()
  const actions=[...permissions,'pur-pr:convert.execute','pur-pr:convert.recover','pur-po:create.prepare','pur-po:create.execute','pur-po:command.read']
  usePermissionStore().applyCurrent(actions)
  await flushPromises()
  await choose(p)
  await click(p,'conversion-preview')
  await vi.waitFor(()=>expect(p.find('[data-test="conversion-start"]').exists()).toBe(true))
  http.post.mockImplementationOnce(()=>new Promise(()=>{}))
  await click(p,'conversion-start')
  const posts=()=>http.post.mock.calls.filter(([url])=>url.endsWith('conversion-batches'))
  expect(posts()).toHaveLength(1)
  const body=posts()[0]![1]
  expect(body.previewToken).toBe(view.previewToken)
  const local=Object.keys(localStorage).find(k=>k.startsWith('cp6.pr.batch.v1/'))!
  expect(JSON.parse(localStorage.getItem(local)!)).toMatchObject({body,sent:true})
  p.unmount()
  http.get.mockRejectedValueOnce({response:{status:404}})
  const next=open()
  await flushPromises()
  expect(http.get.mock.calls.some(([url])=>url.endsWith('/commands/'+body.commandId))).toBe(true)
  expect(localStorage.getItem(local)).not.toBeNull()
  expect(posts()).toHaveLength(1)
  newEpoch()
  await flushPromises()
  expect(localStorage.getItem(local)).toBeNull()
  expect(next.text()).not.toContain(body.commandId)
  await next.get('[data-test="conversion-original-id"]').setValue(body.commandId.toUpperCase())
  await click(next,'conversion-original')
  expect(http.get.mock.calls.at(-1)?.[0]).toContain('/commands/'+body.commandId)
  expect(posts()).toHaveLength(1)
})
