// @vitest-environment jsdom
import { createApp, nextTick, type App } from 'vue'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import BudgetDraftPanel from './BudgetDraftPanel.vue'
import { matchesBudgetReceipt } from './budgetDraftRecovery'

const mocks = vi.hoisted(() => ({
  stamp: 'first',
  reads: true,
  options: vi.fn(),
  roots: vi.fn(),
  versions: vi.fn(),
  detail: vi.fn(),
  masters: vi.fn(),
  file: vi.fn(),
  preview: vi.fn(),
  command: vi.fn(),
  review: vi.fn(),
  recover: vi.fn(),
}))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'budget-test-auth', identityStamp: () => mocks.stamp }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => mocks.reads }))
vi.mock('@/api/fin/budgetDraft', () => ({ budgetDraftApi: mocks }))
vi.mock('@/api/pub/fileContent', () => ({ fileContentApi: { read: mocks.file } }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))

const ledger = '17ea9531-ab56-44e9-a7bb-df52dbb3efc1'
const root = '58047475-fffd-4d55-afe4-807d8c668c3b'
const version = '58dc53b8-1bb9-4c54-9632-5b80d19537e8'
const file = '08359af7-f3ac-42f3-ae2a-c471ada540ee'
const previewId = 'fdfb699e-b439-4fc7-b0db-e66097db1bcf'
const period = '1f3ea1b8-cee7-40cf-9d24-bc78810036f6'
const head = { id: version, rootId: root, versionNo: 1, revision: 2, rv: 'A'.repeat(43) + '=', name: '模拟草稿', state: 'DRAFT' }
const original = {
  previewId, versionId: version, expectedRv: head.rv, ready: true,
  totalBefore: '10.00', totalAfter: '15.00', rows: [{ rowNumber: 3, action: 'UPDATE', issue: null,
    before: { annualAmount: '10.00', periodAmounts: [{ periodId: period, value: '10.00' }] },
    after: { annualAmount: '15.00', periodAmounts: [{ periodId: period, value: '15.00' }] },
  }],
}
let app: App | undefined
let host: HTMLDivElement

beforeEach(() => {
  vi.clearAllMocks()
  sessionStorage.clear()
  mocks.stamp += '-next'
  mocks.reads = true
  mocks.options.mockResolvedValue([{ id: ledger, legalEntityKey: '模拟法人', ledgerKey: '模拟账套', currency: 'CNY' }])
  mocks.roots.mockResolvedValue([{ id: root, name: '模拟预算', fiscalYear: 2027, currency: 'CNY' }])
  mocks.versions.mockResolvedValue([head])
  mocks.review.mockResolvedValue({ versionId: version, rv: head.rv, approval: 'DRAFT', application: 'NOT_APPLIED',
    active: null, replaces: null, submissionId: null, decisionId: null })
  mocks.detail.mockResolvedValue({ version: head, calendar: { currency: 'CNY', periods: [{ id: period, number: 1 }] }, lines: [] })
  mocks.masters.mockResolvedValue({ accounts: [], centers: [] })
  mocks.file.mockResolvedValue({ data: { contentRef: { id: file } } })
  mocks.preview.mockResolvedValue(original)
  mocks.command.mockImplementation((_ledger, _method, _path, command) => Promise.resolve(
    { commandId: command.commandId, route: 'imports', rootId: root, versionId: version, revision: 3, previewId, outcome: 'COMMITTED',
      previousRv: head.rv, rv: 'B'.repeat(43) + '=' }))
  host = document.createElement('div')
  document.body.append(host)
})

afterEach(() => {
  app?.unmount()
  host.remove()
})

async function choose(label: string, value: string) {
  await vi.waitFor(() => expect(control(label, 'select')?.querySelector('option[value="' + value + '"]')).toBeTruthy())
  const select = control(label, 'select') as HTMLSelectElement
  select.value = value
  select.dispatchEvent(new Event('change', { bubbles: true }))
  await nextTick()
}

function control(label: string, tag: string) {
  return [...host.querySelectorAll('label')].find(element => element.textContent?.trim().startsWith(label))?.querySelector(tag)
}

async function open() {
  app = createApp(BudgetDraftPanel)
  app.directive('permission', {})
  app.mount(host)
  await choose('账套', ledger)
  await choose('预算方案', root)
  await choose('版本', version)
  await vi.waitFor(() => expect(control('受控文件编号', 'input')).toBeTruthy())
}

async function requestPreview() {
  const input = control('受控文件编号', 'input') as HTMLInputElement
  input.value = file
  input.dispatchEvent(new Event('input', { bubbles: true }))
  await nextTick()
  input.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
  await vi.waitFor(() => expect(mocks.preview).toHaveBeenCalledTimes(1))
}

