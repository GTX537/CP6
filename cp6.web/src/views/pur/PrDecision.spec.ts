// @vitest-environment jsdom
import { mount, flushPromises, enableAutoUnmount } from '@vue/test-utils'
import { beforeEach, afterEach, it, vi, expect } from 'vitest'
import { createI18n } from 'vue-i18n'
import { createPinia, setActivePinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import PrDecision from './PrDecision.vue'
import { matchWithdrawal, type Intent } from './prDecision'
import fixture from './PrDecision.fixture.json'

const api = vi.hoisted(() => ({ get:vi.fn(), post:vi.fn() }))
vi.mock('@/api/http', () => ({ default:api }))
vi.mock('@/api/sys/rolePerm', () => ({ rolePermApi:{ myActions:vi.fn() } }))
const { ctx,view,result }=fixture
const taskId='bc290000-0000-4000-8000-000000000007'
const task={ taskId, instanceId:view.instanceId, taskStatus:0, instanceStatus:0, taskRowVersion:'AAAAAAAAAAI=', instanceRowVersion:'AAAAAAAAAAM=' }
const subject={ subject:{ ...ctx.oaSubjectQuery, businessRevision:ctx.businessRevision, contentDigest:ctx.contentDigest },
  policy:{ ref:ctx.policyRef,version:ctx.policyRef.version,digest:ctx.policyDigest }, submissionId:view.submissionId,
  instanceId:view.instanceId, roundId:view.round, myTask:task, workflowState:'RUNNING' }
const base='/pur/pr/v1/requests/'+ctx.prId
function show() {
  const pinia=createPinia()
  setActivePinia(pinia)
  usePermissionStore().applyCurrent(['pur-pr:query','pur-pr:approval.read','pur-pr:withdraw'])
  return mount(PrDecision,{ props:{ prId:ctx.prId,revision:ctx.businessRevision,rowVersion:ctx.rowVersion },
    global:{ plugins:[pinia,createI18n({legacy:false,locale:'zh-CN',missingWarn:false,fallbackWarn:false})] } })
}
async function opened() {
  const page=show()
  await page.get('[data-test="pr-approval"]').trigger('click')
  await flushPromises()
  return page
}
enableAutoUnmount(afterEach)
afterEach(()=>vi.restoreAllMocks())
beforeEach(()=>{
  localStorage.clear()
  vi.resetAllMocks()
  identityStamp()
  Object.defineProperty(navigator,'locks',{ configurable:true,value:{
    request:async (_:string,__:unknown,work:(lock:object)=>Promise<void>)=>work({}) } })
  api.get.mockImplementation(async (path:string)=>{
    if(path===base+'/approval-context') return ctx
    if(path===base+'/approval-view') return view
    if(path==='/oa/app/v2/subject-view') return subject
    if(path.endsWith('/my-task')) return task
    throw new Error('未知查询')
  })
})

it('只对自己的当前任务提交双版本，412 重新核实上下文并保留旧请求原文',async()=>{
  const page=await opened()
  const paths=api.get.mock.calls.map(c=>c[0])
  expect(paths[0]).toBe(base+'/approval-context')
  expect(paths.indexOf('/oa/app/v2/subject-view')).toBeGreaterThan(0)
  expect(paths.at(-1)).toContain('/my-task')
  api.post.mockRejectedValueOnce({response:{status:412,data:{code:'PRECONDITION_FAILED'}}})
  await page.get('[data-test="approval-reason"]').setValue('当前任务意见')
  await page.get('[data-test="approve"]').trigger('click')
  await flushPromises()
  expect(api.post).toHaveBeenCalledTimes(1)
  expect(api.post.mock.calls[0]).toEqual(['/oa/tasks/'+taskId+'/decision',
    expect.objectContaining({ decision:'approve',comment:'当前任务意见',taskRowVersion:task.taskRowVersion,instanceRowVersion:task.instanceRowVersion }),
    expect.objectContaining({ headers:expect.objectContaining({ 'If-Match':'"'+task.taskRowVersion+'"' }) })])
  expect(api.get.mock.calls.filter(c=>c[0]===base+'/approval-context')).toHaveLength(3)
  expect(page.text()).toContain('版本')
})
it('未回包重挂只查原号，换身份撤下旧结果',async()=>{
  const page=await opened()
  vi.spyOn(crypto,'randomUUID').mockReturnValue(result.commandId as ReturnType<typeof crypto.randomUUID>)
  let answer!:(v:unknown)=>void
  api.post.mockImplementationOnce(()=>new Promise(r=>{answer=r}))
  await page.get('[data-test="approval-reason"]').setValue(result.request.reason)
  await page.get('[data-test="withdraw"]').trigger('click')
  await flushPromises()
  expect(api.post.mock.calls[0]).toEqual([base+'/withdraw',result.request,
    expect.objectContaining({headers:{'If-Match':'"'+ctx.rowVersion+'"','Idempotency-Key':result.commandId}})])
  page.unmount()
  const again=show()
  await flushPromises()
  expect(again.find('[data-test="withdraw"]').exists()).toBe(false)
  api.get.mockResolvedValueOnce({kind:'COMMAND',result})
  await again.get('[data-test="recover-approval"]').trigger('click')
  await flushPromises()
  expect(again.text()).toContain('已登记撤回')
  expect(api.post).toHaveBeenCalledTimes(1)
  localStorage.setItem('userName','新用户')
  window.dispatchEvent(new Event(AUTH_EVENT))
  answer(result)
  await flushPromises()
  expect(again.text()).not.toContain('已登记撤回')
})
it('原件两侧同缺、单侧缺、空值和错误引用均不能清号',()=>{
  const pending={ kind:'withdraw',stamp:identityStamp(),prId:ctx.prId,revision:ctx.businessRevision,round:view.round,
    submissionId:view.submissionId,instanceId:view.instanceId,tag:'"'+ctx.rowVersion+'"',body:result.request,sent:true } satisfies Intent
  expect(matchWithdrawal(pending,result)).toBe(true)
  expect(matchWithdrawal(pending,{...result,prId:ctx.prId.toUpperCase()})).toBe(true)
  for(const key of ['commandId','reason']){
    const copy=structuredClone(result)
    Reflect.deleteProperty(copy.request,key)
    expect(matchWithdrawal(pending,copy)).toBe(false)
    expect(matchWithdrawal({...pending,body:copy.request},copy)).toBe(false)
  }
  function corrupt(original:object,path:string[]=[]){
    for(const [key,value] of Object.entries(original)){
      if(value && typeof value==='object'){corrupt(value,[...path,key]);continue}
      const copy=structuredClone(result)
      const parent=path.reduce<object>((o,k)=>Reflect.get(o,k),copy)
      Reflect.set(parent,key,value===null?'错值':null)
      expect(matchWithdrawal(pending,copy),[...path,key].join('.')).toBe(false)
    }
  }
  corrupt(result)
})
it('换单后迟到的审批上下文不能加载任务',async()=>{
  let done!:(v:unknown)=>void
  api.get.mockImplementationOnce(()=>new Promise(r=>{done=r}))
  const page=await opened()
  await page.setProps({prId:taskId})
  done(ctx)
  await flushPromises()
  expect(api.get).toHaveBeenCalledTimes(1)
  expect(page.find('[data-test="approve"]').exists()).toBe(false)
})
it.each([undefined,null,'','其他 Owner'])('不采信错误的 OA 主体 %s',async owner=>{
  api.get.mockImplementation(async (path:string)=>path===base+'/approval-context'?ctx:path===base+'/approval-view'?view:
    {...subject,subject:{...subject.subject,businessOwner:owner}})
  const page=await opened()
  expect(page.find('[data-test="approve"]').exists()).toBe(false)
  expect(page.text()).toContain('无法核实')
})

it.each([400,403,404,409,412,422,503])('拒绝 %i 也要求 no-store',async status=>{
  await opened()
  const transform=api.get.mock.calls[0]![1].transformResponse[0]
  const data=JSON.stringify({status,code:'NOT_FOUND'})
  expect(()=>transform(data,{})).toThrow('NO_STORE_REQUIRED')
  expect(transform(data,{'cache-control':'private, no-store'})).toEqual({status,code:'NOT_FOUND'})
})
it.each([['TECHNICAL_RETRY',503],['NOT_FOUND',404],['VERSION_CHANGED',412],['NOT_AUTHORIZED',403],
  ['WITHDRAW_CONTEXT_UNAVAILABLE',409],['NOT_CONFIGURED',503],['INTENT_PAYLOAD_CONFLICT',409],
  ['APPROVAL_AUTHORITY_EXPIRED',422],['AUTHORITY_FENCE_UNAVAILABLE',503],['ALREADY_DECIDED',409],['DISCONNECTED',0]] as const)('首次收到 %s 与未明后重试按不同规则保留原号',async(code,status)=>{
  const failure=status?{response:{status,data:{code}}}:new Error('中断')
  const send=async()=>{
    const page=await opened()
    await page.get('[data-test="approval-reason"]').setValue('核对原编号')
    await page.get('[data-test="withdraw"]').trigger('click')
    await flushPromises()
    return page
  }
  api.post.mockRejectedValueOnce(failure)
  const first=await send()
  const retain=!status || status===503 || code==='INTENT_PAYLOAD_CONFLICT'
  expect(first.find('[data-test="recover-approval"]').exists()).toBe(retain)
  first.unmount()
  localStorage.clear()
  api.post.mockRejectedValueOnce({response:{status:503,data:{code:'TECHNICAL_RETRY'}}}).mockRejectedValueOnce(failure)
  const next=await send()
  await next.get('[data-test="retry-approval"]').trigger('click')
  await flushPromises()
  expect(api.post.mock.calls[2]).toEqual(api.post.mock.calls[1])
  expect(next.find('[data-test="recover-approval"]').exists()).toBe(true)
})
it('取得锁后重新读取目标，不对已变更的版本发送',async()=>{
  const page=await opened()
  api.get.mockResolvedValueOnce({...ctx,rowVersion:'AAAAAAAAAAQ='})
  await page.get('[data-test="approval-reason"]').setValue('原版本已失效')
  await page.get('[data-test="withdraw"]').trigger('click')
  await flushPromises()
  expect(api.post).not.toHaveBeenCalled()
  expect(page.text()).toContain('无法核实')
})
it('查回不等页面锁，锁忙时保留原号',async()=>{
  const page=await opened()
  vi.spyOn(crypto,'randomUUID').mockReturnValue(result.commandId as ReturnType<typeof crypto.randomUUID>)
  api.post.mockRejectedValueOnce(new Error('断线'))
  await page.get('[data-test="approval-reason"]').setValue(result.request.reason)
  await page.get('[data-test="withdraw"]').trigger('click')
  await flushPromises()
  Object.defineProperty(navigator,'locks',{ configurable:true,value:{
    request:async (_:string,__:unknown,work:(lock:null)=>Promise<void>)=>work(null) } })
  api.get.mockResolvedValueOnce({kind:'COMMAND',result})
  await page.get('[data-test="recover-approval"]').trigger('click')
  await flushPromises()
  expect(page.text()).toContain('已登记撤回')
  expect(page.text()).toContain(result.commandId)
})
it('OA 任务必须与 SubjectView 的本人任务完全一致',async()=>{
  api.get.mockImplementation(async(path:string)=>path===base+'/approval-context'?ctx:path===base+'/approval-view'?view:
    path.endsWith('/subject-view')?subject:{...task,taskId:ctx.prId})
  const page=await opened()
  expect(page.find('[data-test="approve"]').exists()).toBe(false)
  expect(page.text()).toContain('无法核实')
})

it.each([1,2])('按原任务核实 OA 表决，任务状态 %i 不得混同采购应用',async taskStatus=>{
  const page=await opened()
  api.post.mockImplementationOnce(async (_url:string,body:{commandId:string})=>({
    commandId:body.commandId,state:'COMPLETED',queryRef:'/api/oa/tasks/decision-commands/'+body.commandId,
    result:{voteId:crypto.randomUUID(),decisionId:null,task:{...task,taskStatus,taskRowVersion:'AAAAAAAAAAQ='}}
  }))
  await page.get('[data-test="approval-reason"]').setValue('核对内容后同意')
  await page.get('[data-test="approve"]').trigger('click')
  await flushPromises()
  expect(page.text().includes('OA 已登记意见')).toBe(taskStatus===1)
  expect(page.find('[data-test="recover-approval"]').exists()).toBe(taskStatus!==1)
  expect(page.text()).not.toContain('本版审批已生效')
})
it('撤回未明查回后目标已变化，结束前迟到登记优先',async()=>{
  const page=await opened()
  vi.spyOn(crypto,'randomUUID').mockReturnValue(result.commandId as ReturnType<typeof crypto.randomUUID>)
  api.post.mockRejectedValueOnce(new Error('中断'))
  await page.get('[data-test="approval-reason"]').setValue(result.request.reason)
  await page.get('[data-test="withdraw"]').trigger('click')
  await flushPromises()
  const absent={kind:'COMMAND',result:{commandId:result.commandId,outcome:'NOT_OBSERVED',replayed:false,
    effect:'NONE_OBSERVED',resource:null,errorCode:'NOT_OBSERVED',recordedAt:ctx.asOf,queryRef:result.queryRef,provesNoEffect:false}}
  api.get.mockResolvedValueOnce(absent).mockResolvedValueOnce(absent).mockResolvedValueOnce({kind:'COMMAND',result})
  api.post.mockRejectedValue({response:{status:412,data:{code:'VERSION_CHANGED'}}})
  await page.get('[data-test="recover-approval"]').trigger('click')
  await flushPromises()
  await page.get('[data-test="end-approval"]').trigger('click')
  await flushPromises()
  expect(page.text()).toContain('已登记撤回')
  expect(page.find('[data-test="recover-approval"]').exists()).toBe(false)
})
