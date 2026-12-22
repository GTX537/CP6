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
// 业务数量最多 12 位、金额最多 18 位。按十进制原文对齐后比较，不经浮点数。
function units(value: string) {
  const [whole, fraction = ''] = value.split('.')
  return BigInt(whole + fraction.padEnd(18, '0'))
}
const qty = (x: unknown, k: string) => /^(0|[1-9]\d*)(\.\d{1,12})?$/.test(text(x, k))
const totals = ['total', 'variance', 'extra', 'grandTotal']
const emptyId = '00000000-0000-0000-0000-000000000000'
function rangesValid(ranges: unknown, take: bigint) {
  if (!Array.isArray(ranges) || !ranges.length) return false
  let end = 0n, total = 0n
  for (const r of ranges) {
    if (!qty(r, 'from') || !qty(r, 'to')) return false
    const start = units(text(r, 'from')), next = units(text(r, 'to'))
    if (start < end || start >= next) return false
    end = next
    total += next - start
  }
  return total === take
}
function validPool(after: unknown, pool: string, version: number) {
  if (text(after, 'poolId') !== pool || !hash(text(after, 'rowVersion')) ||
    field(after, 'previousRevision') !== version || !integer(field(after, 'revision')) ||
    field(after, 'revision') !== version + 1 || !qty(after, 'beforeQty') || !qty(after, 'afterQty') ||
    !/^-?(0|[1-9]\d*)(\.\d{1,12})?$/.test(text(after, 'deltaQty')) ||
    !['beforeUnroundedValue', 'deltaUnroundedValue', 'afterUnroundedValue'].every(k => numberText(after, k))) return false
  for (const suffix of ['Qty', 'UnroundedValue']) {
    const before = units(text(after, 'before' + suffix)), delta = units(text(after, 'delta' + suffix))
    const remaining = units(text(after, 'after' + suffix))
    if (delta > 0n || remaining < 0n || before + delta !== remaining) return false
  }
  if (text(after, 'state') === 'EMPTY') {
    return text(after, 'afterQty') === '0' && text(after, 'afterUnroundedValue') === '0' &&
      ['exactAverageNumerator', 'exactAverageDenominator', 'displayAverage18', 'discardedRemainderNumerator',
        'discardedRemainderDenominator'].every(k => field(after, k) === null)
  }
  return text(after, 'state') === 'ACTIVE' && units(text(after, 'afterQty')) > 0n &&
    /^(0|[1-9]\d*)\.\d{18}$/.test(text(after, 'displayAverage18')) &&
    /^(0|[1-9]\d*)$/.test(text(after, 'exactAverageNumerator')) &&
    /^-?(0|[1-9]\d*)$/.test(text(after, 'discardedRemainderNumerator')) &&
    ['exactAverageDenominator', 'discardedRemainderDenominator'].every(k => /^[1-9]\d*$/.test(text(after, k)))
}
function validPlan(plan: unknown) {
  const uses = field(plan, 'uses'), lines = field(plan, 'lines'), after = field(plan, 'poolAfter')
  const version = field(plan, 'poolVersion'), state = text(plan, 'state')
  if (!integer(version) || !hash(text(plan, 'poolKey')) || !text(plan, 'item') || !text(plan, 'uom') ||
    !/^[A-Z]{3}$/.test(text(plan, 'currency')) || !qty(plan, 'quantity') || units(text(plan, 'quantity')) <= 0n ||
    !['FIFO', 'STANDARD', 'SPECIFIC_IDENTIFICATION', 'MOVING_AVERAGE'].includes(text(plan, 'method')) ||
    !Array.isArray(uses) || !Array.isArray(lines)) return false
  if (state === 'PENDING' || state === 'BLOCKED')
    return (state === 'PENDING' ? text(plan, 'reason') === 'PENDING_MISSING_LAYERS' :
      ['MISSING_LAYERS', 'FUTURE_LAYER'].includes(text(plan, 'reason'))) &&
      !uses.length && !lines.length && after === null && totals.every(k => field(plan, k) === null)
  if (!['APPLIED', 'PROVISIONAL'].includes(state) || field(plan, 'reason') !== null ||
    !validPool(after, text(plan, 'poolKey'), version) || !totals.every(k => numberText(plan, k)) ||
    !uses.length || !lines.length || uses.some(u => field(u, 'provisional') === true) !== (state === 'PROVISIONAL')) return false
  const ids = new Set<string>()
  let total = 0n, fromPool = 0n
  for (const u of uses) {
    const ref = field(u, 'layerRef'), portion = field(u, 'sourcePortionRef'), id = uuid(text(u, 'layerId'))
    const temporary = field(u, 'provisional') === true && text(u, 'receiptId') === emptyId
    if (!id || ids.has(id) || typeof field(u, 'provisional') !== 'boolean' ||
      (temporary ? text(u, 'partId') !== emptyId : !uuid(text(u, 'receiptId')) || !uuid(text(u, 'partId'))) ||
      !sameUuid(id, text(ref, 'id')) || !sameRef(ref, ref, 'FIN-INV') ||
      !sameRef(portion, portion, temporary ? 'MAIN-FINANCE' : 'FIN-INV') || !integer(field(u, 'layerVersion')) ||
      !['beforeQty', 'takeQty', 'afterQty'].every(k => qty(u, k)) || !money(field(u, 'cost'))) return false
    const take = units(text(u, 'takeQty'))
    if (take <= 0n || units(text(u, 'beforeQty')) !== take + units(text(u, 'afterQty')) ||
      !rangesValid(field(u, 'ranges'), take)) return false
    ids.add(id)
    total += take
    if (!temporary) fromPool += take
  }
  if (total !== units(text(plan, 'quantity')) || fromPool !== -units(text(after, 'deltaQty'))) return false
  const seen = new Set<string>()
  for (const line of lines) {
    const id = uuid(text(line, 'layerId')), kind = text(line, 'kind')
    if (!ids.has(id) || !['INVENTORY', 'VARIANCE', 'FREIGHT', 'TAX', 'OTHER'].includes(kind) ||
      !money(field(line, 'amount')) || seen.has(kind + id)) return false
    seen.add(kind + id)
  }
  return [...ids].every(id => seen.has('INVENTORY' + id) &&
    seen.has('VARIANCE' + id) === (text(plan, 'method') === 'STANDARD')) &&
    units(text(plan, 'total')) + units(text(plan, 'variance')) + units(text(plan, 'extra')) === units(text(plan, 'grandTotal'))
}

