import { mount, flushPromises } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { it, expect, vi, beforeEach, afterEach } from 'vitest'
import Panel from '@/views/erp/quote/FormalQuotePanel.vue'
const mock = vi.hoisted(() => ({ post: vi.fn(), get: vi.fn(), stamp: 'A' }))
vi.mock('@/api/http', () => ({ default: {get: mock.get,post: mock.post} }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => mock.stamp, AUTH_EVENT:'cp6-auth-changed' }))

import { matchesQuote } from './formalQuote'
import { original } from './formalQuoteSamples'
import samples from './formalQuoteWire.json'

// 控制器实际序列化的模拟数据。普通读取与回执仅相差 request，11 组均已与原件校对。
function wire(name: string) {
  const read = name.endsWith('-read')
  const data = structuredClone(Reflect.get(samples, read ? name.slice(0, -5) : name))
  if (read) data.request = null
  return data
}
const root=wire('create').quoteId
const key='cp6.qtn.intent.v1'
const intent=(command:any)=>({identityStamp:'A',status:'UNKNOWN' as const,command})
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
beforeEach(()=>{vi.useFakeTimers({toFake:['Date']});vi.setSystemTime(new Date(wire('clock')));mock.stamp='A';mock.post.mockReset();mock.get.mockReset();sessionStorage.clear()})
afterEach(()=>{w?.unmount();w=undefined;vi.useRealTimers()})
const names=['create','save','submit','receive','apply','seal','alias','copy','revise','withdraw','legacy','estimate']
it.each(names)('正常返回 %s 原键回执与读取均接受，保留可空字段',async name=>{
  const r=wire(name)
  expect(matchesQuote(original(name),r)).toBe(true)
  open()
  const x=wire((name==='alias'?'seal':name)+'-read')
  mock.get.mockResolvedValueOnce({data:x})
  await w.get('[data-root]').setValue(x.quoteId.toUpperCase())
  await w.get('[data-load]').trigger('click');await flushPromises()
  expect(w.find('[data-phase]').exists()).toBe(true)
  expect(w.get('[data-title]').element.value).toBe(x.body.title)
})
it('正常返回 候选、选择、摘要，含空上限与空截止时刻',async()=>{
  open();await load(wire('save-read'))
  mock.post.mockResolvedValueOnce({data:wire('candidates')})
  await button('查询可用来源').trigger('click');await flushPromises()
  expect(w.text()).toContain(wire('candidates').items[0].label)
  await button(wire('candidates').items[0].label).trigger('click')
  const selection=wire('selection')
  mock.post.mockResolvedValueOnce({data:selection})
  await button('核对当前选择').trigger('click');await flushPromises()
  expect(w.text()).toContain(selection.subject.bodyDigest)
  expect(w.get('[data-tax]').text()).toContain('免税')
  expect(w.get('[data-tax]').text()).toContain('0%')
  selection.sources.lines[0].price.maximumQuantity=null;selection.sources.lines[0].price.validUntil=null
  mock.post.mockResolvedValueOnce({data:selection})
  await button('核对当前选择').trigger('click');await flushPromises()
  expect(w.text()).toContain(selection.subject.bodyDigest)
  mock.get.mockResolvedValueOnce({data:wire('summary')})
  await w.get('[data-summary]').trigger('click');await flushPromises()
  expect(w.get('[data-summary-result]').text()).toContain('10000')
})
it('未决原键拒读时清除已展示的单价、候选、历史并保留原请求',async()=>{
  open();await load(wire('seal-read'))
  mock.get.mockResolvedValueOnce({data:wire('seal-read')})
  await button('对比版本').trigger('click');await flushPromises()
  expect(w.text()).toContain('原版摘要')
  mock.post.mockRejectedValueOnce(new Error('模拟丢包'))
  await button('新建后继草稿').trigger('click');await flushPromises()
  const saved=sessionStorage.getItem(key)
  expect(saved).toBeTruthy()
  mock.get.mockRejectedValueOnce({response:{status:404,data:{code:404,message:'RESOURCE_NOT_FOUND'}}})
  await w.get('[data-recover]').trigger('click');await flushPromises()
  expect(prices()).toBe(false);expect(w.text()).not.toContain('原版摘要')
  expect(w.find('[data-phase]').exists()).toBe(false)
  expect(sessionStorage.getItem(key)).toBe(saved);expect(mock.post).toHaveBeenCalledTimes(1)
  expect(w.find('[data-retry]').exists()).toBe(false)
})
it('旧单切换后迟到的拒绝不清掉新页',async()=>{
  let fail:any
  open({qtnNo:'OLD-A'})
  mock.get.mockImplementationOnce(()=>new Promise((_,reject)=>{ fail=reject }))
  await w.get('[data-root]').setValue(root);await w.get('[data-load]').trigger('click')
  await w.setProps({legacy:{qtnNo:'OLD-B'}})
  await load(wire('save-read'));fail({response:{status:404}});await flushPromises()
  expect(prices()).toBe(true)
  expect(w.get('[data-title]').element.value).toBe(wire('save').body.title)
})
it('X1 选择所示合计须与行金额相符',async()=>{
  const selection=wire('selection')
  open();await load(wire('save-read'))
  selection.totals.gross='99000'
  mock.post.mockResolvedValueOnce({data:selection})
  await button('核对当前选择').trigger('click');await flushPromises()
  expect(w.text().includes('99000')).toBe(false)
  expect(w.find('[data-tax]').exists()).toBe(false)
  expect(w.get('[role=status]').text()).toContain('重新读取')
})
it('X1 已封存历史行与汇总矛盾不得显示错误合计',async()=>{
  const r=wire('seal-read');r.totals.gross='99000'
  open();mock.get.mockResolvedValueOnce({data:r});await w.get('[data-root]').setValue(root)
  await w.get('[data-load]').trigger('click');await flushPromises()
  expect(w.text().includes('99000')).toBe(false)
  expect(w.find('[data-phase]').exists()).toBe(false)
  expect(w.get('[role=status]').text()).toContain('重新读取')
})
it('X2 封存响应仍应对应已批准的报价与决定，矛盾时保留未决',async()=>{
  const a=wire('apply-read');open();await load(a)
  mock.post.mockImplementationOnce((_url,c)=>{
    const r=wire('seal');r.operationId=c.operationId;r.request=c
    expect(matchesQuote({...original('seal'),command:c},r)).toBe(true)
    r.body.title='模拟另一稿';r.decision='REJECTED';r.applicationId=null
    return Promise.resolve({data:r})
  })
  await button('封存不可变版本，不签发').trigger('click');await flushPromises()
  expect(w.get('[data-title]').element.value).not.toBe('模拟另一稿')
  expect(sessionStorage.getItem(key)).toBeTruthy()
})
it('X2 读取决定时必须具备送审与决定标识，不可展示不可用的应用按钮',async()=>{
  open();const r=wire('receive-read');delete r.submissionId;delete r.decisionId
  mock.get.mockResolvedValueOnce({data:r});await w.get('[data-root]').setValue(root)
  await w.get('[data-load]').trigger('click');await flushPromises()
  const apply=w.findAll('button').find((b:any)=>b.text().includes('业务应用决定'))
  if(apply){mock.post.mockRejectedValueOnce({response:{status:400,data:{code:'QUOTE_COMMAND_INVALID'}}});await apply.trigger('click');await flushPromises()}
  expect(mock.post.mock.calls.length).toBe(0)
})
it('X3 估算披露须对应封存行，缺失或错行不得冒充该行披露',async()=>{
  const r=wire('estimate-read');const d=r.disclosures[0]
  expect(d.lineId).toBe(r.body.lines[0].lineId)
  d.lineId=r.quoteId;d.disclosure.digest='c'.repeat(64)
  open();mock.get.mockResolvedValueOnce({data:r});await w.get('[data-root]').setValue(r.quoteId)
  await w.get('[data-load]').trigger('click');await flushPromises()
  expect(w.text().includes(d.disclosure.digest)).toBe(false)
})
it('W4 已确认未写的报价不可编辑冲突不应锁成未知结果',async()=>{
  open();await load(wire('save-read'))
  mock.post.mockRejectedValueOnce({response:{status:409,data:{code:'QUOTE_NOT_EDITABLE'}}})
  await button('保存草稿').trigger('click');await flushPromises()
  expect(w.find('[data-recover]').exists()).toBe(false)
})
it('X1 摘要的含税金额与净税合计冲突应拒绝',async()=>{
  const r=wire('summary');r.gross='99000'
  open();await w.get('[data-root]').setValue(root);mock.get.mockResolvedValueOnce({data:r})
  await w.get('[data-summary]').trigger('click');await flushPromises()
  expect(w.text().includes('99000')).toBe(false)
})
it('X1 选择返回税率变为百分之十但免税金额未变，不应显示已核对',async()=>{
  const s=wire('selection');s.sources.taxRate='10'
  open();await load(wire('save-read'))
  mock.post.mockResolvedValueOnce({data:s});await button('核对当前选择').trigger('click');await flushPromises()
  expect(w.text().includes(s.subject.bodyDigest)).toBe(false)
})
it.each(['title','decision','applicationId','versionNo','evidenceMode','submissionId','decisionId'])('X2 封存查回单字段不符 %s 应保留未决',async field=>{
  const r=wire('seal')
  const originalRequest=structuredClone(r.request)
  if(field==='title')r.body.title='模拟另一稿'
  if(field==='decision')r.decision='REJECTED'
  if(field==='applicationId'||field==='submissionId'||field==='decisionId')delete r[field]
  if(field==='versionNo')r.versionNo=71
  if(field==='evidenceMode')r.evidenceMode='REAL'
  open();await load(wire('apply-read'))
  mock.post.mockRejectedValueOnce(new Error('模拟丢包'))
  await button('封存不可变版本，不签发').trigger('click');await flushPromises()
  const sent=mock.post.mock.calls[0]![1]
  expect(sent.ifMatch).toBe(originalRequest.ifMatch)
  r.request=sent;r.operationId=sent.operationId
  expect(matchesQuote({...original('seal'),command:sent},{...wire('seal'),request:sent,operationId:sent.operationId})).toBe(true)
  mock.get.mockResolvedValueOnce({data:r});await w.get('[data-recover]').trigger('click');await flushPromises()
  const confirmed=w.text().includes('已读取本次操作的原结果')
  expect(confirmed).toBe(false);expect(sessionStorage.getItem(key)).toBeTruthy()
  expect(mock.post).toHaveBeenCalledTimes(1)
  expect(w.find('[data-retry]').exists()).toBe(false)
})
it('X3 仅替换披露摘要时不能显示另一份摘要',async()=>{
  const r=wire('estimate-read')
  expect(r.disclosures[0].disclosure.digest).toBe(r.body.lines[0].estimate.disclosureDigest)
  r.disclosures[0].disclosure.digest='d'.repeat(64)
  open();mock.get.mockResolvedValueOnce({data:r});await w.get('[data-root]').setValue(r.quoteId)
  await w.get('[data-load]').trigger('click');await flushPromises()
  expect(w.text().includes('d'.repeat(64))).toBe(false)
})

