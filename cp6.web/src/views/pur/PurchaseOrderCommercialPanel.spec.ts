import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import PurchaseOrderCommercialPanel from './PurchaseOrderCommercialPanel.vue'
import { createPoDraft, matchesPoReceipt, poPending, syncPoIdentity, type PoIntent } from '@/auth/poRecovery'
import { commercialOrders } from '@/api/pur/commercialOrders'

const actor=vi.hoisted(()=>({stamp:'模拟采购员'}))
vi.mock('@/auth/identity',()=>({identityStamp:()=>actor.stamp,AUTH_EVENT:'po-test-identity'}))
vi.mock('vue-i18n',async original=>({...await original<typeof import('vue-i18n')>(),useI18n:()=>({t:(key:string)=>key})}))
vi.mock('@/api/pur/commercialOrders',async original=>({
  ...await original<typeof import('@/api/pur/commercialOrders')>(),
  commercialOrders:{options:vi.fn(),order:vi.fn(),preparation:vi.fn(),send:vi.fn(),original:vi.fn()},
}))
const group='aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', order='bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
const key='cccccccc-cccc-4ccc-8ccc-cccccccccccc'
const { fence:fencePo, invalidate:invalidatePoDraft, query:recoverPo, retry:retryPo, submit:submitPo } = createPoDraft()
const intent=():PoIntent=>({action:'create',stamp:actor.stamp,target:group,key,raw:'{"scope":"模拟"}',requestHash:'a'.repeat(64),attempt:1,state:'UNKNOWN'})
const reply=(k=key)=>({targetId:group,commandId:k,poId:order,requestHash:poPending.value?.requestHash??'a'.repeat(64),outcome:'SUCCEEDED',effect:'PO_CREATED',
  resource:{kind:'ORDER',id:order,version:'AQ==',businessRevision:'1'}})
