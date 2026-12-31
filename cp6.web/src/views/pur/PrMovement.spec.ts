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
  expect(localStorage.getItem(key)).toBeNull()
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
it.each([['2.00000000','1.00000000',false],['1.99999999','1.00000001',true]] as const)(
  '拆分按钮读完整修订，按每个有效份额预览，提示六位精度并在改量后作废 %s',async(retained,moved,warn)=>{
  const p=page()
  await flushPromises()
  await p.get('[data-test="split"]').trigger('click')
  await vi.waitFor(()=>expect(p.findAll('[data-test="retained"]')).toHaveLength(2))
  for(const input of p.findAll('[data-test="retained"]')) await input.setValue(retained)
  for(const input of p.findAll('[data-test="new"]')) await input.setValue(moved)
  await p.get('[data-test="move-reason"]').setValue('分两次交付')
  api.post.mockImplementationOnce(async (_:string,i:import('./prMovement').Intent)=>{
    const b={free:'3.00000000',protected:'0.00000000',executed:'0.00000000',unknown:'0.00000000',returned:'0.00000000',blocked:'0.00000000'}
    const {legalEntityKey,siteKey,requesterRef,departmentRef,requestDate,remarks}=v
    return {previewToken:crypto.randomUUID(),intentDigest:v.contentDigest,expiresAt:new Date(Date.now()+600000).toISOString(),
      eligible:true,compatibilityIssues:[],invalidatesApproval:true,isExecutionPermit:false,
      conservation:v.lines.map(l=>({...l.sourceShares[0],authorized:l.quantity,balanced:true,before:b,after:b})),
      headProjections:i.targetHeads.map((t,n)=>({targetHeadKey:t.targetHeadKey,resultPrId:n?null:v.prId,resultPrNo:n?null:v.prNo,
        projectedHeader:{legalEntityKey,siteKey,requesterRef,departmentRef,requestDate,remarks},newRevisionProjection:null,
        projectedLines:v.lines.map(l=>({...l,quantity:n?moved:retained,sourceShares:l.sourceShares.map(s=>({...s,
          quantity:n?moved:retained,canonicalQuantity:n?moved:retained}))}))}))}
  })
  await p.get('[data-test="move-preview"]').trigger('click')
  await vi.waitFor(()=>expect(p.find('[data-test="move-confirm"]').exists()).toBe(true))
  expect(api.post).toHaveBeenCalledTimes(1)
  expect(api.post.mock.calls[0]![1].lines).toHaveLength(2)
  expect(p.text().includes('六位小数')).toBe(warn)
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
it('取消未送达，查无登记后本人结束，封存原号才清除存档',async()=>{
  const p=page()
  await flushPromises()
  await p.get('[data-test="cancel-pr"]').trigger('click')
  await p.get('[data-test="move-reason"]').setValue('不再需要')
  api.post.mockRejectedValueOnce(new Error('断线'))
  await p.get('[data-test="move-confirm"]').trigger('click')
  await flushPromises()
  const body=api.post.mock.calls[0]![1]
  const queryRef='/api/pur/pr/v1/commands/'+body.commandId+'?prId='+v.prId
  const absent={commandId:body.commandId,outcome:'NOT_OBSERVED',effect:'NONE_OBSERVED',resource:null,replayed:false,
    errorCode:'NOT_OBSERVED',recordedAt:v.createdAt,provesNoEffect:false,queryRef}
  const ended={...absent,outcome:'CANCELLED_NO_EFFECT',effect:'CANCEL_ABANDONED',errorCode:null,
    resource:{kind:'REQUEST',id:v.prId,businessRevision:v.businessRevision,rowVersion:v.rowVersion}}
  api.get.mockResolvedValue({kind:'COMMAND',result:absent})
  await p.get('[data-test="move-query"]').trigger('click')
  await flushPromises()
  api.post.mockImplementation(async()=>{
    api.get.mockResolvedValue({kind:'COMMAND',result:{...ended,replayed:true}})
    return ended
  })
  await p.get('[data-test="move-end"]').trigger('click')
  await flushPromises()
  expect(api.post.mock.calls[1]![1]).toMatchObject({action:'END',commandId:body.commandId,original:body})
  expect(Object.keys(localStorage).some(k=>k.startsWith('cp6.pr.movement.'))).toBe(false)
  expect(p.text()).toContain('申请未取消')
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
  const target={prId:crypto.randomUUID(),prNo:'PR-新申请',businessRevision:'1'}
  const source={prId:v.prId,prNo:v.prNo,businessRevision:v.businessRevision}
  const zero='0.00000000'
  const roots=v.lines.map(l=>{
    const share=l.sourceShares[0]!
    return {rootOwner:share.rootOwner,rootKey:share.rootKey,generation:share.generation,canonicalUom:l.uomCode,
      authorized:l.quantity,free:l.quantity,protected:zero,executed:zero,unknown:zero,blocked:zero,returned:zero,balanced:true,
      shares:[{...share,...target,state:'FREE',blockedFromState:null,parentGrantRef:null,lineageRef:null,claimRef:null,executionRef:null}]}
  })
  api.get.mockResolvedValueOnce({prId:v.prId,businessRevision:v.businessRevision,asOf:v.createdAt,coverage:'COMPLETE',
    roots,issues:[],claimRefs:[claim],executionRefs:[],lineageRefs:[],dispositionRefs:[release],links:[{source,target,kind:'SPLIT'}]})
  await p.get('[data-test="ledger"]').trigger('click')
  await flushPromises()
  expect(p.text()).toContain(claim.id)
  expect(p.text()).toContain(release.id)
  expect(p.text()).toContain('拆分至')
  expect(p.get('a[href="?sourcePrId='+target.prId+'"]').text()).toContain(target.prNo)
})

it('两张多物料申请按单号合并，预览分行原因并按原稿确认',async()=>{
  const second=structuredClone(v)
  second.prId=crypto.randomUUID()
  second.prNo='PR-202612-002'
  const body=JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(v.canonicalBytesBase64),c=>c.charCodeAt(0))))
  body.prId=second.prId
  second.lines.forEach((l,i)=>{
    l.prLineId=crypto.randomUUID()
    l.sourceShares[0]!.grantRef.id=crypto.randomUUID()
    if(i===0) l.requiredDate='2026-12-24'
    else {
      l.itemKey='滚轮'
      l.technicalBasis.itemKey=l.itemKey
      l.sourceShares[0]!.technicalBasis.itemKey=l.itemKey
    }
  })
  body.lines=second.lines
  const bytes=new TextEncoder().encode(JSON.stringify(body))
  second.canonicalBytesBase64=btoa(String.fromCharCode(...bytes))
  second.contentDigest.value=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)),x=>x.toString(16).padStart(2,'0')).join('')
  let result:unknown
  api.get.mockImplementation(async (url:string)=>{
    if(url.includes('/commands/')) return {kind:'RESTRUCTURE',result}
    if(url.includes('/by-number')) return second
    if(url.includes('/validation')) return {...fixture.validation,prId:second.prId,contentDigest:second.contentDigest}
    if(url.includes(second.prId)) return second
    return url.includes('/revisions/')?v:report
  })
  api.post.mockImplementationOnce(async (_:string,i:import('./prMovement').Intent)=>{
    const b={free:'3.00000000',protected:'0.00000000',executed:'0.00000000',unknown:'0.00000000',returned:'0.00000000',blocked:'0.00000000'}
    const {legalEntityKey,siteKey,requesterRef,departmentRef,requestDate,remarks}=v
    const lines=[...v.lines,...second.lines]
    const groups=new Map<string,typeof lines>()
    i.lines.forEach((x,n)=>{
      const key=x.targets[0]!.targetLineKey
      groups.set(key,[...groups.get(key)??[],lines[n]!])
    })
    return {previewToken:crypto.randomUUID(),intentDigest:v.contentDigest,expiresAt:new Date(Date.now()+600000).toISOString(),
      eligible:true,compatibilityIssues:[],invalidatesApproval:false,isExecutionPermit:false,
      conservation:lines.map(l=>({...l.sourceShares[0],authorized:l.quantity,balanced:true,before:b,after:b})),
      headProjections:[{targetHeadKey:'new',resultPrId:null,resultPrNo:null,
        projectedHeader:{legalEntityKey,siteKey,requesterRef,departmentRef,requestDate,remarks},newRevisionProjection:null,
        projectedLines:[...groups.values()].map((g,n)=>({...g[0],lineNo:n+1,quantity:(g.length*3).toFixed(8),
          sourceShares:g.flatMap(l=>l.sourceShares)}))}]}
  }).mockImplementationOnce(async (_:string,input:{commandId:string})=>{
    const id=input.commandId
    const command={commandId:id,outcome:'SUCCEEDED',effect:'PR_RESTRUCTURED',replayed:false,errorCode:null,recordedAt:v.createdAt,
      queryRef:'/api/pur/pr/v1/commands/'+id+'?prId='+v.prId,resource:{kind:'RESTRUCTURE',id,businessRevision:null,rowVersion:null}}
    const answer={schema:'pur.pr.restructure-result/1.0',command,headResults:[{targetHeadKey:'new',prId:crypto.randomUUID(),
      prNo:'PR-合并完成',businessRevision:'1',rowVersion:v.rowVersion,documentState:'DRAFT',approval:'NOT_SUBMITTED'}]}
    result={...answer,command:{...command,replayed:true}}
    return answer
  })
  const p=page()
  await flushPromises()
  await p.get('[data-test="merge"]').trigger('click')
  await p.get('[data-test="merge-ids"]').setValue(second.prNo)
  await p.get('[data-test="move-reason"]').setValue('合并采购')
  await p.get('[data-test="move-preview"]').trigger('click')
  await vi.waitFor(()=>expect(p.find('[data-test="move-confirm"]').exists()).toBe(true))
  expect(p.text()).toContain('日期不同')
  expect(p.text()).toContain('物料不同')
  expect(p.text()).toContain('滚轮')
  await p.get('[data-test="move-confirm"]').trigger('click')
  await vi.waitFor(()=>expect(p.text()).toContain('PR-合并完成'))
  expect(api.post).toHaveBeenCalledTimes(2)
})

