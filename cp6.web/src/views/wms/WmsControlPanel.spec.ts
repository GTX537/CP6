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
  targetKey, code: 'DRAFT', changeRevision: changeId + '/1', terminal: true,
  requestSnapshotRef: { ...ctx.contextRef, id: changeId } }
const storage = 'cp6.ctrl.v3.feature'
let view: ReturnType<typeof mount> | undefined
function render(mode: 'feature' | 'role' = 'feature') { view = mount(Panel, { props: { mode } }); return view }
beforeEach(() => { localStorage.clear(); sessionStorage.clear(); http.get.mockReset().mockResolvedValue(ctx)
  http.post.mockReset(); http.put.mockReset() })
afterEach(() => { view?.unmount(); view = undefined })
it('拒绝任一侧缺失字段和错误来源，按值比较操作编号', () => {
  const intent: Intent = { action: receipt.command, stamp: identityStamp(), state: 'UNKNOWN',
    envelope: { operationId: id, contractVersion: 'S1-WMS-CTRL-3', targetKey, expectedRevision: null,
      body: { warehouseRef:reference,baseContextRef:ctx.contextRef,featurePolicyRef:ctx.featurePolicyRef } } }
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
  expect(controlMatch(intent, { ...receipt, code:'APPLIED',newRevision:'f8' })).toBe(false)
  expect(controlMatch(intent, { ...receipt, code:'PREPARED' })).toBe(false)
  expect(controlMatch(intent, { ...receipt, terminal:false })).toBe(false)
  expect(controlMatch(intent, { ...receipt, requestSnapshotRef:undefined })).toBe(false)
  expect(controlMatch(intent, { ...receipt, requestSnapshotRef:{...receipt.requestSnapshotRef,id} })).toBe(false)
})
it('按命令核对终态、原件、前后版本和门，缺失或错配只保留原键', () => {
  const target = 'feature-changes/' + changeId
  const snapshot = receipt.requestSnapshotRef, gate = { ...snapshot,id }
  const intent = (action:string, body:Record<string,unknown> = {}): Intent => ({
    action, stamp:identityStamp(), state:'UNKNOWN', envelope:{ operationId:id, contractVersion:'S1-WMS-CTRL-3',
      expectedRevision:changeId+'/3', targetKey:target, body:{ requestSnapshotRef:snapshot,...body } } })
  const result = (command:string,code:string) => ({ operationId:id, targetKey:target,changeId,command,code,
    changeRevision:changeId+'/4',terminal:true,inputDigest:receipt.inputDigest })
  const submit = 'submit-feature-approval', prepare = 'prepare-feature-drain', apply = 'apply-feature-change'
  const cancel = 'cancel-feature-change', release = 'release-feature-drain'
  const evidence = { decisionRef:{...gate,owner:'Main Workflow'},baseRevision:'f7',prerequisiteSnapshotRef:snapshot }
  const submission = { ...result(submit,'SUBMITTED'),submissionId:id }
  expect(controlMatch(intent(submit,{prerequisiteSnapshotRef:snapshot}),submission)).toBe(true)
  expect(controlMatch(intent(submit),{...submission,submissionId:null})).toBe(false)
  const prepared = { ...result(prepare,'PREPARED'),submissionId:id,drainRef:gate }
  expect(controlMatch(intent(prepare,evidence),prepared)).toBe(true)
  expect(controlMatch(intent(prepare,evidence),{ ...prepared,drainRef:null })).toBe(false)
  expect(controlMatch(intent(cancel),result(cancel,'CANCELLED'))).toBe(true)
  expect(controlMatch(intent(cancel),result(cancel,'SUBMITTED'))).toBe(false)
  const applied = { ...result(apply,'APPLIED'),submissionId:id,drainRef:gate,newRevision:'f8',configurationEpoch:'epoch',
    before:{...gate,version:'f7'},after:{...gate,version:'f8'},successor:snapshot,drainOutcome:'DRAINED' }
  const applying = intent(apply,{ ...evidence,drainBindingRef:gate })
  expect(controlMatch(applying,applied)).toBe(true)
  for (const field of ['submissionId','after','before','drainRef','successor','configurationEpoch','drainOutcome','newRevision']) {
    for (const invalid of [null,undefined,'']) expect(controlMatch(applying,{ ...applied,[field]:invalid })).toBe(false)
  }
  expect(controlMatch(applying,{ ...applied,after:{...applied.after,owner:'other'} })).toBe(false)
  expect(controlMatch(applying,{ ...applied,drainRef:{...gate,version:'2'} })).toBe(false)
  expect(controlMatch(applying,{ ...applied,changeRevision:id+'/4' })).toBe(false)
  const failed = { ...result(apply,'FAILED_NO_EFFECT'),terminal:false,changeRevision:changeId+'/3',
    drainRef:gate,submissionId:id,rollbackRef:gate }
  expect(controlMatch(applying,failed)).toBe(true)
  expect(controlMatch(applying,{ ...failed,rollbackRef:undefined })).toBe(false)
  expect(controlMatch(applying,{ ...failed,terminal:true })).toBe(false)
  const releasing = intent(release,{ drainBindingRef:gate,expectedGateHead:gate })
  const released = { ...result(release,'RELEASED'),submissionId:id,drainRef:gate,successor:snapshot,drainOutcome:'RELEASED' }
  expect(controlMatch(releasing,released)).toBe(true)
  expect(controlMatch(releasing,{...released,drainRef:{...gate,digest:'b'.repeat(64)}})).toBe(false)
  expect(controlMatch(releasing,{...released,successor:undefined})).toBe(false)
})
it('角色回执只接受本角色、同版范围和本操作的差异原件', () => {
  const roleTarget='role/73', grant={warehouseCd:'W1',areaCd:''}
  const intent:Intent={action:'replace-role-scopes',stamp:identityStamp(),state:'UNKNOWN',
    envelope:{operationId:id,targetKey:roleTarget,contractVersion:'S1-WMS-CTRL-3',expectedRevision:'r1',body:{grantItems:[grant]}}}
  const result={operationId:id,roleId:73,code:'APPLIED',scopeRevision:'r2',before:[],after:[grant],
    scopeRef:{...ctx.contextRef,id:roleTarget,version:'r2'},diffRef:{...ctx.contextRef,id}}
  expect(controlMatch(intent,result)).toBe(true)
  expect(controlMatch(intent,{...result,scopeRef:{...result.scopeRef,id:'role/72'}})).toBe(false)
  expect(controlMatch(intent,{...result,scopeRevision:'r1'})).toBe(false)
  expect(controlMatch(intent,{...result,diffRef:{...result.diffRef,id:changeId}})).toBe(false)
  expect(controlMatch(intent,{...result,before:undefined})).toBe(false)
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
it('写前 400 保留可编辑草稿和原因，改稿新键，错命令成功与查询拒绝均不能解锁', async () => {
  const invalid = {response:{status:400,data:{code:400,message:'WMS_CONTROL_INVALID'}}}
  http.post.mockRejectedValueOnce(invalid).mockImplementationOnce((_url,e) => Promise.resolve({
    ...receipt,operationId:e.operationId,code:'APPLIED',newRevision:'f8' }))
  const panel = await fill()
  await panel.get('[data-days]').setValue(29)
  await panel.get('[data-create]').trigger('click')
  await flushPromises()
  expect(panel.text()).toContain('30 至 3650')
  expect(sessionStorage.getItem(storage)).toBeNull()
  expect((panel.get('[data-reason]').element as HTMLInputElement).value).toBe('模拟变更')
  await panel.get('[data-days]').setValue(30)
  await panel.get('[data-create]').trigger('click')
  await flushPromises()
  const active = http.post.mock.calls[1]![1]
  expect(active.operationId).not.toBe(http.post.mock.calls[0]![1].operationId)
  expect(active.body.targetValues.scanRetentionDays).toBe(30)
  http.get.mockRejectedValueOnce(invalid)
  await panel.get('[data-recover]').trigger('click')
  await flushPromises()
  expect(JSON.parse(sessionStorage.getItem(storage)!).envelope).toEqual(active)
  expect(panel.find('[data-create]').exists()).toBe(false)
})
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
it('失效申请仅凭原门、原操作和封止原件申请收尾，失联后不再次释放', async () => {
  const panel = render()
  const key = {command:'prepare-feature-drain',targetKey:'feature-changes/'+changeId,contractVersion:'S1-WMS-CTRL-3',operationId:id}
  const gate = {...ctx.contextRef,id}, closure = {owner:'WMS-CTRL-01',typeName:'FeatureApplicationReceipt'}
  const request = {snapshotRef:receipt.requestSnapshotRef,changeId,body:{warehouseCd:'W1',targetValues:ctx.effectiveValues}}
  http.get.mockResolvedValueOnce({ ...ctx,activeChangeRef:receipt.requestSnapshotRef }).mockResolvedValueOnce({
    effective:ctx,change:{request,revision:changeId+'/5',application:'STALE',drainKey:key,drainRef:gate,decision:'APPROVED'},
    closureOriginal:closure,drain:{state:'PREPARED',openIntentCount:0},prerequisites:{coverage:'COMPLETE'},propagation:{} })
  await panel.get('[data-warehouse]').setValue('W1')
  await panel.get('[data-load]').trigger('click')
  await flushPromises()
  http.post.mockRejectedValueOnce(new Error('模拟中断'))
  await panel.get('[data-release]').trigger('click')
  await flushPromises()
  expect(http.post.mock.calls[0]![0]).toBe('/wms/controls/feature-changes/'+changeId+'/drain-releases')
  expect(http.post.mock.calls[0]![1]).toMatchObject({expectedRevision:changeId+'/5',body:{
    originalDrainKey:key,drainBindingRef:gate,expectedGateHead:gate,closureOriginal:closure }})
  http.get.mockRejectedValueOnce({response:{status:404}})
  await panel.get('[data-recover]').trigger('click')
  await flushPromises()
  expect(panel.find('[data-release]').exists()).toBe(false)
  expect(http.post).toHaveBeenCalledTimes(1)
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

const roleStorage = 'cp6.ctrl.v3.role'
const delegationChanged = { response: { status: 409, data: { code: 409, message: 'SCOPE-AUTHORITY-CHANGED' } } }
async function saveAreaDraft(response: unknown) {
  const panel = render('role')
  const ref = { ...reference, owner: 'SYS-IAM' }
  const initial = { roleId: 2, roleRef: ref, delegationRef: ref, iamEpoch: 'epoch-1',
    scopeRevision: 'r1', grantItems: [{ warehouseCd: 'W1', areaCd: 'A' }] }
  http.get.mockResolvedValueOnce(initial)
  await panel.get('[data-load]').trigger('click')
  await flushPromises()
  await panel.get('input[placeholder="整仓"]').setValue('B')
  await panel.get('[data-reason]').setValue('库区调整')
  await panel.get('[data-confirm]').setValue(true)
  http.put.mockRejectedValueOnce(response)
  await panel.get('[data-save]').trigger('click')
  await flushPromises()
  return { panel, initial, sent: http.put.mock.calls[0]![1] }
}
it('范围保存明确返回委派版本变化时，可以保留草稿、重读并重新确认', async () => {
  const { panel, initial, sent } = await saveAreaDraft(delegationChanged)
  expect(panel.get('[role=status]').text()).toContain('委派版本')
  expect(panel.text()).toContain('读取范围')
  expect(panel.find('[data-recover]').exists()).toBe(false)
  expect(JSON.parse(sessionStorage.getItem(roleStorage)!)).toMatchObject({ state: 'ROLLED_BACK', envelope: sent })
  await panel.get('[data-edit]').trigger('click')
  expect(sessionStorage.getItem(roleStorage)).toBeNull()
  http.get.mockResolvedValueOnce({ ...initial, scopeRevision: 'r2', iamEpoch: 'epoch-2' })
  await panel.get('[data-load]').trigger('click')
  await flushPromises()
  expect((panel.get('[data-reason]').element as HTMLInputElement).value).toBe('库区调整')
  expect(panel.text()).toContain('新增 W1 / B')
  expect(panel.get('[data-save]').attributes('disabled')).toBeDefined()
  await panel.get('[data-confirm]').setValue(true)
  await panel.get('[data-save]').trigger('click')
  await flushPromises()
  const next = http.put.mock.calls[1]![1]
  expect(next.operationId).not.toBe(sent.operationId)
  expect(next).toMatchObject({ expectedRevision: 'r2', body: { expectedIamEpoch: 'epoch-2', grantItems: sent.body.grantItems } })
})
it('范围保存结果未知时，查询返回委派版本变化仍只保留原操作', async () => {
  const { panel, sent } = await saveAreaDraft({ response: { status: 503, data: { message: 'WMS_CONTROL_OUTCOME_UNKNOWN' } } })
  http.get.mockRejectedValueOnce(delegationChanged)
  await panel.get('[data-recover]').trigger('click')
  await flushPromises()
  expect(JSON.parse(sessionStorage.getItem(roleStorage)!)).toMatchObject({ state: 'UNKNOWN', envelope: sent })
  expect(panel.find('[data-edit]').exists()).toBe(false)
  expect(panel.find('[data-retry]').exists()).toBe(false)
  expect(http.put).toHaveBeenCalledTimes(1)
})
it('工作流版本变化仍提示核对审批依据', async () => {
  const panel = await fill()
  http.post.mockRejectedValueOnce({ response: { status: 409, data: { code: 409, message: 'SCOPE_AUTHORITY_CHANGED' } } })
  await panel.get('[data-create]').trigger('click')
  await flushPromises()
  expect(panel.get('[role=status]').text()).toContain('审批依据')
  expect(panel.text()).not.toContain('委派版本')
})
