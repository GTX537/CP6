// @vitest-environment jsdom
import { mount, flushPromises, enableAutoUnmount } from '@vue/test-utils'
import { beforeEach, afterEach, it, vi, expect } from 'vitest'
import { createI18n } from 'vue-i18n'
import { createPinia, setActivePinia } from 'pinia'
import { webcrypto } from 'node:crypto'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, newEpoch } from '@/auth/identity'
import PrReadiness from './PrReadiness.vue'
import fixture from './PrRevision.fixture.json'

const api=vi.hoisted(()=>({get:vi.fn(),post:vi.fn()}))
vi.mock('@/api/http',()=>({default:api}))
vi.mock('@/api/sys/rolePerm',()=>({rolePermApi:{myActions:vi.fn()}}))
const v=fixture.before
const report={...v,documentState:'DRAFT',approval:'NOT_SUBMITTED',asOf:v.createdAt,canSubmit:false,
  blockers:['APPROVAL_SOURCE_MISSING'],lines:v.lines.map(l=>({...l,blockers:[],sources:[],
    protected:'0.00000000',executed:'0.00000000',remaining:l.quantity,estimateAmount:null,
    currencyCode:null,priceUom:null,estimateReason:'PLAN_ESTIMATE_NOT_PROVIDED'}))}
function page(){
  const pinia=createPinia()
  setActivePinia(pinia)
  usePermissionStore().applyCurrent(['pur-pr:query','pur-pr:source.read','pur-pr:history.read','pur-pr:cancel','pur-pr:restructure'])
  return mount(PrReadiness,{props:{prId:v.prId.toUpperCase()},global:{plugins:[pinia,
    createI18n({legacy:false,locale:'zh-CN',missingWarn:false,fallbackWarn:false})],stubs:{PrRevision:true,PrDecision:true}}})
}
enableAutoUnmount(afterEach)
beforeEach(()=>{
  vi.resetAllMocks()
  localStorage.clear()
  if(!crypto.subtle) Object.defineProperty(crypto,'subtle',{configurable:true,value:webcrypto.subtle})
  Object.defineProperty(navigator,'locks',{configurable:true,value:{
    request:async (_:string,__:unknown,fn:(l:object)=>Promise<void>)=>fn({})}})
  api.get.mockImplementation(async (url:string)=>url.includes('/revisions/') ? v : report)
})
it('登记申请从真实按钮打开来源账、拆合和取消，取消发出前保存原编号，重进只查',async()=>{
  let resolve!:(v:unknown)=>void
  api.post.mockImplementation(()=>new Promise(r=>{resolve=r}))
  const first=page()
  await flushPromises()
  expect(first.find('[data-test="ledger"]').exists()).toBe(true)
  expect(first.find('[data-test="split"]').exists()).toBe(true)
  expect(first.find('[data-test="merge"]').exists()).toBe(true)
  await first.get('[data-test="cancel-pr"]').trigger('click')
  await first.get('[data-test="move-reason"]').setValue('取消整单')
  await first.get('[data-test="move-confirm"]').trigger('click')
  await vi.waitFor(()=>expect(api.post).toHaveBeenCalledTimes(1))
  const body=api.post.mock.calls[0]![1]
  const key=Object.keys(localStorage).find(k=>k.startsWith('cp6.pr.movement.'))!
  expect(JSON.parse(localStorage.getItem(key)!).body).toEqual(body)
  first.unmount()
  const second=page()
  await flushPromises()
  expect(api.get.mock.calls.some(([url])=>url.includes('/commands/'+body.commandId))).toBe(true)
  expect(api.post).toHaveBeenCalledTimes(1)
  expect(second.text()).toContain(body.commandId)
  newEpoch()
  window.dispatchEvent(new Event(AUTH_EVENT))
  resolve({outcome:'SUCCEEDED'})
  await flushPromises()
  expect(second.text()).not.toContain(body.commandId)
  expect(localStorage.getItem(key)).toBeTruthy()
})

