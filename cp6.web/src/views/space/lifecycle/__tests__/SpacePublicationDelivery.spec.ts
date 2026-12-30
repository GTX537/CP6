import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createHash, webcrypto } from 'node:crypto'
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import Delivery from '../SpacePublicationDelivery.vue'
import { matchesOperation, validRecord, validProgress, advances, type DeliveryRecord } from '../deliveryContract'
import { deliveryResponse } from '@/api/space/publicationDelivery'
import wire from './delivery-wire.json?raw'

const { post, get, user } = vi.hoisted(() => ({ post: vi.fn(), get: vi.fn(), user: { stamp: 'first' } }))
vi.mock('@/api/http', () => ({ default: { post, get } }))
vi.mock('@/auth/identity', async original => ({
  ...await original<typeof import('@/auth/identity')>(), identityStamp: () => user.stamp, AUTH_EVENT: 'auth-change',
}))

const id = (n: number) => 'aaaaaaaa-aaaa-4aaa-8aaa-' + String(n).padStart(12, '0')
const hash = (n: number) => String(n).repeat(64)
const sha = (v: string) => createHash('sha256').update(v).digest('hex')
const target = { targetId: id(4), deliveryId: id(5), raw: btoa('fixed'), rawSha: sha('fixed') }
const basis = { siteId: id(1), modelId: id(2), publicationId: id(3), versionId: id(6),
  targetId: target.targetId, deliveryId: target.deliveryId, rawSha: target.rawSha, publicationDigest: hash(1) }
const empty = { publicationId: id(3), targetId: id(4), deliveryId: id(5), rawSha: target.rawSha,
  checkedAt: '2026-12-30T14:52:00Z', current: null, canRegister: true, allowedSteps: [] }
const root = '/space/publications/v1/'
const body = { targetId: id(4), expectedPublicationDigest: hash(1), contextRef: 'context', reason: 'review', adapterRef: 'wms-v1' }
const digest = sha(JSON.stringify({ Version: 'space-source-deliver-request-v1', PublicationId: id(3),
  Request: { TargetId: id(4), ExpectedPublicationDigest: hash(1), ContextRef: 'context', Reason: 'review', AdapterRef: 'wms-v1' } }))
const first = { ...basis, identityStamp: 'first', operationKind: 'SOURCE_DELIVER', operationKey: id(10),
  targetKey: 'source-delivery:' + id(3) + ':' + id(4), body, status: 'UNKNOWN' } as DeliveryRecord
const held = { ...target, publicationId: id(3), operationKind: first.operationKind, targetKey: first.targetKey,
  operationKey: id(10), attemptId: id(7), attemptRevision: '1', expectedAttemptRevision: '1', requestDigest: digest,
  intentDigest: hash(2), consumerLocator: { operationId: id(8), warehouseId: id(9), precheckId: id(11), alias: 'space:' + id(3) },
  storageLocator: 'cp6_space_publication_v1.deliveries/' + id(12) + '/' + id(5), byteLength: 5, contentDigest: hash(3),
  semanticDigest: hash(4), semanticVersion: 'wms-intent-v1', transportState: 'HOLD_OWNER_GATE', wmsAdoption: 'UNKNOWN',
  originalResultAvailable: false, allowedSteps: [], errorCode: null, wmsResult: null }
const unknown = { ...held, attemptRevision: '3', expectedAttemptRevision: '3', transportState: 'UNKNOWN',
  allowedSteps: ['QUERY_ORIGINAL'], errorCode: 'WMS_OUTCOME_UNKNOWN' }
const active = { ...empty, current: unknown, canRegister: false, allowedSteps: ['QUERY_ORIGINAL'] }
const props = { siteId: id(1), modelId: id(2), original: { result: { publicationId: id(3), versionId: id(6),
  intentDigest: hash(1), publicationRef: 'space:' + id(3), publicationVersion: '1', memberManifestDigest: hash(5) },
  currentEffect: 'FROZEN', targets: [target] } }
