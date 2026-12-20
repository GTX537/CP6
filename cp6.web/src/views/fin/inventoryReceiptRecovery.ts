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

export function matchWaiting(prep: unknown, reply: unknown) {
  const work = field(reply, 'work'), epoch = field(work, 'writerEpoch')
  return text(reply, 'kind') === 'PENDING' && validIntent(prep) && prep.operation === 'INV-C01' &&
    uuid(text(work, 'originalCommandId')) === uuid(prep.request!.binding.commandId) &&
    text(work, 'kind') === prep.operation && !!uuid(text(work, 'workId')) && !!text(work, 'checkpoint') &&
    typeof epoch === 'number' && Number.isSafeInteger(epoch) && epoch > 0 && text(work, 'state') === 'WAITING_DEPENDENCY'
}

function sameFields(a: unknown, b: unknown, names: string[]) {
  return names.every(name => !!text(a, name) && text(a, name) === text(b, name))
}
function sameMoney(a: unknown, b: unknown) {
  const scale = field(a, 'scale')
  return typeof scale === 'number' && Number.isSafeInteger(scale) && scale >= 0 && scale <= 8 &&
    scale === field(b, 'scale') && sameFields(a, b, ['amount', 'currency'])
}
export function matchHistory(p: InventoryPreparation) {
  const h = p.history
  if (!h) return true
  const original = { ...p, operation: h.operation, request: h.request, bindingDigest: h.bindingDigest,
    ownershipSnapshotRef: h.ownershipSnapshotRef }
  if (!validIntent(original) || !sameId(text(p.portion, 'portionId'), p.partId)) return false
  const portion = h.request.portion
  if (!Number.isFinite(Date.parse(text(h.request.binding, 'createdAt'))) ||
      !sameRef(p.portion.sourceFactRef, portion.sourceFactRef, 'WMS-STOCK-01') ||
      !sameFields(p.portion.sourceQuantity, portion.sourceQuantity, ['value', 'uom']) ||
      !sameFields(p.portion.baseQuantity, portion.baseQuantity, ['value', 'uom']) ||
      !sameFields(p.portion.conversion?.ratio, portion.conversion?.ratio, ['numerator', 'denominator']) ||
      !text(h.request.ownership, 'assetRecognitionState')) return false
  if (h.operation === 'INV-C01') {
    return !p.effectId && !h.grniCandidate && (matchWaiting(original, h.outcome) || matchOriginal(original, h.outcome))
  }
  if (!uuid(p.effectId) || p.operation || p.request || !matchOriginal(original, h.outcome)) return false
  const { result, receipt } = h.outcome
  const candidate = h.grniCandidate
  const lines = result?.lines
  if (!Array.isArray(lines) || lines.length !== 1 || !candidate) return false
  const line = lines[0], layer = field(line, 'layerRef')
  if (!line || text(h.request.ownership, 'assetRecognitionState') !== 'RECOGNIZED' ||
      !text(h.request.ownership, 'legalOwner') || text(h.request.ownership, 'riskOfLoss') !== 'BUYER') return false
  return sameId(p.effectId, text(result, 'effectId')) && sameId(p.effectId, text(candidate, 'effectId')) &&
    sameId(p.partId, text(line, 'lineKey')) && sameFields(field(line, 'quantity'), portion.baseQuantity, ['value', 'uom']) &&
    sameId(text(receipt, 'uowId'), text(result, 'uowId')) && sameId(text(result, 'uowId'), text(candidate, 'uowId')) &&
    text(candidate, 'kind') === 'GRNI_CANDIDATE' && text(layer, 'owner') === owner && text(layer, 'version') === '1' &&
    /^[a-f0-9]{64}$/.test(text(layer, 'digest')) && !!uuid(text(layer, 'id')) && sameId(text(layer, 'id'), text(candidate, 'layerId')) &&
    sameRef(p.sourceFactRef, field(candidate, 'sourceRef'), owner) && sameRef(p.portionRef, field(candidate, 'portionRef'), owner) &&
    !!text(line, 'rawAmount') && text(line, 'rawAmount') === text(h.request.sourceAmount, 'amount') &&
    !!text(line.unitValue, 'amount') && sameFields(line.unitValue, line.roundedAmount, ['currency']) &&
    sameFields(h.request.sourceAmount, line.roundedAmount, ['currency']) && sameMoney(line.roundedAmount, candidate.amount)
}

// 终态只记定位信息。重进必须从当前授权的服务重新取得历史原件。
const locatorSlot = 'cp6_inventory_effect_locator_v1'
export function locateEffect(prep: InventoryPreparation, effectId: string) {
  const { ledgerId, receiptId, partId } = prep
  sessionStorage.setItem(locatorSlot, JSON.stringify({ stamp: identityStamp(), ledgerId, receiptId, partId, effectId }))
}
export function forgetLocator() { sessionStorage.removeItem(locatorSlot) }
export function readLocator() {
  const raw = sessionStorage.getItem(locatorSlot)
  if (!raw) return
  const value: unknown = JSON.parse(raw)
  if (field(value, 'stamp') !== identityStamp()) { forgetLocator(); return }
  const [ledgerId, receiptId, partId, effectId] = ['ledgerId', 'receiptId', 'partId', 'effectId'].map(k => uuid(text(value, k)))
  if (ledgerId && receiptId && partId && effectId) return { ledgerId, receiptId, partId, effectId }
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
  const value = { prepared: { ...prepared, history: undefined }, retry, waiting, stamp: identityStamp() }
  sessionStorage.setItem(slot, JSON.stringify(value))
  return value
}
export function forget() { sessionStorage.removeItem(slot) }
