import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import http from '@/api/http'
import preview from './spaceAdoptionWire/preview.json'
import applied from './spaceAdoptionWire/applied.json'
import { matches, noStore, validView, type AdoptionView, type Pending } from './spaceAdoption'
import SpaceAdoption from './SpaceAdoption.vue'

vi.mock('@/api/http', () => ({ default: { get: vi.fn(), post: vi.fn() } }))
vi.mock('@/i18n', () => ({ default: { global: { te: () => false } } }))
const first = preview.data as AdoptionView
const result = applied.data as AdoptionView
const warehouseId = first.plan.warehouseId
const pending: Pending = { stamp: 'SIMULATED', command: result.command!, original: first, state: 'UNKNOWN' }
function render() {
  return mount(SpaceAdoption, { props: { warehouseId } })
}
function leaves(x: unknown, path: string[] = []): string[][] {
  return x != null && typeof x === 'object'
    ? Object.entries(x).flatMap(([k, v]) => leaves(v, [...path, k])) : [path]
}
function mutate(target: object, path: string[], drop = false) {
  const key = path.at(-1)!
  const parent = path.slice(0, -1).reduce((x, k) => Reflect.get(x, k), target)
  const old = Reflect.get(parent, key)
  if (drop) Reflect.deleteProperty(parent, key)
  else Reflect.set(parent, key, old === null ? 'x' : typeof old === 'boolean' ? !old : typeof old === 'number' ? NaN : '')
}

beforeEach(() => {
  vi.restoreAllMocks()
  vi.mocked(http.get).mockReset()
  vi.mocked(http.post).mockReset()
  sessionStorage.clear()
  localStorage.clear()
})

describe('整组采用回执', () => {
  it('接受原生 HTTP 样本并按值识别 UUID', () => {
    expect(validView(first, warehouseId, first.plan.canonicalId)).toBe(true)
    expect(matches(pending, result)).toBe(true)
    const upper = structuredClone(result)
    upper.plan.warehouseId = warehouseId.toUpperCase()
    upper.receipt!.writeSet[0]!.sourceId = upper.receipt!.writeSet[0]!.sourceId.toUpperCase()
    expect(matches(pending, upper)).toBe(true)
  })
  it.each(leaves(result).map(path => ({ name: path.join('.'), path })))('异常叶子 $name 不得采用', ({ path }) => {
    const changed = structuredClone(result)
    mutate(changed, path)
    expect(matches(pending, changed)).toBe(false)
  })
  it.each([true, false])('原件和回执同时缺少映射摘要或仅回执缺失 %s', both => {
    const copy = structuredClone(pending)
    const response = structuredClone(result)
    const path = ['plan', 'members', '0', 'mapping', 'digest']
    mutate(response, path, true)
    if (both) mutate(copy.original, path, true)
    expect(matches(copy, response)).toBe(false)
  })
  it('同格式异义的计划和不同 Owner 均不能通过', () => {
    const view = structuredClone(result)
    view.plan.members[0]!.plannedCode = 'SIMULATED-OTHER'
    expect(matches(pending, view)).toBe(false)
    const wrong = structuredClone(result)
    wrong.receipt!.reference.owner = 'SPACE-PUB-01'
    expect(matches(pending, wrong)).toBe(false)
  })
  it.each([200, 400, 404, 409, 412, 422, 428, 503])('检查 %i 返回的缓存策略', status => {
    expect(() => noStore('{}', {}, status)).toThrow()
    expect(noStore('{}', { 'cache-control': 'no-store' }, status)).toEqual({})
  })
})

