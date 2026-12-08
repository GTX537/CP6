import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import ExecutionIntakePanel from './ExecutionIntakePanel.vue'

const api = vi.hoisted(() => ({
  create: vi.fn(), recover: vi.fn(), context: vi.fn(), reservation: vi.fn(), permit: vi.fn(), claim: vi.fn(),
}))
vi.mock('@/api/mes/workOrderIntake', () => ({ workOrderIntakeApi: { create: api.create, recover: api.recover } }))
vi.mock('@/api/mes/mes', () => ({ workOrderApi: { creationContext: api.context } }))
vi.mock('@/api/plm/releaseReservations', () => ({ reservationApi: { read: api.reservation } }))
vi.mock('@/api/plm/releaseUse', () => ({ releaseUse: { read: api.permit } }))
vi.mock('@/api/plm/deviationClaims', () => ({ deviationClaims: { read: api.claim } }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/auth/engineeringSourcePermissions', () => ({
  engineeringAuthorityEvent: 'authority-test', useEngineeringSourcePermissions: () => () => true,
}))

const id = (n: number) => `aaaaaaaa-4dcd-4a9f-8a9f-${String(n).padStart(12, '0')}`
const original = { executionRequestKey: 'EXEC-WO', reservedRoot: id(1), requestDigest: '7'.repeat(64) }
const reservation = { id: id(2), version: 1, inputDigest: '8'.repeat(64) }
const dispatch = id(6)
const authorization = { owner: 'Main.Plm.ReleaseUseAuthorization.v1', id: id(7), version: '3', digest: 'a'.repeat(64) }
const channel = 'test-intake'
const slot = channel + '/work-order-intake'
const saved = { intent: original, reservation, authorityVersion: 'auth', departmentId: null }
let view: VueWrapper

async function open() {
  view = mount(ExecutionIntakePanel, {
    props: { intent: original, dispatchId: dispatch, channel, tenantId: id(3), actorId: id(4), created: false, disabled: false },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN' })] },
  })
  await flushPromises()
}

async function click(label: string) {
  const button = view.findAll('button').find(item => item.text() === label)
  expect(button).toBeDefined()
  await button!.trigger('click')
  await flushPromises()
}

beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_: string, __: unknown, callback: () => unknown) => callback() } })
  api.context.mockResolvedValue({ code: 0, data: { tenantId: id(3), actorId: id(4), authorityVersion: 'auth', allowsUnbound: true, departments: [] } })
  api.reservation.mockResolvedValue({ intent: original, closed: false, intentState: 'PENDING', readActions: ['query'],
    receipt: { executionRequestKey: original.executionRequestKey, reservedRoot: original.reservedRoot,
      executionDigest: original.requestDigest, reference: reservation, authorization } })
  permit(false)
})
afterEach(() => { view?.unmount() })

function permit(required: boolean) {
  api.permit.mockResolvedValue({ authorization, readActions: ['query'],
    snapshot: { dispatchId: dispatch, policy: { applicability: [{ condition: 'DEV', required, basis: '按许可核定' }] } } })
}

it('确认未知后重试同一正文，只在匹配完整回执后清理', async () => {
  api.create.mockRejectedValueOnce(new Error('模拟提交确认丢失'))
  await open()
  await click('读取建单预约')
  await click('按原意图创建工单')
  expect(api.create).toHaveBeenCalledWith(saved)
  expect(JSON.parse(localStorage.getItem(slot)!).body).toEqual(saved)
  api.recover.mockResolvedValue({ intent: original, state: 'PENDING', receipt: null })
  await click('查询原建单结果')
  api.create.mockResolvedValue({ intent: original, workOrderId: original.reservedRoot, workOrderNo: 'WO01',
    snapshotId: id(5), snapshotDigest: '9'.repeat(64) })
  await click('按原请求重试')
  expect(api.create).toHaveBeenNthCalledWith(2, saved)
  expect(localStorage.getItem(slot)).toBeNull()
  expect(view.text()).toContain('WO01')
})

it('拒绝缺身份字段的成功回复，并保留原请求', async () => {
  api.create.mockResolvedValue({ intent: { ...original, requestDigest: undefined }, workOrderId: original.reservedRoot,
    workOrderNo: 'WO01', snapshotId: id(5), snapshotDigest: '9'.repeat(64) })
  await open()
  await click('读取建单预约')
  await click('按原意图创建工单')
  expect(JSON.parse(localStorage.getItem(slot)!).body).toEqual(saved)
  expect(view.text()).not.toContain('WO01')
  expect(view.text()).toContain('结果待核实')
})

it('许可要求偏离时，完整携带原占额凭据并保存在原请求', async () => {
  permit(true)
  const policy = { scopeId: id(8), policyNumber: 2, decisionDigest: 'b'.repeat(64) }
  const inputDigest = 'c'.repeat(64)
  const seal = { claimId: id(9), policy, inputDigest }
  api.claim.mockResolvedValue({ inputDigest, readActions: ['query'], receipt: {
    state: 'HELD', reason: null, executionRequestKey: original.executionRequestKey,
    reservedRoot: original.reservedRoot, executionDigest: original.requestDigest,
    reservation, limits: [{ policy }], seals: [seal],
  } })
  api.create.mockRejectedValueOnce(new Error('模拟提交确认丢失'))
  await open()
  await click('读取建单预约')
  await click('按原意图创建工单')
  expect(api.claim).toHaveBeenCalledWith(original.executionRequestKey)
  expect(api.create).toHaveBeenCalledWith({ ...saved, deviationSeals: [seal] })
  expect(JSON.parse(localStorage.getItem(slot)!).body.deviationSeals).toEqual([seal])
})

it('许可要求偏离时，缺原占额凭据无法发起建单', async () => {
  permit(true)
  api.claim.mockResolvedValue(null)
  await open()
  await click('读取建单预约')
  expect(view.text()).toContain('必需的偏离占用尚未全部确认')
  expect(view.findAll('button').map(button => button.text())).not.toContain('按原意图创建工单')
  expect(api.create).not.toHaveBeenCalled()
})

it('原键重试期间撤权时继续保留未知请求', async () => {
  api.create.mockRejectedValueOnce(new Error('模拟提交确认丢失'))
  await open()
  await click('读取建单预约')
  await click('按原意图创建工单')
  api.recover.mockResolvedValue({ intent: original, state: 'PENDING', receipt: null })
  await click('查询原建单结果')
  api.create.mockRejectedValueOnce({ response: { status: 404, data: { message: 'RESOURCE_NOT_FOUND' } } })
  await click('按原请求重试')
  expect(JSON.parse(localStorage.getItem(slot)!).body).toEqual(saved)
  expect(view.text()).toContain('结果待核实')
  api.recover.mockResolvedValue({ intent: original, state: 'CLOSED', receipt: null })
  await click('查询原建单结果')
  expect(localStorage.getItem(slot)).toBeNull()
})
