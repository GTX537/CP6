import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import QuoteIssuePanel from './QuoteIssuePanel.vue'
import FormalQuotePanel from './FormalQuotePanel.vue'
import { matchesQuote } from './formalQuote'
import { historyFor, validReceipt } from './formalQuoteChecks'
import { accepts, acceptsIssue, validCatalog, type Pending, type IssuePending, type Issued } from './quoteDocument'
import { original, read } from './formalQuoteSamples'
import { matchesRenewal, type PendingRenewal } from './quoteMappingRenewal'
import type { QuoteIntent, QuoteReceipt } from './formalQuoteContract'

const api = vi.hoisted(() => ({ stamp: '业务甲', blocked: false, post: vi.fn(), get: vi.fn(), put: vi.fn() }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', identityStamp: () => {
  if (api.blocked) throw new DOMException('存储不可用', 'SecurityError')
  return api.stamp
} }))
const root = '4729c2f0-8b72-4a0e-b601-992e45cca841'
const approval = '1476ff64-3ccd-4ce5-8ad6-ebe87ee50791'
const recoveryScope = { tenantId: crypto.randomUUID(), environmentId: crypto.randomUUID(),
  actorId: crypto.randomUUID(), impersonatorId: 'SELF' }
const label = '"QTN1:' + root + ':5:' + 'a'.repeat(64) + '"'
const head = { recoveryScope, quoteId: root, phase: 'APPROVED', eTag: label, applicationId: approval, versionNo: 0,
  body: { offerKey: 'A', staffCd: 'S', baseCd: 'B' } } as QuoteReceipt

function open() {
  return mount(QuoteIssuePanel, { props: { head, draft: head.body },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] } })
}

beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  api.stamp = '业务甲'
  api.blocked = false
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
  const account = '3d00cf33-8cda-43e4-b02f-59c4cb5d2a96'
  const proofId = 'b47f7cf5-44a2-4c30-b70f-84525e86ec58'
  const relation = { legalEntityKey: draft.legalEntityKey, accountId: account, bpId: approval,
    mappingRevision: '1', semanticHash: 'a'.repeat(64) }
  const renewalReply = (commandId: string) => ({ ...relation, commandId, proofId,
    expiresAt: new Date(Date.now() + 600000).toISOString() })
  it('返工续证 原请求或回执单缺和双缺都拒绝', () => {
    // 取自隔离库续证查回的实际 Web 序列化结果，原件过期不影响核对其身份。
    const recorded = {
      commandId: '24a7b630-ff8b-4457-9aa1-5dc16fa65c4a', legalEntityKey: 'PRICE-L',
      accountId: 'b1111111-1111-4111-8111-111111111111', bpId: 'f44b9faf-3785-434d-bb3e-63ac82bb4c5e',
      mappingRevision: '1', semanticHash: '36451c8ebaef862a7e57dedbc8ef6cf783c1f4a3f7be54a8600a19a0de6983a3',
      proofId: '7d801931-3a5a-4bec-a9bc-4a2b57315b15', expiresAt: '2026-12-29T18:54:48.367947+00:00',
    }
    const { commandId, proofId: recordedId, expiresAt: until, ...input } = recorded
    const intent: PendingRenewal = { owner: '甲', root, tag: label, target: approval,
      commandId, input, status: 'UNKNOWN' }
    const result = { ...input, commandId, proofId: recordedId, expiresAt: until }
    expect(matchesRenewal(intent, result)).toBe(true)
    for (const field of Object.keys(input)) {
      for (const value of [null, undefined, '', Number.NaN]) {
        const left = { ...intent, input: { ...input, [field]: value } }
        const right = { ...result, [field]: value }
        expect(matchesRenewal(left, result), field).toBe(false)
        expect(matchesRenewal(intent, right), field).toBe(false)
        expect(matchesRenewal(left, right), field).toBe(false)
      }
    }
    for (const field of Object.keys(result)) {
      const missing = { ...result }
      Reflect.deleteProperty(missing, field)
      expect(matchesRenewal(intent, missing), field).toBe(false)
    }
    expect(matchesRenewal(intent, { ...result, commandId: root })).toBe(false)
    expect(matchesRenewal(intent, { ...result, semanticHash: 'c'.repeat(64) })).toBe(false)
    expect(matchesRenewal(intent, { ...result, mappingRevision: '2' })).toBe(false)
    expect(matchesRenewal(intent, { ...result, expiresAt: '昨天' })).toBe(false)
  })
  async function intakePanel() {
    const panel = open()
    const current = { ...head, phase: 'DRAFT', body: draft }
    await panel.setProps({ head: current, draft })
    api.get.mockImplementation((url: string) => url.startsWith('/main/v1/bp/mapping?')
      ? { head: { ...relation, state: 'LINKED', bp: { bpId: approval.toUpperCase(), legalEntityKey: draft.legalEntityKey } } }
      : { data: current })
    await panel.get('[data-offer-kind]').setValue('INTAKE')
    await panel.get('[data-offer-id]').setValue(approval)
    await panel.get('[data-renewal-account]').setValue(account.toUpperCase())
    return panel
  }
  it('返工续证 过期后明确办理、选源并保存，不自动提交', async () => {
    const panel = await intakePanel()
    api.post.mockRejectedValueOnce({ response: { status: 503, headers: { 'cache-control': 'no-store' },
      data: { code: 'OWNER_PARTICIPANT_UNPROVEN' } } })
    await panel.get('[data-offer-lookup]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('续证')
    api.post.mockImplementationOnce((url, body, config) => {
      expect(url).toBe('/main/v1/bp/mapping-renewals')
      expect(body).toEqual(relation)
      expect(localStorage.length).toBe(1)
      return renewalReply(config.headers['Idempotency-Key'])
    })
    await panel.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    expect((panel.get('[data-offer-renewal]').element as HTMLInputElement).value).toBe(proofId)
    expect(api.post).toHaveBeenCalledTimes(2)
    expect(localStorage.length).toBe(0)
    api.post.mockResolvedValueOnce({ data: { quoteId: root, kind: 'INTAKE', handoffId: approval,
      intakeId: '受理单', ifMatch: label, customer: approval, offerKey: draft.offerKey, context: '核对客户',
      mappingRenewalId: proofId, expiresAt: new Date(Date.now() + 600000).toISOString() } })
    await panel.get('[data-offer-lookup]').trigger('click')
    await flushPromises()
    expect(api.post.mock.calls.at(-1)![1].mappingRenewalId).toBe(proofId)
    expect(api.put).not.toHaveBeenCalled()
    api.put.mockImplementationOnce((_url, input, options) => ({ data: {
      commandKey: options.headers['Idempotency-Key'], ifMatch: label, request: input, outcome: 'COMMITTED',
      revision: 6, versionNo: 0, eTag: '"QTN1:' + root + ':6:' + 'e'.repeat(64) + '"',
    } }))
    await panel.get('[data-offer-save]').trigger('click')
    await flushPromises()
    expect(api.put.mock.calls[0]![1].mappingRenewalId).toBe(proofId)
    expect(panel.emitted('applied')).toEqual([[root, draft.offerKey]])
    panel.unmount()
  })
  it('返工续证 未知时刷新只查原号，撤权或回执缺字段保号', async () => {
    const first = await intakePanel()
    api.post.mockImplementationOnce(() => new Promise(() => {}))
    await first.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    const key = api.post.mock.calls[0]![2].headers['Idempotency-Key']
    first.unmount()
    const page = open()
    await page.setProps({ head: { ...head, phase: 'DRAFT', body: draft }, draft })
    await page.get('[data-offer-kind]').setValue('INTAKE')
    await page.get('[data-offer-id]').setValue(approval)
    expect(page.find('[data-renewal-start]').exists()).toBe(false)
    const result = renewalReply(key)
    api.get.mockRejectedValueOnce({ response: { status: 404, headers: { 'cache-control': 'no-store' },
      data: { code: 'BUSINESS_PARTNER_NOT_FOUND' } } })
    await page.get('[data-renewal-recover]').trigger('click')
    await flushPromises()
    expect(page.text()).toContain('伙伴映射')
    expect(localStorage.length).toBe(1)
    for (const field of Object.keys(result)) {
      api.get.mockResolvedValueOnce({ ...result, [field]: null })
      await page.get('[data-renewal-recover]').trigger('click')
      await flushPromises()
      expect(localStorage.length, field).toBe(1)
    }
    api.get.mockResolvedValueOnce({ ...result, accountId: account.toUpperCase() })
    await page.get('[data-renewal-recover]').trigger('click')
    await flushPromises()
    expect(api.get.mock.calls.at(-1)![0]).toContain('/mapping-renewals/' + key)
    expect(api.post).toHaveBeenCalledOnce()
    expect((page.get('[data-offer-renewal]').element as HTMLInputElement).value).toBe(proofId)
    expect(localStorage.length).toBe(0)
    page.unmount()
  })
  it('返工续证 封存步骤只带入新编号，过期原件不带入', async () => {
    const panel = open()
    const current = { ...head, body: draft }
    await panel.setProps({ head: current, draft })
    api.get.mockImplementation((url: string) => url.startsWith('/main/v1/bp/mapping?')
      ? { head: { ...relation, state: 'LINKED', bp: { bpId: approval, legalEntityKey: draft.legalEntityKey } } }
      : { data: current })
    api.post.mockImplementationOnce((_url, _body, config) =>
      ({ ...renewalReply(config.headers['Idempotency-Key']), expiresAt: new Date(0).toISOString() }))
    await panel.get('[data-renewal-account]').setValue(account)
    await panel.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('查回的证明已过期')
    expect((panel.get('[data-offer-renewal]').element as HTMLInputElement).value).toBe('')
    api.post.mockImplementationOnce((_url, _body, config) => renewalReply(config.headers['Idempotency-Key']))
    await panel.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    expect((panel.get('[data-offer-renewal]').element as HTMLInputElement).value).toBe(proofId)
    expect(api.post.mock.calls.every(([url]) => url.endsWith('/mapping-renewals'))).toBe(true)
    panel.unmount()
  })
  it('返工续证 查回不等写锁，核实后待锁释放再清号', async () => {
    const page = await intakePanel()
    api.post.mockRejectedValueOnce(Error('未收到回包'))
    await page.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    const key = api.post.mock.calls[0]![2].headers['Idempotency-Key']
    let release!: () => void
    Object.defineProperty(navigator, 'locks', { configurable: true, value: {
      request: (_: string, fn: () => Promise<void>) => new Promise<void>(resolve => { release = () => { void fn().then(resolve) } }),
    } })
    api.get.mockResolvedValueOnce(renewalReply(key))
    await page.get('[data-renewal-recover]').trigger('click')
    await flushPromises()
    expect(page.text()).toContain(proofId)
    expect(localStorage.length).toBe(1)
    release()
    await flushPromises()
    expect(localStorage.length).toBe(0)
    expect((page.get('[data-offer-renewal]').element as HTMLInputElement).value).toBe(proofId)
    page.unmount()
  })
  it.each(['页面锁', '核对失败', '报价已变化'])('返工续证 %s时不发出新编号', async cause => {
    const panel = await intakePanel()
    if (cause === '页面锁') Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    if (cause === '核对失败') api.get.mockRejectedValueOnce(Error('离线'))
    if (cause === '报价已变化') api.get.mockResolvedValueOnce({ data: { ...head, phase: 'DRAFT', body: draft, eTag: '旧' } })
    await panel.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    expect(panel.text()).toContain(cause === '核对失败' ? '未能读取报价' : cause)
    expect(localStorage.length).toBe(0)
    panel.unmount()
  })
  it.each(['身份', '报价', '交接'])('返工续证 换%s后迟到回包不带入', async change => {
    const panel = await intakePanel()
    let finish!: (value: unknown) => void
    api.post.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    await panel.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    const key = api.post.mock.calls[0]![2].headers['Idempotency-Key']
    if (change === '身份') {
      api.stamp = '业务乙'
      window.dispatchEvent(new Event('cp6-auth-changed'))
    } else if (change === '报价') {
      await panel.setProps({ head: { ...head, quoteId: account, body: draft, phase: 'DRAFT' } })
    } else await panel.get('[data-offer-id]').setValue(account)
    finish(renewalReply(key))
    await flushPromises()
    expect(localStorage.length).toBe(1)
    expect(panel.html()).not.toContain(proofId)
    panel.unmount()
  })
  const refusedRenewal = (status: number, code: string, cache = 'no-store') => ({
    response: { status, headers: { 'cache-control': cache }, data: { code } },
  })
  it.each([
    [404, 'BUSINESS_PARTNER_NOT_FOUND', '伙伴映射'],
    [409, 'ACCOUNT_ORIGINAL_REPLAYED', '新的账户证明'],
    [503, 'OWNER_PARTICIPANT_UNPROVEN', '核对客户关系'],
    [400, 'FIELD_INVALID', '核对账户'],
  ] as const)('返工续证 首次明确拒绝 %s %s 后可改正，曾未决的原号始终保留', async (status, code, message) => {
    for (const retry of [false, true]) {
      localStorage.clear()
      const page = await intakePanel()
      if (retry) api.post.mockRejectedValueOnce(Error('断线'))
      api.post.mockRejectedValueOnce(refusedRenewal(status, code))
      await page.get('[data-renewal-start]').trigger('click')
      await flushPromises()
      if (retry) {
        api.get.mockRejectedValueOnce(refusedRenewal(404, 'BUSINESS_PARTNER_NOT_FOUND'))
        await page.get('[data-renewal-retry]').trigger('click')
        await flushPromises()
        const calls = api.post.mock.calls.slice(-2)
        expect(calls[1]).toEqual(calls[0])
      }
      expect(page.text()).toContain(message)
      expect(localStorage.length).toBe(retry ? 1 : 0)
      page.unmount()
    }
  })
  it.each(['客户', '法人', '修订', '摘要', '关系', '读权'])('返工续证 %s不符不发办理命令', async bad => {
    const page = await intakePanel()
    const mapped = { ...relation, state: 'LINKED', bp: { bpId: approval, legalEntityKey: draft.legalEntityKey } }
    if (bad === '客户') mapped.bp.bpId = root
    if (bad === '法人') mapped.legalEntityKey += 'B'
    if (bad === '修订') mapped.mappingRevision = '01'
    if (bad === '摘要') mapped.semanticHash = ''
    if (bad === '关系') mapped.state = 'UNLINKED'
    const get = api.get.getMockImplementation()!
    api.get.mockImplementation((url: string) => {
      if (!url.startsWith('/main/v1/bp/mapping?')) return get(url)
      if (bad === '读权') throw refusedRenewal(404, 'BUSINESS_PARTNER_NOT_FOUND')
      return { head: mapped }
    })
    await page.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    expect(localStorage.length).toBe(0)
    if (bad === '读权') expect(page.text()).toContain('伙伴映射')
    page.unmount()
  })
  it.each(['回滚', '缺缓存头', '未知', '异体'])('返工续证 %s后保留原编号，查到原结果才清除', async variant => {
    const page = await intakePanel()
    api.post.mockRejectedValueOnce(variant === '回滚' ? refusedRenewal(503, 'TECHNICAL_RETRY')
      : variant === '缺缓存头' ? refusedRenewal(400, 'FIELD_INVALID', 'x-no-store')
        : variant === '异体' ? refusedRenewal(409, 'COMMAND_IDEMPOTENCY_CONFLICT')
          : refusedRenewal(503, 'OPERATIONS_OUTCOME_UNKNOWN'))
    await page.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(1)
    const key = api.post.mock.calls[0]![2].headers['Idempotency-Key']
    api.get.mockResolvedValueOnce(renewalReply(key))
    await page.get('[data-renewal-recover]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(0)
    expect(api.post).toHaveBeenCalledOnce()
    page.unmount()
  })
  it('丙续证 选证后换号必须重选，保存及封存都绑定本次编号', async () => {
    const panel = open()
    const current = { ...head, phase: 'DRAFT', body: draft }
    await panel.setProps({ head: current, draft })
    api.get.mockResolvedValue({ data: current })
    api.post.mockImplementation((_url, body) => ({ data: { quoteId: root, kind: 'INTAKE', handoffId: approval,
      intakeId: '受理单', ifMatch: label, customer: approval, offerKey: 'A', context: '核对客户',
      mappingRenewalId: body.mappingRenewalId, expiresAt: new Date(Date.now() + 600000).toISOString() } }))
    await panel.get('[data-offer-kind]').setValue('INTAKE')
    await panel.get('[data-offer-id]').setValue(approval)
    const proof = crypto.randomUUID()
    for (const value of [root, proof]) {
      await panel.get('[data-offer-renewal]').setValue(value.toUpperCase())
      expect(panel.find('[data-offer-save]').exists()).toBe(false)
      await panel.get('[data-offer-lookup]').trigger('click')
      await flushPromises()
      expect(api.post.mock.calls.at(-1)![1].mappingRenewalId).toBe(value)
      expect(panel.find('[data-offer-save]').exists()).toBe(true)
    }
    api.put.mockImplementationOnce(unavailable)
    await panel.get('[data-offer-save]').trigger('click')
    await flushPromises()
    expect(api.put.mock.calls[0]![1].mappingRenewalId).toBe(proof)
    panel.unmount()
    localStorage.clear()
    api.get.mockResolvedValue({ data: head })
    const approved = open()
    await approved.get('[data-offer-renewal]').setValue(proof)
    await approved.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(api.post.mock.calls.at(-1)![1]).toMatchObject({ action: 'SEAL', mappingRenewalId: proof })
    approved.unmount()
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
  const real = (name: string): QuoteReceipt => ({ ...read(name), recoveryScope, evidenceMode: 'REAL' })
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

  it('后继工作稿送审时仍可核对已签发版，不开放签发、封存或复制', async () => {
    const panel = await load({ ...real('submit'), versionNo: 1 })
    expect(panel.find('[data-evidence-query]').exists()).toBe(true)
    expect(panel.find('[data-offer-preview]').exists()).toBe(false)
    expect(panel.find('[data-offer-seal]').exists()).toBe(false)
    expect(panel.find('[data-template-query]').exists()).toBe(false)
    expect(panel.find('[data-issue]').exists()).toBe(false)
    panel.unmount()
  })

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
      const other = { ...read('copy'), recoveryScope }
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
  it.each([
    [422, 'QUOTE_SOURCES_REQUIRED'], [422, 'QUOTE_OWNER_PRICE_MISMATCH'],
    [412, 'QUOTE_RATE_CHANGED'], [412, 'QUOTE_SOURCE_STALE'],
  ] as const)('隔日封存 来源失效时提示重新选源 %s %s', async (status, code) => {
    api.post.mockImplementationOnce(rolledBack(status, code))
    const page = open()
    await page.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    expect(page.text()).toContain('重新选择来源')
    expect(localStorage.length).toBe(0)
    page.unmount()
  })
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
    const other = { ...read('copy'), recoveryScope }
    await panel.setProps({ head: other, draft: other.body })
    release()
    await flushPromises()
    expect(panel.emitted('applied')).toBeUndefined()
    expect(panel.find('[data-offer-kind]').exists()).toBe(true)
    expect(localStorage.length).toBe(1)
    panel.unmount()
  })
})