it('六十行只有完整相同的行可以合并',async()=>{
  const {intent}=await import('./prMovement')
  const make=()=>({...v,prId:crypto.randomUUID(),lines:Array.from({length:30},(_,i)=>
    ({...v.lines[0]!,prLineId:crypto.randomUUID(),itemKey:'物料'+i,lineNo:i+1}))})
  const a=make(),b=make()
  b.lines[0]!.requiredDate='2026-12-25'
  b.lines[1]!.requiredDateConstraint='HARD'
  const planned=intent([a,b] as unknown as import('./prRevision').Revision[],{},'合并')
  expect(new Set(planned.lines.map(l=>l.targets[0]!.targetLineKey)).size).toBe(32)
})

it.each(['ESTIMATE_STALE','SUPPLIER_STALE','DATE_UNKNOWN','TECHNICAL_BASIS_BLOCKED','TECHNICAL_BASIS_UNRESOLVED',
  'SOURCE_VERSION_CHANGED','SOURCE_UNREGISTERED','SOURCE_POLICY_MISMATCH','SOURCE_VERIFICATION_RESTRICTED',
  'DOCUMENT_NOT_MOVABLE','APPROVAL_AUTHORITY_CHANGED','SNAPSHOT_SCHEMA_INVALID','CANCEL_EVIDENCE_UNAVAILABLE',
  'PREVIEW_MISMATCH','SOURCE_UNPROVEN','SOURCE_RETURN_UNCONFIRMED','QUANTITY_NOT_EXACT','SHARE_NOT_MOVABLE',
  'CANCELLATION_REQUIRES_PO_DISPOSITION','FIELD_INVALID','LEGACY_EVIDENCE_INSUFFICIENT','PREVIEW_ALREADY_CONSUMED',
  'INTENT_PAYLOAD_CONFLICT','IDEMPOTENCY_KEY_INVALID','PR_SHARE_SUPERSEDED','PRECONDITION_REQUIRED','VERSION_CHANGED',
  'PREVIEW_EXPIRED','MANUAL_SOURCE_AUTHORITY_UNRESOLVED','NOT_CONFIGURED','NUMBER_RANGE_EXHAUSTED',
  'OWNER_PROTOCOL_NOT_READY','OWNER_CONTEXT_CHANGED','SOURCE_ALLOCATION_IDENTITY_CONFLICT','CANCEL_ALREADY_RESOLVED',
  'OWNER_PARTICIPANT_UNPROVEN','PLAN_HEADER_AUTHORITY_UNRESOLVED','PEGGING_QUANTITY_MISMATCH',
  'SOURCE_VERSION_CONFLICT','ORIGINAL_UNAVAILABLE','REVISION_UNAVAILABLE','AUTHORITY_FENCE_UNAVAILABLE','TECHNICAL_RETRY'])('业务拒绝 %s 按原因说明下一步',async code=>{
  const p=page()
  await flushPromises()
  await p.get('[data-test="cancel-pr"]').trigger('click')
  await p.get('[data-test="move-reason"]').setValue('核对原因')
  api.post.mockRejectedValueOnce({response:{status:422,data:{status:422,code,errors:code==='FIELD_INVALID'?
    [{field:'sourceHeads[1].departmentRef'},{field:'lines[2].requiredDate'}]:[]}}})
  await p.get('[data-test="move-confirm"]').trigger('click')
  await flushPromises()
  expect(p.text()).not.toMatch(/请核对原因后|核对网络和权限|结果未明/)
  if(code==='FIELD_INVALID'){
    expect(p.text()).toContain('部门（sourceHeads[1].departmentRef）')
    expect(p.text()).toContain('交期（lines[2].requiredDate）')
  }
  if(code==='CANCEL_EVIDENCE_UNAVAILABLE') expect(p.text()).toContain('采购订单')
})

