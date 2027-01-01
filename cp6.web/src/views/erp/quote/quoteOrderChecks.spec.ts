import { orderFailure } from '@/stores/quoteOrders'
import { describe, expect, it } from 'vitest'
import sample from './quoteOrderSample.json'
import { matchesOrder, validOrderIntent, validQuoteDraft, type OrderCommand, type OrderReply, type OrderIntent } from './quoteOrderChecks'

const { prepared, plan, head, created, current } = sample
const command = {
  root: head.quoteId, version: head.versionNo, action: created.action, key: created.commandKey,
  identityStamp: '当前原人', sent: true, status: 'UNKNOWN', controlTag: current.controlTag, intentTag: prepared.intent.eTag,
  body: { orderIntentId: prepared.intent.orderIntentId, planId: plan.preview.planId },
  intent: prepared.intent, preview: plan.preview, fact: current.fact, seal: head.versionDigest,
} as unknown as OrderCommand
const reply = created as unknown as OrderReply
function leaves(v: unknown, path: string[] = []): string[][] {
  if (v == null) return []
  if (typeof v !== 'object') return [path]
  return Object.entries(v).flatMap(([k, field]) => leaves(field, [...path, k]))
}
function breakField<T>(original: T, path: string[], replacement?: unknown) {
  const item = structuredClone(original)
  const parent = path.slice(0, -1).reduce<object>((o, k) => Reflect.get(o, k), item as object)
  if (replacement === undefined) Reflect.deleteProperty(parent, path.at(-1)!)
  else Reflect.set(parent, path.at(-1)!, replacement)
  return item
}

describe('服务端序列化的订单、销售草稿和分配', () => {
  it('核对每个必需叶子，不能把原件与回包同缺看成相等', () => {
    expect(matchesOrder(command, reply)).toBe(true)
    expect(validQuoteDraft(sample.draft, reply.order!)).toBe(true)
    for (const path of leaves(reply)) {
      expect(matchesOrder(command, breakField(reply, path)), path.join('.')).toBe(false)
    }
    for (const path of leaves(command.preview)) {
      expect(matchesOrder(breakField(command, ['preview', ...path]), reply), path.join('.')).toBe(false)
    }
    for (const name of ['unitPrice', 'requestedQuantity', 'net', 'tax', 'gross', 'roundingAdjustment', 'lineId']) {
      const missing = breakField(command, ['preview', 'lines', '0', name])
      const result = breakField(reply, ['order', 'source', 'lines', '0', 'allocation', name])
      expect(matchesOrder(missing, result), name).toBe(false)
    }
  })
  it('按 UUID 值匹配，拒绝错误来源、非有限数、错误强标签和旧计划', () => {
    expect(matchesOrder({ ...command, key: command.key.toUpperCase() }, reply)).toBe(true)
    expect(matchesOrder(command, breakField(reply, ['intent', 'orderIntentId'], prepared.intent.orderIntentId.toUpperCase()))).toBe(true)
    expect(matchesOrder(command, breakField(reply, ['order', 'planId'], crypto.randomUUID()))).toBe(false)
    expect(matchesOrder(command, breakField(reply, ['order', 'allocationSetRevision'], NaN))).toBe(false)
    expect(matchesOrder({ ...command, intentTag: 'W/' + command.intentTag }, reply)).toBe(false)
    expect(matchesOrder({ ...command, controlTag: command.controlTag.replace(head.quoteId, crypto.randomUUID()) }, reply)).toBe(false)
    for (const field of ['customer', 'currencyPolicy', 'taxPolicy']) {
      for (const val of [undefined, '', null, 'Main.Other']) {
        expect(matchesOrder(command, breakField(reply, ['order', 'source', field, 'owner'], val))).toBe(false)
      }
    }
    expect(validOrderIntent(breakField(prepared.intent as OrderIntent, ['eTag'], prepared.intent.eTag.replace(prepared.intent.orderIntentId, crypto.randomUUID())))).toBe(false)
    expect(validQuoteDraft(breakField(sample.draft, ['draft', 'lines', '0', 'sourceLine', 'owner'], 'Main.Other'), reply.order!)).toBe(false)
    expect(validQuoteDraft(breakField(sample.draft, ['draft', 'lines', '0', 'quantity', 'value'], '900'), reply.order!)).toBe(false)
  })
})

describe('按原编号核对后再决定下一步', () => {
  it('只有同号确证回滚才能续办，先前未明、普通忙碌和错号都只查', () => {
    const failure = (code: string, key = command.key) => ({ response: { status: 503,
      headers: { 'cache-control': 'no-store' }, data: { code, commandKey: key, noEffectProven: true } } })
    const denied = failure('QUOTE_SALES_CREATION_UNPROVEN')
    expect(orderFailure(denied, command, false).resolution).toBe('RETRY')
    expect(orderFailure(denied, command, true).resolution).toBe('KEEP')
    expect(orderFailure(failure('TECHNICAL_RETRY', crypto.randomUUID()), command, false).resolution).toBe('KEEP')
    expect(orderFailure(failure('LOCK_BUSY'), command, false).resolution).toBe('KEEP')
  })
  it.each([
    [400, 'QUOTE_COMMAND_INVALID', false, 'REFUSED'],
    [409, 'COMMAND_KEY_REUSED', true, 'KEEP'],
    [409, 'LOCK_BUSY', false, 'KEEP'],
    [409, 'QUOTE_ORDER_CREATED_BY_OTHER', false, 'REFUSED'],
    [412, 'QUOTE_PREVIEW_ALLOCATION_CHANGED', true, 'REFUSED'],
    [412, 'CUSTOMER_EVIDENCE_CHANGED', true, 'REFUSED'],
    [412, 'QUOTE_MAPPING_RENEWAL_EXPIRED', true, 'REFUSED'],
    [412, 'QUOTE_EXPIRED', true, 'REFUSED'],
    [422, 'QUOTE_ALLOCATION_EXCEEDED', true, 'REFUSED'],
    [428, 'PRECONDITION_REQUIRED', false, 'REFUSED'],
    [503, 'TECHNICAL_RETRY', true, 'RETRY'],
    [503, 'TECHNICAL_RETRY', false, 'KEEP'],
    [503, 'OPERATIONS_OUTCOME_UNKNOWN', false, 'KEEP'],
    [404, 'RESOURCE_NOT_FOUND', true, 'KEEP'],
    [403, 'OBJECT_FORBIDDEN', false, 'KEEP'],
    [0, 'NETWORK', false, 'KEEP'],
  ] as const)('首次和已有未决时 %s %s %s', (status, code, proven, resolution) => {
    const reply = { response: { status, headers: { 'cache-control': 'no-store' }, data: { code,
      ...(proven ? { commandKey: command.key, noEffectProven: true } : {}) } } }
    const error = status ? reply : new Error('断线')
    expect(orderFailure(error, command, false).resolution).toBe(resolution)
    expect(orderFailure(error, command, true).resolution).toBe('KEEP')
    reply.response.headers['cache-control'] = 'public'
    expect(orderFailure(reply, command, false).resolution).toBe('KEEP')
  })
})
