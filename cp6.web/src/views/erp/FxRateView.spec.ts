import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { usePermissionStore } from '@/stores/permission'
import { identityStamp } from '@/auth/identity'
import View from './FxRateView.vue'

const api = vi.hoisted(() => ({ options: vi.fn(), read: vi.fn(), post: vi.fn() }))
vi.mock('@/api/fin/fxPublication', async (original) => ({
  ...(await original<object>()),
  fxPublication: api
}))
const storageKey = () => 'cp6-fx-original-v1:' + identityStamp()
const scope = { environmentId: 'SIM', tenantId: 'T', legalEntityKey: 'L', ledgerKey: 'B', mode: 'REAL' }
const book = {
  contextToken: 'context',
  scope,
  baseCurrency: 'CNY',
  businessDate: '2026-12-01',
  policies: [
    {
      id: 'policy',
      baseCurrency: 'CNY',
      currencies: ['CNY', 'USD'],
      rateType: '模拟',
      purposes: ['QUOTE_ESTIMATE'],
      providers: ['甲']
    }
  ],
  bases: { policy: [{ id: 'basis', label: '独立来源' }] },
  sources: {
    policy: [
      {
        reference: '原始记录',
        provider: '甲',
        quoteCurrency: 'USD',
        rate: '1234567890123456.123456789012',
        rateDate: '2026-12-01',
        observedAt: '2026-12-01T00:00:00Z'
      }
    ]
  }
}
const all = [
  'read',
  'source-read',
  'history',
  'draft',
  'release',
  'suspend',
  'restore-request',
  'restore-review',
  'restore-execute',
  'resolve'
]
const opts = {
  choices: [book],
  actions: all,
  fields: { Rate: 1, Interval: 1, Uses: 1, Source: 1, Identity: 1, Control: 1 }
}
const series = {
  id: 'series',
  code: '模拟系列',
  baseCurrency: 'CNY',
  quoteCurrency: 'USD',
  rateType: '模拟',
  sourceProviderKey: '甲'
}
const content = {
  rate: '1234567890123456.123456789012',
  sourceObservationRef: '原始记录',
  allowedUses: ['QUOTE_ESTIMATE']
}
const head = {
  kind: 'READY',
  seriesId: 'series',
  expiresAt: '2099-12-01T00:00:00Z',
  policyId: 'policy',
  observationId: 'obs',
  expectedHeads: [],
  detail: {
    root: series,
    proposal: { id: 'p', state: 'RELEASED' },
    version: { id: 'v', sequence: '1', content },
    control: { state: 'ENABLED' },
    timeline: { revision: '1', segments: [] }
  }
}
const pending = () => ({
  scope: JSON.stringify(Object.values(scope)),
  identity: identityStamp(),
  key: 'key',
  target: 'series',
  route: 'suspend'
})
let view: VueWrapper | undefined
function grant(actions: string[]) {
  usePermissionStore().applyCurrent(actions.map((a) => 'erp-fx-rate:' + a))
}
async function open(restorePage = false) {
  view = mount(View, { props: { restorePage }, global: { stubs: { RouterLink: true } } })
  await flushPromises()
}
const button = (name: string) => view!.findAll('button').find((b) => b.text() === name)!
function combo(name: string) {
  return view!
    .findAll('label')
    .find((l) => l.text().startsWith(name))!
    .find('select')
}
beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  localStorage.setItem('cp6_authed', '1')
  vi.resetAllMocks()
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  setActivePinia(createPinia())
  grant(all)
  api.options.mockResolvedValue(opts)
  api.read.mockImplementation(async (_: string, path: string) => {
    if (path === '/rates') return { rows: [series] }
    if (path === '/restore-requests')
      return { rows: [{ id: 'req', state: 'APPROVED', seriesId: 'series', decisionId: 'dec' }] }
    if (path.includes('/review-context'))
      return {
        ...head,
        observationId: 'review',
        detail: {
          id: 'req',
          state: 'APPROVED',
          decisionId: 'dec',
          subject: {
            seriesId: 'series',
            makers: ['制作人'],
            basisIds: ['basis'],
            restoredSegments: [{ from: '2027-01-01', versionId: '未来版本', releaseId: '发布' }]
          }
        }
      }
    return head
  })
})
afterEach(() => {
  view?.unmount()
  view = undefined
  vi.useRealTimers()
})

