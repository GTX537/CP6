// @vitest-environment jsdom
import { createApp, nextTick, type App } from 'vue'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import AssetCategoryView from './AssetCategoryView.vue'
import AssetCardView from './AssetCardView.vue'

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), stamp: 'sim' }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/api/fin/fin', () => ({ glAccountApi: { list: async () => ({ data: [] }) } }))
vi.mock('element-plus', () => ({ ElMessage: {}, ElMessageBox: {} }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'asset-auth', identityStamp: () => api.stamp }))

const id = 'adefbcda-ab56-44e9-a7bb-df52dbb3efc1'
const scope = { tenantId: id, environmentId: id, legalEntityKey: 'SIM', ledgerKey: 'ONE', mode: 'REAL' }
let app: App | undefined
let host: HTMLDivElement
function mount(category: boolean) {
  app = createApp(category ? AssetCategoryView : AssetCardView)
  app.component('ElTable', { render: () => null })
  app.config.warnHandler = () => {}
  app.directive('permission', {})
  app.directive('loading', {})
  app.mount(host)
}
beforeEach(() => {
  sessionStorage.clear()
  vi.resetAllMocks()
  api.stamp = 'sim'
  api.get.mockImplementation(async (url: string) => url.endsWith('/options')
    ? { choices: [{ contextToken: id, scope }] } : { data: [] })
  host = document.createElement('div')
  document.body.appendChild(host)
})
afterEach(() => { app?.unmount(); app = undefined; host.remove() })
function button(action: string) {
  const el = host.querySelector<HTMLButtonElement>('[data-controlled="' + action + '"]')
  expect(el, action).toBeTruthy()
  return el!
}
it.each([true, false])('类别和卡片从原页面打开受控登记 %s', async category => {
  mount(category)
  button('open').click()
  await nextTick()
  expect(host.textContent).toContain('原命令')
})

import { accepts, exactRef, readIntent, type Intent } from './assetControl'
import { buildDraft } from './assetControlForm'

const account = { owner: 'FIN-MASTER', id, version: id, digest: 'a'.repeat(64), purpose: 'FIN_MASTER_VERSION' }
it.each(['owner', 'id', 'version', 'digest', 'purpose'])('准确引用要求双方均有 %s，拒绝缺件与错 Owner', key => {
  const missing: Record<string, unknown> = { ...account }
  delete missing[key]
  expect(exactRef(missing, missing, account.owner)).toBe(false)
  expect(exactRef(missing, account, account.owner)).toBe(false)
  expect(exactRef(account, missing, account.owner)).toBe(false)
  for (const value of ['', null, undefined, Number.NaN]) {
    const invalid = { ...account, [key]: value }
    expect(exactRef(invalid, invalid, account.owner)).toBe(false)
  }
  expect(exactRef(account, account, 'Finance Asset')).toBe(false)
  expect(exactRef(account, { ...account, id: id.toUpperCase() }, account.owner)).toBe(true)
})
it('显式零保留，改为继承后不携带原覆盖值，期初与新登记不混用', () => {
  const base = { registration: 'NEW_REGISTER', salvageMode: 'RATE', salvageRate: '0', kind: 'RECOGNITION_FACT', locator: 'SIM' }
  expect(buildDraft('card', base)).toMatchObject({ card: { salvageRate: '0', recognition: { locator: 'SIM' } } })
  const value = buildDraft('card', { ...base, registration: 'OPENING_IMPORT', salvageMode: 'INHERIT', accumulated: '0', fulfilledPeriods: '0' })
  expect(value).toMatchObject({ card: { opening: { accumulated: '0', fulfilledPeriods: 0 } } })
  expect(value).not.toHaveProperty('card.salvageRate')
  expect(value).not.toHaveProperty('card.recognition')
})
const input = { code: 'A', name: '模拟类别', method: '1', lifeMonths: '120', salvageRate: '0', assetAccount: id,
  accumulatedAccount: id, expenseAccount: id, effectiveDate: '2027-01-01', policyId: id }
const echo = (e: Intent) => ({ commandId: e.command.commandId, id, rv: 'rv', revision: '1', state: 'DRAFT',
  originalRouteKey: 'category/create', intent: e.command })
it('同缺或异体原值、范围、原键和身份不能当作原回执', () => {
  const entry: Intent = { stamp: 'sim', kind: 'category', action: 'create', context: id, outcome: 'UNKNOWN',
    command: { scope, commandId: id, id, expectedHead: 'first', reason: '模拟', draft: buildDraft('category', input) } }
  expect(accepts(entry, echo(entry))).toBe(true)
  expect(accepts(entry, { ...echo(entry), id: id.toUpperCase() })).toBe(true)
  expect(accepts(entry, { ...echo(entry), originalRouteKey: 'card/create' })).toBe(false)
  expect(accepts(entry, { ...echo(entry), intent: { ...entry.command, reason: '其他' } })).toBe(false)
  expect(accepts(entry, { ...echo(entry), intent: { ...entry.command, scope: { ...scope, ledgerKey: 'OTHER' } } })).toBe(false)
  const broken = structuredClone(entry)
  delete (broken.command.draft!.category as Record<string, unknown>).salvageRate
  expect(accepts(broken, echo(broken))).toBe(false)
  expect(accepts(entry, echo(broken))).toBe(false)
})

