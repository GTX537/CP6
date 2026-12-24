import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createHash } from 'node:crypto'
import { warehouseOwnerApi } from '@/api/wms/warehouseOwner'
import { AUTH_EPOCH, AUTH_EVENT, identityStamp } from '@/auth/identity'
import http from '@/api/http'
import preview from './spaceAdoptionWire/preview.json'
import applied from './spaceAdoptionWire/applied.json'
import { matches, matchesRegistration, noStore, validView, type AdoptionView, type Pending } from './spaceAdoption'
import SpaceAdoption from './SpaceAdoption.vue'

vi.mock('@/api/wms/warehouseOwner', () => ({ warehouseOwnerApi: { scope: vi.fn() } }))
vi.mock('@/api/http', () => ({ default: { get: vi.fn(), post: vi.fn() } }))
vi.mock('@/i18n', () => ({ default: { global: { te: () => false } } }))
const first = preview.data as AdoptionView
const result = applied.data as AdoptionView
const warehouseId = first.plan.warehouseId
const pending: Pending = { stamp: 'SIMULATED', command: result.command!, original: first, state: 'UNKNOWN' }
const scope = { tenantId: 'aaaaaaaa-aaaa-4aaa-aaaa-aaaaaaaaaaaa', actorId: 'bbbbbbbb-bbbb-4bbb-bbbb-bbbbbbbbbbbb' }
const prefix = 'cp6.wms.adoption.v2:'
const records = () => Object.keys(localStorage).filter(k => k.startsWith(prefix))
const rawRecord = () => localStorage.getItem(records()[0]!)
const locks = vi.fn()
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
  vi.mocked(warehouseOwnerApi.scope).mockReset().mockResolvedValue({ code: 0, message: '', data: scope })
  locks.mockReset().mockImplementation((_name, _options, callback) => callback({}))
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: locks } })
  Object.defineProperty(crypto, 'subtle', { configurable: true, value: {
    digest: async (_name: string, bytes: Uint8Array) => Uint8Array.from(createHash('sha256').update(bytes).digest()).buffer
  } })
  vi.mocked(http.get).mockReset().mockImplementation(async url => {
    if (url.endsWith('/precheck')) return preview
    throw new Error('查询中断')
  })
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
  expect(records().length).toBe(1)
  page.unmount()
  const restored = render()
  await flushPromises()
  return restored
}
const absent = { warehouseId, registration: 'NOT_REGISTERED', command: result.command! }

