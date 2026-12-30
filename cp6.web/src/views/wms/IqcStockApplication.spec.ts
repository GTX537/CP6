import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { IqcTask } from '@/api/wms/iqcPurchase'
import Panel from './IqcStockApplication.vue'
import { matchesStockReceipt } from './iqcStockReceipt'

const api = vi.hoisted(() => ({ stockCommand: vi.fn(), stockResult: vi.fn() }))
const identity = vi.hoisted(() => ({ stamp: 'first' }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => identity.stamp }))
vi.mock('@/api/wms/iqcPurchase', () => ({ iqcPurchase: api, iqcPaths: {} }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (_: string, fallback: string) => fallback }) }))
const id = (value: number) => '17c521b9-51d7-4423-a25c-9ce84ade165' + value
const task = { id: id(1), partId: id(2), stockRoot: id(3), quantity: '100.00000000' } as IqcTask
const decision = { reference: { owner: 'QA-IQC', id: id(4), version: '1', digest: 'a'.repeat(64) },
  stockKey: id(5), grKey: id(6), semanticDigest: 'b'.repeat(64), sequence: 1, partition: [] }
const applied = { taskId: task.id.toUpperCase(), messageId: decision.stockKey, decisionId: id(4), rootId: task.stockRoot,
  partId: task.partId, decisionRef: decision.reference, sequence: '1', semanticDigest: decision.semanticDigest,
  applicationId: decision.stockKey, state: 'APPLIED', currentQuantity: '100.00000000',
  noncurrentQuantity: '0.00000000', physicalDelta: '0.00000000', currentHold: '40.00000000', noncurrentHold: '0.00000000' }
const props = { task, decision, locked: false }
const received = { ...applied, state: 'RECEIVED', currentQuantity: null, noncurrentQuantity: null,
  currentHold: null, noncurrentHold: null, applicationId: null }