function approved(value: unknown) {
  return !!text(value, 'id') && !!text(value, 'version') && text(value, 'decision') === 'APPROVED' &&
    Number.isFinite(Date.parse(text(value, 'approvedAt')))
}
function validOrigins(p: unknown, plan: unknown) {
  const origins = field(p, 'origins'), uses = field(plan, 'uses')
  if (!Array.isArray(origins) || !origins.length || !Array.isArray(uses)) return false
  const byId = new Map<string, unknown>()
  for (const o of origins) {
    const ref = field(o, 'layerRef'), portion = field(o, 'sourcePortionRef'), id = uuid(text(ref, 'id'))
    if (!id || byId.has(id) || !uuid(text(o, 'receiptId')) || !uuid(text(o, 'partId')) ||
      !sameRef(ref, ref, 'FIN-INV') || !sameRef(portion, portion, 'FIN-INV') ||
      text(portion, 'id').toLowerCase() !== 'portion/' + uuid(text(o, 'partId'))) return false
    // 原版终态没有单列份额版本，继续按原消耗核对。待证必须保存快照。
    if (text(plan, 'state') === 'PENDING' || field(o, 'layerVersion') !== undefined || field(o, 'used') !== undefined) {
      const used = field(o, 'used')
      if (!integer(field(o, 'layerVersion')) || !Array.isArray(used) ||
        !used.every(r => qty(r, 'from') && qty(r, 'to') && units(text(r, 'from')) < units(text(r, 'to')))) return false
    }
    byId.set(id, o)
  }
  return uses.every(u => {
    if (text(u, 'receiptId') === emptyId) {
      const approval = field(field(p, 'advance'), 'approval')
      return sameUuid(text(u, 'layerId'), text(p, 'workId')) && approved(approval) &&
        text(field(u, 'sourcePortionRef'), 'id') === text(approval, 'id') &&
        text(field(u, 'sourcePortionRef'), 'version') === text(approval, 'version')
    }
    const o = byId.get(uuid(text(u, 'layerId')))
    return sameUuid(text(o, 'receiptId'), text(u, 'receiptId')) && sameUuid(text(o, 'partId'), text(u, 'partId')) &&
      (field(o, 'layerVersion') === undefined || field(o, 'layerVersion') === field(u, 'layerVersion')) &&
      ['layerRef', 'sourcePortionRef'].every(k => sameRef(field(o, k), field(u, k), 'FIN-INV'))
  })
}

