import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import QuoteIssuePanel from './QuoteIssuePanel.vue'
import FormalQuotePanel from './FormalQuotePanel.vue'
import { matchesQuote } from './formalQuote'
import { historyFor, validReceipt } from './formalQuoteChecks'
import { original, read } from './formalQuoteSamples'
import type { QuoteIntent, QuoteReceipt } from './formalQuoteContract'

const api = vi.hoisted(() => ({ stamp: '业务甲', post: vi.fn(), get: vi.fn(), put: vi.fn() }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', identityStamp: () => api.stamp }))
const root = '4729c2f0-8b72-4a0e-b601-992e45cca841'
const approval = '1476ff64-3ccd-4ce5-8ad6-ebe87ee50791'
const label = '"QTN1:' + root + ':5:' + 'a'.repeat(64) + '"'
const head = { quoteId: root, phase: 'APPROVED', eTag: label, applicationId: approval, versionNo: 0,
  body: { offerKey: 'A', staffCd: 'S', baseCd: 'B' } } as QuoteReceipt

function open() {
  return mount(QuoteIssuePanel, { props: { head, draft: head.body },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] } })
}

beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  api.stamp = '业务甲'
  vi.resetAllMocks()
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: (_: string, fn: () => Promise<void>) => fn(),
  } })
  api.get.mockResolvedValue({ data: head })
})