function result(versionNo=2) {
  const v=wire('seal-read')
  if(versionNo===1)return v
  v.revision+=6;v.versionNo=2;v.eTag='"QTN1:'+root+':'+v.revision+':'+'7'.repeat(64)+'"'
  v.sources.taxRate='10';v.sources.taxKind='ONE_RATE_EXCLUSIVE';v.sources.tax.version='2'
  for (const item of [v.totals,...v.totals.lines]) {item.tax='1000';item.gross='11000'}
  return v
}
it('V1 比较税源和税额变化不应显示内容相同',async()=>{
  open();await load(result())
  mock.get.mockResolvedValueOnce({data:result(1)})
  await button('对比版本').trigger('click');await flushPromises()
  expect(w.text()).toContain('原版摘要')
  expect(w.text().includes('内容相同')).toBe(false)

  expect(w.text()).toContain('sources.taxRate')
  expect(w.text()).toContain('totals.gross')
  expect(w.get('[data-tax]').text()).toContain('10%')
})
it('V2 当前核对返回同体404后不再显示旧单价',async()=>{

  open();await load(wire('save-read'));expect(prices()).toBe(true)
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

  const data=wire('legacy');Object.assign(data,{quoteId:sent.quoteId,operationId:sent.operationId,request:sent,body:sent.body})
  data.legacy.qtnNo='OLD-A';data.legacyFields.qtnNo='OLD-A';data.eTag='"QTN1:'+sent.quoteId+':1:'+'a'.repeat(64)+'"'
  for (const row of [...data.legacyFields.calcs, ...data.legacyFields.details]) row.qtnNo = 'OLD-A'
  expect(matchesQuote(intent(sent),data)).toBe(true)
  done({data})
  await flushPromises()
  expect(w.get('[data-root]').element.value).not.toBe(sent.quoteId)

  expect(JSON.parse(sessionStorage.getItem(key+':OLD-A')!).command).toEqual(sent)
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

  expect(w.find('[data-retry]').exists()).toBe(true)
  const first=mock.post.mock.calls[0]![1]
  mock.post.mockRejectedValueOnce({response:{status:503,data:{code:'QUOTE_SOURCE_UNAVAILABLE'}}})
  await w.get('[data-retry]').trigger('click');await flushPromises()
  expect(mock.post.mock.calls[1]![1]).toEqual(first)
  await w.get('[data-title]').setValue('模拟重新录入')
  expect(w.find('[data-retry]').exists()).toBe(false)
})