function validBasis(p: unknown, plan: unknown) {
  const standard = field(p, 'standard'), advance = field(p, 'advance'), charges = field(p, 'charges')
  const dated = (x: unknown, k: string) => Number.isFinite(Date.parse(text(x, k)))
  function validCost(basis: unknown) {
    const cost = field(basis, 'cost')
    return approved(field(basis, 'approval')) && !!text(cost, 'id') && !!text(cost, 'version') &&
      text(cost, 'approval') === 'APPROVED' && text(cost, 'unit') === text(plan, 'uom') &&
      text(cost, 'currency') === text(plan, 'currency') && numberText(cost, 'unitValue') &&
      units(text(cost, 'unitValue')) > 0n
  }
  if (!approved(field(p, 'policy')) || !Array.isArray(charges) || new Set(charges.map(c => text(c, 'kind'))).size !== charges.length ||
    (advance !== null && (!validCost(advance) || !qty(advance, 'maxQuantity') || !numberText(advance, 'maxAmount') ||
      !dated(advance, 'expiresAt') || !dated(advance, 'trueUpDueAt') || !text(advance, 'correctionOwner')))) return false
  if (text(plan, 'method') === 'STANDARD'
    ? !validCost(standard) || !approved(field(standard, 'variancePolicy')) ||
      !dated(standard, 'effectiveFrom') || !dated(standard, 'effectiveTo')
    : standard !== null) return false
  const uses = field(plan, 'uses'), lines = field(plan, 'lines')
  if (!Array.isArray(uses) || !Array.isArray(lines)) return false
  const feeLines = lines.filter(l => !['INVENTORY', 'VARIANCE'].includes(text(l, 'kind')))
  if (feeLines.length !== uses.length * charges.length) return false
  return charges.every(c => {
    const fx = field(c, 'fx'), ref = field(c, 'fxRef'), amount = field(c, 'amount')
    const weights = field(c, 'weights'), scale = field(amount, 'scale')
    if (!['FREIGHT', 'TAX', 'OTHER'].includes(text(c, 'kind')) || !numberText(amount, 'amount') ||
      feeLines.filter(l => text(l, 'kind') === text(c, 'kind')).length !== uses.length ||
      !/^[A-Z]{3}$/.test(text(amount, 'currency')) || typeof scale !== 'number' || !Number.isInteger(scale) || scale < 0 || scale > 8 ||
      !['QUANTITY', 'VALUE', 'EXPLICIT'].includes(text(c, 'basis')) || !Array.isArray(weights) ||
      !weights.every(w => !!uuid(text(w, 'layerId')) && numberText(w, 'weight'))) return false
    if (text(amount, 'currency') === text(plan, 'currency')) return fx === null && ref === null
    return sameRef(ref, ref, 'TREASURY-FX') && text(fx, 'id') === text(ref, 'id') &&
      ['numerator', 'denominator'].every(k => /^[1-9][0-9]*$/.test(text(fx, k))) &&
      dated(fx, 'validFrom') && dated(fx, 'expiresAt') && text(fx, 'qualification') === 'QUALIFIED' &&
      text(fx, 'version') === text(ref, 'version') && text(fx, 'fromCurrency') === text(amount, 'currency') &&
      text(fx, 'toCurrency') === text(plan, 'currency')
  })
}

