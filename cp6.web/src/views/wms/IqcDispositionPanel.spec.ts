import { mount, flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { IqcTask } from '@/api/wms/iqcPurchase'
import Panel from './IqcDispositionPanel.vue'

const api = vi.hoisted(() => ({ disposition: vi.fn() }))
vi.mock('@/api/wms/iqcPurchase', () => ({ iqcPurchase: api, iqcPaths: {} }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (_: string, fallback: string) => fallback }) }))
const id = '17c521b9-51d7-4423-a25c-9ce84ade1653'
const other = '17c521b9-51d7-4423-a25c-9ce84ade1654'
const familyId = 'b'.repeat(64), successor = 'c'.repeat(64)
const task = { id, revision: 5, executionState: 'AWAITING_REVIEW', policyContext: { familyId }, snapshot: { digest: 'a'.repeat(64), state: 'FAIL' },
  submission: { digest: 'a'.repeat(64) } } as IqcTask
const idle = { state: 'NOT_SENT', key: null, applicationId: null }
const data = { taskId: id, taskRevision: 5, revision: 0, state: 'NONE', gr: idle, stock: idle,
  currentDisposition: null, lastDecision: null, packet: null, uses: 0, impacts: 0, available: null,
  ranges: [{ from: '0', to: '40' }], etag: '"IQCD1"' }
const reference = { owner: 'QA-IQC', id: other, version: '1', digest: 'd'.repeat(64) }
const grKey = '781fc435-37fa-4bab-88d7-046a9b163122', stockKey = 'd91d232d-d035-402e-ad89-8712a1864892'
function decided() {
  return { ...data, revision: 3, state: 'DECIDED', currentDisposition: { ...reference, id: other.toUpperCase() },
    lastDecision: { reference: { ...reference }, sequence: 1, grKey, stockKey, partition: [{ from: '0', to: '40', quality: 'ACCEPTED' }] },
    gr: { state: 'PENDING', key: grKey.toUpperCase(), applicationId: null }, stock: { state: 'PENDING', key: stockKey, applicationId: null } }
}
function transfer(to: string, state = 'FROZEN') {
  return { ...data, state, revision: state === 'FROZEN' ? 1 : 2,
    packet: { id: other, taskId: id, taskRevision: 5, kind: 'TRANSFER', digest: 'f'.repeat(64), reason: '复检',
      author: grKey, snapshotRef: task.snapshot.digest, directoryRevision: 1, useDigest: 'e'.repeat(64),
      partition: [{ from: '0', to: '40', quality: 'PENDING' }], declaredRanges: [{ from: '0', to }], successor,
      transfer: { familyId, openRanges: data.ranges, retainedRanges: [{ from: to, to: '40' }] } } }
}