describe('未登记操作的出口', () => {
  type Page = ReturnType<typeof render>
  const has = (page: Page, name: string) => page.find('[data-test="' + name + '"]').exists()
  const saved = () => JSON.parse(rawRecord()!) as Pending
  async function check(page: Page, data: object = absent) {
    vi.mocked(http.get).mockRejectedValueOnce(denied)
    await click(page, 'recover')
    expect(has(page, 'end')).toBe(false)
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data })
    if ('registration' in data && data.registration === 'REJECTED_BEFORE_REGISTRATION') vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data })
    await click(page, 'resolve')
  }

  it.each([
    ['同目标保护未决', 'PREPARING', 'LOOKUP_PROTECTION', '查回原保护'],
    ['未批准分区', 'OPEN', 'ADOPT', '确认整组采用']
  ] as const)('%s 被拒，刷新后能办同仓其他发布', async (_, state, kind, action) => {
    const page = await interrupted(failure(409, 'SPACE_ADOPTION_OVERLAP'))
    await check(page, { ...absent, registration: 'REJECTED_BEFORE_REGISTRATION', reason: 'SPACE_ADOPTION_OVERLAP' })
    expect(page.text()).toContain('共享范围')
    expect(records().length).toBe(0)
    page.unmount()
    vi.mocked(crypto.randomUUID).mockRestore()
    const again = render()
    await flushPromises()
    const other = structuredClone(first)
    const id = crypto.randomUUID()
    other.etag = other.etag.replace(other.plan.canonicalId, id)
    other.plan.canonicalId = id
    other.state = state
    other.next!.kind = kind
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { warehouseId, page: 1, ids: [id] } })
    await click(again, 'inbox')
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: other })
    await click(again, 'precheck')
    expect(again.get('[data-test="next"]').text()).toBe(action)
    vi.mocked(http.post).mockReturnValueOnce(new Promise(() => {}))
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: other })
    await click(again, 'next')
    expect(saved().command.step.kind).toBe(kind)
    expect(saved().command.canonicalId).toBe(id)
    expect(saved().command.operationId).not.toBe(absent.command.operationId)
    again.unmount()
  })

  it.each([
    ['来源撤回', failure(503, 'SPACE_ADOPTION_UNPROVEN'), null],
    ['来源未接入', failure(503, 'SPACE_ADOPTION_SOURCE_UNAVAILABLE'), null],
    ['取消采用权', denied, 'SPACE_ADOPTION_ACTION_DENIED']
  ] as const)('%s 核实后可取消或确认结束，再以新号放弃', async (_, error, reason) => {
    const page = await interrupted(error)
    const old = saved()
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValue(true)
    expect(has(page, 'end')).toBe(false)
    await check(page, { ...absent, reason })
    expect(has(page, 'retry')).toBe(!reason)
    if (reason) expect(page.text()).toContain('没有权限')
    await click(page, 'end')
    expect(confirm).toHaveBeenCalledWith(expect.stringMatching(/迟到的原请求仍可能生效.*服务端当前状态/))
    expect(saved()).toEqual(old)
    expect(has(page, 'end')).toBe(true)
    expect(http.post).toHaveBeenCalledTimes(2)
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: { ...absent, reason } })
    vi.mocked(http.get).mockResolvedValueOnce(preview)
    await click(page, 'end')
    expect(records().length).toBe(0)
    expect(http.post).toHaveBeenCalledTimes(3)
    expect(vi.mocked(http.post).mock.calls[2]).toEqual(vi.mocked(http.post).mock.calls[1])
    expect(vi.mocked(http.get).mock.calls.at(-1)![0]).toContain('/' + first.plan.canonicalId + '/precheck')
    vi.mocked(crypto.randomUUID).mockRestore()
    vi.mocked(http.post).mockReturnValueOnce(new Promise(() => {}))
    await click(page, 'abandon')
    expect(saved().command.operationId).not.toBe(old.command.operationId)
    expect(saved().command.step.kind).toBe('ABANDON')
    page.unmount()
  })

  it('结束后原请求迟到，以重新前检的已采用结果为准', async () => {
    const page = await interrupted(new Error())
    await check(page)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: absent })
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { ...result, command: null } })
    await click(page, 'end')
    expect(page.text()).toContain('已采用')
    expect(page.text()).toContain(result.receipt!.reference.id)
    expect(has(page, 'abandon')).toBe(false)
    expect(records().length).toBe(0)
    page.unmount()
  })

  it.each(['刷新', '重查断线', '重送断线', '收件箱失败', '切换身份'] as const)('%s 使未登记证明失效', async action => {
    let page = await interrupted()
    await check(page)
    expect(has(page, 'end')).toBe(true)
    if (action === '刷新') { page.unmount(); page = render() }
    else if (action === '切换身份') {
      localStorage.setItem(AUTH_EPOCH, 'other-account')
      window.dispatchEvent(new Event(AUTH_EVENT))
      expect(records().length).toBe(1)
      await flushPromises()
    } else if (action === '重送断线') {
      vi.mocked(http.post).mockRejectedValueOnce(new Error())
      await click(page, 'retry')
    } else {
      vi.mocked(http.get).mockRejectedValueOnce(new Error())
      await click(page, action === '收件箱失败' ? 'inbox' : 'recover')
    }
    expect(has(page, 'end')).toBe(false)
    expect(has(page, 'retry')).toBe(false)
    expect(records().length).toBe(1)
    page.unmount()
  })

  it.each([
    [400, 'SPACE_ADOPTION_INVALID'], [401, 'UNAUTHORIZED'], [403, 'FORBIDDEN'], [404, 'SPACE_TARGET_NOT_FOUND'],
    [409, 'SPACE_ADOPTION_CONFLICT'], [409, 'SPACE_ADOPTION_LOOKUP_REQUIRED'], [409, 'SPACE_ADOPTION_OVERLAP'],
    [409, 'ALREADY_APPLIED'], [412, 'RECOVERY_VERSION_STALE'], [412, 'STALE_PREDECESSOR'], [412, 'SPACE_TARGET_STALE'],
    [422, 'INVALID'], [428, 'IF_MATCH_REQUIRED'], [503, 'SPACE_ADOPTION_UNPROVEN'], [503, 'TECHNICAL_RETRY'],
    [503, 'SPACE_ADOPTION_SOURCE_UNAVAILABLE'], [0, '断线']
  ] as const)('%i %s 单凭发送、查回或核对失败不能结束', async (status, code) => {
    const error = status ? failure(status, code) : new Error()
    const page = await interrupted(error)
    const original = saved()
    expect(has(page, 'retry')).toBe(false)
    expect(has(page, 'end')).toBe(false)
    vi.mocked(http.get).mockRejectedValueOnce(error)
    await click(page, 'recover')
    expect(has(page, 'end')).toBe(false)
    expect(has(page, 'resolve')).toBe(status === 404)
    vi.mocked(http.get).mockRejectedValueOnce(denied)
    await click(page, 'recover')
    vi.mocked(http.post).mockRejectedValueOnce(error)
    await click(page, 'resolve')
    expect(has(page, 'end')).toBe(false)
    expect(has(page, 'recover')).toBe(true)
    expect(saved().command).toEqual(original.command)
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await click(page, 'recover')
    expect(records().length).toBe(0)
    page.unmount()
  })

  it.each(['RECOVERY_VERSION_STALE', 'STALE_PREDECESSOR', 'SPACE_ADOPTION_OVERLAP', 'ALREADY_APPLIED'])(
    '核实登记前拒绝 %s 必须匹配步骤和摘要', reason => {
      const p = structuredClone(pending)
      if (reason === 'ALREADY_APPLIED') p.command.step = p.original.abandon!
      const proof = { warehouseId, registration: 'REJECTED_BEFORE_REGISTRATION' as const, reason, command: p.command }
      expect(matchesRegistration(p, proof)).toBe(true)
      expect(matchesRegistration(p, { ...proof, command: { ...p.command, semanticDigest: '0'.repeat(64) } })).toBe(false)
      if (reason === 'RECOVERY_VERSION_STALE') return
      p.command.step = reason === 'ALREADY_APPLIED' ? p.original.next! : p.original.abandon!
      expect(matchesRegistration(p, proof)).toBe(false)
    })

  it.each(['断线', '摘要不同', '查回已登记', '恢复采用权'] as const)('取消采用权后%s，不能沿用旧证明', async action => {
    const page = await interrupted()
    await check(page, { ...absent, reason: 'SPACE_ADOPTION_ACTION_DENIED' })
    expect(has(page, 'end')).toBe(true)
    if (action === '恢复采用权') await check(page)
    else {
      if (action === '断线') vi.mocked(http.get).mockRejectedValueOnce(new Error())
      else if (action === '摘要不同') vi.mocked(http.get).mockResolvedValueOnce({ code: 0,
        data: { ...result, plan: { ...result.plan, semanticDigest: '0'.repeat(64) } } })
      else vi.mocked(http.get).mockResolvedValueOnce(applied)
      await click(page, 'recover')
    }
    expect(has(page, 'retry')).toBe(action === '恢复采用权')
    expect(has(page, 'end')).toBe(action === '恢复采用权')
    expect(records().length).toBe(action === '查回已登记' ? 0 : 1)
    page.unmount()
  })

  it.each([true, false])('未登记证明缺少摘要时不接受，同时缺项 %s', both => {
    const p = structuredClone(pending)
    const proof = { ...structuredClone(absent), registration: 'NOT_REGISTERED' as const, reason: 'SPACE_ADOPTION_ACTION_DENIED' }
    mutate(proof, ['command', 'semanticDigest'], true)
    if (both) mutate(p, ['command', 'semanticDigest'], true)
    expect(matchesRegistration(p, proof)).toBe(false)
  })

  it('核对读取遇到技术重试不能把原写入当作已回滚', async () => {
    const page = await interrupted()
    vi.mocked(http.get).mockRejectedValueOnce(failure(503, 'TECHNICAL_RETRY'))
    await click(page, 'recover')
    expect(page.text()).not.toContain('已确认回滚')
    expect(saved().state).toBe('UNKNOWN')
    expect(has(page, 'retry')).toBe(false)
    expect(has(page, 'end')).toBe(false)
    page.unmount()
  })

  describe('离线保号', () => {
    const writes = () => vi.mocked(http.post).mock.calls.filter(([url]) => url.endsWith('/commands')).length
    const prechecks = () => vi.mocked(http.get).mock.calls.filter(([url]) => url.endsWith('/precheck')).length
    function expectRetained(page: Page, original: Pending) {
      expect(saved()).toEqual(original)
      expect(has(page, 'end')).toBe(false)
      expect(has(page, 'retry')).toBe(false)
      expect(has(page, 'resolve')).toBe(false)
      expect(page.get('[data-test="recover"]').attributes('disabled')).toBeUndefined()
      expect(writes()).toBe(1)
      expect(prechecks()).toBe(2)
    }

    it('核实未登记后网络断开，浏览器已发出离线通知，不能沿用旧证明清号', async () => {
      const page = await interrupted(failure(503, 'SPACE_ADOPTION_UNPROVEN'))
      try {
        const old = saved()
        await check(page)
        expect(has(page, 'end')).toBe(true)
        vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
        window.dispatchEvent(new Event('offline'))
        await flushPromises()
        const visible = has(page, 'end')
        const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
        if (visible) {
          vi.mocked(http.get).mockRejectedValueOnce(new Error('网络已断开'))
          await click(page, 'end')
        }
        expect({ visible, asked: confirm.mock.calls.length, keepsOriginal: saved()?.command.operationId === old.command.operationId,
          recover: has(page, 'recover'), writes: writes(), prechecks: prechecks() })
          .toEqual({ visible: false, asked: 0, keepsOriginal: true, recover: true, writes: 1, prechecks: 2 })
        expectRetained(page, old)
      } finally { page.unmount() }
    })

    it.each([null, 'SPACE_ADOPTION_ACTION_DENIED'])('恢复联网后旧结论不复活，重新查回再核对 %s', async reason => {
      const page = await interrupted()
      const original = saved()
      await check(page, { ...absent, reason })
      expect(has(page, 'end')).toBe(true)
      const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
      window.dispatchEvent(new Event('offline'))
      online.mockReturnValue(true)
      window.dispatchEvent(new Event('online'))
      await flushPromises()
      expectRetained(page, original)
      await check(page)
      expect(has(page, 'end')).toBe(true)
      expect(has(page, 'retry')).toBe(true)
      page.unmount()
    })

    it.each(['确认前', '确认中', '确认中断开又恢复'] as const)('%s 离线，不得沿用原结论', async when => {
      const page = await interrupted()
      const original = saved()
      await check(page)
      const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(when !== '确认前')
      const confirm = vi.spyOn(window, 'confirm').mockImplementation(() => {
        online.mockReturnValue(false)
        if (when === '确认中断开又恢复') {
          window.dispatchEvent(new Event('offline'))
          online.mockReturnValue(true)
          window.dispatchEvent(new Event('online'))
        }
        return true
      })
      await click(page, 'end')
      expect(confirm).toHaveBeenCalledTimes(when === '确认前' ? 0 : 1)
      expect(http.post).toHaveBeenCalledTimes(2)
      expectRetained(page, original)
      page.unmount()
    })

    it.each(['网络不通', '异体', '已登记', '登记前拒绝'] as const)('未收到离线通知，结束时复核为%s仍保留原件', async outcome => {
      const page = await interrupted()
      const original = saved()
      await check(page)
      vi.spyOn(window, 'confirm').mockReturnValue(true)
      if (outcome === '网络不通') vi.mocked(http.post).mockRejectedValueOnce(new Error('连接中断'))
      else {
        const data = outcome === '已登记' ? { ...absent, registration: 'REGISTERED', result }
          : outcome === '登记前拒绝' ? { ...absent, registration: 'REJECTED_BEFORE_REGISTRATION', reason: 'SPACE_ADOPTION_OVERLAP' }
          : { ...absent, command: { ...absent.command, operationId: warehouseId } }
        vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data })
      }
      await click(page, 'end')
      expect(vi.mocked(http.post).mock.calls[2]).toEqual(vi.mocked(http.post).mock.calls[1])
      expectRetained(page, original)
      vi.mocked(http.get).mockResolvedValueOnce(applied)
      await click(page, 'recover')
      expect(page.text()).toContain('已采用')
      expect(records().length).toBe(0)
      page.unmount()
    })

    it.each(['首次核对', '结束复核', '原号查回', '原键重送'] as const)('%s 在途断网又恢复，迟到答复无效', async step => {
      const page = await interrupted()
      const original = saved()
      let release!: (reply: unknown) => void
      const delayed = new Promise(resolve => { release = resolve })
      if (step === '首次核对') {
        vi.mocked(http.get).mockRejectedValueOnce(denied)
        await click(page, 'recover')
      } else if (step !== '原号查回') await check(page)
      vi.spyOn(window, 'confirm').mockReturnValue(true)
      if (step === '原号查回') vi.mocked(http.get).mockReturnValueOnce(delayed)
      else vi.mocked(http.post).mockReturnValueOnce(delayed)
      const action = { 首次核对: 'resolve', 结束复核: 'end', 原号查回: 'recover', 原键重送: 'retry' }[step]
      await click(page, action)
      expect(saved().command).toEqual(original.command)
      expect(page.get('[data-test="recover"]').attributes('disabled')).toBeDefined()
      const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
      window.dispatchEvent(new Event('offline'))
      online.mockReturnValue(true)
      window.dispatchEvent(new Event('online'))
      release(step === '原号查回' || step === '原键重送' ? applied : { code: 0, data: absent })
      await flushPromises()
      expect(saved().command).toEqual(original.command)
      expect(has(page, 'end') || has(page, 'retry') || has(page, 'resolve')).toBe(false)
      expect(prechecks()).toBe(2)
      expect(writes()).toBe(step === '原键重送' ? 2 : 1)
      await check(page)
      expect(has(page, 'end')).toBe(true)
      page.unmount()
    })
  })
})

