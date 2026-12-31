import { createPinia } from 'pinia'
import { reactive } from 'vue'
import { flushPromises, mount } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import QuoteOrderPanel from './QuoteOrderPanel.vue'
import SalesOrderDraftPanel from '../order/SalesOrderDraftPanel.vue'
import { salesScopeIndex } from '@/stores/salesOrderDraft'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import type { SalesDraftCommand } from '@/api/erp/salesOrderDraft'
import type { QuoteReceipt } from './formalQuoteContract'
import sample from './quoteOrderSample.json'

const api = vi.hoisted(() => ({ units: vi.fn(), stamp: '经办人甲', get: vi.fn(), post: vi.fn(), read: vi.fn(),
  send: vi.fn(), original: vi.fn(), denied: new Set<string>() }))
vi.mock('@/api/erp/uomProfiles', () => ({ uomApi: { list: api.units } }))
vi.mock('@/api/http', () => ({ default: api }))
vi.mock('@/api/erp/salesOrderDraft', () => ({ salesOrderDraft: api }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', AUTH_EPOCH: 'cp6_auth_epoch', identityStamp: () => api.stamp }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ has: (action: string) => !api.denied.has(action) }) }))

const head = sample.head as unknown as QuoteReceipt
const { prepared, plan, created, draft, current } = sample
const pages: ReturnType<typeof mount>[] = []
const writes = (path: string) => api.post.mock.calls.filter(([url]) => url.endsWith(path))
const stored = () => Object.keys(localStorage).filter(k => k.startsWith('cp6.quote.orders.') && localStorage.getItem(k)?.includes('"sent":true'))
const failure = (status: number, code: string) => ({ response: { status, data: { code }, headers: { 'cache-control': 'no-store' } } })
let intent = prepared.intent
let archived = false
let respond: (url: string, key: string) => Promise<unknown>
function open(receipt = head) {
  const page = mount(QuoteOrderPanel, {
    props: { head: receipt },
    global: { plugins: [createPinia(), createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })],
      stubs: { 'el-card': { template: '<div><slot /></div>' } } },
  })
  pages.push(page)
  return page
}
function salesPage() {
  const page = mount(SalesOrderDraftPanel, {
    props: { canCreate: true, canEdit: true, canDiscard: true },
    global: { plugins: [createPinia(), createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })],
      stubs: { 'el-card': { template: '<div><slot /></div>' } } },
  })
  pages.push(page)
  return page
}
async function openOrder(page: ReturnType<typeof salesPage>) {
  await flushPromises()
  await page.get('form input').setValue(draft.orderId.toUpperCase())
  await page.get('form').trigger('submit')
  await flushPromises()
  expect(page.text()).toContain(draft.orderNumber)
}
async function saveOrder(page: ReturnType<typeof mount>) {
  await page.findAll('button').find(b => b.text() === '保存编辑稿')!.trigger('click')
  await flushPromises()
}
async function previousSave() {
  localStorage.setItem(AUTH_EPOCH, '原周期')
  const page = await preview()
  await page.get('[data-confirm-plan]').setValue(true)
  await click(page, 'create-order')
  await click(page, 'open-sales')
  await page.get('textarea').setValue('仅留在编辑器内的备注')
  await saveOrder(page)
  expect(api.send).toHaveBeenCalledTimes(1)
  const sent: SalesDraftCommand = api.send.mock.calls[0]![0]
  api.stamp = '经办人甲重登'
  localStorage.setItem(AUTH_EPOCH, '新周期')
  window.dispatchEvent(new Event(AUTH_EVENT))
  await flushPromises()
  expect(page.text()).not.toContain(sent.commandKey)
  api.original.mockRejectedValue(failure(404, 'ORDER_DRAFT_NOT_FOUND'))
  return sent
}
type Page = ReturnType<typeof open>
async function click(page: Page, target: string) {
  await page.get('[data-' + target + ']').trigger('click')
  await flushPromises()
}
async function prepare() {
  const page = open()
  await flushPromises()
  await page.get('[data-client-ref]').setValue(prepared.intent.clientIntentRef)
  await click(page, 'prepare-order')
  return page
}
async function preview() {
  const page = await prepare()
  await page.get('[data-sales-org]').setValue(plan.preview.salesOrganization)
  await click(page, 'preview-order')
  return page
}
beforeEach(() => {
  localStorage.clear()
  vi.resetAllMocks()
  api.stamp = '经办人甲'
  api.denied = reactive(new Set<string>())
  intent = prepared.intent
  archived = false
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(current.observedAt))
  Object.defineProperty(navigator, 'locks', { configurable: true, value: {
    request: (_: string, options: unknown, run?: (lock: unknown) => Promise<void>) =>
      run ? run({}) : (options as () => Promise<void>)(),
  } })
  api.get.mockImplementation(async (url: string) => {
    if (url.includes('/commands/')) throw failure(404, 'RESOURCE_NOT_FOUND')
    return { data: url.includes('/order-intents/') ? archived ? sample.latest :
      intent.state === 'COMMITTED' ? { ...intent, released: false } : intent : head }
  })
  respond = async (url, key) => {
    if (url.endsWith('/order-source-requests')) intent = created.intent
    const reply = url.endsWith('/order-intents') ? prepared : url.endsWith('/order-source-preview') ? plan : created
    return { data: { ...reply, commandKey: key } }
  }
  api.post.mockImplementation(async (url: string, _body, config) => {
    if (url.endsWith('/readiness/query')) return { data: current }
    if (url.endsWith('/history/query?includeControl=true')) return { data: { quoteId: head.quoteId, versionNo: 1,
      revision: 3, status: 'ACCEPTED', eTag: current.controlTag, digest: head.versionDigest, net: head.totals!.net, currency: head.body.currency } }
    const key = config.headers['Idempotency-Key']
    expect(stored().some(k => localStorage.getItem(k)!.includes(key))).toBe(true)
    return respond(url, key)
  })
  api.read.mockResolvedValue(draft)
})
afterEach(() => {
  pages.splice(0).forEach(page => page.unmount())
  vi.useRealTimers()
  vi.restoreAllMocks()
})

