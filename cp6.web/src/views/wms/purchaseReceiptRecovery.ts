import { identityStamp } from '@/auth/identity'
import { inboundRequestKey, matchInboundOriginal } from './inboundOriginalResult'

const storageSlot = 'cp6-wms-purchase-receipt-original'
type PurchasePhase = 'prepare' | 'post'
export type PurchaseIntent = { receiptId: string; permit: string; tag: string }
export type PurchaseRecovery = {
  stamp: string
  attempt: string
  intent: PurchaseIntent
  phase: PurchasePhase
  retry: boolean
}

function fields(value: unknown, names: string[]): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && !Array.isArray(value) &&
    names.every(name => Object.hasOwn(value, name) && (value as Record<string, unknown>)[name] != null)
}

function purchaseIntent(receiptId: unknown, permit: unknown, tag: unknown): PurchaseIntent | null {
  const id = inboundRequestKey(receiptId)
  const key = inboundRequestKey(permit)
  if (!id || !key || typeof tag !== 'string' ||
      !new RegExp(`^"GR1:${id}:[1-9][0-9]*:[a-f0-9]{64}"$`).test(tag)) return null
  return { receiptId: id, permit: key, tag }
}

export function readPurchaseGrant(selectedId: string, value: unknown): PurchaseIntent | null {
  if (!fields(value, ['id', 'grant', 'scopeTag']) || !fields(value.grant, ['id'])) return null
  const intent = purchaseIntent(value.id, value.grant.id, value.scopeTag)
  return intent?.receiptId === inboundRequestKey(selectedId) ? intent : null
}

export function matchPurchaseResult(intent: unknown, value: unknown) {
  if (!fields(intent, ['receiptId', 'permit', 'tag']) || !fields(value, ['receiptId', 'original'])) return null
  const expected = purchaseIntent(intent.receiptId, intent.permit, intent.tag)
  if (!expected || inboundRequestKey(value.receiptId) !== expected.receiptId) return null
  return matchInboundOriginal(expected.permit, value.original)
}

export function readPurchaseRecovery(): PurchaseRecovery | null {
  const raw = sessionStorage.getItem(storageSlot)
  if (!raw) return null
  let value: unknown
  try { value = JSON.parse(raw) } catch { /* 丢弃无法读取的存档。 */ }
  if (fields(value, ['stamp', 'attempt', 'intent', 'phase', 'retry']) &&
      value.stamp === identityStamp() && typeof value.attempt === 'string' && value.attempt &&
      (value.phase === 'prepare' || value.phase === 'post') && typeof value.retry === 'boolean' &&
      fields(value.intent, ['receiptId', 'permit', 'tag'])) {
    const intent = purchaseIntent(value.intent.receiptId, value.intent.permit, value.intent.tag)
    if (intent) return { stamp: value.stamp, attempt: value.attempt, phase: value.phase, retry: value.retry, intent }
  }
  sessionStorage.removeItem(storageSlot)
  return null
}

export function updatePurchaseRecovery(prior: PurchaseRecovery | null, next: PurchaseRecovery | null): boolean {
  const current = readPurchaseRecovery()
  const same = prior === null ? current === null : current !== null &&
    current.stamp === prior.stamp && current.attempt === prior.attempt &&
    current.phase === prior.phase && current.retry === prior.retry &&
    current.intent.receiptId === prior.intent.receiptId && current.intent.permit === prior.intent.permit &&
    current.intent.tag === prior.intent.tag
  if (!same || next && next.stamp !== identityStamp()) return false
  if (next) sessionStorage.setItem(storageSlot, JSON.stringify(next))
  else sessionStorage.removeItem(storageSlot)
  return true
}
