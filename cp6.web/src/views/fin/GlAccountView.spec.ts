import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { identityStamp } from '@/auth/identity'
import { effectScope, ref } from 'vue'
import { glDraftSubmission } from '@/auth/glAccountRecovery'
import View from './GlAccountView.vue'

const api = vi.hoisted(() => ({
  options: vi.fn(), roots: vi.fn(), original: vi.fn(), execute: vi.fn(), detail: vi.fn(),
}))
vi.mock('@/api/fin/glAccountWorkflow', () => ({ glWorkflow: api }))

const slot = 'cp6-fin-gl-operation-pending'
const first = { environmentId: '模拟环境', tenantId: '模拟租户', legalEntityKey: '法人', ledgerKey: '一', mode: 'DEMO' }
const second = { ...first, ledgerKey: '二' }
const operationRef = '7f45387f-0d0d-428d-adaa-ff3641496e12'
const terminal = { kind: 'DRAFTS_CREATED', rootId: null, operationRef }
const board = { canCreate: true, canImport: false, canReadDetails: true, canReadHistory: true, rows: [] }
let view: VueWrapper | undefined

function locator(scope = second) { return { identity: identityStamp(), scope: JSON.stringify(scope), operationRef } }
function cache(value: unknown) { sessionStorage.setItem(slot, JSON.stringify(value)) }
function saved() { return JSON.parse(sessionStorage.getItem(slot) ?? 'null') }
async function open() {
  view = mount(View, { global: { stubs: {
    RouterLink: true, ElCard: { template: '<section><slot /></section>' },
    ElButton: { props: ['disabled', 'loading'], template: '<button :disabled="disabled || loading"><slot /></button>' },
    ElAlert: { props: ['title'], template: '<p>{{ title }}</p>' }, ElEmpty: true,
    ElDialog: true, ElTable: true, ElTableColumn: true, ElTag: true, GlAccountDraftEditor: true,
  } } })
  await flushPromises()
}
const createButton = () => view!.findAll('button').find(b => b.text() === '新建科目')!

beforeEach(() => {
  vi.resetAllMocks()
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  localStorage.clear()
  localStorage.setItem('cp6_authed', '1')
  sessionStorage.clear()
  setActivePinia(createPinia())
  api.options.mockResolvedValue({ choices: [first, second].map(scope => ({ scope, contextToken: scope.ledgerKey })) })
  api.roots.mockResolvedValue(board)
})
afterEach(() => { view?.unmount(); view = undefined; vi.useRealTimers() })

it('只持定位器时自动选回原账套，查询期间锁写，确定回执按原键清理并显示', async () => {
  cache(locator())
  let finish!: (result: typeof terminal) => void
  api.original.mockImplementation(() => new Promise(resolve => { finish = resolve }))
  await open()
  expect(api.original).toHaveBeenCalledWith('二', operationRef)
  expect(createButton().element.disabled).toBe(true)
  finish(terminal)
  await flushPromises()
  expect(saved()).toBeNull()
  expect(view!.text()).toContain('已导入草稿')
  expect(createButton().element.disabled).toBe(false)
  expect(api.execute).not.toHaveBeenCalled()
})

it('遇到 503、未观察到原件及未知结果按退避查询，期间不重复写', async () => {
  cache(locator())
  api.original.mockRejectedValueOnce({ response: { status: 503 } })
    .mockResolvedValueOnce({ kind: 'NOT_OBSERVED', operationRef })
    .mockResolvedValueOnce({ kind: 'OUTCOME_UNKNOWN', operationRef })
    .mockResolvedValueOnce(terminal)
  await open()
  for (const [i, delay] of [5000, 10000, 20000].entries()) {
    expect(saved()).toEqual(locator())
    expect(createButton().element.disabled).toBe(true)
    await vi.advanceTimersByTimeAsync(delay - 1)
    expect(api.original).toHaveBeenCalledTimes(i + 1)
    await vi.advanceTimersByTimeAsync(1)
    await flushPromises()
  }
  expect(api.original).toHaveBeenCalledTimes(4)
  expect(saved()).toBeNull()
  expect(api.execute).not.toHaveBeenCalled()
})

it('发布确认丢失后刷新空白页面，从原回执恢复准确科目详情', async () => {
  const rootId = '5f45387f-0d0d-428d-adaa-ff3641496e12'
  cache(locator())
  api.original.mockResolvedValue({operationRef,rootId,kind:'RELEASED'})
  await open()
  expect(api.detail).toHaveBeenCalledWith('二',rootId)
  expect(api.execute).not.toHaveBeenCalled()
})

it('确定性 403 仅清理匹配的原键', async () => {
  cache(locator())
  api.original.mockRejectedValue({ response: { status: 403, data: { message: 'RECEIPT_WITHHELD' } } })
  await open()
  expect(saved()).toBeNull()
  expect(view!.text()).toContain('原回执暂不展示')
  await vi.advanceTimersByTimeAsync(30000)
  expect(api.original).toHaveBeenCalledTimes(1)
})