describe('正式报价到销售草稿', () => {
  it('两份预览都须本人确认，双击只建一单，按现权打开销售草稿', async () => {
    const page = await preview()
    expect(page.text()).toContain(plan.preview.lines[0]!.unitPrice)
    await page.get('[data-confirm-plan]').setValue(true)
    await click(page, 'preview-order')
    expect((page.get('[data-confirm-plan]').element as HTMLInputElement).checked).toBe(false)
    expect(writes('/order-source-preview')).toHaveLength(2)
    await page.get('[data-confirm-plan]').setValue(true)
    const button = page.get('[data-create-order]')
    await Promise.all([button.trigger('click'), button.trigger('click')])
    await flushPromises()
    const sent = writes('/order-source-requests')
    expect(sent).toHaveLength(1)
    expect(sent[0]![1]).toEqual({ orderIntentId: prepared.intent.orderIntentId, planId: plan.preview.planId })
    expect(sent[0]![2].headers).toMatchObject({ 'If-Match': current.controlTag, 'X-Intent-If-Match': prepared.intent.eTag })
    expect(page.text()).toContain(created.order.number)
    await click(page, 'open-sales')
    expect(api.read).toHaveBeenCalledWith(created.order.orderId)
    expect(page.find('[data-quote-schedules]').exists()).toBe(true)
    expect(page.find('input[type=file]').exists()).toBe(false)
    expect(stored()).toHaveLength(0)
  })
  it('在途刷新和第二窗口只查，404 保留原号，恢复后不自动重发', async () => {
    respond = async () => new Promise(() => {})
    const first = await prepare()
    expect(writes('/order-intents')).toHaveLength(1)
    const key = writes('/order-intents')[0]![2].headers['Idempotency-Key']
    first.unmount()
    const next = open()
    await flushPromises()
    expect(api.get.mock.calls.some(([url]) => url.endsWith('/commands/' + key))).toBe(true)
    expect(stored()).toHaveLength(1)
    api.get.mockResolvedValueOnce({ data: { ...prepared, commandKey: key } })
    await click(next, 'recover-order')
    expect(writes('/order-intents')).toHaveLength(1)
    expect(stored()).toHaveLength(0)
  })
  it('换人撤下在途动作，原人记录仍可查，迟到成功不串屏', async () => {
    let finish!: (value: unknown) => void
    respond = async () => new Promise(resolve => { finish = resolve })
    const page = await prepare()
    api.stamp = '其他人'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    finish({ data: { ...prepared, commandKey: writes('/order-intents')[0]![2].headers['Idempotency-Key'] } })
    await flushPromises()
    expect(page.text()).not.toContain(prepared.intent.orderIntentId)
    expect(page.find('[data-client-ref]').exists()).toBe(false)
    expect(stored()).toHaveLength(1)
  })
  it('存储拒写时不发请求', async () => {
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new DOMException('空间不足', 'QuotaExceededError') })
    const page = await prepare()
    expect(writes('/order-intents')).toHaveLength(0)
    expect(page.text()).toContain('存储')
  })
  it('换组织立即废弃计划，接受未知不能新建', async () => {
    const page = await preview()
    await page.get('[data-confirm-plan]').setValue(true)
    await page.get('[data-sales-org]').setValue('NEW')
    expect(page.find('[data-confirm-plan]').exists()).toBe(false)
    api.post.mockResolvedValueOnce({ data: { quoteId: head.quoteId, versionNo: 1, knowledge: 'UNKNOWN' } })
    await click(page, 'preview-order')
    expect(writes('/order-source-preview')).toHaveLength(1)
  })
  it('确认后已过期或另一页已作废均不能继续提交', async () => {
    const page = await preview()
    await page.get('[data-confirm-plan]').setValue(true)
    vi.setSystemTime(new Date(plan.preview.validUntil))
    await click(page, 'create-order')
    expect(writes('/order-source-requests')).toHaveLength(0)
    archived = true
    await click(page, 'refresh-intent')
    expect(page.text().match(/已作废，请用新意图重做/g)).toHaveLength(1)
    expect(page.find('[data-open-sales]').exists()).toBe(false)
  })
  it('准备后仅凭该意图和当前控制撤销，换标签后拒绝提交', async () => {
    const page = await prepare()
    const target = prepared.intent
    respond = async (_, key) => ({ data: { commandKey: key, action: 'CANCEL_INTENT',
      intent: { ...target, state: 'CANCELLED', revision: 2, eTag: target.eTag.replace(':1"', ':2"') } } })
    await page.get('[data-intent-reason]').setValue('客户数量调整')
    await click(page, 'cancel-intent')
    expect(writes('/cancel')[0]![1]).toEqual({ reason: '客户数量调整' })
    expect(writes('/cancel')[0]![2].headers).toMatchObject({ 'If-Match': current.controlTag, 'X-Intent-If-Match': target.eTag })
    expect(page.text()).toContain('准备已撤销')
    expect(stored()).toHaveLength(0)
  })
  it('准确单位、收货文件与日历随备注保存，整单作废走销售原命令', async () => {
    const page = await preview()
    await page.get('[data-confirm-plan]').setValue(true)
    await click(page, 'create-order')
    await click(page, 'open-sales')
    const unit = created.order.source.lines[0]!.unit
    const ref = { owner: 'Main.Erp.UomProfile.v1', id: crypto.randomUUID(), version: '4', digest: 'a'.repeat(64) }
    api.units.mockResolvedValue({ data: [{ tenantId: head.recoveryScope!.tenantId, reference: ref, isCurrent: true,
      profile: { code: unit.unitKey, name: '销售单位', dimensionKey: unit.dimension, mode: 'BASE', enabled: true,
        numerator: '1', denominator: '1', quantityScale: unit.quantityScale } }] })
    await click(page, 'find-unit')
    await page.get('[data-schedule-unit]').setValue(ref.id)
    for (const field of ['ship', 'calendar']) {
      await page.get('[data-' + field + '-id]').setValue(crypto.randomUUID())
      await page.get('[data-' + field + '-version]').setValue('2')
      await page.get('[data-' + field + '-digest]').setValue('c'.repeat(64))
    }
    await click(page, 'set-ship')
    await page.get('[data-schedule-qty]').setValue('1')
    await page.get('[data-schedule-day]').setValue('2027-05-18')
    await click(page, 'add-schedule')
    await page.get('textarea').setValue('周一收货')
    api.send.mockImplementation(async c => {
      if (c.operation === 'ORD_DRAFT_CANCEL') archived = true
      return { ...(archived ? sample.cancel : sample.save), targetVersion: c.targetVersion,
        locator: { commandKey: c.commandKey, operation: c.operation } }
    })
    await page.findAll('button').find(b => b.text() === '保存编辑稿')!.trigger('click')
    await flushPromises()
    const body = JSON.parse(api.send.mock.calls[0]![0].body)
    expect(body.lines).toEqual(draft.draft.lines)
    expect(body).toMatchObject({ notes: '周一收货', shipTo: { evidenceVersion: '2' },
      schedules: [{ scheduleId: null, orderLineId: created.order.source.lines[0]!.orderLineId,
        requiredDate: { date: '2027-05-18' }, quantity: { uom: { evidenceId: ref.id } } }] })
    await page.get('[data-discard-reason]').setValue('误建整单')
    await page.get('[data-discard-reason]').element.closest('form')!.dispatchEvent(new Event('submit', { cancelable: true }))
    await flushPromises()
    expect(api.send.mock.calls[1]![0].operation).toBe('ORD_DRAFT_CANCEL')
    expect(page.text().match(/已作废，请用新意图重做/g)).toHaveLength(1)
    expect(page.find('[data-open-sales]').exists()).toBe(false)
  })
  it('已选续证变化清计划，撤写留读后可刷新意图', async () => {
    const page = await preview()
    await page.get('[data-confirm-plan]').setValue(true)
    await page.get('[data-order-renewal]').setValue(crypto.randomUUID())
    expect(page.find('[data-create-order]').exists()).toBe(false)
    api.denied.add('erp-quotation:order-source.prepare')
    const second = open()
    await second.get('[data-intent-id]').setValue(intent.orderIntentId.toUpperCase())
    await click(second, 'refresh-intent')
    expect(second.text()).toContain(intent.clientIntentRef)
    expect(second.find('[data-preview-order]').exists()).toBe(false)
  })
  it('锁中换版或另一窗口已完成，不能拿旧页面再次写入', async () => {
    const page = await preview()
    await page.get('[data-confirm-plan]').setValue(true)
    intent = created.intent
    await click(page, 'create-order')
    expect(writes('/order-source-requests')).toHaveLength(0)
    const next = { ...head, eTag: head.eTag + 'changed', versionNo: 2 }
    await page.setProps({ head: next })
    expect(page.find('[data-confirm-plan]').exists()).toBe(false)
    expect(page.text()).not.toContain(created.order.number)
  })
  it('写后断线时保留原号和双标签，另一业务引用仍可准备', async () => {
    const page = await preview()
    const normal = respond
    respond = async () => { throw failure(404, 'RESOURCE_NOT_FOUND') }
    await page.get('[data-confirm-plan]').setValue(true)
    await click(page, 'create-order')
    const saved = JSON.parse(localStorage.getItem(stored()[0]!)!)
    expect(saved).toMatchObject({ action: 'ORDER_SOURCE_REQUEST', status: 'UNKNOWN', sent: true,
      controlTag: current.controlTag, intentTag: prepared.intent.eTag,
      body: { orderIntentId: prepared.intent.orderIntentId, planId: plan.preview.planId } })
    await click(page, 'recover-order')
    expect(stored()).toHaveLength(1)
    await click(page, 'reload-order')
    await page.get('[data-client-ref]').setValue('另一笔业务')
    respond = normal
    await click(page, 'prepare-order')
    expect(writes('/order-intents')).toHaveLength(2)
    expect(JSON.stringify(localStorage)).toContain(saved.key)
  })
  it('另一页在等锁期间已完成，持锁复读不发新号', async () => {
    let release!: () => void
    Object.defineProperty(navigator, 'locks', { configurable: true, value: {
      request: (address: string, work: () => Promise<void>) => new Promise<void>((resolve, reject) => {
        release = () => {
          localStorage.setItem(address + 'revision', crypto.randomUUID())
          void work().then(resolve, reject)
        }
      }),
    } })
    const page = await prepare()
    release()
    await flushPromises()
    expect(writes('/order-intents')).toHaveLength(0)
    expect(page.text()).toContain('重新预览')
  })
  it('已证回滚按原号原文重试，第二次拒绝仍保留原号', async () => {
    respond = async (_, key) => {
      const error = failure(503, 'TECHNICAL_RETRY')
      Object.assign(error.response.data, { commandKey: key, noEffectProven: true })
      throw error
    }
    const page = await prepare()
    respond = async () => { throw failure(409, 'LOCK_BUSY') }
    await page.findAll('button').find(b => b.text() === '按原号原文重试')!.trigger('click')
    await flushPromises()
    const calls = writes('/order-intents')
    expect(calls).toHaveLength(2)
    expect(calls[1]).toEqual(calls[0])
    expect(stored()).toHaveLength(1)
    expect(page.find('[data-recover-order]').exists()).toBe(true)
  })
  it('200 个同品原行均可编辑，最多发送 200 个独立原行', async () => {
    const page = open()
    const many = structuredClone(head)
    many.eTag += '200'
    many.body.lines = Array.from({ length: 200 }, (_, index) => ({ ...head.body.lines[0]!,
      lineId: crypto.randomUUID(), displaySequence: index + 1 }))
    await page.setProps({ head: many })
    expect(page.findAll('[data-order-quantity]')).toHaveLength(200)
    await page.get('[data-client-ref]').setValue('二百行')
    respond = async () => new Promise(() => {})
    await click(page, 'prepare-order')
    const lines = writes('/order-intents')[0]![1].lines as { lineId: string }[]
    expect(new Set(lines.map(l => l.lineId)).size).toBe(200)
  })
  it('已证回滚后清稿或改正文，原发送资格失效，原号仍可查', async () => {
    respond = async (_, key) => {
      const error = failure(503, 'TECHNICAL_RETRY')
      Object.assign(error.response.data, { commandKey: key, noEffectProven: true })
      throw error
    }
    const page = await prepare()
    expect(page.text()).toContain('按原号原文重试')
    await page.get('[data-client-ref]').setValue('换一份申请')
    expect(page.text()).not.toContain('按原号原文重试')
    await page.findAll('button').find(b => b.text() === '另办一单')!.trigger('click')
    expect(page.text()).not.toContain('按原号原文重试')
    expect(page.find('[data-recover-order]').exists()).toBe(true)
    expect(stored()).toHaveLength(1)
  })
  it('销售读取失败不放入编辑区，恢复权限后可重读原单', async () => {
    const page = await preview()
    await page.get('[data-confirm-plan]').setValue(true)
    await click(page, 'create-order')
    api.read.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await click(page, 'open-sales')
    expect(page.find('textarea').exists()).toBe(false)
    await click(page, 'reload-sales')
    expect(page.find('[data-quote-schedules]').exists()).toBe(true)
    expect(writes('/order-source-requests')).toHaveLength(1)
  })

  it.each(['同号成功', '改办', '断线', '忙碌', '错号'])('预览连续回滚后的出路：%s', async outcome => {
    const page = await prepare()
    const normal = respond
    let attempts = 0
    respond = async (url, key) => {
      attempts++
      if (attempts === 3) return normal(url, key)
      if (attempts === 2 && outcome === '断线') throw Error()
      if (attempts === 2 && outcome === '忙碌') throw failure(409, 'LOCK_BUSY')
      const error = failure(503, 'QUOTE_SALES_CREATION_UNPROVEN')
      Object.assign(error.response.data, { commandKey: attempts === 2 && outcome === '错号' ? crypto.randomUUID() : key,
        noEffectProven: true })
      throw error
    }
    const press = async (label: string) => {
      await page.findAll('button').find(b => b.text() === label)!.trigger('click')
      await flushPromises()
    }
    await page.get('[data-sales-org]').setValue(plan.preview.salesOrganization)
    await click(page, 'preview-order')
    await press('按原号原文重试')
    const calls = () => writes('/order-source-preview')
    expect(calls()[1]).toEqual(calls()[0])
    if (outcome === '同号成功') {
      expect(page.text()).toContain('按原号原文重试')
      await press('按原号原文重试')
      expect(calls()[2]).toEqual(calls()[0])
    } else if (outcome === '改办') {
      expect(page.text()).toContain('已回滚，重新办理')
      await press('已回滚，重新办理')
      await page.get('[data-sales-org]').setValue('NEW')
      respond = async (_, key) => ({ data: { ...plan, commandKey: key, preview: { ...plan.preview, salesOrganization: 'NEW' } } })
      await click(page, 'preview-order')
      expect(calls()[2]![2].headers['Idempotency-Key']).not.toBe(calls()[0]![2].headers['Idempotency-Key'])
    } else {
      expect(page.text()).not.toContain('按原号原文重试')
      expect(page.text()).not.toContain('已回滚，重新办理')
      await click(page, 'recover-order')
      expect(stored()).toHaveLength(1)
      expect(calls()).toHaveLength(2)
      return
    }
    expect(page.find('[data-confirm-plan]').exists()).toBe(true)
    expect(stored()).toHaveLength(0)
  })

  it.each(['控制', '意图', '提交'])('已确认后%s失读撤下计划，原号与写前失败分开处理', async where => {
    const page = await preview()
    await page.get('[data-confirm-plan]').setValue(true)
    const denied = failure(404, 'RESOURCE_NOT_FOUND')
    if (where === '控制') api.post.mockRejectedValueOnce(denied)
    if (where === '意图') api.get.mockRejectedValueOnce(denied)
    if (where === '提交') respond = async () => { throw denied }
    await click(page, 'create-order')
    expect(page.find('[data-confirm-plan]').exists()).toBe(false)
    expect(page.text()).not.toContain(plan.preview.lines[0]!.unitPrice)
    expect(page.text()).not.toContain(prepared.intent.clientIntentRef)
    expect(page.find('[data-prepare-order]').exists()).toBe(false)
    expect(stored()).toHaveLength(where === '提交' ? 1 : 0)
    await click(page, 'reload-order')
    expect(api.get.mock.calls.some(([url]) => url.startsWith('/quotations/formal/'))).toBe(true)
    expect(page.find('[data-confirm-plan]').exists()).toBe(false)
    expect(page.find('[data-prepare-order]').exists()).toBe(true)
  })

  it.each(['先核实', '先开销售页', '写前重读期间核实'])('重登跨窗同单只查原号，原查 404 而草稿可读，%s', async timing => {
    api.send.mockRejectedValueOnce(Error('断线'))
    const sent = await previousSave()
    const early = timing === '先核实' ? undefined : salesPage()
    const previous = localStorage.getItem(salesScopeIndex)
    let completeRead: (() => void) | undefined
    if (early) {
      await openOrder(early)
      expect(early.text()).not.toContain(sent.commandKey)
      if (timing === '写前重读期间核实') {
        api.read.mockImplementationOnce(() => new Promise(resolve => { completeRead = () => resolve(draft) }))
        await saveOrder(early)
        expect(completeRead).toBeDefined()
      }
    }
    const quote = open()
    await flushPromises()
    expect(quote.text()).toContain(sent.commandKey)
    expect(api.original).toHaveBeenCalledWith(expect.objectContaining({ commandKey: sent.commandKey }))
    const sales = early ?? salesPage()
    if (!early) await openOrder(sales)
    else if (completeRead) completeRead() // 读单先返回，浏览器尚未投递存储事件。
    else if (localStorage.getItem(salesScopeIndex) !== previous)
      window.dispatchEvent(new StorageEvent('storage', { key: salesScopeIndex }))
    await flushPromises()
    if (!completeRead) await saveOrder(sales)
    expect(api.send).toHaveBeenCalledTimes(1)
    expect(sales.text()).toContain(sent.commandKey)
    expect(sales.get('textarea').element.matches(':disabled')).toBe(true)
    expect(sales.text()).not.toContain('当前无法读取此单')
    expect(sales.text()).toContain('结果待确认')
    expect(sales.text()).not.toContain('按原键重试')
    expect(JSON.stringify(localStorage)).not.toContain('仅留在编辑器内的备注')
    expect(api.original.mock.calls.every(([c]) => c.commandKey === sent.commandKey)).toBe(true)
  })

  it.each(['成功', '回滚'])('原保存迟到%s，重登核实后两个页面仍只按本周期的查询结束原号', async outcome => {
    let late!: (command: SalesDraftCommand) => void
    api.send.mockImplementationOnce(() => new Promise((resolve, reject) => {
      late = c => outcome === '成功'
        ? resolve({ ...sample.save, locator: { operation: c.operation, commandKey: c.commandKey } })
        : reject({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' }, headers: { 'cache-control': 'no-store' } } })
    }))
    const sent = await previousSave()
    const quote = open()
    await flushPromises()
    const sales = salesPage()
    await openOrder(sales)
    late(sent)
    await flushPromises()
    for (const page of [quote, sales]) {
      expect(page.text()).toContain(sent.commandKey)
      expect(page.text()).not.toContain('继续修改')
      expect(page.text()).not.toContain('按原键重试')
    }
    await sales.setProps({ canEdit: false })
    expect(sales.find('textarea').exists()).toBe(false)
    api.original.mockResolvedValueOnce({ ...sample.save, locator: { operation: sent.operation, commandKey: sent.commandKey } })
    await sales.findAll('button').find(b => b.text() === '查询原结果')!.trigger('click')
    await flushPromises()
    expect(sales.text()).not.toContain(sent.commandKey)
    expect(localStorage.getItem(salesScopeIndex)).toBeNull()
    expect(api.send).toHaveBeenCalledTimes(1)
  })

  it.each(['收到通知', '等待重读', '回滚迟到'])('独立页已证回滚与重登找回的同单未明并存，不得绕过原查：%s', async timing => {
    api.send.mockRejectedValueOnce(Error('断线'))
    const sent = await previousSave()
    const sales = salesPage()
    await openOrder(sales)
    const rollback = { response: { status: 503, data: { message: 'TECHNICAL_RETRY' }, headers: { 'cache-control': 'no-store' } } }
    let finish: (() => void) | undefined
    if (timing === '回滚迟到')
      api.send.mockImplementationOnce(() => new Promise((_, reject) => { finish = () => reject(rollback) }))
    else api.send.mockRejectedValueOnce(rollback)
    await saveOrder(sales)
    expect(api.send).toHaveBeenCalledTimes(2)
    if (timing === '等待重读') {
      api.read.mockImplementationOnce(() => new Promise(resolve => { finish = () => resolve(draft) }))
      await sales.findAll('button').find(b => b.text() === '按原键重试')!.trigger('click')
      await flushPromises()
      expect(finish).toBeDefined()
    }
    const quote = open()
    await flushPromises()
    expect(quote.text()).toContain(sent.commandKey)
    if (timing !== '等待重读') window.dispatchEvent(new StorageEvent('storage', { key: salesScopeIndex }))
    finish?.()
    await flushPromises()
    expect(api.send).toHaveBeenCalledTimes(2)
    expect(sales.text()).toContain(sent.commandKey)
    expect(sales.text()).not.toContain('按原键重试')
    await sales.findAll('button').find(b => b.text() === '继续修改')!.trigger('click')
    await flushPromises()
    expect(sales.get('textarea').element.matches(':disabled')).toBe(true)
    expect(sales.text()).toContain(sent.commandKey)
    expect(api.send).toHaveBeenCalledTimes(2)
  })

  it('新周期已证回滚只可改办，独立页不继承旧页的原文发送资格', async () => {
    api.send.mockRejectedValueOnce({ response: { status: 503, data: { message: 'TECHNICAL_RETRY' }, headers: { 'cache-control': 'no-store' } } })
    const sent = await previousSave()
    const quote = open()
    await flushPromises()
    const sales = salesPage()
    await openOrder(sales)
    expect(quote.text()).toContain(sent.commandKey)
    expect(sales.text()).toContain(sent.commandKey)
    expect(sales.text()).not.toContain('按原键重试')
    expect(api.original).not.toHaveBeenCalled()
    expect(api.send).toHaveBeenCalledTimes(1)
    await sales.findAll('button').find(b => b.text() === '继续修改')!.trigger('click')
    await flushPromises()
    await sales.get('textarea').setValue('新周期修改')
    await saveOrder(sales)
    expect(api.send).toHaveBeenCalledTimes(2)
    expect(api.send.mock.calls[1]![0].commandKey).not.toBe(sent.commandKey)
  })

  it('身份变化通知尚未送达时，旧报价页不得把原经办人关联到下一周期', async () => {
    api.send.mockRejectedValueOnce(Error('断线'))
    const sent = await previousSave()
    api.denied.add('erp-order:query')
    const quote = open()
    await flushPromises()
    expect(quote.text()).not.toContain(sent.commandKey)
    api.stamp = '另一经办人'
    localStorage.setItem(AUTH_EPOCH, '另一周期')
    api.denied.delete('erp-order:query')
    await flushPromises()
    const sales = salesPage()
    await flushPromises()
    expect(api.original).not.toHaveBeenCalled()
    expect(quote.text()).not.toContain(sent.commandKey)
    expect(sales.text()).not.toContain(sent.commandKey)
  })

  it.each(['tenantId', 'environmentId', 'actorId', 'impersonatorId'])('重登同名但 %s 不同，报价和独立销售页均不接手原号', async field => {
    api.send.mockRejectedValueOnce(Error('断线'))
    const sent = await previousSave()
    const quote = open({ ...head, recoveryScope: { ...head.recoveryScope!, [field]: crypto.randomUUID() } })
    await flushPromises()
    const sales = salesPage()
    await openOrder(sales)
    expect(quote.text()).not.toContain(sent.commandKey)
    expect(sales.text()).not.toContain(sent.commandKey)
    expect(sales.get('textarea').element.matches(':disabled')).toBe(false)
    expect(api.original).not.toHaveBeenCalled()
    expect(JSON.stringify(localStorage)).toContain(sent.commandKey)
    expect(api.send).toHaveBeenCalledTimes(1)
  })

  it('销售作废未回包，按原租户、环境、经办和委托找回，撤权再恢复不自动重发', async () => {
    const page = await preview()
    await page.get('[data-confirm-plan]').setValue(true)
    await click(page, 'create-order')
    await click(page, 'open-sales')
    let late!: (v: unknown) => void
    api.send.mockImplementationOnce(() => new Promise(resolve => { late = resolve }))
    await page.get('[data-discard-reason]').setValue('不应写入本机的作废说明')
    await page.get('[data-discard-reason]').element.closest('form')!.dispatchEvent(new Event('submit', { cancelable: true }))
    await flushPromises()
    const sent = api.send.mock.calls[0]![0]
    const result = { ...sample.cancel, targetVersion: sent.targetVersion,
      locator: { commandKey: sent.commandKey, operation: sent.operation } }
    api.stamp = '新周期'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    late(result)
    await flushPromises()
    expect(page.text()).not.toContain(sent.commandKey)
    expect(JSON.stringify(localStorage)).toContain(sent.commandKey)
    page.unmount()
    for (const field of ['tenantId', 'actorId', 'environmentId', 'impersonatorId']) {
      const other = open({ ...head, recoveryScope: { ...head.recoveryScope!, [field]: crypto.randomUUID() } })
      await flushPromises()
      expect(other.text()).not.toContain(sent.commandKey)
      expect(api.original).not.toHaveBeenCalled()
      other.unmount()
    }
    api.stamp = '甲重新登录'
    api.denied.add('erp-order:del')
    api.original.mockRejectedValueOnce(failure(404, 'ORDER_DRAFT_NOT_FOUND'))
    const again = open(head)
    await flushPromises()
    expect(api.original).toHaveBeenCalledWith(expect.objectContaining({ commandKey: sent.commandKey }))
    expect(JSON.stringify(localStorage)).not.toContain('不应写入本机')
    expect(again.text()).toContain(sent.commandKey)
    expect(again.text()).toContain('原操作：作废整单')
    expect(again.text()).not.toContain('保存结果待确认')
    expect(again.find('[data-discard]').exists()).toBe(false)
    api.original.mockResolvedValueOnce(result)
    await again.findAll('button').find(b => b.text() === '查询原结果')!.trigger('click')
    await flushPromises()
    expect(again.text()).toContain('已作废')
    expect(JSON.stringify(localStorage)).not.toContain(sent.commandKey)
    expect(api.send).toHaveBeenCalledTimes(1)
  })

  it('写前等控制时撤写仍能读，但不得继续预览；失读恢复须重新核对', async () => {
    const page = await prepare()
    await page.get('[data-sales-org]').setValue(plan.preview.salesOrganization)
    let finish!: (value: unknown) => void
    api.post.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    await click(page, 'preview-order')
    api.denied.add('erp-quotation:order-source.preview')
    finish({ data: current })
    await flushPromises()
    expect(writes('/order-source-preview')).toHaveLength(0)
    expect(page.text()).toContain(prepared.intent.clientIntentRef)
    api.denied.add('erp-quotation:order-source.read')
    await flushPromises()
    expect(page.find('[data-order-workflow]').exists()).toBe(false)
    api.denied.clear()
    await flushPromises()
    expect(page.find('[data-prepare-order]').exists()).toBe(false)
    await click(page, 'reload-order')
    expect(page.find('[data-prepare-order]').exists()).toBe(true)
  })
})