describe('断线续办', () => {
  it('前检后撤权，刷新查无不能重发，仍可查看同仓其他发布，恢复权限核实未登记后只重送原件', async () => {
    const page = await interrupted()
    const original = rawRecord()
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
    expect(page.find('[data-test="next"]').exists()).toBe(true)
    expect(page.text()).toContain('放弃并永久封闭')
    expect(rawRecord()).toBe(original)
    vi.mocked(http.post).mockRejectedValueOnce(denied)
    await click(page, 'resolve')
    expect(page.find('[data-test="retry"]').exists()).toBe(false)
    expect(rawRecord()).toBe(original)
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: absent })
    await click(page, 'resolve')
    expect(vi.mocked(http.post).mock.calls.at(-1)).toEqual([path.replace(/commands$/, 'resolve'), body, options])
    expect(rawRecord()).toBe(original)
    vi.mocked(http.post).mockResolvedValueOnce(applied)
    await click(page, 'retry')
    expect(vi.mocked(http.post).mock.calls.filter(c => c[0] === path)).toEqual([[path, body, options], [path, body, options]])
    expect(page.text()).toContain('已采用')
    expect(records().length).toBe(0)
    page.unmount()
  })

  it('保护回包迟到收到 412，保留首次原号直至核实登记结果', async () => {
    const page = render()
    await load(page)
    let late!: (value: unknown) => void
    vi.mocked(http.post).mockReturnValueOnce(new Promise((_, reject) => { late = reject }))
    await click(page, 'next')
    const original = rawRecord()
    expect(original).toBeTruthy()
    late(failure(412, 'RECOVERY_VERSION_STALE'))
    await flushPromises()
    expect(records().length).toBe(1)
    expect(rawRecord()).toBe(original)
    const command = JSON.parse(original!).command
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { ...result, command } })
    await click(page, 'recover')
    expect(vi.mocked(http.get).mock.calls.at(-1)![0]).toContain('/operations/' + command.operationId)
    expect(records().length).toBe(0)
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
    expect(records().length).toBe(1)
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: found })
    await click(page, 'resolve')
    expect(records().length).toBe(0)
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
    expect(records().length).toBe(1)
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
      expect(records().length).toBe(1)
      expect(page.find('[data-test="retry"]').exists()).toBe(false)
    }
    vi.mocked(http.post).mockResolvedValue({ code: 0, data: rejection })
    await click(page, 'resolve')
    expect(records().length).toBe(0)
    expect(page.text()).toContain('重新核对')
    page.unmount()
  })
})

