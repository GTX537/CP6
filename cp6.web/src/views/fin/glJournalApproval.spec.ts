import { beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { clearApproval, markApprovalRollback, matchesApprovalResult, matchesApprovalStatus,
  pendingApproval, rememberApproval, type GlApprovalIntent } from './glJournalApproval'
import GlJournalApprovalPanel from './GlJournalApprovalPanel.vue'

const auth = vi.hoisted(() => ({ stamp: '模拟身份甲' }))
const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => auth.stamp, AUTH_EVENT: 'simulated-approval-auth' }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))

const ledger = '0c1060dd-1c19-4abc-a520-c51cee5d9afd'
const commandId = '5b7a4980-12fd-46f3-b5ef-290dd6802dd7'
const journalId = '27a91e02-999d-4a2a-b7bf-0579fb7a9085'
const eventId = '28e762c2-88a3-4dde-aa4d-8e66f75e14f3'
const target = { journalId, eventId, revision: 1 }
const result = { journalId, eventId, commandId, revision: 1, kind: 'COMPLETED', state: 'PENDING_REVIEW',
  approval: { submissionId: ledger, decisionId: null } }

function intent(): GlApprovalIntent {
  return { stamp: auth.stamp, ledger, target: { ...target }, action: 'submit',
    command: { commandId, expectedRevision: 1, reason: '隔离模拟送审' }, knownRollback: false }
}

describe('GL 送审原结果', () => {
  beforeEach(() => { sessionStorage.clear(); auth.stamp = '模拟身份甲' })

  it('双方同缺、任一侧缺失、空串、原型继承和非有限修订不能匹配', () => {
    const original = intent()
    expect(matchesApprovalResult({ ...original, target: { eventId, revision: 1 } },
      { ...result, journalId: undefined })).toBe(false)
    expect(matchesApprovalResult({ ...original, command: { commandId: '', expectedRevision: 1 } }, result)).toBe(false)
    expect(matchesApprovalResult(original, { ...result, commandId: null })).toBe(false)
    expect(matchesApprovalResult(original, Object.create(result))).toBe(false)
    expect(matchesApprovalResult(original, { ...result, approval: { submissionId: '', decisionId: null } })).toBe(false)
    expect(matchesApprovalResult({ ...original, action: 'apply-decision' }, { ...result, state: 'REJECTED' })).toBe(false)
    for (const revision of [NaN, Infinity, null, '', undefined]) {
      expect(matchesApprovalResult({ ...original, target: { ...target, revision } }, { ...result, revision })).toBe(false)
    }
  })

  it('UUID 按值比较，并且只接受相同修订、键和对应动作结果', () => {
    const original = intent()
    expect(matchesApprovalResult(original, { ...result, journalId: journalId.toUpperCase(), eventId: `{${eventId}}` })).toBe(true)
    expect(matchesApprovalResult(original, { ...result, revision: 2 })).toBe(false)
    expect(matchesApprovalResult(original, { ...result, state: 'REJECTED' })).toBe(false)
  })

  it('隔离旧身份和迟到结果，只有匹配当前存储记录才能清理', () => {
    const first = intent()
    rememberApproval(first)
    markApprovalRollback(first)
    const retry = pendingApproval(ledger, target)!
    expect(retry.command).toEqual(first.command)
    expect(retry.knownRollback).toBe(true)
    const replacement = { ...retry, command: { ...retry.command, commandId: journalId } }
    rememberApproval(replacement)
    clearApproval(first)
    expect(pendingApproval(ledger, target)).toEqual(replacement)
    auth.stamp = '模拟身份乙'
    expect(pendingApproval(ledger, target)).toBeNull()
  })

  it('同一审批可有 APPLIED 应用回执和 REJECTED 业务状态', () => {
    const rejected = { journalId, revision: 1, approvalState: 'REJECTED', businessState: 'REJECTED',
      submissionId: commandId, decisionId: eventId, application: 'APPLIED', outcomeCode: 'JOURNAL_REJECTED',
      canSubmit: false, canApply: true, canWithdraw: false, rowVersion: 'AAAAAAAAAAE=' }
    expect(matchesApprovalStatus(target, rejected)).toBe(true)
    expect(matchesApprovalStatus(target, { ...rejected, decisionId: '' })).toBe(false)
    expect(matchesApprovalStatus(target, { ...rejected, outcomeCode: undefined })).toBe(false)
    expect(matchesApprovalStatus(target, { ...rejected, rowVersion: '' })).toBe(false)
  })
})

