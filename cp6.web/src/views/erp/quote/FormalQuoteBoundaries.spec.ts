import { mount, flushPromises } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { it, expect, vi, beforeEach, afterEach } from 'vitest'
import Panel from '@/views/erp/quote/FormalQuotePanel.vue'
const mock = vi.hoisted(() => ({ post: vi.fn(), get: vi.fn(), stamp: 'A' }))
vi.mock('@/api/http', () => ({ default: {get: mock.get,post: mock.post} }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => mock.stamp, AUTH_EVENT:'cp6-auth-changed' }))
const root='fcd6ac88-4bea-4ae9-bc1b-ce54b684ff4b'
const lineId='48ecce6d-63e8-45a9-bff9-7f6f019b8518'
const op='706d68fe-7a5f-41fe-bf21-a02621c328a8'
const hash='7'.repeat(64)
const reference = (owner: string) => ({ owner, id: lineId, version: '1', digest: hash, purpose: 'QUOTE_READ' })
const product = { owner: 'Main.Erp.ProductIdentity.v1', id: op, version: '1', digest: hash }
const customer = reference('Main.BP')
const priceRef = reference('Main.Price')
const body = { title:'工时服务', baseCd:'B01', staffCd:'S01', manualOriginReason:'委托校准', currency:'JPY',
  mode: 'STANDARD_FORMAL', legalEntityKey: 'QTN-LEGAL', offerKey: 'OFFER-27', customer, requiredDate: '2027-05-01',
  validUntilUtc:'2099-01-01T00:00:00Z',
  terms:{qtnNotes:Array(15).fill(null),calcNotes:Array(8).fill(null),memo:Array(3).fill(null),printTotal:true}, engineeringLineId:lineId, lines:[{lineId,displaySequence:1,itemName1:'校准',quantity:'2',unit:'HOUR',
    unitPrice:'5000',priceSource:'OWNER_PRICE',printTotal:true, product, productType:'SERVICE', priceRef}] }
function result(versionNo=2,phase='SEALED',quoteId=root,operationId=op,action='SEAL') {
  const revision=versionNo*6+2
  const amounts = {net:'10000',tax:versionNo===1?'0':'1000',gross:versionNo===1?'10000':'11000'}
  return {quoteId,operationId,action,versionNo,revision,phase,evidenceMode:'DEMO',body,intentDigest:hash,outcome:'COMMITTED',
    eTag:'"QTN1:'+quoteId+':'+revision+':'+hash+'"',...(phase === 'SEALED' ? {
      versionDigest:String(versionNo).repeat(64), submissionId:lineId, decisionId:op, decision:'APPROVED',
      applicationId:root, disclosures:[], conditions:[], totals:{...amounts,lines:[{lineId,...amounts}]},
    } : {}),
    sources:{taxKind:versionNo===1?'EXEMPT':'ONE_RATE_EXCLUSIVE', priceDigits:0, minorDigits:0,
      validUntil:'2099-01-01T00:00:00Z',tax:{...reference('Main.Tax'),version:String(versionNo+1)},taxRate:versionNo===1?'0':'10',
      customer,customerDisplay:'当前客户',customerKey:'C01',currency:reference('Main.Currency'),currencyCode:'JPY',
      base:reference('Main.Base'),staff:reference('Main.Staff'),policy:{reference:reference('Main.ReviewPolicy'),
        allowManualPrice:false,allowNoEstimate:true,allowZeroPrice:false,minimumApprovers:1},
      lines:[{lineId, product, productType:'SERVICE', unit:{reference:reference('Main.UOM'),unitKey:'HOUR',dimension:'TIME',quantityScale:2},
        price:{validFrom:'2020-01-01T00:00:00Z',minimumQuantity:'1',reference:priceRef,proof:priceRef,bpId:customer.id,product,unit:'HOUR',currency:'JPY',unitPrice:'5000'}}]},
    }
}
let w:any
function open(legacy:any={}) {
  w=mount(Panel,{props:{legacy},global:{plugins:[createI18n({legacy:false,locale:'zh-CN',missingWarn:false,fallbackWarn:false})]}})
}
async function load(r:any) {
  mock.get.mockResolvedValueOnce({data:r})
  await w.get('[data-root]').setValue(root)
  await w.get('[data-load]').trigger('click')
  await flushPromises()
  expect(w.find('[data-phase]').exists()).toBe(true)
}
const button=(name:string) => w.findAll('button').find((b:any)=>b.text()===name)
const prices=()=>w.findAll('input').map((i:any)=>i.element.value).includes('5000')
beforeEach(()=>{mock.stamp='A';mock.post.mockReset();mock.get.mockReset();sessionStorage.clear()})
afterEach(()=>w?.unmount())
it('V1 比较税源和税额变化不应显示内容相同',async()=>{
  open();await load(result())
  mock.get.mockResolvedValueOnce({data:result(1)})
  await button('对比版本').trigger('click');await flushPromises()
  expect(w.text()).toContain('原版摘要')
  expect(w.text().includes('内容相同')).toBe(false)
  expect(w.get('tbody').text()).toContain('taxRate')
  expect(w.get('tbody').text()).toContain('11000')
})
it('V2 当前核对返回同体404后不再显示旧单价',async()=>{
  open();await load(result(0,'DRAFT',root,op,'SAVE'));expect(prices()).toBe(true)
  mock.post.mockRejectedValueOnce({response:{status:404,data:{code:'OBJECT_FORBIDDEN'}}})
  await button('核对当前选择').trigger('click');await flushPromises()
  expect(mock.post).toHaveBeenCalledTimes(1)
  expect(prices()).toBe(false)
})
it('V3 创建未决时旧报价切换，迟到成功不可覆盖新选择',async()=>{
  let done:any
  mock.post.mockImplementationOnce(()=>new Promise(resolve=>done=resolve))
  open({qtnNo:'OLD-A',baseCd:'B01',staffCd:'S01'})
  const inputs=w.findAll('.grid input');await inputs[1].setValue('QTN-LEGAL');await inputs[2].setValue('B01');await inputs[3].setValue('S01');await inputs[4].setValue('委托校准')
  await w.get('[data-create]').trigger('click')
  const sent=mock.post.mock.calls[0]![1]
  await w.setProps({legacy:{qtnNo:'OLD-B',baseCd:'B01',staffCd:'S01'}})
  done({data:{...result(0,'DRAFT',sent.quoteId,sent.operationId,'CREATE'),body:sent.body,request:sent,
    sources:null,totals:null,revision:1,eTag:'"QTN1:'+sent.quoteId+':1:'+hash+'"'}})
  await flushPromises()
  expect(w.get('[data-root]').element.value).not.toBe(sent.quoteId)
  expect(w.get('[data-title]').element.value).toBe('OLD-B')
})
it('V4 确认缺来源的503不能永久锁定为未知提交',async()=>{
  open()
  mock.post.mockRejectedValueOnce({response:{status:503,data:{code:'QUOTE_SOURCE_UNAVAILABLE'}}})
  const inputs=w.findAll('.grid input');await inputs[1].setValue('QTN-LEGAL');await inputs[2].setValue('B01');await inputs[3].setValue('S01');await inputs[4].setValue('委托校准')
  await w.get('[data-create]').trigger('click');await flushPromises()
  if(w.find('[data-recover]').exists()){
    mock.get.mockRejectedValueOnce({response:{status:404,data:{code:'OBJECT_FORBIDDEN'}}})
    await w.get('[data-recover]').trigger('click');await flushPromises()
  }
  expect(w.get('[data-reset]').element.disabled).toBe(false)
  expect(w.get('[role=status]').text()).toContain('来源未配置')
  mock.post.mockRejectedValueOnce({response:{status:503,data:{code:'QUOTE_SOURCE_UNAVAILABLE'}}})
  await w.get('[data-retry]').trigger('click')
  await flushPromises()
  expect(mock.post.mock.calls[1]![1]).toEqual(mock.post.mock.calls[0]![1])
})
it('V5 同身份卸载回查时丢弃另一根，保留原键且不重发',async()=>{
  const command={quoteId:root,operationId:op,action:'CREATE',reason:'已发',body}
  sessionStorage.setItem('cp6.qtn.intent.v1',JSON.stringify({identityStamp:'A',command,status:'UNKNOWN'}))
  mock.get.mockResolvedValueOnce({data:result(0,'DRAFT',lineId,op,'CREATE')})
  open();await flushPromises()
  expect(mock.post).toHaveBeenCalledTimes(0);expect(w.find('[data-phase]').exists()).toBe(false)
  expect(JSON.parse(sessionStorage.getItem('cp6.qtn.intent.v1')!).command).toEqual(command)
})

