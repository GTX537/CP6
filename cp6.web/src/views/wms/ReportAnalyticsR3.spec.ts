// 使用真实身份事件和页面按钮，服务返回的数据按固定报表合同校验。
import { createHash, webcrypto } from 'node:crypto'
import { createPinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { applyProfile, identityStamp, newEpoch } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { validScope, type Pending, type ReportPage } from '@/types/wms/reportAnalytics'
import Panel from './ReportAnalyticsPanel.vue'
import sample from './reportAnalyticsSample.json'

const api = vi.hoisted(() => ({ scope: vi.fn(), submit: vi.fn(), read: vi.fn(), resolve: vi.fn(), retire: vi.fn(), resume: vi.fn(), context: vi.fn(), download: vi.fn() }))
vi.mock('@/api/wms/reportAnalytics', () => ({ analyticsApi: api }))
vi.mock('@/api/sys/rolePerm', () => ({ rolePermApi: {} }))
const raw = sample.data as unknown as ReportPage
const legacy = 'cp6.wms.analytics.v1.pending'
const permissions = ['wms-stock:query','wms-report-center:query','wms-report-center:analytics.aggregate',
  'wms-report-center:analytics.evidence','wms-report-center:analytics.history','wms-report-center:export']
const first = {tenantId:raw.operationId,actorId:raw.request.poolIds[0]!,revision:'a'.repeat(64)}
let scope = first
const slot = () => 'cp6.wms.analytics.v2:' + scope.tenantId.toLowerCase() + ':' + scope.actorId.toLowerCase()
const archive = () => JSON.parse(localStorage.getItem(slot()) ?? 'null')
let view: ReturnType<typeof mount>
const request = vi.fn()
async function render() {
  const pinia = createPinia()
  usePermissionStore(pinia).applyCurrent(permissions)
  view = mount(Panel, { attachTo: document.body, props:{visiblePools:raw.request.poolIds},
    global: { plugins:[pinia,createI18n({legacy:false,locale:'zh-CN'})] } })
  await flushPromises()
}
function enter(next = first, userName = 'worker-a') {
  scope = next
  newEpoch()
  applyProfile({ userName, menus:[] })
}
const missing = { response:{status:404,data:{code:404,message:'REPORT_NOT_FOUND'},headers:{'cache-control':'no-store'}} }
function receipt(data: object) {
  const json = JSON.stringify(data, (_k, v) => v && typeof v === 'object' && !Array.isArray(v)
    ? Object.fromEntries(Object.keys(v).sort().map(k => [k,v[k]])) : v)
  return { code:0,data,proof:createHash('sha256').update('WMS-ANALYTICS-RESPONSE/1\0'+json).digest('hex') }
}
async function lookup() {
  api.read.mockResolvedValueOnce(sample)
  await view.get('[data-test=lookup]').setValue(raw.operationId)
  await view.findAll('form').at(-1)!.trigger('submit')
  await vi.waitFor(() => expect(view.find('[data-test=snapshot]').exists()).toBe(true))
}
async function send(resource = 'reports', pool = raw.request.poolIds.join(',')) {
  if (resource === 'exports') {
    await lookup()
    await view.get('[data-test=csv]').trigger('click')
  } else {
    await view.get('[data-test=pools]').setValue(pool)
    await view.get('form').trigger('submit')
  }
  await flushPromises()
}
async function click(name: string) {
  await view.get('[data-test=' + name + ']').trigger('click')
  await flushPromises()
}
beforeEach(async () => {
  vi.stubGlobal('crypto',webcrypto)
  vi.stubGlobal('navigator',{locks:{request}})
  sessionStorage.clear()
  localStorage.clear()
  vi.resetAllMocks()
  enter()
  request.mockImplementation((_name,_options,run) => run({}))
  api.scope.mockImplementation(async (reportId?: string) => ({...scope,reportId:reportId ?? null,digest:reportId ? raw.digest : null}))
  api.submit.mockRejectedValue(new Error('断线'))
  await render()
})
afterEach(() => { view.unmount(); vi.restoreAllMocks(); vi.unstubAllGlobals(); sessionStorage.clear(); localStorage.clear() })

describe('原编号按租户和本人保留', () => {
  it.each(['页面开着','窗口已关','同名不同租户'])('甲乙甲，%s，乙看不到也不能续办，甲只查回',async how => {
    await send()
    const op = archive().operation
    const previous = slot()
    if (how === '窗口已关') { view.unmount(); sessionStorage.clear() }
    if (how === '同名不同租户') enter({...first,tenantId:crypto.randomUUID()})
    else enter({...first,actorId:crypto.randomUUID()},'worker-b')
    if (how === '窗口已关') await render()
    await flushPromises()
    expect(view.text()).not.toContain(op.id)
    expect(view.find('[data-test=recover]').exists()).toBe(false)
    expect(localStorage.getItem(previous)).toContain(op.id)
    await send()
    const second = archive().operation
    expect(second.id).not.toBe(op.id)
    view.unmount()
    enter({...first,actorId:first.actorId.toUpperCase()})
    await render()
    expect(view.text()).toContain(op.id)
    expect(view.text()).not.toContain(second.id)
    api.read.mockRejectedValueOnce(missing)
    await click('recover')
    expect(api.read).toHaveBeenCalledWith('reports',op.id)
    expect(api.submit).toHaveBeenCalledTimes(2)
  })
  it('本人过期重登，即使原来允许重试也先查回',async () => {
    api.submit.mockRejectedValueOnce({response:{status:503,data:{code:503,message:'TECHNICAL_RETRY'},headers:{'cache-control':'no-store'}}})
    await send()
    const op = archive().operation
    expect(view.text()).toContain('原键同体重试')
    view.unmount()
    enter()
    await render()
    expect(view.text()).toContain(op.id)
    expect(view.get('[data-test=recover]').text()).toBe('查回原结果')
    await click('recover')
    expect(api.read).toHaveBeenCalledWith('reports',op.id)
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
  it.each(['同一身份','另一身份','旧会话'])('旧格式迁入核实身份，%s',async how => {
    view.unmount()
    const op = {resource:'reports',id:crypto.randomUUID(),body:raw.request}
    const source = how === '旧会话' ? sessionStorage : localStorage
    const value = JSON.stringify({stamp:identityStamp(),operation:op,state:'edit',sent:how !== '旧会话'})
    source.setItem(legacy,value)
    if (how === '另一身份') enter({...first,actorId:crypto.randomUUID()},'worker-b')
    await render()
    if (how === '另一身份') {
      expect(source.getItem(legacy)).toBe(value)
      expect(view.text()).not.toContain(op.id)
      expect(archive()).toBeNull()
    } else {
      expect(archive().operation).toEqual(op)
      expect(view.get('[data-test=recover]').text()).toBe('查回原结果')
      expect(source.getItem(legacy)).toBeNull()
    }
    expect(api.submit).not.toHaveBeenCalled()
  })
})

describe('锁内重读',() => {
  it.each(['reports','exports'])('%s 没收到存储通知也不能覆盖另一页的编号',async resource => {
    const operation = {resource:'reports',id:crypto.randomUUID(),body:raw.request}
    request.mockImplementationOnce((_name,_options,run) => {
      localStorage.setItem(slot(),JSON.stringify({version:crypto.randomUUID(),operation,state:'check',waiting:[],sent:true}))
      return run({})
    })
    await send(resource)
    expect(api.submit).not.toHaveBeenCalled()
    expect(archive().operation).toEqual(operation)
    expect(view.text()).toContain(operation.id)
  })
  it('另一页已办完并清空，保留版本阻止旧页再次发送',async () => {
    const firstView = view
    await render()
    await send()
    const op = archive().operation
    api.read.mockResolvedValueOnce(result(op))
    await click('recover')
    await vi.waitFor(() => expect(archive().operation).toBeNull())
    expect(localStorage.getItem(slot())).not.toContain(op.id)
    view.unmount()
    view = firstView
    await send()
    expect(api.submit).toHaveBeenCalledTimes(1)
    expect(view.text()).toContain('其他标签页')
  })
  it('另一页办完，收到存储通知即放开，不重发',async () => {
    await send()
    localStorage.removeItem(slot())
    window.dispatchEvent(new StorageEvent('storage',{key:slot(),newValue:null}))
    await flushPromises()
    expect(view.find('[data-test=create]').exists()).toBe(true)
    expect(view.find('[data-test=recover]').exists()).toBe(false)
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
  it.each(['不支持锁','拿不到锁','存储写满','查询失败','权限版本变化','快照变化','等待时改稿'])('%s 有针对性提示，不发新编号',async how => {
    if (how === '不支持锁') vi.stubGlobal('navigator',{})
    if (how === '拿不到锁') request.mockImplementationOnce((_name,_options,run) => run(null))
    if (how === '存储写满') {
      const write = Storage.prototype.setItem
      vi.spyOn(Storage.prototype,'setItem').mockImplementation(function (this: Storage, key: string, value: string) {
        if (key === slot()) throw new DOMException('full','QuotaExceededError')
        return write.call(this,key,value)
      })
    }
    if (how === '查询失败') api.scope.mockRejectedValueOnce(new Error('断线'))
    if (how === '权限版本变化') scope = {...first,revision:'b'.repeat(64)}
    if (how === '快照变化') api.scope.mockResolvedValueOnce({...first,reportId:raw.operationId,digest:'b'.repeat(64)})
    if (how === '等待时改稿') request.mockImplementationOnce(async (_name,_options,run) => {
      await view.get('[data-test=pools]').setValue(crypto.randomUUID())
      return run({})
    })
    await send(how === '快照变化' ? 'exports' : 'reports')
    expect(api.submit).not.toHaveBeenCalled()
    expect(archive()).toBeNull()
    const alert = view.get('[role=alert]').text()
    expect(alert).toContain(how.endsWith('锁') ? '浏览器锁' : how === '存储写满' ? '本地存储' : how === '查询失败' ? '查询失败' : '变化')
    expect(alert).toMatch(/重新|重试|刷新/)
  })
})

function result(op: Pending) {
  return op.resource === 'reports' ? receipt({...raw,operationId:op.id,request:op.body,
    rows:raw.rows.map(row => ({...row,free:null,freeState:'NOT_EVALUATED'})),source:{...raw.source,requestedUse:null}})
    : receipt({operationId:op.id,reportId:op.body.reportId,format:op.body.format,reportDigest:op.digest,rowCount:op.count,
      byteCount:120,sha256:'a'.repeat(64),expiresAt:'2027-01-01T00:00:00Z'})
}
async function deferCurrent() {
  const op: Pending = archive().operation
  api.read.mockRejectedValue(missing)
  api.resolve.mockRejectedValue(missing)
  for (let i=0;i<2;i++) {
    await click('recover')
    await click('resolve')
  }
  expect(archive().operation).toEqual(op)
  await click('defer')
  expect(view.text()).toContain('结果未知，编号已保留，恢复权限后可再查')
  expect(view.text()).not.toMatch(/已取消|未登记|已结束/)
  expect(archive().waiting).toContainEqual(op)
  expect(api.retire).not.toHaveBeenCalled()
  return op
}
describe('原结果不可读时逐条待查', () => {
  it.each(['reports','exports'])('%s 两次查回和核对只有 404，移入待查后仍可新建和导出',async resource => {
    await send(resource)
    const op = await deferCurrent()
    expect(view.find('[data-test=create]').exists()).toBe(true)
    await lookup()
    expect(view.get('[data-test=csv]').attributes('disabled')).toBeUndefined()
    view.unmount()
    sessionStorage.clear()
    enter({...first,actorId:crypto.randomUUID()},'worker-b')
    await render()
    expect(view.text()).not.toContain(op.id)
    expect(view.find('[data-test=recheck]').exists()).toBe(false)
    view.unmount()
    enter()
    await render()
    expect(view.text()).toContain(op.id)
    await click('recheck')
    expect(view.text()).toContain(op.id)
    api.read.mockResolvedValueOnce(result({...op,id:crypto.randomUUID()}))
    await click('recheck')
    await vi.waitFor(() => expect(view.find('[role=status]').exists()).toBe(false))
    expect(archive().waiting).toContainEqual(op)
    api.read.mockResolvedValueOnce(result(op))
    await click('recheck')
    await vi.waitFor(() => expect(view.find('[data-test=recheck]').exists()).toBe(false))
    expect(archive().waiting).toEqual([])
    expect(view.find(resource === 'reports' ? '[data-test=snapshot]' : '[data-test=download]').exists()).toBe(true)
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
  it('多笔待查逐条核对，查到原件不清其他编号和在途新请求',async () => {
    await send()
    const a = await deferCurrent()
    await send('exports')
    const b = await deferCurrent()
    await send('reports',crypto.randomUUID())
    const active = archive().operation
    api.read.mockResolvedValueOnce(result(b))
    await view.findAll('[data-test=recheck]')[1]!.trigger('click')
    await vi.waitFor(() => expect(archive().waiting).toEqual([a]))
    expect(archive().operation).toEqual(active)
    expect(api.read).toHaveBeenLastCalledWith('exports',b.id)
    expect(api.submit).toHaveBeenCalledTimes(3)
  })
  it('已登记后读不到也能待查，查回 202 由本人原号续办',async () => {
    await send()
    const op = archive().operation
    api.resolve.mockResolvedValueOnce(receipt({resource:op.resource,operationId:op.id,body:op.body,state:'REGISTERED'}))
    await click('resolve')
    await vi.waitFor(() => expect(view.find('[data-test=resolve]').exists()).toBe(false))
    api.read.mockRejectedValueOnce(missing)
    await click('recover')
    await click('defer')
    api.read.mockResolvedValueOnce({code:202,message:'REPORT_BUILDING'})
    await click('recheck')
    expect(view.get('[data-test=recover]').text()).toBe('继续原请求')
    expect(api.resume).not.toHaveBeenCalled()
    api.resume.mockResolvedValueOnce(result(op))
    await click('recover')
    await vi.waitFor(() => expect(archive().operation).toBeNull())
    expect(api.resume).toHaveBeenCalledWith('reports',op.id)
    expect(archive().waiting).toEqual([])
  })
  it('待查写满时仍保留活动编号，不清号也不发送',async () => {
    await send()
    const op = archive().operation
    api.read.mockRejectedValueOnce(missing)
    await click('recover')
    vi.spyOn(Storage.prototype,'setItem').mockImplementation(() => { throw new DOMException('full','QuotaExceededError') })
    await click('defer')
    expect(view.text()).toContain('本地存储')
    expect(archive().operation).toEqual(op)
    expect(view.find('[data-test=recover]').exists()).toBe(true)
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
})


describe('核实身份和操作对象', () => {
  it('身份和快照原件字段必须齐全，拒绝错号和无效版本', () => {
    const full = {...first,reportId:raw.operationId,digest:raw.digest}
    expect(validScope(full,raw.operationId.toUpperCase())).toBe(true)
    expect(validScope(full)).toBe(false)
    expect(validScope(full,crypto.randomUUID())).toBe(false)
    for (const field of Object.keys(full)) {
      const incomplete = {...full}
      Reflect.deleteProperty(incomplete,field)
      expect(validScope(incomplete,raw.operationId),field).toBe(false)
      for (const value of [null,undefined,'','错误']) expect(validScope({...full,[field]:value},raw.operationId)).toBe(false)
    }
    expect(validScope(first)).toBe(false)
    expect(validScope({...first,reportId:null,digest:null})).toBe(true)
  })
  it('身份查询失败时不显示其他人的存档，恢复后再加载', async () => {
    await send()
    const op = archive().operation
    view.unmount()
    api.scope.mockRejectedValueOnce(new Error('断线'))
    await render()
    expect(view.text()).toContain('查询失败')
    expect(view.text()).not.toContain(op.id)
    expect(view.find('[data-test=create]').exists()).toBe(false)
    await click('retry-scope')
    expect(view.text()).toContain(op.id)
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
  it('待查同体不得换号重发，按原号查明未登记后才可原号重试', async () => {
    await send()
    const op = await deferCurrent()
    await send()
    expect(view.text()).toContain('已有待查编号')
    expect(api.submit).toHaveBeenCalledTimes(1)
    api.resolve.mockResolvedValueOnce(receipt({operationId:op.id,resource:op.resource,body:op.body,state:'NOT_REGISTERED'}))
    await click('recheck')
    await vi.waitFor(() => expect(archive().operation).toEqual(op))
    expect(archive().waiting).toEqual([])
    expect(api.submit).toHaveBeenCalledTimes(1)
    await click('recover')
    expect(api.submit.mock.calls[1]).toEqual(api.submit.mock.calls[0])
  })
  it('按编号直接打开匹配的待查报表也移出列表',async () => {
    await send()
    const op = await deferCurrent()
    api.read.mockResolvedValueOnce(result(op))
    await view.get('[data-test=lookup]').setValue(op.id.toUpperCase())
    await view.findAll('form').at(-1)!.trigger('submit')
    await vi.waitFor(() => expect(view.find('[data-test=snapshot]').exists()).toBe(true))
    expect(archive().waiting).toEqual([])
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
  it('存储通知迟到，锁内重读匹配的旧档后只迁入不发送', async () => {
    const operation = { resource:'reports',id:crypto.randomUUID(),body:raw.request }
    localStorage.setItem(legacy,JSON.stringify({stamp:identityStamp(),operation,state:'check',sent:true}))
    await send('reports',crypto.randomUUID())
    expect(view.text()).toContain(operation.id)
    expect(archive().operation).toEqual(operation)
    expect(api.submit).not.toHaveBeenCalled()
  })
  it('另一页的当前身份变更不得在旧页发送或展示新身份的旧结果',async () => {
    let release!: (value:unknown) => void
    api.scope.mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await send()
    enter({...first,actorId:crypto.randomUUID()},'worker-b')
    release({...first,reportId:null,digest:null})
    await flushPromises()
    expect(api.submit).not.toHaveBeenCalled()
    expect(archive()).toBeNull()
    expect(view.find('[data-test=create]').exists()).toBe(true)
  })
})

describe('浏览器存储异常', () => {
  it('首次读取存储被阻止时不开放提交，恢复后可重新查询',async () => {
    view.unmount()
    const read = vi.spyOn(Storage.prototype,'getItem').mockImplementation(() => { throw new DOMException('blocked','SecurityError') })
    try { await render() } finally { read.mockRestore() }
    expect(view.text()).toContain('本地存储')
    expect(view.find('[data-test=create]').exists()).toBe(false)
    await click('retry-scope')
    expect(view.find('[data-test=create]').exists()).toBe(true)
    expect(api.submit).not.toHaveBeenCalled()
  })
  it('从可编辑报表切换导出时存储写满，原编号仍展示并可核对',async () => {
    await send()
    const op = archive().operation
    api.resolve.mockResolvedValueOnce(receipt({resource:op.resource,operationId:op.id,body:op.body,state:'NOT_REGISTERED'}))
    await click('resolve')
    await vi.waitFor(() => expect(view.find('[data-test=create]').exists()).toBe(true))
    await lookup()
    vi.spyOn(Storage.prototype,'setItem').mockImplementation(() => { throw new DOMException('full','QuotaExceededError') })
    await click('csv')
    expect(view.text()).toContain('本地存储')
    expect(view.text()).toContain(op.id)
    expect(archive().operation).toEqual(op)
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
})
