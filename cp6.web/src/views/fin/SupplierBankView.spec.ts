import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import View from './ProfessionalMasterView.vue'

const api=vi.hoisted(()=>({books:vi.fn(),roots:vi.fn(),partners:vi.fn(),detail:vi.fn(),seal:vi.fn(),sealed:vi.fn(),
  original:vi.fn(),lastQuery:vi.fn(),beginQuery:vi.fn(),resumeQuery:vi.fn(),reveal:vi.fn(),startExport:vi.fn(),exportPage:vi.fn()}))
vi.mock('@/api/fin/professionalMaster',async original=>({
  ...await original<typeof import('@/api/fin/professionalMaster')>(),professionalMaster:()=>api,
}))
const actions=['bank-view','bank-add','bank-history','bank-secret-write','bank-export','bank-reveal'].map(a=>'fin-account:'+a)
actions.push('erp-business-partner:profile-query')
const choice={contextToken:'book',scope:{legalEntityKey:'公司甲',ledgerKey:'账套甲'}}
const day='2026-11-30'
const board={scopeRevision:2,businessDate:day,canReadDetails:true,canReadHistory:true,canCreate:true,canReplace:true,
  canReveal:true,canExport:true,rows:[{id:'root',name:'模拟供应商',code:'SUP',controlState:'ENABLED',proposalState:'RELEASED'}]}
const bank={name:'模拟账户',supplierBpId:'s',beneficiaryBpId:'b',country:'CN',currency:'CNY',purpose:'SUPPLIER_PAYMENT',
  identifierType:'LOCAL',maskedAccount:'****',from:day,toExclusive:null}
let view:VueWrapper
const mountBank=async()=>{view=mount(View,{props:{initialKind:'bank'},global:{stubs:{RouterLink:true}}});await flushPromises()}
const button=(s:string)=>view.findAll('button').find(x=>x.text()===s)!
const click=async(s:string)=>{await button(s).trigger('click');await flushPromises()}
const field=(s:string)=>view.findAll('label').find(x=>x.text().startsWith(s))!.get('input,select')
beforeEach(()=>{
  vi.resetAllMocks(); sessionStorage.clear(); setActivePinia(createPinia()); usePermissionStore().applyCurrent(actions)
  api.lastQuery.mockResolvedValue({kind:'UNKNOWN'})
  api.books.mockResolvedValue({choices:[choice]}); api.roots.mockResolvedValue(board)
  api.partners.mockResolvedValue({partners:[{id:'s',name:'供方',supplier:true},{id:'b',name:'受益方',payee:true}],currencies:['CNY']})
  api.detail.mockResolvedValue({rootId:'root',code:'SUP',controlState:'ENABLED',scopeRevision:2,proposal:{state:'RELEASED'},
    version:{id:'v',number:1,content:bank},currentEffective:{version:{id:'v',content:bank}},allowedActions:[]})
})
afterEach(()=>{view?.unmount();vi.useRealTimers()})

it('提交仅保存密封原键，刷新遇账套暂时不可用仍按原键退避恢复',async()=>{
  vi.useFakeTimers(); await mountBank(); await click('新建供应商受益银行')
  const account=crypto.randomUUID()
  for (const [name,value] of Object.entries({编码:'S1',名称:'模拟账户',供应商:'s',实际受益人:'b',付款币种:'CNY',
    国家代码:'CN',银行标识类型:'LOCAL',账号:account,户名:'模拟受益人',操作原因:'模拟新建'}))
    await field(name).setValue(value)
  api.seal.mockImplementation(async cmd=>({operationRef:cmd.operationRef,envelope:'模拟密封原件'}))
  api.sealed.mockRejectedValue({response:{status:503}})
  await view.find('form').trigger('submit');await flushPromises()
  expect(api.sealed).toHaveBeenCalledOnce()
  const saved=JSON.parse(sessionStorage.getItem(Object.keys(sessionStorage)[0]!)!)
  expect(saved.envelope).toBe('模拟密封原件')
  expect(JSON.stringify(saved).includes(account)).toBe(false)
  view.unmount()
  api.books.mockRejectedValueOnce({response:{status:503}})
  api.original.mockResolvedValue({kind:'DRAFT_CREATED',operationRef:saved.operationRef,rootId:'root',scopeRevision:3})
  await mountBank()
  expect(api.original).not.toHaveBeenCalled()
  await vi.advanceTimersByTimeAsync(5000);await flushPromises()
  expect(api.original).toHaveBeenCalledWith(saved.operationRef)
  expect(sessionStorage.length).toBe(0)
  expect(api.sealed).toHaveBeenCalledTimes(1)
})

it('揭示与导出逐项授权，撤权后丢弃迟到明文并销毁已展示的账号',async()=>{
  vi.useFakeTimers();await mountBank();await click('查看')
  const value=crypto.randomUUID()
  api.reveal.mockResolvedValue({accountNumber:value,holderName:'模拟户名'})
  await click('揭示当前账户')
  expect(view.text().includes(value)).toBe(true)
  await vi.advanceTimersByTimeAsync(600000)
  expect(view.text().includes(value)).toBe(false)
  let resolve!: (v:unknown)=>void
  api.reveal.mockReturnValue(new Promise(r=>{resolve=r}))
  await button('揭示当前账户').trigger('click')
  usePermissionStore().applyCurrent(actions.filter(a=>!a.endsWith('bank-reveal') && !a.endsWith('bank-export')))
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  resolve({accountNumber:value,holderName:'模拟户名'});await flushPromises()
  expect(view.text().includes(value)).toBe(false)
  expect(button('导出遮罩清单')).toBeUndefined()
  expect(button('揭示当前账户')).toBeUndefined()
  expect(sessionStorage.length).toBe(0)
})

