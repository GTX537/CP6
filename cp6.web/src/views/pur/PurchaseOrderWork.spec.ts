import { describe, expect, it } from 'vitest'
import { matchesPoReceipt } from '@/auth/poRecovery'

const order = '0aee5ea7-9e87-4f0b-a600-a940030c1111'
const key = '5cc2aff3-8063-4572-91fb-f95043b14b2f'
const workId = '8b348c35-fc99-4ee8-b375-3404ac76ab68'
const revisionId = 'c340cbfd-f45d-4e41-ab7f-e24dabe10bab'
const requestHash = 'a'.repeat(64)
const request = { workId, revisionId, kind: 'CANCEL', operation: 'START' }
const intent = { action: 'work', stamp: '模拟采购员', key, target: order, raw: JSON.stringify(request), requestHash, attempt: 1, state: 'UNKNOWN' }
const receipt = {
  commandId: key, targetId: order, poId: order, requestHash, outcome: 'SUCCEEDED', effect: 'PO_WORK_RECORDED',
  resource: { kind: 'FULFILMENT_WORK', id: workId, version: 'v1', businessRevision: '1' },
  data: { ...request, phase: 'DRAINING', version: 'v1', outcome: 'NOT_APPLIED' },
}

describe('履约原键回执', () => {
  it('只确认本单、本修订、本工作及本步操作', () => {
    expect(matchesPoReceipt(intent, { ...receipt, data: { ...receipt.data, workId: workId.toUpperCase() } })).toBe(true)
    expect(matchesPoReceipt(intent, { ...receipt, resource: { ...receipt.resource, id: order } })).toBe(false)
    expect(matchesPoReceipt(intent, { ...receipt, data: { ...receipt.data, operation: 'RESUME' } })).toBe(false)
    expect(matchesPoReceipt(intent, { ...receipt, data: { ...receipt.data, kind: 'DELAY' } })).toBe(false)
  })
  it.each(['workId', 'revisionId', 'kind', 'operation'])('两侧或单侧缺少 %s 时保持待核', field => {
    const left: Record<string, unknown> = { ...request }, right: Record<string, unknown> = { ...receipt.data }
    delete left[field]
    delete right[field]
    const incomplete = { ...intent, raw: JSON.stringify(left) }
    expect(matchesPoReceipt(incomplete, receipt)).toBe(false)
    expect(matchesPoReceipt(incomplete, { ...receipt, data: right })).toBe(false)
    expect(matchesPoReceipt(intent, { ...receipt, data: right })).toBe(false)
    expect(matchesPoReceipt(intent, { ...receipt, data: { ...receipt.data, [field]: null } })).toBe(false)
  })
})

import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, vi } from 'vitest'
import { commercialOrders, type WorkView } from '@/api/pur/commercialOrders'
import { poPending, syncPoIdentity } from '@/auth/poRecovery'
import PurchaseOrderWork from './PurchaseOrderWork.vue'