async function load(view: ReturnType<typeof render>) {
  await flushPromises()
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
    vi.mocked(http.post).mockRejectedValueOnce(failure(503, 'TECHNICAL_RETRY'))
    await click(page, 'next')
    await flushPromises()
    expect(page.text()).toContain('原键重试')
    vi.mocked(http.post).mockRejectedValueOnce({ response: { status: 409, data: { message: 'TEMPORARY_HOLD' } } })
    await page.findAll('button').find(b => b.text() === '原键重试')!.trigger('click')
    await flushPromises()
    expect(vi.mocked(http.post).mock.calls[0]![1]).toEqual(vi.mocked(http.post).mock.calls[1]![1])
    expect(page.text()).toContain('结果未确认')
    expect(page.text()).not.toContain('已永久封闭')
    expect(records().length).toBe(1)
    page.unmount()
  })
  it('查回中切换操作号，不采用先前的迟到结果', async () => {
    const page = render()
    await flushPromises()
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
    await flushPromises()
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
    await click(page, 'next')
    expect(records().length).toBe(1)
    page.unmount()
    const restored = render()
    await flushPromises()
    expect(restored.find('[data-test="next"]').exists()).toBe(false)
    const wrong = structuredClone(applied)
    wrong.data.plan.semanticDigest = '9'.repeat(64)
    vi.mocked(http.get).mockResolvedValueOnce(wrong)
    await restored.get('[data-test="recover"]').trigger('click')
    await flushPromises()
    expect(restored.text()).not.toContain('已采用')
    expect(records().length).toBe(1)
    release(applied)
    await flushPromises()
    expect(records().length).toBe(1)
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await restored.get('[data-test="recover"]').trigger('click')
    await flushPromises()
    expect(restored.text()).toContain('已采用')
    expect(restored.text()).toContain('待确认')
    expect(http.post).toHaveBeenCalledTimes(1)
    expect(records().length).toBe(0)
    restored.unmount()
  })
  it('身份变化撤下旧界面，原号保留，旧返回丢弃', async () => {
    const view = render()
    await load(view)
    let release!: (v: unknown) => void
    vi.mocked(http.post).mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await click(view, 'next')
    localStorage.setItem(AUTH_EPOCH, 'changed')
    window.dispatchEvent(new Event(AUTH_EVENT))
    release(applied)
    await flushPromises()
    expect(view.text()).not.toContain(first.plan.publicationRef)
    expect(records().length).toBe(1)
    view.unmount()
  })
})

