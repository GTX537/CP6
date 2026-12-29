import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import QuoteIssuePanel from './QuoteIssuePanel.vue'
import type { QuoteReceipt } from './formalQuoteContract'
import { matchesReceipt, type Acceptance, type PendingAcceptance } from './quoteAcceptance'
import { quoteOwner } from './quoteDocument'
import { read as formalReceipt } from './formalQuoteSamples'

const api = vi.hoisted(() => ({ stamp: '报价甲', get: vi.fn(), post: vi.fn() }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', identityStamp: () => api.stamp }))

// 普通成员用例的 QuoteAcceptanceReceiptV1，使用服务端 Web 序列化选项，未包含查证票据。
const sample = {
  "quoteId": "c79fd43a-d619-4fa3-ac27-924b911af275",
  "versionNo": 1,
  "commandKey": "8e011e74-700d-421a-93b6-c183f4024838",
  "ifMatch": "\"QTN-CONTROL:c79fd43a-d619-4fa3-ac27-924b911af275:1:2\"",
  "request": {
    "planId": "1671ba83-45ff-4a79-98e2-1b1207e53fad",
    "evidence": {
      "reference": {
        "owner": "CustomerEvidenceOwner",
        "id": "5043416d-7a24-4089-8217-347a684ce2f8",
        "version": "1",
        "digest": "d3bf1496b549d6e93e89e7f4245c23641222605c2f2288148c079f284c4e8450",
        "purpose": "ACCEPT"
      },
      "basis": {
        "legal": "PRICE-L",
        "customer": "91144249-5f19-4c93-90ad-f3a25b84efb8",
        "document": {
          "quoteId": "c79fd43a-d619-4fa3-ac27-924b911af275",
          "versionNo": 1,
          "documentId": "3f3192f8-5265-4084-8c58-a67be1ab04c4",
          "issuedAt": "2026-12-29T06:19:45.828493+00:00",
          "sha256": "8fba32af65a8d0ee4d418b362ccba5170368b13fff7159ad36397db5e943a966",
          "byteLength": 42780,
          "offerKey": "OFFER-27",
          "currency": "USD",
          "net": "10000"
        },
        "commercialContentDigest": "b954f86c6b3564f36e11ebdc267e0620dac65adf4d6e8e1c5f23138969278190"
      },
      "customerActor": "7ac693b0-43d9-449f-8011-31df4c05a894",
      "action": "ACCEPT",
      "coverage": "WHOLE_VERSION",
      "amended": false,
      "occurredAt": "2026-12-29T06:19:45.828493+00:00",
      "receivedAt": "2026-12-29T06:19:45.828493+00:00"
    },
    "mappingRenewalId": null
  },
  "status": "ACCEPTED",
  "controlTag": "\"QTN-CONTROL:c79fd43a-d619-4fa3-ac27-924b911af275:1:3\"",
  "decisionId": "f0fb587d-fecd-48ab-8ef8-768cdf59b697",
  "decisionDigest": "2d5bd3a0a2416f43b8bd7ea84326fe7d8a663f198d872bf89b8cdd453ff941f3",
  "fact": {
    "decisionId": "f0fb587d-fecd-48ab-8ef8-768cdf59b697",
    "revision": 1,
    "status": "PROVEN",
    "evidence": {
      "owner": "CustomerEvidenceOwner",
      "id": "5043416d-7a24-4089-8217-347a684ce2f8",
      "version": "1",
      "digest": "d3bf1496b549d6e93e89e7f4245c23641222605c2f2288148c079f284c4e8450",
      "purpose": "ACCEPT"
    },
    "digest": "4336e8278e74ee3cebcf79a13db06eacbad197ddeab9124f141efbde10ac3376"
  },
  "recordedAt": "2026-12-29T06:19:52.598651+00:00",
  "recordedBy": "4a265d8e-1825-40fa-b3ce-e098a0c5d16d",
  "useKey": "bf4ad1e8-0a52-4128-8f23-7dc0efc77d1b",
  "receiptHash": "559a92b2f206be29623f2b0b78f0e21f6b19ccf59f7b1ab38f84977e1a9a5d98"
}
const input = sample.request
const evidence = input.evidence
const document = evidence.basis.document
const root = document.quoteId
const head = { quoteId: root, versionNo: 1, phase: 'SEALED', evidenceMode: 'REAL',
  eTag: '"QTN1:' + root + ':5:' + 'a'.repeat(64) + '"',
  recoveryScope: { tenantId: crypto.randomUUID(), environmentId: crypto.randomUUID(),
    actorId: sample.recordedBy, impersonatorId: 'SELF' },
  body: { offerKey: document.offerKey, legalEntityKey: evidence.basis.legal, currency: document.currency,
    customer: { id: evidence.basis.customer }, staffCd: '经办', baseCd: '据点' },
  totals: { net: document.net }
} as QuoteReceipt
const expiresAt = '2099-01-02T03:04:05Z'
const read = { evidence, controlTag: sample.ifMatch, proof: '模拟客户原件的查证回执', expiresAt }
const plan = { quoteId: root, versionNo: 1, controlTag: sample.ifMatch, request: input, expiresAt }
const mountOffer = (current = head) => mount(QuoteIssuePanel, { props: { head: current, draft: current.body },
  global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })] } })