it('重开读取持久的待核查询，接管原查询后仍只展示时点观察',async()=>{
  api.lastQuery.mockResolvedValue({kind:'UNKNOWN',queryId:'old',versionId:'v',canResume:true})
  api.resumeQuery.mockResolvedValue({kind:'OBSERVED_AS_OF',queryId:'old',versionId:'v'})
  await mountBank();await click('查看');await click('继续上次查询')
  expect(api.resumeQuery).toHaveBeenCalledWith('old')
  expect(api.beginQuery).not.toHaveBeenCalled()
  expect(view.text()).toContain('已保存观察时点的付款用途')
})

it('核验字段隐藏时修订草稿显示受限，并按保留原账户提交',async()=>{
  usePermissionStore().applyCurrent([...actions,'fin-account:bank-edit'])
  api.detail.mockResolvedValue({rootId:'root',code:'SUP',controlState:'ENABLED',scopeRevision:2,proposal:{state:'DRAFT'},
    version:{id:'v',number:1,content:{...bank,verified:null,verificationId:null}},allowedActions:['revise']})
  await mountBank();await click('查看');await click('修订草稿')
  expect(view.get('form').text()).toContain('核验原件受限，保存时保留原核验。')
  expect(view.get('form').text()).not.toContain('待核验')
  await field('操作原因').setValue('修订显示名')
  api.seal.mockImplementation(async cmd=>({operationRef:cmd.operationRef,envelope:'模拟密封'}))
  api.sealed.mockRejectedValue({response:{status:503}})
  await view.get('form').trigger('submit');await flushPromises()
  expect(api.seal).toHaveBeenCalledWith(expect.objectContaining({kind:'revise',content:expect.objectContaining({
    verificationId:null,secret:{mode:'KEEP',accountNumber:null,holderName:null,routing:null}})}))
})

it('缺少伙伴资料读权时不发出列表或写入请求',async()=>{
  usePermissionStore().applyCurrent(actions.filter(a=>!a.endsWith(':profile-query')))
  await mountBank()
  expect(api.books).not.toHaveBeenCalled()
  expect(button('新建供应商受益银行')).toBeUndefined()
  expect(api.seal).not.toHaveBeenCalled()
  expect(sessionStorage.length).toBe(0)
})

const verifyDetail=(qualified:boolean)=>({rootId:'root',code:'SUP',controlState:'ENABLED',scopeRevision:2,
  proposal:{state:'DRAFT'},version:{id:'v',number:1,content:bank},allowedActions:qualified?['verify']:[]})
async function openVerification(qualified:boolean) {
  usePermissionStore().applyCurrent([...actions,'fin-account:bank-verify','file-content:query'])
  api.detail.mockResolvedValue(verifyDetail(qualified))
  await mountBank();await click('查看')
  if (!qualified) return
  await click('独立核验')
  await field('核验文件标识').setValue(crypto.randomUUID())
  await field('文件 SHA-256').setValue('a'.repeat(64))
  await field('操作原因').setValue('模拟核验')
}
async function submitVerification() {
  await view.findAll('form').find(form=>form.text().includes('确认独立核验'))!.trigger('submit')
  await flushPromises()
}

it('缺核验资格隐藏入口，已打开表单在资格撤销后重新读取并拦住原键登记',async()=>{
  await openVerification(false)
  expect(button('独立核验')).toBeUndefined()
  expect(sessionStorage.length).toBe(0)
  view.unmount()
  await openVerification(true)
  api.detail.mockResolvedValue(verifyDetail(false))
  await submitVerification()
  expect(view.text()).toContain('当前已无独立核验资格或权限')
  expect(button('独立核验')).toBeUndefined()
  expect(api.seal).not.toHaveBeenCalled()
  expect(api.sealed).not.toHaveBeenCalled()
  expect(sessionStorage.length).toBe(0)
})

it.each([403,undefined])('密封前资格变更且拒绝或丢响应时无原键（%s）',async status=>{
  await openVerification(true)
  api.seal.mockRejectedValue(status?{response:{status}}:new Error('模拟拒绝响应丢失'))
  await submitVerification()
  expect(api.seal).toHaveBeenCalledOnce()
  expect(api.sealed).not.toHaveBeenCalled()
  expect(sessionStorage.length).toBe(0)
})

it.each(['确定拒绝','拒绝丢响应','其他原键'])('核验密封后按响应及匹配原键恢复（%s）',async mode=>{
  vi.useFakeTimers()
  await openVerification(true)
  let original='', slot=''
  api.seal.mockImplementation(async cmd=>({operationRef:cmd.operationRef,envelope:'模拟核验密封'}))
  api.sealed.mockImplementation(async cmd=>{
    original=cmd.operationRef;slot=Object.keys(sessionStorage)[0]!
    expect(JSON.parse(sessionStorage.getItem(slot)!).operationRef).toBe(original)
    if (mode==='其他原键') sessionStorage.setItem(slot,JSON.stringify({operationRef:'并发原件'}))
    if (mode==='拒绝丢响应') throw new Error('模拟拒绝响应丢失')
    throw {response:{status:403}}
  })
  await submitVerification()
  expect(api.sealed).toHaveBeenCalledOnce()
  const saved=sessionStorage.getItem(slot)
  if (mode==='确定拒绝') expect(saved).toBeNull()
  else expect(JSON.parse(saved!).operationRef).toBe(mode==='其他原键'?'并发原件':original)
})