it('换人重开待办仍可按服务端编号撤回，已合并的原单提示查看去向',async()=>{
  const cancelWork={commandId:crypto.randomUUID(),registeredAt:v.createdAt,registeredBy:v.createdBy,registeredByName:'采购经办甲',
    waitingFor:['PO_EXECUTE','PO_WORKER','SOURCE_CLAIM']}
  api.get.mockResolvedValue({...report,documentState:'CANCEL_PENDING',cancelWork})
  const p=page()
  await flushPromises()
  expect(p.text()).toContain(cancelWork.commandId)
  expect(p.text()).toContain(cancelWork.registeredByName)
  expect(p.text()).not.toContain(cancelWork.registeredBy)
  expect(p.find('[data-test="resume-cancel"]').exists()).toBe(true)
  await p.get('[data-test="withdraw-cancel"]').trigger('click')
  await flushPromises()
  expect(api.post.mock.calls[0]![1]).toMatchObject({commandId:cancelWork.commandId,action:'WITHDRAW',expectedRowVersion:v.rowVersion})
  p.unmount()
  api.get.mockResolvedValue({...report,documentState:'SUPERSEDED_BY_MERGE',blockers:['SHARE_INCONSISTENT']})
  const merged=page()
  await flushPromises()
  expect(merged.text()).toContain('已合并')
  expect(merged.text()).not.toContain('份额记录不一致')
})

