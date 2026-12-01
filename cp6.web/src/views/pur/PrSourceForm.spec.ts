// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import { identityStamp } from '@/auth/identity'
import PrSourceForm from './PrSourceForm.vue'

const api = vi.hoisted(() => ({ choices: vi.fn(), lookup: vi.fn(), resolve: vi.fn(), create: vi.fn(), original: vi.fn(), draft: vi.fn() }))
vi.mock('@/api/pur/prSources', () => ({ prSources: api }))
vi.mock('@/api/sys/rolePerm', () => ({ rolePermApi: { myActions: vi.fn(async () => []) } }))
enableAutoUnmount(afterEach)
const key = () => 'cp6-pur-pr-original:' + identityStamp()
const ref = { owner: 'Main Procurement Policy', id: 'A1', version: '1' }
const option = { optionKey: 'A1', label: '轴承', ownerRef: ref, availability:'AVAILABLE',fieldProjection: { kind: 'VALUE',
  value: { itemKey: 'I1', uomCode: 'EA', technicalBasis: { purpose: '采购' }, estimate: {kind: 'UNKNOWN'}, supplierRef: null } } }
const choices = { legalEntities: [{ key: 'L', label: '法人一' }], sites: [{ key: 'S', label: '基地一' }],
  capabilities: ['pur-pr.read','pur-pr.draft'], readFields: ['request','source','result'], writeFields: ['request','source'],
  dependencies:[{owner:'PLAN-PO',availability:'NOT_CONFIGURED'}], businessDate: '2026-12-01' }
