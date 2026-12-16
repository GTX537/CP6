import { mount, flushPromises } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import type { IqcTask } from '@/api/wms/iqcPurchase'
import Panel from './IqcDispositionPanel.vue'

const api = vi.hoisted(() => ({ disposition: vi.fn() }))
vi.mock('@/api/wms/iqcPurchase', () => ({ iqcPurchase: api, iqcPaths: {} }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (_: string, fallback: string) => fallback }) }))
const id = '17c521b9-51d7-4423-a25c-9ce84ade1653'
const other = '17c521b9-51d7-4423-a25c-9ce84ade1654'
const task = { id, revision: 5, executionState: 'AWAITING_REVIEW', snapshot: { digest: 'a'.repeat(64), state: 'FAIL' },
  submission: { digest: 'a'.repeat(64) } } as IqcTask
const data = { taskId: id, taskRevision: 5, revision: 0, state: 'NONE', gr: { state: 'NOT_SENT' }, stock: { state: 'NOT_SENT' },
  ranges: [{ from: '0', to: '40' }], etag: '"IQCD1"' }

describe('处置包和交接', () => {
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
