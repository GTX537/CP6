import { createHash, webcrypto } from 'node:crypto'
import { createPinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT, applyProfile } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { unpack, validContext, validExport, validInput, validPage, validRegistration, type Pending, type ReportPage } from '@/types/wms/reportAnalytics'
import Panel from './ReportAnalyticsPanel.vue'
import sample from './reportAnalyticsSample.json'
import registrations from './reportAnalyticsRegistrationSamples.json'
import decisions from './reportAnalyticsDecisionSamples.json'
import warehouse from './reportWarehouseSample.json'

const api = vi.hoisted(() => ({ scope: vi.fn(), submit: vi.fn(), read: vi.fn(), resolve: vi.fn(), retire: vi.fn(), resume: vi.fn(), context: vi.fn(), download: vi.fn() }))
vi.mock('@/api/wms/reportAnalytics', () => ({ analyticsApi: api }))
vi.mock('@/api/sys/rolePerm', () => ({ rolePermApi: {} }))
const raw = sample.data as unknown as ReportPage
const owner = { tenantId:raw.operationId, actorId:raw.request.poolIds[0]!, revision:'a'.repeat(64) }
function storedRecord(): string | null {
  const value = localStorage.getItem('cp6.wms.analytics.v2:' + owner.tenantId + ':' + owner.actorId)
  return value && JSON.parse(value).operation ? value : null
}
const permissions = ['wms-stock:query','wms-report-center:query','wms-report-center:analytics.aggregate',
  'wms-report-center:analytics.evidence','wms-report-center:analytics.history','wms-report-center:export']