describe('来源认领和封存', () => {
  it('提交前保存原编号，重挂和查回失败不自动发送，身份切换隔离', async () => {
    api.post.mockImplementation(() => {
      expect(localStorage.length).toBe(1)
      return new Promise(() => {})
    })
    const first = open()
    await first.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    first.unmount()
    const second = open()
    await flushPromises()
    expect(second.find('[data-offer-seal]').exists()).toBe(false)
    api.get.mockRejectedValueOnce({ response: { status: 404, headers: { 'cache-control': 'no-store' } } })
    await second.get('[data-offer-recover]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(1)
    expect(api.post).toHaveBeenCalledOnce()
    api.stamp = '业务乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(second.find('[data-offer-recover]').exists()).toBe(false)
    expect(second.find('[data-offer-resend]').exists()).toBe(false)
    second.unmount()
  })

  it('页面锁不可用或目标已改变时不发写请求', async () => {
    const panel = open()
    api.get.mockResolvedValueOnce({ data: { ...head, eTag: label + 'x' } })
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    expect(panel.text()).toContain('页面锁')
    panel.unmount()
  })
})

describe('操作原件核对', () => {
  it.each(['合法', '双方缺字段', '单侧缺字段', '错误主体', '错误版本', '错误标签', '金额缺失'])('封存答复 %s', async variant => {
    api.post.mockImplementation((_url, input, options) => {
      const request = structuredClone(input)
      const data = {
        commandKey: options.headers['Idempotency-Key'], ifMatch: label, request, outcome: 'COMMITTED',
        revision: 6, versionNo: 1, eTag: '"QTN1:' + root + ':6:' + 'c'.repeat(64) + '"',
        control: { quoteId: root.toUpperCase(), versionNo: 1, revision: 1, status: 'DRAFT',
          digest: 'b'.repeat(64), net: '123.45', currency: 'CNY',
          eTag: '"QTN-CONTROL:' + root + ':1:1"' },
      }
      if (variant === '双方缺字段') { delete input.approvalId; delete request.approvalId }
      if (variant === '单侧缺字段') delete request.approvalId
      if (variant === '错误主体') data.control.quoteId = approval
      if (variant === '错误版本') data.control.versionNo++
      if (variant === '错误标签') data.ifMatch = data.eTag
      if (variant === '金额缺失') data.control.net = ''
      return { data }
    })
    const panel = open()
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    expect(localStorage.length).toBe(variant === '合法' ? 0 : 1)
    expect(!!panel.emitted('applied')).toBe(variant === '合法')
    panel.unmount()
  })
})

describe('办理要约', () => {
  const draft = {
    title: '校准', legalEntityKey: 'L', baseCd: 'B', staffCd: 'S', offerKey: 'A',
    mode: 'STANDARD_FORMAL', manualOriginReason: '客户委托', lines: [],
    customer: { owner: 'Main.BP', id: approval, version: '1', digest: 'd'.repeat(64), purpose: 'QUOTE_READ' },
    terms: { qtnNotes: Array(15).fill(null), calcNotes: Array(8).fill(null), memo: Array(3).fill(null), printTotal: true },
  }
  it.each([false, true])('选择已受理来源，改稿后失效，重新选择才能保存，断线重发=%s', async resend => {
    const panel = open()
    const current = { ...head, phase: 'DRAFT', body: draft }
    await panel.setProps({ head: current, draft })
    api.get.mockResolvedValue({ data: current })
    api.post.mockResolvedValue({ data: { quoteId: root, kind: 'INTAKE', handoffId: approval, intakeId: ' 受理单 ',
      ifMatch: label, customer: approval.toUpperCase(), offerKey: 'A', context: '已核候选',
      expiresAt: new Date(Date.now() + 600000).toISOString() } })
    await panel.get('[data-offer-kind]').setValue('INTAKE')
    await panel.get('[data-offer-id]').setValue(approval.toUpperCase())
    await panel.get('[data-offer-lookup]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('受理单')
    await panel.setProps({ draft: { ...draft, title: '修改标题' } })
    expect(panel.find('[data-offer-save]').exists()).toBe(false)
    await panel.get('[data-offer-lookup]').trigger('click')
    await flushPromises()
    if (resend) api.put.mockRejectedValueOnce(Error('断线'))
    api.put.mockImplementation((_url, input, options) => ({ data: {
      commandKey: options.headers['Idempotency-Key'], ifMatch: label, request: input, outcome: 'COMMITTED',
      revision: 6, versionNo: 0, eTag: '"QTN1:' + root + ':6:' + 'e'.repeat(64) + '"',
    } }))
    await panel.get('[data-offer-save]').trigger('click')
    await flushPromises()
    expect(api.put.mock.calls[0]?.[1].body.title).toBe('修改标题')
    if (resend) {
      await panel.setProps({ draft: { ...draft, title: '本机另改的标题' } })
      api.get.mockRejectedValueOnce(Error('查询断线'))
      await panel.get('[data-offer-resend]').trigger('click')
      await flushPromises()
      expect(api.put.mock.calls[1]).toEqual(api.put.mock.calls[0])
    }
    expect(panel.emitted('applied')).toEqual([[root, 'A']])
    panel.unmount()
  })
  it('审批人停用导致封存回滚，改稿后按原号核对结束并重新选源', async () => {
    const panel = open()
    api.post.mockImplementationOnce(rolledBack(404, 'RESOURCE_NOT_FOUND'))
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    const pending = JSON.parse(localStorage.getItem(localStorage.key(0)!)!)
    expect(pending.status).toBe('RETRY')
    const current = { ...head, phase: 'DRAFT', body: draft, eTag: label.replace(':5:', ':6:') }
    await panel.setProps({ head: current, draft })
    expect(panel.find('[data-offer-kind]').exists()).toBe(false)
    api.post.mockResolvedValueOnce({ data: {
      knowledge: 'REJECTED', noEffectProven: false, reason: 'RESOURCE_NOT_FOUND', result: null,
    } })
    await panel.findAll('button').find(b => b.text() === '核对回滚并结束')!.trigger('click')
    await flushPromises()
    expect(api.post.mock.calls.at(-1)).toEqual([expect.stringMatching('/commands/' + pending.key + '/check$'),
      pending.input, { headers: { 'If-Match': label } }])
    expect(localStorage.length).toBe(0)
    expect(panel.emitted('applied')).toBeUndefined()
    api.post.mockResolvedValueOnce({ data: { quoteId: root, kind: 'MANUAL', ifMatch: current.eTag,
      customer: approval, offerKey: draft.offerKey, context: '核对客户', expiresAt: new Date(Date.now() + 600000).toISOString() } })
    await panel.get('[data-offer-kind]').setValue('MANUAL')
    await panel.get('[data-offer-lookup]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-offer-save]').exists()).toBe(true)
    panel.unmount()
  })
  it('保存回滚核对结束后改稿，必须重新选源并另用新号', async () => {
    const panel = open()
    const current = { ...head, phase: 'DRAFT', body: draft }
    await panel.setProps({ head: current, draft })
    api.get.mockResolvedValue({ data: current })
    api.post.mockImplementation((url: string) => url.endsWith('/check')
      ? { data: { knowledge: 'NOT_OBSERVED', noEffectProven: false } }
      : { data: { quoteId: root, kind: 'MANUAL', ifMatch: label, customer: approval, offerKey: 'A',
        context: '核对客户', expiresAt: new Date(Date.now() + 600000).toISOString() } })
    api.put.mockImplementationOnce(unavailable).mockImplementationOnce(rolledBack(412, 'QUOTE_CONTEXT_STALE'))
    await panel.get('[data-offer-kind]').setValue('MANUAL')
    for (const title of ['校准', '改稿后报价']) {
      await panel.setProps({ draft: { ...draft, title } })
      expect(panel.find('[data-offer-save]').exists()).toBe(false)
      await panel.get('[data-offer-lookup]').trigger('click')
      await flushPromises()
      await panel.get('[data-offer-save]').trigger('click')
      await flushPromises()
      if (title === '校准') {
        await panel.findAll('button').find(b => b.text() === '核对回滚并结束')!.trigger('click')
        await flushPromises()
      }
    }
    expect(api.put.mock.calls[1]![1].body.title).toBe('改稿后报价')
    expect(api.put.mock.calls[1]![2].headers['Idempotency-Key']).not.toBe(api.put.mock.calls[0]![2].headers['Idempotency-Key'])
    expect(localStorage.length).toBe(0)
    expect(panel.find('[data-offer-save]').exists()).toBe(false)
    panel.unmount()
  })
  it.each([false, true])('按准确父版预览，改号使预览失效，回包仅切到新根，断线重发=%s', async resend => {
    const panel = open()
    const current = { ...head, body: draft, phase: 'SEALED', versionNo: 1 }
    await panel.setProps({ head: current, draft })
    api.get.mockResolvedValue({ data: current })
    api.post.mockImplementation((url, input, options) => url.endsWith('/preview') ? { data: input } : { data: {
      commandKey: options.headers['Idempotency-Key'], ifMatch: label, request: input, outcome: 'COMMITTED',
      revision: 1, versionNo: 0, eTag: '"QTN1:' + input.quoteId + ':1:' + 'c'.repeat(64) + '"',
    } })
    await panel.get('[data-offer-number]').setValue('B')
    await panel.get('[data-offer-preview]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-offer-copy]').exists()).toBe(true)
    await panel.get('[data-offer-number]').setValue('C')
    expect(panel.find('[data-offer-copy]').exists()).toBe(false)
    await panel.get('[data-offer-preview]').trigger('click')
    await flushPromises()
    if (resend) api.post.mockRejectedValueOnce(Error('断线'))
    await panel.get('[data-offer-copy]').trigger('click')
    await flushPromises()
    if (resend) {
      api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
      await panel.get('[data-offer-resend]').trigger('click')
      await flushPromises()
      expect(api.post.mock.calls[3]).toEqual(api.post.mock.calls[2])
    }
    const request = api.post.mock.calls[2]?.[1]
    expect(request.copy).toMatchObject({ parent: root, version: 1, offerKey: 'C' })
    expect(request.quoteId).not.toBe(root)
    expect(panel.emitted('applied')).toEqual([[request.quoteId, 'C']])
    panel.unmount()
  })
})