const wrappers: { unmount(): void }[] = []
function render(show = true) {
  const pinia = createPinia()
  usePermissionStore(pinia).applyCurrent(['space:model:read', 'space:source:publish', 'space:model:publish'])
  const w = mount(Delivery, { attachTo: document.body, props: { ...props, original: show ? props.original : undefined } as never,
    global: { plugins: [pinia, createI18n({ legacy: false, locale: 'zh-CN' })], stubs: { RouterLink: true } } })
  wrappers.push(w)
  return w
}
type Panel = ReturnType<typeof render>
async function ready(progress: unknown = empty) {
  get.mockResolvedValue(progress)
  const w = render()
  await flushPromises()
  for (const [name, value] of Object.entries({ contextRef: 'context', reason: 'review', adapterRef: 'wms-v1' })) {
    const input = w.find('[data-delivery-' + name + ']')
    if (input.exists()) await input.setValue(value)
  }
  return w
}
function pending() {
  const items = Object.keys(sessionStorage).filter(k => k.startsWith('cp6-space-delivery-v1:'))
  expect(items).toHaveLength(1)
  return JSON.parse(sessionStorage.getItem(items[0]!)!) as DeliveryRecord
}
function deferred() {
  let resolve!: (v: unknown) => void, reject!: (e: unknown) => void
  const promise = new Promise((a, b) => { resolve = a; reject = b })
  return { promise, resolve, reject }
}
beforeEach(() => {
  user.stamp = 'first'
  post.mockReset()
  get.mockReset()
  let n = 9
  vi.stubGlobal('crypto', { randomUUID: () => id(++n), subtle: webcrypto.subtle })
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: vi.fn((_name, _options, task) => task({})),
  } })
})
afterEach(() => {
  wrappers.splice(0).forEach(w => w.unmount())
  sessionStorage.clear()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('固定交付', () => {
  it('真实服务类型的序列化样本逐字段拒绝缺失', async () => {
    const sample = deliveryResponse(wire, { 'cache-control': 'no-store' })
    expect(await matchesOperation(first, sample)).toBe(true)
    expect(await matchesOperation(first, { ...sample, raw: btoa('other') })).toBe(false)
    for (const [key, value] of Object.entries(sample)) {
      if (value == null) continue
      const damaged = structuredClone(sample)
      Reflect.deleteProperty(damaged, key)
      expect(await matchesOperation(first, damaged), key).toBe(false)
    }
    for (const key of Object.keys(sample.consumerLocator)) {
      const damaged = structuredClone(sample)
      Reflect.deleteProperty(damaged.consumerLocator, key)
      expect(await matchesOperation(first, damaged), key).toBe(false)
    }
  })
  it.each(['register', 'resume'])('发送 %s 时卸载，重挂只按原操作查回，再取当前进度', async action => {
    const wait = deferred()
    post.mockReturnValue(wait.promise)
    sessionStorage.setItem('cp6-space-freeze-v1', 'preserved')
    const w = await ready(action === 'register' ? empty : active)
    const submit = w.get('[data-delivery-' + action + ']')
    await Promise.all([submit.trigger('click'), submit.trigger('click')])
    await flushPromises()
    const p = pending()
    expect(validRecord(p)).toBe(true)
    expect(JSON.stringify(p)).not.toContain(target.raw)
    expect(p.operationKind).toBe(action === 'register' ? 'SOURCE_DELIVER' : 'SOURCE_DELIVERY_RESUME')
    expect(post).toHaveBeenCalledTimes(1)
    w.unmount()
    get.mockClear().mockRejectedValueOnce(new Error())
    render(false)
    await flushPromises()
    expect(get.mock.calls[0]?.[0]).toBe(root + 'operations/lookup')
    expect(get.mock.calls[1]?.[0]).toBe(root + 'deliveries/' + id(5))
    expect(post).toHaveBeenCalledTimes(1)
    wait.resolve(held)
    await flushPromises()
    expect(pending()).toEqual(p)
    expect(sessionStorage.getItem('cp6-space-freeze-v1')).toBe('preserved')
  })
  it('回执核对要求两侧都有字段并保留最大修订', async () => {
    expect(await matchesOperation(first, { ...held, attemptId: held.attemptId.toUpperCase(), targetId: id(4).toUpperCase(),
      targetKey: 'source-delivery:' + id(3).toUpperCase() + ':' + id(4).toUpperCase() })).toBe(true)
    for (const field of ['publicationId', 'targetId', 'deliveryId', 'operationKind', 'operationKey', 'targetKey', 'rawSha']) {
      const a = structuredClone(first), b = structuredClone(held)
      Reflect.deleteProperty(b, field)
      expect(await matchesOperation(a, b), field).toBe(false)
      Reflect.deleteProperty(a, field)
      expect(await matchesOperation(a, b), field).toBe(false)
    }
    for (const value of ['', undefined, null, Infinity, NaN, '9223372036854775808'])
      expect(await matchesOperation(first, { ...held, attemptRevision: value, expectedAttemptRevision: value })).toBe(false)
    const max = '9223372036854775807'
    const r = deliveryResponse('{"attemptRevision":' + max + '}', { 'cache-control': 'private, no-store' })
    expect(r.attemptRevision).toBe(max)
    const note = '{"attemptRevision":' + max + '}'
    expect(deliveryResponse(JSON.stringify({ note }), { 'cache-control': 'no-store' }).note).toBe(note)
    for (const status of [200, 400, 404, 409, 412, 503])
      expect(() => deliveryResponse('{}', {}, status)).toThrow()
  })
})

const resumed = { operationKind: 'SOURCE_DELIVERY_RESUME', operationKey: id(10),
  targetKey: 'source-resume:' + id(5) + ':QUERY_ORIGINAL', publicationId: id(3), targetId: id(4), deliveryId: id(5),
  attemptId: id(7), step: 'QUERY_ORIGINAL', expectedAttemptRevision: '3', attemptRevision: '4', rawSha: target.rawSha,
  intentDigest: hash(2), transportState: 'UNKNOWN', wmsAdoption: 'UNKNOWN', errorCode: 'WMS_ORIGINAL_UNAVAILABLE',
  originalResultAvailable: false, requestDigest: sha(JSON.stringify({ Version: 'space-delivery-resume-request-v1',
    DeliveryId: id(5), Request: { AttemptId: id(7), ExpectedAttemptRevision: '3', Step: 'QUERY_ORIGINAL',
      ContextRef: 'context', Reason: 'review' } })) }
const next = { ...active, current: { ...unknown, attemptRevision: '4', expectedAttemptRevision: '4' } }
const registered = { ...empty, current: held, canRegister: false }
const rejected = (status: number, code: string) => ({ response: { status, data: { code, detail: 'internal-detail' } } })
const press = async (w: Panel, what: string) => {
  await w.get('[data-delivery-' + what + ']').trigger('click')
  await flushPromises()
}
const storageKey = () => Object.keys(sessionStorage).find(k => k.startsWith('cp6-space-delivery-v1:'))!
async function settle() {
  await vi.waitFor(() => expect(storageKey()).toBeUndefined())
  await flushPromises()
}

describe('交付记录与当前权限', () => {
  it.each(['register', 'resume'])('恢复 %s 的原决定且保持最新进度，不能重开仓库操作', async action => {
    post.mockRejectedValueOnce(new Error())
    const w = await ready(action === 'register' ? empty : active)
    await press(w, action)
    const p = pending()
    w.unmount()
    get.mockClear().mockResolvedValueOnce(action === 'register' ? held : resumed).mockResolvedValueOnce(next)
    const restored = render(false)
    await settle()
    expect(get.mock.calls[0]?.[1].params).toEqual({ operationKind: p.operationKind, operationKey: p.operationKey, targetKey: p.targetKey })
    expect(restored.get('[data-delivery-original]').text()).toContain(id(10))
    expect(restored.text()).toContain('等仓库核实')
    expect(post).toHaveBeenCalledTimes(1)
    expect(restored.find('[data-delivery-register]').exists()).toBe(false)
  })
  it.each(['site', 'identity', 'tenant', 'permission', 'tab'])('切换 %s 时丢弃迟到的成功和失败', async mode => {
    for (const success of [true, false]) {
      user.stamp = 'first'
      sessionStorage.clear()
      const wait = deferred()
      post.mockReturnValueOnce(wait.promise)
      const w = await ready()
      await press(w, 'register')
      expect(pending().status).toBe('UNKNOWN')
      if (mode === 'identity' || mode === 'tenant') {
        user.stamp = mode
        window.dispatchEvent(new Event('auth-change'))
        expect(storageKey()).toBeUndefined()
      } else if (mode === 'site') await w.setProps({ siteId: id(21), original: undefined })
      else if (mode === 'tab') w.unmount()
      else usePermissionStore().applyCurrent([])
      if (success) wait.resolve(held)
      else wait.reject(rejected(409, 'SOURCE_DELIVERY_AUTHORIZATION_INVALID'))
      await flushPromises()
      expect(w.text()).not.toMatch(/等待独立批准|批准已失效/)
      if (mode !== 'identity' && mode !== 'tenant') expect(pending().status).toBe('UNKNOWN')
      w.unmount()
    }
  })
  it('当前步骤、目标和完整请求必须与原决定相符，不能误清原键', async () => {
    const w = await ready(active)
    post.mockRejectedValueOnce(new Error())
    await press(w, 'resume')
    const p = pending()
    for (const [field, value] of Object.entries({ operationKey: id(21), targetId: id(22), deliveryId: id(23),
      step: 'REDISPATCH_SAME_CONTENT', attemptId: id(24), expectedAttemptRevision: '1', requestDigest: hash(8) })) {
      const wrong = { ...resumed, [field]: value }
      expect(await matchesOperation(p, wrong), field).toBe(false)
      get.mockResolvedValueOnce(wrong).mockResolvedValueOnce(active)
      await press(w, 'lookup')
      expect(pending()).toEqual(p)
    }
    expect(post).toHaveBeenCalledTimes(1)
    expect(w.text()).not.toContain('internal-detail')
  })
  it('未决编号被替换后旧请求不能清新存档', async () => {
    const wait = deferred()
    post.mockReturnValueOnce(wait.promise)
    const w = await ready()
    await press(w, 'register')
    sessionStorage.setItem(storageKey(), JSON.stringify({ ...pending(), operationKey: id(40) }))
    wait.resolve(held)
    await flushPromises()
    expect(pending().operationKey).toBe(id(40))
    expect(w.find('[data-delivery-original]').exists()).toBe(false)
  })
  it('确证回滚重试用原号，改稿后换号，未知时只查', async () => {
    post.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY')).mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
      .mockRejectedValueOnce(new Error())
    const w = await ready()
    await press(w, 'register')
    expect(pending().status).toBe('ROLLED_BACK')
    await press(w, 'retry')
    expect(post.mock.calls[1]).toEqual(post.mock.calls[0])
    await press(w, 'edit')
    await w.get('[data-delivery-reason]').setValue('改稿')
    await press(w, 'register')
    expect(pending().operationKey).not.toBe(first.operationKey)
    expect(pending().body.reason).toBe('改稿')
    expect(w.find('[data-delivery-retry]').exists()).toBe(false)
    expect(w.find('[data-delivery-register]').exists()).toBe(false)
  })
  it.each([[409, 'SOURCE_DELIVERY_AUTHORIZATION_INVALID', '批准已失效'], [409, 'SOURCE_DELIVERY_PENDING', '先查回'],
    [409, 'SOURCE_INTENT_CONFLICT', '不同的交付意图'], [412, 'RECOVERY_VERSION_STALE', '修订或可办步骤已变'],
    [400, 'SOURCE_DELIVER_INVALID', '填写完整']] as const)('明确拒绝 %s %s 说明下一步', async (status, code, tip) => {
    post.mockRejectedValueOnce(rejected(status, code))
    const w = await ready()
    await press(w, 'register')
    expect(w.text()).toContain(tip)
    expect(w.text()).not.toContain('internal-detail')
    expect(storageKey()).toBeUndefined()
    expect(post).toHaveBeenCalledTimes(1)
  })
  it.each([[404, 'RESOURCE_NOT_FOUND'], [409, 'REQUEST_CONTENT_CONFLICT'], [503, 'SPACE_OPERATION_OUTCOME_UNKNOWN'],
    [503, 'SPACE_DELIVERY_ORIGINAL_UNAVAILABLE']] as const)('未证结果 %s %s 保留原键', async (status, code) => {
    post.mockRejectedValueOnce(rejected(status, code))
    const w = await ready()
    await press(w, 'register')
    expect(pending().status).toBe('UNKNOWN')
    expect(w.find('[data-delivery-retry]').exists()).toBe(false)
    expect(w.text()).not.toContain('internal-detail')
    if (status === 404) expect(w.text()).not.toContain(id(4))
  })
  it.each(['locked', 'unsupported', 'full', 'damaged', 'changed'])('锁或存档异常 %s 时停止发送但可读', async kind => {
    if (kind === 'damaged') sessionStorage.setItem('cp6-space-delivery-v1:' +
      [id(1), id(2), id(3), id(4), id(5), 'SOURCE_DELIVER'].join(':'), '{')
    const w = await ready()
    if (kind === 'locked') vi.mocked(navigator.locks.request).mockImplementationOnce(async (_n, _o, callback) => callback!(null))
    if (kind === 'unsupported') Object.defineProperty(navigator, 'locks', { configurable: true, value: null })
    if (kind === 'full') vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error() })
    if (kind === 'changed') get.mockResolvedValueOnce(registered)
    if (kind !== 'damaged') await press(w, 'register')
    expect(post).not.toHaveBeenCalled()
    expect(w.text()).toContain('手工查原号')
    expect(w.text()).toMatch(/存档不可用|页面锁|另一窗口|步骤已变/)
  })
  it('不能将旧修订或异目标当作新进度', () => {
    expect(advances(next.current, unknown)).toBe(false)
    expect(validProgress(basis, { ...active, targetId: id(50) })).toBe(false)
    expect(validProgress(basis, { ...active, current: { ...unknown, targetId: id(50) } })).toBe(false)
    expect(validProgress(basis, { ...active, allowedSteps: ['REDISPATCH_SAME_CONTENT'] })).toBe(false)
  })
})