it('存储不可用时只允许查看，不发送取消',async()=>{
  const p=page()
  await flushPromises()
  const fail=vi.spyOn(Storage.prototype,'setItem').mockImplementation(()=>{throw new Error('不可用')})
  try {
    await p.get('[data-test="cancel-pr"]').trigger('click')
    await p.get('[data-test="move-reason"]').setValue('取消申请')
    await p.get('[data-test="move-confirm"]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    expect(p.text()).toContain('存储不可用')
  } finally {fail.mockRestore()}
})
it('迟到的账页在另一张申请已打开后不能覆盖页面',async()=>{
  const p=page()
  await flushPromises()
  let finish!:(data:unknown)=>void
  api.get.mockImplementationOnce(()=>new Promise(resolve=>{finish=resolve}))
  await p.get('[data-test="ledger"]').trigger('click')
  await flushPromises()
  const next=crypto.randomUUID()
  api.get.mockResolvedValue({...report,prId:next,prNo:'下一张申请'})
  await p.setProps({prId:next})
  await flushPromises()
  finish({prId:v.prId,businessRevision:v.businessRevision,coverage:'UNPROVEN',roots:null,issues:[],
    claimRefs:null,executionRefs:null,dispositionRefs:null,lineageRefs:null,asOf:v.createdAt})
  await flushPromises()
  expect(p.text()).toContain('下一张申请')
  expect(p.text()).not.toContain('份额证据不完整')
})
it('没有页面锁时仍能查原件，但不能发送新命令',async()=>{
  Object.defineProperty(navigator,'locks',{configurable:true,value:undefined})
  const p=page()
  await flushPromises()
  await p.get('[data-test="cancel-pr"]').trigger('click')
  await p.get('[data-test="move-reason"]').setValue('取消申请')
  await p.get('[data-test="move-confirm"]').trigger('click')
  await flushPromises()
  expect(api.post).not.toHaveBeenCalled()
  expect(p.text()).toContain('页面锁')
})

it('回执按值核对标识，缺失相同字段、空值或另一目标均不相等',async()=>{
  const {matchMovement,query}=await import('./prMovement')
  const commandId=crypto.randomUUID()
  const p={stamp:'隔离样本',kind:'cancel' as const,sent:true as const,prId:v.prId,revision:'1',
    body:{schema:'pur.pr/1.0' as const,commandId,reason:'取消',expectedRowVersion:v.rowVersion}}
  const result={commandId:commandId.toUpperCase(),outcome:'SUCCEEDED',effect:'CANCELLED',replayed:false,errorCode:null,
    recordedAt:v.createdAt,queryRef:'/api'+query(p),resource:{kind:'REQUEST',id:v.prId,businessRevision:'2',rowVersion:'AAAAAAAAAAI='}}
  expect(matchMovement(p,result)).toBe(true)
  expect(matchMovement(p,{...result,resource:{...result.resource,id:crypto.randomUUID()}})).toBe(false)
  for(const val of [undefined,null,'',NaN]){
    const intent=structuredClone(p),answer=structuredClone(result)
    Reflect.set(intent.body,'commandId',val)
    Reflect.set(answer,'commandId',val)
    expect(matchMovement(intent,answer)).toBe(false)
    expect(matchMovement(intent,result)).toBe(false)
    expect(matchMovement(p,answer)).toBe(false)
  }
  for(const key of Object.keys(result.resource)){
    const answer=structuredClone(result)
    Reflect.deleteProperty(answer.resource,key)
    expect(matchMovement(p,answer)).toBe(false)
  }
})
it('拆分按钮读完整修订，按每个有效份额预览，改数量立即作废旧预览',async()=>{
  const p=page()
  await flushPromises()
  await p.get('[data-test="split"]').trigger('click')
  await vi.waitFor(()=>expect(p.findAll('[data-test="retained"]')).toHaveLength(2))
  for(const input of p.findAll('[data-test="retained"]')) await input.setValue('2')
  for(const input of p.findAll('[data-test="new"]')) await input.setValue('1')
  await p.get('[data-test="move-reason"]').setValue('分两次交付')
  api.post.mockImplementationOnce(async (_:string,i:import('./prMovement').Intent)=>{
    const b={free:'3.00000000',protected:'0.00000000',executed:'0.00000000',unknown:'0.00000000',returned:'0.00000000',blocked:'0.00000000'}
    const {legalEntityKey,siteKey,requesterRef,departmentRef,requestDate,remarks}=v
    return {previewToken:crypto.randomUUID(),intentDigest:v.contentDigest,expiresAt:new Date(Date.now()+600000).toISOString(),
      eligible:true,compatibilityIssues:[],invalidatesApproval:true,isExecutionPermit:false,
      conservation:v.lines.map(l=>({...l.sourceShares[0],authorized:l.quantity,balanced:true,before:b,after:b})),
      headProjections:i.targetHeads.map((t,n)=>({targetHeadKey:t.targetHeadKey,resultPrId:n?null:v.prId,resultPrNo:n?null:v.prNo,
        projectedHeader:{legalEntityKey,siteKey,requesterRef,departmentRef,requestDate,remarks},newRevisionProjection:null,
        projectedLines:v.lines.map(l=>({...l,quantity:n?'1.00000000':'2.00000000',sourceShares:l.sourceShares.map(s=>({...s,
          quantity:n?'1.00000000':'2.00000000',canonicalQuantity:n?'1.00000000':'2.00000000'}))}))}))}
  })
  await p.get('[data-test="move-preview"]').trigger('click')
  await vi.waitFor(()=>expect(p.find('[data-test="move-confirm"]').exists()).toBe(true))
  expect(api.post).toHaveBeenCalledTimes(1)
  expect(api.post.mock.calls[0]![1].lines).toHaveLength(2)
  await p.get('[data-test="retained"]').setValue('1.25')
  expect(p.find('[data-test="move-confirm"]').exists()).toBe(false)
})

const replies=[
  [409,'INTENT_PAYLOAD_CONFLICT',true],[409,'CANCELLATION_REQUIRES_PO_DISPOSITION',false],
  [503,'TECHNICAL_RETRY',true],[503,'AUTHORITY_FENCE_UNAVAILABLE',true],[0,'OFFLINE',true],
  [404,'NOT_FOUND',false],[403,'NOT_AUTHORIZED',true],[422,'SOURCE_UNREGISTERED',false],
  [410,'PREVIEW_EXPIRED',false],[412,'VERSION_CHANGED',false],
] as const
it.each(replies)('首次答复 %s %s 与未明后的重试分别处理原编号',async(status,code,keep)=>{
  const error=status?{response:{status,data:{status,code}}}:new Error('断线')
  async function attempt(fail:unknown){
    const p=page()
    await flushPromises()
    await p.get('[data-test="cancel-pr"]').trigger('click')
    await p.get('[data-test="move-reason"]').setValue('取消整单')
    api.post.mockRejectedValueOnce(fail)
    await p.get('[data-test="move-confirm"]').trigger('click')
    await flushPromises()
    return p
  }
  const key=()=>Object.keys(localStorage).find(k=>k.startsWith('cp6.pr.movement.'))
  const initial=await attempt(error)
  expect(!!key()).toBe(keep)
  initial.unmount()
  localStorage.clear()
  const retry=await attempt(new Error('断线'))
  const stored=localStorage.getItem(key()!)!
  const prior=JSON.parse(stored)
  const commandId=prior.body.commandId
  const result={commandId,outcome:'NOT_OBSERVED',effect:'NONE_OBSERVED',resource:null,replayed:false,errorCode:'NOT_OBSERVED',
    recordedAt:v.createdAt,provesNoEffect:false,queryRef:'/api/pur/pr/v1/commands/'+commandId+'?prId='+prior.prId}
  api.get.mockResolvedValueOnce({kind:'COMMAND',result})
  await retry.get('[data-test="move-query"]').trigger('click')
  await flushPromises()
  api.post.mockRejectedValueOnce(error)
  await retry.get('[data-test="move-retry"]').trigger('click')
  await flushPromises()
  expect(api.post.mock.calls.at(-1)![1]).toEqual(prior.body)
  expect(localStorage.getItem(key()!)).toEqual(stored)
})
it('提交锁中若已换版就不发送，原编号不存在也不能继续旧稿',async()=>{
  const p=page()
  await flushPromises()
  await p.get('[data-test="cancel-pr"]').trigger('click')
  await p.get('[data-test="move-reason"]').setValue('取消整单')
  api.get.mockResolvedValueOnce({...v,rowVersion:'AAAAAAAAAAI='})
  await p.get('[data-test="move-confirm"]').trigger('click')
  await flushPromises()
  expect(api.post).not.toHaveBeenCalled()
  expect(p.text()).toContain('已变化')
})
it('来源账、预览和拒绝都要求 no-store',async()=>{
  const {cache}=await import('./prDecision')
  const parse=cache.transformResponse[0]!
  expect(()=>parse('{"status":412}',{})).toThrow()
  expect(()=>parse('{"status":404}',{'cache-control':'private'})).toThrow()
  expect(parse('{"status":422}',{'cache-control':'no-store'})).toEqual({status:422})
})

it('首答成功但核对读失败仍保留原编号，重载后核对同体并清除',async()=>{
  let result:Record<string,unknown>
  const p=page()
  await flushPromises()
  await p.get('[data-test="cancel-pr"]').trigger('click')
  await p.get('[data-test="move-reason"]').setValue('取消')
  api.post.mockImplementationOnce(async (_:string,body:{commandId:string})=>{
    result={commandId:body.commandId,outcome:'SUCCEEDED',effect:'CANCELLED',replayed:false,errorCode:null,recordedAt:v.createdAt,
      resource:{kind:'REQUEST',id:v.prId,businessRevision:'2',rowVersion:'AAAAAAAAAAI='},
      queryRef:'/api/pur/pr/v1/commands/'+body.commandId+'?prId='+v.prId}
    api.get.mockRejectedValueOnce(new Error('回读中断'))
    return result
  })
  await p.get('[data-test="move-confirm"]').trigger('click')
  await flushPromises()
  const key=Object.keys(localStorage).find(k=>k.startsWith('cp6.pr.movement.'))!
  expect(localStorage.getItem(key)).toBeTruthy()
  p.unmount()
  const replay={...result!,replayed:true}
  api.get.mockImplementation(async(url:string)=>url.includes('/commands/')?{kind:'COMMAND',result:replay}:report)
  api.post.mockResolvedValueOnce(replay)
  const next=page()
  await flushPromises()
  expect(api.post.mock.calls[1]![0]).toContain('/check')
  expect(next.text()).toContain('申请已取消')
  expect(localStorage.getItem(key)).toBeNull()
})
it('异体目标或同缺映射键不能清除拆合原件',async()=>{
  const {matchMovement,query}=await import('./prMovement')
  const commandId=crypto.randomUUID()
  const p={stamp:'隔离样本',kind:'restructure/confirm' as const,sent:true as const,prId:v.prId,revision:'1',
    targets:[{key:'new',id:null}],body:{schema:'pur.pr/1.0' as const,commandId,previewToken:crypto.randomUUID(),intentDigest:v.contentDigest,
      sourceHeads:[v.prId,crypto.randomUUID()].map(prId=>({prId,expectedBusinessRevision:'1',expectedRowVersion:v.rowVersion}))}}
  const result={schema:'pur.pr.restructure-result/1.0',command:{commandId,outcome:'SUCCEEDED',effect:'PR_RESTRUCTURED',replayed:false,
    errorCode:null,recordedAt:v.createdAt,queryRef:'/api'+query(p),resource:{kind:'RESTRUCTURE',id:commandId,businessRevision:null,rowVersion:null}},
    headResults:[{targetHeadKey:'new',prId:crypto.randomUUID() as string,prNo:'模拟新申请',businessRevision:'1',rowVersion:v.rowVersion,
      documentState:'DRAFT' as const,approval:'NOT_SUBMITTED' as const}]}
  expect(matchMovement(p,result)).toBe(true)
  for(const key of Object.keys(result.headResults[0]!)){
    const changed=structuredClone(result)
    Reflect.deleteProperty(changed.headResults[0]!,key)
    expect(matchMovement(p,changed)).toBe(false)
  }
  result.headResults[0]!.prId=v.prId
  expect(matchMovement(p,result)).toBe(false)
  Reflect.deleteProperty(result.headResults[0]!,'targetHeadKey')
  Reflect.deleteProperty(p.targets[0]!,'key')
  expect(matchMovement(p,result)).toBe(false)
})

it('来源账在当前叶已空闲时仍能查到原占用和解除编号',async()=>{
  const p=page()
  await flushPromises()
  const ref=()=>({owner:'Main Procurement',id:crypto.randomUUID(),version:'1'})
  const claim=ref(),release=ref()
  const zero='0.00000000'
  const roots=v.lines.map(l=>{
    const share=l.sourceShares[0]!
    return {rootOwner:share.rootOwner,rootKey:share.rootKey,generation:share.generation,canonicalUom:l.uomCode,
      authorized:l.quantity,free:l.quantity,protected:zero,executed:zero,unknown:zero,blocked:zero,returned:zero,balanced:true,
      shares:[{...share,state:'FREE',blockedFromState:null,parentGrantRef:null,lineageRef:null,claimRef:null,executionRef:null}]}
  })
  api.get.mockResolvedValueOnce({prId:v.prId,businessRevision:v.businessRevision,asOf:v.createdAt,coverage:'COMPLETE',
    roots,issues:[],claimRefs:[claim],executionRefs:[],lineageRefs:[],dispositionRefs:[release]})
  await p.get('[data-test="ledger"]').trigger('click')
  await flushPromises()
  expect(p.text()).toContain(claim.id)
  expect(p.text()).toContain(release.id)
})
