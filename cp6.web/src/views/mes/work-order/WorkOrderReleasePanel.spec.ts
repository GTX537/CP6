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
const pendingSlot = `cp6.work-order-release/${first.workOrderId}/${first.snapshotId}`
const rejection = (status: number, message: string) => ({ response: { status, data: { message } } })

function context(intake: typeof first, name: string): ReleaseContext {
  return { rootId: intake.workOrderId, workOrderNo: intake.workOrderNo, snapshotId: intake.snapshotId,
    snapshotDigest: intake.snapshotDigest, purpose: 'TRIAL', lifecycle: 'DRAFT', executionAdmission: 'NOT_RELEASED',
    releaseOperationId: null, handoffs: [], occurrences: [{ occurrenceId, processCode: 'P1', name, requiresResources: false }] }
}

function panel(intake = first) {
  const i18n = createI18n({ legacy: false, locale: 'zh-CN' })
  return mount(WorkOrderReleasePanel, { props: { intake }, global: { plugins: [i18n] } })
}

function action(view: ReturnType<typeof panel>, label: string) {
  return view.findAll('button').find(button => button.text() === label)
}

async function submitUntilRollback() {
  api.context.mockResolvedValueOnce(context(first, '当前工序'))
  api.release.mockRejectedValueOnce(rejection(503, 'TECHNICAL_RETRY'))
  const view = panel()
  await view.get('button').trigger('click')
  await flushPromises()
  await view.get('input').setValue('a'.repeat(64))
  await view.get('form').trigger('submit')
  await flushPromises()
  expect(view.get('[role="status"]').text()).toContain('事务已回滚')
  return view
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
    const released = { ...context(first, '原工序'), lifecycle: 'RELEASED',
      executionAdmission: 'REQUIRES_CURRENT_ADMISSION', releaseOperationId: operationId }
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
    expect(view.get('[role="status"]').text()).toBe('已找到原下达回执。')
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
    expect(JSON.parse(sessionStorage.getItem(pendingSlot)!).command).toEqual(api.release.mock.calls[0]?.[0])
    expect(view.get('[role="status"]').text()).toContain('事务已回滚')
    await button('放弃已回滚的请求').trigger('click')
    await view.get('input').setValue('b'.repeat(64))
    await view.get('form').trigger('submit')
    await flushPromises()
    expect(api.release.mock.calls[2]?.[0]).toMatchObject({ operationId: replacementId,
      roots: [{ occurrences: [{ qualityContextDigest: 'b'.repeat(64) }] }] })
    expect(view.text()).not.toContain('放弃已回滚的请求')
    view.unmount()
  })

  it('F1 确认回滚后同键再次明确拒绝时显示原因并恢复改稿', async () => {
    const replacementId = '33333333-3333-4333-8333-333333333333'
    vi.spyOn(crypto, 'randomUUID').mockReturnValueOnce(operationId).mockReturnValueOnce(replacementId)
    const view = await submitUntilRollback()
    api.release.mockRejectedValueOnce({ response: { status: 409, data: {
      message: 'WORK_ORDER_QUALITY_OBLIGATION_REQUIRED',
      details: { OPERATIONS_OUTCOME_UNKNOWN: '无关字段', note: '诊断文本含 OPERATIONS_OUTCOME_UNKNOWN' },
    } } })
    await action(view, '按原请求重试')!.trigger('click')
    await flushPromises()

    expect(api.release).toHaveBeenCalledTimes(2)
    expect(api.release.mock.calls[1]?.[0]).toEqual(api.release.mock.calls[0]?.[0])
    expect(api.release.mock.calls[1]?.[0]).toMatchObject({ operationId })
    expect(view.get('[role="status"]').text()).toBe('缺少已登记的质量义务，下达未提交。')
    expect(sessionStorage.getItem(pendingSlot)).toBeNull()
    expect(action(view, '查询原下达结果')).toBeUndefined()
    expect(api.original).not.toHaveBeenCalled()

    await view.get('input').setValue('b'.repeat(64))
    api.release.mockRejectedValueOnce(rejection(503, 'TECHNICAL_RETRY'))
    await view.get('form').trigger('submit')
    await flushPromises()
    expect(api.release.mock.calls[2]?.[0]).toMatchObject({ operationId: replacementId,
      roots: [{ occurrences: [{ qualityContextDigest: 'b'.repeat(64) }] }] })
    view.unmount()
  })

  it.each([
    ['409 JSON 缺业务码', 409, {}],
    ['409 HTML', 409, '<html>Conflict</html>'],
    ['409 空字符串业务码', 409, { message: '' }],
    ['409 空白业务码', 409, { message: ' ' }],
    ['409 非字符串业务码', 409, { message: 409 }],
  ] as const)('%s 时保留原请求并仅开放原键查询', async (_label, status, data) => {
    const newId = vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const view = await submitUntilRollback()
    try {
      api.release.mockRejectedValueOnce({ response: { status, data } })
      await action(view, '按原请求重试')!.trigger('click')
      await flushPromises()

      expect(api.release.mock.calls).toHaveLength(2)
      expect(api.release.mock.calls[1]?.[0]).toEqual(api.release.mock.calls[0]?.[0])
      expect(newId).toHaveBeenCalledTimes(1)
      expect(JSON.parse(sessionStorage.getItem(pendingSlot) ?? 'null')).toMatchObject({
        command: api.release.mock.calls[0]?.[0], rolledBack: false,
      })
      expect(view.get('[role="status"]').text()).toContain('待核实')
      expect(action(view, '查询原下达结果')).toBeDefined()
      expect(action(view, '按原请求重试')).toBeUndefined()
      expect(action(view, '放弃已回滚的请求')).toBeUndefined()
      expect(view.find('form').exists()).toBe(false)
    } finally {
      view.unmount()
    }
  })

  it.each([
    ['outcome', 409, { outcome: 'OPERATIONS_OUTCOME_UNKNOWN' }],
    ['errorCode', 409, { errorCode: 'OPERATIONS_OUTCOME_UNKNOWN' }],
    ['errors[].code', 409, { errors: [{ code: 'OPERATIONS_OUTCOME_UNKNOWN' }] }],
    ['嵌套数组中的混合大小写保护码', 409, { details: [[{ value: ' \toriginal_Operation_input_conflict\n' }]] }],
    ['503 回滚提示与保护码冲突', 503, { errorCode: 'OPERATIONS_OUTCOME_UNKNOWN' }],
  ] as const)('%s 含原键保护码时只可查询原请求', async (_label, status, fields) => {
    const newId = vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const view = await submitUntilRollback()
    try {
      const message = status === 503 ? 'TECHNICAL_RETRY' : 'WORK_ORDER_QUALITY_OBLIGATION_REQUIRED'
      api.release.mockRejectedValueOnce({ response: { status, data: { code: status, message, ...fields } } })
      await action(view, '按原请求重试')!.trigger('click')
      await flushPromises()

      expect(api.release.mock.calls).toHaveLength(2)
      expect(api.release.mock.calls[1]?.[0]).toEqual(api.release.mock.calls[0]?.[0])
      expect(JSON.parse(sessionStorage.getItem(pendingSlot) ?? 'null')).toMatchObject({
        command: api.release.mock.calls[0]?.[0], rolledBack: false,
      })
      expect(view.get('[role="status"]').text()).toContain('待核实')
      expect(action(view, '查询原下达结果')).toBeDefined()
      expect(action(view, '按原请求重试')).toBeUndefined()
      expect(action(view, '放弃已回滚的请求')).toBeUndefined()
      expect(view.find('form').exists()).toBe(false)
      expect(newId).toHaveBeenCalledTimes(1)
    } finally {
      view.unmount()
    }
  })

  it('原键 404 正文含保护码时即使有回滚依据也保留原请求', async () => {
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const beforeRefresh = await submitUntilRollback()
    beforeRefresh.unmount()
    const view = panel()
    try {
      const saved = sessionStorage.getItem(pendingSlot)
      api.original.mockRejectedValueOnce({ response: { status: 404, data: {
        code: 404, message: 'RESOURCE_NOT_FOUND', errors: [{ code: 'OPERATIONS_OUTCOME_UNKNOWN' }],
      } } })
      api.context.mockResolvedValueOnce(context(first, '当前工序'))
      await action(view, '查询原下达结果')!.trigger('click')
      await flushPromises()

      expect(api.original).toHaveBeenCalledWith(first.workOrderId, operationId)
      expect(api.context).toHaveBeenCalledTimes(1)
      expect(view.get('[role="status"]').text()).toContain('待核实')
      expect(sessionStorage.getItem(pendingSlot)).toBe(saved)
      expect(action(view, '查询原下达结果')).toBeDefined()
      expect(view.find('form').exists()).toBe(false)
    } finally {
      view.unmount()
    }
  })

  describe('下达错误正文扫描上限', () => {
    const business = 'WORK_ORDER_QUALITY_OBLIGATION_REQUIRED'
    const protection = 'OPERATIONS_OUTCOME_UNKNOWN'
    const replyBody = (details: unknown) => ({ code: 409, message: business, details })

    function wide(nodes: number, last: string) {
      // 根对象、code、message 和 details 数组占四个节点。
      return replyBody([...Array<null>(nodes - 5).fill(null), last])
    }

    function deep(depth: number, last: string) {
      let details: unknown = last
      for (let current = 1; current < depth; current++) details = [details]
      return replyBody(details)
    }

    function withRawBody(bytes: number, last: string) {
      const prefix = JSON.stringify(replyBody(last)).slice(0, -1) + ',"note":"'
      const suffix = '"}'
      const remaining = bytes - new TextEncoder().encode(prefix + suffix).byteLength
      const responseText = prefix + '界'.repeat(Math.floor(remaining / 3)) + 'a'.repeat(remaining % 3) + suffix
      return { data: JSON.parse(responseText), request: { responseType: 'text', responseText } }
    }

    it.each([
      ['第 10000 个节点命中', () => ({ data: wide(10_000, protection) }), true],
      ['第 10000 个节点未命中', () => ({ data: wide(10_000, '普通诊断') }), false],
      ['第 10001 个节点超限', () => ({ data: wide(10_001, '普通诊断') }), true],
      ['深度 64 命中', () => ({ data: deep(64, protection) }), true],
      ['深度 64 未命中', () => ({ data: deep(64, '普通诊断') }), false],
      ['深度 65 超限', () => ({ data: deep(65, '普通诊断') }), true],
      ['原始 UTF-8 正文 256 KiB 命中', () => withRawBody(256 * 1024, protection), true],
      ['原始 UTF-8 正文 256 KiB 未命中', () => withRawBody(256 * 1024, '普通诊断'), false],
      ['原始 UTF-8 正文多一个字节', () => withRawBody(256 * 1024 + 1, '普通诊断'), true],
      ['仅解析正文 UTF-8 少一个字节', () => ({ data: withRawBody(256 * 1024 - 1, '普通诊断').data }), false],
      ['仅解析正文 UTF-8 恰到上限且为确定拒绝', () => ({ data: withRawBody(256 * 1024, '普通诊断').data }), false],
      ['仅解析正文 UTF-8 恰到上限且有保护码', () => ({ data: withRawBody(256 * 1024, protection).data }), true],
      ['仅解析正文 UTF-8 多一个字节', () => ({ data: withRawBody(256 * 1024 + 1, '普通诊断').data }), true],
      ['只有超过上限的 Content-Length', () => ({
        data: replyBody('普通诊断'), headers: { 'content-length': String(256 * 1024 + 1) },
      }), true],
    ] as const)('%s 时应用安全恢复策略', async (_label, makeResponse, keep) => {
      const newId = vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
      const view = await submitUntilRollback()
      try {
        api.release.mockRejectedValueOnce({ response: { status: 409, ...makeResponse() } })
        await action(view, '按原请求重试')!.trigger('click')
        await flushPromises()

        expect(api.release.mock.calls).toHaveLength(2)
        expect(api.release.mock.calls[1]?.[0]).toEqual(api.release.mock.calls[0]?.[0])
        expect(newId).toHaveBeenCalledTimes(1)
        expect(action(view, '查询原下达结果') !== undefined).toBe(keep)
        expect(view.find('form').exists()).toBe(!keep)
        expect(view.get('[role="status"]').text()).toContain(keep ? '待核实' : '缺少已登记的质量义务')
        expect(action(view, '按原请求重试')).toBeUndefined()
        expect(action(view, '放弃已回滚的请求')).toBeUndefined()
        const saved = sessionStorage.getItem(pendingSlot)
        if (keep) {
          expect(JSON.parse(saved ?? 'null')).toMatchObject({
            command: api.release.mock.calls[0]?.[0], rolledBack: false,
          })
        } else {
          expect(saved).toBeNull()
        }
      } finally {
        view.unmount()
      }
    })
  })

  it.each([
    [409, 'REL_OUTSIDE_WINDOW', '当前时间超出用途许可窗口'],
    [409, 'DEV_CLAIM_POLICY_INACTIVE', '偏离占用政策当前未生效'],
    [412, 'RESOURCE_CLAIM_REVISION_CHANGED', '资源 Claim 版本已变更'],
    [422, 'UNRECOGNIZED_CONFLICT', '下达未提交，请核对当前工单、许可和原件'],
  ] as const)('同键收到确定拒绝 %s %s 后立即恢复改稿', async (status, code, reason) => {
    const newId = vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const view = await submitUntilRollback()
    try {
      api.release.mockRejectedValueOnce({ response: { status, data: { code: status, message: code } } })
      api.original.mockRejectedValueOnce(rejection(404, 'RESOURCE_NOT_FOUND'))
      await action(view, '按原请求重试')!.trigger('click')
      await flushPromises()

      expect(api.release.mock.calls[1]?.[0]).toEqual(api.release.mock.calls[0]?.[0])
      expect(newId).toHaveBeenCalledTimes(1)
      expect(view.get('[role="status"]').text()).toContain(reason)
      expect(sessionStorage.getItem(pendingSlot)).toBeNull()
      expect(action(view, '查询原下达结果')).toBeUndefined()
      expect(api.original).not.toHaveBeenCalled()
      expect(view.find('form').exists()).toBe(true)
    } finally {
      view.unmount()
    }
    const refreshed = panel()
    try {
      api.context.mockResolvedValueOnce(context(first, '当前工序'))
      await refreshed.get('button').trigger('click')
      await flushPromises()
      expect(refreshed.find('form').exists()).toBe(true)
      expect(action(refreshed, '查询原下达结果')).toBeUndefined()
      expect(api.release).toHaveBeenCalledTimes(2)
    } finally {
      refreshed.unmount()
    }
  })

  it('同键收到 400 下达请求不完整时清除记录并恢复改稿', async () => {
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const view = await submitUntilRollback()
    try {
      api.release.mockRejectedValueOnce(rejection(400, 'WORK_ORDER_RELEASE_INVALID'))
      await action(view, '按原请求重试')!.trigger('click')
      await flushPromises()

      expect(api.release.mock.calls[1]?.[0]).toEqual(api.release.mock.calls[0]?.[0])
      expect(view.get('[role="status"]').text()).toBe('下达请求不完整，请核对工单和工序。')
      expect(sessionStorage.getItem(pendingSlot)).toBeNull()
      expect(view.find('form').exists()).toBe(true)
    } finally {
      view.unmount()
    }
  })

  it.each([
    [409, 'OPERATIONS_OUTCOME_UNKNOWN'],
    [409, 'ORIGINAL_OPERATION_INPUT_CONFLICT'],
    [403, 'FORBIDDEN'],
    [404, 'RESOURCE_NOT_FOUND'],
  ] as const)('同键重试收到 %s %s 时保留原键和原正文', async (status, code) => {
    const newId = vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const view = await submitUntilRollback()
    api.release.mockRejectedValueOnce(rejection(status, code))
    await action(view, '按原请求重试')!.trigger('click')
    await flushPromises()
    expect(api.release.mock.calls[1]?.[0]).toEqual(api.release.mock.calls[0]?.[0])
    expect(newId).toHaveBeenCalledTimes(1)
    expect(JSON.parse(sessionStorage.getItem(pendingSlot)!).command).toEqual(api.release.mock.calls[0]?.[0])
    expect(view.get('[role="status"]').text()).toContain('待核实')
    expect(view.find('form').exists()).toBe(false)
    expect(action(view, '按原请求重试')).toBeUndefined()
    expect(action(view, '放弃已回滚的请求')).toBeUndefined()
    view.unmount()
  })

  it('刷新后原键 404 且当前工单确认未下达时恢复改稿', async () => {
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const beforeRefresh = await submitUntilRollback()
    beforeRefresh.unmount()
    const view = panel()
    api.original.mockRejectedValueOnce(rejection(404, 'RESOURCE_NOT_FOUND'))
    api.context.mockResolvedValueOnce(context(first, '当前工序'))
    await action(view, '查询原下达结果')!.trigger('click')
    await flushPromises()
    expect(api.original).toHaveBeenCalledWith(first.workOrderId, operationId)
    expect(api.context).toHaveBeenCalledTimes(2)
    expect(api.context).toHaveBeenLastCalledWith(first.workOrderId, first.snapshotId)
    expect(view.get('[role="status"]').text()).toContain('下达未提交')
    expect(view.find('form').exists()).toBe(true)
    expect(sessionStorage.getItem(pendingSlot)).toBeNull()
    expect(api.release).toHaveBeenCalledTimes(1)
    view.unmount()
  })

  it.each([403, 404])('原键查询失败且当前读权不可确认时保留记录（%s）', async status => {
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const beforeRefresh = await submitUntilRollback()
    const view = status === 403 ? beforeRefresh : panel()
    if (view !== beforeRefresh) beforeRefresh.unmount()
    const prior = sessionStorage.getItem(pendingSlot)
    api.original.mockRejectedValueOnce(rejection(status, status === 403 ? 'FORBIDDEN' : 'RESOURCE_NOT_FOUND'))
    api.context.mockRejectedValueOnce(rejection(404, 'RESOURCE_NOT_FOUND'))
    await action(view, '查询原下达结果')!.trigger('click')
    await flushPromises()
    expect(sessionStorage.getItem(pendingSlot)).toBe(prior)
    expect(view.get('[role="status"]').text()).toContain('待核实')
    expect(view.find('form').exists()).toBe(false)
    expect(view.text()).not.toContain('当前工序')
    expect(action(view, '按原请求重试')).toBeUndefined()
    expect(action(view, '放弃已回滚的请求')).toBeUndefined()
    expect(api.release).toHaveBeenCalledTimes(1)
    view.unmount()
  })

  it('刷新后原键未知的 404 保留记录，即使可读范围仍是草稿', async () => {
    vi.spyOn(crypto, 'randomUUID').mockReturnValue(operationId)
    const beforeRefresh = await submitUntilRollback()
    api.release.mockRejectedValueOnce(rejection(409, 'OPERATIONS_OUTCOME_UNKNOWN'))
    await action(beforeRefresh, '按原请求重试')!.trigger('click')
    await flushPromises()
    beforeRefresh.unmount()
    const view = panel()
    const prior = sessionStorage.getItem(pendingSlot)
    api.original.mockRejectedValueOnce(rejection(404, 'RESOURCE_NOT_FOUND'))
    api.context.mockResolvedValueOnce(context(first, '当前工序'))
    await action(view, '查询原下达结果')!.trigger('click')
    await flushPromises()
    expect(sessionStorage.getItem(pendingSlot)).toBe(prior)
    expect(view.find('form').exists()).toBe(false)
    expect(api.release).toHaveBeenCalledTimes(2)
    view.unmount()
  })
})