const failure = (status: number, code: string, cache = 'no-store') => ({ response: { status,
  data: status === 404 ? { code: 404, message: code } : { code }, headers: { 'cache-control': cache } } })
function rolledBack(status: number, code: string, cache = 'no-store') {
  return (_url: string, _input: unknown, config: { headers: Record<string, string> }) => {
    const { response } = failure(status, code, cache)
    return Promise.reject({ response: { ...response, data: { ...response.data,
      commandKey: config.headers['Idempotency-Key'], noEffectProven: true } } })
  }
}
const unavailable = rolledBack(503, 'QUOTE_SOURCE_UNAVAILABLE')

describe('VA41 新组件与正式报价工作区', () => {
  const real = (name: string): QuoteReceipt => ({ ...read(name), evidenceMode: 'REAL' })
  function workbench() {
    return mount(FormalQuotePanel, { props: { legacy: {} },
      global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] } })
  }
  async function load(value: QuoteReceipt) {
    api.get.mockResolvedValue({ data: value })
    const panel = workbench()
    await panel.get('[data-root]').setValue(value.quoteId)
    await panel.get('[data-load]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-phase]').exists()).toBe(true)
    return panel
  }

  it('单读保留业务要约号，旧复制原命令仍核对派生号', () => {
    const copy = real('copy')
    const intent = original('copy')
    api.stamp = intent.identityStamp
    const reply = { ...read('copy'), request: intent.command }
    expect(matchesQuote(intent, reply)).toBe(true)
    copy.body.offerKey = reply.body.offerKey = 'OFFER-B'
    expect(matchesQuote(intent, reply)).toBe(false)
    expect(validReceipt(copy, copy.quoteId)).toBe(true)
    copy.body.offerKey = ' '
    expect(validReceipt(copy, copy.quoteId)).toBe(false)
  })

  it('同根历史和后续命令必须沿用原业务要约号', () => {
    const past = real('seal'), later = real('revise')
    for (const value of [past, later]) {
      value.copiedFrom = approval
      value.copiedVersion = 1
      value.body.offerKey = 'OFFER-B'
      expect(validReceipt(value, value.quoteId)).toBe(true)
    }
    expect(historyFor(later, past, 1)).toBe(past)
    const intent: QuoteIntent = original('revise')
    api.stamp = intent.identityStamp
    const basis = { ...intent.basis!, evidenceMode: 'REAL' as const, copiedFrom: approval, copiedVersion: 1, body: past.body }
    const reply = { ...later, request: intent.command }
    expect(matchesQuote({ ...intent, basis }, reply)).toBe(true)
    later.body.offerKey = 'OFFER-C'
    expect(historyFor(later, past, 1)).toBeUndefined()
    expect(matchesQuote({ ...intent, basis }, reply)).toBe(false)
  })

  it.each([false, true])('另号复制后父页读取，刷新后重新选价和保存，读取错号=%s', async wrong => {
    const parent = real('seal'), child = real('copy')
    let panel = await load(parent)
    api.post.mockImplementationOnce((_url, input) => ({ data: input }))
      .mockImplementationOnce((_url, input, config) => {
        child.eTag = child.eTag.replace(child.quoteId, input.quoteId)
        child.quoteId = input.quoteId
        child.body.offerKey = wrong ? 'OFFER-C' : input.copy.offerKey
        api.get.mockResolvedValue({ data: child })
        return { data: { commandKey: config.headers['Idempotency-Key'], ifMatch: parent.eTag, request: input,
          outcome: 'COMMITTED', revision: 1, versionNo: 0, eTag: child.eTag } }
      })
    await panel.get('[data-offer-number]').setValue('OFFER-B')
    await panel.get('[data-offer-preview]').trigger('click')
    await flushPromises()
    await panel.get('[data-offer-copy]').trigger('click')
    await flushPromises()
    expect(api.get).toHaveBeenLastCalledWith('/quotations/formal/' + child.quoteId)
    if (wrong) {
      expect(panel.text()).toContain('报价内容不一致')
      expect(panel.find('[data-offer-kind]').exists()).toBe(false)
      panel.unmount()
      return
    }
    expect(panel.find('[data-offer-kind]').exists()).toBe(true)
    expect(panel.get<HTMLInputElement>('[data-root]').element.value).toBe(child.quoteId)
    panel.unmount()
    panel = await load(child)
    const saved = real('save'), lineId = child.body.lines[0]!.lineId
    saved.eTag = saved.eTag.replace(saved.quoteId, child.quoteId)
    saved.quoteId = child.quoteId
    saved.copiedFrom = parent.quoteId
    saved.copiedVersion = parent.versionNo
    saved.body.engineeringLineId = saved.body.lines[0]!.lineId = saved.sources!.lines[0]!.lineId = lineId
    saved.body.offerKey = 'OFFER-B'
    await panel.get('input[placeholder="YYYY-MM-DDTHH:mm:ssZ"]').setValue(saved.body.validUntilUtc!)
    api.post.mockImplementationOnce((_url, request) => ({ data: { quoteId: child.quoteId, eTag: child.eTag, request,
      items: [{ label: '重新选择服务价', body: saved.body }] } }))
    const click = async (text: string) => {
      await panel.findAll('button').find(b => b.text() === text)!.trigger('click')
      await flushPromises()
    }
    await click('查询可用来源')
    expect(api.post.mock.calls[2]![1].offerKey).toBe('OFFER-B')
    await click('重新选择服务价')
    api.post.mockResolvedValueOnce({ data: { quoteId: child.quoteId, kind: 'INTAKE', handoffId: approval,
      intakeId: '受理单', ifMatch: child.eTag, customer: saved.body.customer!.id, offerKey: 'OFFER-B',
      context: '重新核对', expiresAt: new Date(Date.now() + 600000).toISOString() } })
    await panel.get('[data-offer-kind]').setValue('INTAKE')
    await panel.get('[data-offer-id]').setValue(approval.toUpperCase())
    await panel.get('[data-offer-lookup]').trigger('click')
    await flushPromises()
    api.put.mockImplementationOnce((_url, input, config) => {
      api.get.mockResolvedValue({ data: saved })
      return { data: { commandKey: config.headers['Idempotency-Key'], ifMatch: child.eTag, request: input,
        outcome: 'COMMITTED', revision: saved.revision, versionNo: 0, eTag: saved.eTag } }
    })
    await panel.get('[data-offer-save]').trigger('click')
    await flushPromises()
    expect(api.put.mock.calls[0]![1]).toMatchObject({ action: 'SAVE', quoteId: child.quoteId, body: saved.body })
    expect(panel.get('[data-phase]').text()).toContain('修订 2')
    expect(localStorage.length).toBe(0)
    panel.unmount()
  })

  it.each([
    ['save', '保存草稿', '保存并认领要约', '[data-offer-kind]'],
    ['seal', '复制为新报价', '预览另号复制', '[data-offer-preview]'],
    ['apply', '封存不可变版本，不签发', '封存已核对来源的报价', '[data-offer-seal]'],
  ] as const)('已登记稿误点旧操作 %s，保持报价可见且刷新不恢复未知', async (name, action, hint, selector) => {
    const value = real(name)
    const panel = await load(value)
    api.post.mockRejectedValueOnce({ response: { status: 409, data: { code: 'SOURCE_OFFER_CLAIM_REQUIRED' } } })
    await panel.findAll('button').find(b => b.text() === action)!.trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    expect(panel.get('[role="status"]').text()).toContain(hint)
    expect(panel.find(selector).exists()).toBe(true)
    expect(panel.find('[data-recover]').exists()).toBe(false)
    expect(panel.get('[data-root]').attributes('disabled')).toBeUndefined()
    expect(sessionStorage.length).toBe(0)
    panel.unmount()
    const again = await load(value)
    expect(again.find(selector).exists()).toBe(true)
    expect(api.get).toHaveBeenCalledTimes(2)
    again.unmount()
  })

  it('旧操作断线后重挂查回 404 或拒绝，均不能清掉未决原号', async () => {
    const panel = await load(real('save'))
    api.post.mockRejectedValueOnce(Error('断线'))
    await panel.findAll('button').find(b => b.text() === '保存草稿')!.trigger('click')
    await flushPromises()
    const original = sessionStorage.getItem('cp6.qtn.intent.v1')
    expect(original).toBeTruthy()
    panel.unmount()
    api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
      .mockRejectedValueOnce(failure(409, 'SOURCE_OFFER_CLAIM_REQUIRED'))
    const again = workbench()
    await flushPromises()
    await again.get('[data-recover]').trigger('click')
    await flushPromises()
    expect(again.find('[data-recover]').exists()).toBe(true)
    expect(sessionStorage.getItem('cp6.qtn.intent.v1')).toBe(original)
    expect(api.post).toHaveBeenCalledOnce()
    again.unmount()
  })
})

