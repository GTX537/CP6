// @vitest-environment jsdom
import { mount, flushPromises, enableAutoUnmount } from '@vue/test-utils'
import { beforeEach, afterEach, it, vi, expect } from 'vitest'
import { createI18n } from 'vue-i18n'
import { createPinia, setActivePinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp, newEpoch } from '@/auth/identity'
import PrRevision from './PrRevision.vue'
import { matchesCheck, matchesMissing, matchesResult, validContext, validRevision, validValidation,
  type Checked, type Missing, type Revision, type Validation, type Pending } from './prRevision'
import fixture from './PrRevision.fixture.json'
import { webcrypto } from 'node:crypto'

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/api/sys/rolePerm', () => ({ rolePermApi: { myActions: vi.fn() } }))
const prId = 'ad290000-0000-4000-8000-000000000001'
const policyLocator = 'bc290000-0000-4000-8000-000000000001'
const commandId = 'ab290000-0000-4000-8000-000000000003'
const submissionId = 'ab290000-0000-4000-8000-000000000004'
const asOf = '2026-12-30T00:00:00.000Z'
const digest = { algorithm: 'sha256', canonicalizationVersion: 'PUR-PR-JCS-1', value: 'a'.repeat(64) }
const context = { prId, businessRevision: '1', rowVersion: 'AAAAAAAAAAE=', contentDigest: digest,
  policyLocator, policyRef: { owner: 'Main Procurement Policy', id: policyLocator, version: 'rev-1' },
  policyDigest: digest, oaSubjectQuery: { businessOwner: 'MainProcurement', bizType: 'PUR_PR',
    subjectKind: 'PURCHASE_REQUEST_APPROVAL', subjectId: prId }, actions: ['SUBMIT'], asOf, round: '1' }
const validation = { prId, businessRevision: '1', rowVersion: context.rowVersion, canSubmit: true, validForSubmit: true,
  documentState: 'DRAFT', validForRestructure: false, validForConversion: false, blockers: [], warnings: ['SOURCING_REQUIRED'],
  issues: [], contentDigest: digest, sourceLedgerDigest: digest, checkedAt: asOf, isExecutionPermit: false }
