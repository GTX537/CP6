import { identityStamp } from '@/auth/identity'
import type { InventoryPreparation } from '@/api/fin/inventoryReceipt'

const slot = 'cp6_inventory_receipt_v1'
const owner = 'FIN-INV'
export interface Recovery { stamp: string; prepared: InventoryPreparation; retry: boolean; waiting?: boolean }
export function field(value: unknown, key: string): unknown {
  return value && typeof value === 'object' && Object.hasOwn(value, key)
    ? (value as Record<string, unknown>)[key] : undefined
}
export function text(value: unknown, key: string) {
  const x = field(value, key)
  return typeof x === 'string' && x.trim().length ? x : ''
}
export function uuid(raw: unknown) {
  return typeof raw === 'string' && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(raw) &&
    !/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(raw) ? raw.toLowerCase() : ''
}
function sameId(a: unknown, b: unknown) {
  return typeof a === 'string' && typeof b === 'string' && a.trim() !== '' && (uuid(a) || a) === (uuid(b) || b)
}
function sameDigest(a: unknown, b: unknown) {
  return typeof a === 'string' && /^[a-f0-9]{64}$/.test(a) && a === b
}
export function sameRef(a: unknown, b: unknown, expected: string) {
  return !!expected && text(a, 'owner') === expected && text(b, 'owner') === expected &&
    sameId(text(a, 'id'), text(b, 'id')) && sameId(text(a, 'version'), text(b, 'version')) &&
    sameDigest(text(a, 'digest'), text(b, 'digest'))
}
export function validIntent(prep: unknown): prep is InventoryPreparation {
  const body = field(prep, 'request')
  const binding = field(body, 'binding')
  const scope = field(binding, 'scope')
  const op = text(prep, 'operation')
  return (op === 'INV-C01' || op === 'INV-C02') &&
    text(binding, 'route') === '/api/fin/inventory/v1/' + (op === 'INV-C01' ? 'valuation-sources' : 'receipt-valuations') &&
    ['tenantKey', 'companyKey', 'ledgerKey', 'siteKey'].every(k => !!text(scope, k)) &&
    ['partId', 'receiptId', 'ledgerId', 'movementId', 'stockRoot'].every(k => !!uuid(text(prep, k))) &&
    !!uuid(text(binding, 'commandId')) && /^[a-f0-9]{64}$/.test(text(prep, 'bindingDigest')) &&
    sameId(text(field(body, 'portion'), 'portionId'), text(prep, 'partId'))
}
export function matchReceipt(prep: unknown, receipt: unknown) {
  if (!validIntent(prep)) return false
  return sameId(prep.request!.binding.commandId, text(receipt, 'commandId')) &&
    sameDigest(prep.bindingDigest, text(receipt, 'bindingDigest')) &&
    !!uuid(text(receipt, 'receiptId')) && !!uuid(text(receipt, 'uowId')) &&
    Number.isFinite(Date.parse(text(receipt, 'terminalAt'))) && /^[a-f0-9]{64}$/.test(text(receipt, 'resultDigest'))
}
export function matchOriginal(prep: unknown, response: unknown) {
  const receipt = field(response, 'receipt')
  const result = field(response, 'result')
  if (!validIntent(prep) || text(response, 'kind') !== 'TERMINAL' || !matchReceipt(prep, receipt) ||
    !sameDigest(text(receipt, 'resultDigest'), text(result, 'resultDigest'))) return false
  if (prep.operation === 'INV-C01') {
    return ['sourceFactRef', 'ownershipSnapshotRef', 'portionRef'].every(k =>
      sameRef(field(receipt, k), field(result, k), owner) && sameRef(field(prep, k), field(result, k), owner)) &&
      sameId(prep.partId, text(field(result, 'portionBalance'), 'portionId'))
  }
  const ref = field(receipt, 'resultRef')
  return text(ref, 'owner') === owner && text(ref, 'version') === '1' && sameId(text(ref, 'id'), text(result, 'resultId')) &&
    sameRef(prep.sourceFactRef, field(prep.request, 'sourceFactRef'), owner) &&
    sameDigest(text(ref, 'digest'), text(result, 'resultDigest')) && sameId(prep.partId, text(result, 'portionKey')) &&
    !!uuid(text(result, 'effectId')) && text(result, 'effectKind') === 'RECEIPT_VALUE' &&
    sameDigest(text(field(prep.request, 'basis'), 'basisDigest'), text(result, 'basisDigest'))
}

export function readRecovery(): Recovery | null {
  const raw = sessionStorage.getItem(slot)
  if (!raw) return null
  let value: Recovery
  try { value = JSON.parse(raw) as Recovery } catch { throw new Error('RECOVERY_DAMAGED') }
  if (value?.stamp !== identityStamp()) { sessionStorage.removeItem(slot); return null }
  if (!validIntent(value.prepared) || typeof value.retry !== 'boolean') throw new Error('RECOVERY_DAMAGED')
  return value
}
export function remember(prepared: InventoryPreparation, retry: boolean, waiting = false) {
  const value = { prepared, retry, waiting, stamp: identityStamp() }
  sessionStorage.setItem(slot, JSON.stringify(value))
  return value
}
export function forget() { sessionStorage.removeItem(slot) }