const sealResult = (_url: string, input: unknown, options: { headers: Record<string, string> }) => ({ data: {
  commandKey: options.headers['Idempotency-Key'], ifMatch: label, request: input, outcome: 'COMMITTED',
  revision: 6, versionNo: 1, eTag: '"QTN1:' + root + ':6:' + 'c'.repeat(64) + '"',
  control: { quoteId: root, versionNo: 1, revision: 1, status: 'DRAFT',
    digest: 'b'.repeat(64), net: '123.45', currency: 'CNY', eTag: '"QTN-CONTROL:' + root + ':1:1"' },
} })

describe('按原编号重发', () => {
  async function disconnected() {
    api.post.mockRejectedValueOnce(Error('断线'))
    const first = open()
    await first.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await first.get('[data-offer-recover]').trigger('click')
    await flushPromises()
    first.unmount()
    const panel = open()
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    expect(api.get).toHaveBeenCalledTimes(2)
    expect(panel.text()).not.toContain('核对回滚并结束')
    return panel
  }

  it.each(['查回404', '查询断线'])('断线查回404后重挂，双击只查一次，%s 后原号原体原标签重发成功', async failureMode => {
    const panel = await disconnected()
    api.get.mockRejectedValueOnce(failureMode === '查回404' ? failure(404, 'RESOURCE_NOT_FOUND') : Error('断线'))
    api.post.mockImplementationOnce(sealResult)
    const button = panel.get('[data-offer-resend]')
    await Promise.all([button.trigger('click'), button.trigger('click')])
    await flushPromises()
    expect(api.get).toHaveBeenCalledTimes(3)
    expect(api.get).toHaveBeenLastCalledWith('/main/v1/quotations/commands/' + api.post.mock.calls[0]![2].headers['Idempotency-Key'])
    expect(api.get.mock.invocationCallOrder[2]).toBeLessThan(api.post.mock.invocationCallOrder[1]!)
    expect(api.post).toHaveBeenCalledTimes(2)
    expect(api.post.mock.calls[1]).toEqual(api.post.mock.calls[0])
    expect(panel.emitted('applied')).toEqual([[root, 'A']])
    expect(localStorage.length).toBe(0)
    panel.unmount()
  })

  it.each(['已登记', '未登记', '查回不符'])('当前头已变化，%s 时只采信原件或原标签写答复', async mode => {
    const panel = await disconnected()
    const [url, input, config] = api.post.mock.calls[0]!
    const original = sealResult(url, input, config)
    await panel.setProps({ head: { ...head, eTag: original.data.eTag, phase: 'SEALED', versionNo: 1 } })
    if (mode === '未登记') {
      api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
      api.post.mockImplementationOnce(rolledBack(412, 'QUOTE_STALE'))
    } else api.get.mockResolvedValueOnce(mode === '已登记' ? original : { data: { outcome: 'COMMITTED' } })
    await panel.get('[data-offer-resend]').trigger('click')
    await flushPromises()
    expect(api.get).toHaveBeenCalledTimes(3)
    expect(api.post).toHaveBeenCalledTimes(mode === '未登记' ? 2 : 1)
    if (mode === '未登记') {
      expect(api.post.mock.calls[1]).toEqual(api.post.mock.calls[0])
      expect(panel.text()).toContain('报价已修改')
    }
    expect(!!panel.emitted('applied')).toBe(mode === '已登记')
    expect(localStorage.length).toBe(mode === '查回不符' ? 1 : 0)
    panel.unmount()
  })

  it.each(['身份', '报价', '存档'])('查回期间切换%s，迟到的404不能发出旧请求', async changed => {
    const panel = await disconnected()
    let reject!: (error: unknown) => void
    api.get.mockReturnValueOnce(new Promise((_, fail) => { reject = fail }))
    await panel.get('[data-offer-resend]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    if (changed === '身份') {
      api.stamp = '业务乙'
      window.dispatchEvent(new Event('cp6-auth-changed'))
    } else if (changed === '报价') {
      const other = read('copy')
      await panel.setProps({ head: other, draft: other.body })
    } else localStorage.clear()
    reject(failure(404, 'RESOURCE_NOT_FOUND'))
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    expect(panel.find('[data-offer-resend]').exists()).toBe(false)
    expect(localStorage.length).toBe(changed === '存档' ? 0 : 1)
    panel.unmount()
  })
})