it('从同一账套展示准确版本与十进制文本', async () => {
  await open()
  await combo('汇率系列').setValue('series')
  await flushPromises()
  expect(view!.text()).toContain('1 USD = 1234567890123456.123456789012 CNY')
  expect(view!.text()).toContain('原始记录')
})
it('订单原件查询绑定当前订单读权，撤权后丢弃延迟返回', async () => {
  const key = 'a13b6983-e5b0-4da2-8172-4f241cb82b8f'
  const originalRead = api.read.getMockImplementation()!
  let complete: (value: unknown) => void = () => undefined
  api.read.mockImplementation((context, path) => {
    if (path === '/order-uses/' + key) return new Promise(resolve => { complete = resolve })
    return originalRead(context, path)
  })
  usePermissionStore().applyCurrent([...all.map(a => 'erp-fx-rate:' + a), 'erp-order:query'])
  await open()
  const panel = view!.findAll('details').find(details => details.text().startsWith('查询订单汇率使用原件'))!
  await panel.get('input').setValue(key)
  await panel.get('button').trigger('click')
  expect(api.read).toHaveBeenCalledWith('context', '/order-uses/' + key)
  grant(all)
  complete({ kind: 'USED', commandId: key, receipt: {
    result: { businessKey: 'SIM-ORDER' }, amountUsage: 'REFERENCE_ONLY', rate: '1234567890123456.123456789012'
  } })
  await flushPromises()
  expect(view!.text()).not.toContain('SIM-ORDER')
  expect(button('查询订单回执')).toBeUndefined()
})
it('恢复执行人从公开申请核对未来全集并以恢复专权执行', async () => {
  grant(['read', 'source-read', 'history', 'restore-execute'])
  await open(true)
  await button('查看执行主体').trigger('click')
  await flushPromises()
  expect(view!.text()).toContain('未来版本')
  expect(button('批准恢复')).toBeUndefined()
  await view!.get('input[maxlength="500"]').setValue('重新核实')
  api.post.mockImplementation(async (_t, _p, body) => ({
    kind: 'ENABLED',
    commandId: body.commandId,
    seriesId: 'series'
  }))
  await button('执行已批准恢复').trigger('click')
  await flushPromises()
  expect(api.post).toHaveBeenCalledWith(
    'context',
    '/rates/series/control',
    expect.objectContaining({ decisionId: 'dec', action: 'RESTORE', observationId: 'review' })
  )
  expect(sessionStorage.getItem(storageKey())).toBeNull()
})
it('页面加载时按原键查询，账套读取失败与未观察到结果都退避', async () => {
  const p = pending()
  sessionStorage.setItem(storageKey(), JSON.stringify(p))
  api.options.mockRejectedValueOnce({ response: { status: 503 } })
  api.read.mockImplementation(async (_t, path) =>
    path.startsWith('/commands') ? { kind: 'NOT_OBSERVED', commandId: p.key } : { rows: [] }
  )
  await open()
  expect(api.read).not.toHaveBeenCalled()
  await vi.advanceTimersByTimeAsync(5000)
  await flushPromises()
  expect(api.read).toHaveBeenCalledWith('context', '/commands/key?originalRouteKey=suspend')
  expect(JSON.parse(sessionStorage.getItem(storageKey())!)).toEqual(p)
  api.read.mockImplementation(async (_t, path) =>
    path.startsWith('/commands') ? { kind: 'SUSPENDED', commandId: p.key, seriesId: 'series' } : { rows: [] }
  )
  await vi.advanceTimersByTimeAsync(10000)
  await flushPromises()
  expect(sessionStorage.getItem(storageKey())).toBeNull()
  expect(api.post).not.toHaveBeenCalled()
})
it.each([true, false])('确定性拒绝只清与响应匹配的原键 %s', async (replaced) => {
  const p = pending()
  sessionStorage.setItem(storageKey(), JSON.stringify(p))
  let fail!: () => void
  api.read.mockImplementationOnce(
    () =>
      new Promise((_, reject) => {
        fail = () => reject({ response: { status: 403 } })
      })
  )
  await open()
  if (replaced) sessionStorage.setItem(storageKey(), JSON.stringify({ ...p, key: 'new' }))
  fail()
  await flushPromises()
  expect(JSON.parse(sessionStorage.getItem(storageKey()) ?? 'null')?.key).toBe(replaced ? 'new' : undefined)
})
it.each([403, 503])('暂停操作的拒绝或未知按原键处理 %s', async (status) => {
  await open()
  await combo('汇率系列').setValue('series')
  await flushPromises()
  await view!.get('input[maxlength="500"]').setValue('暂停观察')
  api.post.mockRejectedValueOnce({ response: { status } })
  await button('暂停').trigger('click')
  await flushPromises()
  expect(!!sessionStorage.getItem(storageKey())).toBe(status === 503)
  expect(api.post).toHaveBeenCalledTimes(1)
})
it('权限版本事件清掉旧版本与迟到响应，缺原文读权不能披露', async () => {
  await open()
  let done!: (v: typeof head) => void
  api.read.mockImplementationOnce(
    () =>
      new Promise((resolve) => {
        done = resolve
      })
  )
  await combo('汇率系列').setValue('series')
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  grant(all.filter((a) => a !== 'source-read'))
  done(head)
  await flushPromises()
  expect(view!.text()).not.toContain('原始记录')
  expect(view!.text()).not.toContain('模拟系列')
  expect(api.post).not.toHaveBeenCalled()
})
it('字段只读时不能登记控制操作原键', async () => {
  api.options.mockResolvedValue({ ...opts, fields: { ...opts.fields, Control: 2 } })
  await open()
  await combo('汇率系列').setValue('series')
  await flushPromises()
  expect(button('暂停')).toBeUndefined()
  expect(sessionStorage.getItem(storageKey())).toBeNull()
})

