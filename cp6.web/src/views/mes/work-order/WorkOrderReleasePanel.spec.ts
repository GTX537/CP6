// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { ReleaseContext } from '@/api/mes/workOrderRelease'
import WorkOrderReleasePanel from './WorkOrderReleasePanel.vue'

const api = vi.hoisted(() => ({ context: vi.fn(), release: vi.fn(), original: vi.fn() }))
vi.mock('@/api/mes/workOrderRelease', () => ({ workOrderReleaseApi: api }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: () => true }) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'test-auth-change', identityStamp: () => 'authenticated-test-owner' }))

const first = { workOrderId: 'aaaaaaaa-aaaa-4444-aaaa-aaaaaaaaaaaa', workOrderNo: 'WO-1',
  snapshotId: 'bbbbbbbb-bbbb-4444-bbbb-bbbbbbbbbbbb', snapshotDigest: 'c'.repeat(64),
  intent: { executionRequestKey: 'first', reservedRoot: 'aaaaaaaa-aaaa-4444-aaaa-aaaaaaaaaaaa', requestDigest: 'd'.repeat(64) } }
const second = { ...first, workOrderId: 'eeeeeeee-eeee-4444-eeee-eeeeeeeeeeee', workOrderNo: 'WO-2',
  snapshotId: 'ffffffff-ffff-4444-ffff-ffffffffffff' }
const occurrenceId = '11111111-1111-4111-8111-111111111111'
const operationId = '22222222-2222-4222-8222-222222222222'

function context(intake: typeof first, name: string): ReleaseContext {
  return { rootId: intake.workOrderId, workOrderNo: intake.workOrderNo, snapshotId: intake.snapshotId,
    snapshotDigest: intake.snapshotDigest, purpose: 'TRIAL', lifecycle: 'DRAFT', executionAdmission: 'REQUIRES_CURRENT_ADMISSION',
    releaseOperationId: null, handoffs: [], occurrences: [{ occurrenceId, processCode: 'P1', name, requiresResources: false }] }
}

function panel(intake = first) {
  const i18n = createI18n({ legacy: false, locale: 'zh-CN' })
  return mount(WorkOrderReleasePanel, { props: { intake }, global: { plugins: [i18n] } })
}

describe('工单下达页面恢复', () => {
  beforeEach(() => { vi.resetAllMocks(); sessionStorage.clear() })
  afterEach(() => { vi.restoreAllMocks() })

  it('换工单后丢弃迟到的范围读取', async () => {
    let complete: (result: ReleaseContext) => void = () => {}
    api.context.mockReturnValueOnce(new Promise<ReleaseContext>(resolve => { complete = resolve }))
    const view = panel()
    await view.get('button').trigger('click')
    await view.setProps({ intake: second })
    complete(context(first, '旧工序'))
    await flushPromises()
    expect(view.text()).not.toContain('旧工序')
    api.context.mockResolvedValueOnce(context(second, '当前工序'))
    await view.get('button').trigger('click')
    await flushPromises()
    expect(view.text()).toContain('当前工序')
    view.unmount()
  })

  it('下达结果未知时用原键查询并拒绝缺字段回执', async () => {
    const slot = `cp6.work-order-release/${first.workOrderId}/${first.snapshotId}`
    const draft = { operationId, roots: [{ rootId: first.workOrderId, snapshotId: first.snapshotId,
      snapshotDigest: first.snapshotDigest, occurrences: [{ occurrenceId, qualityContextDigest: 'd'.repeat(64), resourceClaimId: null }] }] }
    sessionStorage.setItem(slot, JSON.stringify({ stamp: 'authenticated-test-owner', command: draft }))
    const released = { ...context(first, '原工序'), lifecycle: 'RELEASED' }
    api.original.mockResolvedValueOnce({ operationId, rootId: first.workOrderId, state: 'COMMITTED',
      receipt: { operationId, roots: [{ ...released, snapshotDigest: undefined }] } })
    const view = panel()
    const query = () => view.findAll('button').find(button => button.text() === '查询原下达结果')!
    await query().trigger('click')
    await flushPromises()
    expect(api.original).toHaveBeenCalledWith(first.workOrderId, operationId)
    expect(sessionStorage.getItem(slot)).not.toBeNull()
    expect(api.release).not.toHaveBeenCalled()
    api.original.mockResolvedValueOnce({ operationId, rootId: first.workOrderId, state: 'COMMITTED',
      receipt: { operationId, roots: [released] } })
    api.context.mockResolvedValueOnce(released)
    await query().trigger('click')
    await flushPromises()
    expect(sessionStorage.getItem(slot)).toBeNull()
    expect(view.text()).toContain('已下达')
    view.unmount()
  })

  it('确认回滚后可用同键同体重试，放弃后改稿用新键', async () => {
    const replacementId = '33333333-3333-4333-8333-333333333333'
    vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(operationId).mockReturnValueOnce(replacementId)
    api.context.mockResolvedValueOnce(context(first, '当前工序'))
    const rolledBack = { response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } }
    api.release.mockRejectedValueOnce(rolledBack).mockRejectedValueOnce(rolledBack).mockRejectedValueOnce(new Error())
    const view = panel()
    const button = (label: string) => view.findAll('button').find(item => item.text() === label)!
    await view.get('button').trigger('click')
    await flushPromises()
    await view.get('input').setValue('a'.repeat(64))
    await view.get('form').trigger('submit')
    await flushPromises()
    await button('按原请求重试').trigger('click')
    await flushPromises()
    expect(api.release.mock.calls[1]?.[0]).toEqual(api.release.mock.calls[0]?.[0])
    await button('放弃已回滚的请求').trigger('click')
    await view.get('input').setValue('b'.repeat(64))
    await view.get('form').trigger('submit')
    await flushPromises()
    expect(api.release.mock.calls[2]?.[0]).toMatchObject({ operationId: replacementId,
      roots: [{ occurrences: [{ qualityContextDigest: 'b'.repeat(64) }] }] })
    expect(view.text()).not.toContain('放弃已回滚的请求')
    view.unmount()
  })
})