it('无证明方明确告知占用编号与人，未明后的重试保留原号及冲突字段',async()=>{
  const holder={grantId:crypto.randomUUID(),claimId:crypto.randomUUID(),heldBy:crypto.randomUUID(),state:'PROTECTED'}
  const p=page()
  await flushPromises()
  await p.get('[data-test="cancel-pr"]').trigger('click')
  await p.get('[data-test="move-reason"]').setValue('取消')
  api.post.mockRejectedValueOnce({response:{status:409,data:{status:409,code:'CANCEL_EVIDENCE_UNAVAILABLE',holders:[holder]}}})
  await p.get('[data-test="move-confirm"]').trigger('click')
  await flushPromises()
  expect(p.text()).toContain(holder.claimId)
  expect(p.text()).toContain(holder.heldBy)
  expect(p.find('[data-test="move-query"]').exists()).toBe(false)
  api.post.mockRejectedValueOnce(new Error('断线'))
  await p.get('[data-test="move-confirm"]').trigger('click')
  await flushPromises()
  const id=api.post.mock.calls.at(-1)![1].commandId
  api.get.mockResolvedValueOnce({kind:'COMMAND',result:{commandId:id,outcome:'NOT_OBSERVED',resource:null,effect:'NONE_OBSERVED',
    replayed:false,provesNoEffect:false,errorCode:'NOT_OBSERVED',recordedAt:v.createdAt,queryRef:'/api/pur/pr/v1/commands/'+id+'?prId='+v.prId}})
  await p.get('[data-test="move-query"]').trigger('click')
  await flushPromises()
  api.post.mockRejectedValueOnce({response:{status:422,data:{status:422,code:'FIELD_INVALID',errors:[{field:'lines[1].purpose'}]}}})
  await p.get('[data-test="move-retry"]').trigger('click')
  await flushPromises()
  expect(p.text()).toContain('用途（lines[1].purpose）')
  expect(p.text()).toContain(id)
})
it('调价在已批准申请只提示，缺登记人或证明方时不显示接手按钮',async()=>{
  api.get.mockResolvedValue({...report,documentState:'APPROVED',approval:'APPLIED',warnings:['ESTIMATE_STALE','SUPPLIER_STALE']})
  const p=page()
  await flushPromises()
  expect(p.text()).toContain('估价已更新，已批准采购可继续')
  expect(p.text()).toContain('建议供应商选项已更新')
  api.get.mockResolvedValue({...report,documentState:'CANCEL_PENDING',cancelWork:{commandId:crypto.randomUUID(),registeredAt:v.createdAt}})
  await p.get('[data-test="refresh-readiness"]').trigger('click')
  await flushPromises()
  expect(p.text()).toContain('申请内容不完整')
  expect(p.find('[data-test="resume-cancel"]').exists()).toBe(false)
})