describe.each([false, true])('原号去留：此前有未明发送 %s', retried => {
  async function start() {
    if (retried) {
      const page = await interrupted(new Error())
      vi.mocked(http.get).mockRejectedValueOnce(denied)
      await click(page, 'recover')
      vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: absent })
      await click(page, 'resolve')
      return page
    }
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(result.command!.operationId as ReturnType<typeof crypto.randomUUID>)
    const page = render()
    await load(page)
    return page
  }
  const send = retried ? 'retry' : 'next'
  it.each([
    [400, 'SPACE_ADOPTION_INVALID'], [401, 'UNAUTHORIZED'], [403, 'FORBIDDEN'], [404, 'SPACE_TARGET_NOT_FOUND'],
    [409, 'SPACE_ADOPTION_CONFLICT'], [409, 'SPACE_ADOPTION_LOOKUP_REQUIRED'], [409, 'SPACE_ADOPTION_OVERLAP'],
    [409, 'TEMPORARY_HOLD'], [409, 'ALREADY_APPLIED'], [412, 'RECOVERY_VERSION_STALE'],
    [412, 'STALE_PREDECESSOR'], [412, 'SPACE_TARGET_STALE'], [422, 'INVALID'], [428, 'IF_MATCH_REQUIRED'],
    [503, 'SPACE_ADOPTION_UNPROVEN'], [503, 'TECHNICAL_RETRY'], [503, 'SPACE_ADOPTION_SOURCE_UNAVAILABLE'],
    [0, '断线'], [200, '回包异体']
  ] as const)('%i %s 保号，重开先查', async (status, code) => {
    const page = await start()
    if (status === 200) vi.mocked(http.post).mockResolvedValueOnce(preview)
    else vi.mocked(http.post).mockRejectedValueOnce(status ? failure(status, code) : new Error())
    await click(page, send)
    const rollback = !retried && ['TECHNICAL_RETRY', 'SPACE_ADOPTION_SOURCE_UNAVAILABLE'].includes(code)
    expect(page.find('[data-test="retry"]').exists()).toBe(rollback)
    expect(JSON.parse(rawRecord()!)).toMatchObject({ command: absent.command, sent: true, retriedUnknown: retried,
      state: rollback ? 'ROLLED_BACK' : 'UNKNOWN' })
    expect(rawRecord()).not.toContain('members')
    expect(rawRecord()).not.toContain('stamp')
    page.unmount()
    sessionStorage.clear()
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    const again = render()
    await flushPromises()
    expect(again.text()).toContain('已采用')
    expect(records()).toHaveLength(0)
    expect(vi.mocked(http.post).mock.calls.filter(([path]) => path.endsWith('/commands'))).toHaveLength(retried ? 2 : 1)
    again.unmount()
  })
  it.each(['RECOVERY_VERSION_STALE', 'STALE_PREDECESSOR', 'SPACE_ADOPTION_OVERLAP', 'SPACE_ADOPTION_ACTION_DENIED', null])(
    '重开后核对登记 %s，清号前复核', async reason => {
      const page = await start()
      vi.mocked(http.post).mockRejectedValueOnce(denied)
      await click(page, send)
      page.unmount()
      vi.mocked(http.get).mockRejectedValueOnce(denied)
      const again = render()
      await flushPromises()
      const rejected = reason && reason !== 'SPACE_ADOPTION_ACTION_DENIED'
      const data = { ...absent, reason, registration: rejected ? 'REJECTED_BEFORE_REGISTRATION' : 'NOT_REGISTERED' }
      vi.mocked(http.post).mockResolvedValue({ code: 0, data })
      await click(again, 'resolve')
      if (!rejected || retried) {
        expect(records()).toHaveLength(1)
        expect(again.find('[data-test="retry"]').exists()).toBe(!reason)
        vi.spyOn(window, 'confirm').mockReturnValue(true)
        const calls = vi.mocked(http.post).mock.calls.length
        await click(again, 'end')
        expect(http.post).toHaveBeenCalledTimes(calls + 1)
      }
      expect(records()).toHaveLength(0)
      again.unmount()
    })
  it('已登记的准确结果可直接清号', async () => {
    const page = await start()
    vi.mocked(http.post).mockResolvedValueOnce(applied)
    await click(page, send)
    expect(page.text()).toContain('已采用')
    expect(records()).toHaveLength(0)
    page.unmount()
  })
})

