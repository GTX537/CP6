import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter, RouterView } from 'vue-router'
import { createPinia, setActivePinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import View from './ProfessionalMasterView.vue'

const api = vi.hoisted(() => ({
  books: vi.fn(), roots: vi.fn(), detail: vi.fn(), policies: vi.fn(), sources: vi.fn(), parents: vi.fn(),
  invoiceOriginal:vi.fn(), invoiceUseHistory:vi.fn(), execute: vi.fn(), legacy: vi.fn(), revisions: vi.fn(), history: vi.fn(), original: vi.fn(), selection: vi.fn(),
}))
vi.mock('@/api/fin/professionalMaster', async original => ({
  ...await original<typeof import('@/api/fin/professionalMaster')>(), professionalMaster: () => api,
}))

const day = '2026-11-29'
const policy = { id:'policy-1', direction:'INPUT', rate:'0.100000', recoverable:true, allowedUses:['AP_INPUT'],
  jurisdictionKey:'SIM-J', taxCategoryKey:'SIM-C' }
const snapshot = { scopeRevision:8, businessDate:day, canCreate:true, canReadHistory:true, canReadDetails:true,
  rows:[{id:'root',code:'TX1',name:'模拟中心',controlState:'ENABLED',proposalState:'RELEASED'}] }
const actions = ['fin-account:tax-view','fin-account:tax-add','fin-account:tax-history','fin-account:center-view',
  'fin-account:center-add','fin-account:center-history','mes-machine:query','fin-ap-invoice:tax-history']
let view: VueWrapper
const button = (name: string) => view.findAll('button').find(el => el.text() === name)!
const field = (name: string) => view.findAll('label').find(el => el.text().startsWith(name))!.get('input,select')
async function click(name: string) {
  const target = button(name) ?? view.findAll('nav a').find(link => link.text() === name)!
  await target.trigger('click')
  await flushPromises()
}
async function start() {
  const router = createRouter({ history:createMemoryHistory(), routes:[
    {path:'/fin/master/tax-codes', component:View},
    {path:'/fin/master/cost-centers', component:View, props:{initialKind:'center'}},
    {path:'/fin/account', redirect:'/fin/master/tax-codes'},
  ] })
  await router.push('/fin/master/tax-codes')
  await router.isReady()
  view = mount(RouterView, {global:{plugins:[router]}})
  await flushPromises()
}
beforeEach(() => {
  vi.resetAllMocks()
  sessionStorage.clear()
  setActivePinia(createPinia())
  usePermissionStore().applyCurrent(actions)
  api.books.mockResolvedValue({choices:[{contextToken:'t',scope:{legalEntityKey:'公司',ledgerKey:'账套'}}]})
  api.roots.mockResolvedValue(snapshot)
  api.policies.mockResolvedValue([policy])
  api.parents.mockResolvedValue([])
  api.detail.mockResolvedValue({ rootId:'root',code:'TX1',canReadHistory:true,allowedActions:[],proposal:{state:'RELEASED'},
    version:{number:2,content:{...policy,policyId:policy.id,name:'模拟当前版本',from:day,toExclusive:null,rate:'0.200000'} } })
})
afterEach(() => { view?.unmount(); vi.useRealTimers() })

async function taxForm() {
  await click('新建税码')
  await field('编码').setValue('SIM-TX')
  await field('名称').setValue('模拟进项')
  await field('操作原因').setValue('验证冻结')
  expect(button('保存草稿').attributes('disabled')).toBeDefined()
  await field('专业税务政策').setValue('policy-1')
  await field('应付进项').setValue(true)
}
it('从空白专业选择取得六位比例，先核可写性；确定性拒绝清除原键', async () => {
  await start()
  await taxForm()
  expect(view.text()).toContain('0.100000（10%）')
  api.execute.mockRejectedValue({response:{status:422,data:{message:'TAX_COMBINATION_INVALID'}}})
  await view.get('form').trigger('submit')
  await flushPromises()
  expect(api.execute).toHaveBeenCalledWith(expect.objectContaining({kind:'create',expectedScopeRevision:8,
    content:expect.objectContaining({rate:'0.100000',policyId:'policy-1',allowedUses:['AP_INPUT']})}))
  expect(sessionStorage.length).toBe(0)
  usePermissionStore().applyCurrent(actions.filter(x => !x.endsWith('tax-add')))
  await flushPromises()
  expect(button('新建税码')).toBeUndefined()
  expect(api.execute).toHaveBeenCalledTimes(1)
})
it('提交失联保留原请求，按原键查询且不重复写', async () => {
  await start()
  await taxForm()
  api.execute.mockRejectedValue(new Error('断连'))
  await view.get('form').trigger('submit')
  await flushPromises()
  const cmd = api.execute.mock.calls[0]![0]
  expect(JSON.parse(sessionStorage.getItem(sessionStorage.key(0)!)!).operationRef).toBe(cmd.operationRef)
  api.original.mockResolvedValue({kind:'DRAFT_CREATED',operationRef:cmd.operationRef,scopeRevision:9})
  await button('查询原回执').trigger('submit')
  await flushPromises()
  expect(api.original).toHaveBeenCalledWith(cmd.operationRef)
  expect(api.execute).toHaveBeenCalledTimes(1)
  expect(sessionStorage.length).toBe(0)
  expect(view.text()).toContain('草稿已创建')
})
it('字段或对象权限版本变化后清理待恢复正文，保留原键可查', async () => {
  await start(); await taxForm()
  api.execute.mockRejectedValue(new Error('断连'))
  await view.get('form').trigger('submit'); await flushPromises()
  const key = api.execute.mock.calls[0]![0].operationRef
  window.dispatchEvent(new Event('cp6-workspace-authority-changed')); await flushPromises()
  expect(JSON.parse(sessionStorage.getItem(sessionStorage.key(0)!)!)).toEqual({operationRef:key})
  expect((field('原操作键').element as HTMLInputElement).value).toBe(key)
  expect(button('按原请求重试')).toBeUndefined()
})
it('部门与设备分开选源，提交固定设备身份、版本与摘要', async () => {
  const source = {owner:'Main.Mes.ResourceSource.v1',id:'machine',version:'2',digest:'1'.repeat(64),purpose:'COST_ATTRIBUTION'}
  api.sources.mockResolvedValue([{name:'模拟设备',source,occurrenceId:null}])
  api.execute.mockResolvedValue({kind:'DRAFT_CREATED',operationRef:'key',scopeRevision:9})
  await start(); await click('成本中心')
  expect(view.get('nav a[aria-current="page"]').attributes('href')).toBe('/fin/master/cost-centers')
  await click('新建成本中心')
  await field('中心类型').setValue('DEPARTMENT')
  await flushPromises()
  expect(api.sources).not.toHaveBeenCalled()
  await field('中心类型').setValue('MACHINE')
  await flushPromises()
  const control = field('来源版本')
  await control.setValue(control.findAll('option')[1]!.element.value)
  await field('编码').setValue('M'); await field('名称').setValue('模拟机器'); await field('操作原因').setValue('归属')
  await view.get('form').trigger('submit'); await flushPromises()
  expect(api.sources).toHaveBeenCalledWith(day,'MACHINE')
  expect(api.execute.mock.calls[0]![0].content).toMatchObject({source,centerType:'MACHINE',occurrenceId:null,parentRootId:null})
})
it('历史按所选修订读取；权限版本事件清除旧资料并丢弃迟到响应', async () => {
  await start(); await click('查看')
  api.revisions.mockResolvedValue([{proposalId:'proposal',revision:1,state:'DRAFT'}])
  await click('历史提案')
  api.history.mockResolvedValue({proposal:{revision:1,state:'DRAFT'},version:{content:{...policy,policyId:policy.id,rate:'0.100000',name:'模拟旧版本'}}})
  await field('选择历史修订').setValue('0'); await flushPromises()
  expect(api.history).toHaveBeenCalledWith('root',{proposalId:'proposal',revision:1,state:'DRAFT'})
  expect(view.text()).toContain('模拟旧版本')
  let resolve!: (value: unknown) => void
  api.legacy.mockReturnValue(new Promise(r => { resolve=r }))
  await button('查看已登记的旧资料').trigger('click')
  api.roots.mockResolvedValue({...snapshot,canReadDetails:false,canReadHistory:false})
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  resolve([{id:'legacy',code:'禁止回填',name:'敏感旧资料'}]); await flushPromises()
  expect(view.text()).not.toContain('敏感旧资料')
  expect(view.text()).not.toContain('模拟旧版本')
  expect(button('查看已登记的旧资料')).toBeUndefined()
})
it('按机器推导时点变更后不展示前一次核验', async () => {
  await start(); await click('成本中心')
  await field('设备身份').setValue('machine')
  await field('用途').setValue('COST_ATTRIBUTION')
  let resolve!: (value: unknown) => void
  api.selection.mockReturnValue(new Promise(r => { resolve=r }))
  await button('核对所选版本').trigger('submit')
  expect(api.selection).toHaveBeenCalledWith({rootId:undefined,machineId:'machine',date:day,purpose:'COST_ATTRIBUTION'})
  await field('业务日期').setValue('2026-12-01')
  resolve({kind:'OBSERVED_AS_OF',versionId:'过期观察'}); await flushPromises()
  expect(view.text()).not.toContain('过期观察')
})

it('只按当前票种历史权读冻结原税额，保留大额十进制原文', async () => {
  api.invoiceOriginal.mockResolvedValue({invoiceNo:'模拟票',invoiceDate:day,currency:'CNY',grossAmount:'9999999999999999.89',
    lines:[{line:1,versionId:'旧税版本',rate:'0.100000',actualTax:'0.09',calculationPolicy:'SIM'}]})
  await start()
  expect(field('发票类型').text()).not.toContain('应收')
  await field('发票类型').setValue('ap')
  await field('发票原操作键').setValue('original')
  await button('读取冻结税额').trigger('submit'); await flushPromises()
  expect(api.invoiceOriginal).toHaveBeenCalledWith('ap','original')
  expect(view.text()).toContain('9999999999999999.89')
  expect(view.text()).toContain('原税额 0.09')
  usePermissionStore().applyCurrent(actions.filter(key=>key!=='fin-ap-invoice:tax-history'))
  await flushPromises()
  expect(view.text()).not.toContain('旧税版本')
  expect(button('读取冻结税额')).toBeUndefined()
})

it('按发票原键读退休版本回执，切换原键丢弃迟到的回执', async () => {
  api.invoiceOriginal.mockResolvedValue({ invoiceNo:'模拟票', invoiceDate:day, currency:'CNY', grossAmount:'10.00',
    lines:[], masterUseReceipts:[{id:'回执一'}] })
  const historical = { kind:'HISTORY_ONLY',operationRef:'original',isNewUsePermit:false,
    batches:[{receiptId:'回执一',businessDate:day,items:[{itemKey:'line-1',versionRef:{version:'已退休原版本'},controlRevision:2}]}] }
  api.invoiceUseHistory.mockResolvedValueOnce(historical)
  await start()
  await field('发票类型').setValue('ap')
  await field('发票原操作键').setValue('original')
  await button('读取冻结税额').trigger('submit'); await flushPromises()
  await click('查看资料采用回执')
  expect(api.invoiceUseHistory).toHaveBeenCalledWith('ap','original')
  expect(view.text()).toContain('已退休原版本')
  let finish!: (value:typeof historical)=>void
  api.invoiceUseHistory.mockImplementationOnce(()=>new Promise(resolve=>{ finish=resolve }))
  await button('查看资料采用回执').trigger('click')
  await field('发票原操作键').setValue('another')
  finish(historical); await flushPromises()
  expect(view.text()).not.toContain('已退休原版本')
})

it('切换税票原键即时作废在途查询，旧键迟到的 404 不覆盖新键回执', async () => {
  const previous = '9468e55d-f624-438b-a251-45e10ed2266f'
  const current = 'a17df07c-1bc2-4aef-896a-33fca95c2e64'
  api.invoiceOriginal.mockResolvedValue({ invoiceNo:'模拟票', invoiceDate:day, currency:'CNY', grossAmount:'135.80',
    lines:[], masterUseReceipts:[{id:'模拟回执'}] })
  let rejectPrevious!: (reason: unknown) => void
  api.invoiceUseHistory.mockImplementationOnce(() => new Promise((_, reject) => { rejectPrevious = reject }))
  api.invoiceUseHistory.mockResolvedValue({ kind:'HISTORY_ONLY', operationRef:current, isNewUsePermit:false,
    batches:[{receiptId:'新键回执',businessDate:day,items:[{itemKey:'line-1',versionRef:{version:'新键原版本'},controlRevision:1}]}] })
  await start()
  await field('发票类型').setValue('ap')
  await field('发票原操作键').setValue(previous)
  await button('读取冻结税额').trigger('submit'); await flushPromises()
  await button('查看资料采用回执').trigger('click')
  await field('发票原操作键').setValue(current)
  expect(button('读取冻结税额').attributes('disabled')).toBeUndefined()
  await button('读取冻结税额').trigger('submit'); await flushPromises()
  await click('查看资料采用回执')
  rejectPrevious({response:{status:404,data:{message:'NOT_FOUND_OR_NOT_VISIBLE'}}})
  await flushPromises()
  expect(api.invoiceUseHistory.mock.calls).toEqual([['ap',previous],['ap',current]])
  expect(view.text()).toContain('新键回执')
  expect(view.text()).toContain('新键原版本')
  expect(view.find('[role="alert"]').exists()).toBe(false)
})

it('按大写 UUID 查询税票，匹配服务端规范小写的原版本和回执', async () => {
  const original = 'a17df07c-1bc2-4aef-896a-33fca95c2e64'
  const entered = original.toUpperCase()
  api.invoiceOriginal.mockResolvedValue({ invoiceNo:'模拟票', invoiceDate:day, currency:'CNY', grossAmount:'135.80',
    lines:[], masterUseReceipts:[{id:'规范回执'}] })
  api.invoiceUseHistory.mockResolvedValue({ kind:'HISTORY_ONLY', operationRef:original, isNewUsePermit:false,
    batches:[{receiptId:'规范回执',businessDate:day,items:[{itemKey:'line-1',versionRef:{version:'准确版本'},controlRevision:1}]}] })
  await start()
  await field('发票类型').setValue('ap')
  await field('发票原操作键').setValue(entered)
  await button('读取冻结税额').trigger('submit'); await flushPromises()
  await click('查看资料采用回执')
  expect(api.invoiceOriginal).toHaveBeenCalledWith('ap',entered)
  expect(api.invoiceUseHistory).toHaveBeenCalledWith('ap',entered)
  expect(view.text()).toContain('规范回执')
  expect(view.text()).toContain('准确版本')
})

it('仅原键刷新后选择原账套，查询期间及 503 退避期间拦住新草稿，匹配的 403 才解锁', async () => {
  await start(); await taxForm()
  api.execute.mockRejectedValue(new Error('断连'))
  await view.get('form').trigger('submit'); await flushPromises()
  const key = api.execute.mock.calls[0]![0].operationRef
  const name = sessionStorage.key(0)!
  api.original.mockRejectedValue({response:{status:503}})
  window.dispatchEvent(new Event('cp6-workspace-authority-changed')); await flushPromises()
  expect(JSON.parse(sessionStorage.getItem(name)!)).toEqual({operationRef:key})
  view.unmount()
  vi.useFakeTimers({toFake:['setTimeout','clearTimeout']})
  const previous = {legalEntityKey:'公司',ledgerKey:'账套'}
  api.books.mockResolvedValue({choices:[{contextToken:'other',scope:{...previous,ledgerKey:'另一账套'}},
    {contextToken:'rotated',scope:previous}]})
  let reject!: (err: unknown) => void
  api.original.mockClear().mockImplementationOnce(() => new Promise((_, r) => { reject = r }))
  await start()
  expect(api.original.mock.calls).toEqual([[key]])
  expect((field('原操作键').element as HTMLInputElement).value).toBe(key)
  const create = button('新建税码')
  expect(create.attributes('disabled')).toBeDefined()
  await create.trigger('click')
  expect(button('保存草稿')).toBeUndefined()
  reject({response:{status:503}}); await flushPromises()
  expect(create.attributes('disabled')).toBeDefined()
  expect(sessionStorage.getItem(name)).toBe(JSON.stringify({operationRef:key}))
  api.original.mockResolvedValueOnce({kind:'NOT_OBSERVED',operationRef:key,mayRetryOriginal:true})
  await vi.advanceTimersByTimeAsync(4999)
  expect(api.original).toHaveBeenCalledTimes(1)
  await vi.advanceTimersByTimeAsync(1); await flushPromises()
  expect(api.original.mock.calls).toEqual([[key],[key]])
  expect(button('按原请求重试')).toBeUndefined()
  expect(create.attributes('disabled')).toBeDefined()
  api.original.mockRejectedValueOnce({response:{status:403}})
  await vi.advanceTimersByTimeAsync(9999)
  expect(api.original).toHaveBeenCalledTimes(2)
  await vi.advanceTimersByTimeAsync(1); await flushPromises()
  expect(api.original.mock.calls).toEqual([[key],[key],[key]])
  expect(sessionStorage.getItem(name)).toBeNull()
  expect(create.attributes('disabled')).toBeUndefined()
  expect(api.execute).toHaveBeenCalledTimes(1)
})

it('迟到 4xx 与错键回执都不能清除当前槽中的另一原键', async () => {
  await start(); await taxForm()
  api.execute.mockRejectedValue(new Error('断连'))
  await view.get('form').trigger('submit'); await flushPromises()
  const name = sessionStorage.key(0)!, first = api.execute.mock.calls[0]![0].operationRef
  let reject!: (err: unknown) => void
  api.original.mockImplementationOnce(() => new Promise((_, r) => { reject = r }))
  window.dispatchEvent(new Event('cp6-workspace-authority-changed')); await flushPromises()
  expect(api.original).toHaveBeenCalledWith(first)
  const next = crypto.randomUUID()
  sessionStorage.setItem(name,JSON.stringify({operationRef:next}))
  reject({response:{status:404}}); await flushPromises()
  expect((field('原操作键').element as HTMLInputElement).value).toBe(next)
  api.original.mockResolvedValueOnce({kind:'DRAFT_CREATED',operationRef:first,scopeRevision:9})
  await button('查询原回执').trigger('submit'); await flushPromises()
  expect(api.original).toHaveBeenLastCalledWith(next)
  expect(JSON.parse(sessionStorage.getItem(name)!)).toEqual({operationRef:next})
  expect(button('新建税码').attributes('disabled')).toBeDefined()
  api.original.mockResolvedValueOnce({kind:'DRAFT_CREATED',operationRef:next,scopeRevision:10})
  await button('查询原回执').trigger('submit'); await flushPromises()
  expect(sessionStorage.getItem(name)).toBeNull()
  expect(view.text()).toContain('草稿已创建')
  expect(api.execute).toHaveBeenCalledTimes(1)
})

it('刷新时账套列表首次 503，退避后恢复原账套并取得同键终态回执', async () => {
  await start(); await taxForm()
  api.execute.mockRejectedValue(new Error('模拟回执失联'))
  await view.get('form').trigger('submit'); await flushPromises()
  const key = api.execute.mock.calls[0]![0].operationRef
  const name = sessionStorage.key(0)!
  view.unmount()
  sessionStorage.setItem(name,JSON.stringify({operationRef:key}))
  vi.useFakeTimers({toFake:['setTimeout','clearTimeout']})
  api.books.mockClear().mockRejectedValueOnce({response:{status:503}})
  api.original.mockClear().mockResolvedValue({operationRef:key,kind:'DRAFT_CREATED',scopeRevision:12})
  await start()
  expect(api.books).toHaveBeenCalledTimes(1)
  expect(api.original).not.toHaveBeenCalled()
  expect(button('新建税码')).toBeUndefined()
  expect(JSON.parse(sessionStorage.getItem(name)!)).toEqual({operationRef:key})
  await vi.advanceTimersByTimeAsync(4999)
  expect(api.books).toHaveBeenCalledTimes(1)
  await vi.advanceTimersByTimeAsync(1); await flushPromises()
  expect(api.books).toHaveBeenCalledTimes(2)
  expect(api.original.mock.calls).toEqual([[key]])
  expect(view.text()).toContain('草稿已创建')
  expect(sessionStorage.getItem(name)).toBeNull()
  expect(button('新建税码').attributes('disabled')).toBeUndefined()
  expect(api.execute).toHaveBeenCalledTimes(1)
})