const failure = (status: number, code: string, confirmed = false, cache = 'no-store') => ({
  response: { status, headers: { 'cache-control': cache },
    data: status === 404 ? { code: 404, message: 'RESOURCE_NOT_FOUND' } :
      { code, ...(confirmed ? { commandKey: saved().key, noEffectProven: true } : {}) } },
})
const saved = () => JSON.parse(localStorage.getItem(localStorage.key(0)!)!)
const reply = () => ({ ...sample, commandKey: saved().key })
const attempt = () => ({ quoteId: root, versionNo: 1, commandKey: saved().key, ifMatch: sample.ifMatch, request: input })
function locks(call = (fn: () => Promise<void>) => fn()) {
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: (_: string, run: () => Promise<void>) => call(run),
  } })
}
beforeEach(() => {
  localStorage.clear()
  sessionStorage.clear()
  vi.resetAllMocks()
  api.stamp = '报价甲'
  locks()
  api.get.mockResolvedValue({ data: document })
  api.post.mockImplementation(async (url: string) => {
    if (url.endsWith('/customer-evidence/query')) return { data: read }
    if (url.endsWith('/customer-decision-preview')) return { data: plan }
    throw Error('模拟回包丢失')
  })
})
async function preview(current = head) {
  const panel = mountOffer(current)
  await flushPromises()
  await panel.get('[data-evidence-id]').setValue(evidence.reference.id.toUpperCase())
  await panel.get('[data-evidence-query]').trigger('click')
  await flushPromises()
  await panel.get('[data-accept-preview]').trigger('click')
  await flushPromises()
  return panel
}
const writes = () => api.post.mock.calls.filter(([url]) => url.endsWith('/customer-decisions'))
async function unknown() {
  const panel = await preview()
  await panel.get('[data-accept-submit]').trigger('click')
  await flushPromises()
  expect(saved().status).toBe('UNKNOWN')
  return panel
}
describe('整版接受', () => {
  it('后继草稿改了币种且没有合计，按当前已签发版本查证、登记并按原编号重试', async () => {
    const wire = formalReceipt('seal') as QuoteReceipt
    const seal = JSON.parse(JSON.stringify(wire).replaceAll(wire.quoteId, root)
      .replaceAll(wire.body.customer!.id, evidence.basis.customer)
      .replaceAll(wire.body.legalEntityKey, evidence.basis.legal)
      .replaceAll(wire.body.currency!, document.currency)) as QuoteReceipt
    seal.evidenceMode = 'REAL'
    seal.recoveryScope = head.recoveryScope
    const draft = { ...seal, phase: 'DRAFT', revision: 7, eTag: seal.eTag.replace(':6:', ':7:'),
      body: { ...seal.body, currency: 'EUR' }, totals: null, sources: null, versionDigest: null }
    api.get.mockImplementation(async (url: string) => ({ data: url.endsWith('?version=1') ? seal : document }))
    const panel = await preview(draft)
    expect(panel.text()).toContain('当前已签发版本 1')
    expect(panel.text()).toContain('10000 USD')
    expect(panel.find('[data-offer-preview]').exists()).toBe(false)
    await panel.get('[data-accept-submit]').trigger('click')
    await flushPromises()
    const original = saved()
    expect(original.input).toEqual(input)
    expect(original.tag).toBe(sample.ifMatch)
    expect(writes()[0]![0]).toBe('/main/v1/quotations/' + root + '/versions/1/customer-decisions')
    const check = { data: { knowledge: 'NOT_OBSERVED', attempt: attempt() } }
    api.post.mockResolvedValueOnce(check)
    await panel.get('[data-accept-check]').trigger('click')
    await flushPromises()
    api.post.mockResolvedValueOnce(check).mockImplementationOnce(async () => ({ data: reply() }))
    await panel.get('[data-accept-retry]').trigger('click')
    await flushPromises()
    expect(writes()[1]![2].headers['Idempotency-Key']).toBe(original.key)
    expect(writes()[1]![1]).toEqual(input)
    expect(panel.text()).toContain('已登记整版接受')
    expect(localStorage.length).toBe(0)
    panel.unmount()
  })
  it('后继草稿查证遇到错版封存原件时不能预览或提交', async () => {
    const panel = mountOffer({ ...head, phase: 'DRAFT', totals: null })
    await flushPromises()
    api.get.mockImplementation(async (url: string) => ({
      data: url.endsWith('?version=1') ? { ...head, versionNo: 2 } : document,
    }))
    await panel.get('[data-evidence-id]').setValue(evidence.reference.id)
    await panel.get('[data-evidence-query]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-accept-preview]').exists()).toBe(false)
    expect(writes()).toHaveLength(0)
    panel.unmount()
  })
  it('真实回执逐个去掉必填字段，原文和结果两边同时缺失也不匹配', () => {
    const i: PendingAcceptance = { root, version: 1, key: sample.commandKey, stamp: quoteOwner(head),
      tag: sample.ifMatch, input: structuredClone(input) as PendingAcceptance['input'], sent: true, status: 'UNKNOWN' }
    const r = structuredClone(sample) as Acceptance
    expect(matchesReceipt(i, r, head)).toBe(true)
    const visit = (v: object, path: string[]) => {
      for (const [name, value] of Object.entries(v)) {
        if (name === 'mappingRenewalId') continue
        const full = [...path, name]
        if (typeof value === 'object' && value != null) visit(value, full)
        for (const missing of [null, undefined, '']) {
          const altered = structuredClone(r)
          const parent = path.reduce((obj, k) => Reflect.get(obj, k) as object, altered as object)
          if (missing === undefined) Reflect.deleteProperty(parent, name)
          else Reflect.set(parent, name, missing)
          expect(matchesReceipt(i, altered, head), full.join('.')).toBe(false)
          if (full[0] === 'request') {
            const incomplete = { ...i, input: altered.request }
            expect(matchesReceipt(incomplete, r, head), full.join('.')).toBe(false)
            expect(matchesReceipt(incomplete, altered, head), full.join('.')).toBe(false)
          }
        }
      }
    }
    visit(r, [])
    r.request.evidence.customerActor = r.request.evidence.customerActor.toUpperCase()
    r.request.evidence.basis.customer = r.request.evidence.basis.customer.toUpperCase()
    expect(matchesReceipt(i, r, head)).toBe(true)
    r.request.evidence.reference.owner = 'Other'
    expect(matchesReceipt(i, r, head)).toBe(false)
  })
  it('存储不可用和锁不可用分开说明，回包缺少禁缓存头不清号', async () => {
    const first = await preview()
    Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    await first.get('[data-accept-submit]').trigger('click')
    await flushPromises()
    expect(first.text()).toContain('页面锁')
    expect(writes()).toHaveLength(0)
    locks()
    const store = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new DOMException('', 'QuotaExceededError') })
    try {
      await first.get('[data-accept-submit]').trigger('click')
      await flushPromises()
      expect(first.text()).toContain('本机存档不可用')
      expect(writes()).toHaveLength(0)
    } finally { store.mockRestore(); first.unmount() }
    const panel = await preview()
    api.post.mockResolvedValueOnce({ data: read }).mockImplementationOnce(() =>
      Promise.reject(failure(409, 'QUOTE_EXPIRED', true, 'public')))
    await panel.get('[data-accept-submit]').trigger('click')
    await flushPromises()
    expect(saved().status).toBe('UNKNOWN')
    panel.unmount()
  })
  it('先存原文原号和强标签，等待回包时卸载，重挂后只查回不重发', async () => {
    const first = await preview()
    let finish!: () => void
    api.post.mockResolvedValueOnce({ data: read }).mockImplementationOnce(() => {
      const i = saved()
      expect(i.input).toEqual(input)
      expect(i.tag).toBe(sample.ifMatch)
      expect(i.sent).toBe(true)
      return new Promise(resolve => { finish = () => resolve({ data: { ...sample, commandKey: i.key } }) })
    })
    await first.get('[data-accept-submit]').trigger('click')
    await flushPromises()
    const i = saved()
    expect(writes()[0]![2].headers['Idempotency-Key']).toBe(i.key)
    expect(writes()[0]![2].headers['If-Match']).toBe(i.tag)
    first.unmount()
    const second = mountOffer()
    await flushPromises()
    expect(second.find('[data-accept-submit]').exists()).toBe(false)
    expect(writes()).toHaveLength(1)
    finish()
    await flushPromises()
    expect(saved()).toEqual(i)
    api.get.mockResolvedValueOnce({ data: reply() })
    await second.get('[data-accept-recover]').trigger('click')
    await flushPromises()
    expect(second.text()).toContain('已登记整版接受')
    expect(localStorage.length).toBe(0)
    expect(writes()).toHaveLength(1)
    second.unmount()
  })
  it('身份改变和另一页替换编号均使在途答复无效', async () => {
    const panel = await unknown()
    const i = saved()
    let finish!: () => void
    api.get.mockImplementationOnce(() => new Promise(resolve => {
      finish = () => resolve({ data: { ...sample, commandKey: i.key } })
    }))
    await panel.get('[data-accept-recover]').trigger('click')
    await flushPromises()
    const slot = localStorage.key(0)!
    const next = { ...i, key: crypto.randomUUID() }
    localStorage.setItem(slot, JSON.stringify(next))
    window.dispatchEvent(new StorageEvent('storage', { key: slot }))
    finish()
    await flushPromises()
    expect(saved()).toEqual(next)
    expect(panel.text()).not.toContain('已登记整版接受')
    api.stamp = '报价乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(panel.text()).not.toContain(next.key)
    expect(saved()).toEqual(next)
    panel.unmount()
  })
  it('改证据或续证编号撤下预览，锁内重查变化不发送', async () => {
    const panel = await preview()
    await panel.get('[data-renewal-id]').setValue(crypto.randomUUID())
    expect(panel.find('[data-accept-submit]').exists()).toBe(false)
    await panel.get('[data-evidence-id]').setValue(crypto.randomUUID())
    expect(panel.find('[data-accept-preview]').exists()).toBe(false)
    panel.unmount()
    const other = await preview()
    api.post.mockResolvedValueOnce({ data: { ...read, controlTag: sample.controlTag } })
    await other.get('[data-accept-submit]').trigger('click')
    await flushPromises()
    expect(writes()).toHaveLength(0)
    expect(localStorage.length).toBe(0)
    other.unmount()
  })
  it('续证编号由经办人明确选择，预览回包不可替换选证', async () => {
    const panel = mountOffer()
    await flushPromises()
    await panel.get('[data-evidence-id]').setValue(evidence.reference.id)
    await panel.get('[data-evidence-query]').trigger('click')
    await flushPromises()
    const selected = crypto.randomUUID()
    await panel.get('[data-renewal-id]').setValue(selected)
    await panel.get('[data-accept-preview]').trigger('click')
    await flushPromises()
    expect(api.post.mock.calls.at(-1)![1].mappingRenewalId).toBe(selected)
    expect(panel.find('[data-accept-submit]').exists()).toBe(false)
    api.post.mockResolvedValueOnce({ data: { ...plan, request: { ...input, mappingRenewalId: selected } } })
    await panel.get('[data-accept-preview]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-accept-submit]').exists()).toBe(true)
    panel.unmount()
  })
  it('查回不等页面锁，未证答复不清号，再次核对终局才可结束', async () => {
    const panel = await unknown()
    const i = saved()
    const rejected = { data: { knowledge: 'REJECTED', reason: 'ACCEPTANCE_PLAN_EXPIRED', attempt: attempt() } }
    Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined })
    api.get.mockResolvedValueOnce({ data: { ...reply(), receiptHash: '' } })
    await panel.get('[data-accept-recover]').trigger('click')
    await flushPromises()
    expect(saved()).toEqual(i)
    api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    api.post.mockResolvedValueOnce(rejected)
    await panel.get('[data-accept-recover]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-accept-end]').exists()).toBe(true)
    await panel.get('[data-accept-end]').trigger('click')
    await flushPromises()
    expect(saved()).toEqual(i)
    locks()
    api.post.mockResolvedValueOnce(rejected)
    await panel.get('[data-accept-end]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(0)
    panel.unmount()
  })
  it.each([
    [400, 'QUOTE_COMMAND_INVALID', true], [404, 'RESOURCE_NOT_FOUND', false],
    [409, 'QUOTE_EXPIRED', true], [409, 'COMMAND_KEY_REUSED', false],
    [412, 'QUOTE_SOURCE_STALE', true], [422, 'ACCEPTANCE_EVIDENCE_REQUIRED', true],
    [503, 'TECHNICAL_RETRY', false], [503, 'OPERATIONS_OUTCOME_UNKNOWN', false],
  ] as const)('首发与未明后重试 %s %s 分别处理', async (status, code, release) => {
    for (const retry of [false, true]) {
      localStorage.clear()
      api.post.mockClear()
      const panel = await preview()
      const reject = () => Promise.reject(failure(status, code, release || code === 'TECHNICAL_RETRY'))
      api.post.mockResolvedValueOnce({ data: read }).mockImplementationOnce(retry ? () => Promise.reject(Error()) : reject)
      await panel.get('[data-accept-submit]').trigger('click')
      await flushPromises()
      if (retry) {
        const i = saved()
        const check = { data: { knowledge: 'NOT_OBSERVED', attempt: attempt() } }
        api.get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
        api.post.mockResolvedValueOnce(check)
        await panel.get('[data-accept-recover]').trigger('click')
        await flushPromises()
        api.post.mockResolvedValueOnce(check).mockImplementationOnce(reject)
        await panel.get('[data-accept-retry]').trigger('click')
        await flushPromises()
        expect(writes()).toHaveLength(2)
        expect(writes()[1]![2].headers['Idempotency-Key']).toBe(i.key)
        expect(writes()[1]![1]).toEqual(i.input)
        expect(saved()).toEqual(i)
      } else expect(localStorage.length).toBe(release ? 0 : 1)
      panel.unmount()
    }
  })
  it('已确认回执和当前状态分开，未确认不带证明，失权撤下历史', async () => {
    const panel = await preview()
    api.post.mockResolvedValueOnce({ data: read }).mockImplementationOnce(() => Promise.resolve({ data: reply() }))
    await panel.get('[data-accept-submit]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('已登记整版接受')
    expect(localStorage.length).toBe(0)
    api.post.mockResolvedValueOnce({ data: { quoteId: root, versionNo: 1, knowledge: 'KNOWN', status: 'ACCEPTED',
      controlTag: sample.controlTag, fact: sample.fact, observedAt: sample.recordedAt, proof: 'b'.repeat(64) } })
    await panel.get('[data-accept-current]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain('当前接受有效')
    api.post.mockResolvedValueOnce({ data: { quoteId: root, versionNo: 1, knowledge: 'UNKNOWN' } })
    await panel.get('[data-accept-current]').trigger('click')
    await flushPromises()
    expect(panel.text()).not.toContain('当前接受有效')
    expect(panel.text()).toContain('未确认')
    api.post.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await panel.get('[data-accept-current]').trigger('click')
    await flushPromises()
    expect(panel.text()).not.toContain(sample.decisionId)
    panel.unmount()
  })
  it('原号指向别的操作时能单独核对，暂时拒绝不能结束，真实冲突复核后才清除', async () => {
    const panel = await unknown()
    const i = saved()
    api.get.mockResolvedValueOnce({ data: { commandKey: i.key, outcome: 'COMMITTED' } })
    await panel.get('[data-accept-recover]').trigger('click')
    await flushPromises()
    expect(saved()).toEqual(i)
    const temporary = { data: { knowledge: 'REJECTED', reason: 'LOCK_BUSY', attempt: attempt() } }
    const conflict = { data: { knowledge: 'CONFLICT', reason: 'COMMAND_KEY_REUSED', attempt: attempt() } }
    api.post.mockResolvedValueOnce(temporary).mockResolvedValueOnce(conflict).mockResolvedValueOnce(conflict)
    await panel.get('[data-accept-check]').trigger('click')
    await flushPromises()
    expect(panel.find('[data-accept-end]').exists()).toBe(false)
    await panel.get('[data-accept-check]').trigger('click')
    await flushPromises()
    expect(saved()).toEqual(i)
    await panel.get('[data-accept-end]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(0)
    expect(writes()).toHaveLength(1)
    panel.unmount()
  })
  it('接受历史与当前效力分开，拒绝错版、异客户和权限撤回后的旧记录', async () => {
    const panel = mountOffer()
    await flushPromises()
    const item = structuredClone(sample)
    item.request.evidence.basis.customer = crypto.randomUUID()
    for (const bad of [{ ...sample, versionNo: 2 }, item]) {
      api.post.mockResolvedValueOnce({ data: [bad] })
      await panel.get('[data-accept-history]').trigger('click')
      await flushPromises()
      expect(panel.text()).not.toContain(sample.decisionId)
    }
    api.post.mockResolvedValueOnce({ data: [sample] })
    await panel.get('[data-accept-history]').trigger('click')
    await flushPromises()
    expect(panel.text()).toContain(sample.decisionId)
    expect(panel.text()).not.toContain('当前接受有效')
    api.post.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await panel.get('[data-accept-history]').trigger('click')
    await flushPromises()
    expect(panel.text()).not.toContain(sample.decisionId)
    panel.unmount()
  })
})
