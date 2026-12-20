import { identityStamp } from '@/auth/identity'
import type { Measurement } from '@/api/fin/inventoryMeasurement'
import { field, sameRef, text, uuid } from './inventoryReceiptRecovery'

const key = 'cp6_inventory_measurement_v1'
const hash = (x: string) => /^[a-f0-9]{64}$/.test(x)
function sameUuid(x: unknown, y: unknown) { return !!uuid(x) && uuid(x) === uuid(y) }
function integer(x: unknown): x is number { return typeof x === 'number' && Number.isSafeInteger(x) && x > 0 }
function numberText(obj: unknown, name: string) { return /^-?(0|[1-9]\d*)(\.\d{1,18})?$/.test(text(obj, name)) }
function money(x: unknown) {
  return ['raw', 'roundedBefore', 'residue', 'final'].every(k => numberText(x, k)) && integer(field(x, 'rank'))
}
function equal(a: unknown, b: unknown): boolean {
  if (typeof a === 'string' && uuid(a)) return sameUuid(a, b)
  if (a === null || typeof a !== 'object') return a !== undefined && a === b && (typeof a !== 'number' || Number.isFinite(a))
  if (!b || typeof b !== 'object' || Array.isArray(a) !== Array.isArray(b)) return false
  const names = Object.keys(a)
  return names.length === Object.keys(b).length && names.every(k => Object.hasOwn(b, k) && equal(field(a, k), field(b, k)))
}
function validPlan(plan: unknown) {
  const uses = field(plan, 'uses'), lines = field(plan, 'lines'), after = field(plan, 'poolAfter')
  const version = field(plan, 'poolVersion')
  if (!integer(version) || !hash(text(plan, 'poolKey')) || !text(plan, 'item') || !text(plan, 'uom') ||
    !/^[A-Z]{3}$/.test(text(plan, 'currency')) || !numberText(plan, 'quantity') ||
    !['FIFO', 'STANDARD', 'SPECIFIC_IDENTIFICATION', 'MOVING_AVERAGE'].includes(text(plan, 'method')) ||
    !Array.isArray(uses) || !Array.isArray(lines)) return false
  if (['PENDING', 'BLOCKED'].includes(text(plan, 'state')))
    return !!text(plan, 'reason') && !uses.length && !lines.length && after === null
  if (!['APPLIED', 'PROVISIONAL'].includes(text(plan, 'state')) || field(after, 'revision') !== version + 1 ||
    !numberText(after, 'afterQty') || !numberText(after, 'afterUnroundedValue') ||
    !['total', 'variance', 'extra', 'grandTotal'].every(k => numberText(plan, k))) return false
  if (text(after, 'state') === 'EMPTY') {
    if (text(after, 'afterQty') !== '0' || text(after, 'afterUnroundedValue') !== '0' ||
      !['exactAverageNumerator', 'exactAverageDenominator', 'displayAverage18', 'discardedRemainderNumerator',
        'discardedRemainderDenominator'].every(k => field(after, k) === null)) return false
  } else if (text(after, 'state') !== 'ACTIVE' || !numberText(after, 'displayAverage18') ||
    !/^\d+$/.test(text(after, 'exactAverageNumerator')) || !/^[1-9]\d*$/.test(text(after, 'exactAverageDenominator'))) return false
  const layerIds = new Set(uses.map(u => uuid(text(u, 'layerId'))))
  return uses.length > 0 && uses.length === layerIds.size && lines.length > 0 && uses.every(u => {
    const ref = field(u, 'layerRef'), portion = field(u, 'sourcePortionRef')
    const temporary = field(u, 'provisional') === true && text(u, 'receiptId') === '00000000-0000-0000-0000-000000000000'
    return (temporary || !!uuid(text(u, 'receiptId')) && !!uuid(text(u, 'partId'))) &&
      sameUuid(text(u, 'layerId'), text(ref, 'id')) && sameRef(ref, ref, 'FIN-INV') &&
      sameRef(portion, portion, temporary ? 'MAIN-FINANCE' : 'FIN-INV') && integer(field(u, 'layerVersion')) &&
      ['beforeQty', 'takeQty', 'afterQty'].every(k => numberText(u, k)) && money(field(u, 'cost'))
  }) && lines.every(l => ['INVENTORY', 'VARIANCE', 'FREIGHT', 'TAX', 'OTHER'].includes(text(l, 'kind')) && money(field(l, 'amount')) &&
    uses.some(u => sameUuid(text(u, 'layerId'), text(l, 'layerId'))))
}