describe('仓库原件与采用结果', () => {
  const reference = (owner: string, n: number) => ({ owner, id: id(n), version: '1', digest: hash(6) })
  const members = [21, 22].map(n => ({ sourceId: id(n), locationId: id(n + 10), mode: 'REUSE_EXISTING',
    code: 'A-' + n, revision: '7', change: 'CHECK', plannedCode: null, level: null, parentId: null,
    mapping: reference('Main.Wms.SpaceTargetMapping.v1', n + 20) }))
  const plan = { warehouseId: id(9), canonicalId: id(20), consumerOperationId: id(8), precheckId: id(11),
    site: reference('Main.Space.PhysicalSiteIdentity.v1', 1), definition: reference('Main.Wms.SpaceTargetDefinition.v1', 4),
    publicationRef: 'space:' + id(3), publicationVersion: '1', layout: id(6), baseLayout: id(18), baseReceipt: id(19),
    kind: 'DELTA', rawDigest: target.rawSha, semanticDigest: hash(4), memberManifestDigest: hash(5), cutDigest: hash(7), members }
  const receipt = { reference: reference('WMS-MASTER-01', 60), canonicalId: id(20), executionId: id(61),
    semanticDigest: hash(4), writeSetDigest: hash(6), writeSet: members.map(m => ({ sourceId: m.sourceId,
      locationId: m.locationId, operationId: m.mapping.id, action: m.change, effect: 'REUSED_EXISTING',
      locationEtag: '"AQAAAAAAAAA="', binDigest: hash(8), nativeDigest: hash(9) })) }
  const applied = { plan, transport: 'RECEIVED', check: 'READY', state: 'APPLIED', postCommit: 'CONFIRM_PENDING',
    next: 'CONFIRM_COMMITTED', abandon: null, receipt, closure: null, commandDisclosure: '非本人，不披露',
    precheckStatus: 'NOT_REQUIRED', admissionGrant: false, runtime: 'UNPROVEN' }
  const current = { ...unknown, transportState: 'RECEIVED', wmsAdoption: 'APPLIED', wmsResult: applied,
    originalResultAvailable: true, errorCode: null }
  it('采用待确认只给仓库入口，不携带本人命令', async () => {
    const w = await ready({ ...active, current })
    expect(w.text()).toContain('待确认')
    expect(w.text()).toContain('非本人，不披露')
    expect(w.find('router-link-stub').attributes('to')).toBe('/wms/location')
    expect(w.find('[data-delivery-register]').exists()).toBe(false)
    expect(post).not.toHaveBeenCalled()
  })
  it('引用四字段与每一写集成员均不可省略或冒用', () => {
    expect(validProgress(basis, { ...active, current })).toBe(true)
    for (const field of ['owner', 'version', 'digest', 'id']) {
      for (const value of [undefined, '', null, 'wrong']) {
        const altered = structuredClone(current)
        Reflect.set(altered.wmsResult.receipt.reference, field, value)
        expect(validProgress(basis, { ...active, current: altered })).toBe(false)
      }
    }
    const changed = structuredClone(current)
    changed.wmsResult.receipt.writeSet.pop()
    expect(validProgress(basis, { ...active, current: changed })).toBe(false)
    const damaged = structuredClone(current)
    damaged.wmsResult.receipt.writeSet[1]!.sourceId = id(21)
    expect(validProgress(basis, { ...active, current: damaged })).toBe(false)
  })
  it('前检换版不能沿用旧的可办动作，旧部分成功单列', async () => {
    const stale = { ...applied, state: 'OPEN', receipt: null, check: 'STALE', precheckStatus: 'STALE',
      postCommit: 'NONE', next: null, abandon: 'ABANDON' }
    const open = { ...current, wmsResult: stale, wmsAdoption: 'OPEN' }
    expect(validProgress(basis, { ...active, current: open })).toBe(true)
    expect(validProgress(basis, { ...active, current: { ...open, wmsResult: { ...stale, next: 'ADOPT' } } })).toBe(false)
    const legacy = structuredClone(open)
    legacy.wmsResult.plan.members[1]!.change = 'LEGACY'
    legacy.wmsResult.check = legacy.wmsResult.precheckStatus = legacy.wmsAdoption = 'PARTIAL_LEGACY'
    const w = await ready({ ...active, current: legacy })
    expect(w.text()).toContain('旧版部分成功')
    expect(w.text()).toContain('A-22')
    expect(w.find('[data-delivery-register]').exists()).toBe(false)
  })
})