describe('采购质量库存应用', () => {
  beforeEach(() => { sessionStorage.clear(); vi.resetAllMocks(); identity.stamp = 'first' })

  it('零头回执可直接接收和按原号查回，逐项显示不能换算成整箱', async () => {
    const partial = { ...applied, state: 'APPLIED_WITH_NONCURRENT_SUBJECTS',
      currentQuantity: null, noncurrentQuantity: null, currentHold: '0.00000000' }
    api.stockCommand.mockResolvedValueOnce(received).mockResolvedValueOnce(partial)
    const view = mount(Panel, { props })
    for (const step of ['ingest', 'resume']) {
      await view.get('[data-command]').trigger('click')
      await flushPromises()
      expect(api.stockCommand).toHaveBeenLastCalledWith(task.id, decision.stockKey, step, '{}')
    }
    expect(view.get('[role=status]').text()).toContain('库存已应用')
    expect(view.text()).toContain('应用时在库量 不能换算成整箱')
    expect(view.text()).toContain('非当前量 不能换算成整箱')
    expect(view.text()).toContain('在库保留量 0.00000000')
    expect(sessionStorage.length).toBe(0)
    expect(view.find('[data-command]').exists()).toBe(false)
    api.stockResult.mockResolvedValueOnce(partial)
    await view.get('[data-read]').trigger('click')
    await flushPromises()
    expect(view.text().match(/不能换算成整箱/g)).toHaveLength(2)
    expect(view.text()).toContain(decision.stockKey)
    view.unmount()
  })

  it('零头回执分别核对保留量和总量，缺字段、伪空值和矛盾数量仍拒绝', async () => {
    const partial = { ...applied, state: 'APPLIED_WITH_NONCURRENT_SUBJECTS',
      currentQuantity: '99.00000000', noncurrentQuantity: '1.00000000', currentHold: null, noncurrentHold: null }
    const allNull = { ...partial, currentQuantity: null, noncurrentQuantity: null }
    expect(matchesStockReceipt(task, decision, partial)).toBe(true)
    expect(matchesStockReceipt(task, decision, allNull)).toBe(true)
    for (const name of ['currentQuantity', 'noncurrentQuantity', 'currentHold', 'noncurrentHold']) {
      const missing = { ...allNull }
      Reflect.deleteProperty(missing, name)
      expect(matchesStockReceipt(task, decision, missing)).toBe(false)
      for (const value of ['', undefined, '0', '-1', 'NaN', '0.333333333', 0])
        expect(matchesStockReceipt(task, decision, { ...allNull, [name]: value })).toBe(false)
    }
    for (const change of [{ state: 'APPLIED' }, { state: 'GAP' }, { applicationId: null },
      { currentQuantity: '98' }, { currentQuantity: '100', noncurrentQuantity: '0' },
      { currentHold: '99', noncurrentHold: '2' }, { physicalDelta: '1.00000000' }])
      expect(matchesStockReceipt(task, decision, { ...partial, ...change })).toBe(false)
    expect(matchesStockReceipt(task, decision, { ...allNull, currentHold: '99', noncurrentHold: '2' })).toBe(false)
    for (const name of ['owner', 'id', 'version', 'digest']) {
      const reference = { ...decision.reference }
      Reflect.deleteProperty(reference, name)
      expect(matchesStockReceipt(task, decision, { ...allNull, decisionRef: reference })).toBe(false)
      expect(matchesStockReceipt(task, { ...decision, reference }, { ...allNull, decisionRef: reference })).toBe(false)
      for (const value of [null, '', 'PUR_GR'])
        expect(matchesStockReceipt(task, decision, { ...allNull, decisionRef: { ...decision.reference, [name]: value } })).toBe(false)
    }
    api.stockCommand.mockReturnValueOnce(new Promise(() => {}))
    const first = mount(Panel, { props })
    await first.get('[data-command]').trigger('click')
    first.unmount()
    const view = mount(Panel, { props })
    api.stockResult.mockResolvedValueOnce({ ...partial, currentHold: undefined }).mockResolvedValueOnce(partial)
    await view.get('[data-read]').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('回执不完整')
    expect(sessionStorage.length).toBe(1)
    expect(view.find('[data-command]').exists()).toBe(false)
    await view.get('[data-read]').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('在库保留量 不能换算成整箱')
    expect(view.text()).toContain('非当前保留量 不能换算成整箱')
    expect(api.stockCommand).toHaveBeenCalledTimes(1)
    expect(sessionStorage.length).toBe(0)
    view.unmount()
  })

  it('缺证、错 Owner、错域、双方同缺与不守恒均不能显示成功', () => {
    expect(matchesStockReceipt(task, decision, applied)).toBe(true)
    for (const property of Object.keys(applied)) {
      const invalid = { ...applied }
      Reflect.deleteProperty(invalid, property)
      expect(matchesStockReceipt(task, decision, invalid)).toBe(false)
    }
    for (const property of ['owner', 'id', 'version', 'digest']) {
      for (const value of [undefined, null, '', 'PUR_GR']) {
        const reference = { ...decision.reference, [property]: value }
        expect(matchesStockReceipt(task, { ...decision, reference }, { ...applied, decisionRef: reference })).toBe(false)
      }
    }
    expect(matchesStockReceipt(task, decision, { ...applied, rootId: id(7) })).toBe(false)
    expect(matchesStockReceipt(task, decision, { ...applied, currentQuantity: '99.99999999' })).toBe(false)
    expect(matchesStockReceipt(task, decision, { ...applied, noncurrentHold: '1' })).toBe(false)
    expect(matchesStockReceipt(task, decision, { ...applied, currentHold: '100.00000001' })).toBe(false)
    expect(matchesStockReceipt(task, decision, { ...applied, currentHold: '', noncurrentHold: null })).toBe(false)
    expect(matchesStockReceipt(task, { ...decision, semanticDigest: undefined }, { ...applied, semanticDigest: undefined })).toBe(false)
  })

  it('写入在途时卸载，重挂仅查原键，不重复 POST', async () => {
    api.stockCommand.mockReturnValueOnce(new Promise(() => {}))
    const first = mount(Panel, { props })
    await first.get('[data-command]').trigger('click')
    first.unmount()
    api.stockResult.mockResolvedValueOnce(applied)
    const second = mount(Panel, { props })
    expect(second.find('[data-command]').exists()).toBe(false)
    await second.get('[data-read]').trigger('click')
    await flushPromises()
    expect(api.stockResult).toHaveBeenCalledWith(task.id, decision.stockKey)
    expect(api.stockCommand).toHaveBeenCalledTimes(1)
    expect(second.text()).toContain('库存已应用')
    second.unmount()
  })

  it('已知回滚同体重试，收件不冒认已应用，迟到结果不串任务', async () => {
    api.stockCommand.mockRejectedValueOnce({ response: { status: 503, data: { code: 'TECHNICAL_RETRY' } } })
      .mockResolvedValueOnce(received)
    const view = mount(Panel, { props })
    for (let count = 0; count < 2; count++) {
      await view.get('[data-command]').trigger('click')
      await flushPromises()
    }
    expect(api.stockCommand.mock.calls[1]).toEqual([task.id, decision.stockKey, 'ingest', '{}'])
    expect(view.text()).toContain('应用到库存')
    let finish!: (value: unknown) => void
    api.stockCommand.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
    await view.get('[data-command]').trigger('click')
    await view.setProps({ task: { ...task, id: id(8) } })
    finish(applied)
    await flushPromises()
    expect(view.text()).not.toContain('库存已应用')
    view.unmount()
  })

  it.each(['IQC_TASK_BASIS_CHANGED', 'IQC_OBSERVATION_SET_CHANGED', 'UNIT_NOT_EXACT',
    'STOCK_QUALITY_SOURCE_UNPROVEN', 'EXPECTED_MISMATCH'])('续办写前拒绝 %s 后查回收件，可按原键同体续办', async code => {
    api.stockCommand.mockResolvedValueOnce(received)
      .mockRejectedValueOnce({ response: { status: 409, data: { code } } }).mockResolvedValueOnce(applied)
    api.stockResult.mockResolvedValueOnce(received)
    const view = mount(Panel, { props })
    for (const step of ['ingest', 'resume']) {
      await view.get('[data-command]').trigger('click')
      await flushPromises()
      expect(api.stockCommand).toHaveBeenLastCalledWith(task.id, decision.stockKey, step, '{}')
    }
    expect(view.text()).toContain('复核专业依据')
    expect(view.text()).not.toContain('结果未明')
    await view.get('[data-read]').trigger('click')
    await flushPromises()
    expect(api.stockResult).toHaveBeenCalledWith(task.id, decision.stockKey)
    expect(view.text()).toContain('库存已收件')
    expect(view.get('[data-command]').text()).toContain('应用到库存')
    await view.get('[data-command]').trigger('click')
    await flushPromises()
    expect(api.stockCommand.mock.calls[2]).toEqual(api.stockCommand.mock.calls[1])
    expect(view.text()).toContain('库存已应用')
    view.unmount()
  })

  it.each([
    [409, 'IQC_APPLICATION_MISMATCH', '原件不一致'],
    [409, 'SCOPE_AUTHORITY_CHANGED', '权限范围已变化'],
    [503, 'IQC_PROFESSIONAL_PROGRAM_NOT_READY', '专业来源尚未就绪'],
  ] as const)('明确拒绝 %i %s 显示对应原因，仍保留原消息位置', async (status, code, reason) => {
    api.stockResult.mockResolvedValueOnce(received)
    api.stockCommand.mockRejectedValueOnce({ response: { status, data: { code } } })
    const view = mount(Panel, { props })
    await view.get('[data-read]').trigger('click')
    await flushPromises()
    await view.get('[data-command]').trigger('click')
    await flushPromises()
    expect(view.text()).toContain(reason)
    expect(view.get('[data-command]').text()).toContain('应用到库存')
    expect(api.stockCommand).toHaveBeenCalledWith(task.id, decision.stockKey, 'resume', '{}')
    view.unmount()
  })

  it.each([
    ['网络中断', new Error('模拟断网')],
    ['提交回包丢失', { response: { status: 503, data: { code: 'STOCK_QUALITY_OUTCOME_UNKNOWN' } } }],
    ['未分类冲突', { response: { status: 409, data: { code: 'LOCK_BUSY' } } }],
    ['错误码与状态不符', { response: { status: 503, data: { code: 'IQC_TASK_BASIS_CHANGED' } } }],
  ])('续办遇到%s，重挂查回收件仍只能查原键', async (_, error) => {
    api.stockResult.mockResolvedValueOnce(received).mockResolvedValueOnce(received).mockResolvedValueOnce(applied)
    api.stockCommand.mockRejectedValueOnce(error)
    const first = mount(Panel, { props })
    await first.get('[data-read]').trigger('click')
    await flushPromises()
    await first.get('[data-command]').trigger('click')
    await flushPromises()
    expect(api.stockCommand).toHaveBeenCalledWith(task.id, decision.stockKey, 'resume', '{}')
    expect(first.find('[data-command]').exists()).toBe(false)
    first.unmount()
    const view = mount(Panel, { props })
    await view.get('[data-read]').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('结果未明')
    expect(view.text()).toContain('库存已收件')
    expect(view.find('[data-command]').exists()).toBe(false)
    await view.get('[data-read]').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('库存已应用')
    expect(api.stockCommand).toHaveBeenCalledTimes(1)
    expect(sessionStorage.length).toBe(0)
    view.unmount()
  })

  it('换身份后不展示迟到回执，也不恢复旧身份的请求', async () => {
    let finish!: (value: unknown) => void
    api.stockCommand.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
    const view = mount(Panel, { props })
    await view.get('[data-command]').trigger('click')
    identity.stamp = 'second'
    finish(applied)
    await flushPromises()
    expect(view.text()).not.toContain('库存已应用')
    view.unmount()
    const other = mount(Panel, { props })
    expect(other.find('[data-command]').exists()).toBe(true)
    expect(sessionStorage.length).toBe(0)
    other.unmount()
  })

  it('临时锁冲突保持未明，后继缺口按原键续办', async () => {
    api.stockCommand.mockRejectedValueOnce({ response: { status: 409, data: { code: 'LOCK_BUSY' } } })
    const view = mount(Panel, { props })
    await view.get('[data-command]').trigger('click')
    await flushPromises()
    expect(view.find('[data-command]').exists()).toBe(false)
    api.stockResult.mockResolvedValueOnce({ ...applied, state: 'GAP', currentQuantity: null,
      noncurrentQuantity: null, currentHold: null, noncurrentHold: null, applicationId: null })
    await view.get('[data-read]').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('前序缺口')
    api.stockCommand.mockResolvedValueOnce({ ...applied, state: 'APPLIED_WITH_NONCURRENT_SUBJECTS',
      currentQuantity: '80.00000000', noncurrentQuantity: '20.00000000', currentHold: '5', noncurrentHold: '20' })
    await view.get('[data-command]').trigger('click')
    await flushPromises()
    expect(api.stockCommand.mock.calls[1]).toEqual([task.id, decision.stockKey, 'resume', '{}'])
    expect(view.text()).toContain('在库保留量')
    expect(view.text()).toContain('非当前保留量')
    view.unmount()
  })
})
