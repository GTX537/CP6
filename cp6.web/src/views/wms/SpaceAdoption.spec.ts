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
  it.each([200, 400, 404, 409, 422, 503])('检查 %i 返回的缓存策略', status => {
    expect(() => noStore('{}', {}, status)).toThrow()
    expect(noStore('{}', { 'cache-control': 'no-store' }, status)).toEqual({})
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