it('写入草稿保存准确来源和十进制文本，首建观察过期时不登记键', async () => {
  await open()
  await view!.get('input[maxlength="500"]').setValue('登记模拟来源')
  await combo('政策').setValue('policy')
  await view!.get('input[maxlength="80"]').setValue('USD-模拟')
  await combo('报价币').setValue('USD')
  await combo('提供方').setValue('甲')
  await combo('来源观察').setValue('原始记录')
  await view!
    .findAll('label')
    .find((l) => l.text().startsWith('生效日'))!
    .get('input')
    .setValue('2026-12-01')
  await view!.get('input[value="QUOTE_ESTIMATE"]').setValue(true)
  const absent = { ...head, seriesId: null, expiresAt: '2000-01-01T00:00:00Z' }
  api.post.mockResolvedValueOnce(absent)
  await button('保存草稿').trigger('click')
  await flushPromises()
  expect(api.post).toHaveBeenCalledTimes(1)
  expect(sessionStorage.getItem(storageKey())).toBeNull()
  api.post
    .mockResolvedValueOnce({ ...absent, expiresAt: head.expiresAt })
    .mockImplementationOnce(async (_token, _path, body) => ({
      commandId: body.commandId,
      seriesId: 'series',
      kind: 'DRAFT'
    }))
  await button('保存草稿').trigger('click')
  await flushPromises()
  expect(api.post).toHaveBeenCalledWith(
    'context',
    '/rates/drafts',
    expect.objectContaining({
      draft: expect.objectContaining({
        rate: content.rate,
        sourceObservationRef: '原始记录',
        allowedUses: ['QUOTE_ESTIMATE']
      })
    })
  )
  expect(sessionStorage.getItem(storageKey())).toBeNull()
})

it('其他系列或其他动作的回执保留原键', async () => {
  const p = { ...pending(), seriesId: 'series' }
  sessionStorage.setItem(storageKey(), JSON.stringify(p))
  api.read.mockImplementation(async (_t, path) =>
    path.startsWith('/commands') ? { kind: 'SUSPENDED', commandId: p.key, seriesId: 'other' } : { rows: [] }
  )
  await open()
  expect(JSON.parse(sessionStorage.getItem(storageKey())!)).toEqual(p)
  api.read.mockImplementation(async (_t, path) =>
    path.startsWith('/commands') ? { kind: 'RELEASED', commandId: p.key, seriesId: 'series' } : { rows: [] }
  )
  await vi.advanceTimersByTimeAsync(5000)
  await flushPromises()
  expect(JSON.parse(sessionStorage.getItem(storageKey())!)).toEqual(p)
})
