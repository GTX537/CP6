// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { afterEach, expect, it, vi } from 'vitest'
import MaterialResponsibilities from './MaterialResponsibilities.vue'
import { matchesMaterial, type MaterialRow } from '@/api/mes/materialResponsibilities'

const read = vi.hoisted(() => vi.fn())
vi.mock('@/api/mes/materialResponsibilities', async importOriginal => ({
  ...await importOriginal<typeof import('@/api/mes/materialResponsibilities')>(), readMaterials: read,
}))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => true }) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'auth', identityStamp: () => 'actor-a' }))
vi.mock('@/auth/engineeringSourcePermissions', () => ({ engineeringAuthorityEvent: 'authority' }))

const id = (n: number) => 'aaaaaaaa-4dcd-4a9f-8a9f-' + String(n).padStart(12, '0')
const intake = { workOrderId: id(1), workOrderNo: 'WO', snapshotId: id(2), snapshotDigest: 'a'.repeat(64),
  intent: { executionRequestKey: 'test', reservedRoot: id(1), requestDigest: 'b'.repeat(64) } }
const evidence = { ref: { owner: 'MES_WO', id: id(8), version: '1' }, digest: 'c'.repeat(64) }
const unitRef = { owner: 'Main.Erp.UomProfile.v1', id: id(7), version: '1' }
const quantity = (value: string) => ({ unitRef, value })
const row: MaterialRow = {
  binding: { workOrderId: id(1).toUpperCase(), rootWorkOrderId: id(1), snapshotId: id(2), snapshotDigest: intake.snapshotDigest,
    materialLineId: id(3), materialObligationId: id(4), operationId: id(5), unitRef, transitionRef: evidence,
    itemRef: { owner: 'Main.Plm.EngineeringProduct.v1', id: id(6), version: '1' }, purpose: 'TRIAL' },
  application: { materialObligationId: id(4), transition: evidence, receiptId: id(9) },
  knowledge: 'KNOWN', planned: quantity('60'), net: quantity('40.00000001'), reserved: quantity('20'),
  consumed: quantity('0'), lineSide: quantity('0'), returned: quantity('0'), protections: [evidence], pending: [],
  transition: { transferred: quantity('60'), retained: quantity('0'), pending: quantity('0') },
}
const panel = () => mount(MaterialResponsibilities, {
  props: { intake }, global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN' })] },
})
afterEach(() => vi.clearAllMocks())

it('按标识值验证工单和收件原件，任一侧或两侧同缺都拒绝', () => {
  expect(matchesMaterial(intake, row)).toBe(true)
  for (const value of [undefined, '', null, Number.NaN]) {
    const bad = { ...intake, snapshotDigest: value }
    const result = { ...row, binding: { ...row.binding, snapshotDigest: value } }
    expect(matchesMaterial(bad, row)).toBe(false)
    expect(matchesMaterial(intake, result)).toBe(false)
    expect(matchesMaterial(bad, result)).toBe(false)
  }
  const wrong = { ...evidence, ref: { ...evidence.ref, owner: 'OTHER' } }
  expect(matchesMaterial(intake, { ...row, application: { ...row.application, transition: wrong } })).toBe(false)
  expect(matchesMaterial(intake, { ...row, net: { ...row.net, value: '1e2' } })).toBe(false)
  expect(matchesMaterial({}, { binding: {} })).toBe(false)
})

it('只展示本次快照的精确数量，未知不填零，身份变化清空', async () => {
  read.mockResolvedValueOnce([row]).mockResolvedValueOnce([{ ...row, knowledge: 'UNKNOWN', net: null }])
  const view = panel()
  await view.get('button').trigger('click')
  await flushPromises()
  expect(view.text()).toContain('40.00000001')
  await view.get('button').trigger('click')
  await flushPromises()
  expect(view.text()).not.toContain('40.00000001')
  expect(view.text()).toContain('未知')
  window.dispatchEvent(new Event('auth'))
  await flushPromises()
  expect(view.text()).not.toContain(id(4))
  view.unmount()
})

it('转到另一快照后丢弃迟到结果及错误', async () => {
  for (const failure of [false, true]) {
    let finish = () => {}
    read.mockReturnValueOnce(new Promise((resolve, reject) => { finish = () => failure ? reject(new Error()) : resolve([row]) }))
    const view = panel()
    await view.get('button').trigger('click')
    await view.setProps({ intake: { ...intake, snapshotId: id(10) } })
    finish()
    await flushPromises()
    expect(view.text()).not.toContain(id(4))
    expect(view.find('[role="status"]').exists()).toBe(false)
    view.unmount()
  }
})
