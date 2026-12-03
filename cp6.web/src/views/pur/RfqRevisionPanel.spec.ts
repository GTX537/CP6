import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { rfqId, rfqPending } from '@/auth/rfqRecovery'
import type { RfqReceipt } from '@/api/pur/rfqRevisions'
import Panel from './RfqRevisionPanel.vue'

const api=vi.hoisted(()=>({options:vi.fn(),records:vi.fn(),detail:vi.fn(),original:vi.fn(),send:vi.fn()}))
vi.mock('@/api/pur/rfqRevisions',()=>({rfqRevisions:api}))
vi.mock('vue-i18n',()=>({useI18n:()=>({t:(key:string)=>key})}))
const id='209b1597-da56-4b04-9343-aff973bc950a'
const row={id,rfqId:id,rfqNo:'RFQ-000000000004',kind:'RFQ_REVISION',version:'old',siteKey:'S1',businessVersion:'1',contentHash:'H'}
let mounts: VueWrapper[]=[]
function panel(){const p=mount(Panel);mounts.push(p);return p}
const button=(p:VueWrapper,name:string)=>p.get('[data-test="'+name+'"]')
async function show(p:VueWrapper){await button(p,'toggle').trigger('click');await flushPromises()}
async function draft(p:VueWrapper){await button(p,'new').trigger('click');await p.get('input[name="title"]').setValue('准确正文')}
function result(key:string):RfqReceipt {return {commandId:key,outcome:'SUCCEEDED',effect:'RFQ_DRAFT_CREATED',
  resource:{kind:'RFQ_REVISION',id,businessVersion:'1',version:'AA=='},errorCode:null}}