describe('报价文件预览', () => {
  it('封存版可查询获准模板，缺目录时不允许生成', async () => {
    const sealed = { ...head, phase: 'SEALED', versionNo: 1 }
    const panel = mount(QuoteIssuePanel, { props: { head: sealed, draft: sealed.body },
      global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] } })
    api.post.mockRejectedValueOnce({ response: { status: 503, headers: { 'cache-control': 'no-store' } } })
    await panel.get('[data-template-query]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-generate-document]').exists()).toBe(false)
    panel.unmount()
  })
})

describe('报价预览原编号与内容核对', () => {
  const template = { templateId: 'STANDARD', version: 'v1', locale: 'zh-CN', templateDigest: 'c'.repeat(64) }
  const controlTag = '"QTN-CONTROL:' + root + ':1:1"'
  const options = { quoteId: root, versionNo: 1, ifMatch: label, controlTag, templates: [template], previousPlanId: null, latest: null }
  const sealed = { ...head, phase: 'SEALED', versionNo: 1 }
  const mountPreview = (value = sealed) => mount(QuoteIssuePanel, { props: { head: value, draft: value.body },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] } })
  const stored = () => JSON.parse(localStorage.getItem(localStorage.key(0)!)!)
  const attempt = () => ({ quoteId: root, versionNo: 1, controlTag, commandKey: stored().key, request: stored().input })
  const plan = (key: string) => ({ quoteId: root.toUpperCase(), commandKey: key.toUpperCase(), versionNo: 1,
    controlTag, request: { template: { ...template }, previousPlanId: null, submitEstimate: false },
    planId: approval, documentType: 'QUOTATION', byteLength: 2315, sha256: 'a'.repeat(64),
    expiresAt: new Date(Date.now() + 600000).toISOString() })
  async function issuePage() {
    const panel = mountPreview()
    const latest = plan(crypto.randomUUID())
    const catalog = { ...options, previousPlanId: latest.planId, latest }
    api.post.mockResolvedValueOnce({ data: catalog }).mockResolvedValueOnce({ data: catalog })
    await panel.get('[data-template-query]').trigger('click')
    await flushPromises()
    return panel
  }
  it('返工续证 签发在预览中办理续证，不自动签发', async () => {
    const accountId = crypto.randomUUID()
    const proofId = crypto.randomUUID()
    const current = { ...sealed, body: { ...sealed.body, legalEntityKey: 'L', customer: {
      id: approval, owner: 'Main.BP', purpose: 'QUOTE_READ', version: '1', digest: 'd'.repeat(64) } } }
    const panel = mountPreview(current)
    const latest = plan(crypto.randomUUID())
    api.post.mockResolvedValueOnce({ data: { ...options, previousPlanId: latest.planId, latest } })
    await panel.get('[data-template-query]').trigger('click')
    await flushPromises()
    const relation = { accountId, bpId: approval, mappingRevision: '1', legalEntityKey: 'L', semanticHash: 'a'.repeat(64) }
    api.get.mockResolvedValueOnce({ data: current }).mockResolvedValueOnce({ head: { ...relation,
      state: 'LINKED', bp: { bpId: approval, legalEntityKey: 'L' } } })
    api.post.mockImplementationOnce((_url, _body, config) => ({ ...relation, proofId,
      commandId: config.headers['Idempotency-Key'], expiresAt: new Date(Date.now() + 600000).toISOString() }))
    await panel.get('[data-renewal-account]').setValue(accountId)
    await panel.get('[data-renewal-start]').trigger('click')
    await flushPromises()
    expect((panel.get('[data-issue-renewal]').element as HTMLInputElement).value).toBe(proofId)
    expect(api.post.mock.calls.some(([url]) => url.endsWith('/issues'))).toBe(false)
    panel.unmount()
  })
  it('丙续证 签发只认所选证明，回执少编号保留原号', async () => {
    const panel = await issuePage()
    const proof = crypto.randomUUID()
    await panel.get('[data-issue-renewal]').setValue(proof.toUpperCase())
    api.post.mockImplementationOnce((_url, input, config) => ({ data: { commandKey: config.headers['Idempotency-Key'],
      quoteId: root, versionNo: 1, controlTag, request: { ...input, mappingRenewalId: null }, status: 'ISSUED',
      documentId: crypto.randomUUID(), issuedAt: new Date().toISOString(), issuedTag: controlTag.replace(':1:1', ':1:2') } }))
    await panel.get('[data-issue]').trigger('click')
    await flushPromises()
    expect(stored().input.mappingRenewalId).toBe(proof)
    expect(panel.find('[data-download]').exists()).toBe(false)
    panel.unmount()
  })
  it('丙段 签发断线后刷新只查原号，不重发或换号，切换身份撤下原件', async () => {
    const first = await issuePage()
    api.post.mockImplementationOnce(() => new Promise(() => {}))
    await first.get('[data-issue]').trigger('click')
    await flushPromises()
    const original = stored()
    expect(original.status).toBe('UNKNOWN')
    expect(original.sent).toBe(true)
    expect(original.controlTag).toBe(controlTag)
    expect(original.input.planId).toBe(approval)
    expect(api.post.mock.calls.at(-1)![1]).toEqual(original.input)
    first.unmount()
    const back = mountPreview()
    await flushPromises()
    expect(back.text()).toContain(original.key)
    expect(back.find('[data-issue]').exists()).toBe(false)
    const result = { commandKey: original.key.toUpperCase(), quoteId: root, versionNo: 1, controlTag,
      request: original.input, status: 'ISSUED', documentId: crypto.randomUUID(),
      issuedAt: new Date().toISOString(), issuedTag: controlTag.replace(':1:1', ':1:2') }
    api.get.mockResolvedValueOnce({ data: result })
    await back.get('[data-issue-recover]').trigger('click')
    await flushPromises()
    expect(api.get.mock.calls.at(-1)![0]).toBe('/main/v1/quotations/commands/' + original.key)
    expect(api.post.mock.calls.filter(([url]) => url.endsWith('/issues'))).toHaveLength(1)
    expect(localStorage.length).toBe(0)
    expect(back.find('[data-download]').exists()).toBe(true)
    api.stamp = '业务乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(back.find('[data-download]').exists()).toBe(false)
    back.unmount()
  })
  it.each([
    [400, 'QUOTE_COMMAND_INVALID', true], [404, 'RESOURCE_NOT_FOUND', false],
    [409, 'QUOTE_PREVIEW_EXPIRED', true], [409, 'SOURCE_OFFER_CLAIM_REQUIRED', true],
    [409, 'COMMAND_KEY_REUSED', false], [412, 'QUOTE_ENGINEERING_CHANGED', true],
    [412, 'QUOTE_SOURCE_STALE', true], [422, 'QUOTE_TEMPLATE_INVALID', true],
    [503, 'TECHNICAL_RETRY', false], [503, 'OPERATIONS_OUTCOME_UNKNOWN', false],
  ] as const)('丙段 首发与未明后重试 %s %s 分开处理', async (status, code, clearFirst) => {
    for (const retry of [false, true]) {
      localStorage.clear()
      const panel = await issuePage()
      const reject = () => {
        const e = failure(status, code)
        if (clearFirst || code === 'TECHNICAL_RETRY' || status === 404)
          Object.assign(e.response.data, { commandKey: stored().key, noEffectProven: true })
        throw e
      }
      api.post.mockImplementationOnce(retry ? () => Promise.reject(Error()) : reject)
      await panel.get('[data-issue]').trigger('click')
      await flushPromises()
      if (retry) {
        const i = stored()
        const check = { data: { knowledge: 'NOT_OBSERVED', attempt: { quoteId: i.quoteId,
          commandKey: i.key, controlTag: i.controlTag, versionNo: i.versionNo, request: i.input } } }
        api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
        api.post.mockResolvedValueOnce(check).mockResolvedValueOnce(check).mockImplementationOnce(reject)
        await panel.get('[data-issue-recover]').trigger('click')
        await flushPromises()
        await panel.get('[data-issue-retry]').trigger('click')
        await flushPromises()
        expect(stored()).toEqual(i)
        expect(api.post.mock.calls.at(-1)![2].headers['Idempotency-Key']).toBe(i.key)
      }
      expect(localStorage.length).toBe(clearFirst && !retry ? 0 : 1)
      panel.unmount()
    }
  })
  it('丙三 首发迟到，两次查空仍保留原号，迟到提交后只查回一次成功', async () => {
    const first = await issuePage()
    let commit!: () => void
    api.post.mockImplementationOnce(() => new Promise(resolve => {
      const result = { ...attempt(), status: 'ISSUED', documentId: crypto.randomUUID(),
        issuedAt: new Date().toISOString(), issuedTag: controlTag.replace(':1:1', ':1:2') }
      commit = () => { api.get.mockResolvedValueOnce({ data: result }); resolve({ data: result }) }
    }))
    await first.get('[data-issue]').trigger('click')
    await flushPromises()
    const original = stored()
    first.unmount()
    const panel = mountPreview()
    await flushPromises()
    for (let n = 0; n < 2; n++) {
      api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
      api.post.mockResolvedValueOnce({ data: { knowledge: 'NOT_OBSERVED', attempt: attempt() } })
      await panel.get('[data-issue-recover]').trigger('click')
      await flushPromises()
      expect(panel.find('[data-issue-retry]').exists()).toBe(true)
      expect(panel.find('[data-issue-end]').exists()).toBe(false)
      expect(panel.find('[data-issue]').exists()).toBe(false)
      expect(stored()).toEqual(original)
    }
    commit()
    await flushPromises()
    expect(stored()).toEqual(original)
    await panel.get('[data-issue-recover]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-download]').exists()).toBe(true)
    expect(localStorage.length).toBe(0)
    expect(api.post.mock.calls.filter(([url]) => url.endsWith('/issues'))).toHaveLength(1)
    panel.unmount()
  })
  it.each(['QUOTE_TEMPLATE_CHANGED', 'QUOTE_PREVIEW_EXPIRED', 'QUOTE_STALE', 'QUOTE_PREVIEW_CHANGED', 'COMMAND_KEY_REUSED'])
  ('丙三 结束前改答查空或非终局拒绝 %s 不能清号', async reason => {
    const panel = await issuePage()
    api.post.mockRejectedValueOnce(Error())
    await panel.get('[data-issue]').trigger('click')
    await flushPromises()
    const original = stored()
    for (const reply of [{ knowledge: 'NOT_OBSERVED' },
      { knowledge: reason === 'COMMAND_KEY_REUSED' ? 'CONFLICT' : 'REJECTED', reason }]) {
      api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
      api.post.mockResolvedValueOnce({ data: { knowledge: 'REJECTED', reason: 'QUOTE_ISSUE_SUPERSEDED', attempt: attempt() } })
        .mockResolvedValueOnce({ data: { ...reply, attempt: attempt() } })
      await panel.get('[data-issue-recover]').trigger('click')
      await flushPromises()
      await panel.get('[data-issue-end]').trigger('click')
      await flushPromises()
      expect(stored()).toEqual(original)
      expect(panel.find('[data-issue-end]').exists()).toBe(false)
    }
    panel.unmount()
  })
  it('丙三 签发成功清号后刷新，按版查正式件，不查历史，不持久化取件信息', async () => {
    const panel = await issuePage()
    const doc = { quoteId: root.toUpperCase(), versionNo: 1, documentId: crypto.randomUUID(), issuedAt: new Date().toISOString(),
      byteLength: 2315, sha256: 'a'.repeat(64), offerKey: 'A', currency: 'CNY', net: '8' }
    api.post.mockImplementationOnce(() => ({ data: { ...attempt(), ...doc, status: 'ISSUED', issuedTag: controlTag.replace(':1:1', ':1:2') } }))
    await panel.get('[data-issue]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-download]').exists()).toBe(true)
    expect(localStorage.length).toBe(0)
    panel.unmount()
    for (const current of [sealed, { ...sealed, versionNo: 2 }, { ...sealed, phase: 'DRAFT' }]) {
      const back = mountPreview(current)
      await back.get('[data-file-version]').setValue('1')
      api.get.mockResolvedValueOnce({ data: doc })
      await back.get('[data-file-query]').trigger('click')
      await flushPromises()
      expect(api.get.mock.calls.at(-1)![0]).toBe('/main/v1/quotations/' + root + '/versions/1/document')
      expect(back.find('[data-download]').exists()).toBe(true)
      api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
      await back.get('[data-download]').trigger('click')
      await flushPromises()
      expect(back.find('[data-download]').exists()).toBe(false)
      expect(localStorage.length + sessionStorage.length).toBe(0)
      back.unmount()
    }
    expect(api.post.mock.calls.some(([url]) => url.endsWith('/history/query'))).toBe(false)
  })
  it('丙三 仅摘要的读者可查旧版正式件，切版丢弃迟到结果，撤权后不回显', async () => {
    const panel = mount(FormalQuotePanel, { props: { legacy: { baseCd: 'B', staffCd: 'S', details: [] } },
      global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] } })
    api.get.mockResolvedValueOnce({ data: { quoteId: root, revision: 8, versionNo: 2, phase: 'SEALED', title: '工时',
      redactedFields: ['net', 'tax', 'gross'], evidenceMode: 'REAL' } })
    await panel.get('[data-root]').setValue(root)
    await panel.get('[data-summary]').trigger('click')
    await flushPromises()
    const doc = { quoteId: root, versionNo: 1, documentId: crypto.randomUUID(), issuedAt: new Date().toISOString(),
      byteLength: 2315, sha256: 'a'.repeat(64), offerKey: 'A', currency: 'CNY', net: '12345' }
    let late!: () => void
    api.get.mockImplementationOnce(() => new Promise(resolve => { late = () => resolve({ data: { ...doc, versionNo: 2 } }) }))
    await panel.get('[data-file-query]').trigger('click')
    await panel.get('[data-file-version]').setValue('1')
    late()
    await flushPromises()
    expect(panel.find('[data-download]').exists()).toBe(false)
    for (const value of [{ ...doc, versionNo: 2 }, { ...doc, sha256: '' }, doc]) {
      api.get.mockResolvedValueOnce({ data: value })
      await panel.get('[data-file-query]').trigger('click')
      await flushPromises()
      expect(panel.find('[data-download]').exists()).toBe(value === doc)
    }
    expect(panel.text()).not.toContain('12345')
    expect(panel.find('[data-issue-history]').exists()).toBe(false)
    expect(panel.find('[data-title]').exists()).toBe(false)
    api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await panel.get('[data-file-query]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-download]').exists()).toBe(false)
    panel.unmount()
  })
  it('客户决定甲 预览刚过期时保留签发原号并提示稍后再次核对', async () => {
    const panel = await issuePage()
    api.post.mockRejectedValueOnce(Error())
    await panel.get('[data-issue]').trigger('click')
    await flushPromises()
    const original = stored()
    api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    api.post.mockResolvedValueOnce({ data: { knowledge: 'REJECTED', reason: 'QUOTE_PREVIEW_EXPIRED', attempt: attempt() } })
    await panel.get('[data-issue-recover]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('请稍后再次核对')
    expect(panel.find('[data-issue-end]').exists()).toBe(false)
    expect(stored()).toEqual(original)
    panel.unmount()
  })
  it('丙三 两次核对均有原请求和确定过期才允许本人结束，核对不依赖页面锁', async () => {
    const panel = await issuePage()
    api.post.mockRejectedValueOnce(Error())
    await panel.get('[data-issue]').trigger('click')
    await flushPromises()
    const i = stored()
    const locks = navigator.locks
    Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    const check = { data: { knowledge: 'REJECTED', reason: 'QUOTE_ISSUE_PLAN_EXPIRED', attempt: {
      quoteId: root, commandKey: i.key, controlTag, versionNo: 1, request: i.input } } }
    api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    api.post.mockResolvedValueOnce(check)
    await panel.get('[data-issue-recover]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('预览已过期')
    await panel.get('[data-issue-end]').trigger('click')
    await flushPromises()
    expect(stored()).toEqual(i)
    Object.defineProperty(navigator, 'locks', { configurable: true, value: locks })
    api.post.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND')).mockResolvedValueOnce(check)
    for (const size of [1, 0]) {
      await panel.get('[data-issue-end]').trigger('click')
      await flushPromises()
      expect(localStorage.length).toBe(size)
    }
    panel.unmount()
  })
  it('丙段 当前计划改变、无缓存指令、换人后迟到的响应不能覆盖原件', async () => {
    const panel = await issuePage()
    const latest = { ...plan(crypto.randomUUID()), planId: crypto.randomUUID() }
    api.post.mockReset().mockResolvedValueOnce({ data: { ...options, latest, previousPlanId: latest.planId } })
    await panel.get('[data-issue]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenCalledOnce()
    expect(localStorage.length).toBe(0)
    const transform = api.post.mock.calls[0]![2].transformResponse
    expect(() => transform('{}', {})).toThrow()
    expect(transform('{}', { 'cache-control': 'private, no-store' })).toEqual({})
    let resolve!: (v: unknown) => void
    api.post.mockImplementationOnce(() => new Promise(r => { resolve = r }))
    await panel.get('[data-issue-history]').trigger('click')
    api.stamp = '业务乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    resolve({ data: [{ ...latest, documentId: crypto.randomUUID(), issuedAt: new Date().toISOString(), offerKey: 'A', currency: 'CNY', net: '8' }] })
    await flushPromises()
    expect(panel.find('[data-download]').exists()).toBe(false)
    panel.unmount()
  })
  async function selectTemplate() {
    const panel = mountPreview()
    api.post.mockResolvedValueOnce({ data: options }).mockResolvedValueOnce({ data: options })
    await panel.get('[data-template-query]').trigger('click')
    await flushPromises()
    await panel.get('[data-template-select]').setValue('0')
    return panel
  }
  async function generate(panel: ReturnType<typeof mountPreview>) {
    await panel.get('[data-generate-document]').trigger('click')
    await flushPromises()
  }
  it.each(['DRAFT', 'SEALED'])('返工 旧版未决在后继 %s 可按原体查回并结束，不能重发', async phase => {
    const panel = await selectTemplate()
    api.post.mockRejectedValueOnce(Error())
    await generate(panel)
    const original = stored()
    panel.unmount()
    const next = mountPreview({ ...sealed, phase, versionNo: phase === 'DRAFT' ? 1 : 2,
      eTag: label.replace(':5:', ':8:') })
    await flushPromises()
    expect(next.text()).toContain(original.key)
    expect(next.find('[data-template-query]').exists()).toBe(phase === 'SEALED')
    expect(api.post).toHaveBeenCalledTimes(3)
    const response = { data: { knowledge: 'NOT_OBSERVED', plan: null, attempt: attempt() } }
    api.post.mockResolvedValueOnce(response).mockResolvedValueOnce(response)
    await next.get('[data-document-recover]').trigger('click')
    await flushPromises()
    expect(next.find('[data-document-retry]').exists()).toBe(false)
    expect(stored()).toEqual(original)
    await next.get('[data-document-end]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(0)
    expect(api.post).toHaveBeenCalledTimes(5)
    for (const [path, body, config] of api.post.mock.calls.slice(3)) {
      expect(path).toBe('/main/v1/quotations/' + root + '/versions/1/issue-preview/check')
      expect(body).toEqual(original.input)
      expect(config.headers).toEqual({ 'Idempotency-Key': original.key, 'If-Match': original.controlTag })
    }
    next.unmount()
  })

  it('返工 甲乙甲重新登录只恢复本人预览，旧会话回包作废，撤权不清号', async () => {
    const panel = await selectTemplate()
    let complete!: (v: unknown) => void
    api.post.mockImplementationOnce(() => new Promise(resolve => { complete = resolve }))
    await generate(panel)
    const original = stored()
    api.stamp = '业务乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    complete({ data: { knowledge: 'REGISTERED', plan: plan(original.key) } })
    await flushPromises()
    expect(panel.text()).not.toContain(original.key)
    expect(stored()).toEqual(original)
    panel.unmount()
    for (const field of ['actorId', 'tenantId', 'environmentId', 'impersonatorId']) {
      const other = mountPreview({ ...sealed, recoveryScope: { ...recoveryScope, [field]: crypto.randomUUID() } })
      await flushPromises()
      expect(other.find('[data-document-recover]').exists()).toBe(false)
      other.unmount()
    }
    api.stamp = '业务甲新会话'
    const back = mountPreview({ ...sealed, recoveryScope: { ...recoveryScope, actorId: recoveryScope.actorId.toUpperCase() } })
    await flushPromises()
    expect(back.text()).toContain(original.key)
    expect(api.post).toHaveBeenCalledTimes(3)
    api.post.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await back.get('[data-document-recover]').trigger('click')
    await flushPromises()
    expect(stored()).toEqual(original)
    expect(back.find('[data-document-plan]').exists()).toBe(false)
    api.post.mockResolvedValueOnce({ data: { knowledge: 'REGISTERED', plan: plan(original.key) } })
    await back.get('[data-document-recover]').trigger('click')
    await flushPromises()
    expect(back.text()).toContain('2315')
    expect(localStorage.length).toBe(0)
    expect(api.post.mock.calls.slice(3).every(([url]) => url.endsWith('/issue-preview/check'))).toBe(true)
    back.unmount()
  })

  it.each(['业务甲', '旧会话'])('旧地址 %s 只迁移同会话原件，其余不显示且阻止新号', async oldStamp => {
    const key = crypto.randomUUID()
    const legacy = 'cp6.quote.offer.v1/' + encodeURIComponent(oldStamp) + '/' + root
    const record = { stamp: oldStamp, key, tag: label, root, version: 0, sent: true, status: 'UNKNOWN',
      input: { action: 'SEAL', reason: '封存报价', quoteId: root, approvalId: approval } }
    localStorage.setItem(legacy, JSON.stringify(record))
    const panel = open()
    await flushPromises()
    expect(panel.find('[data-offer-seal]').exists()).toBe(false)
    if (oldStamp === api.stamp) {
      expect(localStorage.getItem(legacy)).toBeNull()
      expect(stored()).toEqual({ ...record, stamp: Object.values(recoveryScope).join('/') })
      expect(panel.text()).toContain(key)
      expect(panel.find('[data-offer-recover]').exists()).toBe(true)
    } else {
      expect(panel.text()).not.toContain(key)
      expect(panel.text()).toContain('未能核实')
      await panel.get('[data-legacy-confirm]').setValue(true)
      await panel.get('[data-legacy-end]').trigger('click')
      await flushPromises()
      expect(panel.find('[data-offer-seal]').exists()).toBe(true)
      expect(localStorage.getItem(legacy)).toBe(JSON.stringify(record))
    }
    expect(api.post).not.toHaveBeenCalled()
    panel.unmount()
  })

  it('返工 甲段原号跨登录按同一主体恢复', async () => {
    api.post.mockRejectedValueOnce(Error())
    const panel = open()
    await panel.get('[data-offer-seal]').trigger('click')
    await flushPromises()
    const original = stored()
    panel.unmount()
    api.stamp = '业务甲新会话'
    const back = open()
    await flushPromises()
    expect(back.text()).toContain(original.key)
    expect(api.post).toHaveBeenCalledOnce()
    back.unmount()
  })

  it.each(['actorId', 'tenantId', 'environmentId', 'impersonatorId'])('服务端身份缺少 %s 时不读取或另起编号', async field => {
    const scope = { ...recoveryScope }
    Reflect.deleteProperty(scope, field)
    const panel = mountPreview({ ...sealed, recoveryScope: scope })
    await flushPromises()
    expect(panel.find('[data-template-query]').exists()).toBe(false)
    expect(panel.find('[data-offer-preview]').exists()).toBe(false)
    expect(api.post).not.toHaveBeenCalled()
    panel.unmount()
  })

  it('旧版与当前版未决同时保留，查回旧版不改变当前版', async () => {
    const panel = await selectTemplate()
    api.post.mockRejectedValueOnce(Error())
    await generate(panel)
    const first = stored()
    const address = localStorage.key(0)!
    const second = { ...first, versionNo: 2, key: crypto.randomUUID(), controlTag: controlTag.replace(':1:1', ':2:1') }
    localStorage.setItem(address.replace(/\/1$/, '/2'), JSON.stringify(second))
    panel.unmount()
    const next = mountPreview({ ...sealed, versionNo: 2 })
    await flushPromises()
    expect(next.text()).toContain(first.key)
    expect(next.text()).toContain(second.key)
    api.post.mockResolvedValueOnce({ data: { knowledge: 'REGISTERED', plan: plan(first.key) } })
    await next.get('[data-document-history] [data-document-recover]').trigger('click')
    await flushPromises()
    expect(next.get('[data-document-history]').text()).toContain('2315')
    expect(localStorage.length).toBe(1)
    expect(stored()).toEqual(second)
    expect(next.text()).toContain(second.key)
    next.unmount()
  })
  it('保存原体后发出，刷新只查回，查回不依赖页面锁', async () => {
    const panel = await selectTemplate()
    api.post.mockImplementationOnce(() => new Promise(() => {}))
    await generate(panel)
    const original = stored()
    expect(original.sent).toBe(true)
    expect(original.status).toBe('UNKNOWN')
    expect(original.controlTag).toBe(controlTag)
    expect(original.input.template).toEqual(template)
    panel.unmount()
    const next = mountPreview()
    await flushPromises()
    expect(api.post).toHaveBeenCalledTimes(3)
    expect(next.find('[data-generate-document]').exists()).toBe(false)
    Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    api.post.mockResolvedValueOnce({ data: { knowledge: 'REGISTERED', plan: plan(original.key) } })
    await next.get('[data-document-recover]').trigger('click')
    await flushPromises()
    expect(next.text()).toContain('预览件，尚未签发')
    expect(next.text()).toContain('2315')
    expect(stored()).toEqual(original)
    expect(api.post.mock.calls.at(-1)![0]).toContain('issue-preview/check')
    api.stamp = '业务乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(next.text()).not.toContain('2315')
    expect(stored()).toEqual(original)
    next.unmount()
  })

  it('拿锁后重查发现其他页已生成，撤销本页新写', async () => {
    const panel = await selectTemplate()
    api.post.mockReset().mockResolvedValueOnce({ data: { ...options, previousPlanId: approval, latest: plan(crypto.randomUUID()) } })
    await generate(panel)
    expect(api.post).toHaveBeenCalledOnce()
    expect(localStorage.length).toBe(0)
    expect(panel.text()).toContain('2315')
    panel.unmount()
  })

  it('回包迟到且已换单，不采纳成功或清除原号', async () => {
    const panel = await selectTemplate()
    let finish!: (v: unknown) => void
    api.post.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    await generate(panel)
    const old = stored()
    await panel.setProps({ head: { ...sealed, quoteId: approval, eTag: label.replace(root, approval) } })
    finish({ data: { knowledge: 'REGISTERED', plan: plan(old.key) } })
    await flushPromises()
    expect(panel.text()).not.toContain('2315')
    expect(stored()).toEqual(old)
    panel.unmount()
  })

  const cases = [
    [400, 'QUOTE_COMMAND_INVALID'], [404, 'RESOURCE_NOT_FOUND'], [409, 'COMMAND_KEY_REUSED'],
    [409, 'LOCK_BUSY'], [409, 'QUOTE_TEMPLATE_CHANGED'], [409, 'QUOTE_PREVIEW_EXPIRED'],
    [412, 'QUOTE_STALE'], [422, 'QUOTE_FONT_GLYPH_MISSING'], [422, 'QUOTE_FONT_CAPACITY_EXCEEDED'], [503, 'TECHNICAL_RETRY'],
    [503, 'OPERATIONS_OUTCOME_UNKNOWN'], [0, 'NETWORK'],
  ] as const
  for (const retry of [false, true]) {
    it.each(cases)((retry ? '重试' : '首次') + ' %i %s 原编号去留', async (status, code) => {
      const panel = await selectTemplate()
      const refusal = { response: { status, headers: { 'cache-control': 'no-store' },
        data: status === 404 ? { code: 404, message: code } : { code } } }
      if (retry) {
        api.post.mockRejectedValueOnce(Error())
        await generate(panel)
        const original = stored()
        api.post.mockResolvedValueOnce({ data: { knowledge: 'NOT_OBSERVED', plan: null, attempt: attempt() } })
        await panel.get('[data-document-recover]').trigger('click')
        await flushPromises()
        api.post.mockResolvedValueOnce({ data: { knowledge: 'NOT_OBSERVED', plan: null, attempt: attempt() } }).mockRejectedValueOnce(refusal)
        await panel.get('[data-document-retry]').trigger('click')
        await flushPromises()
        expect(stored().key).toEqual(original.key)
        expect(api.post.mock.calls.at(-1)![1]).toEqual(original.input)
      } else {
        api.post.mockRejectedValueOnce(refusal)
        await generate(panel)
        const clear = [400, 412, 422].includes(status) || ['QUOTE_TEMPLATE_CHANGED', 'QUOTE_PREVIEW_EXPIRED'].includes(code)
        expect(localStorage.length).toBe(clear ? 0 : 1)
      }
      if (code === 'QUOTE_FONT_CAPACITY_EXCEEDED') expect(panel.text()).toContain('字体容量已满')
      expect(panel.text()).not.toContain('预览件，尚未签发')
      panel.unmount()
    })
  }

  it('拒绝缺少 no-store 时继续保留，核对后由本人结束', async () => {
    const panel = await selectTemplate()
    api.post.mockRejectedValueOnce({ response: { status: 422, data: { code: 'QUOTE_FONT_GLYPH_MISSING' } } })
    await generate(panel)
    const reject = { data: { knowledge: 'REJECTED', plan: null, reason: 'QUOTE_TEMPLATE_CHANGED', attempt: attempt() } }
    api.post.mockResolvedValueOnce(reject)
    await panel.get('[data-document-recover]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(1)
    api.post.mockResolvedValueOnce(reject)
    await panel.get('[data-document-end]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(0)
    panel.unmount()
  })

  it('冲突只允许核对结束，再查原号不符或网络中断都不能清除', async () => {
    const panel = await selectTemplate()
    api.post.mockRejectedValueOnce(Error())
    await generate(panel)
    const conflict = { knowledge: 'CONFLICT', reason: 'COMMAND_KEY_REUSED', attempt: attempt() }
    for (const mode of ['错号', '断网', '已确认']) {
      api.post.mockResolvedValueOnce({ data: conflict })
      await panel.get('[data-document-recover]').trigger('click')
      await flushPromises()
      expect(panel.find('[data-document-retry]').exists()).toBe(false)
      if (mode === '断网') api.post.mockRejectedValueOnce(Error())
      else api.post.mockResolvedValueOnce({ data: mode === '错号'
        ? { ...conflict, attempt: { ...attempt(), commandKey: root } } : conflict })
      await panel.get('[data-document-end]').trigger('click')
      await flushPromises()
      expect(localStorage.length).toBe(mode === '已确认' ? 0 : 1)
    }
    panel.unmount()
  })

  it('过期回执不显示成功', async () => {
    const panel = await selectTemplate()
    api.post.mockRejectedValueOnce(Error())
    await generate(panel)
    const i = stored()
    const value = { ...plan(i.key), expiresAt: '2020-01-01T00:00:00Z' }
    api.post.mockResolvedValueOnce({ data: { knowledge: 'EXPIRED', plan: value } })
    await panel.get('[data-document-recover]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(0)
    expect(panel.text()).toContain('预览已过期')
    expect(panel.find('[data-document-plan]').exists()).toBe(false)
    panel.unmount()
  })

  it('其他标签页替换原号后不采纳迟到答复', async () => {
    const panel = await selectTemplate()
    let finish!: (v: unknown) => void
    api.post.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    await generate(panel)
    const i = stored()
    const slot = localStorage.key(0)!
    localStorage.setItem(slot, JSON.stringify({ ...i, key: approval }))
    window.dispatchEvent(new StorageEvent('storage', { key: slot }))
    finish({ data: { knowledge: 'REGISTERED', plan: plan(i.key) } })
    await flushPromises()
    expect(panel.text()).toContain(approval)
    expect(panel.find('[data-document-plan]').exists()).toBe(false)
    expect(stored().key).toBe(approval)
    panel.unmount()
  })

  it.each(['存储', '页面锁', '查询'])('%s 不可用时分开提示且不发写请求', async mode => {
    const panel = await selectTemplate()
    if (mode === '存储') vi.spyOn(Storage.prototype, 'getItem').mockImplementationOnce(() => { throw Error() })
    if (mode === '页面锁') Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    if (mode === '查询') api.post.mockReset().mockRejectedValueOnce(Error())
    await generate(panel)
    expect(panel.text()).toContain(mode)
    expect(api.post.mock.calls.some(([path]) => path.endsWith('/issue-preview'))).toBe(false)
    vi.restoreAllMocks()
    panel.unmount()
  })

  it('浏览器禁用存储时连身份也不可读，挂载和在途恢复均停止', async () => {
    api.blocked = true
    const denied = mountPreview()
    await flushPromises()
    expect(denied.text()).toContain('恢复浏览器存储')
    expect(denied.find('[data-template-query]').exists()).toBe(false)
    expect(api.post).not.toHaveBeenCalled()
    denied.unmount()
    api.blocked = false
    const panel = await selectTemplate()
    api.post.mockRejectedValueOnce(Error())
    await generate(panel)
    const original = stored()
    api.blocked = true
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(panel.text()).toContain('恢复浏览器存储')
    expect(panel.text()).not.toContain(original.key)
    expect(stored()).toEqual(original)
    panel.unmount()
  })
})

// 隔离真实封存版的服务端序列化结果。仅固定到期时间以便离线回归。
const documentSample = {
  "options": {
    "quoteId": "d5ffaeae-836a-4998-98e7-da06f70ac57f",
    "versionNo": 1,
    "ifMatch": "\"QTN1:d5ffaeae-836a-4998-98e7-da06f70ac57f:6:fb661343763b8a48421e129707cca02352bcaec0ca3a4cb31cedae2ffa362868\"",
    "controlTag": "\"QTN-CONTROL:d5ffaeae-836a-4998-98e7-da06f70ac57f:1:1\"",
    "templates": [
      {
        "templateId": "STANDARD",
        "version": "v1",
        "locale": "zh-CN",
        "templateDigest": "c0b4cd37dfc7e5e51e4c9b11944769a8ed4281536505955bd5e21b2d3fdb1def"
      }
    ],
    "previousPlanId": null,
    "latest": null
  },
  "result": {
    "knowledge": "REGISTERED",
    "plan": {
      "quoteId": "d5ffaeae-836a-4998-98e7-da06f70ac57f",
      "versionNo": 1,
      "controlTag": "\"QTN-CONTROL:d5ffaeae-836a-4998-98e7-da06f70ac57f:1:1\"",
      "commandKey": "dd68ddb7-a9de-4bcf-997a-8f1e1a7307d9",
      "request": {
        "template": {
          "templateId": "STANDARD",
          "version": "v1",
          "locale": "zh-CN",
          "templateDigest": "c0b4cd37dfc7e5e51e4c9b11944769a8ed4281536505955bd5e21b2d3fdb1def"
        },
        "previousPlanId": null,
        "submitEstimate": false
      },
      "planId": "b82c985e-ea37-4cc9-bf84-f34d253cb2d3",
      "documentType": "QUOTATION",
      "byteLength": 38744,
      "sha256": "ba2837e47d1a885fe1815f4275b8f4c0ab201dba360c45d70eb1e5da01c9b069",
      "expiresAt": "2099-12-28T14:15:00.000000+00:00"
    },
    "reason": null
  }
}

describe('对客预览序列化原件', () => {
  const { options, result } = documentSample
  const p = result.plan
  function intent(): Pending {
    return { quoteId: options.quoteId, versionNo: options.versionNo, stamp: '业务甲', key: p.commandKey,
      input: structuredClone(p.request), controlTag: options.controlTag, status: 'UNKNOWN', sent: true }
  }
  const check = (value: typeof result, i = intent()) => accepts(i, value, '业务甲', options.quoteId, options.versionNo)
  it('服务端原件可读，目录与最新计划一致', () => {
    expect(check(result)).toBe(true)
    expect(validCatalog({ ...options, previousPlanId: p.planId, latest: p }, options.quoteId, 1, options.ifMatch)).toBe(true)
    expect(validCatalog({ ...options, previousPlanId: root, latest: p }, options.quoteId, 1, options.ifMatch)).toBe(false)
    expect(check({ ...result, plan: { ...p, commandKey: p.commandKey.toUpperCase() } })).toBe(true)
  })
  it.each(['knowledge', 'plan.quoteId', 'plan.commandKey', 'plan.versionNo', 'plan.controlTag',
    'plan.request.template.templateId', 'plan.request.template.version', 'plan.request.template.locale',
    'plan.request.template.templateDigest', 'plan.request.submitEstimate', 'plan.planId',
    'plan.documentType', 'plan.byteLength', 'plan.sha256', 'plan.expiresAt'])('缺少或篡改 %s 时拒绝', path => {
    for (const bad of [null, undefined, '', NaN, '不符']) {
      const answer = structuredClone(result)
      const parts = path.split('.')
      const last = parts.pop()!
      const node = parts.reduce<object>((v, field) => Reflect.get(v, field), answer)
      if (bad === undefined) Reflect.deleteProperty(node, last)
      else Reflect.set(node, last, bad)
      expect(check(answer)).toBe(false)
    }
  })
  it.each(['templateId', 'version', 'locale', 'templateDigest'])('模板字段 %s 单侧或双方同缺都不采纳', field => {
    const i = intent()
    const answer = structuredClone(result)
    Reflect.deleteProperty(i.input.template, field)
    expect(check(answer, i)).toBe(false)
    Reflect.deleteProperty(answer.plan.request.template, field)
    expect(check(answer, i)).toBe(false)
  })
  it('不同的前序计划或身份失效时保留原号', () => {
    const i = intent()
    i.input.previousPlanId = root
    expect(check(result, i)).toBe(false)
    expect(accepts(intent(), result, '业务乙', options.quoteId, 1)).toBe(false)
  })
})

// PostgreSQL 隔离样本，由 QuoteIssuedV1 使用服务端 Web 选项直接序列化。
const issuedSample: Issued = {
  "quoteId": "bf9bbd61-9c49-4067-8702-d348ac419124",
  "versionNo": 1,
  "controlTag": "\"QTN-CONTROL:bf9bbd61-9c49-4067-8702-d348ac419124:1:1\"",
  "commandKey": "481488e2-bc40-4f87-9c88-0126bba591a5",
  "request": {
    "planId": "88f2444f-afb2-4c67-a35f-779287354515",
    "template": {
      "templateId": "STANDARD",
      "version": "v1",
      "locale": "zh-CN",
      "templateDigest": "c0b4cd37dfc7e5e51e4c9b11944769a8ed4281536505955bd5e21b2d3fdb1def"
    },
    "sha256": "1764cbfb3b2bd16a829d866136479c51dead617a5e4f857edf1fb6f29609d8ab",
    "byteLength": 42455
  },
  "status": "ISSUED",
  "documentId": "0946067e-30aa-4244-bc57-027d9a38941b",
  "issuedTag": "\"QTN-CONTROL:bf9bbd61-9c49-4067-8702-d348ac419124:1:2\"",
  "issuedAt": "2026-12-28T17:32:40.367983+00:00"
}

describe('丙段 真实签发回执逐项核对', () => {
  const original = (): IssuePending => ({ key: issuedSample.commandKey, input: structuredClone(issuedSample.request),
    stamp: '本人', sent: true, status: 'UNKNOWN', quoteId: issuedSample.quoteId, versionNo: issuedSample.versionNo,
    controlTag: issuedSample.controlTag })
  const match = (v: Issued, i = original()) => acceptsIssue(i, v, '本人', issuedSample.quoteId, 1)
  it('未改原件和大写标识可以核实', () => {
    expect(match(issuedSample)).toBe(true)
    expect(match({ ...issuedSample, quoteId: issuedSample.quoteId.toUpperCase() })).toBe(true)
  })
  const leaves = ['quoteId', 'versionNo', 'controlTag', 'commandKey', 'status', 'issuedTag', 'documentId', 'issuedAt',
    'request.planId', 'request.sha256', 'request.byteLength', 'request.template.templateId', 'request.template.locale',
    'request.template.version', 'request.template.templateDigest']
  function change(node: object, path: string, value: unknown) {
    const parts = path.split('.')
    const name = parts.pop()!
    const parent = parts.reduce<object>((v, k) => Reflect.get(v, k), node)
    if (value === undefined) Reflect.deleteProperty(parent, name)
    else Reflect.set(parent, name, value)
  }
  it.each(leaves)('回执缺少或改变 %s 不清号', field => {
    for (const value of [undefined, null, '', NaN, '不符']) {
      const result = structuredClone(issuedSample)
      change(result, field, value)
      expect(match(result)).toBe(false)
    }
  })
  it.each(leaves.filter(f => f.startsWith('request.')))('提交侧或双方同时缺少 %s 不清号', field => {
    const intent = original()
    change(intent, field.replace('request.', 'input.'), undefined)
    expect(match(issuedSample, intent)).toBe(false)
    const result = structuredClone(issuedSample)
    change(result, field, undefined)
    expect(match(result, intent)).toBe(false)
  })
})