describe('GL 审批按钮和原键恢复', () => {
  beforeEach(() => {
    sessionStorage.clear()
    auth.stamp = '模拟身份甲'
    vi.resetAllMocks()
  })

  async function panel() {
    const status = { journalId, revision: 1, approvalState: 'REJECTED', businessState: 'PENDING_REVIEW',
      submissionId: ledger, decisionId: commandId, application: null, outcomeCode: null,
      canSubmit: false, canApply: true, canWithdraw: false, rowVersion: 'AAAAAAAAAAE=' }
    api.get.mockResolvedValue(status)
    const wrapper = mount(GlJournalApprovalPanel, { props: { ledger, target, dirty: false }, global: {
      components: {
        ElTable: { template: '<section><slot /></section>' }, ElTableColumn: { template: '<div />' },
        ElAlert: { props: ['title'], template: '<span>{{ title }}</span>' },
        ElButton: { template: '<button><slot /></button>' },
        ElInput: { props: ['modelValue'], emits: ['input'],
          template: '<input :value="modelValue" @input="$emit(\'input\', $event.target.value)" />' },
      },
    } })
    await flushPromises()
    const click = async (title: string) => {
      await wrapper.findAll('button').find(button => button.text() === title)!.trigger('click')
      await flushPromises()
    }
    return { wrapper, click }
  }

  it('应用确认回滚后复用原行版本和说明，重试丢回包继续保护原键', async () => {
    api.post.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
      .mockRejectedValueOnce(new Error('隔离模拟丢回包'))
    const { wrapper, click } = await panel()
    await wrapper.get('input').setValue('隔离模拟应用拒绝')
    await click('应用审批决定')
    const first = pendingApproval(ledger, target)!
    expect(first.knownRollback).toBe(true)
    expect(first.command).toMatchObject({ expectedRowVersion: 'AAAAAAAAAAE=', reason: '隔离模拟应用拒绝' })
    await click('按原键重试')
    expect(api.post.mock.calls[1]?.[1]).toEqual(api.post.mock.calls[0]?.[1])
    expect(pendingApproval(ledger, target)).toEqual({ ...first, knownRollback: false })
    expect(wrapper.find('input').exists()).toBe(false)
    api.get.mockResolvedValueOnce({ ...result, commandId: first.command.commandId, state: 'REJECTED',
      approval: { submissionId: ledger, decisionId: commandId } })
    await click('查询原结果')
    expect(pendingApproval(ledger, target)).toBeNull()
    wrapper.unmount()
  })

  it('切换凭证后丢弃迟到回执并保留原凭证的恢复记录', async () => {
    let finish!: (value: unknown) => void
    api.post.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    const { wrapper, click } = await panel()
    await wrapper.get('input').setValue('隔离模拟切换前应用')
    await click('应用审批决定')
    const first = pendingApproval(ledger, target)!
    await wrapper.setProps({ target: { ...target, journalId: commandId, eventId: ledger } })
    finish({ ...result, commandId: first.command.commandId, state: 'REJECTED',
      approval: { submissionId: ledger, decisionId: commandId } })
    await flushPromises()
    expect(pendingApproval(ledger, target)).toEqual(first)
    expect(wrapper.findAll('button').some(button => button.text() === '查询原结果')).toBe(false)
    wrapper.unmount()
  })
})