export function validMeasurement(p: unknown): p is Measurement {
  const plan = field(p, 'plan'), proof = field(p, 'proof'), registration = field(p, 'registration')
  if (!uuid(text(p, 'ledgerId')) || !uuid(text(p, 'workId')) || !validPlan(plan) || !validOrigins(p, plan) || !validBasis(p, plan) ||
    !integer(field(p, 'sourceRevision')) || !hash(text(p, 'bindingDigest')) ||
    !Number.isFinite(Date.parse(text(p, 'occurredAt'))) || !Number.isFinite(Date.parse(text(p, 'knowledgeAt'))) ||
    !sameRef(proof, proof, 'MAIN-FINANCE') || !sameUuid(text(proof, 'id'), text(p, 'workId')) ||
    text(proof, 'version') !== String(field(p, 'sourceRevision'))) return false
  const waiting = text(plan, 'state') === 'PENDING'
  if (waiting ? field(p, 'request') !== null : registration != null) return false
  const req = waiting ? registration : field(p, 'request')
  if (text(plan, 'state') === 'BLOCKED') return req === null
  const binding = field(req, 'binding'), scope = field(binding, 'scope'), expected = field(req, 'expected')
  const prior = field(expected, 'pendingCommandId')
  return sameUuid(text(req, 'ledgerId'), text(p, 'ledgerId')) && sameUuid(text(req, 'workId'), text(p, 'workId')) &&
    sameRef(proof, field(req, 'proof'), 'MAIN-FINANCE') && text(proof, 'digest') === text(expected, 'basisDigest') &&
    ['planDigest', 'poolDigest', 'layers'].every(k => hash(text(expected, k))) &&
    field(expected, 'poolVersion') === field(plan, 'poolVersion') && integer(field(expected, 'writerEpoch')) &&
    !!text(expected, 'periodVersion') && (prior == null || !waiting && !!uuid(prior)) &&
    !!uuid(text(binding, 'principal')) && hash(text(binding, 'bodyDigest')) && text(binding, 'createdAt') === text(p, 'knowledgeAt') &&
    !!uuid(text(binding, 'commandId')) && text(binding, 'method') === 'POST' &&
    text(binding, 'route') === '/api/fin/inventory/v1/measurements' &&
    !!uuid(text(scope, 'tenantKey')) && ['companyKey', 'ledgerKey', 'siteKey'].every(k => !!text(scope, k))
}

export function matchesWaiting(p: unknown, reply: unknown) {
  const saved = field(reply, 'prepared'), check = field(reply, 'checkpoint'), current = field(reply, 'current')
  if (!validMeasurement(p) || !p.registration || !validMeasurement(saved) || !equal(p, saved) ||
    text(reply, 'kind') !== 'PENDING' || text(check, 'state') !== 'PENDING' || field(reply, 'result') !== undefined ||
    !sameUuid(p.registration.binding.commandId, text(check, 'commandId')) || !uuid(text(check, 'uowId')) ||
    field(check, 'sourceRevision') !== p.sourceRevision || !sameRef(p.proof, field(check, 'proof'), 'MAIN-FINANCE') ||
    p.bindingDigest !== text(check, 'bindingDigest') || !hash(text(check, 'originsDigest')) ||
    text(check, 'planDigest') !== text(field(p.registration, 'expected'), 'planDigest')) return false
  if (current === undefined) return true
  const status = text(current, 'status'), completed = field(current, 'completedCommandId')
  return integer(field(current, 'currentRevision')) && (['APPLIED', 'PROVISIONAL'].includes(status)
    ? !!uuid(completed) && !sameUuid(completed, p.registration.binding.commandId)
    : ['PENDING', 'CORRECTION_PENDING'].includes(status) && completed === null)
}

export function matchesMeasurement(p: unknown, reply: unknown) {
  const saved = field(reply, 'prepared'), result = field(reply, 'result'), receipt = field(reply, 'receipt')
  if (!validMeasurement(p) || !p.request || !validMeasurement(saved) || !equal(p, saved) ||
    text(reply, 'kind') !== 'TERMINAL') return false
  const ref = field(receipt, 'resultRef'), digest = text(result, 'resultDigest')
  const current = field(reply, 'current')
  if (current !== undefined && (!integer(field(current, 'currentRevision')) || !integer(field(current, 'poolRevision')) ||
    !['CURRENT', 'CORRECTION_PENDING'].includes(text(current, 'status')))) return false
  return hash(text(result, 'stableEffectKey')) && sameUuid(p.request.binding.commandId, text(receipt, 'commandId')) &&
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
  if (!validMeasurement(stored.prepared) || !(stored.prepared.request ?? stored.prepared.registration) || typeof stored.retry !== 'boolean')
    throw new Error('RECOVERY_DAMAGED')
  return stored
}
