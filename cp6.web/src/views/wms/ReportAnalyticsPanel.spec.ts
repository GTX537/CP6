import { createHash, webcrypto } from 'node:crypto'
import { createPinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { unpack, validContext, validExport, validInput, validPage, validRegistration, type Pending, type ReportPage } from '@/types/wms/reportAnalytics'
import Panel from './ReportAnalyticsPanel.vue'
import sample from './reportAnalyticsSample.json'
import registrations from './reportAnalyticsRegistrationSamples.json'

const api = vi.hoisted(() => ({ submit: vi.fn(), read: vi.fn(), resolve: vi.fn(), resume: vi.fn(), context: vi.fn(), download: vi.fn() }))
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
    api.submit.mockRejectedValueOnce(rejection(503,'TECHNICAL_RETRY'))
      .mockRejectedValueOnce(rejection(409,'LOCK_BUSY'))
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

function rejection(status: number, message: string) {
  return { response:{status,data:{code:status,message}} }
}
function receipt(data: object) {
  const json = JSON.stringify(data, (_k, v) => v && typeof v === 'object' && !Array.isArray(v)
    ? Object.fromEntries(Object.keys(v).sort().map(k => [k,v[k]])) : v)
  return { code:0,data,proof:createHash('sha256').update('WMS-ANALYTICS-RESPONSE/1\0'+json).digest('hex') }
}
function pendingOperation(): Pending { return JSON.parse(sessionStorage.getItem(stored)!).operation }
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

describe('返工核对', () => {
  it.each(registrations)('登记原件 HTTP $data.resource $data.state 的完整回显及逐字段改动', async response => {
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
      render()
      expect(pendingOperation()).toEqual(op)
      expect(view.find('[data-test=pools]').exists()).toBe(false)
    }
    expect(api.read.mock.calls.every(call => call[1] === op.id)).toBe(true)
    await lookupReport()
    expect(pendingOperation()).toEqual(op)
    await resolveOperation(op,'NOT_REGISTERED')
    expect((view.get('[data-test=pools]').element as HTMLInputElement).value).toBe(wrong)
    await view.get('header button').trigger('click')
    expect(sessionStorage.getItem(stored)).toBeNull()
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
      if (op.resource === 'reports') {
        await view.get('[data-test=pools]').setValue(op.body.poolIds.join(', ').toUpperCase())
        expect(pendingOperation()).toEqual(op)
        await view.get('[data-test=pools]').setValue(crypto.randomUUID())
        expect(sessionStorage.getItem(stored)).toBeNull()
        await view.get('form').trigger('submit')
      } else {
        await view.get('[data-test=json]').trigger('click')
      }
      await flushPromises()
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
    expect(sessionStorage.getItem(stored)).toBeNull()
    expect(view.find('[data-test=create]').exists()).toBe(true)
    expect(api.submit).toHaveBeenCalledTimes(1)
  })
  it.each(['reports','exports'] as const)('%s 已确认未登记时刷新仍能按同一键同体重试',async resource => {
    api.submit.mockRejectedValueOnce(new Error('断线'))
    await send(resource)
    const op = pendingOperation()
    await resolveOperation(op,'NOT_REGISTERED')
    view.unmount()
    render()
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
      try { await view.get('form').trigger('submit') } finally { id.mockRestore() }
    } else await send(resource)
    const op = pendingOperation()
    view.unmount()
    render()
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
    await vi.waitFor(() => expect(sessionStorage.getItem(stored)).toBeNull())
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
  it.each(['mode','pools','when','previous','cut'] as const)('恢复历史原稿并改动 %s 时才释放原号',async field => {
    await view.get('[data-test=mode]').setValue('ORIGINAL_KNOWN')
    await view.get('[data-test=pools]').setValue(raw.request.poolIds.join(','))
    await view.get('[data-test=previous]').setValue(raw.operationId)
    await view.get('[data-test=when]').setValue('2026-01-01T10:02:03.001')
    api.submit.mockRejectedValueOnce(rejection(503,'TECHNICAL_RETRY'))
    await view.get('form').trigger('submit')
    await flushPromises()
    const op = pendingOperation()
    view.unmount()
    render()
    await resolveOperation(op,'NOT_REGISTERED')
    expect((view.get('[data-test=previous]').element as HTMLInputElement).value).toBe(raw.operationId)
    expect((view.get('[data-test=when]').element as HTMLInputElement).value).toContain('10:02:03.001')
    expect(pendingOperation()).toEqual(op)
    await view.get('[data-test=' + field + ']').setValue(field === 'mode' ? 'CURRENT' :
      field === 'when' ? '2026-01-01T10:03:00' : crypto.randomUUID())
    expect(sessionStorage.getItem(stored)).toBeNull()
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
    api.download.mockRejectedValueOnce({response:{status:409,data}})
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
      api.download.mockRejectedValueOnce({response:{status,data}})
      await view.findAll('button').find(b => b.text() === '校验并下载')!.trigger('click')
      await vi.waitFor(() => expect(view.find('[role=alert]').exists()).toBe(true))
      expect(view.text().includes('文件已过期，请按原快照重新导出')).toBe(expired)
      if (expired) expect(view.get('[data-test=csv]').attributes('disabled')).toBeUndefined()
    })
})