describe('回滚后的原号与身份', () => {
  it.each([
    [400, 'SOURCE_DELIVER_INVALID', 'clear'],
    [409, 'SOURCE_INTENT_CONFLICT', 'clear'],
    [409, 'SOURCE_DELIVERY_AUTHORIZATION_INVALID', 'clear'],
    [409, 'SOURCE_DELIVERY_PENDING', 'clear'],
    [409, 'SOURCE_DELIVERY_WRITER_BUSY', 'clear'],
    [409, 'SOURCE_DELIVERY_WAREHOUSE_BLOCKED', 'clear'],
    [409, 'SOURCE_DELIVERY_LEGACY_BUSY', 'clear'],
    [412, 'SOURCE_DELIVERY_REVISION_STALE', 'clear'],
    [412, 'SOURCE_DELIVERY_PREDECESSOR_STALE', 'clear'],
    [412, 'RECOVERY_VERSION_STALE', 'clear'],
    [409, 'REQUEST_CONTENT_CONFLICT', 'UNKNOWN'],
    [404, 'RESOURCE_NOT_FOUND', 'UNKNOWN'],
    [403, 'DENIED', 'UNKNOWN'],
    [503, 'TECHNICAL_RETRY', 'ROLLED_BACK'],
    [503, 'SPACE_AUDIT_UNAVAILABLE', 'ROLLED_BACK'],
    [503, 'SPACE_OPERATION_OUTCOME_UNKNOWN', 'UNKNOWN'],
    [503, 'SPACE_DELIVERY_ORIGINAL_UNAVAILABLE', 'UNKNOWN'],
    [0, 'DISCONNECTED', 'UNKNOWN'],
  ] as const)('首发与确认回滚后的同体重试 %s %s', async (status, code, outcome) => {
    for (const retry of [false, true]) {
      sessionStorage.clear()
      post.mockReset()
      const w = await ready()
      if (retry) post.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
      post.mockRejectedValueOnce(status ? rejected(status, code) : new Error())
      await press(w, 'register')
      if (retry) {
        await press(w, 'retry')
        expect(post.mock.calls[1]).toEqual(post.mock.calls[0])
      }
      if (outcome === 'clear') expect(storageKey()).toBeUndefined()
      else expect(pending().status).toBe(outcome)
      expect(w.text()).not.toContain('internal-detail')
      expect(w.find('[data-delivery-retry]').exists()).toBe(outcome === 'ROLLED_BACK')
      w.unmount()
    }
  })
  it('另一窗口持锁时仍按原号只读，保留查回凭据直至可以清理', async () => {
    const w = await ready()
    post.mockRejectedValueOnce(new Error())
    await press(w, 'register')
    const original = pending()
    vi.mocked(navigator.locks.request).mockImplementationOnce(async (_n, _o, callback) => callback!(null))
    get.mockResolvedValueOnce(held).mockResolvedValueOnce(registered)
    await press(w, 'lookup')
    await vi.waitFor(() => expect(w.text()).toContain('另一窗口正在办理'))
    expect(pending()).toEqual(original)
    expect(w.get('[data-delivery-original]').text()).toContain('等待独立批准')
    get.mockResolvedValueOnce(held).mockResolvedValueOnce(registered)
    await press(w, 'lookup')
    await settle()
    expect(post).toHaveBeenCalledTimes(1)
  })
  it('未知后切站点隐藏，返回原站点查无且进度可读时只给原请求的两个出口', async () => {
    const w = await ready()
    post.mockRejectedValueOnce(new Error())
    await press(w, 'register')
    const record = pending()
    get.mockClear()
    await w.setProps({ siteId: id(17), original: undefined })
    expect(w.text()).not.toContain(record.operationKey)
    expect(get).not.toHaveBeenCalled()
    get.mockRejectedValueOnce(rejected(404, 'RESOURCE_NOT_FOUND')).mockResolvedValueOnce(empty)
    await w.setProps({ siteId: id(1) })
    await flushPromises()
    expect(get.mock.calls.map(c => c[0])).toEqual([root + 'operations/lookup', root + 'deliveries/' + id(5)])
    expect(pending()).toEqual(record)
    expect(post).toHaveBeenCalledTimes(1)
    // 404 不是未生效证明，仍不能直接新登记。但本人已核实当前进度，可以主动重试或复查后结束。
    expect(w.find('[data-delivery-register]').exists()).toBe(false)
    expectMissing(w)
  })
})