let view: ReturnType<typeof mount>
async function render() {
  const pinia = createPinia()
  usePermissionStore(pinia).applyCurrent(permissions)
  view = mount(Panel, { attachTo: document.body, props:{visiblePools:raw.request.poolIds},
    global: { plugins:[pinia,createI18n({legacy:false,locale:'zh-CN'})] } })
  await flushPromises()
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

beforeEach(async () => {
  vi.stubGlobal('crypto',webcrypto)
  sessionStorage.clear()
  localStorage.clear()
  vi.resetAllMocks()
  applyProfile({ userName:'worker-a',menus:[] })
  vi.stubGlobal('navigator',{locks:{request:(_name:string,_options:unknown,run:(lock:object) => unknown) => run({})}})
  api.scope.mockImplementation(async (reportId?: string) => ({...owner,reportId:reportId ?? null,digest:reportId ? raw.digest : null}))
  await render()
})
afterEach(() => { view.unmount(); vi.unstubAllGlobals(); sessionStorage.clear(); localStorage.clear() })

describe('固定库存报表的真实序列化样本', () => {
  it('WP1045 核对服务端分析样本及来源，显示月结和缺证原因', async () => {
    const original = await unpack(warehouse)
    const id = warehouse.data.operationId.toUpperCase()
    expect(validPage(original,id)).toBe(true)
    const snapshot = warehouse.data
    expect(snapshot.analysis.months[0]?.returns).toBe('100.00000000')
    const inbound = snapshot.evidence.find(e => e.position === 'LOCATION' && e.kind === 'MOVEMENT')
    expect(inbound).toMatchObject({owner:'WMS-IN-01',occurrence:{producer:'WMS-IN-01',kind:'RECEIPT',sourceKind:'RMA_RECEIPT'}})
    const inboundIndex = snapshot.evidence.indexOf(inbound!)
    for (const field of ['schema','kind','mode','producer','occurrenceDigest','effectDigest','sourceKind']) {
      for (const value of [undefined,null,'']) {
        const invalid = structuredClone(snapshot) as unknown as ReportPage
        const occurrence = invalid.evidence[inboundIndex]!.occurrence!
        if (value === undefined) Reflect.deleteProperty(occurrence,field)
        else Reflect.set(occurrence,field,value)
        expect(validPage(invalid,id)).toBe(false)
      }
    }
    for (const patch of [{sourceKind:'OTHER'},{producer:'OTHER'},{kind:'SHIP'}]) {
      const invalid = structuredClone(snapshot) as unknown as ReportPage
      Object.assign(invalid.evidence[inboundIndex]!.occurrence!,patch)
      expect(validPage(invalid,id)).toBe(false)
    }
    const wrongOwner = structuredClone(snapshot)
    wrongOwner.evidence[inboundIndex]!.owner = 'WMS-STOCK-01'
    expect(validPage(wrongOwner,id)).toBe(false)
    for (const field of ['sourceCut','sourceDigest','algorithm','period','idleDays','bridge','ranges','months','abc']) {
      const altered = structuredClone(snapshot)
      Reflect.deleteProperty(altered.analysis,field)
      expect(validPage(altered,id)).toBe(false)
    }
    const changed = structuredClone(snapshot)
    changed.analysis.sourceCut = raw.operationId
    expect(validPage(changed,id)).toBe(false)
    api.read.mockResolvedValueOnce(warehouse)
    await view.get('[data-test=lookup]').setValue(id)
    await view.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(() => expect(view.find('[data-test=analysis]').exists()).toBe(true))
    const cells = view.get('[data-test=analysis] table tbody tr').findAll('td')
    expect(cells[3]!.text()).toBe('100.00000000')
    expect(cells[4]!.text()).toBe('100.00000000')
    expect(view.text()).toContain('END_CUMULATIVE_LE_V1')
    expect(view.text()).toContain('原始库龄与呆滞')
    expect(view.text()).toContain('没有完整且有权读取的桥接事件切点')
    await view.get('[data-test=definition]').setValue('WAREHOUSE_ANALYTICS/2')
    expect(view.find('[data-test=analysis]').exists()).toBe(false)
  })
  it('WP1045 退货来源不明只影响其中退货列', async () => {
    const page = structuredClone(warehouse.data) as unknown as ReportPage
    const reason = 'RETURN_SOURCE_UNKNOWN'
    const month = page.analysis!.months[0]!
    month.returns = null
    month.reason = reason
    page.reasons.push(reason)
    page.analysis!.reasons.push(reason)
    for (const leg of page.evidence) delete leg.occurrence
    expect(validPage(page,page.operationId)).toBe(true)
    for (const patch of [{returns:'0.00000000'},{inbound:null},{closing:null}]) {
      const invalid = structuredClone(page)
      Object.assign(invalid.analysis!.months[0]!,patch)
      expect(validPage(invalid,page.operationId)).toBe(false)
    }
    api.read.mockResolvedValueOnce(receipt(page))
    await view.get('[data-test=lookup]').setValue(page.operationId)
    await view.findAll('form')[1]!.trigger('submit')
    await vi.waitFor(() => expect(view.find('[data-test=analysis]').exists()).toBe(true))
    const cells = view.get('[data-test=analysis] table tbody tr').findAll('td')
    expect(cells[3]!.text()).toBe('100.00000000')
    expect(cells[4]!.text()).toBe('未知')
    expect(cells[8]!.text()).toBe('100.00000000')
    expect(cells[9]!.text()).toBe('入库来源未确认，无法确定退货数量')
  })
  it.each(leaves(warehouse.data.analysis).map(path => ({ field:path.join('.'),path })))('WP1045 分析叶子改动不得通过 $field', async ({path}) => {
    const altered = structuredClone(warehouse)
    let parent: any = altered.data.analysis
    for (const key of path.slice(0,-1)) parent = parent[key]
    const field = path.at(-1)!
    parent[field] = parent[field] === null ? 'changed' : null
    expect(await unpack(altered)).toBeNull()
  })
  it('WP1045 分析定义随原编号保存，刷新后只查原号，不能用旧快照冒充指标', async () => {
    const pending = deferred()
    api.submit.mockReturnValueOnce(pending.promise)
    await view.get('[data-test=definition]').setValue('WAREHOUSE_ANALYTICS/2')
    await submit()
    expect(api.submit).toHaveBeenCalledOnce()
    const operation = JSON.parse(storedRecord()!).operation
    expect(operation.body.definition).toBe('WAREHOUSE_ANALYTICS/2')
    expect(validPage(raw,raw.operationId,{...raw.request,definition:operation.body.definition})).toBe(false)
    view.unmount()
    await render()
    api.read.mockResolvedValueOnce(sample)
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(api.read.mock.calls[0]).toContain(operation.id)
    expect(api.submit).toHaveBeenCalledOnce()
    expect(storedRecord()).toContain(operation.id)
    expect(view.find('[data-test=snapshot]').exists()).toBe(false)
  })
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
      expect(JSON.parse(storedRecord()!).operation).toEqual({resource:'reports',id,body})
      return old.promise
    })
    await submit()
    const original = JSON.parse(storedRecord()!)
    view.unmount()
    await render()
    expect(view.find('[data-test=create]').exists()).toBe(false)
    api.read.mockResolvedValueOnce(sample)
    await view.get('[data-test=recover]').trigger('click')
    await vi.waitFor(() => expect(view.text()).toContain('结果未明'))
    expect(api.read).toHaveBeenCalledWith('reports',original.operation.id)
    old.resolve(sample)
    await flushPromises()
    expect(api.submit).toHaveBeenCalledTimes(1)
    expect(storedRecord()).not.toBeNull()
    expect(view.find('[data-test=snapshot]').exists()).toBe(false)
  })
  it('确认回滚可原键同体重试，暂时拒绝保留原键',async () => {
    api.submit.mockRejectedValueOnce(rejection(503,'TECHNICAL_RETRY'))
      .mockRejectedValueOnce(rejection(409,'LOCK_BUSY'))
    await submit()
    expect(view.text()).toContain('原键同体重试')
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(api.submit.mock.calls[0]).toEqual(api.submit.mock.calls[1])
    expect(view.text()).toContain('查回原结果')
    expect(storedRecord()).not.toBeNull()
  })
  it('根据服务端已登记状态继续，不用新编号',async () => {
    api.submit.mockRejectedValueOnce(new Error('断线'))
    await submit()
    const original = JSON.parse(storedRecord()!)
    api.read.mockResolvedValueOnce({code:202,message:'REPORT_BUILDING'})
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('继续原请求')
    api.resume.mockResolvedValueOnce({code:0,data:{}})
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(api.resume).toHaveBeenCalledWith('reports',original.operation.id)
    expect(api.submit).toHaveBeenCalledTimes(1)
    expect(storedRecord()).not.toBeNull()
  })
  it('本人重新登录后保留原号，拒绝旧代次的迟到结果',async () => {
    const old = deferred()
    api.submit.mockReturnValueOnce(old.promise)
    await submit()
    localStorage.setItem(AUTH_EPOCH,crypto.randomUUID())
    window.dispatchEvent(new Event(AUTH_EVENT))
    old.resolve(sample)
    await flushPromises()
    expect(storedRecord()).not.toBeNull()
    expect(view.find('[data-test=snapshot]').exists()).toBe(false)
    expect(view.get('[data-test=recover]').text()).toBe('查回原结果')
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

function rejection(status: number, message: string) {
  return { response:{status,data:{code:status,message},headers:{'cache-control':'no-store, no-cache'}} }
}
function receipt(data: object) {
  const json = JSON.stringify(data, (_k, v) => v && typeof v === 'object' && !Array.isArray(v)
    ? Object.fromEntries(Object.keys(v).sort().map(k => [k,v[k]])) : v)
  return { code:0,data,proof:createHash('sha256').update('WMS-ANALYTICS-RESPONSE/1\0'+json).digest('hex') }
}
function pendingOperation(): Pending { return JSON.parse(storedRecord()!).operation }
async function lookupReport() {
  api.read.mockResolvedValueOnce(sample)
  await view.get('[data-test=lookup]').setValue(raw.operationId)
  await view.findAll('form').at(-1)!.trigger('submit')
  await vi.waitFor(() => expect(view.find('[data-test=snapshot]').exists()).toBe(true))
}
async function send(resource: Pending['resource']) {
  if (resource === 'reports') return submit()
  await lookupReport()
  await view.get('[data-test=csv]').trigger('click')
  await flushPromises()
}
async function resolveOperation(op: Pending, state: string) {
  api.resolve.mockResolvedValueOnce(receipt({resource:op.resource,operationId:op.id.toUpperCase(),body:op.body,state}))
  await view.get('[data-test=resolve]').trigger('click')
  await vi.waitFor(() => expect(view.text()).toContain(state === 'REGISTERED' ? '已登记' : '未登记'))
  expect(api.resolve).toHaveBeenLastCalledWith(op.resource,op.id,op.body)
}

function decision(op: Pending, state: string, reason?: string) {
  return receipt({ resource:op.resource, operationId:op.id.toUpperCase(), body:op.body, state, ...(reason && {reason}) })
}

describe('二轮原编号', () => {
  async function restated(when: string) {
    const ctx = raw.request.context!
    await view.get('[data-test=mode]').setValue('RESTATED')
    await view.get('[data-test=pools]').setValue(raw.request.poolIds.join(','))
    await view.get('[data-test=when]').setValue(when)
    await view.get('[data-test=cut]').setValue(ctx.cutId)
    api.context.mockResolvedValueOnce(receipt(ctx))
    await view.findAll('button').find(b => b.text() === '核对用途')!.trigger('click')
    await vi.waitFor(() => expect(view.text()).toContain('已核实'))
  }
  it('更正后重算误填将来时间，发送前提示并保留原编辑框', async () => {
    await restated('2099-01-02T00:00:00.001')
    await view.get('form').trigger('submit')
    await flushPromises()
    expect(api.submit).not.toHaveBeenCalled()
    expect(view.text()).toContain('请选择更早的时间')
    expect(view.find('[data-test=when]').exists()).toBe(true)
    expect(storedRecord()).toBeNull()
  })
  it.each(['选入本页','手填池号','切换口径'])('导出确认未登记后%s，再次导出原快照原格式仍用原号', async change => {
    api.submit.mockRejectedValueOnce(rejection(503,'TECHNICAL_RETRY'))
    await send('exports')
    const op = pendingOperation()
    await resolveOperation(op,'NOT_REGISTERED')
    if (change === '选入本页') await view.get('header button').trigger('click')
    if (change === '手填池号') await view.get('[data-test=pools]').setValue(crypto.randomUUID())
    if (change === '切换口径') await view.get('[data-test=mode]').setValue('RESTATED')
    expect.soft(storedRecord()).not.toBeNull()
    api.submit.mockRejectedValueOnce(new Error('断线'))
    await send('exports')
    expect(api.submit.mock.calls[1]).toEqual(api.submit.mock.calls[0])
    expect(pendingOperation()).toEqual(op)
  })
  for (const via of ['submit','read','resume','resolve'] as const) {
    it.each(['REPORT_TIME_OUTSIDE_CUT','REPORT_LIMIT','METRIC_OVERFLOW','INCONSISTENT_CUT'])(
      via + ' 核实已登记且必然拒绝 %s，原稿不换号，更正后另起',async reason => {
        await restated('2025-01-01T00:00:00.001')
        api.submit.mockImplementationOnce(async (resource,id,body) => {
          if (via !== 'submit') throw new Error('断线')
          return decision({resource,id,body},'REJECTED',reason)
        })
        await view.get('form').trigger('submit')
        await flushPromises()
        const op = pendingOperation()
        const refused = decision(op,'REJECTED',reason)
        if (via === 'resume') {
          await resolveOperation(op,'REGISTERED')
          api.read.mockResolvedValueOnce({code:202,message:'REPORT_BUILDING'})
          await view.get('[data-test=recover]').trigger('click')
          await flushPromises()
        }
        if (via !== 'submit') {
          api[via].mockResolvedValueOnce(refused)
          await view.get(via === 'resolve' ? '[data-test=resolve]' : '[data-test=recover]').trigger('click')
        }
        await vi.waitFor(() => expect(view.find('[data-test=when]').exists()).toBe(true))
        expect(view.text()).toContain('已登记')
        expect(view.text()).toContain('确定拒绝')
        expect(pendingOperation()).toEqual(op)
        api.read.mockResolvedValueOnce(refused)
        await view.get('form').trigger('submit')
        await vi.waitFor(() => expect(view.find('[role=status]').exists()).toBe(false))
        expect(api.submit).toHaveBeenCalledTimes(1)
        expect(api.read).toHaveBeenLastCalledWith('reports',op.id)
        view.unmount()
        await render()
        expect(pendingOperation()).toEqual(op)
        api.read.mockResolvedValueOnce(refused)
        await view.get('[data-test=recover]').trigger('click')
        await vi.waitFor(() => expect(view.find('[data-test=when]').exists()).toBe(true))
        await view.get('[data-test=when]').setValue('2024-12-31T12:00:00.001')
        api.resolve.mockResolvedValueOnce(refused)
        api.submit.mockRejectedValueOnce(new Error('断线'))
        await view.get('form').trigger('submit')
        await vi.waitFor(() => expect(api.submit).toHaveBeenCalledTimes(2))
        expect(pendingOperation().id).not.toBe(op.id)
        expect(pendingOperation().body).toMatchObject({asOf:'2024-12-31T12:00:00.001Z',context:raw.request.context})
      })
  }
})

describe('二轮核对与换号', () => {
  for (const resource of ['reports','exports'] as const) {
    for (const retry of [false,true]) {
      it.each([
        [0,'断线'],[400,'REPORT_QUERY_INVALID'],[404,'REPORT_NOT_FOUND'],[403,'ACTION_FORBIDDEN'],
        [409,'REPORT_INPUT_CONFLICT'],[409,'REPORT_DEFINITION_CHANGED'],[409,'LOCK_BUSY'],[409,'REPORT_TIME_OUTSIDE_CUT'],
        [409,'INCONSISTENT_CUT'],[409,'REPORT_EXPORT_EXPIRED'],[422,'REPORT_LIMIT'],[422,'METRIC_OVERFLOW'],
        [503,'REPORT_SOURCE_INCOMPLETE'],[503,'REPORT_REGISTERED_RETRY'],[503,'REPORT_OUTCOME_UNKNOWN'],[503,'TECHNICAL_RETRY'],
      ] as const)(resource + (retry ? ' 未决后重试' : ' 首发') + ' %i %s 不凭错误码换号', async (status,code) => {
        const failure = status ? rejection(status,code) : new Error('断线')
        api.submit.mockRejectedValueOnce(retry ? new Error('断线') : failure)
        await send(resource)
        const op = pendingOperation()
        if (retry) {
          await resolveOperation(op,'NOT_REGISTERED')
          view.unmount()
          await render()
          api.submit.mockRejectedValueOnce(failure)
          await view.get('[data-test=recover]').trigger('click')
          await flushPromises()
          expect(api.submit.mock.calls[1]).toEqual(api.submit.mock.calls[0])
        }
        expect(pendingOperation()).toEqual(op)
        expect(view.find('[data-test=lookup]').exists()).toBe(true)
        expect(view.get('[data-test=recover]').text()).toBe(code === 'TECHNICAL_RETRY' ? '原键同体重试' : '查回原结果')
        expect(view.find('[data-test=resolve]').exists()).toBe(code !== 'REPORT_REGISTERED_RETRY')
        if (code === 'REPORT_INPUT_CONFLICT') {
          api.resolve.mockRejectedValueOnce(failure)
          await view.get('[data-test=resolve]').trigger('click')
          await flushPromises()
          expect(storedRecord()).toBeNull()
        }
      })
    }
    it.each(['REGISTERED','断线','404','错正文','迟到','换身份'])(
      resource + ' 真正改稿时重新核对旧号，%s 不能直接发新号', async scenario => {
        api.submit.mockRejectedValueOnce(new Error('断线'))
        await send(resource)
        const op = pendingOperation()
        await resolveOperation(op,'NOT_REGISTERED')
        if (resource === 'reports') await view.get('[data-test=pools]').setValue(crypto.randomUUID())
        const late = deferred()
        if (scenario === '断线') api.retire.mockRejectedValueOnce(new Error('断线'))
        else if (scenario === '404') api.retire.mockRejectedValueOnce(rejection(404,'REPORT_NOT_FOUND'))
        else if (scenario === '错正文') api.retire.mockResolvedValueOnce(receipt({operationId:op.id,resource,body:{},state:'RETIRED'}))
        else if (scenario === 'REGISTERED') api.retire.mockResolvedValueOnce(decision(op,'REGISTERED'))
        else api.retire.mockReturnValueOnce(late.promise)
        if (resource === 'reports') await view.get('form').trigger('submit')
        else await view.get('[data-test=json]').trigger('click')
        await vi.waitFor(() => expect(api.retire).toHaveBeenCalledWith(resource,op.id,op.body))
        expect(pendingOperation()).toEqual(op)
        if (scenario === '迟到') await view.get('[data-test=lookup]').setValue(crypto.randomUUID())
        if (scenario === '换身份') {
          localStorage.setItem(AUTH_EPOCH,crypto.randomUUID())
          window.dispatchEvent(new Event(AUTH_EVENT))
        }
        late.resolve(decision(op,'RETIRED'))
        await vi.waitFor(() => expect(view.find('[role=status]').exists()).toBe(false))
        expect(api.submit).toHaveBeenCalledTimes(1)
        if (scenario !== '换身份') {
          expect(pendingOperation()).toEqual(op)
          expect(view.get('[data-test=recover]').text()).toBe('查回原结果')
        } else {
          expect(view.text()).toContain(op.id)
          expect(view.get('[data-test=recover]').text()).toBe('查回原结果')
        }
      })
    it.each(['NOT_REGISTERED','REJECTED_BEFORE_REGISTRATION'])(
      resource + ' %s 后换条件，关闭原号回包丢失只能按原号核对',async state => {
        api.submit.mockRejectedValueOnce(new Error('断线'))
        await send(resource)
        const op = pendingOperation()
        api.resolve.mockResolvedValueOnce(decision(op,state,state === 'NOT_REGISTERED' ? undefined : 'REPORT_NOT_FOUND'))
        await view.get('[data-test=resolve]').trigger('click')
        await vi.waitFor(() => expect(view.find('[data-test=create]').exists()).toBe(true))
        api.retire.mockReturnValueOnce(deferred().promise)
        if (resource === 'reports') {
          await view.get('[data-test=pools]').setValue(crypto.randomUUID())
          await view.get('form').trigger('submit')
        } else await view.get('[data-test=json]').trigger('click')
        await vi.waitFor(() => expect(api.retire).toHaveBeenCalledTimes(1))
        view.unmount()
        await render()
        expect(pendingOperation()).toEqual(op)
        expect(view.get('[data-test=recover]').text()).toBe('查回原结果')
        api.resolve.mockResolvedValueOnce(decision(op,'RETIRED'))
        await view.get('[data-test=resolve]').trigger('click')
        await vi.waitFor(() => expect(storedRecord()).toBeNull())
        expect(api.submit).toHaveBeenCalledTimes(1)
      })
  }
})

describe('二轮原件及跨操作恢复', () => {
  it.each(['reports','exports'] as const)('%s 核对异体冲突缺 no-store 或状态不符时保号',async resource => {
    api.submit.mockRejectedValueOnce(new Error('断线'))
    await send(resource)
    const op = pendingOperation()
    const conflict = rejection(409,'REPORT_INPUT_CONFLICT').response
    for (const response of [{...conflict,headers:{}},{...conflict,status:422},{...conflict,headers:{'cache-control':'public'}}]) {
      api.resolve.mockRejectedValueOnce({response})
      await view.get('[data-test=resolve]').trigger('click')
      await flushPromises()
      expect(pendingOperation()).toEqual(op)
      expect(view.find('[data-test=create]').exists()).toBe(false)
    }
  })
  it.each(['reports','exports'] as const)('%s 错号、错条件、缺原因、暂时原因和伪造终态都不解锁',async resource => {
    api.submit.mockRejectedValueOnce(new Error('断线'))
    await send(resource)
    const op = pendingOperation()
    const data = {resource,body:op.body,operationId:op.id,state:'REJECTED',reason:'REPORT_LIMIT'}
    for (const changed of [{...data,operationId:crypto.randomUUID()},{...data,body:{}},{...data,reason:null},
      {...data,reason:''},{...data,reason:'LOCK_BUSY'},{...data,reason:'REPORT_TIME_OUTSIDE_CUT'},
      ...(resource === 'exports' ? [data] : [])]) {
      api.read.mockResolvedValueOnce(receipt(changed))
      await view.get('[data-test=recover]').trigger('click')
      await vi.waitFor(() => expect(view.find('[role=status]').exists()).toBe(false))
      expect(pendingOperation()).toEqual(op)
      expect(view.find('[data-test=create]').exists()).toBe(false)
    }
  })
  it.each([false,true])('另建报表并核对未登记，刷新 %s 后回到原导出同号同体',async remount => {
    api.submit.mockRejectedValue(new Error('断线'))
    await send('exports')
    const file = pendingOperation()
    await resolveOperation(file,'NOT_REGISTERED')
    await submit()
    const report = pendingOperation()
    expect(report.resource).toBe('reports')
    await resolveOperation(report,'NOT_REGISTERED')
    if (remount) { view.unmount(); await render() }
    await send('exports')
    expect(api.submit.mock.calls[2]).toEqual(api.submit.mock.calls[0])
    expect(pendingOperation()).toEqual(file)
    expect(api.retire).not.toHaveBeenCalled()
  })
  it.each([true,false])('换到另一快照后是否切回 %s，在提交时才决定导出号',async back => {
    api.submit.mockRejectedValue(new Error('断线'))
    await send('exports')
    const op = pendingOperation()
    await resolveOperation(op,'NOT_REGISTERED')
    const next = crypto.randomUUID()
    api.read.mockResolvedValueOnce(receipt({...raw,operationId:next}))
    await view.get('[data-test=lookup]').setValue(next)
    await view.findAll('form').at(-1)!.trigger('submit')
    await vi.waitFor(() => expect(view.find('[data-test=snapshot]').exists()).toBe(true))
    expect(pendingOperation()).toEqual(op)
    if (back) await lookupReport()
    api.retire.mockResolvedValueOnce(decision(op,'RETIRED'))
    await view.get('[data-test=csv]').trigger('click')
    await vi.waitFor(() => expect(api.submit).toHaveBeenCalledTimes(2))
    expect(api.retire).toHaveBeenCalledTimes(back ? 0 : 1)
    expect(pendingOperation().id === op.id).toBe(back)
    expect(pendingOperation().body).toEqual({reportId:back ? raw.operationId : next,format:'CSV'})
  })
  it.each(['断线','过期','错原因','撤权'])('已登记且必然拒绝后提交更正，复核%s不换号',async status => {
    const op: Pending = {resource:'reports',id:raw.operationId,body:raw.request}
    api.read.mockResolvedValueOnce(decision(op,'REJECTED','REPORT_LIMIT'))
    await view.get('[data-test=lookup]').setValue(op.id)
    await view.findAll('form').at(-1)!.trigger('submit')
    await vi.waitFor(() => expect(view.text()).toContain('确定拒绝'))
    await view.get('[data-test=cut]').setValue('')
    await view.get('[data-test=pools]').setValue(crypto.randomUUID())
    if (status === '断线') api.resolve.mockRejectedValueOnce(new Error('断线'))
    if (status === '过期') api.resolve.mockResolvedValueOnce(decision(op,'NOT_REGISTERED'))
    if (status === '错原因') api.resolve.mockResolvedValueOnce(decision(op,'REJECTED','LOCK_BUSY'))
    if (status === '撤权') api.resolve.mockRejectedValueOnce(rejection(404,'REPORT_NOT_FOUND'))
    await view.get('form').trigger('submit')
    await vi.waitFor(() => expect(view.find('[role=status]').exists()).toBe(false))
    expect(api.resolve).toHaveBeenCalledWith(op.resource,op.id,op.body)
    expect(api.retire).not.toHaveBeenCalled()
    expect(api.submit).not.toHaveBeenCalled()
    expect(pendingOperation()).toEqual(op)
  })
})

describe('二轮关窗与原始时间', () => {
  it.each(['reports','exports'] as const)('%s 发送在途关窗后仍只能查回，不能另发', async resource => {
    api.submit.mockReturnValueOnce(deferred().promise)
    await send(resource)
    const op = pendingOperation()
    view.unmount()
    sessionStorage.clear()
    await render()
    expect(view.find('[data-test=create]').exists()).toBe(false)
    expect(pendingOperation()).toEqual(op)
    expect(JSON.parse(storedRecord()!).sent).toBe(true)
    expect(view.get('[data-test=recover]').text()).toBe('查回原结果')
    expect(api.submit).toHaveBeenCalledTimes(1)
    await resolveOperation(op,'NOT_REGISTERED')
    api.submit.mockRejectedValueOnce(rejection(404,'REPORT_NOT_FOUND'))
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(api.submit.mock.calls[1]).toEqual(api.submit.mock.calls[0])
    expect(pendingOperation()).toEqual(op)
  })
  it('独立查回微秒截止的历史拒绝，原条件未改时只查原号', async () => {
    const op: Pending = {resource:'reports',id:raw.operationId,
      body:{...raw.request,mode:'RESTATED',asOf:'2025-06-03T15:05:40.123456+00:00'}}
    api.read.mockResolvedValue(decision(op,'REJECTED','REPORT_TIME_OUTSIDE_CUT'))
    await view.get('[data-test=lookup]').setValue(op.id)
    await view.findAll('form').at(-1)!.trigger('submit')
    await vi.waitFor(() => expect(view.text()).toContain('确定拒绝'))
    await view.get('form').trigger('submit')
    await vi.waitFor(() => expect(view.find('[role=status]').exists()).toBe(false))
    expect(api.read).toHaveBeenCalledTimes(2)
    expect(api.resolve).not.toHaveBeenCalled()
    expect(api.submit).not.toHaveBeenCalled()
    expect(pendingOperation()).toEqual(op)
  })
})

describe('返工核对', () => {
  it.each([...registrations,...decisions])('登记原件 $data.resource $data.state 的完整回显及逐字段改动 %#', async response => {
    const data = response.data
    const op = {resource:data.resource,id:data.operationId,body:data.body,digest:raw.digest,count:raw.totalRows} as Pending
    expect(validRegistration(await unpack(response),op)).toBe(true)
    for (const path of leaves(data)) {
      const altered = structuredClone(response)
      let parent: any = altered.data
      for (const part of path.slice(0,-1)) parent = parent[part]
      const field = path.at(-1)!
      parent[field] = parent[field] === null ? 'changed' : null
      expect(await unpack(altered),path.join('.')).toBeNull()
      expect(validRegistration(altered.data,op),path.join('.')).toBe(false)
    }
  })
  it('选入本页后修改库存池，丢弃在途原报表', async () => {
    const delayed = deferred()
    api.read.mockReturnValueOnce(delayed.promise)
    await view.get('header button').trigger('click')
    expect((view.get('[data-test=pools]').element as HTMLInputElement).value).toBe(raw.request.poolIds.join(', '))
    await view.get('[data-test=lookup]').setValue(raw.operationId)
    await view.findAll('form')[1]!.trigger('submit')
    await view.get('[data-test=pools]').setValue(crypto.randomUUID())
    delayed.resolve(sample)
    await flushPromises()
    expect(view.find('[data-test=snapshot]').exists()).toBe(false)
    expect(api.submit).not.toHaveBeenCalled()
  })
  it('错池的两次 404 和重挂不清号，能独立打开原快照，核对未登记后才能纠正', async () => {
    const wrong = crypto.randomUUID()
    api.submit.mockRejectedValueOnce(rejection(404,'REPORT_NOT_FOUND'))
    api.read.mockRejectedValue(rejection(404,'REPORT_NOT_FOUND'))
    await view.get('[data-test=pools]').setValue(wrong)
    await view.get('form').trigger('submit')
    await flushPromises()
    const op = pendingOperation()
    expect(view.text()).toContain('找不到当前可读的记录')
    for (let i=0;i<2;i++) {
      await view.get('[data-test=recover]').trigger('click')
      await flushPromises()
      view.unmount()
      await render()
      expect(pendingOperation()).toEqual(op)
      expect(view.find('[data-test=pools]').exists()).toBe(false)
    }
    expect(api.read.mock.calls.every(call => call[1] === op.id)).toBe(true)
    await lookupReport()
    expect(pendingOperation()).toEqual(op)
    await resolveOperation(op,'NOT_REGISTERED')
    expect((view.get('[data-test=pools]').element as HTMLInputElement).value).toBe(wrong)
    await view.get('header button').trigger('click')
    expect(pendingOperation()).toEqual(op)
    expect(api.retire).not.toHaveBeenCalled()
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
  for (const resource of ['reports','exports'] as const) {
    it.each([
      [0,'断线'],[400,'REPORT_QUERY_INVALID'],[404,'REPORT_NOT_FOUND'],[403,'ACTION_FORBIDDEN'],
      [409,'LOCK_BUSY'],[409,'REPORT_DEFINITION_CHANGED'],[422,'REPORT_LIMIT'],
      [503,'AUTHORITY_FENCE_UNAVAILABLE'],[503,'REPORT_OUTCOME_UNKNOWN'],[503,'TECHNICAL_RETRY'],
    ] as const)(resource + ' 未获登记答复 %i %s，保留原号直至确认未登记，原样重试同号同体',async (status,code) => {
      api.submit.mockRejectedValueOnce(status ? rejection(status,code) : new Error(code))
      await send(resource)
      const op = pendingOperation()
      expect(view.text()).toContain(code === 'TECHNICAL_RETRY' ? '原键同体重试' : '查回原结果')
      expect(view.find('[data-test=lookup]').exists()).toBe(true)
      expect(view.find('[data-test=create]').exists()).toBe(false)
      await resolveOperation(op,'NOT_REGISTERED')
      expect(pendingOperation()).toEqual(op)
      api.submit.mockRejectedValueOnce(new Error('断线'))
      await view.get('[data-test=recover]').trigger('click')
      await flushPromises()
      expect(api.submit.mock.calls[1]).toEqual(api.submit.mock.calls[0])
      expect(view.text()).toContain('查回原结果')
      expect(pendingOperation()).toEqual(op)
    })
    it.each([[503,'REPORT_REGISTERED_RETRY'],[503,'TECHNICAL_RETRY'],[404,'REPORT_NOT_FOUND'],[409,'LOCK_BUSY'],
      [422,'METRIC_OVERFLOW'],[0,'断线']] as const)(resource + ' 已登记续办后 %i %s 仅查原号',async (status,code) => {
      api.submit.mockRejectedValueOnce(new Error('断线'))
      await send(resource)
      const op = pendingOperation()
      await resolveOperation(op,'REGISTERED')
      api.read.mockResolvedValueOnce({code:202,message:'REPORT_BUILDING'})
      await view.get('[data-test=recover]').trigger('click')
      await flushPromises()
      api.resume.mockRejectedValueOnce(status ? rejection(status,code) : new Error(code))
      await view.get('[data-test=recover]').trigger('click')
      await flushPromises()
      expect(api.resume).toHaveBeenCalledWith(resource,op.id)
      expect(pendingOperation()).toEqual(op)
      expect(view.text()).toContain('查回原结果')
      expect(view.find('[data-test=resolve]').exists()).toBe(false)
      expect(view.find('[data-test=lookup]').exists()).toBe(true)
      expect(api.submit).toHaveBeenCalledTimes(1)
    })
    it(resource + ' 首次发布回滚保留登记，不能按未登记改稿',async () => {
      api.submit.mockRejectedValueOnce(rejection(503,'REPORT_REGISTERED_RETRY'))
      await send(resource)
      expect(view.text()).toContain('查回原结果')
      expect(view.find('[data-test=resolve]').exists()).toBe(false)
      expect(pendingOperation().resource).toBe(resource)
    })
    it(resource + ' 确认回滚后可以修改，条件真正改变时才作废原号', async () => {
      api.submit.mockRejectedValueOnce(rejection(503,'TECHNICAL_RETRY'))
      await send(resource)
      const op = pendingOperation()
      expect(view.text()).toContain('原键同体重试')
      expect(view.get('[data-test=resolve]').text()).toContain('修改')
      await resolveOperation(op,'NOT_REGISTERED')
      api.retire.mockResolvedValueOnce(decision(op,'RETIRED'))
      if (op.resource === 'reports') {
        await view.get('[data-test=pools]').setValue(op.body.poolIds.join(', ').toUpperCase())
        expect(pendingOperation()).toEqual(op)
        await view.get('[data-test=pools]').setValue(crypto.randomUUID())
        expect(pendingOperation()).toEqual(op)
        await view.get('form').trigger('submit')
      } else {
        await view.get('[data-test=json]').trigger('click')
      }
      await vi.waitFor(() => expect(api.submit).toHaveBeenCalledTimes(2))
      expect(api.retire).toHaveBeenCalledWith(op.resource,op.id,op.body)
      expect(api.submit.mock.calls[1]![1]).not.toBe(op.id)
      expect(api.submit.mock.calls[1]![2]).not.toEqual(op.body)
    })
  }
  it.each(['reports','exports'] as const)('%s 核对失权、断线、原文不符或迟到都不放开改稿', async resource => {
    api.submit.mockRejectedValueOnce(new Error('断线'))
    await send(resource)
    const op = pendingOperation()
    const data = { operationId:op.id,resource,body:op.body,state:'NOT_REGISTERED' }
    for (const invalid of [{...data,operationId:crypto.randomUUID()},{...data,body:{}},{...data,state:''},
      {...data,resource:'wrong'},{...data,body:{...op.body,extra:true}}]) {
      api.resolve.mockResolvedValueOnce(receipt(invalid))
      await view.get('[data-test=resolve]').trigger('click')
      await vi.waitFor(() => expect(view.find('[role=status]').exists()).toBe(false))
      expect(pendingOperation()).toEqual(op)
      expect(view.find('[data-test=create]').exists()).toBe(false)
    }
    for (const error of [rejection(404,'REPORT_NOT_FOUND'),rejection(503,'TECHNICAL_RETRY'),new Error('断线')]) {
      api.resolve.mockRejectedValueOnce(error)
      await view.get('[data-test=resolve]').trigger('click')
      await flushPromises()
      expect(pendingOperation()).toEqual(op)
      expect(view.text()).toContain('查回原结果')
    }
    const delayed = deferred()
    api.resolve.mockReturnValueOnce(delayed.promise)
    await view.get('[data-test=resolve]').trigger('click')
    await view.get('[data-test=lookup]').setValue(crypto.randomUUID())
    delayed.resolve(receipt(data))
    await flushPromises()
    expect(pendingOperation()).toEqual(op)
    expect(view.find('[data-test=create]').exists()).toBe(false)
  })
  it.each(['reports','exports'] as const)('%s 明确异体冲突不重发，暂时冲突仍可查回',async resource => {
    api.submit.mockRejectedValueOnce(rejection(409,'REPORT_INPUT_CONFLICT'))
    await send(resource)
    expect(view.text()).toContain('此编号已绑定其他条件')
    expect(pendingOperation().resource).toBe(resource)
    api.resolve.mockRejectedValueOnce(rejection(409,'REPORT_INPUT_CONFLICT'))
    await view.get('[data-test=resolve]').trigger('click')
    await flushPromises()
    expect(storedRecord()).toBeNull()
    expect(view.find('[data-test=create]').exists()).toBe(true)
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
  it.each(['reports','exports'] as const)('%s 已确认未登记时刷新仍能按同一键同体重试',async resource => {
    api.submit.mockRejectedValueOnce(new Error('断线'))
    await send(resource)
    const op = pendingOperation()
    await resolveOperation(op,'NOT_REGISTERED')
    view.unmount()
    await render()
    expect(pendingOperation()).toEqual(op)
    await view.get('[data-test=recover]').trigger('click')
    await flushPromises()
    expect(api.submit.mock.calls[1]).toEqual(api.submit.mock.calls[0])
  })
  it.each(['reports','exports'] as const)('登记原件 %s 在途刷新和权限往返，完整回执才能清号', async resource => {
    const delayed = deferred()
    api.submit.mockReturnValueOnce(delayed.promise)
    if (resource === 'reports') {
      await view.get('header button').trigger('click')
      await view.get('[data-test=cut]').setValue(raw.request.context!.cutId)
      api.context.mockResolvedValueOnce(receipt(raw.request.context!))
      await view.findAll('button').find(b => b.text() === '核对用途')!.trigger('click')
      await vi.waitFor(() => expect(view.text()).toContain('已核实'))
      const id = vi.spyOn(crypto,'randomUUID').mockReturnValueOnce(raw.operationId as ReturnType<typeof crypto.randomUUID>)
      try { await view.get('form').trigger('submit'); await flushPromises() } finally { id.mockRestore() }
    } else await send(resource)
    const op = pendingOperation()
    view.unmount()
    await render()
    const permission = resource === 'exports' ? 'wms-report-center:export' : 'wms-report-center:analytics.evidence'
    usePermissionStore().applyCurrent(permissions.filter(p => p !== permission))
    await flushPromises()
    expect(pendingOperation()).toEqual(op)
    if (resource === 'exports') {
      expect(view.get('[data-test=recover]').attributes('disabled')).toBeDefined()
      expect(view.find('[data-test=lookup]').exists()).toBe(true)
    } else expect(view.find('[data-test=recover]').exists()).toBe(false)
    usePermissionStore().applyCurrent(permissions)
    await flushPromises()
    expect(api.submit).toHaveBeenCalledTimes(1)
    expect(view.text()).toContain('查回原结果')
    const original = op.resource === 'reports' ? sample : receipt({ operationId:op.id,reportId:raw.operationId,
      reportDigest:raw.digest,format:op.body.format,rowCount:raw.totalRows,byteCount:123,sha256:'a'.repeat(64),
      expiresAt:'2026-12-23T00:00:00Z' })
    delayed.resolve(original)
    await flushPromises()
    expect(pendingOperation()).toEqual(op)
    api.read.mockResolvedValueOnce(original)
    await view.get('[data-test=recover]').trigger('click')
    await vi.waitFor(() => expect(storedRecord()).toBeNull())
    expect(api.read).toHaveBeenLastCalledWith(resource,op.id)
    expect(view.find(resource === 'reports' ? '[data-test=snapshot]' : '[data-test=download]').exists()).toBe(true)
  })
  it.each(['reports','exports'] as const)('登记原件 %s 单侧和两侧缺字段都不释放编号', resource => {
    const op: Pending = resource === 'reports' ? {resource,id:raw.operationId,body:raw.request} :
      { resource,id:crypto.randomUUID(),body:{reportId:raw.operationId,format:'CSV'},digest:raw.digest,count:raw.totalRows }
    const data = {resource,operationId:op.id,body:op.body,state:'NOT_REGISTERED'}
    expect(validRegistration(data,op)).toBe(true)
    for (const path of leaves(data)) {
      const changed = structuredClone(data)
      let parent: any = changed
      for (const part of path.slice(0,-1)) parent = parent[part]
      Reflect.deleteProperty(parent,path.at(-1)!)
      expect(validRegistration(changed,op),path.join('.')).toBe(false)
      if (path[0] === 'body') {
        const incomplete = {...op,body:changed.body} as Pending
        expect(validRegistration(changed,incomplete)).toBe(false)
        expect(validRegistration(data,incomplete)).toBe(false)
      }
    }
  })
  it.each(['mode','pools','when','previous','cut'] as const)('恢复历史原稿并改动 %s 期间保号直到提交复核',async field => {
    await view.get('[data-test=mode]').setValue('ORIGINAL_KNOWN')
    await view.get('[data-test=pools]').setValue(raw.request.poolIds.join(','))
    await view.get('[data-test=previous]').setValue(raw.operationId)
    await view.get('[data-test=when]').setValue('2026-01-01T10:02:03.001')
    api.submit.mockRejectedValueOnce(rejection(503,'TECHNICAL_RETRY'))
    await view.get('form').trigger('submit')
    await flushPromises()
    const op = pendingOperation()
    view.unmount()
    await render()
    await resolveOperation(op,'NOT_REGISTERED')
    expect((view.get('[data-test=previous]').element as HTMLInputElement).value).toBe(raw.operationId)
    expect((view.get('[data-test=when]').element as HTMLInputElement).value).toContain('10:02:03.001')
    expect(pendingOperation()).toEqual(op)
    await view.get('[data-test=' + field + ']').setValue(field === 'mode' ? 'CURRENT' :
      field === 'when' ? '2026-01-01T10:03:00' : crypto.randomUUID())
    expect(pendingOperation()).toEqual(op)
    expect(api.retire).not.toHaveBeenCalled()
  })
  async function prepareDownload() {
    await lookupReport()
    api.submit.mockImplementationOnce(async (_resource,id,body) => receipt({ operationId:id,reportId:raw.operationId,
      reportDigest:raw.digest,format:body.format,rowCount:raw.totalRows,byteCount:123,sha256:'a'.repeat(64),
      expiresAt:'2026-12-23T00:00:00Z' }))
    await view.get('[data-test=csv]').trigger('click')
    await vi.waitFor(() => expect(view.text()).toContain('校验并下载'))
  }
  it.each(['切换身份','切换报表','撤销导出'] as const)('下载错误解析期间%s，迟到的过期提示失效',async change => {
    await prepareDownload()
    const delayed = deferred()
    const data = new Blob([],{type:'application/json'})
    const read = vi.fn(() => delayed.promise)
    Object.defineProperty(data,'text',{value:read})
    api.download.mockRejectedValueOnce({response:{status:409,data,headers:{'cache-control':'no-store'}}})
    await view.get('[data-test=download]').trigger('click')
    await vi.waitFor(() => expect(read).toHaveBeenCalledOnce())
    if (change === '切换身份') {
      localStorage.setItem(AUTH_EPOCH,crypto.randomUUID())
      window.dispatchEvent(new Event(AUTH_EVENT))
    } else if (change === '切换报表') await view.get('[data-test=lookup]').setValue(crypto.randomUUID())
    else usePermissionStore().applyCurrent(permissions.filter(p => !p.endsWith(':export')))
    delayed.resolve(JSON.stringify({code:409,message:'REPORT_EXPORT_EXPIRED'}))
    await flushPromises()
    expect(view.text()).not.toContain('文件已过期')
    expect(view.find('[data-test=download]').exists()).toBe(false)
  })
  it.each([[409,409,'REPORT_EXPORT_EXPIRED',true],[404,409,'REPORT_EXPORT_EXPIRED',false],
    [409,400,'REPORT_EXPORT_EXPIRED',false],[409,409,'LOCK_BUSY',false],[409,409,'',false]] as const)(
    '过期下载核对 Blob 和状态 %i %i %s',async (status,code,message,expired) => {
      await prepareDownload()
      const data = new Blob([message ? JSON.stringify({code,message}) : '{'],{type:'application/json'})
      api.download.mockRejectedValueOnce({response:{status,data,headers:{'cache-control':'no-store'}}})
      await view.findAll('button').find(b => b.text() === '校验并下载')!.trigger('click')
      await vi.waitFor(() => expect(view.find('[role=alert]').exists()).toBe(true))
      expect(view.text().includes('文件已过期，请按原快照重新导出')).toBe(expired)
      if (expired) expect(view.get('[data-test=csv]').attributes('disabled')).toBeUndefined()
    })
})
