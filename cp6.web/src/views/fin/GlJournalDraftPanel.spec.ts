import { flushPromises, mount } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { clearGlDraftAuthority, pendingGlDraft } from './glJournalDraft'
import GlJournalDraftPanel from './GlJournalDraftPanel.vue'

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))

const ledgerId = 'ab989af0-d0f7-40d1-9e7b-208916904401'
const eventId = 'ab989af0-d0f7-40d1-9e7b-208916904402'
const journalId = 'ab989af0-d0f7-40d1-9e7b-208916904403'
const choice = { ledgerId, legalEntityKey: 'SIMULATED', ledgerKey: '模拟账套', currency: 'CNY', businessDate: '2026-11-05' }

const select = { name: 'ElSelect', props: ['modelValue'], emits: ['update:modelValue', 'change'], template: '<div><slot /></div>' }

beforeEach(() => {
  vi.resetAllMocks()
  localStorage.clear()
  sessionStorage.clear()
  clearGlDraftAuthority()
  api.get.mockImplementation(async (url: string) => url.endsWith('/options')
    ? { choices: [choice], canDraft: true, canRevise: true } : [])
})

async function page() {
  const wrapper = mount(GlJournalDraftPanel, {
    global: {
      directives: { loading: () => {} },
      components: {
        ElCard: { template: '<section><slot /></section>' },
        ElSelect: select,
        ElOption: { template: '<span />' },
        ElTable: { template: '<section><slot /></section>' },
        ElTableColumn: { template: '<span />' },
        ElButton: { template: '<button><slot /></button>' },
        ElAlert: { props: ['title'], template: '<span>{{ title }}</span>' },
        ElDialog: { props: ['modelValue'], template: '<div v-if="modelValue"><slot /><slot name="footer" /></div>' },
        ElForm: { template: '<form><slot /></form>' },
        ElFormItem: { template: '<span><slot /></span>' },
        ElDatePicker: { template: '<span />' },
        ElInput: { template: '<span />' },
      },
    },
  })
  await flushPromises()
  const selector = wrapper.getComponent(select)
  selector.vm.$emit('update:modelValue', ledgerId)
  selector.vm.$emit('change', ledgerId)
  await flushPromises()
  const click = async (label: string) => {
    await wrapper.findAll('button').find(button => button.text() === label)!.trigger('click')
    await flushPromises()
  }
  return { wrapper, click }
}

describe('账套凭证草稿页面', () => {
  it('保存丢回包后按原键查询，匹配结果才清理原提交', async () => {
    api.post.mockRejectedValueOnce(new Error('模拟响应丢失'))
    const { wrapper, click } = await page()
    await click('新建草稿')
    await click('保存草稿')
    const pending = pendingGlDraft(ledgerId)!
    expect(api.post.mock.calls[0]?.[1]).toEqual(pending.command)
    api.get.mockResolvedValueOnce({ kind: 'COMPLETED', requestId: pending.command.commandId, journalId, revision: 1, state: 'DRAFT' })
    await click('查询原结果')
    expect(pendingGlDraft(ledgerId)).toEqual(pending)
    api.get.mockResolvedValueOnce({
      kind: 'COMPLETED', commandId: pending.command.commandId, eventId, journalId, revision: 1, state: 'DRAFT',
    })
    await click('查询原结果')
    expect(pendingGlDraft(ledgerId)).toBeUndefined()
    wrapper.unmount()
  })

  it('当前身份变化时丢弃迟到回执和旧表单', async () => {
    let finish!: (result: unknown) => void
    api.post.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    const { wrapper, click } = await page()
    await click('新建草稿')
    await click('保存草稿')
    const pending = pendingGlDraft(ledgerId)!
    localStorage.setItem(AUTH_EPOCH, '切换至新身份')
    window.dispatchEvent(new Event(AUTH_EVENT))
    finish({ kind: 'COMPLETED', commandId: pending.command.commandId, journalId, eventId, revision: 1, state: 'DRAFT' })
    await flushPromises()
    expect(pendingGlDraft(ledgerId)).toBeUndefined()
    expect(wrapper.findAll('button').some(button => button.text() === '保存草稿')).toBe(false)
    wrapper.unmount()
  })

  it('确认中止可按原键重试，重试丢回包会重新保护待查原件', async () => {
    api.post.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
      .mockRejectedValueOnce(new Error('模拟响应丢失'))
    const { wrapper, click } = await page()
    await click('新建草稿')
    await click('保存草稿')
    const original = pendingGlDraft(ledgerId)!
    expect(original.knownRollback).toBe(true)
    expect(wrapper.findAll('button').some(button => button.text() === '查询原结果')).toBe(false)
    await click('按原键重试')
    expect(api.post.mock.calls[1]?.[1]).toEqual(api.post.mock.calls[0]?.[1])
    expect(pendingGlDraft(ledgerId)?.knownRollback).toBe(false)
    await click('关闭')
    expect(pendingGlDraft(ledgerId)?.command.commandId).toBe(original.command.commandId)
    wrapper.unmount()
  })

  it('确认中止后替换草稿分配新键，来源页签清理原草稿', async () => {
    api.post.mockRejectedValue({ response: { status: 422, data: { message: 'GL_DRAFT_INVALID' } } })
    const { wrapper, click } = await page()
    await click('新建草稿')
    await click('保存草稿')
    const original = pendingGlDraft(ledgerId)!
    await click('新建草稿')
    expect(pendingGlDraft(ledgerId)).toBeUndefined()
    await click('保存草稿')
    expect(pendingGlDraft(ledgerId)?.command.commandId).not.toBe(original.command.commandId)
    await click('来源收件')
    expect(pendingGlDraft(ledgerId)).toBeUndefined()
    wrapper.unmount()
  })
})