const notFound = rejected(404, 'RESOURCE_NOT_FOUND')
function expectMissing(w: Panel) {
  expect(w.text()).toContain('没有查到这次登记')
  expect(w.text()).not.toMatch(/原件不可见|尚未登记交付。请核对整份目标后登记/)
  expect(w.get('[data-delivery-retry]').text()).toContain('按原编号、原内容重试')
  expect(w.get('[data-delivery-end]').text()).toContain('结束这次未登记的请求')
  expect(w.find('[data-delivery-edit]').exists()).toBe(false)
}
function expectHidden(w: Panel, key = id(10)) {
  expect(w.text()).not.toContain(key)
  expect(w.find('[data-delivery-retry], [data-delivery-end], [data-delivery-edit]').exists()).toBe(false)
}
function missingReads(view: unknown) {
  get.mockImplementation((url: string) => url.endsWith('operations/lookup') ? Promise.reject(notFound) : Promise.resolve(view))
}
const actions = [
  { action: 'register', view: empty, reply: held, after: registered },
  { action: 'resume', view: active, reply: resumed, after: next },
] as const

describe.each(actions)('未登记的 $action', ({ action, view, reply, after }) => {
  it.each(['发送前断开', '超时', '503 未明', '在途刷新'])('%s 后只查原号再查进度，用户重试同键同体', async kind => {
    const wait = deferred()
    if (kind === '在途刷新') post.mockReturnValueOnce(wait.promise)
    else post.mockRejectedValueOnce(kind === '503 未明' ? rejected(503, 'SPACE_PUBLICATION_UNKNOWN') :
      kind === '超时' ? { code: 'ECONNABORTED' } : new Error())
    const w = await ready(view)
    missingReads(view)
    await press(w, action)
    const p = pending()
    let panel = w
    if (kind === '在途刷新') {
      w.unmount()
      panel = render(false)
      await flushPromises()
    }
    expect(get.mock.calls.slice(-2).map(c => c[0])).toEqual([root + 'operations/lookup', root + 'deliveries/' + id(5)])
    expect(get.mock.calls.at(-2)?.[1].params.operationKey).toEqual(p.operationKey)
    expectMissing(panel)
    expect(post).toHaveBeenCalledTimes(1)
    post.mockImplementationOnce(() => {
      get.mockResolvedValue(after)
      return Promise.resolve(reply)
    })
    await press(panel, 'retry')
    await settle()
    expect(post).toHaveBeenCalledTimes(2)
    expect(post.mock.calls[1]).toEqual(post.mock.calls[0])
    expect(panel.get('[data-delivery-original]').text()).toContain(p.operationKey)
    if (kind === '在途刷新') wait.reject(new Error())
    await flushPromises()
    expect(storageKey()).toBeUndefined()
  })

  it('读门冲突用尽按明确回滚处理，允许重试和改稿', async () => {
    post.mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
    const w = await ready(view)
    await press(w, action)
    expect(w.text()).toContain('未办理')
    expect(pending().status).toBe('ROLLED_BACK')
    expect(w.find('[data-delivery-edit]').exists()).toBe(true)
    expect(w.find('[data-delivery-end]').exists()).toBe(false)
    post.mockResolvedValueOnce(reply)
    await press(w, 'retry')
    await settle()
    expect(post.mock.calls[1]).toEqual(post.mock.calls[0])
  })

  it.each(['retry', 'end'])('%s 前原请求已迟到成功，只取原决定', async button => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    const w = await ready(view)
    missingReads(view)
    post.mockRejectedValueOnce(new Error())
    await press(w, action)
    get.mockClear().mockResolvedValueOnce(reply).mockResolvedValueOnce(after)
    await press(w, button)
    await settle()
    expect(get.mock.calls[0]?.[0]).toBe(root + 'operations/lookup')
    expect(w.get('[data-delivery-original]').text()).toContain(id(10))
    expect(post).toHaveBeenCalledTimes(1)
    expect(confirm).not.toHaveBeenCalled()
  })

  it('刷新后结束须复查 404 且确认，只清本条，重新办理换号', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true)
    const w = await ready(view)
    sessionStorage.setItem('cp6-space-freeze-v1', 'preserved')
    missingReads(view)
    post.mockRejectedValueOnce(new Error())
    await press(w, action)
    const p = pending()
    w.unmount()
    const restored = render(false)
    await flushPromises()
    get.mockClear()
    await press(restored, 'end')
    expect(get.mock.calls.map(c => c[0])).toEqual([root + 'operations/lookup', root + 'deliveries/' + id(5)])
    expect(confirm).toHaveBeenCalledWith(expect.stringContaining('如果稍后出现这次登记，会显示在进度里'))
    expect(pending()).toEqual(p)
    await press(restored, 'end')
    expect(confirm).toHaveBeenCalledTimes(2)
    expect(storageKey()).toBeUndefined()
    expect(sessionStorage.getItem('cp6-space-freeze-v1')).toBe('preserved')
    expect(post).toHaveBeenCalledTimes(1)
    await restored.get('[data-delivery-reason]').setValue('重新办理')
    await restored.get('[data-delivery-contextRef]').setValue('context')
    post.mockRejectedValueOnce(new Error())
    await press(restored, action)
    expect(pending().operationKey).not.toBe(p.operationKey)
    expect(pending().body.reason).toBe('重新办理')
  })
})

