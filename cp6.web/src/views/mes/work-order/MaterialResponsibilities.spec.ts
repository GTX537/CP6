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
const scope = { scopeId: 'pieces', scopeVersion: '1', ranges: [{ portionId: 'piece', from: '0', to: '60' }] }
const source = (owner: string, key: string, version = '1') => ({ ref: { owner, id: key, version }, digest: 'd'.repeat(64) })
const bindingRef = source('MAT', id(4))
const stock = source('WMS-STOCK-01', 'd'.repeat(64))
const cut = [bindingRef, evidence, source('MES_WO', id(1)), source('MES_WO', id(1), 'rev'),
  source('PLANNING', 'lineage'), source('MES_MAT', 'authority'), source('MES_MAT', id(4)), stock]
const row: MaterialRow = {
  binding: { workOrderId: id(1).toUpperCase(), rootWorkOrderId: id(1), snapshotId: id(2), snapshotDigest: intake.snapshotDigest,
    materialLineId: id(3), materialObligationId: id(4), operationId: id(5), unitRef, transitionRef: evidence, executionScope: scope,
    itemRef: { owner: 'Main.Plm.EngineeringProduct.v1', id: id(6), version: '1' }, purpose: 'TRIAL' },
  application: { materialObligationId: id(4), transition: evidence, receiptId: id(9) },
  knowledge: 'KNOWN', planned: quantity('60'), net: quantity('40.00000001'), reserved: quantity('20'),
  consumed: quantity('0'), lineSide: quantity('0'), returned: quantity('0'), protections: [evidence], pending: [],
  transition: { transferred: quantity('60'), retained: quantity('0'), pending: quantity('0') },
  bindingRef, materialRevision: '1', asKnownCut: cut, observationRef: source('MAT', 'a'.repeat(64)),
  missingScopes: [], missingItems: [],
}
const unknown = { ...row, knowledge: 'UNKNOWN', net: null, reserved: null, consumed: null, returned: null, lineSide: null,
  observationRef: source('MAT', 'b'.repeat(64)), asKnownCut: [...cut.slice(0, -1),
    { ...source('WMS-STOCK-01', 'e'.repeat(64)), digest: 'e'.repeat(64) }],
  missingScopes: [scope], missingItems: ['材料事实页缺失'] }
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
  read.mockResolvedValueOnce([row]).mockResolvedValueOnce([unknown])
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

it('逐项核对观察切点和来源，缺失、错配或自相矛盾均不显示', () => {
  expect(matchesMaterial(intake, unknown)).toBe(true)
  for (const bad of [null, undefined, '', {}]) {
    expect(matchesMaterial(intake, { ...row, observationRef: bad })).toBe(false)
    expect(matchesMaterial(intake, { ...row, asKnownCut: bad })).toBe(false)
    expect(matchesMaterial(intake, { ...unknown, missingScopes: [bad] })).toBe(false)
    expect(matchesMaterial(intake, { ...unknown, missingItems: [bad] })).toBe(false)
    for (const field of ['owner', 'id', 'version', 'digest']) {
      const p = field === 'digest' ? { ...evidence, digest: bad } : { ...evidence, ref: { ...evidence.ref, [field]: bad } }
      const missing = { ...row, asKnownCut: cut.map(item => item === evidence ? p : item) }
      expect(matchesMaterial(intake, missing)).toBe(false)
      expect(matchesMaterial(intake, { ...missing, binding: { ...row.binding, transitionRef: p },
        application: { ...row.application, transition: p } })).toBe(false)
    }
  }
  for (const change of [{ asKnownCut: [] }, { asKnownCut: cut.slice(1) }, { asKnownCut: [...cut, stock] },
    { asKnownCut: cut.map(p => p === evidence ? { ...p, digest: 'e'.repeat(64) } : p) },
    { asKnownCut: cut.map(p => p === stock ? source('OTHER', stock.ref.id) : p) },
    { observationRef: source('OTHER', 'a'.repeat(64)) }, { missingItems: ['缺页'] }])
    expect(matchesMaterial(intake, { ...row, ...change })).toBe(false)
  for (const change of [{ missingItems: [] }, { missingScopes: [] }, { missingScopes: [{ ...scope, ranges: [] }] },
    { missingScopes: [{ ...scope, scopeId: 'wrong' }] }])
    expect(matchesMaterial(intake, { ...unknown, ...change })).toBe(false)
})

it('观察切点随刷新替换，部分或未知按服务端范围与缺失项展示', async () => {
  const partial = { ...row, observationRef: source('MAT', 'f'.repeat(64)), knowledge: 'PARTIAL', net: null,
    asKnownCut: cut.map(p => p.ref.id === 'authority' ? source('MES_MAT', 'authority', '2') : p),
    missingScopes: [scope], missingItems: ['退料范围尚未确认'] }
  read.mockResolvedValueOnce([row]).mockResolvedValueOnce([row]).mockResolvedValueOnce([partial]).mockResolvedValueOnce([unknown])
  const view = panel()
  const refresh = async () => { await view.get('button').trigger('click'); await flushPromises() }
  await refresh()
  expect(view.text()).toContain('本次观察切点')
  expect(view.text()).toContain(row.observationRef.ref.id)
  for (const p of cut) {
    expect(view.text()).toContain(p.ref.owner)
    expect(view.text()).toContain(p.ref.id)
    expect(view.text()).toContain(p.digest)
  }
  expect(view.text()).not.toContain('未知范围')
  await refresh()
  expect(view.text()).toContain('观察切点未变')
  await refresh()
  expect(view.text()).toContain('观察切点已更新')
  expect(view.text()).toContain('部分已知')
  expect(view.text()).toContain('退料范围尚未确认')
  expect(view.text()).toContain('piece [0, 60)')
  expect(view.text()).not.toContain('40.00000001')
  await refresh()
  expect(view.text()).toContain('未知范围')
  expect(view.text()).toContain('材料事实页缺失')
  expect(view.text()).toContain(unknown.observationRef.ref.id)
  expect(view.text()).not.toContain('退料范围尚未确认')
  expect(view.text()).not.toContain(partial.observationRef.ref.id)
  view.unmount()
})

it('切换后重新读取同一快照，迟到切点和错误不能覆盖新观察', async () => {
  for (const fail of [false, true]) {
    let finish = () => {}
    read.mockReturnValueOnce(new Promise((resolve, reject) => { finish = () => fail ? reject(new Error()) : resolve([row]) }))
      .mockResolvedValueOnce([unknown])
    const view = panel()
    await view.get('button').trigger('click')
    await view.setProps({ intake: { ...intake, snapshotId: id(10) } })
    await view.setProps({ intake })
    await view.get('button').trigger('click')
    await flushPromises()
    finish()
    await flushPromises()
    expect(view.text()).toContain(unknown.observationRef.ref.id)
    expect(view.text()).not.toContain('40.00000001')
    expect(view.text()).not.toContain('请稍后')
    view.unmount()
  }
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