const denied = failure(404, 'SPACE_TARGET_NOT_FOUND')
function failure(status: number, message: string) {
  return { response: { status, headers: { 'cache-control': 'no-store' }, data: { message } } }
}
async function click(page: ReturnType<typeof render>, name: string) {
  await page.get(`[data-test="${name}"]`).trigger('click')
  await flushPromises()
}
async function interrupted(error: unknown = denied) {
  vi.spyOn(crypto, 'randomUUID').mockReturnValue(result.command!.operationId as ReturnType<typeof crypto.randomUUID>)
  const page = render()
  await load(page)
  vi.mocked(http.post).mockRejectedValueOnce(error)
  await click(page, 'next')
  expect(sessionStorage.length).toBe(1)
  page.unmount()
  return render()
}
const absent = { warehouseId, registration: 'NOT_REGISTERED', command: result.command! }

describe('断线续办', () => {
  it('前检后撤权，刷新查无不能重发，仍可查看同仓其他发布，恢复权限核实未登记后只重送原件', async () => {
    const page = await interrupted()
    const original = sessionStorage.getItem(sessionStorage.key(0)!)
    const [path, body, options] = vi.mocked(http.post).mock.calls[0]!
    for (let i = 0; i < 2; i++) {
      vi.mocked(http.get).mockRejectedValueOnce(denied)
      await click(page, 'recover')
      expect(vi.mocked(http.get).mock.calls.at(-1)![0]).toContain('/operations/' + result.command!.operationId)
      expect(page.find('[data-test="retry"]').exists()).toBe(false)
    }
    expect(http.post).toHaveBeenCalledTimes(1)
    const other = structuredClone(preview)
    const id = '11111111-2222-4333-8444-555555555555'
    other.data.etag = other.data.etag.replace(first.plan.canonicalId, id)
    other.data.plan.canonicalId = id
    other.data.plan.publicationRef = 'SIMULATED-OTHER'
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { warehouseId, page: 1, ids: [id] } })
    await click(page, 'inbox')
    vi.mocked(http.get).mockResolvedValueOnce(other)
    await click(page, 'precheck')
    expect(page.text()).toContain('SIMULATED-OTHER')
    expect(page.find('[data-test="next"]').exists()).toBe(false)
    expect(page.text()).not.toContain('放弃并永久封闭')
    expect(sessionStorage.getItem(sessionStorage.key(0)!)).toBe(original)
    vi.mocked(http.post).mockRejectedValueOnce(denied)
    await click(page, 'resolve')
    expect(page.find('[data-test="retry"]').exists()).toBe(false)
    expect(sessionStorage.getItem(sessionStorage.key(0)!)).toBe(original)
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: absent })
    await click(page, 'resolve')
    expect(vi.mocked(http.post).mock.calls.at(-1)).toEqual([path.replace(/commands$/, 'resolve'), body, options])
    expect(sessionStorage.getItem(sessionStorage.key(0)!)).toBe(original)
    vi.mocked(http.post).mockResolvedValueOnce(applied)
    await click(page, 'retry')
    expect(vi.mocked(http.post).mock.calls.filter(c => c[0] === path)).toEqual([[path, body, options], [path, body, options]])
    expect(page.text()).toContain('已采用')
    expect(sessionStorage.length).toBe(0)
    page.unmount()
  })

  it('保护回包迟到收到 412，保留首次原号直至核实登记结果', async () => {
    const page = render()
    await load(page)
    let late!: (value: unknown) => void
    vi.mocked(http.post).mockReturnValueOnce(new Promise((_, reject) => { late = reject }))
    await page.get('[data-test="next"]').trigger('click')
    const original = sessionStorage.getItem(sessionStorage.key(0)!)
    expect(original).toBeTruthy()
    late(failure(412, 'RECOVERY_VERSION_STALE'))
    await flushPromises()
    expect(sessionStorage.length).toBe(1)
    expect(sessionStorage.getItem(sessionStorage.key(0)!)).toBe(original)
    const command = JSON.parse(original!).command
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { ...result, command } })
    await click(page, 'recover')
    expect(vi.mocked(http.get).mock.calls.at(-1)![0]).toContain('/operations/' + command.operationId)
    expect(sessionStorage.length).toBe(0)
    expect(http.post).toHaveBeenCalledTimes(1)
    page.unmount()
  })

  it.each([[400, 'SPACE_ADOPTION_INVALID'], [428, 'IF_MATCH_REQUIRED'], [422, 'INVALID'],
    [409, 'ALREADY_APPLIED'], [409, 'SPACE_ADOPTION_OVERLAP'], [412, 'STALE_PREDECESSOR']] as const)(
    '只有 %s 和 %s 不能判定登记阶段', async (status, message) => {
      const page = await interrupted(failure(status, message))
      expect(page.find('[data-test="recover"]').exists()).toBe(true)
      expect(page.find('[data-test="retry"]').exists()).toBe(false)
      page.unmount()
    })

  it('核实期间已经登记，只接纳与冻结原件一致的完整结果', async () => {
    const page = await interrupted()
    vi.mocked(http.get).mockRejectedValueOnce(denied)
    await click(page, 'recover')
    const found = { ...absent, registration: 'REGISTERED', result }
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: { ...found, result: first } })
    await click(page, 'resolve')
    expect(sessionStorage.length).toBe(1)
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: found })
    await click(page, 'resolve')
    expect(sessionStorage.length).toBe(0)
    expect(page.text()).toContain('已采用')
    page.unmount()
  })

  it('核对登记时切走仓库，迟到的未登记答复不能授权重送，返回原仓仍先查回', async () => {
    const page = await interrupted()
    vi.mocked(http.get).mockRejectedValueOnce(denied)
    await click(page, 'recover')
    let release!: (response: unknown) => void
    vi.mocked(http.post).mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await page.get('[data-test="resolve"]').trigger('click')
    await page.setProps({ warehouseId: first.plan.canonicalId })
    await page.setProps({ warehouseId })
    release({ code: 0, data: absent })
    await flushPromises()
    expect(page.find('[data-test="retry"]').exists()).toBe(false)
    expect(page.find('[data-test="resolve"]').exists()).toBe(false)
    expect(page.find('[data-test="recover"]').exists()).toBe(true)
    expect(sessionStorage.length).toBe(1)
    page.unmount()
  })

  it('同号同体且登记前拒绝才清号，证明缺项、异体或矛盾时保留原号', async () => {
    const page = await interrupted()
    vi.mocked(http.get).mockRejectedValueOnce(denied)
    await click(page, 'recover')
    const rejection = { ...absent, registration: 'REJECTED_BEFORE_REGISTRATION', reason: 'RECOVERY_VERSION_STALE' }
    const invalid: object[] = [{ ...absent, result }, { ...absent, warehouseId: first.plan.canonicalId },
      { ...rejection, reason: 'TEMPORARY_HOLD' }, { ...rejection, command: { ...absent.command, operationId: warehouseId } }]
    for (const path of leaves(absent)) {
      const changed = structuredClone(absent)
      mutate(changed, path, true)
      invalid.push(changed)
    }
    for (const data of invalid) {
      vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data })
      await click(page, 'resolve')
      expect(sessionStorage.length).toBe(1)
      expect(page.find('[data-test="retry"]').exists()).toBe(false)
    }
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: rejection })
    await click(page, 'resolve')
    expect(sessionStorage.length).toBe(0)
    expect(page.text()).toContain('重新核对')
    page.unmount()
  })
})