async function fill(key: string, value: string) {
  const el = host.querySelector<HTMLInputElement>('[data-field="' + key + '"]')!
  el.value = value
  el.dispatchEvent(new Event(el.tagName === 'SELECT' ? 'change' : 'input', { bubbles: true }))
  await nextTick()
}
async function enter() {
  api.get.mockImplementation(async (url: string) => {
    if (url.endsWith('/options')) return { choices: [{ contextToken: id, scope }] }
    if (url.endsWith('/history')) return { items: [], scope, hasMore: false }
    if (url.endsWith('/creation-contexts')) return { id, expectedHead: 'first', scope }
    if (url.includes('/commands/')) return echo(readIntent('category')!)
    return { data: [] }
  })
  mount(true)
  button('open').click()
  await vi.waitFor(() => expect(host.querySelectorAll('[data-controlled="book"] option')).toHaveLength(2))
  const book = host.querySelector<HTMLSelectElement>('[data-controlled="book"]')!
  book.value = id
  book.dispatchEvent(new Event('change'))
  await vi.waitFor(() => expect(button('new').disabled).toBe(false))
  button('new').click()
  await vi.waitFor(() => expect(host.querySelector('[data-field="code"]')).toBeTruthy())
  for (const [k, v] of Object.entries({ ...input, reason: '隔离模拟' })) await fill(k, v)
}
it('请求未完成刷新只允许原键查询，迟到旧回包无效，换身份丢弃', async () => {
  await enter()
  let resolve!: (v: unknown) => void
  api.post.mockImplementation(() => new Promise(r => { resolve = r }))
  button('save').click()
  const original = readIntent('category')!
  expect(original.outcome).toBe('UNKNOWN')
  expect(original.command.expectedHead).toBe('first')
  app!.unmount()
  mount(true)
  button('open').click()
  await vi.waitFor(() => expect(button('recover').disabled).toBe(false))
  expect(button('new').disabled).toBe(true)
  resolve(echo(original))
  await nextTick()
  expect(readIntent('category')).toBeTruthy()
  button('recover').click()
  await vi.waitFor(() => expect(readIntent('category')).toBeUndefined())
  expect(api.post).toHaveBeenCalledTimes(1)
  expect(host.textContent).toContain('已查到原命令结果')
  sessionStorage.setItem('fin-asset-v1/category', JSON.stringify(original))
  api.stamp = 'another'
  window.dispatchEvent(new Event('asset-auth'))
  await nextTick()
  expect(readIntent('category')).toBeUndefined()
  expect(host.textContent).not.toContain('已查到原命令结果')
})
it.each([403, 409, 503])('未证实的 %i 不清除原意图', async status => {
  await enter()
  api.post.mockRejectedValue({ response: { status, data: { message: 'TEMPORARY' } } })
  button('save').click()
  await vi.waitFor(() => expect(button('recover').disabled).toBe(false))
  expect(readIntent('category')?.outcome).toBe('UNKNOWN')
})
it('明确回滚允许同键重试，编辑使原命令失效', async () => {
  await enter()
  api.post.mockRejectedValue({ response: { status: 503, data: { message: 'TECHNICAL_RETRY', rolledBack: true } } })
  button('save').click()
  await vi.waitFor(() => expect(readIntent('category')?.outcome).toBe('ROLLED_BACK'))
  const first = readIntent('category')!
  const retry = [...host.querySelectorAll('button')].find(b => b.textContent === '同键同正文重试')!
  retry.click()
  await vi.waitFor(() => expect(api.post).toHaveBeenCalledTimes(2))
  expect(api.post.mock.calls[1]![1]).toEqual(first.command)
  await vi.waitFor(() => expect(readIntent('category')?.outcome).toBe('ROLLED_BACK'))
  await fill('name', '修改后的类别')
  expect(readIntent('category')).toBeUndefined()
  button('save').click()
  expect(readIntent('category')?.command.commandId).not.toBe(first.command.commandId)
})

