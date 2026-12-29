import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import QuoteIssuePanel from './QuoteIssuePanel.vue'
import type { QuoteReceipt } from './formalQuoteContract'
import { matchesOutcome, matchesReceipt, type Acceptance, type ActionReceipt, type PendingAcceptance, type PendingCommand } from './quoteAcceptance'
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
// 隔离库通过控制器返回的四份原件。保留 Web 序列化的可空字段及时间精度。
const actions = [
  {
    "quoteId": "015a5614-8376-4fe6-a4c9-61cf6dc97492",
    "versionNo": 1,
    "commandKey": "28d5542e-b97a-4d26-8cd2-91c42cfdbeee",
    "ifMatch": "\"QTN-CONTROL:015a5614-8376-4fe6-a4c9-61cf6dc97492:1:2\"",
    "action": "REJECT",
    "request": {
      "planId": "50d7eb3d-989b-4b85-88d7-8518f469a442",
      "evidence": {
        "reference": {
          "owner": "CustomerEvidenceOwner",
          "id": "a4ffcb38-8f7b-4fc1-9433-41c858b10bed",
          "version": "1",
          "digest": "88ad6eb75d12da634c52d9462105d740bd3178b6aa802da011fd4acaad42838f",
          "purpose": "REJECT"
        },
        "basis": {
          "legal": "PRICE-L",
          "customer": "59ff8d1e-a64f-4c34-a1b0-1b945791504d",
          "document": {
            "quoteId": "015a5614-8376-4fe6-a4c9-61cf6dc97492",
            "versionNo": 1,
            "documentId": "bf2cdc05-ce4c-4400-8a38-5f5b183fc012",
            "issuedAt": "2026-12-29T09:50:48.899661+00:00",
            "sha256": "4e8a0eff4192ff38f64faba9bed0fe606a85307f3a72fd15a5a0f4616290103c",
            "byteLength": 42800,
            "offerKey": "OFFER-27",
            "currency": "USD",
            "net": "10000"
          },
          "commercialContentDigest": "6f4ebfe3c71a738333f81e9b9a7b35c7a3417d16e55a5a11ac6216a0bbfb2877"
        },
        "customerActor": "cc4f8c84-66af-4c86-a09b-633dbe960c70",
        "action": "REJECT",
        "coverage": "WHOLE_VERSION",
        "amended": false,
        "occurredAt": "2026-12-29T09:50:48.899661+00:00",
        "receivedAt": "2026-12-29T09:50:48.899661+00:00"
      },
      "mappingRenewalId": null
    },
    "reason": null,
    "status": "REJECTED",
    "controlTag": "\"QTN-CONTROL:015a5614-8376-4fe6-a4c9-61cf6dc97492:1:3\"",
    "decisionId": "b75637b2-3f42-4214-b291-584b99983423",
    "decisionDigest": "603140f141fc2cba2dc7be79b58bfbf9d98553190bda070172aea96cae3d3c37",
    "recordedAt": "2026-12-29T09:50:52.822084+00:00",
    "recordedBy": "b3ed182c-4bab-44d7-a0de-d2cf5bf43623",
    "draftTag": null
  },
  {
    "quoteId": "ea0fa5c4-e7d9-4116-a5f6-a251709c2ea0",
    "versionNo": 1,
    "commandKey": "3690fc1f-c838-4e52-b5c2-2b36cc8967cf",
    "ifMatch": "\"QTN-CONTROL:ea0fa5c4-e7d9-4116-a5f6-a251709c2ea0:1:3\"",
    "action": "REVOKE_ACCEPTANCE",
    "request": {
      "planId": "8c7be7bc-8006-4b27-a026-588508a72d20",
      "evidence": {
        "reference": {
          "owner": "CustomerEvidenceOwner",
          "id": "58e1179d-fb1d-4624-a99a-e46d7bc598ed",
          "version": "1",
          "digest": "6d54b44bb7c6c90162178816b72ffaf4d8f38cb67245139999c489b49c101884",
          "purpose": "REVOKE_ACCEPTANCE"
        },
        "basis": {
          "legal": "PRICE-L",
          "customer": "69160f5f-9b73-4787-8890-859f8a573bbb",
          "document": {
            "quoteId": "ea0fa5c4-e7d9-4116-a5f6-a251709c2ea0",
            "versionNo": 1,
            "documentId": "2f9a8acd-f2de-4036-a8c7-d9f0df3a19b0",
            "issuedAt": "2026-12-29T09:51:22.682563+00:00",
            "sha256": "f3a8b81898cf75d3bff8676ca7779afc1887b13de777707d6e2d84f185643082",
            "byteLength": 42714,
            "offerKey": "OFFER-27",
            "currency": "USD",
            "net": "10000"
          },
          "commercialContentDigest": "6e929b2f54c0f640cb0d938e7dcf6c4a420fcb8880b934a06119b7c06edff8dd"
        },
        "customerActor": "a7fcf33d-2a2b-4952-b45c-4b0f2ef2c52a",
        "action": "REVOKE_ACCEPTANCE",
        "coverage": "WHOLE_VERSION",
        "amended": false,
        "occurredAt": "2026-12-29T09:51:26.182466+00:00",
        "receivedAt": "2026-12-29T09:51:26.182466+00:00"
      },
      "mappingRenewalId": null
    },
    "reason": null,
    "status": "WITHDRAWN",
    "controlTag": "\"QTN-CONTROL:ea0fa5c4-e7d9-4116-a5f6-a251709c2ea0:1:4\"",
    "decisionId": "cf92a446-f6ea-403d-abd7-68d3f1b37f40",
    "decisionDigest": "7d54c63c7be355634d6ebd0fcac1c469c76d02afcc466f7a8c0eab0235b15132",
    "recordedAt": "2026-12-29T09:51:27.541993+00:00",
    "recordedBy": "e63b4fb2-8e7f-4e90-b4a6-e3cf8a8d1cd7",
    "draftTag": null
  },
  {
    "quoteId": "a5d21761-f7cb-4a18-852a-470fa5df31a3",
    "versionNo": 1,
    "commandKey": "8fdf52f2-39ae-4847-8f33-93ab7345b16e",
    "ifMatch": "\"QTN-CONTROL:a5d21761-f7cb-4a18-852a-470fa5df31a3:1:1\"",
    "action": "WITHDRAW",
    "request": null,
    "reason": "公司决定撤回",
    "status": "WITHDRAWN",
    "controlTag": "\"QTN-CONTROL:a5d21761-f7cb-4a18-852a-470fa5df31a3:1:2\"",
    "decisionId": "34016ec9-1ab4-4655-bbd7-9883253c44e3",
    "decisionDigest": "e077a6fa8ec8494dcfb51bdc90b1a21ff7a3169b5597c5fb911c89ef85372759",
    "recordedAt": "2026-12-29T09:50:18.23553+00:00",
    "recordedBy": "73e38a6e-e2e4-4515-92fb-4d799bee9bdf",
    "draftTag": null
  },
  {
    "quoteId": "67161305-004f-4bcc-a2ed-14e569991c96",
    "versionNo": 1,
    "commandKey": "2ae59779-44d8-4c5a-bd40-b45ee54a5a22",
    "ifMatch": "\"QTN1:67161305-004f-4bcc-a2ed-14e569991c96:6:1aa8cfde92bc4a255502f91a68d4fbb85fbb6973b618193a855f73b2826de9ca\"",
    "action": "NEGOTIATE",
    "request": null,
    "reason": "重新商定单价",
    "status": "DRAFT",
    "controlTag": "\"QTN-CONTROL:67161305-004f-4bcc-a2ed-14e569991c96:1:3\"",
    "decisionId": "f4a05098-9bb0-4f51-bddc-1d9624bab676",
    "decisionDigest": "80c1eac776f3d11a557fe98298feecff5af38e2f89e2c8484a44f55c12081400",
    "recordedAt": "2026-12-29T09:52:01.302868+00:00",
    "recordedBy": "cd370c8d-c5a1-43bf-a48d-121924770edf",
    "draftTag": "\"QTN1:67161305-004f-4bcc-a2ed-14e569991c96:7:9f4638c82cd86cf592992da9ee7fb90b8fa3df7c58976b1af0008ddb6afc3ace\""
  }
] as ActionReceipt[]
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
  it('停止与再谈真实回执逐叶核对，两侧同缺和单侧缺均拒绝', () => {
    for (const r of actions) {
      const target = { ...head, quoteId: r.quoteId,
        recoveryScope: { ...head.recoveryScope!, actorId: r.recordedBy } } as QuoteReceipt
      const i = { root: r.quoteId, version: r.versionNo, tag: r.ifMatch, key: r.commandKey.toUpperCase(),
        stamp: quoteOwner(target), sent: true, status: 'UNKNOWN',
        ...(r.request ? { input: r.request } : { action: r.action, input: { reason: r.reason } }) } as PendingCommand
      expect(matchesOutcome(i, r, target), r.action).toBe(true)
      const visit = (node: object, path: string[]) => {
        for (const [name, value] of Object.entries(node)) {
          if (value == null) continue
          if (typeof value === 'object') visit(value, [...path, name])
          for (const missing of [null, '', undefined]) {
            const altered = structuredClone(r)
            const parent = path.reduce((p, k) => Reflect.get(p, k) as object, altered as object)
            if (missing === undefined) Reflect.deleteProperty(parent, name)
            else Reflect.set(parent, name, missing)
            const label = [r.action, ...path, name].join('.')
            expect(matchesOutcome(i, altered, target), label).toBe(false)
            if (path[0] === 'request' || name === 'request' || name === 'reason') {
              const invalid = { ...i, input: r.request ? altered.request : { reason: altered.reason } } as PendingCommand
              expect(matchesOutcome(invalid, r, target), label).toBe(false)
              expect(matchesOutcome(invalid, altered, target), label).toBe(false)
            }
          }
        }
      }
      visit(r, [])
      if (r.request) {
        const wrong = structuredClone(r)
        wrong.request!.evidence.reference.owner = 'Other'
        expect(matchesOutcome(i, wrong, target)).toBe(false)
      }
    }
  })
  it.each(['REJECT', 'REVOKE_ACCEPTANCE'])('乙段从真实答复办理 %s，提交前持久化并在刷新后只查回', async action => {
    const tag = action === 'REJECT' ? sample.ifMatch : sample.controlTag
    const vote = { ...evidence, action, reference: { ...evidence.reference, purpose: action } }
    const request = { ...input, evidence: vote }
    let resolve!: (v: unknown) => void
    api.post.mockImplementation(async (url: string) => {
      if (url.endsWith('/customer-evidence/query')) return { data: { ...read, evidence: vote, controlTag: tag } }
      if (url.endsWith('/customer-decision-preview')) return { data: { ...plan, request, controlTag: tag } }
      if (url.endsWith('/customer-decisions')) return new Promise(done => { resolve = done })
      throw Error()
    })
    const panel = await preview()
    expect(panel.get('[data-accept-submit]').text()).toContain(action === 'REJECT' ? '客户拒绝' : '客户撤销')
    expect(panel.find('[data-renewal-id]').exists()).toBe(false)
    await panel.get('[data-accept-submit]').trigger('click')
    await flushPromises()
    const original = saved()
    expect(original).toMatchObject({ status: 'UNKNOWN', tag, input: request, sent: true })
    panel.unmount()
    const next = mountOffer()
    await flushPromises()
    expect(next.find('[data-accept-recover]').exists()).toBe(true)
    expect(next.find('[data-accept-retry]').exists()).toBe(false)
    resolve({ data: reply() })
    await flushPromises()
    expect(saved()).toEqual(original)
    expect(writes()).toHaveLength(1)
    next.unmount()
  })
  it('乙段未查签发时不把封存版说成已签发，并显示撤回和再谈入口', async () => {
    const panel = mountOffer()
    await flushPromises()
    expect(panel.get('[data-quote-withdraw]').text()).toContain('公司撤回')
    expect(panel.get('[data-quote-negotiate]').text()).toContain('重新谈价')
    await panel.setProps({ head: { ...head, phase: 'DRAFT' } })
    await flushPromises()
    expect(panel.text()).not.toContain('当前已签发版本')
    panel.unmount()
  })
  function unissuedSeal() {
    const seal = formalReceipt('seal') as QuoteReceipt
    seal.evidenceMode = 'REAL'
    seal.recoveryScope = head.recoveryScope
    const control = { quoteId: seal.quoteId, versionNo: seal.versionNo, status: 'DRAFT', revision: 1,
      net: seal.totals!.net, currency: seal.body.currency, digest: seal.versionDigest,
      eTag: '"QTN-CONTROL:' + seal.quoteId + ':' + seal.versionNo + ':1"' }
    return { seal, control }
  }
  it.each(['WITHDRAW', 'NEGOTIATE'])('公司操作 %s 在锁内重读，原号查回核实原文，错误回执不清号', async action => {
    const { seal, control } = unissuedSeal()
    const panel = mountOffer(seal)
    await flushPromises()
    const reason = '按原版本重新核对报价'
    const withdraw = action === 'WITHDRAW'
    await panel.get(withdraw ? '[data-quote-withdraw]' : '[data-quote-negotiate]').trigger('click')
    await panel.get('[data-action-reason]').setValue(reason)
    api.get.mockResolvedValueOnce({ data: { ...seal, eTag: head.eTag } })
    await panel.get('[data-action-submit]').trigger('click')
    await flushPromises()
    expect(api.post).not.toHaveBeenCalled()
    expect(localStorage.length).toBe(0)
    api.get.mockResolvedValue({ data: seal })
    api.post.mockImplementation(async (url: string) => {
      if (url.endsWith('includeControl=true')) return { data: control }
      throw Error('回包丢失')
    })
    await panel.get('[data-action-submit]').trigger('click')
    await flushPromises()
    const i = saved()
    expect(i).toMatchObject({ action, input: { reason }, status: 'UNKNOWN', sent: true, tag: withdraw ? control.eTag : seal.eTag })
    expect(api.post.mock.calls.at(-1)?.[0]).toBe('/main/v1/quotations/' + seal.quoteId + '/versions/' + seal.versionNo +
      (withdraw ? '/control' : '/negotiations'))
    const result = { action, reason, request: null, commandKey: i.key.toUpperCase(), recordedBy: sample.recordedBy,
      decisionId: sample.decisionId, decisionDigest: sample.decisionDigest, recordedAt: sample.recordedAt,
      quoteId: seal.quoteId, versionNo: seal.versionNo, ifMatch: i.tag,
      controlTag: withdraw ? control.eTag.replace(':1"', ':2"') : control.eTag, status: withdraw ? 'WITHDRAWN' : 'DRAFT',
      draftTag: withdraw ? null : '"QTN1:' + seal.quoteId + ':' + (seal.revision + 1) + ':' + 'b'.repeat(64) + '"' }
    panel.unmount()
    const again = mountOffer(seal)
    await flushPromises()
    expect(again.find('[data-action-submit]').exists()).toBe(false)
    for (const patch of [{ reason: '其他事由' }, { reason: '' }, { recordedBy: crypto.randomUUID() },
      { action: 'REJECT' }, { decisionId: null }, { controlTag: sample.controlTag }, { versionNo: NaN }]) {
      api.get.mockResolvedValueOnce({ data: { ...result, ...patch } })
      await again.get('[data-accept-recover]').trigger('click')
      await flushPromises()
      expect(saved()).toEqual(i)
    }
    api.get.mockResolvedValueOnce({ data: result })
    await again.get('[data-accept-recover]').trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(0)
    expect(again.get('[data-action-result]').text()).toContain(withdraw ? '公司已撤回' : '已建立后继草稿')
    again.unmount()
  })
  it.each(['成功', '拒绝后复核结束', '换身份', '换报价'])('新版封存后按原号重发旧版撤回：%s', async outcome => {
    const { seal, control } = unissuedSeal()
    const panel = mountOffer(seal)
    await flushPromises()
    const reason = '撤回未签发的原报价'
    await panel.get('[data-quote-withdraw]').trigger('click')
    await panel.get('[data-action-reason]').setValue(reason)
    api.get.mockResolvedValueOnce({ data: seal })
    api.post.mockResolvedValueOnce({ data: control }).mockRejectedValueOnce(Error('请求未送达'))
    await panel.get('[data-action-submit]').trigger('click')
    await flushPromises()
    const original = saved()
    const url = '/main/v1/quotations/' + seal.quoteId + '/versions/' + seal.versionNo + '/control'
    const headers = { 'If-Match': control.eTag, 'Idempotency-Key': original.key }
    const attempt = { quoteId: seal.quoteId, versionNo: seal.versionNo, commandKey: original.key,
      ifMatch: control.eTag, action: 'WITHDRAW', reason, request: null }
    const receipt = { ...actions.find(x => x.action === 'WITHDRAW')!, ...attempt, recordedBy: sample.recordedBy,
      controlTag: control.eTag.replace(':1"', ':2"') }
    const newer = { ...seal, versionNo: seal.versionNo + 1, revision: seal.revision + 5,
      eTag: '"QTN1:' + seal.quoteId + ':' + (seal.revision + 5) + ':' + 'b'.repeat(64) + '"' }
    await panel.setProps({ head: newer })
    expect(panel.find('[data-evidence-query]').exists()).toBe(false)
    expect(panel.find('[data-quote-withdraw]').exists()).toBe(false)
    const missing = { data: { knowledge: 'NOT_OBSERVED', attempt } }
    api.post.mockResolvedValueOnce(missing)
    await panel.get('[data-accept-check]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenLastCalledWith(url + '/check', { reason }, expect.objectContaining({ headers }))
    let finish!: (reply: unknown) => void
    let refuse!: (error: unknown) => void
    api.post.mockResolvedValueOnce(missing).mockImplementationOnce(() => new Promise((resolve, reject) => {
      finish = resolve
      refuse = reject
    }))
    await panel.get('[data-accept-retry]').trigger('click')
    await flushPromises()
    expect(api.post).toHaveBeenNthCalledWith(4, url + '/check', { reason }, expect.objectContaining({ headers }))
    expect(api.post).toHaveBeenNthCalledWith(5, url, { reason }, expect.objectContaining({ headers }))
    expect(saved()).toEqual(original)
    if (outcome === '换身份' || outcome === '换报价') {
      if (outcome === '换身份') {
        api.stamp = '报价乙'
        window.dispatchEvent(new Event('cp6-auth-changed'))
      } else await panel.setProps({ head: { ...newer, quoteId: crypto.randomUUID() } })
      finish({ data: receipt })
      await flushPromises()
      expect(panel.text()).not.toContain(original.key)
      expect(panel.find('[data-action-result]').exists()).toBe(false)
      expect(saved()).toEqual(original)
      panel.unmount()
      return
    }
    if (outcome === '成功') {
      finish({ data: receipt })
      await flushPromises()
      expect(panel.get('[data-action-result]').text()).toContain('公司已撤回 · 版本 ' + seal.versionNo)
    } else {
      refuse(failure(412, 'QUOTE_STALE', true))
      await flushPromises()
      expect(saved()).toEqual(original)
      expect(panel.find('[data-accept-end]').exists()).toBe(false)
      const rejected = { data: { knowledge: 'REJECTED', reason: 'ACCEPTANCE_PLAN_SUPERSEDED', attempt } }
      api.post.mockResolvedValueOnce(rejected).mockResolvedValueOnce(rejected)
      await panel.get('[data-accept-check]').trigger('click')
      await flushPromises()
      expect(saved()).toEqual(original)
      await panel.get('[data-accept-end]').trigger('click')
      await flushPromises()
      expect(api.post).toHaveBeenNthCalledWith(7, url + '/check', { reason }, expect.objectContaining({ headers }))
    }
    expect(localStorage.length).toBe(0)
    expect(panel.find('[data-evidence-query]').exists()).toBe(true)
    expect(panel.find('[data-quote-withdraw]').exists()).toBe(true)
    expect(panel.find('[data-quote-negotiate]').exists()).toBe(true)
    panel.unmount()
  })
  it.each(['REJECT', 'REVOKE_ACCEPTANCE'])('旧版客户决定 %s 仅在锁内复核原文相符后重发', async action => {
    const r = actions.find(x => x.action === action)!
    const newer = { ...head, quoteId: r.quoteId, versionNo: r.versionNo + 1,
      recoveryScope: { ...head.recoveryScope!, actorId: r.recordedBy } }
    const stamp = quoteOwner(newer)
    const original = { root: r.quoteId, version: r.versionNo, tag: r.ifMatch, key: r.commandKey,
      stamp, sent: true, status: 'UNKNOWN', input: r.request }
    localStorage.setItem('cp6.quote.acceptance.v1/' + stamp + '/' + r.quoteId, JSON.stringify(original))
    const panel = mountOffer(newer)
    await flushPromises()
    const attempt = { quoteId: r.quoteId, versionNo: r.versionNo, commandKey: r.commandKey, ifMatch: r.ifMatch,
      action, reason: null, request: r.request }
    const missing = { data: { knowledge: 'NOT_OBSERVED', attempt } }
    const changed = { ...attempt, request: { ...r.request, planId: crypto.randomUUID() } }
    for (const check of [{ data: { knowledge: 'NOT_OBSERVED', attempt: changed } }, missing]) {
      api.post.mockResolvedValueOnce(missing).mockResolvedValueOnce(check)
      await panel.get('[data-accept-check]').trigger('click')
      await flushPromises()
      if (check === missing) api.post.mockResolvedValueOnce({ data: r })
      await panel.get('[data-accept-retry]').trigger('click')
      await flushPromises()
      if (check !== missing) {
        expect(writes()).toHaveLength(0)
        expect(saved()).toEqual(original)
      }
    }
    expect(writes()).toHaveLength(1)
    expect(writes()[0]![0]).toBe('/main/v1/quotations/' + r.quoteId + '/versions/' + r.versionNo + '/customer-decisions')
    expect(writes()[0]![1]).toEqual(r.request)
    expect(writes()[0]![2].headers).toEqual({ 'If-Match': r.ifMatch, 'Idempotency-Key': r.commandKey })
    expect(localStorage.length).toBe(0)
    expect(panel.find('[data-evidence-query]').exists()).toBe(true)
    expect(panel.find('[data-quote-withdraw]').exists()).toBe(true)
    panel.unmount()
  })
  it.each(['已登记', '已被后继替代'])('旧版接受%s时不重新提交，核实后允许办理新版', async status => {
    const panel = await unknown()
    const original = saved()
    await panel.setProps({ head: { ...head, versionNo: 2 } })
    if (status === '已登记') {
      api.get.mockResolvedValueOnce({ data: reply() })
      await panel.get('[data-accept-recover]').trigger('click')
      await flushPromises()
      expect(panel.get('[data-accept-result]').text()).toContain('版本 1')
    } else {
      const rejected = { data: { knowledge: 'REJECTED', reason: 'ACCEPTANCE_PLAN_SUPERSEDED', attempt: attempt() } }
      api.post.mockResolvedValueOnce(rejected).mockResolvedValueOnce(rejected)
      await panel.get('[data-accept-check]').trigger('click')
      await flushPromises()
      expect(saved()).toEqual(original)
      expect(panel.find('[data-accept-retry]').exists()).toBe(false)
      await panel.get('[data-accept-end]').trigger('click')
      await flushPromises()
    }
    expect(writes()).toHaveLength(1)
    expect(localStorage.length).toBe(0)
    expect(panel.find('[data-evidence-query]').exists()).toBe(true)
    expect(panel.find('[data-quote-withdraw]').exists()).toBe(true)
    panel.unmount()
  })
  it('客户撤销保留原接受和首事实，拒绝把撤销当第二次接受', async () => {
    const panel = mountOffer()
    await flushPromises()
    const vote = { ...evidence, action: 'REVOKE_ACCEPTANCE', reference: { ...evidence.reference,
      id: crypto.randomUUID(), purpose: 'REVOKE_ACCEPTANCE' } }
    const revoked = { quoteId: root, versionNo: 1, commandKey: crypto.randomUUID(), ifMatch: sample.controlTag,
      controlTag: sample.controlTag.replace(':3"', ':4"'), decisionId: crypto.randomUUID(), action: vote.action,
      status: 'WITHDRAWN', recordedBy: sample.recordedBy, recordedAt: sample.recordedAt,
      decisionDigest: sample.decisionDigest, request: { ...input, planId: crypto.randomUUID(), evidence: vote } }
    for (const history of [[revoked], [sample, sample], [sample, { ...revoked, controlTag: sample.controlTag }]]) {
      api.post.mockResolvedValueOnce({ data: history })
      await panel.get('[data-accept-history]').trigger('click')
      await flushPromises()
      expect(panel.find('[data-stop-history]').exists()).toBe(false)
    }
    api.post.mockResolvedValueOnce({ data: [sample, revoked] })
    await panel.get('[data-accept-history]').trigger('click')
    await flushPromises()
    expect(panel.get('[data-stop-history]').text()).toContain(revoked.decisionId)
    expect(panel.get('[data-accept-record]').text()).toContain(sample.decisionId)
    expect(panel.find('[data-accept-known]').exists()).toBe(false)
    panel.unmount()
  })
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
