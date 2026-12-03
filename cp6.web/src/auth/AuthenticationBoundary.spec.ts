import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import type { PolicyCommand } from '@/api/mes/qualityPolicy'
import type { LocationDraftContext, LocationDraftScope } from '@/api/wms/locationDraft'
import AuthenticationBoundary from './AuthenticationBoundary.vue'
import { AUTH_EPOCH, AUTH_RECORD, identityStamp } from './identity'
import { createLocationDraft, locationDraftKey, pendingLocationDraft, recoverLocationDraft } from './locationDraftRecovery'
import { useQualityPolicyRecovery } from './qualityPolicyRecovery'

const mocks = vi.hoisted(() => ({
  location: { scope: vi.fn(), context: vi.fn(), create: vi.fn(), operation: vi.fn() },
  policy: { save: vi.fn(), operation: vi.fn() },
  reset: vi.fn(),
}))
vi.mock('@/api/wms/locationDraft', () => ({ locationDraftApi: mocks.location }))
vi.mock('@/api/wms/transferEnvironment', () => ({ transferEnvironmentApi: {} }))
vi.mock('@/api/mes/qualityPolicy', () => ({ policyApi: mocks.policy }))
vi.mock('vue-router', () => ({ useRoute: () => ({ path: '/wms' }), useRouter: () => ({ replace: vi.fn() }) }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ reset: mocks.reset }) }))
vi.mock('@/stores/platform', () => ({ usePlatformStore: () => ({ refreshFlag: vi.fn() }) }))
vi.mock('@/router', () => ({ resetRoutes: vi.fn(), addDynamicRoutes: vi.fn() }))
vi.mock('./navigation', () => ({ navigateAuthentication: vi.fn() }))

const qualityKey = 'cp6-quality-policy-originals-v1'
const nativeSession = sessionStorage
const originalLocks = Object.getOwnPropertyDescriptor(navigator, 'locks')
let boundary: VueWrapper | undefined

beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  nativeSession.clear()
  Object.defineProperty(navigator, 'locks', {
    configurable: true,
    value: { request: (_key: string, _options: unknown, action: (lock: object) => unknown) => action({}) },
  })
})

afterEach(() => {
  boundary?.unmount()
  boundary = undefined
  vi.unstubAllGlobals()
  localStorage.clear()
  nativeSession.clear()
  if (originalLocks) Object.defineProperty(navigator, 'locks', originalLocks)
  else Reflect.deleteProperty(navigator, 'locks')
})

// 模拟两个顶层页签的独立 sessionStorage，共享同一个 localStorage。
function otherTabSession(): Storage {
  return Object.create({
    setItem(this: Storage, key: string, value: string) { this[key] = String(value) },
    getItem(this: Storage, key: string) { return Object.hasOwn(this, key) ? this[key] : null },
    removeItem(this: Storage, key: string) { delete this[key] },
    key(index: number) { return Object.keys(this)[index] ?? null },
    get length() { return Object.keys(this).length },
  })
}

function activeLogin(epoch: string) {
  localStorage.setItem(AUTH_EPOCH, epoch)
  localStorage.setItem(AUTH_RECORD, JSON.stringify({ version: 1, epoch, phase: 'active' }))
  localStorage.setItem('cp6_authed', '1')
  // 同一用户重新登录也会生成新身份戳。
  localStorage.setItem('userName', '模拟操作员')
}

function mountBoundary() {
  boundary = mount(AuthenticationBoundary, { global: { stubs: { 'el-button': true } } })
}

async function wakeBoundary() {
  window.dispatchEvent(new Event('pageshow'))
  await flushPromises()
  expect(mocks.reset).toHaveBeenCalledTimes(1)
}

function locationScope(): LocationDraftScope {
  return { tenantId: crypto.randomUUID(), actorId: crypto.randomUUID(), warehouseId: crypto.randomUUID() }
}

const ok = <T,>(data: T) => ({ code: 0, data })

async function submitLocationWithoutAck(scope: LocationDraftScope, locationCode: string) {
  const reference = (owner: string) => ({ owner, id: crypto.randomUUID(), version: '1', digest: 'a'.repeat(64) })
  const context: LocationDraftContext = {
    scope,
    creation: { ...scope, authorityVersion: '1', allowsUnbound: true, departments: [] },
    siteRef: reference('SITE'),
    policy: { reference: reference('HIERARCHY'), originalJson: '{}',
      original: { ...scope, rootLevels: [1], edges: [], enabled: true, reason: '模拟' } },
    hierarchyRevision: '1', fenceCapability: 'SIMULATED', barcodeSource: 'SIMULATED',
  }
  mocks.location.scope.mockResolvedValue(ok(scope))
  mocks.location.context.mockResolvedValue(ok(context))
  mocks.location.create.mockRejectedValueOnce(new Error('模拟提交确认丢失'))
  await expect(createLocationDraft(context, { locationCode, locationName: null, locationLevel: 1,
    departmentId: null, parentLocationId: null }, () => {})).rejects.toThrow('模拟提交确认丢失')
  return mocks.location.create.mock.lastCall![1]
}

