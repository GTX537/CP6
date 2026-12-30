import type { IqcDisposition, IqcRef, IqcTask } from '@/api/wms/iqcPurchase'
import { iqcId, sameIqcId } from './iqcPurchaseRecovery'

export type Decision = NonNullable<IqcDisposition['lastDecision']>
export interface StockReceipt {
  taskId: string
  messageId: string
  decisionId: string
  partId: string
  rootId: string
  state: string
  applicationId: string | null
  sequence: string
  currentQuantity: string | null
  noncurrentQuantity: string | null
  physicalDelta: string
  semanticDigest: string
  decisionRef: IqcRef
  currentHold: string | null
  noncurrentHold: string | null
}

function present(value: unknown, keys: string[]): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && !Array.isArray(value) &&
    keys.every(name => Object.hasOwn(value, name) && typeof Reflect.get(value, name) === 'string' && Reflect.get(value, name).trim())
}

function digest(value: unknown) {
  return typeof value === 'string' && /^[0-9a-f]{64}$/.test(value)
}

function reference(value: unknown): value is IqcRef {
  return present(value, ['id', 'owner', 'version', 'digest']) && value.owner === 'QA-IQC' &&
    !!iqcId(value.id) && digest(value.digest)
}

function ticks(value: unknown) {
  if (typeof value !== 'string' || !/^(0|[1-9]\d{0,12})(\.\d{1,8})?$/.test(value)) return null
  const [whole, fraction = ''] = value.split('.')
  return BigInt(whole + fraction.padEnd(8, '0'))
}

// 每对数量的合计都能精确表示。只有两项明确为 null 才表示不能换算，其他非法输入仍拒绝。
function quantityPair(current: unknown, past: unknown) {
  if (current === null && past === null) return null
  const onHand = ticks(current), noncurrent = ticks(past)
  if (onHand === null || noncurrent === null) return undefined
  return { onHand, noncurrent }
}

export function validStockIntent(task: IqcTask, decision: Decision) {
  return present(task, ['id', 'partId', 'stockRoot', 'quantity']) && !!iqcId(task.id) && !!iqcId(task.partId) &&
    !!iqcId(task.stockRoot) && (ticks(task.quantity) ?? 0n) > 0n &&
    present(decision, ['stockKey', 'semanticDigest']) && !!iqcId(decision.stockKey) && digest(decision.semanticDigest) &&
    Object.hasOwn(decision, 'reference') && reference(decision.reference) && Object.hasOwn(decision, 'sequence') &&
    Number.isSafeInteger(decision.sequence) && decision.sequence > 0 && decision.reference.version === String(decision.sequence)
}

export function matchesStockReceipt(task: IqcTask, decision: Decision, result: unknown): result is StockReceipt {
  if (!validStockIntent(task, decision) ||
    !present(result, ['taskId', 'partId', 'rootId', 'messageId', 'decisionId', 'sequence', 'state', 'physicalDelta', 'semanticDigest']) ||
    !['decisionRef', 'applicationId', 'currentQuantity', 'noncurrentQuantity', 'currentHold', 'noncurrentHold']
      .every(name => Object.hasOwn(result, name)) ||
    !sameIqcId(task.id, result.taskId) || !sameIqcId(task.partId, result.partId) || !sameIqcId(task.stockRoot, result.rootId) ||
    !sameIqcId(decision.stockKey, result.messageId) || !sameIqcId(decision.reference.id, result.decisionId) ||
    result.sequence !== decision.reference.version || result.semanticDigest !== decision.semanticDigest ||
    !reference(result.decisionRef) || !sameIqcId(result.decisionRef.id, decision.reference.id) ||
    result.decisionRef.digest !== decision.reference.digest || result.decisionRef.version !== result.sequence ||
    result.physicalDelta !== '0.00000000') return false
  if (result.state === 'RECEIVED' || result.state === 'PENDING_SOURCE' || result.state === 'GAP' || result.state === 'SUPERSEDED')
    return result.applicationId === null && result.currentQuantity === null && result.noncurrentQuantity === null &&
      result.currentHold === null && result.noncurrentHold === null
  if (!sameIqcId(result.applicationId, decision.stockKey)) return false
  const total = ticks(task.quantity)!
  const amount = quantityPair(result.currentQuantity, result.noncurrentQuantity)
  const hold = quantityPair(result.currentHold, result.noncurrentHold)
  if (amount === undefined || hold === undefined) return false
  if (amount === null)
    return result.state === 'APPLIED_WITH_NONCURRENT_SUBJECTS' &&
      (hold === null || hold.onHand + hold.noncurrent < total)
  if (amount.onHand + amount.noncurrent !== total ||
    result.state !== (amount.noncurrent === 0n ? 'APPLIED' : 'APPLIED_WITH_NONCURRENT_SUBJECTS')) return false
  if (hold === null) return amount.onHand > 0n && amount.noncurrent > 0n
  return hold.onHand <= amount.onHand && hold.noncurrent <= amount.noncurrent
}