async function load(view: ReturnType<typeof render>) {
  vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { warehouseId, page: 1, ids: [first.plan.canonicalId] } })
  await view.get('[data-test="inbox"]').trigger('click')
  await flushPromises()
  vi.mocked(http.get).mockResolvedValueOnce(preview)
  await view.get('[data-test="precheck"]').trigger('click')
  await flushPromises()
}

describe('整组操作恢复', () => {
  it('明确回滚后原键重试，暂时冲突不能写成封闭', async () => {
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(result.command!.operationId as ReturnType<typeof crypto.randomUUID>)
    const page = render()
    await load(page)
    vi.mocked(http.post).mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    await page.get('[data-test="next"]').trigger('click')
    await flushPromises()
    expect(page.text()).toContain('原键重试')
    vi.mocked(http.post).mockRejectedValueOnce({ response: { status: 409, data: { message: 'TEMPORARY_HOLD' } } })
    await page.findAll('button').find(b => b.text() === '原键重试')!.trigger('click')
    await flushPromises()
    expect(vi.mocked(http.post).mock.calls[0]![1]).toEqual(vi.mocked(http.post).mock.calls[1]![1])
    expect(page.text()).toContain('结果未确认')
    expect(page.text()).not.toContain('已永久封闭')
    expect(sessionStorage.length).toBe(1)
    page.unmount()
  })
  it('查回中切换操作号，不采用先前的迟到结果', async () => {
    const page = render()
    const field = page.get('[data-test="operation"]')
    await field.setValue(result.command!.operationId.toUpperCase())
    let release!: (v: unknown) => void
    vi.mocked(http.get).mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await page.get('form').trigger('submit')
    await field.setValue(crypto.randomUUID())
    release(applied)
    await flushPromises()
    expect(page.text()).not.toContain(result.plan.publicationRef)
    await field.setValue(result.command!.operationId)
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await page.get('form').trigger('submit')
    await flushPromises()
    expect(page.text()).toContain(result.plan.publicationRef)
    page.unmount()
  })
  it('前检中切换仓库，原请求不能回填', async () => {
    const page = render()
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { warehouseId, page: 1, ids: [first.plan.canonicalId] } })
    await page.get('[data-test="inbox"]').trigger('click')
    await flushPromises()
    let release!: (v: unknown) => void
    vi.mocked(http.get).mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await page.get('[data-test="precheck"]').trigger('click')
    await page.setProps({ warehouseId: crypto.randomUUID() })
    release(preview)
    await flushPromises()
    expect(page.text()).not.toContain(first.plan.publicationRef)
    expect(page.find('[data-test="next"]').exists()).toBe(false)
    page.unmount()
  })
  it('发送前持久化，刷新后只查原键，错误响应和迟到响应不覆盖', async () => {
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(result.command!.operationId as ReturnType<typeof crypto.randomUUID>)
    const page = render()
    await load(page)
    let release!: (v: unknown) => void
    vi.mocked(http.post).mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await page.get('[data-test="next"]').trigger('click')
    expect(sessionStorage.length).toBe(1)
    page.unmount()
    const restored = render()
    expect(restored.find('[data-test="next"]').exists()).toBe(false)
    const wrong = structuredClone(applied)
    wrong.data.plan.semanticDigest = '9'.repeat(64)
    vi.mocked(http.get).mockResolvedValueOnce(wrong)
    await restored.get('[data-test="recover"]').trigger('click')
    await flushPromises()
    expect(restored.text()).not.toContain('已采用')
    expect(sessionStorage.length).toBe(1)
    release(applied)
    await flushPromises()
    expect(sessionStorage.length).toBe(1)
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await restored.get('[data-test="recover"]').trigger('click')
    await flushPromises()
    expect(restored.text()).toContain('已采用')
    expect(restored.text()).toContain('待确认')
    expect(http.post).toHaveBeenCalledTimes(1)
    expect(sessionStorage.length).toBe(0)
    restored.unmount()
  })
  it('身份变化清除原键，旧返回丢弃', async () => {
    const view = render()
    await load(view)
    let release!: (v: unknown) => void
    vi.mocked(http.post).mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await view.get('[data-test="next"]').trigger('click')
    localStorage.setItem(AUTH_EPOCH, 'changed')
    window.dispatchEvent(new Event(AUTH_EVENT))
    release(applied)
    await flushPromises()
    expect(view.text()).not.toContain(first.plan.publicationRef)
    expect(sessionStorage.length).toBe(0)
    view.unmount()
  })
})
