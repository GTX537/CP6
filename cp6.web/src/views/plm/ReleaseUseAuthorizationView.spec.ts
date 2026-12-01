import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { engineeringAuthorityEvent } from '@/auth/engineeringSourcePermissions'
import { identityStamp } from '@/auth/identity'
import View from './ReleaseUseAuthorizationView.vue'

const mock = vi.hoisted(() => ({ session: vi.fn(), read: vi.fn(), operation: vi.fn(), close: vi.fn(), command: vi.fn(), check: vi.fn(), denied: [] as string[] }))
vi.mock('@/api/plm/releaseUse', () => ({ releaseUse: mock }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded:true, has:(key: string) => !mock.denied.includes(key) }) }))
const id = (n: number) => '00000000-0000-4000-8000-' + String(n).padStart(12,'0')
const baseline = { owner:'Main.Plm.EngineeringBaseline.v1',id:id(1),version:'1',digest:'a'.repeat(64) }
const site = { ...baseline,owner:'Main.Space.PhysicalSiteIdentity.v1',id:id(2) }
const session = { actorId:id(3),tenantId:id(4),environmentId:id(5),evidenceMode:'DEMO',fieldsWritable:true,requiredConditions:{ TRIAL:['PHYSICAL_SITE'] } }
const dispatch = { environmentId:session.environmentId,tenantId:session.tenantId,requestedBy:id(6),schema:'dispatch',evidenceMode:'DEMO',
  command:{ operationId:id(7),purpose:'TRIAL',baseline,technicalManifestDigest:'b'.repeat(64),targetRefs:[site] } }
const actions = ['plm-release-use:query','plm-engineering-baseline:query','space-site:query']
const intent = { dispatch,dispatchDigest:'c'.repeat(64),link:null,readActions:actions }
const snapshot = { dispatchId:id(7),version:2,state:'ASSESSED',applicant:id(8),engineeringRequester:id(6),policyActor:id(9),scope:{
  dispatchDigest:intent.dispatchDigest,site,until:'2099-01-01T00:00:00Z',meter:{ maximum:'6',unit:'件' } },basis:[],reason:'模拟专业依据' }