describe('来源订单回执与共享恢复记录',()=>{
  beforeEach(()=>{
    sessionStorage.clear();actor.stamp+='一';syncPoIdentity();vi.clearAllMocks()
    vi.mocked(commercialOrders.options).mockResolvedValue({capabilities:['pur-po:create.execute'],canWriteCommercial:true})
  })
  it('从申请转单链接只读打开原采购单，不发送新命令',async()=>{
    const prior=window.location.href
    window.history.replaceState(null,'','/pur/po?poId='+order.toUpperCase())
    vi.mocked(commercialOrders.order).mockRejectedValueOnce({response:{status:404,data:{code:'PO_NOT_FOUND'}}})
    const panel=mount(PurchaseOrderCommercialPanel)
    try{
      await flushPromises()
      expect(commercialOrders.order).toHaveBeenCalledWith(order)
      expect(commercialOrders.send).not.toHaveBeenCalled()
      expect((panel.get('input').element as HTMLInputElement).value).toBe(order)
    }finally{
      panel.unmount()
      window.history.replaceState(null,'',prior)
    }
  })
  it('合法回执按 UUID 值匹配，另一组、另一效果和无效代次被拒绝',()=>{
    expect(matchesPoReceipt(intent(),{...reply(),targetId:group.toUpperCase()})).toBe(true)
    expect(matchesPoReceipt(intent(),{...reply(),targetId:order})).toBe(false)
    expect(matchesPoReceipt(intent(),{...reply(),effect:'toString'})).toBe(false)
    expect(matchesPoReceipt({...intent(),attempt:Infinity},reply())).toBe(false)
  })
  it.each([['key','commandId'],['target','targetId'],['action','effect'],['requestHash','requestHash']])('两侧同缺或单侧缺 %s 均保留待核', (left,right)=>{
    const p:Record<string,unknown>={...intent()}, r:Record<string,unknown>={...reply()}
    delete p[left]
    expect(matchesPoReceipt(p,r)).toBe(false)
    delete r[right]
    expect(matchesPoReceipt(p,r)).toBe(false)
    expect(matchesPoReceipt(intent(),r)).toBe(false)
  })
  it.each(['kind','id','businessRevision','version'])('空资源字段 %s 被拒绝',(name)=>{
    expect(matchesPoReceipt(intent(),{...reply(),resource:{...reply().resource,[name]:''}})).toBe(false)
    expect(matchesPoReceipt(intent(),{...reply(),resource:Object.create(reply().resource)})).toBe(false)
  })
  it('授权采购占用旧份额时提示改用新申请',async()=>{
    vi.mocked(commercialOrders.send).mockRejectedValueOnce({response:{status:422,data:{code:'PR_SHARE_SUPERSEDED'}}})
    const panel=mount(PurchaseOrderCommercialPanel)
    await panel.get('button').trigger('click');await flushPromises()
    const form=panel.findAll('form')[1]!
    await form.get('input').setValue(group)
    await form.findAll('input')[1]!.setValue('模拟摘要')
    await form.trigger('submit')
    await vi.waitFor(()=>expect(panel.text()).toContain('申请已拆分或合并，请改用新申请'))
    panel.unmount()
  })
  it('折叠、重开后丢弃迟到的创建回包，按原键查回成功',async()=>{
    let resolve!:(value:unknown)=>void
    vi.mocked(commercialOrders.send).mockImplementation(()=>new Promise(r=>{resolve=r}))
    vi.mocked(commercialOrders.original).mockImplementation(async k=>reply(k))
    const wrapper=mount(PurchaseOrderCommercialPanel)
    await wrapper.get('button').trigger('click');await flushPromises()
    const forms=wrapper.findAll('form')
    await forms[1]!.get('input').setValue(group)
    await forms[1]!.findAll('input')[1]!.setValue('模拟摘要')
    await forms[1]!.trigger('submit')
    await vi.waitFor(()=>expect(poPending.value?.target).toBe(group))
    const pending=poPending.value!
    expect(pending.target).toBe(group)
    await wrapper.get('button').trigger('click')
    resolve(reply(pending.key));await flushPromises()
    expect(poPending.value?.key).toBe(pending.key)
    await wrapper.get('button').trigger('click');await flushPromises()
    expect(commercialOrders.original).toHaveBeenCalledWith(pending.key)
    expect(poPending.value).toBeNull()
    wrapper.unmount()
  })
  it('共享存储代次已更新时，旧查询成功也不能删除新记录',async()=>{
    vi.mocked(commercialOrders.send).mockRejectedValue(new Error('PO_OUTCOME_UNKNOWN'))
    await expect(submitPo('create',group,'{}')).rejects.toThrow()
    const saved=poPending.value!
    vi.mocked(commercialOrders.original).mockImplementation(async()=>{
      sessionStorage.setItem('cp6-pur-po-commands-v1',JSON.stringify({...saved,attempt:saved.attempt+1}))
      return reply(saved.key)
    })
    await recoverPo(saved)
    expect(JSON.parse(sessionStorage.getItem('cp6-pur-po-commands-v1')!).attempt).toBe(2)
  })
  it('正式来源组的封闭凭证必须覆盖原路径、原份额和原清单',()=>{
    const manifestHash='a'.repeat(64), p={...intent(),raw:JSON.stringify({canonicalGroupKey:group,manifestHash})}
    const ref={owner:'PUR-PO',id:key,version:'1'}
    const fence={ref,canonicalGroupKey:group,manifestHash,generation:'1',closedThrough:'模拟截止',
      terminal:'CANCELLED_NO_EFFECT',coveredPaths:['/api/pur/po/v1/groups/'+group+'/create-order'],shareGrantRefs:[ref]}
    const data={canonicalGroupKey:group,manifestHash,generation:'1',terminal:true,completeForManifest:true,
      outcome:'CANCELLED_NO_EFFECT',fence,poLines:[],possibleEffects:[]}
    const result={...reply(),outcome:'CANCELLED_NO_EFFECT',effect:'PO_CREATION_FENCED',
      resource:{id:group,kind:'GROUP',businessRevision:'1',version:'1'},data}
    expect(matchesPoReceipt(p,result)).toBe(true)
    expect(matchesPoReceipt({...p,raw:'{}'},{...result,data:{...data,manifestHash:undefined}})).toBe(false)
    expect(matchesPoReceipt(p,{...result,data:{...data,fence:{...fence,coveredPaths:[]}}})).toBe(false)
    expect(matchesPoReceipt(p,{...result,data:{...data,fence:{...fence,shareGrantRefs:[{...ref,id:''}]}}})).toBe(false)
  })
  it('隐藏原件的404保留同键，封闭回执必须绑定两个命令键和原请求',async()=>{
    const hidden={response:{status:404,data:{code:'PO_NOT_FOUND'}}}
    vi.mocked(commercialOrders.send).mockRejectedValue(hidden)
    await expect(submitPo('acknowledge',order,'{}')).rejects.toBe(hidden)
    const original=poPending.value!
    expect(original.state).toBe('UNKNOWN')
    const fenceReply=()=>({commandId:original.key,fenceCommandId:poPending.value?.fenceKey,outcome:'CANCELLED_NO_EFFECT',
      effect:'LOCAL_COMMAND_FENCED',targetId:order,requestHash:original.requestHash,originalMethod:'POST',
      originalPath:'/api/pur/po/v1/orders/'+order+'/acknowledgements'})
    vi.mocked(commercialOrders.send).mockImplementation(async()=>({...fenceReply(),fenceCommandId:null}))
    await expect(fencePo(original)).rejects.toThrow('PO_RECEIPT_MISMATCH')
    const fenced=poPending.value!
    expect(fenced.key).toBe(original.key)
    vi.mocked(commercialOrders.original).mockImplementation(async()=>fenceReply())
    await expect(recoverPo(fenced)).rejects.toThrow('PO_FENCED_NO_EFFECT')
    expect(poPending.value).toBeNull()
  })
  it('确认回滚后重放精确原字节，编辑后另起意图',async()=>{
    const rolled={response:{status:503,data:{code:'TECHNICAL_RETRY'}}}
    vi.mocked(commercialOrders.send).mockRejectedValue(rolled)
    const raw='{ "quantity": "60.000000" }'
    await expect(submitPo('create',group,raw)).rejects.toBe(rolled)
    const first=poPending.value!
    expect(first.state).toBe('ROLLED_BACK')
    await expect(retryPo(first)).rejects.toBe(rolled)
    expect(poPending.value).toMatchObject({key:first.key,attempt:2,raw})
    expect(commercialOrders.send).toHaveBeenLastCalledWith('groups/'+group+'/create-order',first.key,raw,'POST')
    invalidatePoDraft()
    await expect(submitPo('create',group,'{}')).rejects.toBe(rolled)
    expect(poPending.value!.key).not.toBe(first.key)
  })
  it('打开第二个面板后，第一个面板仍能按原键和原正文完成重试',async()=>{
    const manifestHash = '4'.repeat(64)
    const raw = JSON.stringify({ canonicalGroupKey: group, manifestHash })
    vi.mocked(commercialOrders.original).mockRejectedValue(new Error('PO_NOT_FOUND'))
    vi.mocked(commercialOrders.send).mockRejectedValueOnce({ response: { status: 503, data: { code: 'TECHNICAL_RETRY' } } })
    vi.mocked(commercialOrders.order).mockResolvedValue({
      id: order, poNo: '模拟订单', version: 'AQ==', revisionVersion: 'AQ==', initialRevisionId: key,
      contentHash: manifestHash, state: 'DRAFT', confirmation: 'NOT_CONFIRMED', supplier: '模拟供应商', currency: 'CNY',
      content: { lines: [], rates: [] }, events: [], responseHeads: [], supplierCommitmentChanged: [],
    })
    const first = mount(PurchaseOrderCommercialPanel)
    const second = mount(PurchaseOrderCommercialPanel)
    try {
      await first.get('button').trigger('click')
      await flushPromises()
      const form = first.findAll('form')[1]!
      await form.findAll('input')[0]!.setValue(group)
      await form.findAll('input')[1]!.setValue(manifestHash)
      await form.trigger('submit')
      await vi.waitFor(() => expect(poPending.value?.state).toBe('ROLLED_BACK'))
      const saved = poPending.value!
      expect(saved.raw).toBe(raw)

      await second.get('button').trigger('click')
      await flushPromises()
      expect(poPending.value).toMatchObject({ key: saved.key, raw, state: 'ROLLED_BACK' })
      expect(JSON.parse(sessionStorage.getItem('cp6-pur-po-commands-v1')!)).toMatchObject({ key: saved.key, raw })

      vi.mocked(commercialOrders.send).mockImplementationOnce(async (_, key) => reply(key))
      const retry = first.findAll('button').find(button => button.text() === '同键同体重试')
      expect(retry).toBeDefined()
      await retry!.trigger('click')
      await vi.waitFor(() => expect(poPending.value).toBeNull())
      expect(commercialOrders.send).toHaveBeenLastCalledWith('groups/'+group+'/create-order', saved.key, raw, 'POST')
      expect(sessionStorage.getItem('cp6-pur-po-commands-v1')).toBeNull()
      await flushPromises()
      expect(first.get('article h3').text()).toBe('模拟订单')
    } finally {
      second.unmount()
      first.unmount()
    }
  })
  it('改动共享记录所属的草稿才会作废回滚键，另一个面板的编辑与换来源保留同键',async()=>{
    const rolled = { response: { status: 503, data: { code: 'TECHNICAL_RETRY' } } }
    vi.mocked(commercialOrders.send).mockRejectedValue(rolled)
    const first = mount(PurchaseOrderCommercialPanel)
    const second = mount(PurchaseOrderCommercialPanel)
    try {
      await first.get('button').trigger('click')
      await second.get('button').trigger('click')
      await flushPromises()
      const otherForm = first.findAll('form')[1]!
      const ownForm = second.findAll('form')[1]!
      await ownForm.findAll('input')[0]!.setValue(group)
      await ownForm.findAll('input')[1]!.setValue('5'.repeat(64))
      await ownForm.trigger('submit')
      await vi.waitFor(() => expect(poPending.value?.state).toBe('ROLLED_BACK'))
      const saved = poPending.value!

      await otherForm.findAll('input')[0]!.setValue(order)
      await otherForm.get('select').setValue('createAuthorized')
      expect(poPending.value?.key).toBe(saved.key)

      await ownForm.findAll('input')[1]!.setValue('6'.repeat(64))
      expect(poPending.value).toBeNull()
      await ownForm.trigger('submit')
      await vi.waitFor(() => expect(poPending.value?.state).toBe('ROLLED_BACK'))
      expect(poPending.value!.key).not.toBe(saved.key)
      expect(JSON.parse(poPending.value!.raw).manifestHash).toBe('6'.repeat(64))
    } finally {
      second.unmount()
      first.unmount()
    }
  })
  it('第二个面板的初始化与换来源不抢查询第一个面板正在提交的原键',async()=>{
    let complete!: (value: unknown) => void
    vi.mocked(commercialOrders.send).mockImplementationOnce(() => new Promise(resolve => { complete = resolve }))
    const first = mount(PurchaseOrderCommercialPanel)
    const second = mount(PurchaseOrderCommercialPanel)
    try {
      await first.get('button').trigger('click')
      await flushPromises()
      const form = first.findAll('form')[1]!
      await form.findAll('input')[0]!.setValue(group)
      await form.findAll('input')[1]!.setValue('7'.repeat(64))
      await form.trigger('submit')
      await vi.waitFor(() => expect(poPending.value?.state).toBe('UNKNOWN'))
      const saved = poPending.value!

      await second.get('button').trigger('click')
      await flushPromises()
      await second.get('select').setValue('createAuthorized')
      expect(commercialOrders.original).not.toHaveBeenCalled()
      expect(poPending.value?.key).toBe(saved.key)

      complete(reply(saved.key))
      await vi.waitFor(() => expect(poPending.value).toBeNull())
    } finally {
      second.unmount()
      first.unmount()
    }
  })
  it('以准备单和修订各自的对象匹配回执，缺少双方修订时拒绝发行',()=>{
    const result={...reply(),resource:{...reply().resource,kind:'REVISION',id:key},targetId:order,effect:'PO_RELEASED'}
    const p={...intent(),action:'release',target:order,revision:key}
    expect(matchesPoReceipt(p,result)).toBe(true)
    expect(matchesPoReceipt({...p,revision:undefined},{...result,resource:{...result.resource,id:undefined}})).toBe(false)
    expect(matchesPoReceipt({...p,revision:group},result)).toBe(false)
    expect(matchesPoReceipt({...intent(),action:'validatePreparation'},{...reply(),effect:'PREPARATION_VALIDATED',resource:{...reply().resource,kind:'PREPARATION',id:group}})).toBe(true)
  })
  it('已登记的交期拒绝按原键结束，缺少原因的拒绝保留',async()=>{
    const result=()=>({...reply(poPending.value!.key),targetId:order,outcome:'REJECTED',effect:'CONFIRMATION_BLOCKED',errorCode:'PO_DELIVERY_CONFLICT',
      resource:{...reply().resource,kind:'CONFIRMATION'}})
    vi.mocked(commercialOrders.send).mockImplementation(async()=>({...result(),errorCode:null}))
    await expect(submitPo('confirm',order,'{}')).rejects.toThrow('PO_RECEIPT_MISMATCH')
    const old=poPending.value!
    vi.mocked(commercialOrders.original).mockImplementation(async()=>result())
    await expect(recoverPo(old)).rejects.toThrow('PO_RECORDED_PO_DELIVERY_CONFLICT')
    expect(poPending.value).toBeNull()
  })
  it('本面板切换来源和身份后，旧请求不能删除待核记录或回填旧页面',async()=>{
    let resolve!:(value:unknown)=>void
    vi.mocked(commercialOrders.send).mockImplementation(()=>new Promise(r=>{resolve=r}))
    const a=mount(PurchaseOrderCommercialPanel),b=mount(PurchaseOrderCommercialPanel)
    await a.get('button').trigger('click');await b.get('button').trigger('click');await flushPromises()
    const form=a.findAll('form')[1]!
    await form.get('input').setValue(group);await form.findAll('input')[1]!.setValue('原摘要')
    await form.trigger('submit')
    await vi.waitFor(()=>expect(poPending.value?.target).toBe(group))
    const saved=poPending.value!
    await a.get('select').setValue('createAuthorized')
    resolve(reply(saved.key));await flushPromises()
    expect(poPending.value?.key).toBe(saved.key)
    actor.stamp+='另一个身份';window.dispatchEvent(new Event('po-test-identity'));await flushPromises()
    expect(poPending.value).toBeNull()
    expect(a.find('article').exists()).toBe(false)
    a.unmount();b.unmount()
  })
  it('从页面新建准备单会使用当前采购员、唯一站点和服务生成的准备单标识',async()=>{
    vi.mocked(commercialOrders.options).mockResolvedValue({actorKey:order,sites:[{siteKey:'BPA'}],
      capabilities:['pur-po:create.prepare'],canWriteCommercial:true})
    vi.mocked(commercialOrders.send).mockImplementation(async(path,k)=>{
      expect(path).toBe('preparations')
      return {...reply(k),commandId:k,targetId:k,effect:'PREPARATION_CREATED',resource:{kind:'PREPARATION',id:group,version:'AQ==',businessRevision:'1'}}
    })
    vi.mocked(commercialOrders.preparation).mockResolvedValue({id:group,version:'AQ==',state:'DRAFT',validatedSnapshotHash:null,input:{siteKey:'BPA'}})
    const view=mount(PurchaseOrderCommercialPanel)
    await view.get('button').trigger('click');await flushPromises()
    await view.get('select').setValue('createAuthorized')
    expect(JSON.parse(view.get('textarea').element.value)).toMatchObject({siteKey:'BPA',buyerKey:order})
    await view.findAll('button').find(b=>b.text()==='新建准备单')!.trigger('click')
    // 浏览器异步计算原文摘要，清空当前微任务队列时它可能仍未返回。
    await vi.waitFor(()=>expect(commercialOrders.preparation).toHaveBeenCalledWith(group))
    await flushPromises()
    expect(view.get('textarea').element.value).toContain('BPA')
    expect(poPending.value).toBeNull()
    view.unmount()
  })
})