it('WP1113 送审请求在途刷新只允许按原键查询', async () => {
  mocks.command.mockReturnValueOnce(new Promise(() => {}))
  await open()
  const input = control('审批说明', 'input') as HTMLInputElement
  input.value = '模拟送审'
  input.dispatchEvent(new Event('input', { bubbles: true }))
  await nextTick()
  const button = (name: string) => [...host.querySelectorAll('button')].find(item => item.textContent === name)!
  button('冻结送审').click()
  await vi.waitFor(() => expect(mocks.command).toHaveBeenCalledTimes(1))
  const record = JSON.parse(sessionStorage.getItem('cp6.fin.budget-draft.' + ledger)!)
  expect(record).toMatchObject({ stamp: mocks.stamp, ledger, versionId: version, rolledBack: false,
    route: 'submit', command: { reason: '模拟送审', expectedRv: head.rv } })
  app!.unmount()
  await open()
  expect(button('冻结送审').disabled).toBe(true)
  expect(button('重试原命令')).toBeUndefined()
  button('查询原结果').click()
  await vi.waitFor(() => expect(mocks.recover).toHaveBeenCalledWith(ledger, 'submit', record.command.commandId))
  expect(mocks.command).toHaveBeenCalledTimes(1)
})

it('WP1113 激活回执逐字段核验，缺失或两侧都缺的身份不算成功', () => {
  const command = { commandId: file, submissionId: previewId, decisionId: period, expectedRv: head.rv, replaces: null }
  const intent = { command, ledger, route: 'activate', versionId: version, rootId: root, expectedRevision: 2, needsPreview: false }
  const result = { commandId: file, route: 'activate', versionId: version.toUpperCase(), rootId: root, revision: 2,
    submissionId: previewId, decisionId: period, receiptId: crypto.randomUUID(), appliedAt: '2026-12-16T12:00:00Z',
    rv: head.rv, outcome: 'BUDGET_ACTIVATED' }
  expect(matchesBudgetReceipt(intent, result)).toBe(true)
  for (const key of ['submissionId', 'decisionId', 'commandId']) {
    const missing = { ...command }
    const absent = { ...result }
    Reflect.deleteProperty(missing, key)
    Reflect.deleteProperty(absent, key)
    expect(matchesBudgetReceipt({ ...intent, command: missing }, absent)).toBe(false)
    expect(matchesBudgetReceipt(intent, absent)).toBe(false)
    expect(matchesBudgetReceipt({ ...intent, command: missing }, result)).toBe(false)
    expect(matchesBudgetReceipt(intent, { ...result, [key]: null })).toBe(false)
    expect(matchesBudgetReceipt(intent, { ...result, [key]: '' })).toBe(false)
  }
  expect(matchesBudgetReceipt(intent, { ...result, appliedAt: null })).toBe(false)
  expect(matchesBudgetReceipt(intent, { ...result, receiptId: '' })).toBe(false)
})

it('显示逐期差异，并只以原预览、期望头和原键确认', async () => {
  await open()
  await requestPreview()
  await vi.waitFor(() => expect(host.textContent).toContain('10.00 → 15.00'))
  const confirm = [...host.querySelectorAll('button')].find(item => item.textContent === '确认应用预览')!
  confirm.click()
  await vi.waitFor(() => expect(mocks.command).toHaveBeenCalledTimes(1))
  const [usedLedger, method, path, body] = mocks.command.mock.calls[0]!
  expect([usedLedger, method, path]).toEqual([ledger, 'POST', '/versions/' + version + '/imports'])
  expect(body).toEqual({ commandId: expect.any(String), previewId, expectedRv: head.rv })
})

it('撤权后迟到的原件预览不会显示或触发确认', async () => {
  let reply!: (value: typeof original) => void
  mocks.preview.mockReturnValueOnce(new Promise<typeof original>(resolve => { reply = resolve }))
  await open()
  await requestPreview()
  mocks.stamp += '-revoked'
  mocks.reads = false
  window.dispatchEvent(new Event('budget-test-auth'))
  reply(original)
  await nextTick()
  expect(host.textContent).not.toContain('10.00 → 15.00')
  expect([...host.querySelectorAll('button')].some(button => button.textContent === '确认应用预览')).toBe(false)
  expect(mocks.command).not.toHaveBeenCalled()
})

it.each(['导入方式', '受控文件编号', '版本'])('替换%s会使已回滚导入的原键失效', async (entry) => {
  const nextVersion = { ...head, id: 'c97b779b-81b6-4f4b-8189-16f414b4392f', versionNo: 2 }
  mocks.versions.mockResolvedValue([head, nextVersion])
  mocks.command.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
  await open()
  await requestPreview()
  const button = (label: string) => [...host.querySelectorAll('button')].find(item => item.textContent === label)
  await vi.waitFor(() => expect(button('确认应用预览')).toBeDefined())
  button('确认应用预览')!.click()
  await vi.waitFor(() => expect(button('重试原命令')).toBeDefined())
  expect(sessionStorage.length).toBe(1)

  if (entry === '导入方式') await choose(entry, 'UPSERT_EXACT')
  else if (entry === '版本') await choose(entry, nextVersion.id)
  else {
    const input = control(entry, 'input') as HTMLInputElement
    input.value = ''
    input.dispatchEvent(new Event('input', { bubbles: true }))
    await nextTick()
  }

  expect(button('重试原命令')).toBeUndefined()
  expect(button('查询原结果')).toBeUndefined()
  expect(sessionStorage.length).toBe(0)
  expect(mocks.command).toHaveBeenCalledTimes(1)
})