it('旧页签唤醒后保留当前登录的 UNKNOWN 库位原键和原正文，并且只按原键查询', async () => {
  activeLogin('旧登录')
  mountBoundary()
  const currentTab = otherTabSession()
  vi.stubGlobal('sessionStorage', currentTab)
  activeLogin('当前登录')
  const scope = locationScope()
  const command = await submitLocationWithoutAck(scope, 'NEW-A')
  const key = locationDraftKey(scope)
  const stamp = identityStamp()
  const body = currentTab.getItem(key)
  expect(pendingLocationDraft(scope)).toBe(command.operationId)
  expect(JSON.parse(body!)).toMatchObject({ stamp, command, retryable: false })

  vi.stubGlobal('sessionStorage', nativeSession)
  await wakeBoundary()
  vi.stubGlobal('sessionStorage', currentTab)
  expect(localStorage.getItem(key + ':identity')).toBe(stamp)
  expect(pendingLocationDraft(scope)).toBe(command.operationId)
  expect(currentTab.getItem(key)).toBe(body)
  mocks.location.operation.mockResolvedValue(ok({ operationId: command.operationId, warehouseId: scope.warehouseId, state: 'UNKNOWN' }))
  await expect(recoverLocationDraft(scope, false, () => {})).resolves.toMatchObject({ state: 'UNKNOWN' })
  expect(mocks.location.operation).toHaveBeenCalledExactlyOnceWith(scope.warehouseId, command.operationId, false)
  expect(mocks.location.create).toHaveBeenCalledTimes(1)
  expect(currentTab.getItem(key)).toBe(body)
})

it('新登录同步清除旧身份的库位原键和正文，同一仓库的新记录仍可恢复', async () => {
  activeLogin('旧登录')
  mountBoundary()
  const scope = locationScope()
  const oldOnly = locationScope()
  const key = locationDraftKey(scope)
  const oldKey = locationDraftKey(oldOnly)
  const oldCommand = await submitLocationWithoutAck(scope, 'OLD-A')
  await submitLocationWithoutAck(oldOnly, 'OLD-B')

  const currentTab = otherTabSession()
  vi.stubGlobal('sessionStorage', currentTab)
  activeLogin('当前登录')
  const current = await submitLocationWithoutAck(scope, 'NEW-A')
  expect(current.operationId).not.toBe(oldCommand.operationId)
  expect(nativeSession.getItem(key)).toContain(oldCommand.operationId)
  expect(localStorage.getItem(oldKey)).toBeTruthy()

  vi.stubGlobal('sessionStorage', nativeSession)
  await wakeBoundary()

  expect(nativeSession.getItem(key)).toBeNull()
  expect(nativeSession.getItem(oldKey)).toBeNull()
  expect(localStorage.getItem(oldKey)).toBeNull()
  expect(localStorage.getItem(oldKey + ':identity')).toBeNull()
  vi.stubGlobal('sessionStorage', currentTab)
  expect(pendingLocationDraft(scope)).toBe(current.operationId)
  expect(JSON.parse(currentTab.getItem(key)!)).toMatchObject({ command: current, stamp: identityStamp() })
})

it('身份边界延迟同步时保留当前质检策略 UNKNOWN 正文，并清除旧登录记录', async () => {
  activeLogin('旧登录')
  mountBoundary()
  const recovery = useQualityPolicyRecovery()
  const scope = { environmentId: crypto.randomUUID(), tenantId: crypto.randomUUID(), actorId: crypto.randomUUID(),
    evidenceMode: 'DEMO', catalog: 1 }
  function submitUnknown(reason: string) {
    const command: PolicyCommand = { operationId: crypto.randomUUID(), objectId: crypto.randomUUID(), version: 1,
      kind: 'PLAN', action: 'CREATE', expected: { draft: 0, control: 0, catalog: 1 }, previous: null,
      reviewPacketId: null, input: null, reason }
    mocks.policy.save.mockRejectedValueOnce(new Error('模拟提交确认丢失'))
    return recovery.submit({ type: 'policy', command }).then(() => command)
  }

  recovery.configure(scope)
  const oldCommand = await submitUnknown('旧计划')
  const [oldRecord] = JSON.parse(sessionStorage.getItem(qualityKey)!)
  expect(oldRecord.intent.command).toEqual(oldCommand)

  activeLogin('当前登录')
  recovery.configure(scope)
  const currentCommand = await submitUnknown('当前计划')
  const [currentRecord] = JSON.parse(sessionStorage.getItem(qualityKey)!)
  expect(currentRecord).toMatchObject({ stamp: identityStamp(), retry: false, intent: { command: currentCommand } })
  // 同一数组同时含两个身份时，按每条记录的身份戳清理。
  sessionStorage.setItem(qualityKey, JSON.stringify([oldRecord, currentRecord]))
  await wakeBoundary()

  expect(JSON.parse(sessionStorage.getItem(qualityKey)!)).toEqual([currentRecord])
  recovery.refresh()
  expect(recovery.pending.value.map(record => record.intent.command.operationId)).toEqual([currentCommand.operationId])
  mocks.policy.operation.mockRejectedValueOnce({ response: { status: 404 } })
  await recovery.recover(recovery.pending.value[0]!, false)
  expect(mocks.policy.operation).toHaveBeenCalledExactlyOnceWith(currentCommand)
  expect(mocks.policy.save).toHaveBeenCalledTimes(2)
})