it('来源只接受当前单、当前标签、完整原正文和准确价格引用', async () => {
  open()
  const current = result(0,'DRAFT',root,op,'SAVE')
  await load(current)
  const response = { quoteId:root, eTag:current.eTag, request:body, context:'selection', expiresAt:'2099-01-01T00:00:00Z',
    totals:result().totals, sources:current.sources, subject:{ tenantId:op,environmentId:lineId,quoteId:root,lineId,bodyDigest:hash,legalEntityKey:body.legalEntityKey,
      offerKey:body.offerKey,customerKey:'C01',unit:'HOUR',quantity:2,product,productType:'SERVICE',mode:body.mode,
      requiredDate:body.requiredDate,hasEstimate:false } }
  for (const wrong of [{quoteId:op},{eTag:'other'},{request:{...body,staffCd:'其他'}},
    {sources:{...current.sources,customer:{...customer,owner:'Main.Price'}}},
    {sources:{...current.sources,customer:{...customer,digest:null}}},{sources:{...current.sources,lines:[]}}]) {
    mock.post.mockResolvedValueOnce({data:{...response,...wrong}})
    await button('核对当前选择').trigger('click')
    await flushPromises()
    expect(w.text()).not.toContain('当前客户')
  }
  mock.post.mockResolvedValueOnce({data:response})
  await button('核对当前选择').trigger('click')
  await flushPromises()
  expect(w.text()).toContain('当前客户')
})

it('候选必须回显原请求，撤读时清空全部报价内容',async()=>{
  open()
  const current=result(0,'DRAFT',root,op,'SAVE')
  await load(current)
  const valid={quoteId:root,eTag:current.eTag,request:body,items:[{label:'可选服务',body}]}
  for (const wrong of [{quoteId:op},{request:null},{items:[{label:'可选服务',body:{...body,offerKey:'其他'}}]}]) {
    mock.post.mockResolvedValueOnce({data:{...valid,...wrong}})
    await button('查询可用来源').trigger('click')
    await flushPromises()
    expect(w.text()).not.toContain('可选服务')
  }
  mock.post.mockResolvedValueOnce({data:valid})
  await button('查询可用来源').trigger('click')
  await flushPromises()
  expect(w.text()).toContain('可选服务')
  mock.post.mockRejectedValueOnce({response:{status:403}})
  await button('查询可用来源').trigger('click')
  await flushPromises()
  expect(prices()).toBe(false)
  expect(w.text()).not.toContain('可选服务')
})
