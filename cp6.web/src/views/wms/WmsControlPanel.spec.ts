import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { AUTH_EPOCH, AUTH_EVENT, identityStamp } from '@/auth/identity'
import Panel from './WmsControlPanel.vue'
import { controlMatch, sameRef, type Intent } from './wmsControl'

const http = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn() }))
vi.mock('@/api/http', () => ({ default: http }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => true }) }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
const id = 'deadbeef-0000-4000-8000-000000000001'
const changeId = 'badebeef-0000-4000-8000-000000000002'
const targetKey = 'warehouse/W1/feature-changes'
const reference = { id: 'W1', version: '1', owner: 'WMS-MASTER-01', digest: 'a'.repeat(64) }
const ctx = { warehouseCd: 'W1', targetKey, contextRef: { ...reference, owner: 'WMS-CTRL-01' },
  warehouseRef: reference, featurePolicyRef: { ...reference, owner: 'WMS-CTRL-01' }, effectiveRevision: 'ABSENT/0',
  effectiveValues: { productionMoveEnabled: false, serialLpnEnabled: false, scanRetentionDays: 180 } }
const receipt = { command: 'create-feature-change', operationId: id.toUpperCase(), changeId, inputDigest: 'a'.repeat(64),
  targetKey, code: 'DRAFT', changeRevision: changeId + '/1', terminal: true }
const storage = 'cp6.ctrl.v3.feature'
let view: ReturnType<typeof mount> | undefined
function render(mode: 'feature' | 'role' = 'feature') { view = mount(Panel, { props: { mode } }); return view }
beforeEach(() => { localStorage.clear(); sessionStorage.clear(); http.get.mockReset().mockResolvedValue(ctx)
  http.post.mockReset(); http.put.mockReset() })
afterEach(() => { view?.unmount(); view = undefined })
it('拒绝任一侧缺失字段和错误来源，按值比较操作编号', () => {
  const intent: Intent = { action: receipt.command, stamp: identityStamp(), state: 'UNKNOWN',
    envelope: { operationId: id, contractVersion: 'S1-WMS-CTRL-3', targetKey, expectedRevision: null, body: {} } }
  expect(controlMatch(intent, receipt)).toBe(true)
  for (const bad of [undefined, null, '', Number.NaN]) {
    expect(controlMatch(intent, { ...receipt, targetKey: bad })).toBe(false)
    expect(controlMatch({ ...intent, envelope: { ...intent.envelope, targetKey: bad as string } }, { ...receipt, targetKey: bad })).toBe(false)
    expect(sameRef({ ...reference, version: bad }, { ...reference, version: bad }, reference.owner)).toBe(false)
    expect(sameRef(reference, { ...reference, digest: bad }, reference.owner)).toBe(false)
  }
  expect(sameRef({}, {}, reference.owner)).toBe(false)
  expect(sameRef(reference, reference, 'SYS-IAM')).toBe(false)
  expect(controlMatch(intent, { ...receipt, operationId: changeId })).toBe(false)
})
async function fill() {
  const panel = render()
  await panel.get('[data-warehouse]').setValue('W1')
  await panel.get('[data-load]').trigger('click')
  await flushPromises()
  await panel.get('[data-move]').setValue(true)
  await panel.get('[data-reason]').setValue('模拟变更')
  await panel.get('[data-ticket]').setValue('SIM-25')
  return panel
}
it('在途卸载并以同一身份重挂后只查询原键，旧回包失效', async () => {
  let late!: (result: unknown) => void
  http.post.mockImplementation(() => new Promise(resolve => { late = resolve }))
  const panel = await fill()
  await panel.get('[data-create]').trigger('click')
  const saved = JSON.parse(sessionStorage.getItem(storage)!)
  expect(saved.stamp).toBe(identityStamp())
  expect(saved.state).toBe('UNKNOWN')
  expect(saved.envelope).toEqual(http.post.mock.calls[0]![1])
  panel.unmount()
  http.get.mockRejectedValueOnce({ response: { status: 404 } })
  const current = render()
  await flushPromises()
  expect(http.get.mock.calls.at(-1)![0]).toContain(saved.envelope.operationId)
  expect(current.find('[data-create]').exists()).toBe(false)
  late({ ...receipt, operationId: saved.envelope.operationId })
  await flushPromises()
  expect(sessionStorage.getItem(storage)).not.toBeNull()
  expect(http.post).toHaveBeenCalledTimes(1)
  localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
  window.dispatchEvent(new Event(AUTH_EVENT))
  expect(sessionStorage.getItem(storage)).toBeNull()
})
it('确定回滚才允许同体重试，改稿产生新键，异体冲突只查原件', async () => {
  http.post.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
    .mockRejectedValueOnce({ response: { status: 409, data: { message: 'FEATURE-REVISION-CONFLICT' } } })
    .mockRejectedValueOnce({ response: { status: 409, data: { message: 'WMS_CONTROL_INPUT_CONFLICT' } } })
  const panel = await fill()
  await panel.get('[data-create]').trigger('click')
  await flushPromises()
  await panel.get('[data-retry]').trigger('click')
  await flushPromises()
  expect(http.post.mock.calls[0]![1]).toEqual(http.post.mock.calls[1]![1])
  await panel.get('[data-edit]').trigger('click')
  await panel.get('[data-reason]').setValue('修改草稿')
  await panel.get('[data-create]').trigger('click')
  await flushPromises()
  expect(http.post.mock.calls[2]![1].operationId).not.toBe(http.post.mock.calls[0]![1].operationId)
  expect(panel.find('[data-retry]').exists()).toBe(false)
  expect(panel.find('[data-recover]').exists()).toBe(true)
})
it('按角色比较删除项，确认后整组撤销，切换页签使旧请求失效', async () => {
  const panel = render('role')
  http.get.mockResolvedValueOnce({ roleId: 73, roleRef: { ...reference, owner: 'SYS-IAM' },
    delegationRef: { ...reference, owner: 'SYS-IAM' }, iamEpoch: 'epoch', scopeRevision: 'scope-1',
    grantItems: [{ warehouseCd: 'W1', areaCd: '' }] })
  await panel.get('[data-role]').setValue(73)
  await panel.get('[data-load]').trigger('click')
  await flushPromises()
  await panel.get('[data-remove]').trigger('click')
  expect(panel.text()).toContain('移除 W1')
  expect(panel.get('[data-save]').attributes('disabled')).toBeDefined()
  await panel.get('[data-confirm]').setValue(true)
  await panel.get('[data-reason]').setValue('撤销仓库')
  http.put.mockImplementation(() => new Promise(() => {}))
  await panel.get('[data-save]').trigger('click')
  expect(http.put.mock.calls[0]![1].body.grantItems).toEqual([])
  expect(http.put.mock.calls[0]![1].expectedRevision).toBe('scope-1')
  expect(JSON.parse(sessionStorage.getItem('cp6.ctrl.v3.role')!).state).toBe('UNKNOWN')
})