export function validMeasurement(p: unknown): p is Measurement {
  const req = field(p, 'request'), plan = field(p, 'plan'), proof = field(p, 'proof')
  if (!uuid(text(p, 'ledgerId')) || !uuid(text(p, 'workId')) || !validPlan(plan) ||
    !integer(field(p, 'sourceRevision')) || !hash(text(p, 'bindingDigest')) ||
    !Number.isFinite(Date.parse(text(p, 'occurredAt'))) || !Number.isFinite(Date.parse(text(p, 'knowledgeAt'))) ||
    !sameRef(proof, proof, 'MAIN-FINANCE') || !sameUuid(text(proof, 'id'), text(p, 'workId')) ||
    text(proof, 'version') !== String(field(p, 'sourceRevision'))) return false
  if (['PENDING', 'BLOCKED'].includes(text(plan, 'state'))) return req === null
  const binding = field(req, 'binding'), scope = field(binding, 'scope'), expected = field(req, 'expected')
  return sameUuid(text(req, 'ledgerId'), text(p, 'ledgerId')) && sameUuid(text(req, 'workId'), text(p, 'workId')) &&
    sameRef(proof, field(req, 'proof'), 'MAIN-FINANCE') && text(proof, 'digest') === text(expected, 'basisDigest') &&
    hash(text(expected, 'planDigest')) && field(expected, 'poolVersion') === field(plan, 'poolVersion') &&
    !!uuid(text(binding, 'commandId')) && text(binding, 'method') === 'POST' &&
    text(binding, 'route') === '/api/fin/inventory/v1/measurements' &&
    ['tenantKey', 'companyKey', 'ledgerKey', 'siteKey'].every(k => !!text(scope, k))
}
export function matchesMeasurement(p: unknown, reply: unknown) {
  const saved = field(reply, 'prepared'), result = field(reply, 'result'), receipt = field(reply, 'receipt')
  if (!validMeasurement(p) || !p.request || !validMeasurement(saved) || !equal(p, saved) ||
    text(reply, 'kind') !== 'TERMINAL') return false
  const ref = field(receipt, 'resultRef'), digest = text(result, 'resultDigest')
  return sameUuid(p.request.binding.commandId, text(receipt, 'commandId')) &&
    sameUuid(p.ledgerId, text(result, 'ledgerId')) && sameUuid(p.workId, text(result, 'workId')) &&
    sameUuid(text(receipt, 'uowId'), text(result, 'uowId')) && !!uuid(text(receipt, 'receiptId')) &&
    text(receipt, 'bindingDigest') === p.bindingDigest && text(receipt, 'resultDigest') === digest && hash(digest) &&
    text(ref, 'owner') === 'FIN-INV' && text(ref, 'version') === '1' && text(ref, 'digest') === digest &&
    sameUuid(text(ref, 'id'), text(result, 'effectId')) && sameRef(p.proof, field(result, 'proof'), 'MAIN-FINANCE') &&
    Number.isFinite(Date.parse(text(receipt, 'terminalAt'))) && text(receipt, 'terminalAt') === text(result, 'terminalAt') &&
    text(field(p.request, 'expected'), 'planDigest') === text(result, 'planDigest') &&
    validPlan(field(result, 'plan')) && equal(p.plan, field(result, 'plan'))
}

export interface PendingMeasurement { stamp: string; prepared: Measurement; retry: boolean }
export function rememberMeasurement(prepared: Measurement, retry: boolean) {
  const value = { stamp: identityStamp(), prepared, retry }
  sessionStorage.setItem(key, JSON.stringify(value))
  return value
}
export function forgetMeasurement() { sessionStorage.removeItem(key) }
export function restoreMeasurement(): PendingMeasurement | null {
  const raw = sessionStorage.getItem(key)
  if (!raw) return null
  const stored = JSON.parse(raw) as PendingMeasurement
  if (stored.stamp !== identityStamp()) { forgetMeasurement(); return null }
  if (!validMeasurement(stored.prepared) || !stored.prepared.request || typeof stored.retry !== 'boolean')
    throw new Error('RECOVERY_DAMAGED')
  return stored
}