const storageKey = ['cp6_release_use_v1',session.environmentId,session.evidenceMode,session.tenantId,session.actorId].join(':')
const pending = { operationId:id(10),dispatchId:id(7),action:'SIGN' }
let page: VueWrapper | undefined
function open(intents = [intent]) { page = mount(View,{props:{intents,occurrences:[id(11)]}}); return flushPromises() }
async function select() { await page!.get('select').setValue(id(7)); await flushPromises() }
const button = (name: string) => page!.findAll('button').find(b => b.text() === name)
async function reason() { await page!.findAll('label').find(l => l.text().includes('办理依据'))!.get('input').setValue('模拟办理') }
beforeEach(() => {
  vi.resetAllMocks(); mock.denied = []; localStorage.clear(); identityStamp()
  mock.session.mockResolvedValue(session)
  mock.read.mockResolvedValue({snapshot,readActions:actions})
  Object.defineProperty(navigator,'locks',{ configurable:true,value:{ request:(_: string, work: () => unknown) => work() } })
})
afterEach(() => { page?.unmount(); page = undefined; vi.useRealTimers() })
it('前置委托清单为空且首次会话失败，退避后仍自动核对原键',async () => {
  vi.useFakeTimers()
  localStorage.setItem(storageKey,JSON.stringify(pending))
  mock.session.mockRejectedValueOnce(new Error('服务暂不可用'))
  mock.operation.mockResolvedValue({ state:'COMMITTED',result:{...pending,version:3,state:'SIGNED'},readActions:actions })
  await open([]); expect(mock.command).not.toHaveBeenCalled()
  await vi.advanceTimersByTimeAsync(5100); await flushPromises()
  expect(mock.operation).toHaveBeenCalledWith(pending.operationId)
  expect(localStorage.getItem(storageKey)).toBeNull()
})
it('签署登记前复核当前字段、动作、原版本和独立身份',async () => {
  await open(); await select(); await reason()
  mock.session.mockResolvedValue({...session,fieldsWritable:false})
  await button('独立签发')!.trigger('click'); await flushPromises()
  expect(mock.command).not.toHaveBeenCalled(); expect(localStorage.getItem(storageKey)).toBeNull()
  mock.session.mockResolvedValue(session)
  window.dispatchEvent(new Event(engineeringAuthorityEvent)); await flushPromises(); await select(); await reason()
  mock.read.mockResolvedValueOnce({snapshot:{...snapshot,version:3},readActions:actions})
  await button('独立签发')!.trigger('click'); await flushPromises()
  expect(mock.command).not.toHaveBeenCalled(); expect(localStorage.getItem(storageKey)).toBeNull()
  mock.read.mockResolvedValue({snapshot:{...snapshot,policyActor:session.actorId},readActions:actions})
  await button('回到当前版')!.trigger('click'); await flushPromises()
  expect(button('独立签发')).toBeUndefined()
})
it('政策逐项记载适用性依据，未判定时不能登记原键',async () => {
  const second = { profile:'REL-QUANTITY-ENTRY-v1',unit:'kg',maximum:'2.5',objectScope:'模拟计量批次' }
  mock.read.mockResolvedValue({snapshot:{...snapshot,state:'APPLIED',version:1,scope:{...snapshot.scope,additionalMeters:[second]}},readActions:actions})
  await open(); await select(); await reason()
  const form = page!.findAll('fieldset').find(f => f.get('legend').text() === '本次用途政策')!
  await form.findAll('input')[0]!.setValue('模拟现场逐件观察')
  await form.findAll('input')[1]!.setValue('模拟计量记录@1')
  expect(button('确认本用途政策')!.attributes('disabled')).toBeDefined()
  for (const input of form.findAll('select')) await input.setValue('inapplicable')
  for (const input of form.findAll('input').slice(4)) await input.setValue('模拟分类政策@1覆盖此范围')
  expect(button('确认本用途政策')!.attributes('disabled')).toBeDefined()
  await form.findAll('input')[2]!.setValue('模拟秤量净进入')
  await form.findAll('input')[3]!.setValue('模拟称量记录@2')
  await form.findAll('select')[2]!.setValue('required')
  mock.command.mockImplementation(async body => ({operationId:body.operationId,dispatchId:body.dispatchId,version:2}))
  await button('确认本用途政策')!.trigger('click'); await flushPromises()
  const decision = mock.command.mock.calls[0]![0].policy
  expect(decision.observations).toHaveLength(2)
  expect(decision.observations[1]).toEqual({limit:second,method:'模拟秤量净进入',record:'模拟称量记录@2'})
  expect(decision.applicability).toHaveLength(7); expect(decision.required).toContain('VER_PLAN')
  expect(decision.applicability.filter((r: {required: boolean}) => r.required)).toHaveLength(1)
})
it('新用核对使用所选许可版本和每个拟用量',async () => {
  const issued = {...snapshot,version:3,state:'SIGNED',authorizationId:id(17)}
  mock.read.mockResolvedValue({snapshot:issued,readActions:actions,authorization:{owner:'Main.Plm.UseAuthorization.v1',id:id(17),version:'3',digest:'d'.repeat(64)}})
  mock.check.mockResolvedValue({allowed:false,reason:'REL_SCOPE_MISMATCH',readActions:actions})
  await open(); await select()
  await page!.findAll('label').find(l => l.text().includes('拟用量'))!.get('input').setValue('7')
  await button('按此准确范围核对当前新用')!.trigger('click'); await flushPromises()
  expect(mock.check.mock.calls[0]![0].authorizationId).toBe(id(17))
  expect(mock.check.mock.calls[0]![1].meter.maximum).toBe('7')
  expect(page!.text()).toContain('REL_SCOPE_MISMATCH')
})
it('每份原件检查全部读权；版本变更清除现场及在途的旧结果',async () => {
  await open(); await select(); expect(page!.text()).toContain('模拟专业依据')
  let deliver!: (v: unknown) => void
  mock.read.mockReturnValueOnce(new Promise(resolve => deliver=resolve))
  await button('回到当前版')!.trigger('click')
  mock.denied = ['space-site:query']; window.dispatchEvent(new Event(engineeringAuthorityEvent))
  deliver({snapshot,readActions:actions}); await flushPromises()
  expect(page!.text()).not.toContain('模拟专业依据'); expect(button('独立签发')).toBeUndefined()
})
it('读历史版后必须回到准确当前版才能写；业务拒绝只清匹配的原键',async () => {
  await open(); await select()
  await page!.get('input[type=number]').setValue('1'); await button('读取指定版')!.trigger('click'); await flushPromises()
  expect(mock.read).toHaveBeenCalledWith(id(7),1); expect(button('独立签发')).toBeUndefined()
  await button('回到当前版')!.trigger('click'); await flushPromises(); await reason()
  mock.command.mockRejectedValueOnce({response:{status:422,data:{message:'REL_REQUIRED_FENCED'}}})
  await button('独立签发')!.trigger('click'); await flushPromises()
  expect(mock.command).toHaveBeenCalledOnce(); expect(localStorage.getItem(storageKey)).toBeNull()
  mock.operation.mockResolvedValue({state:'UNKNOWN',result:null,readActions:actions})
  mock.command.mockImplementationOnce(() => {
    localStorage.setItem(storageKey,JSON.stringify(pending))
    throw { response:{ status:412 } }
  })
  await button('独立签发')!.trigger('click'); await flushPromises()
  expect(JSON.parse(localStorage.getItem(storageKey)!)).toEqual(pending)
  expect(mock.operation).toHaveBeenCalledWith(pending.operationId)
})