const body = { schema: 'pur.pr/1.0', commandId, expectedBusinessRevision: '1', expectedRowVersion: context.rowVersion, reason: '申请审批', policyLocator }
function result(command = body) {
  return { commandId: command.commandId, outcome: 'PENDING', replayed: false, effect: 'PR_SUBMITTED',
    resource: { kind: 'REQUEST', id: prId, businessRevision: '1', rowVersion: 'AAAAAAAAAAI=' },
    submissionId, round: '1', errorCode: null, recordedAt: asOf, request: command, prId,
    queryRef: '/api/pur/pr/v1/commands/' + command.commandId + '?prId=' + prId }
}
function show() {
  const pinia = createPinia()
  setActivePinia(pinia)
  usePermissionStore().applyCurrent(['pur-pr:query','pur-pr:approval.read','pur-pr:approval.submit','pur-pr:history.read','pur-pr:revise'])
  return mount(PrRevision, { props: { prId, revision: '1', rowVersion: context.rowVersion },
    global: { plugins: [pinia, createI18n({ legacy:false, locale:'zh-CN', missingWarn:false, fallbackWarn:false })] } })
}
enableAutoUnmount(afterEach)
beforeEach(() => {
  if (!crypto.subtle) Object.defineProperty(crypto,'subtle',{configurable:true,value:webcrypto.subtle})
  localStorage.clear()
  vi.resetAllMocks()
  Object.defineProperty(navigator, 'locks', { configurable:true, value: {
    request: async (_: string, __: unknown, work: (lock: object)=>Promise<void>) => work({}),
  } })
  api.get.mockImplementation(async (url:string) => url.endsWith('/validation') ? validation :
    url.endsWith('/subject-view') ? { subject:{...context.oaSubjectQuery,businessRevision:'1',contentDigest:digest},
      policy:{ref:context.policyRef,version:context.policyRef.version,digest},submissionId:null,instanceId:null,
      roundId:null,myTask:null,workflowState:'NONE' } : context)
})
it('发送尚未回包即卸载，同一身份重开仅查回原键，换身份不接收旧结果', async () => {
  let resolve!: (r:unknown)=>void
  api.post.mockImplementation(() => new Promise(r => { resolve = r }))
  const page = show()
  await page.get('[data-test="validate"]').trigger('click')
  await flushPromises()
  expect(page.text()).toContain('待寻源')
  await page.get('[data-test="reason"]').setValue('申请审批')
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  expect(api.post).toHaveBeenCalledTimes(1)
  const sent = api.post.mock.calls[0]![1]
  page.unmount()
  const reopened = show()
  await flushPromises()
  expect(reopened.find('[data-test="submit"]').exists()).toBe(false)
  api.get.mockResolvedValueOnce({ kind:'COMMAND', result:result(sent) })
  await reopened.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  expect(reopened.text()).toContain('已送审')
  expect(api.post).toHaveBeenCalledTimes(1)
  localStorage.setItem('userName','换人')
  window.dispatchEvent(new Event(AUTH_EVENT))
  resolve(result(sent))
  await flushPromises()
  expect(reopened.text()).not.toContain('已送审')
})
it('回执核对逐字段拒绝单侧缺失、两侧同缺和错版，UUID 按值比较', () => {
  const intent = { prId, body, kind:'submit', round:'1', stamp:'a', sent:true } as Pending
  expect(matchesResult(intent,result())).toBe(true)
  const ok = result()
  ok.resource.id = prId.toUpperCase()
  expect(matchesResult(intent,ok)).toBe(true)
  for (const field of Object.keys(body)) {
    const r = structuredClone(result())
    Reflect.deleteProperty(r.request,field)
    expect(matchesResult(intent,r),field).toBe(false)
    const incomplete = structuredClone(intent)
    Reflect.deleteProperty(incomplete.body,field)
    expect(matchesResult(incomplete,r),field).toBe(false)
  }
  for (const field of Object.keys(ok.resource)) {
    const r = structuredClone(ok)
    Reflect.deleteProperty(r.resource,field)
    expect(matchesResult(intent,r),field).toBe(false)
  }
  expect(matchesResult(intent,{ ...ok, round:'2' })).toBe(false)
})
async function prepareSubmit() {
  const page=show()
  await page.get('[data-test="validate"]').trigger('click')
  await flushPromises()
  await page.get('[data-test="reason"]').setValue('申请审批')
  return page
}
function reject(status:number,code:string) {
  return {response:{status,data:{status,code}}}
}
it.each([
  [400,'FIELD_INVALID',false],[403,'NOT_AUTHORIZED',false],[404,'NOT_FOUND',false],
  [409,'INTENT_PAYLOAD_CONFLICT',true],[409,'POLICY_CHANGED',false],[412,'VERSION_CHANGED',false],
  [422,'SUPPLY_BASIS_REQUIRED',false],[422,'APPROVAL_AUTHORITY_EXPIRED',false],
  [503,'TECHNICAL_RETRY',true],[503,'AUTHORITY_FENCE_UNAVAILABLE',true],[503,'NOT_CONFIGURED',false],
] as const)('首次拒绝 %s %s 按确定性保留编号，未明重试不清号',async(status,code,keep)=>{
  const page=await prepareSubmit()
  api.post.mockRejectedValueOnce(reject(status,code))
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  expect(page.find('[data-test="recover"]').exists()).toBe(keep)
  page.unmount()
  localStorage.clear()
  const retry=await prepareSubmit()
  api.post.mockRejectedValueOnce(reject(503,'TECHNICAL_RETRY')).mockRejectedValueOnce(reject(status,code))
  await retry.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  await retry.get('[data-test="retry"]').trigger('click')
  await flushPromises()
  expect(retry.find('[data-test="recover"]').exists()).toBe(true)
  expect(api.post.mock.calls[1]![1]).toEqual(api.post.mock.calls[2]![1])
})
it('等待页面锁后版本改变，阻止新写；没有锁时单独提示',async()=>{
  const page=await prepareSubmit()
  api.get.mockResolvedValueOnce({...validation,rowVersion:'AAAAAAAAAAI='})
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  expect(api.post).not.toHaveBeenCalled()
  Object.defineProperty(navigator,'locks',{ configurable:true,value:undefined })
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  expect(page.text()).toContain('浏览器不支持页面锁')
  expect(api.post).not.toHaveBeenCalled()
})
it('网络未明时可无锁查回，错轮或缺字段保留原件',async()=>{
  const page=await prepareSubmit()
  api.post.mockRejectedValueOnce(new Error('断线'))
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  const sent=api.post.mock.calls[0]![1]
  Object.defineProperty(navigator,'locks',{ configurable:true,value:undefined })
  api.get.mockResolvedValueOnce({kind:'COMMAND',result:{...result(sent),round:'2'}})
  await page.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  expect(page.text()).not.toContain('已送审')
  api.get.mockResolvedValueOnce({kind:'COMMAND',result:result(sent)})
  await page.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  expect(page.find('[data-test="recover"]').exists()).toBe(true)
  expect(page.text()).toContain('已送审')
  expect(api.post).toHaveBeenCalledTimes(1)
})
it('拒绝响应与正常响应均要求 no-store，存储失败不能发出命令',async()=>{
  const page=await prepareSubmit()
  const transform=api.get.mock.calls[0]![1].transformResponse[0]
  for (const status of [200,400,404,409,422,503]) {
    expect(()=>transform('{}',{},status)).toThrow()
    expect(transform('{}',{'cache-control':'no-cache, no-store'},status)).toEqual({})
  }
  const write=vi.spyOn(Storage.prototype,'setItem').mockImplementation(()=>{throw new Error('已满')})
  try {
    await page.get('[data-test="submit"]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    expect(page.text()).toContain('存储不可用')
  } finally { write.mockRestore() }
})
it('审批上下文错来源、缺少引用或版本不接入送审按钮',async()=>{
  const page=show()
  for (const bad of [{...context,oaSubjectQuery:{...context.oaSubjectQuery,businessOwner:'Main Procurement'}},
    ...['owner','id','version'].flatMap(field=>[null,undefined,'','错误'].map(value=>({
      ...context,policyRef:{...context.policyRef,[field]:value},
    }))).filter(item=>item.policyRef.version!=='错误'),
    {...context,policyDigest:{...digest,value:''}},{...context,contentDigest:{...digest,value:'b'.repeat(64)}}]){
    api.get.mockResolvedValueOnce(validation).mockResolvedValueOnce(bad)
    await page.get('[data-test="validate"]').trigger('click')
    await flushPromises()
    expect(page.find('[data-test="submit"]').exists()).toBe(false)
  }
})
it('校验尚在途切换身份，丢弃迟到结果；其他页签存档变更后撤下编辑区',async()=>{
  let release!: (v:unknown)=>void
  api.get.mockImplementationOnce(()=>new Promise(resolve=>{release=resolve}))
  const page=show()
  await page.get('[data-test="validate"]').trigger('click')
  localStorage.setItem('userName','另一个人')
  window.dispatchEvent(new Event(AUTH_EVENT))
  release(validation)
  await flushPromises()
  expect(page.text()).not.toContain('待寻源')
  await page.get('[data-test="validate"]').trigger('click')
  await flushPromises()
  expect(page.find('[data-test="submit"]').exists()).toBe(true)
  window.dispatchEvent(new StorageEvent('storage',{key:null}))
  await flushPromises()
  expect(page.find('[data-test="submit"]').exists()).toBe(false)
})
it('未明原文只可查回，版本过期后再次核对才结束',async()=>{
  const page=await prepareSubmit()
  api.post.mockRejectedValueOnce(new Error('断线'))
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  const sent=api.post.mock.calls[0]![1]
  api.get.mockResolvedValue(notObserved(sent.commandId))
  api.post.mockRejectedValue({response:{status:412,data:{status:412,code:'VERSION_CHANGED',currentRowVersion:'AAAAAAAAAAI='}}})
  await page.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  const finish=page.findAll('button').find(b=>b.text().includes('核实并结束'))!
  await finish.trigger('click')
  await flushPromises()
  expect(page.find('[data-test="recover"]').exists()).toBe(false)
  expect(api.post.mock.calls.filter(c=>c[0].endsWith('/submit'))).toHaveLength(1)
  expect(api.get.mock.calls.filter(c=>c[0].includes('/commands/'))).toHaveLength(3)
})
it('全部必需回执叶子被改动时保留原键',()=>{
  const intent:Pending={prId,body,kind:'submit',round:'1',stamp:'a',sent:true}
  const original=result()
  function walk(node:Record<string,unknown>,path:string[]=[]){
    for (const [name,value] of Object.entries(node)) {
      if (value && typeof value==='object') { walk(value as Record<string,unknown>,[...path,name]); continue }
      const bad=structuredClone(original)
      const target=path.reduce((v,k)=>Reflect.get(v,k) as object,bad as object)
      Reflect.set(target,name,value===null ? '不应出现' : undefined)
      expect(matchesResult(intent,bad),[...path,name].join('.')).toBe(false)
    }
  }
  walk(original)
})
it('服务端隔离原件完整回放，逐个变更冻结叶子均不得进入编辑区',async()=>{
  const { before,validation:validationSample,context:contextSample,result:receipt }=fixture
  const v=before as Revision
  const valid=(doc:Revision)=>validRevision(doc,v.prId,v.businessRevision,v.currentRevision,v.rowVersion)
  expect(await valid(v)).toBe(true)
  expect(validValidation(validationSample as Validation,v.prId,v.businessRevision,v.rowVersion)).toBe(true)
  expect(validContext(contextSample,validationSample as Validation)).toBe(true)
  const saved={prId:v.prId,body:receipt.request,kind:'submit',round:contextSample.round,stamp:'隔离',sent:true} as Pending
  expect(matchesResult(saved,receipt)).toBe(true)
  const paths:string[][]=[]
  function collect(o:object,path:string[]=[]){
    for(const [k,x] of Object.entries(o)){
      if(x && typeof x==='object') collect(x,[...path,k])
      else paths.push([...path,k])
    }
  }
  collect({scope:v.scope,lines:v.lines,requesterRef:v.requesterRef,departmentRef:v.departmentRef,requestDate:v.requestDate,
    remarks:v.remarks,prId:v.prId,businessRevision:v.businessRevision,siteKey:v.siteKey,legalEntityKey:v.legalEntityKey})
  for(const path of paths){
    const altered=structuredClone(v)
    const parent=path.slice(0,-1).reduce((o,k)=>Reflect.get(o,k) as object,altered as object)
    Reflect.set(parent,path.at(-1)!,'改动')
    expect(await valid(altered),path.join('.')).toBe(false)
  }
})
it('通过详情修订按钮改备注，刷新不覆盖原文，收到 412 后明确刷新',async()=>{
  const v=fixture.before
  const page=show()
  await page.setProps({prId:v.prId,revision:v.businessRevision,rowVersion:v.rowVersion})
  api.get.mockResolvedValue(v)
  api.post.mockRejectedValueOnce({ response:{status:412,data:{code:'VERSION_CHANGED',status:412,differences:['remarks']}} })
  await page.get('[data-test="edit"]').trigger('click')
  await vi.waitFor(()=>expect(page.find('textarea').exists()).toBe(true))
  await page.get('textarea').setValue('新的备注')
  await page.get('[data-test="reason"]').setValue('补充说明')
  await page.get('[data-test="save"]').trigger('click')
  await vi.waitFor(()=>expect(api.post).toHaveBeenCalledTimes(1))
  const sent=api.post.mock.calls[0]![1]
  expect(sent.content.remarks).toBe('新的备注')
  expect(sent.content.lines).toEqual(v.lines.map(x=>({kind:'KEEP',prLineId:x.prLineId})))
  expect(page.text()).toContain('申请已变更')
  expect(page.find('[data-test="recover"]').exists()).toBe(false)
})

function notObserved(id:string, target=prId) {
  return {kind:'COMMAND',result:{commandId:id,outcome:'NOT_OBSERVED',provesNoEffect:false,effect:'NONE_OBSERVED',
    errorCode:'NOT_OBSERVED',recordedAt:asOf,replayed:false,resource:null,queryRef:'/api/pur/pr/v1/commands/'+id+'?prId='+target}}
}
function unchecked(sent:typeof body,target=prId) {
  return {prId:target,commandId:sent.commandId,request:sent,outcome:'NOT_OBSERVED',provesNoEffect:false,eligibility:'UNDETERMINED'}
}
it('乙一返工 未观察到答复缺字段、正文同缺或目标错位，均不开放重试',()=>{
  const p:Pending={prId,body,kind:'submit',round:'1',stamp:'本次身份',sent:true}
  const missing=notObserved(commandId).result as Missing
  const checked=unchecked(body) as Checked
  expect(matchesMissing(p,missing)).toBe(true)
  expect(matchesCheck(p,checked)).toBe(true)
  for (const field of Object.keys(missing)) {
    const bad=structuredClone(missing)
    Reflect.deleteProperty(bad,field)
    expect(matchesMissing(p,bad),field).toBe(false)
  }
  for (const field of Object.keys(checked)) {
    const bad=structuredClone(checked)
    Reflect.deleteProperty(bad,field)
    expect(matchesCheck(p,bad),field).toBe(false)
  }
  for (const field of Object.keys(body)) {
    const bad=structuredClone(checked)
    Reflect.deleteProperty(bad.request,field)
    expect(matchesCheck(p,bad),field).toBe(false)
    const incomplete=structuredClone(p)
    Reflect.deleteProperty(incomplete.body,field)
    expect(matchesCheck(incomplete,bad),field).toBe(false)
  }
  expect(matchesMissing(p,{...missing,queryRef:missing.queryRef.replace(prId,policyLocator)})).toBe(false)
  expect(matchesCheck(p,{...checked,prId:policyLocator})).toBe(false)
})
it('乙一返工 断线查回后同号重试成功，核对失败或撤权不放行',async()=>{
  const page=await prepareSubmit()
  api.post.mockRejectedValueOnce(new Error('断线'))
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  const sent=api.post.mock.calls[0]![1]
  api.get.mockResolvedValue(notObserved(sent.commandId))
  api.post.mockRejectedValueOnce(reject(404,'NOT_FOUND'))
    .mockResolvedValueOnce({...unchecked(sent),request:{...sent,reason:'其他事项'}})
    .mockResolvedValueOnce(unchecked(sent)).mockResolvedValueOnce(result(sent))
  for (const retryable of [false,false,true]) {
    await page.get('[data-test="recover"]').trigger('click')
    await flushPromises()
    expect(page.find('[data-test="retry"]').exists()).toBe(retryable)
  }
  await page.get('[data-test="retry"]').trigger('click')
  await flushPromises()
  expect(api.post.mock.lastCall![1]).toEqual(sent)
  expect(page.text()).toContain('已送审')
  expect(page.find('[data-test="recover"]').exists()).toBe(false)
})
it('乙一返工 断线未达，双重核对后刷新仍能原号原文重试，重试在途刷新只可查回',async()=>{
  const page=await prepareSubmit()
  api.post.mockRejectedValueOnce(new Error('断线'))
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  const sent=api.post.mock.calls[0]![1]
  expect(page.find('[data-test="retry"]').exists()).toBe(false)
  api.get.mockResolvedValue(notObserved(sent.commandId))
  api.post.mockResolvedValueOnce({...unchecked(sent),provesNoEffect:true}).mockResolvedValueOnce(unchecked(sent))
  await page.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  expect(page.find('[data-test="retry"]').exists()).toBe(false)
  await page.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  expect(page.find('[data-test="retry"]').exists()).toBe(true)
  page.unmount()
  const reopened=show()
  let finish!: (r:unknown)=>void
  api.post.mockImplementationOnce(()=>new Promise(resolve=>{ finish=resolve }))
  await reopened.get('[data-test="retry"]').trigger('click')
  await flushPromises()
  expect(api.post.mock.lastCall![1]).toEqual(sent)
  expect(api.post.mock.lastCall![2].headers['Idempotency-Key']).toBe(sent.commandId)
  reopened.unmount()
  const waiting=show()
  expect(waiting.find('[data-test="retry"]').exists()).toBe(false)
  finish(result(sent))
  await flushPromises()
  expect(waiting.text()).not.toContain('已送审')
  api.get.mockResolvedValueOnce({kind:'COMMAND',result:result(sent)})
  await waiting.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  expect(waiting.text()).toContain('已送审')
  expect(api.post.mock.calls.filter(c=>c[0].endsWith('/submit'))).toHaveLength(2)
})
it.each(['TECHNICAL_RETRY','AUTHORITY_FENCE_UNAVAILABLE'])('乙一返工 %s 刷新后仍只重发同一份，成功后清除',async code=>{
  const page=await prepareSubmit()
  api.post.mockRejectedValueOnce(reject(503,code))
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  const sent=api.post.mock.calls[0]![1]
  page.unmount()
  const again=show()
  api.post.mockResolvedValueOnce(result(sent))
  await again.get('[data-test="retry"]').trigger('click')
  await flushPromises()
  expect(api.post.mock.lastCall![1]).toEqual(sent)
  expect(again.text()).toContain('已送审')
  expect(again.find('[data-test="recover"]').exists()).toBe(false)
})
async function changeDraft() {
  const v=fixture.before
  const page=show()
  await page.setProps({prId:v.prId,revision:v.businessRevision,rowVersion:v.rowVersion})
  api.get.mockResolvedValue(v)
  await page.get('[data-test="edit"]').trigger('click')
  await vi.waitFor(()=>expect(page.find('textarea').exists()).toBe(true))
  await page.get('textarea').setValue('隔天采购备注')
  await page.get('input[type="date"]').setValue('2026-12-10')
  await page.get('[data-test="reason"]').setValue('补交期')
  return page
}
it('乙一返工 首次拒绝留稿，改稿用新编号，取回版本过期时明确提示刷新',async()=>{
  const page=await changeDraft()
  api.post.mockRejectedValueOnce(reject(422,'SOURCE_POLICY_MISMATCH'))
  await page.get('[data-test="save"]').trigger('click')
  await vi.waitFor(()=>expect(api.post).toHaveBeenCalledTimes(1))
  expect(page.text()).toContain('当前政策')
  expect(page.get('textarea').element.value).toBe('隔天采购备注')
  await page.get('textarea').setValue('校正后的备注')
  api.post.mockRejectedValueOnce(reject(422,'SOURCE_VERIFICATION_RESTRICTED'))
  await page.get('[data-test="save"]').trigger('click')
  await vi.waitFor(()=>expect(api.post).toHaveBeenCalledTimes(2))
  expect(api.post.mock.calls[0]![1].commandId).not.toBe(api.post.mock.calls[1]![1].commandId)
  expect(page.text()).toContain('申请人或有权限的人')
  api.get.mockResolvedValueOnce({...fixture.before,currentRevision:'2'})
  await page.get('[data-test="save"]').trigger('click')
  await flushPromises()
  expect(page.text()).toContain('申请已变更')
  expect(api.post).toHaveBeenCalledTimes(2)
})
it('乙一返工 重试明确拒绝后刷新，通过查回和再次核实才能结束，保留备注日期和原因',async()=>{
  const v=fixture.before
  const page=await changeDraft()
  api.post.mockRejectedValueOnce(reject(503,'TECHNICAL_RETRY')).mockRejectedValueOnce(reject(422,'FIELD_INVALID'))
  await page.get('[data-test="save"]').trigger('click')
  await vi.waitFor(()=>expect(page.find('[data-test="retry"]').exists()).toBe(true))
  await page.get('[data-test="retry"]').trigger('click')
  await flushPromises()
  const sent=api.post.mock.calls[0]![1]
  expect(api.post.mock.calls[1]![1]).toEqual(sent)
  page.unmount()
  const again=show()
  await again.setProps({prId:v.prId,revision:v.businessRevision,rowVersion:v.rowVersion})
  api.get.mockImplementation(async (url:string)=>url.includes('/commands/') ? notObserved(sent.commandId,v.prId) : v)
  api.post.mockRejectedValue(reject(422,'FIELD_INVALID'))
  await again.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  const end=()=>again.findAll('button').find(b=>b.text().includes('核实并结束'))!
  api.get.mockRejectedValueOnce(reject(404,'NOT_FOUND'))
  await end().trigger('click')
  await flushPromises()
  expect(again.find('[data-test="recover"]').exists()).toBe(true)
  await end().trigger('click')
  await vi.waitFor(()=>expect(again.find('textarea').exists()).toBe(true))
  expect(again.find('[data-test="recover"]').exists()).toBe(false)
  expect(again.get('textarea').element.value).toBe('隔天采购备注')
  expect((again.get('input[type="date"]').element as HTMLInputElement).value).toBe('2026-12-10')
  expect((again.get('[data-test="reason"]').element as HTMLInputElement).value).toBe('补交期')
  expect(api.post.mock.calls.filter(c=>c[0].endsWith('/revisions'))).toHaveLength(2)
})
it('乙一返工 登录周期结束清理采购申请未决，切换身份不沿用操作',async()=>{
  const page=await prepareSubmit()
  api.post.mockRejectedValueOnce(new Error('断线'))
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  const key='cp6.pr.change.v1/'+identityStamp()+'/'+prId
  expect(localStorage.getItem(key)).toBeTruthy()
  newEpoch()
  await flushPromises()
  expect(localStorage.getItem(key)).toBeNull()
  expect(page.find('[data-test="recover"]').exists()).toBe(false)
})
it('乙一返工 重试后核对发现已登记，采用原件，不把迟到成功当作未登记结束',async()=>{
  const page=await prepareSubmit()
  api.post.mockRejectedValueOnce(reject(503,'AUTHORITY_FENCE_UNAVAILABLE')).mockRejectedValueOnce(reject(409,'POLICY_CHANGED'))
  await page.get('[data-test="submit"]').trigger('click')
  await flushPromises()
  await page.get('[data-test="retry"]').trigger('click')
  await flushPromises()
  const sent=api.post.mock.calls[0]![1]
  api.get.mockResolvedValueOnce(notObserved(sent.commandId))
  api.post.mockResolvedValueOnce(unchecked(sent))
  await page.get('[data-test="recover"]').trigger('click')
  await flushPromises()
  api.get.mockResolvedValueOnce(notObserved(sent.commandId)).mockResolvedValueOnce({kind:'COMMAND',result:result(sent)})
  api.post.mockResolvedValueOnce(unchecked(sent))
  await page.findAll('button').find(b=>b.text().includes('核实并结束'))!.trigger('click')
  await flushPromises()
  expect(page.text()).toContain('已送审')
  expect(page.text()).not.toContain('本次操作已结束')
  expect(page.find('[data-test="recover"]').exists()).toBe(false)
})