it.each(['拒绝', '成功'])('迟到的%s不能误清后来登记的另一原键', async outcome => {
  cache(locator())
  let finish!: () => void
  api.original.mockImplementationOnce(() => new Promise((resolve, reject) => {
    finish = () => outcome === '拒绝' ? reject({ response: { status: 409 } }) : resolve(terminal)
  }))
  await open()
  const replacement = { ...locator(), operationRef: '7f45387f-0d0d-428d-adaa-ff3641496e13' }
  cache(replacement)
  finish()
  await flushPromises()
  expect(saved()).toEqual(replacement)
  expect(view!.text()).not.toContain('已导入草稿')
})

it.each(['主体', '租户', '环境'])('不查询其他%s的原键', async mismatch => {
  const foreign = locator()
  if (mismatch === '主体') foreign.identity = '其他身份'
  else foreign.scope = JSON.stringify({ ...second, [mismatch === '租户' ? 'tenantId' : 'environmentId']: '其他' })
  cache(foreign)
  await open()
  expect(api.original).not.toHaveBeenCalled()
  expect(saved()).toEqual(mismatch === '主体' ? null : foreign)
})

it('冷启动丢弃其他身份留存的原正文', async () => {
  cache({ identity:'上一身份',scope:JSON.stringify(second),command:{operationRef,kind:'import-template',reason:'原私有原因'} })
  await open()
  expect(saved()).toBeNull()
  expect(api.original).not.toHaveBeenCalled()
})

it('已知回滚用原键原体重试，再次结果未知时只能恢复原记录', async () => {
  const command = { kind:'create', operationRef, rootId:null, reason:'核对旧科目' }
  cache({ identity:identityStamp(),scope:JSON.stringify(second),command,knownRollback:true })
  api.original.mockResolvedValue({kind:'NOT_OBSERVED',operationRef})
  api.execute.mockRejectedValueOnce({response:{status:503,data:{message:'TECHNICAL_RETRY'}}})
    .mockResolvedValueOnce({kind:'OUTCOME_UNKNOWN',operationRef})
  await open()
  const retry = () => view!.findAll('button').find(b=>b.text()==='按原请求重试')!.trigger('click')
  await retry(); await flushPromises()
  expect(saved()).toMatchObject({knownRollback:true,command})
  expect(view!.text()).toContain('本次操作已回滚')
  await retry(); await flushPromises()
  expect(api.execute.mock.calls).toEqual([['二',command],['二',command]])
  expect(saved().knownRollback).toBeUndefined()
  expect(view!.text()).not.toContain('修改后重新提交')
})

it('清空或替换草稿后同内容重录仍使旧提交失效', () => {
  const scope = effectScope()
  scope.run(() => {
    const draft = ref({code:'原科目',reason:'核对'})
    const marker = glDraftSubmission(() => draft.value)
    marker.bind(operationRef)
    draft.value.reason = ''
    draft.value.reason = '核对'
    expect(marker.matches(operationRef)).toBe(false)
    marker.bind(operationRef)
    draft.value = {...draft.value}
    expect(marker.matches(operationRef)).toBe(false)
  })
  scope.stop()
})

it.each(['原键', '对象'])('收到不匹配的%s时保留原请求，仅重查', async mismatch => {
  const { identity, scope } = locator()
  const record = { identity, scope, command: { operationRef, rootId: '当前科目' } }
  cache(record)
  api.original.mockResolvedValue({ kind: 'RELEASED', rootId: mismatch === '对象' ? '另一科目' : '当前科目',
    operationRef: mismatch === '原键' ? '另一操作' : operationRef })
  await open()
  expect(saved()).toEqual(record)
  expect(view!.find('section[aria-label="原操作回执"]').exists()).toBe(false)
  await vi.advanceTimersByTimeAsync(5000)
  expect(api.original).toHaveBeenCalledTimes(2)
  expect(api.execute).not.toHaveBeenCalled()
})

it('历史读权被撤回时清除命令正文，直到重新取得读权才查询', async () => {
  const { identity, scope } = locator()
  cache({ identity, scope, command: { operationRef, rootId: '模拟科目', reason: '私有' } })
  api.roots.mockResolvedValueOnce({ ...board, canReadHistory: false }).mockResolvedValue(board)
  api.original.mockResolvedValue(terminal)
  await open()
  expect(saved()).toEqual(locator())
  expect(api.original).not.toHaveBeenCalled()
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  await flushPromises()
  expect(api.original).toHaveBeenCalledWith('二', operationRef)
  expect(saved()).toBeNull()
})

it('旧命令在权限事件后只保留定位器，过期响应丢弃，卸载停止重查', async () => {
  const { identity, scope } = locator()
  cache({ identity, scope, command: { operationRef, rootId: '模拟科目', reason: '模拟私有原因' } })
  let firstRead!: (value: typeof terminal) => void
  api.original.mockImplementationOnce(() => new Promise(r => { firstRead = r }))
    .mockRejectedValue({ response: { status: 503 } })
  await open()
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  expect(saved()).toEqual(locator())
  firstRead(terminal)
  await flushPromises()
  expect(api.original).toHaveBeenCalledTimes(2)
  expect(view!.text()).not.toContain('已导入草稿')
  view!.unmount()
  view = undefined
  await vi.advanceTimersByTimeAsync(60000)
  expect(api.original).toHaveBeenCalledTimes(2)
  expect(saved()).toEqual(locator())
})
