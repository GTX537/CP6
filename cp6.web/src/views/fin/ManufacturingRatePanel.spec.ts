// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { flushPromises, mount } from '@vue/test-utils'
import { AUTH_EPOCH } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { createRatePendingStore, matchesRatePreview, matchesRateResult } from './manufacturingRateRecovery'
import View from './ManufacturingRatePanel.vue'

const api = vi.hoisted(() => ({ rates: vi.fn(), rateResult: vi.fn(), writeRate: vi.fn() }))
vi.mock('@/api/fin/manufacturingCost', () => ({ manufacturingCostApi: api, maintenanceMessage: () => '操作被拒绝' }))

const key = '00000000-0000-4000-8000-000000000001'
const rateId = '00000000-0000-4000-8000-00000000000a'
const intent = { commandId: key, rateId, state: 'APPROVED' as const }

describe('制造费率原键恢复', () => {
  beforeEach(() => {
    localStorage.clear()
    sessionStorage.clear()
    localStorage.setItem(AUTH_EPOCH, '测试主体')
    vi.resetAllMocks()
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(key)
  })

  it('两侧同缺或单侧缺任何回执字段时均拒绝匹配', () => {
    const result = { ...intent, revision: 3 }
    expect(matchesRateResult(intent, { ...result, rateId: rateId.toUpperCase() })).toBe(true)
    expect(matchesRateResult({}, {})).toBe(false)
    expect(matchesRateResult({ state: intent.state, rateId }, { state: intent.state, rateId, revision: 3 })).toBe(false)
    expect(matchesRateResult(intent, { commandId: key, state: intent.state, revision: 3 })).toBe(false)
    expect(matchesRateResult(intent, { ...result, revision: Number.NaN })).toBe(false)
    expect(matchesRateResult(intent, { ...result, state: '' })).toBe(false)
    const revise = { ...intent, rateId: null, action: 'revisions', payload: { previousRateId: rateId } }
    expect(matchesRateResult(revise, { ...result, rateId: '00000000-0000-4000-8000-00000000000b' })).toBe(false)
    expect(matchesRateResult({ ...revise, payload: {} }, result)).toBe(false)
  })

  it('恢复保留原键与原正文，换账套各自隔离，换身份丢弃', () => {
    const store = createRatePendingStore('甲账套')
    const pending = store.begin('review', rateId, 'APPROVED', { expectedRevision: 2, reason: '隔离模拟批准' })!
    expect(createRatePendingStore('甲账套').read()).toEqual(pending)
    expect(createRatePendingStore('乙账套').read()).toBeNull()
    expect(store.begin('review', rateId, 'APPROVED', { expectedRevision: 2 })).toBeNull()
    expect(store.rollback(pending)?.stage).toBe('rolledBack')
    expect(store.read()?.payload).toEqual(pending.payload)
    expect(store.clear(pending)).toBe(false)
    localStorage.setItem(AUTH_EPOCH, '另一主体')
    expect(store.read()).toBeNull()
  })

  it('发布预览包含控制版本和完整半开区间才能使用', () => {
    const span = { rateId, from: '2026-07-01', toExclusive: null }
    const preview = { token: key, rateId, timelineRevision: 0, controlRevision: 0, controlState: 'SUSPENDED', before: [], after: [span] }
    expect(matchesRatePreview(rateId, preview, true)).toBe(true)
    expect(matchesRatePreview(rateId, { ...preview, controlRevision: null }, true)).toBe(false)
    expect(matchesRatePreview(rateId, { ...preview, after: [{ rateId, from: span.from }] }, true)).toBe(false)
  })

  it('改稿仅作废已确认回滚的键，结果未知的原件保留', () => {
    const store = createRatePendingStore('甲账套')
    const pending = store.begin('submit', rateId, 'SUBMITTED', { expectedRevision: 1, reason: '初稿' })!
    expect(store.discardRolledBack()).toBe(false)
    expect(store.read()).toEqual(pending)
    expect(store.rollback(pending)).not.toBeNull()
    expect(store.discardRolledBack()).toBe(true)
    expect(store.read()).toBeNull()
  })

  const scopeKey = '测试账套'
  async function render() {
    const pinia = createPinia()
    setActivePinia(pinia)
    usePermissionStore().applyCurrent(['fin-cost:view', 'fin-cost:rate-review', 'mes-process-cost-rate:query'])
    api.rates.mockResolvedValue({ currency: 'CNY', businessDate: '2026-07-01', versions: [], choices: [], centers: [] })
    const view = mount(View, { props: { finance: { token: key, scopeKey, currency: 'CNY', businessDate: '2026-07-01' }, active: true },
      global: { plugins: [pinia, createI18n({ legacy: false, locale: 'zh-CN' })], stubs: {
        ElForm: { template: '<form><slot /></form>' }, ElFormItem: true, ElAlert: true, ElTable: true, ElTableColumn: true,
        ElDialog: { name: 'ElDialog', template: '<div />' },
        ElButton: { props: ['disabled'], template: '<button :disabled="disabled"><slot /></button>' },
      }, directives: { loading: {} } } })
    await flushPromises()
    return view
  }

  it('原正文重试按钮发送相同命令，切换页签后丢弃迟到结果', async () => {
    const store = createRatePendingStore(scopeKey)
    const initial = store.begin('review', rateId, 'APPROVED', { expectedRevision: 2, reason: '隔离模拟批准' })!
    store.rollback(initial)
    const view = await render()
    try {
      let respond!: (value: unknown) => void
      api.writeRate.mockReturnValue(new Promise(resolve => { respond = resolve }))
      await view.findAll('button').find(button => button.text() === '用原正文重试')!.trigger('click')
      expect(api.writeRate).toHaveBeenCalledWith(key, 'review', rateId, initial.payload)
      await view.setProps({ active: false })
      respond({ ...intent, revision: 3 })
      await flushPromises()
      expect(store.read()?.stage).toBe('pending')
      api.rateResult.mockResolvedValue({ ...intent, revision: 3 })
      await view.setProps({ active: true })
      await flushPromises()
      expect(api.writeRate).toHaveBeenCalledTimes(1)
      expect(api.rateResult).toHaveBeenCalledWith(key, initial.commandId)
      expect(store.read()).toBeNull()
    } finally { view.unmount() }
  })

  it('返回编辑按钮作废确认回滚的原键', async () => {
    const store = createRatePendingStore(scopeKey)
    store.rollback(store.begin('review', rateId, 'APPROVED', { expectedRevision: 2, reason: '旧稿' })!)
    const view = await render()
    try {
      await view.findAll('button').find(button => button.text() === '返回编辑')!.trigger('click')
      expect(store.read()).toBeNull()
      expect(api.writeRate).not.toHaveBeenCalled()
    } finally { view.unmount() }
  })

  it('草稿关闭时作废确认回滚的创建键，即使表单已经为空', async () => {
    const store = createRatePendingStore(scopeKey)
    store.rollback(store.begin('create', null, 'DRAFT', { previousRateId: null })!)
    const view = await render()
    try {
      const draft = view.findAllComponents({ name: 'ElDialog' })[1]!
      expect(draft.attributes('title')).toBe('新建费率版本')
      draft.vm.$emit('closed')
      await flushPromises()
      expect(store.read()).toBeNull()
      expect(api.writeRate).not.toHaveBeenCalled()
    } finally { view.unmount() }
  })
})