describe('跨窗口恢复', () => {
  it.each(['actorId', 'tenantId'] as const)('改变 %s 隔离原号，本人重新登录先查，UUID 按值匹配', async field => {
    const page = await interrupted()
    const saved = rawRecord()
    vi.mocked(warehouseOwnerApi.scope).mockResolvedValueOnce({ code: 0, message: '', data: { ...scope, [field]: warehouseId } })
    localStorage.setItem(AUTH_EPOCH, 'other')
    window.dispatchEvent(new Event(AUTH_EVENT))
    await flushPromises()
    expect(page.text()).not.toContain(absent.command.operationId)
    expect(page.find('[data-test="recover"]').exists()).toBe(false)
    expect(rawRecord()).toBe(saved)
    vi.mocked(warehouseOwnerApi.scope).mockResolvedValueOnce({ code: 0, message: '', data: { ...scope, [field]: scope[field].toUpperCase() } })
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    localStorage.setItem(AUTH_EPOCH, 'back')
    window.dispatchEvent(new StorageEvent('storage', { key: AUTH_EPOCH }))
    await flushPromises()
    expect(page.text()).toContain('已采用')
    expect(http.post).toHaveBeenCalledTimes(1)
    expect(records()).toHaveLength(0)
    page.unmount()
  })
  it.each([true, false])('只迁入同身份旧档 %s', async own => {
    const legacy = 'cp6.wms.adoption.v1.' + warehouseId
    sessionStorage.setItem(legacy, JSON.stringify({ ...pending, stamp: own ? identityStamp() : 'other' }))
    const page = render()
    await flushPromises()
    expect(records()).toHaveLength(own ? 1 : 0)
    expect(sessionStorage.getItem(legacy) === null).toBe(own)
    expect(page.text().includes(absent.command.operationId)).toBe(own)
    expect(http.post).not.toHaveBeenCalled()
    page.unmount()
  })
  it.each(['页面锁', '存储', '查询', '目标已变化'])('%s 异常不发新号，给出恢复指引', async cause => {
    const page = render()
    await load(page)
    if (cause === '页面锁') locks.mockRejectedValueOnce(new Error())
    if (cause === '存储') vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error() })
    if (cause === '查询') vi.mocked(http.get).mockRejectedValueOnce(new Error())
    if (cause === '目标已变化') vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { ...result, command: null } })
    await click(page, 'next')
    expect(http.post).not.toHaveBeenCalled()
    expect(page.get('[role="alert"]').text()).toContain(cause)
    if (cause === '目标已变化') expect(page.text()).toContain('已采用')
    page.unmount()
  })
  it('另一页持锁也能查回，清档锁忙则保留，稍后再查清除', async () => {
    const page = await interrupted()
    locks.mockClear().mockImplementationOnce((_name, _options, callback) => callback(null))
    vi.mocked(http.get).mockImplementationOnce(async () => {
      expect(locks).not.toHaveBeenCalled()
      return applied
    })
    await click(page, 'recover')
    expect(page.text()).toContain('已采用')
    expect(page.text()).toContain('稍后')
    expect(records()).toHaveLength(1)
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await click(page, 'recover')
    expect(records()).toHaveLength(0)
    page.unmount()
  })
  it('存档事件作废旧查询，旧回包不能清除另一页的新号', async () => {
    const page = await interrupted()
    let release!: (v: unknown) => void
    vi.mocked(http.get).mockReturnValueOnce(new Promise(resolve => { release = resolve }))
    await click(page, 'recover')
    const key = records()[0]!
    const other = JSON.parse(rawRecord()!)
    other.command.operationId = warehouseId
    localStorage.setItem(key, JSON.stringify(other))
    window.dispatchEvent(new StorageEvent('storage', { key }))
    release(applied)
    await flushPromises()
    expect(page.text()).not.toContain('已采用')
    expect(page.text()).toContain(warehouseId)
    expect(JSON.parse(rawRecord()!)).toEqual(other)
    localStorage.removeItem(key)
    window.dispatchEvent(new StorageEvent('storage', { key }))
    await flushPromises()
    expect(page.find('[data-test="recover"]').exists()).toBe(false)
    page.unmount()
  })
})