it.each([409, 503])('未知的 %i 不得作为明确回滚重发', async status => {
  open()
  await load(wire('apply-read'))
  mock.post.mockRejectedValueOnce({ response: { status, data: { code: 'UNKNOWN_RESULT' } } })
  await button('封存不可变版本，不签发').trigger('click')
  await flushPromises()
  expect(w.find('[data-recover]').exists()).toBe(true)
  expect(w.find('[data-retry]').exists()).toBe(false)
  expect(mock.post).toHaveBeenCalledTimes(1)
})

it('在途封存刷新，先错来源再正确查回，只写一次且按原批准稿恢复', async () => {
  open()
  await load(wire('apply-read'))
  mock.post.mockImplementationOnce(() => new Promise(() => {}))
  await button('封存不可变版本，不签发').trigger('click')
  const stored = JSON.parse(sessionStorage.getItem(key)!)
  expect(stored.basis.body).toEqual(wire('apply-read').body)
  expect(stored.basis.sources).toEqual(wire('apply-read').sources)
  expect(stored.basis.applicationId).toBe(wire('apply-read').applicationId)
  expect(stored.status).toBe('UNKNOWN')
  const good = { ...wire('seal'), request: stored.command, operationId: stored.command.operationId }
  const wrong = structuredClone(good)
  wrong.sources.tax.digest = 'b'.repeat(64)
  w.unmount()
  mock.get.mockResolvedValueOnce({ data: wrong })
  open()
  await flushPromises()
  expect(w.find('[data-phase]').exists()).toBe(false)
  expect(JSON.parse(sessionStorage.getItem(key)!)).toEqual(stored)
  mock.get.mockResolvedValueOnce({ data: good })
  await w.get('[data-recover]').trigger('click')
  await flushPromises()
  expect(w.text()).toContain('已读取本次操作的原结果')
  expect(sessionStorage.getItem(key)).toBeNull()
  expect(mock.post).toHaveBeenCalledTimes(1)
})

it('旧未决记录没有原稿时不能用查回内容补证', async () => {
  const receipt = wire('seal')
  sessionStorage.setItem(key, JSON.stringify(intent(receipt.request)))
  mock.get.mockResolvedValueOnce({ data: receipt })
  open()
  await flushPromises()
  expect(w.find('[data-phase]').exists()).toBe(false)
  expect(w.find('[data-recover]').exists()).toBe(true)
  expect(mock.post).not.toHaveBeenCalled()
})