describe('处置包和交接', () => {
  beforeEach(() => { api.disposition.mockReset() })
  const recorded = { ...task, executionState: 'DISPOSITION_RECORDED' as const }
  it('完整决定和原键按 UUID 值接受不同大小写', async () => {
    api.disposition.mockResolvedValueOnce(decided())
    const view = mount(Panel, { props: { task: recorded, locked: false } })
    await flushPromises()
    expect(view.text()).toContain('已决定')
    expect(view.text()).toContain('申请撤回并重开')
    expect(view.text().match(/待应用/g)).toHaveLength(2)
    view.unmount()
  })

  it.each(['单侧缺', '双侧缺', '空串', 'null', '错 Owner', '同错 Owner', '非法 UUID', '不同 UUID', '异版', '异摘要',
    '同缺摘要', '失效未清', '决定缺引用', '缺历史', '错采购键', '错库存键', '重复键', '伪应用', '错任务修订'])(
    '%s 时刷新丢弃旧决定和操作', async scenario => {
      const bad = decided(), current = bad.currentDisposition, last = bad.lastDecision
      if (scenario === '单侧缺' || scenario === '双侧缺') Reflect.deleteProperty(current, 'owner')
      if (scenario === '双侧缺') Reflect.deleteProperty(last.reference, 'owner')
      if (scenario === '空串') current.digest = last.reference.digest = ''
      if (scenario === 'null') Object.assign(current, { version: null })
      if (scenario === '错 Owner' || scenario === '同错 Owner') current.owner = 'PUR_GR'
      if (scenario === '同错 Owner') last.reference.owner = 'PUR_GR'
      if (scenario === '非法 UUID') current.id = last.reference.id = '错误'
      if (scenario === '不同 UUID') current.id = id
      if (scenario === '异版') current.version = '2'
      if (scenario === '异摘要') last.reference.digest = 'a'.repeat(64)
      if (scenario === '同缺摘要') { Reflect.deleteProperty(current, 'digest'); Reflect.deleteProperty(last.reference, 'digest') }
      if (scenario === '失效未清') bad.state = 'REOPEN'
      if (scenario === '决定缺引用') Object.assign(bad, { currentDisposition: null })
      if (scenario === '缺历史') Reflect.deleteProperty(bad, 'lastDecision')
      if (scenario === '错采购键') bad.gr.key = id
      if (scenario === '错库存键') last.stockKey = id
      if (scenario === '重复键') bad.stock.key = last.stockKey = grKey
      if (scenario === '伪应用') bad.stock.state = 'APPLIED'
      if (scenario === '错任务修订') bad.taskRevision++
      api.disposition.mockResolvedValueOnce(decided()).mockResolvedValueOnce(bad)
      const view = mount(Panel, { props: { task: recorded, locked: false } })
      await flushPromises()
      expect(view.text()).toContain('已决定')
      await view.get('header button').trigger('click')
      await flushPromises()
      expect(view.text()).not.toMatch(/已决定|申请撤回|待应用/)
      expect(view.find('fieldset').exists()).toBe(false)
      expect(view.text()).toContain('处置资料不完整')
      view.unmount()
    })

  it.each(['10', '20'])('同一全待定分区按实际承接 %s 显示原族、接收族和余段', async to => {
    const dto = transfer(to)
    api.disposition.mockResolvedValueOnce(dto).mockResolvedValueOnce(transfer(to, 'APPROVED'))
    const view = mount(Panel, { props: { task, locked: false } })
    await flushPromises()
    expect(view.text()).toContain('原检验族' + familyId)
    expect(view.text()).toContain('接收检验族' + successor)
    expect(view.text()).toContain(`转出区间[0, ${to})`)
    expect(view.text()).toContain(`保留区间[${to}, 40)`)
    await view.get('fieldset input').setValue('核对转移')
    await view.findAll('button').find(b => b.text() === '独立批准')!.trigger('click')
    expect(view.emitted('submit')?.[0]?.[0]).toBe('REVIEW_PACKET')
    await view.get('header button').trigger('click')
    await flushPromises()
    expect(view.text()).toContain(`转出区间[0, ${to})`)
    await view.get('fieldset button').trigger('click')
    expect(view.emitted('submit')?.[1]?.[0]).toBe('DECIDE')
    view.unmount()
  })

  it('重开后原件仅供追溯，不能把历史决定用作当前决定', async () => {
    api.disposition.mockResolvedValueOnce({ ...decided(), state: 'REOPEN', currentDisposition: null })
    const view = mount(Panel, { props: { task, locked: false } })
    await flushPromises()
    expect(view.text()).toContain('当前处置已失效')
    expect(view.text()).toContain(stockKey)
    expect(view.text()).not.toMatch(/已决定|申请撤回并重开/)
    view.unmount()
  })

  it('只按开放义务展示余段，整份转出时明确为无', async () => {
    const limited = transfer('9.99999999')
    const whole = transfer('40')
    limited.packet.transfer.openRanges = [{ from: '0', to: '10' }, { from: '30', to: '40' }]
    limited.packet.transfer.retainedRanges = [{ from: '9.99999999', to: '10' }, { from: '30', to: '40' }]
    whole.packet.transfer.retainedRanges = []
    api.disposition.mockResolvedValueOnce(limited).mockResolvedValueOnce(whole)
    const view = mount(Panel, { props: { task, locked: false } })
    await flushPromises()
    expect(view.text()).toContain('保留区间[9.99999999, 10)[30, 40)')
    await view.get('header button').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('保留区间无，全部转出')
    view.unmount()
  })

  it.each(['FROZEN', 'APPROVED'])('%s 缺接收族、缺声明、错原族、余段重叠或越界均不可操作', async state => {
    for (const patch of [{ successor: null }, { successor: '' }, { successor: familyId }, { declaredRanges: [] }, { transfer: null },
      { transfer: { familyId, openRanges: data.ranges } }, { transfer: { familyId, retainedRanges: [] } },
      { declaredRanges: [{ from: '0', to: '41' }] }, { declaredRanges: [{ from: '0', to: '11' }] },
      { transfer: { ...transfer('10').packet.transfer, familyId: successor } }]) {
      const dto = transfer('10', state)
      Object.assign(dto.packet, patch)
      api.disposition.mockResolvedValueOnce(dto)
      const view = mount(Panel, { props: { task, locked: false } })
      await flushPromises()
      expect(view.text()).not.toMatch(/独立批准|执行已批准的处置包/)
      expect(view.text()).toContain('处置资料不完整')
      view.unmount()
    }
  })

  it('增加、移除和重置均保留明确的待定，送审绑定当前版本', async () => {
    api.disposition.mockResolvedValueOnce(data)
    const view = mount(Panel, { props: { task, locked: false } })
    await flushPromises()
    const button = (name: string) => view.findAll('button').find(b => b.text() === name)!
    expect(view.get('select').element.value).toBe('PENDING')
    await button('增加一段').trigger('click')
    expect(view.findAll('select')).toHaveLength(2)
    await button('移除此段').trigger('click')
    await view.get('select').setValue('ACCEPTED')
    await button('恢复全待定').trigger('click')
    expect(view.get('select').element.value).toBe('PENDING')
    await view.findAll('input').at(-1)!.setValue('核对全部数量')
    await button('冻结完整分区并送审').trigger('click')
    expect(view.emitted('submit')?.[0]).toEqual(['FREEZE', expect.objectContaining({
      expectedRevision: 0, partition: [{ from: '0', to: '40', quality: 'PENDING' }],
    }), data.etag])
    view.unmount()
  })

  it('切换任务后丢弃迟到的旧失败，提交刷新解锁后取得新版本', async () => {
    let reject!: (failure: Error) => void
    api.disposition.mockImplementationOnce(() => new Promise((_, fail) => { reject = fail }))
    const view = mount(Panel, { props: { task, locked: false } })
    await view.setProps({ task: { ...task, id: other }, locked: true })
    api.disposition.mockResolvedValueOnce({ ...data, taskId: other.toUpperCase(), state: 'REOPEN' })
    await view.setProps({ locked: false })
    await flushPromises()
    reject(new Error('迟到响应'))
    await flushPromises()
    expect(view.emitted('error')).toBeUndefined()
    expect(view.text()).toContain('已重开')
    view.unmount()
  })
})
