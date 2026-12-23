import { webcrypto } from 'node:crypto'
import { createPinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { unpack, validContext, validExport, validInput, validPage, type Pending, type ReportPage } from '@/types/wms/reportAnalytics'
import Panel from './ReportAnalyticsPanel.vue'
import sample from './reportAnalyticsSample.json'

const api = vi.hoisted(() => ({ submit: vi.fn(), read: vi.fn(), resume: vi.fn(), context: vi.fn(), download: vi.fn() }))
vi.mock('@/api/wms/reportAnalytics', () => ({ analyticsApi: api }))
vi.mock('@/api/sys/rolePerm', () => ({ rolePermApi: {} }))
const raw = sample.data as unknown as ReportPage
const stored = 'cp6.wms.analytics.v1.pending'
const permissions = ['wms-stock:query','wms-report-center:query','wms-report-center:analytics.aggregate',
  'wms-report-center:analytics.evidence','wms-report-center:analytics.history','wms-report-center:export']
let view: ReturnType<typeof mount>
function render() {
  const pinia = createPinia()
  usePermissionStore(pinia).applyCurrent(permissions)
  view = mount(Panel, { attachTo: document.body, props:{visiblePools:raw.request.poolIds},
    global: { plugins:[pinia,createI18n({legacy:false,locale:'zh-CN'})] } })
}
async function submit() {
  await view.get('[data-test=pools]').setValue(raw.request.poolIds.join(','))
  await view.get('form').trigger('submit')
  await flushPromises()
}
function deferred() {
  let resolve!: (v: unknown) => void
  const promise = new Promise<unknown>(r => { resolve = r })
  return { promise,resolve }
}

function leaves(value: unknown, path: string[] = []): string[][] {
  if (value && typeof value === 'object')
    return Object.entries(value).flatMap(([key,child]) => leaves(child,[...path,key]))
  return [path]
}

beforeEach(() => {
  vi.stubGlobal('crypto',webcrypto)
  sessionStorage.clear()
  vi.resetAllMocks()
  render()
})
afterEach(() => { view.unmount(); vi.unstubAllGlobals(); sessionStorage.clear() })

describe('固定库存报表的真实序列化样本', () => {
  it('接受有权的原快照，标识按值匹配，金额未知不抹去数量', async () => {
    const data = await unpack(sample)
    expect(validPage(data,raw.operationId.toUpperCase(),raw.request)).toBe(true)
    expect(validContext(raw.request.context,raw.request.context!.cutId.toUpperCase(),raw.request.poolIds)).toBe(true)
    api.read.mockResolvedValueOnce(sample)
    await view.get('[data-test=lookup]').setValue(raw.operationId.toUpperCase())
    await view.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(() => expect(view.find('[data-test=snapshot]').exists()).toBe(true))
    expect(view.text()).toContain('100.00000000')
    expect(view.text()).toContain('缺少财务权威估值和币种')
  })
  it.each(leaves(raw).map(path => ({field:path.join('.'),path})))('逐字段拒绝改动 $field', async ({path}) => {
    const altered = structuredClone(sample)
    let parent: any = altered.data
    for (const key of path.slice(0,-1)) parent = parent[key]
    const field = path.at(-1)!
    parent[field] = parent[field] === null ? 'changed' : null
    expect(await unpack(altered)).toBeNull()
  })
  it('单侧缺失和两侧同缺都不能通过回执核对', () => {
    for (const key of ['action','purposeRef','demandRef','technicalRequirementRef'] as const) {
      const altered = structuredClone(raw)
      Reflect.deleteProperty(altered.request.context!.requestedUse,key)
      expect(validPage(altered,raw.operationId,raw.request)).toBe(false)
      expect(validPage(altered,raw.operationId,altered.request)).toBe(false)
      expect(validInput(altered.request)).toBe(false)
    }
    const changed = structuredClone(raw.request)
    changed.context!.requestedUse.action = 'SHIP'
    expect(validPage(raw,raw.operationId,changed)).toBe(false)
  })
  it('拒绝缺失、空串、空引用和错来源，已批准问题必须完整相同', () => {
    for (const ref of [{},null,{owner:'',id:'1',version:'1',digest:'a'.repeat(64)},
      {owner:'OTHER',id:'1',version:'1',digest:'a'.repeat(64)}]) {
      const altered = structuredClone(raw)
      const item = altered.evidence.find(e => e.nativeHead !== null)!
      Object.assign(item.nativeHead!,{nativeRef:ref})
      expect(validPage(altered,raw.operationId,raw.request)).toBe(false)
    }
  })
  it('文件回执绑定原快照、摘要、格式及行数，零缺失字段', () => {
    const op: Pending = { resource:'exports',id:crypto.randomUUID(),body:{reportId:raw.operationId,format:'CSV'},
      digest:raw.digest,count:raw.totalRows }
    const file = { operationId:op.id,reportId:raw.operationId,reportDigest:raw.digest,format:'CSV',
      rowCount:raw.totalRows,byteCount:12,sha256:'a'.repeat(64),expiresAt:'2027-01-01T00:00:00Z' }
    expect(validExport(file,op)).toBe(true)
    for (const key of Object.keys(file)) {
      const altered = { ...file }
      Reflect.deleteProperty(altered,key)
      expect(validExport(altered,op)).toBe(false)
    }
    expect(validExport({...file,rowCount:NaN},op)).toBe(false)
    expect(validExport({...file,reportId:crypto.randomUUID()},op)).toBe(false)
  })
})

describe('页面原操作恢复', () => {
  it('写入在途卸载，同身份重挂仅查原键，旧响应不得覆盖',async () => {
    const old = deferred()
    api.submit.mockImplementationOnce((_resource,id,body) => {
      expect(JSON.parse(sessionStorage.getItem(stored)!).operation).toEqual({resource:'reports',id,body})
      return old.promise
    })
    await submit()
    const original = JSON.parse(sessionStorage.getItem(stored)!)
    view.unmount()
    render()
    expect(view.find('[data-test=create]').exists()).toBe(false)
    api.read.mockResolvedValueOnce(sample)
    await view.get('[data-test=recover]').trigger('click')
    await vi.waitFor(() => expect(view.text()).toContain('结果未明'))
    expect(api.read).toHaveBeenCalledWith('reports',original.operation.id)
    old.resolve(sample)
    await flushPromises()
    expect(api.submit).toHaveBeenCalledTimes(1)
    expect(sessionStorage.getItem(stored)).not.toBeNull()
    expect(view.find('[data-test=snapshot]').exists()).toBe(false)
  })
  it('确认回滚可原键同体重试，暂时拒绝保留原键',async () => {
    api.submit.mockRejectedValueOnce({response:{status:503,data:{message:'TECHNICAL_RETRY'}}})
      .mockRejectedValueOnce({response:{status:409,data:{message:'LOCK_BUSY'}}})
    await submit()
    expect(view.text()).toContain('原键同体重试')
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(api.submit.mock.calls[0]).toEqual(api.submit.mock.calls[1])
    expect(view.text()).toContain('查回原结果')
    expect(sessionStorage.getItem(stored)).not.toBeNull()
  })
  it('根据服务端已登记状态继续，不用新编号',async () => {
    api.submit.mockRejectedValueOnce(new Error('断线'))
    await submit()
    const original = JSON.parse(sessionStorage.getItem(stored)!)
    api.read.mockResolvedValueOnce({code:202,message:'REPORT_BUILDING'})
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('继续原请求')
    api.resume.mockResolvedValueOnce({code:0,data:{}})
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(api.resume).toHaveBeenCalledWith('reports',original.operation.id)
    expect(api.submit).toHaveBeenCalledTimes(1)
    expect(sessionStorage.getItem(stored)).not.toBeNull()
  })
  it('切换身份后清理在途操作，拒绝迟到结果',async () => {
    const old = deferred()
    api.submit.mockReturnValueOnce(old.promise)
    await submit()
    localStorage.setItem(AUTH_EPOCH,crypto.randomUUID())
    window.dispatchEvent(new Event(AUTH_EVENT))
    old.resolve(sample)
    await flushPromises()
    expect(sessionStorage.getItem(stored)).toBeNull()
    expect(view.find('[data-test=snapshot]').exists()).toBe(false)
    expect(view.find('[data-test=create]').exists()).toBe(true)
  })
  it('重新筛选后迟返不覆盖，撤权清除展示', async () => {
    const old = deferred()
    api.read.mockReturnValueOnce(old.promise)
    await view.get('[data-test=lookup]').setValue(raw.operationId)
    await view.findAll('form')[1]!.trigger('submit')
    await view.get('[data-test=mode]').setValue('ORIGINAL_KNOWN')
    old.resolve(sample)
    await flushPromises()
    expect(view.find('[data-test=snapshot]').exists()).toBe(false)
    usePermissionStore().reset()
    await flushPromises()
    expect(view.text()).not.toContain('固定库存报表')
  })
})