function deferred<T>(){let resolve!:(v:T)=>void,reject!:(e:unknown)=>void;const promise=new Promise<T>((a,b)=>{resolve=a;reject=b});return {promise,resolve,reject}}
beforeEach(()=>{
  vi.resetAllMocks();sessionStorage.clear();localStorage.clear();localStorage.setItem(AUTH_EPOCH,crypto.randomUUID())
  api.options.mockResolvedValue({actorKey:id,sites:[{siteKey:'S1',legalEntityKey:'LE',evidenceMode:'SIMULATED'}],
    capabilities:['pur-rfq:create','pur-rfq:draft.edit','pur-rfq:issue','pur-rfq:command.fence'],canWriteInquiry:true,canWriteCommercial:true,canReadCommercial:true})
  api.records.mockResolvedValue({items:[row]})
  api.detail.mockResolvedValue({...row,data:{title:'前稿',lines:[],suppliers:[],attachmentRefs:[]},states:[]})
})
afterEach(()=>{for(const p of mounts)p.unmount();mounts=[]})
it('本地封闭只认原键与封闭键，错误回包和在途状态保留原正文',async()=>{
  const p=panel();await show(p);await draft(p)
  api.send.mockRejectedValueOnce(new Error('RFQ_OUTCOME_UNKNOWN'))
  await p.get('form').trigger('submit');await flushPromises()
  const pending=rfqPending.value[0]!
  api.send.mockRejectedValueOnce({response:{status:409,data:{code:'RFQ_COMMAND_BUSY'}}})
  await button(p,'fence').trigger('click')
  await vi.waitFor(()=>expect(api.send).toHaveBeenCalledTimes(2))
  const saved=rfqPending.value[0]!
  expect(saved.raw).toBe(pending.raw);expect(saved.state).toBe('UNKNOWN')
  const resolved={outcome:'CANCELLED_NO_EFFECT',effect:'LOCAL_COMMAND_FENCED',resource:null,commandId:saved.key,fenceCommandId:saved.fenceKey}
  api.send.mockResolvedValueOnce({...resolved,commandId:crypto.randomUUID()})
  await button(p,'fence').trigger('click')
  await vi.waitFor(()=>expect(api.send).toHaveBeenCalledTimes(3))
  expect(rfqPending.value).toHaveLength(1)
  api.send.mockResolvedValueOnce(resolved)
  await button(p,'fence').trigger('click')
  await vi.waitFor(()=>expect(rfqPending.value).toHaveLength(0))
  expect(api.send.mock.calls[1]).toEqual(api.send.mock.calls[3])
  expect(p.text()).toContain('已有凭据确认原命令未执行')
})
it('折叠并重新打开后，迟到回包更新同一身份的共享原键，不覆盖新视图',async()=>{
  const first=panel(), second=panel()
  await show(first);await show(second);await draft(first)
  const late=deferred<RfqReceipt>();api.send.mockReturnValue(late.promise)
  await first.get('form').trigger('submit');await flushPromises()
  const key=api.send.mock.calls[0]![2]
  expect(second.text()).toContain(key);expect(rfqPending.value[0]?.raw).toContain('准确正文')
  await show(first);await show(first)
  late.resolve(result(key));await flushPromises()
  expect(rfqPending.value).toHaveLength(0);expect(first.text()).not.toContain('已保存原件');expect(second.text()).not.toContain(key)
})
it('丢失回包只查原键，未命中仍保留；恢复返回的 UUID 按值匹配',async()=>{
  const p=panel();await show(p);await draft(p);api.send.mockRejectedValue(new Error('RFQ_OUTCOME_UNKNOWN'))
  await p.get('form').trigger('submit');await flushPromises()
  const pending=rfqPending.value[0]!
  expect(button(p,'submit').attributes('disabled')).toBeDefined()
  api.original.mockRejectedValueOnce({response:{status:404,data:{code:'RFQ_NOT_FOUND'}}})
  await button(p,'recover').trigger('click');await flushPromises();expect(rfqPending.value[0]).toEqual(pending)
  api.original.mockResolvedValue(result('{'+pending.key.replaceAll('-','').toUpperCase()+'}'))
  await button(p,'recover').trigger('click');await flushPromises();expect(rfqPending.value).toHaveLength(0)
  expect(api.send).toHaveBeenCalledTimes(1);expect(rfqId('{'+id.toUpperCase()+'}')).toBe(id)
})
it.each(['提交回复','按原键查询','首次提交'])('采购组在%s接收合法回执后清除未知状态',async (delivery)=>{
  const groupId = crypto.randomUUID()
  const basis = {...row,kind:'BASIS'}
  api.options.mockResolvedValue({actorKey:id,sites:[{siteKey:'S1',legalEntityKey:'LE',evidenceMode:'SIMULATED'}],
    capabilities:['pur-rfq:conversion.submit','pur-rfq:create'],canWriteInquiry:true,canWriteCommercial:true,canReadCommercial:true})
  api.records.mockResolvedValue({items:[basis]})
  api.detail.mockResolvedValue({...basis,data:{},states:[
    {state:'FROZEN',data:{contentHash:'冻结摘要',basis:{groups:[{groupId,version:'组版本',manifestHash:'组摘要'}]}}},
    {state:'RELEASED',data:{}},
  ]})
  const p = panel()
  await show(p)
  await p.get('tbody button').trigger('click')
  await flushPromises()
  await p.findAll('button').find(b=>b.text()==='提交采购组 '+groupId)!.trigger('click')
  const response = deferred<RfqReceipt>()
  api.send.mockReturnValue(response.promise)
  await p.get('form').trigger('submit')
  await flushPromises()
  const pending = rfqPending.value[0]!
  expect(pending.state).toBe('UNKNOWN')
  expect(api.send).toHaveBeenCalledWith('POST','groups/'+groupId+'/submit',pending.key,pending.raw)
  const alias: RfqReceipt = {...result(pending.key),effect:'ORIGINAL_RESULT_RETURNED',
    resource:{...result(pending.key).resource!,kind:'GROUP_CLAIM',id:groupId.toUpperCase()}}

  if (delivery === '按原键查询') {
    response.reject(new Error('RFQ_OUTCOME_UNKNOWN'))
    await flushPromises()
    api.original.mockResolvedValueOnce({...alias,resource:{...alias.resource!,id:crypto.randomUUID()}}).mockResolvedValueOnce(alias)
    await button(p,'recover').trigger('click')
    await flushPromises()
    expect(rfqPending.value[0]).toEqual(pending)
    await button(p,'recover').trigger('click')
    expect(api.original.mock.calls).toEqual([[pending.key],[pending.key]])
  } else if (delivery === '首次提交') response.resolve({...alias,outcome:'ACCEPTED',effect:'GROUP_INTENT_RECORDED'})
  else response.resolve(alias)

  await flushPromises()
  expect(rfqPending.value).toHaveLength(0)
  expect(api.send).toHaveBeenCalledTimes(1)
  await draft(p)
  expect(button(p,'submit').attributes('disabled')).toBeUndefined()
})
it.each(['编辑字段','取消编辑','新建询价','刷新列表','切换对象','折叠面板'])('已确认回滚后，%s 通过统一草稿入口使旧提交键失效',async(action)=>{
  const p=panel();await show(p);await draft(p)
  api.send.mockRejectedValue({response:{status:503,data:{code:'TECHNICAL_RETRY'}}})
  await p.get('form').trigger('submit');await flushPromises()
  const saved=rfqPending.value[0]!
  expect(saved.state).toBe('ROLLED_BACK')
  await button(p,'retry').trigger('click');await flushPromises()
  expect(api.send.mock.calls[1]!.slice(0,4)).toEqual(api.send.mock.calls[0]!.slice(0,4))
  if(action==='编辑字段') await p.get('input[name="title"]').setValue('已改正文')
  if(action==='取消编辑') await button(p,'cancel').trigger('click')
  if(action==='新建询价') await button(p,'new').trigger('click')
  if(action==='刷新列表') await button(p,'refresh').trigger('click')
  if(action==='切换对象') await p.get('tbody button').trigger('click')
  if(action==='折叠面板') await button(p,'toggle').trigger('click')
  await flushPromises();expect(rfqPending.value).toHaveLength(0)
})
it('已记录的业务拒绝显示原决定，写入前拒绝显示业务原因，换身份清除待核命令',async()=>{
  const p=panel();await show(p);await draft(p)
  api.send.mockRejectedValue({response:{status:422,data:{code:'RFQ_SOURCE_INVALID'}}})
  await p.get('form').trigger('submit');await flushPromises()
  expect(p.text()).toContain('来源对象或版本已变化');expect(p.text()).not.toContain('已记录拒绝决定')
  await p.get('tbody button').trigger('click');await flushPromises()
  await p.findAll('button').find(b=>b.text()==='发行询价')!.trigger('click')
  api.send.mockImplementation(async(_m,_p,key)=>{throw {response:{status:422,data:{...result(key),outcome:'REJECTED',
    effect:'ISSUE_REJECTED',errorCode:'RFQ_APPROVAL_REJECTED'}}}})
  await p.get('form').trigger('submit');await flushPromises();expect(p.text()).toContain('已记录拒绝决定')
  await draft(p);api.send.mockRejectedValue(new Error('RFQ_OUTCOME_UNKNOWN'))
  await p.get('form').trigger('submit');await flushPromises()
  localStorage.setItem(AUTH_EPOCH,crypto.randomUUID());window.dispatchEvent(new Event(AUTH_EVENT));await flushPromises()
  expect(rfqPending.value).toHaveLength(0);expect(p.find('form').exists()).toBe(false)
})
it('切换对象后只接收当前请求和当前原件，晚到旧对象不能替换详情',async()=>{
  const other={...row,id:crypto.randomUUID(),rfqNo:'RFQ-000000000005'}
  api.records.mockResolvedValue({items:[row,other]})
  const p=panel();await show(p);const old=deferred<unknown>()
  api.detail.mockReturnValueOnce(old.promise).mockResolvedValueOnce({...other,data:{},states:[]})
  await p.findAll('tbody button')[0]!.trigger('click');await p.findAll('tbody button')[1]!.trigger('click');await flushPromises()
  old.resolve({...row,data:{},states:[]});await flushPromises()
  expect(p.get('h3').text()).toContain(other.rfqNo)
})