const actor = vi.hoisted(()=>({ stamp:'隔离采购员' }))
vi.mock('@/auth/identity',()=>({identityStamp:()=>actor.stamp,AUTH_EVENT:'po-work-identity'}))
vi.mock('vue-i18n',async original=>({...await original<typeof import('vue-i18n')>(),useI18n:()=>({t:(value:string)=>value})}))
vi.mock('@/api/http',()=>({default:{}}))
vi.mock('@/api/pur/commercialOrders',async original=>({
  ...await original<typeof import('@/api/pur/commercialOrders')>(),
  commercialOrders:{options:vi.fn(),fulfilment:vi.fn(),send:vi.fn(),original:vi.fn()},
}))
const view:WorkView = {
  orderId:order, revisionId, releaseId:key,version:'v1',actions:['CANCEL','DELAY'],works:[],paths:[],
  items:[{portionId:key,scheduleId:workId,initial:'100',effective:'100',received:'40',inTransit:'0',disposed:'0',overExecution:'0',
    available:'60',state:'OPEN',uomCode:'EA'}],
}
function original() {
  const saved=poPending.value!
  const raw=JSON.parse(saved.raw)
  return {...receipt,commandId:saved.key,requestHash:saved.requestHash,
    resource:{...receipt.resource,id:raw.workId},data:{...receipt.data,...raw}}
}
async function form() {
  const wrapper=mount(PurchaseOrderWork)
  await flushPromises()
  await wrapper.get('button').trigger('click')
  await wrapper.get('form input').setValue(order.toUpperCase())
  await wrapper.get('form').trigger('submit')
  await flushPromises()
  expect(wrapper.findAll('option').map(x=>x.text())).toEqual(['取消剩余量'])
  await wrapper.get('[type=checkbox]').setValue(true)
  await wrapper.get('input[maxlength]').setValue('模拟取消')
  return wrapper
}
describe('履约工作页面',()=>{
  beforeEach(()=>{
    vi.resetAllMocks()
    sessionStorage.clear()
    actor.stamp+='一'
    syncPoIdentity()
    vi.mocked(commercialOrders.options).mockResolvedValue({capabilities:['pur-po:work.read','pur-po:command.read','pur-po:cancel.apply'],canWriteCommercial:true})
    vi.mocked(commercialOrders.fulfilment).mockResolvedValue(view)
  })
  it('发出前保存待核，刷新仅查原键，旧页面迟到结果不生效',async()=>{
    let resolve!:(v:unknown)=>void
    vi.mocked(commercialOrders.send).mockImplementation(()=>new Promise(r=>{resolve=r}))
    const first=await form()
    await first.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(commercialOrders.send).toHaveBeenCalledOnce())
    const saved=poPending.value!
    expect(JSON.parse(sessionStorage.getItem('cp6-pur-po-commands-v1')!)).toEqual(saved)
    expect(saved.state).toBe('UNKNOWN')
    expect(JSON.parse(saved.raw).items[0].quantity).toBe('60')
    const valid=original()
    first.unmount()
    vi.mocked(commercialOrders.original).mockRejectedValueOnce(new Error('PO_NOT_FOUND'))
    const second=mount(PurchaseOrderWork)
    await flushPromises()
    expect(commercialOrders.original).toHaveBeenCalledWith(saved.key)
    resolve(valid)
    await flushPromises()
    expect(poPending.value?.key).toBe(saved.key)
    expect(second.text()).not.toContain('同键同体重试')
    vi.mocked(commercialOrders.original).mockResolvedValueOnce(valid)
    await second.get('.recovery button').trigger('click')
    await flushPromises()
    expect(poPending.value).toBeNull()
    expect(commercialOrders.send).toHaveBeenCalledOnce()
    second.unmount()
  })
  it('收货与取消同毫秒时明确拒绝，提示核对单据并允许改稿',async()=>{
    vi.mocked(commercialOrders.send).mockRejectedValueOnce({response:{status:409,data:{code:'PO_RECEIPT_TIME_AMBIGUOUS'}}})
    const wrapper=await form()
    await wrapper.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(commercialOrders.send).toHaveBeenCalledOnce())
    await flushPromises()
    expect(wrapper.get('[role=status]').text()).toBe('收货时间与取消时间无法区分先后，请核对单据。')
    expect(poPending.value?.state).toBe('ROLLED_BACK')
    expect(wrapper.get('.recovery').text()).not.toContain('结果待核')
    await wrapper.findAll('.recovery button').find(b=>b.text()==='修改原请求')!.trigger('click')
    expect(poPending.value).toBeNull()
    expect(commercialOrders.original).not.toHaveBeenCalled()
    wrapper.unmount()
  })
  it.each([false,true])('写入明确未取得事务前提，可改稿或重新选择，是否同键重试 %s',async retry=>{
    const send=vi.mocked(commercialOrders.send)
    if (retry) send.mockRejectedValueOnce({response:{status:503,data:{code:'TECHNICAL_RETRY'}}})
    send.mockRejectedValueOnce({response:{status:503,data:{code:'PO_OWNER_ATOMICITY_UNAVAILABLE'}}})
    const wrapper=await form()
    await wrapper.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(poPending.value?.state).toBe('ROLLED_BACK'))
    const saved=poPending.value!
    if (retry) await wrapper.findAll('.recovery button')[1]!.trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('事务条件')
    expect(poPending.value?.state).toBe('ROLLED_BACK')
    expect(send).toHaveBeenLastCalledWith('orders/'+order+'/fulfilment',saved.key,saved.raw,'POST')
    vi.mocked(commercialOrders.original).mockRejectedValueOnce({response:{status:404,data:{code:'PO_NOT_FOUND'}}})
    await wrapper.get('.recovery button').trigger('click')
    await flushPromises()
    expect(poPending.value?.state).toBe('ROLLED_BACK')
    await wrapper.findAll('.recovery button')[2]!.trigger('click')
    await flushPromises()
    expect(poPending.value).toBeNull()
    expect(wrapper.get<HTMLInputElement>('input[maxlength]').element.value).toBe('模拟取消')
    expect(send).toHaveBeenCalledTimes(retry?2:1)
    wrapper.unmount()
  })
  it('原子事务前提拒绝后重挂，已无写权仍可放弃原稿，查阅超执行量',async()=>{
    vi.mocked(commercialOrders.send).mockRejectedValueOnce({response:{status:503,data:{code:'PO_OWNER_ATOMICITY_UNAVAILABLE'}}})
    const first=await form()
    await first.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(poPending.value?.state).toBe('ROLLED_BACK'))
    first.unmount()
    vi.mocked(commercialOrders.options).mockResolvedValueOnce({capabilities:['pur-po:work.read','pur-po:command.read'],canWriteCommercial:false})
    const wrapper=mount(PurchaseOrderWork)
    await flushPromises()
    expect(wrapper.text()).not.toContain('同键同体重试')
    await wrapper.findAll('.recovery button').find(b=>b.text()==='放弃原稿并重新选择')!.trigger('click')
    expect(poPending.value).toBeNull()
    vi.mocked(commercialOrders.fulfilment).mockResolvedValueOnce({...view,items:[{...view.items[0]!,effective:'40',received:'50',
      disposed:'60',overExecution:'10.000000',state:'DISPUTED',available:null}]})
    await wrapper.get('form input').setValue(order)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('table').text()).toContain('10.000000')
    expect(wrapper.get('table').text()).toContain('有争议')
    expect(commercialOrders.send).toHaveBeenCalledOnce()
    wrapper.unmount()
  })
  it.each([false,true])('写入统一拒绝后清除受限输入并返回选单，是否同键重试 %s',async retry=>{
    const send=vi.mocked(commercialOrders.send)
    if (retry) send.mockRejectedValueOnce({response:{status:503,data:{code:'TECHNICAL_RETRY'}}})
    send.mockRejectedValueOnce({response:{status:404,data:{code:'PO_NOT_FOUND'}}})
    const wrapper=await form()
    await wrapper.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(send).toHaveBeenCalledOnce())
    if (retry) await wrapper.findAll('.recovery button')[1]!.trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('当前范围内未找到原件')
    expect(wrapper.find('table').exists()).toBe(false)
    expect(wrapper.get<HTMLInputElement>('form input').element.value).toBe('')
    expect(wrapper.get('form input').attributes('disabled')).toBeUndefined()
    expect(poPending.value).toBeNull()
    expect(sessionStorage.getItem('cp6-pur-po-commands-v1')).toBeNull()
    expect(send).toHaveBeenCalledTimes(retry?2:1)
    expect(commercialOrders.original).not.toHaveBeenCalled()
    wrapper.unmount()
  })
  it.each([
    [503,'PO_OUTCOME_UNKNOWN'],[503,'PO_OWNER_UNAVAILABLE'],[404,'OTHER'],[409,'PO_COMMAND_CONTENT_CONFLICT'],
    [409,'PO_COMMAND_BUSY'],[422,'PO_OUTCOME_UNKNOWN'],[400,'PO_NOT_FOUND'],[503,'PO_INVALID_INPUT'],
    [0,'TECHNICAL_RETRY'],
  ])('写入 %i %s 和原键未命中都不证明无效果',async(status,code)=>{
    vi.mocked(commercialOrders.send).mockRejectedValueOnce(status ? {response:{status,data:{code}}} : new Error(String(code)))
    vi.mocked(commercialOrders.original).mockRejectedValueOnce({response:{status:404,data:{code:'PO_NOT_FOUND'}}})
    const wrapper=await form()
    await wrapper.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(commercialOrders.send).toHaveBeenCalledOnce())
    const saved=poPending.value!
    expect(saved.state).toBe('UNKNOWN')
    await wrapper.get('.recovery button').trigger('click')
    await flushPromises()
    expect(poPending.value).toEqual(saved)
    expect(commercialOrders.original).toHaveBeenCalledWith(saved.key)
    expect(wrapper.findAll('.recovery button')).toHaveLength(1)
    expect(wrapper.text()).toContain('只能查询原键')
    expect(commercialOrders.send).toHaveBeenCalledOnce()
    wrapper.unmount()
  })
  it('同键重试失联后重挂，原键查回收到事务前提拒绝仍不得改稿',async()=>{
    vi.mocked(commercialOrders.send)
      .mockRejectedValueOnce({response:{status:400,data:{code:'RFQ_INVALID_DECIMAL'}}})
      .mockRejectedValueOnce(new Error('网络中断'))
    const first=await form()
    await first.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(poPending.value?.state).toBe('ROLLED_BACK'))
    expect(first.text()).toContain('小数位数')
    const saved=poPending.value!
    await first.findAll('.recovery button')[1]!.trigger('click')
    await flushPromises()
    expect(poPending.value).toEqual({...saved,state:'UNKNOWN',attempt:2})
    first.unmount()
    vi.mocked(commercialOrders.original).mockRejectedValueOnce({response:{status:503,data:{code:'PO_OWNER_ATOMICITY_UNAVAILABLE'}}})
    const second=mount(PurchaseOrderWork)
    await flushPromises()
    expect(commercialOrders.original).toHaveBeenCalledWith(saved.key)
    expect(second.text()).toContain('只能查询原键')
    expect(second.findAll('.recovery button')).toHaveLength(1)
    expect(commercialOrders.send).toHaveBeenCalledTimes(2)
    expect(poPending.value).toEqual({...saved,state:'UNKNOWN',attempt:2})
    second.unmount()
  })
  it('回滚后同键同体重试，临时拒绝可改稿，改稿换键，身份变化弃旧结果',async()=>{
    vi.mocked(commercialOrders.send)
      .mockRejectedValueOnce({response:{status:503,data:{code:'TECHNICAL_RETRY'}}})
      .mockRejectedValueOnce({response:{status:409,data:{code:'PO_WORK_HELD_OR_DISPUTED'}}})
      .mockRejectedValueOnce(new Error('PO_OUTCOME_UNKNOWN'))
    const wrapper=await form()
    await wrapper.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(poPending.value?.state).toBe('ROLLED_BACK'))
    const old=poPending.value!
    await wrapper.findAll('.recovery button')[1]!.trigger('click')
    await flushPromises()
    expect(commercialOrders.send).toHaveBeenLastCalledWith('orders/'+order+'/fulfilment',old.key,old.raw,'POST')
    expect(poPending.value?.state).toBe('ROLLED_BACK')
    await wrapper.findAll('.recovery button')[2]!.trigger('click')
    await flushPromises()
    await wrapper.get('input[maxlength]').setValue('改为模拟取消')
    await wrapper.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(()=>expect(poPending.value?.state).toBe('UNKNOWN'))
    expect(poPending.value?.key).not.toBe(old.key)
    actor.stamp+='二'
    window.dispatchEvent(new Event('po-work-identity'))
    await flushPromises()
    expect(poPending.value).toBeNull()
    expect(wrapper.text()).not.toContain('改为模拟取消')
    wrapper.unmount()
  })
  it('无查看动作隐藏，切换目标后丢弃旧详情',async()=>{
    vi.mocked(commercialOrders.options).mockResolvedValueOnce({capabilities:[],canWriteCommercial:false})
    const hidden=mount(PurchaseOrderWork)
    await flushPromises()
    expect(hidden.find('button').exists()).toBe(false)
    hidden.unmount()
    let resolve!:(v:WorkView)=>void
    vi.mocked(commercialOrders.fulfilment).mockImplementationOnce(()=>new Promise(r=>{ resolve=r }))
    const wrapper=mount(PurchaseOrderWork)
    await flushPromises()
    await wrapper.get('button').trigger('click')
    await wrapper.get('form input').setValue(order)
    await wrapper.get('form').trigger('submit')
    await wrapper.get('form input').setValue(workId)
    resolve(view)
    await flushPromises()
    expect(wrapper.find('table').exists()).toBe(false)
    wrapper.unmount()
  })
})