describe('未登记请求的读权与复查', () => {
  it('原号查回途中存档被替换，迟到 404 不再展示旧号或开放操作', async () => {
    const w = await ready()
    post.mockRejectedValueOnce(new Error())
    missingReads(empty)
    await press(w, 'register')
    const p = pending(), wait = deferred()
    get.mockReturnValueOnce(wait.promise)
    await press(w, 'lookup')
    sessionStorage.setItem(storageKey(), JSON.stringify({ ...p, operationKey: id(77) }))
    wait.reject(notFound)
    await flushPromises()
    expectHidden(w, p.operationKey)
    expect(pending().operationKey).toBe(id(77))
    await press(w, 'refresh')
    expectMissing(w)
    expect(w.text()).toContain(id(77))
  })
  it('同一交付另有登记存档，结束续办只复查和清理选中的续办', async () => {
    const w = await ready(active)
    post.mockRejectedValueOnce(new Error())
    missingReads(active)
    await press(w, 'resume')
    const p = pending()
    const other = { ...first, operationKey: id(78) }
    sessionStorage.setItem(storageKey().replace(p.operationKind, other.operationKind), JSON.stringify(other))
    await press(w, 'refresh')
    const row = w.findAll('.notice').find(v => v.text().includes('交付续办'))!
    get.mockClear()
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    await row.get('[data-delivery-end]').trigger('click')
    await flushPromises()
    expect(get.mock.calls.map(c => c[0])).toEqual([root + 'operations/lookup', root + 'deliveries/' + id(5)])
    expect(get.mock.calls[0]?.[1].params.operationKey).toBe(p.operationKey)
    expect(pending()).toEqual(other)
    expect(post).toHaveBeenCalledTimes(1)
  })
  it('失答时已经登记，立即查回同一决定，不等用户刷新', async () => {
    const w = await ready()
    get.mockResolvedValueOnce(empty).mockResolvedValueOnce(held).mockResolvedValueOnce(registered)
    post.mockRejectedValueOnce(rejected(503, 'SPACE_OPERATION_OUTCOME_UNKNOWN'))
    await press(w, 'register')
    await settle()
    expect(w.get('[data-delivery-original]').text()).toContain(id(10))
    expect(post).toHaveBeenCalledTimes(1)
  })
  it('续办修订已变且原号仍查无，可复查结束，禁止照旧修订提交', async () => {
    const w = await ready(active)
    get.mockResolvedValueOnce(active)
    missingReads(next)
    post.mockRejectedValueOnce(new Error())
    await press(w, 'resume')
    expect(w.find('[data-delivery-retry]').exists()).toBe(false)
    expect(w.text()).toContain('修订或可办步骤已变')
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    await press(w, 'end')
    expect(storageKey()).toBeUndefined()
    expect(w.find('[data-delivery-resume]').exists()).toBe(true)
    expect(post).toHaveBeenCalledTimes(1)
  })
  it('复查当前权限前不显示本地编号，其他交付记录不能借本次进度披露或清除', async () => {
    const w = await ready()
    post.mockRejectedValueOnce(new Error())
    missingReads(empty)
    await press(w, 'register')
    const p = pending()
    const other = { ...p, deliveryId: id(71), operationKey: id(72) }
    const otherName = storageKey().replace(p.deliveryId, other.deliveryId)
    sessionStorage.setItem(otherName, JSON.stringify(other))
    w.unmount()
    const wait = deferred()
    get.mockRejectedValueOnce(notFound).mockReturnValueOnce(wait.promise)
    const restored = render(false)
    await flushPromises()
    expectHidden(restored)
    expect(restored.text()).not.toContain(other.operationKey)
    wait.resolve(empty)
    await flushPromises()
    expectMissing(restored)
    expect(restored.text()).not.toContain(other.operationKey)
    vi.spyOn(window, 'confirm').mockReturnValue(true)
    await press(restored, 'end')
    expect(pending()).toEqual(other)
    expect(restored.find('[data-delivery-register]').exists()).toBe(true)
  })
  it.each([401, 403, 404, 503, 0])('原号 404 后进度读取失败 %s，保留原号且隐藏', async status => {
    const w = await ready()
    post.mockRejectedValueOnce(new Error())
    get.mockResolvedValueOnce(empty).mockRejectedValueOnce(notFound)
      .mockRejectedValueOnce(status ? rejected(status, 'DENIED') : new Error())
    await press(w, 'register')
    expectHidden(w, pending().operationKey)
    expect(w.text()).not.toContain(id(5))
    if (status === 401) expect(w.text()).toContain('重新登录')
    expect(post).toHaveBeenCalledTimes(1)
  })
  it.each(['换人', '切站点', '撤权', '换号'])('结束复查中途%s，丢弃迟到回包，不确认不误清', async mode => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    const w = await ready()
    post.mockRejectedValueOnce(new Error())
    missingReads(empty)
    await press(w, 'register')
    const p = pending(), wait = deferred()
    get.mockRejectedValueOnce(notFound).mockReturnValueOnce(wait.promise)
    await press(w, 'end')
    if (mode === '换人') {
      user.stamp = 'other'
      window.dispatchEvent(new Event('auth-change'))
    } else if (mode === '切站点') await w.setProps({ siteId: id(17), original: undefined })
    else if (mode === '撤权') usePermissionStore().applyCurrent([])
    else sessionStorage.setItem(storageKey(), JSON.stringify({ ...p, operationKey: id(44) }))
    wait.resolve(empty)
    await flushPromises()
    expect(confirm).not.toHaveBeenCalled()
    expectHidden(w, p.operationKey)
    if (mode !== '换人') expect(pending().operationKey).toBe(mode === '换号' ? id(44) : p.operationKey)
  })
  it.each(['timeout', 'denied', 'inProgress', 'wrongTarget'])('结束复查 %s 未再次证明查无，不能结束或重发', async mode => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
    const w = await ready()
    post.mockRejectedValueOnce(new Error())
    missingReads(empty)
    await press(w, 'register')
    const p = pending()
    if (mode === 'timeout') get.mockRejectedValueOnce(new Error())
    else if (mode === 'denied') get.mockRejectedValueOnce(notFound).mockRejectedValueOnce(notFound)
    else get.mockRejectedValueOnce(notFound).mockResolvedValueOnce(mode === 'inProgress' ? registered : { ...empty, targetId: id(46) })
    await press(w, 'end')
    expect(confirm).not.toHaveBeenCalled()
    expect(pending()).toEqual(p)
    expect(w.find('[data-delivery-end]').exists()).toBe(false)
    expect(post).toHaveBeenCalledTimes(1)
  })
  it('未明后重试遇到本次读门回滚，仍保留前一次的未知结果', async () => {
    const w = await ready()
    missingReads(empty)
    post.mockRejectedValueOnce(new Error()).mockRejectedValueOnce(rejected(503, 'TECHNICAL_RETRY'))
    await press(w, 'register')
    const p = pending()
    await press(w, 'retry')
    expectMissing(w)
    expect(pending()).toEqual(p)
    expect(post.mock.calls[1]).toEqual(post.mock.calls[0])
  })
  it('401 不要求解析正文或禁止缓存标记，身份失效隐藏编号并要求重新登录', async () => {
    expect(deliveryResponse('未登录', {}, 401)).toBeUndefined()
    const w = await ready()
    post.mockRejectedValueOnce(rejected(401, 'REAUTH_REQUIRED'))
    await press(w, 'register')
    expectHidden(w, pending().operationKey)
    expect(w.text()).toContain('重新登录')
    expect(w.text()).not.toContain('不符')
  })
  it('再次登记展示本人的首次引用，换为未披露进度后不再显示', async () => {
    const firstRegistration = { contextRef: '首次上下文', adapterRef: '首次适配器' }
    const w = await ready({ ...empty, current: held, firstRegistration })
    expect(w.text()).toContain(firstRegistration.contextRef)
    expect(w.text()).toContain(firstRegistration.adapterRef)
    get.mockResolvedValueOnce({ ...empty, current: held })
    await press(w, 'refresh')
    expect(w.text()).not.toContain(firstRegistration.contextRef)
    expect(w.text()).not.toContain(firstRegistration.adapterRef)
    for (const name of ['contextRef', 'adapterRef']) {
      const damaged = { ...firstRegistration }
      Reflect.deleteProperty(damaged, name)
      expect(validProgress(basis, { ...empty, current: held, firstRegistration: damaged })).toBe(false)
    }
  })
})