describe('跨窗口恢复的边界', () => {
  it('取锁后读到旧目标的同版本异体，不发新号', async () => {
    const page = render()
    await load(page)
    const changed = structuredClone(preview)
    changed.data.plan.members[0]!.plannedCode = 'SIMULATED-CHANGE'
    vi.mocked(http.get).mockResolvedValueOnce(changed)
    await click(page, 'next')
    expect(page.text()).toContain('目标已变化')
    expect(http.post).not.toHaveBeenCalled()
    page.unmount()
  })
  it('锁内重读时存档改变，即使事件未到也不能覆盖', async () => {
    const page = render()
    await load(page)
    const key = [prefix.slice(0, -1), scope.tenantId, scope.actorId, warehouseId, first.plan.canonicalId].join(':')
    vi.mocked(http.get).mockImplementationOnce(async () => {
      localStorage.setItem(key, '损坏的原档')
      return preview
    })
    await click(page, 'next')
    expect(localStorage.getItem(key)).toBe('损坏的原档')
    expect(http.post).not.toHaveBeenCalled()
    expect(page.text()).toContain('存储')
    expect(page.get('[data-test="inbox"]').attributes('disabled')).toBeUndefined()
    page.unmount()
  })
  it('同仓两份未决可逐份查回，另一份不丢失', async () => {
    const page = await interrupted()
    const original = rawRecord()
    vi.mocked(crypto.randomUUID).mockRestore()
    const other = structuredClone(preview)
    const id = crypto.randomUUID()
    other.data.plan.canonicalId = id
    other.data.etag = other.data.etag.replace(first.plan.canonicalId, id)
    vi.mocked(http.get).mockResolvedValueOnce({ code: 0, data: { warehouseId, page: 1, ids: [id] } })
    await click(page, 'inbox')
    vi.mocked(http.get).mockResolvedValueOnce(other).mockResolvedValueOnce(other)
    await click(page, 'precheck')
    vi.mocked(http.post).mockRejectedValueOnce(new Error())
    await click(page, 'next')
    expect(records()).toHaveLength(2)
    expect(records().some(k => localStorage.getItem(k) === original)).toBe(true)
    expect(page.text()).toContain(absent.command.operationId)
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await click(page, 'switch')
    expect(page.text()).toContain('已采用')
    expect(records()).toHaveLength(1)
    expect(JSON.parse(rawRecord()!).command.canonicalId).toBe(id)
    page.unmount()
  })
  it('结束复核时未登记原因已变化，保留原号', async () => {
    const page = await interrupted()
    vi.mocked(http.get).mockRejectedValueOnce(denied)
    await click(page, 'recover')
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: absent })
    await click(page, 'resolve')
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: { ...absent, reason: 'SPACE_ADOPTION_ACTION_DENIED' } })
    await click(page, 'end')
    expect(records()).toHaveLength(1)
    expect(page.find('[data-test="end"]').exists()).toBe(false)
    page.unmount()
  })
})

