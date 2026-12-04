import { shallowRef } from 'vue'
import { identityStamp, SHEET_PRICE_RECOVERY_PREFIX } from '@/auth/identity'
import type { PriceBatchBody, PriceBatchReceipt, PriceScope } from '@/api/erp/sheetPricePreflight'
import { exactPriceFields } from './sheetPriceObservation'

export interface PriceBatchAttempt {
  stamp: string
  scope: PriceScope
  baseDate: string
  key: string
  body: PriceBatchBody
  phase: 'PENDING' | 'ROLLED_BACK'
}

const scopeFields = ['tenantId', 'legalEntityKey', 'baseCd', 'importDiv'] as const
const bodyFields = ['previewId', 'previewDigest', 'selectionDigest', 'reason'] as const
const revision = shallowRef(0)
const hasScope = (scope: PriceScope) => exactPriceFields(scope, scope, scopeFields)
const validRows = (rows: unknown): rows is string[] => Array.isArray(rows) && rows.length > 0 &&
  rows.every(row => typeof row === 'string' && (/^L:[1-9]\d*$/.test(row) || /^M:[0-9a-f-]{36}$/.test(row))) &&
  new Set(rows).size === rows.length

function slot(scope: PriceScope, baseDate: string, stamp: string) {
  return SHEET_PRICE_RECOVERY_PREFIX + JSON.stringify([stamp, scope.tenantId, scope.legalEntityKey, scope.baseCd, scope.importDiv, baseDate])
}

function parse(raw: string | null): PriceBatchAttempt | undefined {
  try {
    const attempt = JSON.parse(raw ?? 'null') as PriceBatchAttempt | null
    if (attempt && exactPriceFields(attempt, attempt, ['stamp', 'key', 'baseDate', 'phase']) &&
      (attempt.phase === 'PENDING' || attempt.phase === 'ROLLED_BACK') && hasScope(attempt.scope) &&
      exactPriceFields(attempt.body, attempt.body, bodyFields) && validRows(attempt.body.selectedRowIds)) return attempt
  } catch { /* 无法核实的会话记录不能用于业务重放。 */ }
}

export function storedPriceAttempts(stamp = identityStamp()) {
  void revision.value
  return Object.keys(sessionStorage).filter(key => key.startsWith(SHEET_PRICE_RECOVERY_PREFIX))
    .flatMap(key => {
      const attempt = parse(sessionStorage.getItem(key))
      return attempt?.stamp === stamp && key === slot(attempt.scope, attempt.baseDate, stamp) ? [attempt] : []
    })
}

export function currentPriceAttempt(scope: PriceScope, date: string, stamp = identityStamp()) {
  void revision.value
  const attempt = parse(sessionStorage.getItem(slot(scope, date, stamp)))
  return attempt?.stamp === stamp && attempt.baseDate === date && exactPriceFields(attempt.scope, scope, scopeFields) ? attempt : undefined
}

export function beginPriceAttempt(attempt: PriceBatchAttempt) {
  if (attempt.stamp !== identityStamp() || currentPriceAttempt(attempt.scope, attempt.baseDate, attempt.stamp)) return false
  sessionStorage.setItem(slot(attempt.scope, attempt.baseDate, attempt.stamp), JSON.stringify(attempt))
  revision.value++
  return true
}

export function samePriceAttempt(expected: PriceBatchAttempt, latest: PriceBatchAttempt | undefined) {
  return !!latest && exactPriceFields(expected, latest, ['stamp', 'key', 'baseDate', 'phase']) &&
    exactPriceFields(expected.scope, latest.scope, scopeFields) && exactPriceFields(expected.body, latest.body, bodyFields) &&
    validRows(expected.body.selectedRowIds) && validRows(latest.body.selectedRowIds) &&
    expected.body.selectedRowIds.length === latest.body.selectedRowIds.length &&
    expected.body.selectedRowIds.every((row, index) => row === latest.body.selectedRowIds[index])
}

export function updatePriceAttempt(attempt: PriceBatchAttempt, phase?: PriceBatchAttempt['phase']) {
  if (attempt.stamp !== identityStamp() || !samePriceAttempt(attempt, currentPriceAttempt(attempt.scope, attempt.baseDate, attempt.stamp))) return
  const key = slot(attempt.scope, attempt.baseDate, attempt.stamp)
  if (phase) sessionStorage.setItem(key, JSON.stringify({ ...attempt, phase }))
  else sessionStorage.removeItem(key)
  revision.value++
}

export function priceReceiptMatches(attempt: PriceBatchAttempt, receipt: PriceBatchReceipt | undefined) {
  if (!receipt || !Object.hasOwn(attempt, 'body') || !Object.hasOwn(attempt, 'scope') || !Object.hasOwn(receipt, 'scope') ||
    typeof attempt.key !== 'string' || typeof receipt.commandKey !== 'string' || !exactPriceFields(attempt, attempt, ['key']) ||
    !exactPriceFields(receipt, receipt, ['commandKey', 'receiptDigest', 'decidedAt', 'state']) ||
    attempt.key.toLowerCase() !== receipt.commandKey.toLowerCase() || !exactPriceFields(attempt.scope, receipt.scope, scopeFields) ||
    !exactPriceFields(attempt.body, receipt, ['previewId', 'previewDigest', 'selectionDigest']) ||
    !validRows(attempt.body.selectedRowIds) || !Object.hasOwn(receipt, 'rows') || !Array.isArray(receipt.rows)) return false
  const actual = receipt.rows.map(row => row?.rowKey)
  if (!validRows(actual) || !receipt.rows.every(row => exactPriceFields(row, row, ['rowKey', 'outcome'])) ||
    actual.length !== attempt.body.selectedRowIds.length ||
    !attempt.body.selectedRowIds.every(row => actual.includes(row))) return false
  if (receipt.state === 'REJECTED') return exactPriceFields(receipt, receipt, ['errorCode']) &&
    receipt.rows.every(row => row.outcome === 'STALE' && Object.hasOwn(row, 'version') && row.version === null)
  return receipt.state === 'COMMITTED' && receipt.rows.every(row => ['CREATE', 'REPLACE', 'NO_CHANGE'].includes(row.outcome) &&
    exactPriceFields(row.version, row.version, ['priceId', 'versionNo', 'contentDigest']))
}

export async function priceSelectionDigest(previewId: string, previewDigest: string, selectedRowIds: string[]) {
  const body = JSON.stringify({ domain: 'ERPPRICE_SELECTION', payload: { previewDigest, previewId, selectedRowIds }, schemaVersion: 'X1-R2-1' })
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(body))
  return Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join('')
}