describe('原编号去留', () => {
  const outcomes: [number, string, '重试'?][] = [
    [400, 'QUOTE_COMMAND_INVALID'], [400, 'PRECONDITION_BODY_MISMATCH'], [403, 'FORBIDDEN', '重试'],
    [404, 'RESOURCE_NOT_FOUND', '重试'], [409, 'SOURCE_OFFER_CONFLICT'],
    [409, 'SOURCE_OFFER_CLAIM_REQUIRED'], [409, 'SOURCE_BINDING_CONFLICT'], [409, 'QUOTE_PHASE_CONFLICT'],
    [409, 'QUOTE_ROOT_EXISTS'], [409, 'QUOTE_NOT_EDITABLE'], [409, 'QUOTE_PREDECESSOR_UNPROVEN'],
    [409, 'QTN_SAME_VERSION_CONTENT_CONFLICT'], [409, 'INCOMPLETE'], [409, 'CONFLICT'],
    [409, 'EST_CORRECTION_MISMATCH'], [409, 'QUOTE_APPLICATION_REQUIRED'], [409, 'QUOTE_DECISION_MISMATCH'],
    [409, 'BP_SCOPE_READ_ONLY', '重试'], [412, 'QUOTE_SOURCE_STALE'], [412, 'QUOTE_CONTEXT_STALE'],
    [412, 'QUOTE_ENGINEERING_CHANGED'], [412, 'QUOTE_STALE'], [422, 'QUOTE_INVALID'],
    [503, 'TECHNICAL_RETRY', '重试'], [409, 'LOCK_BUSY', '重试'], [409, 'TEMPORARILY_PAUSED', '重试'],
    [503, 'LOCK_PLAN_UNPROVEN', '重试'], [503, 'QUOTE_SOURCE_UNAVAILABLE', '重试'],
    [503, 'OWNER_PARTICIPANT_UNPROVEN', '重试'], [503, 'AUTHORITY_FENCE_UNAVAILABLE', '重试'],
    [503, 'FUTURE_UNAVAILABLE', '重试'], [409, 'FUTURE_CONFLICT', '重试'],
  ]
  for (const stage of ['首次发送', '回滚后重试', '结果未知后重发']) {
    function prepare() {
      if (stage === '回滚后重试') api.post.mockImplementationOnce(unavailable)
      if (stage === '结果未知后重发') api.post.mockRejectedValueOnce(Error('断线'))
    }
    async function send() {
      const panel = open()
      await panel.get('[data-offer-seal]').trigger('click')
      await flushPromises()
      if (stage !== '首次发送') {
        const resend = stage === '结果未知后重发'
        if (resend) api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
        await panel.get(resend ? '[data-offer-resend]' : '[data-offer-retry]').trigger('click')
        await flushPromises()
        expect(api.post.mock.calls[0]).toEqual(api.post.mock.calls[1])
      }
      return panel
    }
    for (const proven of [true, false]) {
      it.each(outcomes)(stage + (proven ? ' 已证回滚' : ' 无标记') + ' %s %s', async (status, code, action = undefined) => {
        prepare()
        if (proven) api.post.mockImplementationOnce(rolledBack(status, code))
        else api.post.mockRejectedValueOnce(failure(status, code))
        const panel = await send()
        const next = proven ? action : '未知'
        expect(localStorage.length).toBe(next ? 1 : 0)
        expect(panel.find('[data-offer-recover]').exists()).toBe(!!next)
        expect(panel.find('[data-offer-retry]').exists()).toBe(next === '重试')
        expect(panel.find('[data-offer-resend]').exists()).toBe(next === '未知')
        expect(panel.text().includes('核对回滚并结束')).toBe(next === '重试')
        expect(panel.find('[data-offer-seal]').exists()).toBe(!next)
        expect(panel.emitted('applied')).toBeUndefined()
        expect(panel.get('[role=status]').text()).toBeTruthy()
        panel.unmount()
      })
    }
    it.each(['断线', '回包不符', '缺头', '伪指令', '错号', '缺号', '缺码', '假标记', '非布尔值', '提交不明', '已有异体'])(
      stage + ' %s 保留原号供查回或人工重发', async variant => {
        prepare()
        if (variant === '断线') api.post.mockRejectedValueOnce(Error('断线'))
        else if (variant === '回包不符') api.post.mockResolvedValueOnce({ data: { outcome: 'COMMITTED' } })
        else if (variant === '提交不明') api.post.mockRejectedValueOnce(failure(503, 'OPERATIONS_OUTCOME_UNKNOWN'))
        else if (variant === '已有异体') api.post.mockRejectedValueOnce(failure(409, 'COMMAND_KEY_REUSED'))
        else api.post.mockImplementationOnce((_url, _input, config) => {
          const response = failure(409, 'SOURCE_OFFER_CONFLICT').response
          const headers = variant === '缺头' ? {} : variant === '伪指令' ? { 'cache-control': 'private, x-no-store' } : response.headers
          const data = { code: variant === '缺码' ? '' : response.data.code,
            commandKey: variant === '错号' ? approval : variant === '缺号' ? undefined : config.headers['Idempotency-Key'],
            noEffectProven: variant === '假标记' ? false : variant === '非布尔值' ? 'true' : true }
          return Promise.reject({ response: { status: 409, headers, data } })
        })
        const panel = await send()
        const frozen = localStorage.getItem(localStorage.key(0)!)!
        expect(JSON.parse(frozen).status).toBe('UNKNOWN')
        api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
        await panel.get('[data-offer-recover]').trigger('click')
        await flushPromises()
        expect(localStorage.getItem(localStorage.key(0)!)).toEqual(frozen)
        expect(panel.findAll('button').map(b => b.text())).toEqual(['查回原操作', '按原编号重发'])
        panel.unmount()
      })
    it.each(['OWNER_PARTICIPANT_UNPROVEN', 'AUTHORITY_FENCE_UNAVAILABLE'])(stage + ' %s 重挂后可重试也可核对结束', async code => {
      prepare()
      api.post.mockImplementationOnce(rolledBack(503, code, 'private, No-Store'))
      const first = await send()
      const frozen = localStorage.getItem(localStorage.key(0)!)!
      expect(JSON.parse(frozen).status).toBe('RETRY')
      first.unmount()
      const panel = open()
      await flushPromises()
      api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
      await panel.get('[data-offer-recover]').trigger('click')
      await flushPromises()
      expect(localStorage.getItem(localStorage.key(0)!)).toEqual(frozen)
      expect(panel.text()).toContain('核对回滚并结束')
      api.post.mockImplementationOnce(rolledBack(503, code))
      await panel.get('[data-offer-retry]').trigger('click')
      await flushPromises()
      expect(api.post.mock.calls.at(-1)).toEqual(api.post.mock.calls[0])
      api.post.mockResolvedValueOnce({ data: { knowledge: 'REJECTED', noEffectProven: false, reason: code, result: null } })
      await panel.findAll('button').find(b => b.text() === '核对回滚并结束')!.trigger('click')
      await flushPromises()
      expect(localStorage.length).toBe(0)
      expect(panel.emitted('applied')).toBeUndefined()
      panel.unmount()
    })
  }

  it.each(['QUOTE_SOURCE_UNAVAILABLE', 'OWNER_PARTICIPANT_UNPROVEN', 'AUTHORITY_FENCE_UNAVAILABLE'])(
    '%s 回滚后重挂，查回 404 不清号，原号原体重试封存成功', async code => {
      api.post.mockImplementationOnce(rolledBack(503, code)).mockImplementationOnce(sealResult)
      const first = open()
      await first.get('[data-offer-seal]').trigger('click')
      await flushPromises()
      if (code === 'QUOTE_SOURCE_UNAVAILABLE') expect(first.text()).toContain('来源暂不可用')
      first.unmount()
      const panel = open()
      await flushPromises()
      api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
      await panel.get('[data-offer-recover]').trigger('click')
      await flushPromises()
      expect(localStorage.length).toBe(1)
      await panel.get('[data-offer-retry]').trigger('click')
      await flushPromises()
      expect(api.post.mock.calls[1]).toEqual(api.post.mock.calls[0])
      expect(panel.emitted('applied')).toHaveLength(1)
      expect(localStorage.length).toBe(0)
      panel.unmount()
    })

  it.each(['查回', '核对'])('%s声称已登记但回包不符，重挂后可查回或人工重发', async mode => {
    const panel = open()
    api.post.mockImplementationOnce(unavailable)
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    const result = { commandKey: crypto.randomUUID(), outcome: 'COMMITTED' }
    if (mode === '查回') {
      api.get.mockResolvedValueOnce({ data: result })
      await panel.get('[data-offer-recover]').trigger('click')
    } else {
      api.post.mockResolvedValueOnce({ data: { knowledge: 'REGISTERED', noEffectProven: false, result } })
      await panel.findAll('button').find(b => b.text() === '核对回滚并结束')!.trigger('click')
    }
    await flushPromises()
    expect(panel.emitted('applied')).toBeUndefined()
    panel.unmount()
    const again = open()
    await flushPromises()
    expect(again.find('[data-offer-recover]').exists()).toBe(true)
    expect(again.find('[data-offer-resend]').exists()).toBe(true)
    expect(again.find('[data-offer-retry]').exists()).toBe(false)
    expect(again.text()).not.toContain('核对回滚并结束')
    again.unmount()
  })

  it.each(['NOT_OBSERVED', 'REJECTED'])('来源回滚后核对 %s 才能结束，再办换号', async knowledge => {
    api.post.mockImplementationOnce(unavailable).mockRejectedValueOnce(Error('核对断线'))
      .mockResolvedValueOnce({ data: { knowledge: 'UNKNOWN', noEffectProven: false } })
      .mockResolvedValueOnce({ data: { knowledge, noEffectProven: false, reason: knowledge === 'REJECTED' ? 'QUOTE_SOURCE_UNAVAILABLE' : null } })
      .mockImplementationOnce(sealResult)
    const panel = open()
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    const end = () => panel.findAll('button').find(b => b.text() === '核对回滚并结束')!
    const [, body, config] = api.post.mock.calls[0]!
    const key = config.headers['Idempotency-Key']
    for (const size of [1, 1, 0]) {
      await end().trigger('click')
      await flushPromises()
      expect(api.post).toHaveBeenLastCalledWith('/main/v1/quotations/commands/' + key + '/check', body, { headers: { 'If-Match': label } })
      expect(localStorage.length).toBe(size)
    }
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post.mock.calls[4]![2].headers['Idempotency-Key']).not.toBe(key)
    panel.unmount()
  })

  it('VA41 切换报价后迟到的旧封存答复不能清旧号或切页', async () => {
    let release!: () => void
    api.post.mockImplementation((url, input, options) => new Promise(resolve => {
      release = () => resolve(sealResult(url, input, options))
    }))
    const panel = open()
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    const other = read('copy')
    await panel.setProps({ head: other, draft: other.body })
    release()
    await flushPromises()
    expect(panel.emitted('applied')).toBeUndefined()
    expect(panel.find('[data-offer-kind]').exists()).toBe(true)
    expect(localStorage.length).toBe(1)
    panel.unmount()
  })
})