describe('原号去留的补充核对', () => {
  it.each([false, true])('放弃已采用目标，登记前拒绝，先前有未明发送 %s', async retried => {
    const page = render()
    await load(page)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    vi.mocked(http.post).mockRejectedValueOnce(new Error())
    await click(page, 'abandon')
    const command = JSON.parse(rawRecord()!).command
    expect(command.step.kind).toBe('ABANDON')
    if (retried) {
      vi.mocked(http.get).mockRejectedValueOnce(denied)
      await click(page, 'recover')
      vi.mocked(http.post).mockResolvedValueOnce({ code: 0, data: { ...absent, command } })
      await click(page, 'resolve')
      vi.mocked(http.post).mockRejectedValueOnce(failure(409, 'ALREADY_APPLIED'))
      await click(page, 'retry')
    }
    vi.mocked(http.get).mockRejectedValueOnce(denied)
    await click(page, 'recover')
    const data = { warehouseId, command, registration: 'REJECTED_BEFORE_REGISTRATION', reason: 'ALREADY_APPLIED' }
    vi.mocked(http.post).mockResolvedValue({ code: 0, data })
    await click(page, 'resolve')
    expect(page.text()).toContain('无法放弃')
    expect(records()).toHaveLength(retried ? 1 : 0)
    if (retried) await click(page, 'end')
    expect(records()).toHaveLength(0)
    page.unmount()
  })
  it('旧档迁移锁忙不得绕过旧号，重试迁移后按原号查回', async () => {
    const legacy = 'cp6.wms.adoption.v1.' + warehouseId
    sessionStorage.setItem(legacy, JSON.stringify({ ...pending, stamp: identityStamp() }))
    locks.mockImplementationOnce((_name, _options, callback) => callback(null))
    const page = render()
    await load(page)
    expect(page.find('[data-test="next"]').exists()).toBe(false)
    expect(sessionStorage.getItem(legacy)).toBeTruthy()
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await click(page, 'reload')
    expect(page.text()).toContain('已采用')
    expect(sessionStorage.getItem(legacy)).toBeNull()
    expect(http.post).not.toHaveBeenCalled()
    page.unmount()
  })
  it('清档锁损坏不隐藏已查回结果，不误报未确认', async () => {
    const page = await interrupted()
    locks.mockRejectedValueOnce(new Error())
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await click(page, 'recover')
    expect(page.text()).toContain('已采用')
    expect(page.text()).toContain('页面锁')
    expect(page.text()).not.toContain('结果未确认')
    expect(records()).toHaveLength(1)
    page.unmount()
  })
  it('清档存储失败时保留已核实的结果，仍可重新查回', async () => {
    const page = await interrupted()
    vi.spyOn(Storage.prototype, 'removeItem').mockImplementationOnce(() => { throw new Error() })
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await click(page, 'recover')
    expect(page.text()).toContain('存储')
    expect(page.text()).toContain('已采用')
    expect(records()).toHaveLength(1)
    vi.mocked(http.get).mockResolvedValueOnce(applied)
    await click(page, 'recover')
    expect(records()).toHaveLength(0)
    page.unmount()
  })
  it('跨窗重开后仍核整份计划，成员变更不清号，UUID 大写不误拒', async () => {
    const page = await interrupted()
    const changed = structuredClone(applied)
    changed.data.plan.members[0]!.plannedCode = 'SIMULATED-OTHER'
    vi.mocked(http.get).mockResolvedValueOnce(changed)
    await click(page, 'recover')
    expect(page.text()).not.toContain('已采用')
    expect(records()).toHaveLength(1)
    const upper = structuredClone(applied)
    upper.data.plan.members[0]!.mapping.id = upper.data.plan.members[0]!.mapping.id.toUpperCase()
    vi.mocked(http.get).mockResolvedValueOnce(upper)
    await click(page, 'recover')
    expect(page.text()).toContain('已采用')
    expect(records()).toHaveLength(0)
    page.unmount()
  })
  it('身份查询失败不读他人存档，恢复后重新核对身份', async () => {
    vi.mocked(warehouseOwnerApi.scope).mockRejectedValueOnce(new Error())
    const page = render()
    await flushPromises()
    expect(page.text()).toContain('查询失败')
    expect(http.get).not.toHaveBeenCalled()
    await click(page, 'reload')
    expect(page.get('[data-test="inbox"]').attributes('disabled')).toBeUndefined()
    page.unmount()
  })
})