function activationFixture() {
  const machine = { ...account, owner: 'Main.Mes.ResourceSource.v1', version: '3', purpose: 'COST_ATTRIBUTION' }
  const recognition = { ...account, owner: 'FinancePolicy', purpose: 'NO_NEW_ACCOUNTING_POLICY' }
  const master = { version: account, controlRevision: 1, timelineRevision: 1, releaseId: id, chainDigest: account.digest }
  const basis = { scope, rootId: id, code: 'A1', name: '模拟设备', method: 1, lifeMonths: 60, writer: id,
    category: buildDraft('category', input).category, bindingHead: account.digest,
    expiresAt: '2027-03-01T00:00:00Z', accounts: [master, master, master], center: master,
    policy: { version: '1', ref: { owner: 'FinancePolicy', id, version: '1' }, digest: { value: account.digest } },
    original: '12000.00000001', residual: '0.00000000', accumulated: '0.00000000', net: '12000.00000001',
    categoryRevision: '3', calendarHead: 'current', startPeriod: id, machine, sources: [recognition],
    card: { categoryId: id, changeKind: 'FINANCIAL', currency: 'CNY', originalValue: '12000.00000001', registration: 'NEW_REGISTER', machineId: id,
      startPolicyId: id, calendarId: id, effectiveDate: '2027-01-01', acquisitionDate: '2027-01-01',
      methodMode: 'INHERIT', lifeMode: 'INHERIT', expenseMode: 'INHERIT', salvageMode: 'RATE', salvageRate: '0',
      recognition: { kind: recognition.purpose, locator: 'SIM' } } }
  const command = { scope, id, commandId: id, expectedHead: 'rv', reason: '隔离模拟', submissionId: id, decisionId: id }
  const entry: Intent = { action: 'activate', command, context: id, kind: 'card', outcome: 'UNKNOWN', stamp: 'sim', basis }
  const use = { ...account, purpose: 'UseReceiptBody', version: '1' }
  const result = { ...echo(entry), basis, state: 'IN_USE', originalRouteKey: 'card/activate', activationId: id,
    receiptId: id, submissionId: id, decisionId: id, masterUseReceipts: [use, { ...use, id: 'babebabe-bbbb-4bbb-8bbb-bbbbbbbbbbbb' }] }
  return { entry, result, basis, machine, recognition, use }
}
it('激活按冻结金额、机器和认可来源逐项比较，旧决定不能当作当前生效', () => {
  const { entry, result, basis, machine, recognition, use } = activationFixture()
  expect(accepts(entry, result)).toBe(true)
  expect(accepts(entry, { ...result, state: 'APPROVED' })).toBe(false)
  expect(accepts(entry, { ...result, basis: { ...basis, net: '12000.00000000' } })).toBe(false)
  expect(accepts(entry, { ...result, basis: { ...basis, machine: { ...machine, version: '4' } } })).toBe(false)
  expect(accepts(entry, { ...result, basis: { ...basis, sources: [{ ...recognition, owner: 'FIN-MASTER' }] } })).toBe(false)
  const absent = { ...basis, residual: undefined }
  expect(accepts({ ...entry, basis: absent }, { ...result, basis: absent })).toBe(false)
  expect(accepts(entry, { ...result, receiptId: null })).toBe(false)
  expect(accepts(entry, { ...result, masterUseReceipts: [use, use] })).toBe(false)
  const missing = { ...basis, card: { ...basis.card, acquisitionDate: undefined } }
  expect(accepts({ ...entry, basis: missing }, { ...result, basis: missing })).toBe(false)
})

it('两侧冻结依据相同也必须属于原对象和原账套，且绑定版本、类别和科目链完整', () => {
  const { entry, result, basis } = activationFixture()
  for (const invalid of [
    { ...basis, rootId: 'babebabe-bbbb-4bbb-8bbb-bbbbbbbbbbbb' },
    { ...basis, scope: { ...scope, ledgerKey: 'OTHER' } },
    { ...basis, bindingHead: '' },
    { ...basis, category: undefined },
    { ...basis, center: { ...basis.center, chainDigest: null } },
    { ...basis, accounts: basis.accounts.map(a => ({ ...a, releaseId: '' })) },
    { ...basis, policy: { ...basis.policy, version: '2' } },
  ]) {
    expect.soft(accepts({ ...entry, basis: invalid }, { ...result, basis: invalid })).toBe(false)
  }
})

it.each(['取消选择', '新建受控草稿', '收起', '刷新清单'])('回滚后通过%s替换草稿时废弃原键', async label => {
  await enter()
  api.post.mockRejectedValue({ response: { status: 409, data: { message: 'ASSET_WRITER_PAUSED', rolledBack: true } } })
  button('save').click()
  await vi.waitFor(() => expect(readIntent('category')?.outcome).toBe('ROLLED_BACK'))
  const target = [...host.querySelectorAll('button')].find(b => b.textContent === label)!
  target.click()
  await nextTick()
  expect(readIntent('category')).toBeUndefined()
  expect(api.post).toHaveBeenCalledTimes(1)
})

it('切离原账套后丢弃迟到的成功回执，不替其他账套清除原键', async () => {
  await enter()
  let resolve!: (v: unknown) => void
  api.post.mockImplementation(() => new Promise(r => { resolve = r }))
  button('save').click()
  const entry = readIntent('category')!
  const book = host.querySelector<HTMLSelectElement>('[data-controlled="book"]')!
  book.value = ''
  book.dispatchEvent(new Event('change'))
  resolve(echo(entry))
  await nextTick()
  expect(readIntent('category')).toEqual(entry)
  expect(host.textContent).not.toContain('已查到原命令结果')
  expect(button('new').disabled).toBe(true)
})