const success = { outcome: 'SUCCEEDED', resource: {id: 'original-id'} }
function start() {
  const pinia = createPinia()
  setActivePinia(pinia)
  const perm = usePermissionStore()
  perm.applyCurrent(['pur-pr:query','pur-pr:add'])
  return { perm, page: mount(PrSourceForm, { global: { plugins: [pinia] } }) }
}
async function fill() {
  const view = start()
  await flushPromises()
  await view.page.get('button').trigger('click')
  const selects = view.page.findAll('select')
  await selects[0]!.setValue('L')
  await selects[1]!.setValue('S')
  await flushPromises()
  await view.page.get('.source-line select').setValue('A1')
  await view.page.get('input[inputmode="decimal"]').setValue('3.00000001')
  return view
}
beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  Object.defineProperty(navigator,'locks',{ configurable: true, value: { request: (_key: string, work: () => void) => Promise.resolve(work()) } })
  api.choices.mockResolvedValue(choices)
  api.lookup.mockImplementation(async (kind: string) => ({ items: ['ITEM','UOM','TECHNICAL_BASIS','ESTIMATE_BASIS'].includes(kind)
    ? [option,{...option,optionKey:'B',availability:'STALE'},{...option,optionKey:'C',label:'受限选项',fieldProjection:{kind:'REDACTED'}}] : [], nextCursor: null }))
  api.resolve.mockResolvedValue({ issues: [] })
  api.create.mockResolvedValue(success)
  api.draft.mockResolvedValue({ prId: 'original-id', prNo: 'PR202612010001', documentState: 'DRAFT',
    revision: { kind: 'VALUE', value: { lines: [{ sourceShares: [ref,ref] }] } } })
})
afterEach(() => { vi.useRealTimers() })
describe('采购申请来源', () => {
  it('冷启动先查原键并展示真实单号，列表失败时退避，权限变化抹去原件', async () => {
    vi.useFakeTimers({toFake:['setTimeout','clearTimeout']})
    localStorage.setItem(key(),'original-key')
    api.original.mockResolvedValue({kind:'COMMAND',result:success})
    api.choices.mockRejectedValueOnce(new Error('模拟列表离线'))
    const {page,perm} = start()
    await flushPromises()
    expect(api.original).toHaveBeenCalledWith('original-key')
    expect(api.original.mock.invocationCallOrder[0]!).toBeLessThan(api.choices.mock.invocationCallOrder[0]!)
    expect(api.create).not.toHaveBeenCalled()
    expect(page.text()).toContain('PR202612010001')
    expect(page.text()).toContain('2 份来源')
    expect(localStorage.getItem(key())).toBeNull()
    await vi.advanceTimersByTimeAsync(999)
    expect(api.choices).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1)
    expect(api.choices).toHaveBeenCalledTimes(2)
    perm.applyCurrent([])
    window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
    await flushPromises()
    expect(page.text()).not.toContain('PR202612010001')
  })
  it('服务端来源解析后才登记原键，以字符串保存数量，成功后读真实草稿', async () => {
    const {page} = await fill()
    expect(page.text()).toContain('披露受限')
    expect(page.text()).toContain('已过期')
    expect(api.lookup.mock.calls.map(c => c[0]).sort()).toEqual(['DEPARTMENT','ESTIMATE_BASIS','ITEM','REQUESTER','TECHNICAL_BASIS','UOM'])
    api.resolve.mockImplementationOnce(async () => { expect(localStorage.getItem(key())).toBeNull(); return {issues:[]} })
    api.create.mockImplementationOnce(async body => { expect(localStorage.getItem(key())).toBe(body.commandId); return success })
    await page.get('form').trigger('submit')
    await flushPromises()
    const body=api.create.mock.calls[0]![0]
    expect(body.manualSubmissionKey).toBeTruthy()
    expect(body.manualSubmissionKey).not.toBe(body.commandId)
    expect(body.lines[0]).toMatchObject({ itemKey:'I1', quantity:'3.00000001', uomCode:'EA' })
    expect(page.text()).toContain('PR202612010001')
  })
  it.each([['网络中断',undefined,true],['服务暂不可用',503,true],['限流',429,true],['权威拒绝',422,false]])(
    '%s 时按原键规则恢复', async (_name,status,retained) => {
      const {page}=await fill()
      api.create.mockRejectedValueOnce(status ? {response:{status}} : Error('模拟断线'))
      await page.get('form').trigger('submit')
      await flushPromises()
      expect(!!localStorage.getItem(key())).toBe(retained)
      if (retained) {
        api.original.mockResolvedValue({kind:'COMMAND',result:{outcome:'NOT_OBSERVED',resource:null}})
        await page.findAll('button').find(b => b.text()==='查询原申请')!.trigger('click')
        await flushPromises()
        expect(api.create).toHaveBeenCalledTimes(1)
        expect(api.original).toHaveBeenCalledWith(localStorage.getItem(key()))
      }
    })
  it('迟到的确定性拒绝只清自己登记的键', async () => {
    const {page}=await fill()
    api.create.mockImplementationOnce(async () => { localStorage.setItem(key(),'other-original'); throw {response:{status:422}} })
    await page.get('form').trigger('submit')
    await flushPromises()
    expect(localStorage.getItem(key())).toBe('other-original')
  })
  it('解析期间撤权后不会登记操作，同一主体的权限版本事件清除旧选项', async () => {
    const {page,perm}=await fill()
    api.resolve.mockImplementationOnce(async () => {
      perm.applyCurrent(['pur-pr:query'])
      window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
      return {issues:[]}
    })
    await page.get('form').trigger('submit')
    await flushPromises()
    expect(localStorage.getItem(key())).toBeNull()
    expect(api.create).not.toHaveBeenCalled()
    expect(page.text()).not.toContain('新建采购申请')
  })
  it('任何缺失的读或写字段都关闭新建入口', async () => {
    api.choices.mockResolvedValue({...choices,readFields:['request','result']})
    const {page}=start()
    await flushPromises()
    expect(page.text()).not.toContain('新建采购申请')
    api.choices.mockResolvedValue({...choices,writeFields:['request']})
    window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
    await flushPromises()
    expect(page.text()).not.toContain('新建采购申请')
  })
})
