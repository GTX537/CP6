import { defineStore } from 'pinia'
import { ref, shallowRef } from 'vue'
import { identityStamp } from '@/auth/identity'
import type { SalesDraftBody, SalesDraftCommand, SalesDraftPreview, SalesDraftReceipt, SalesDraftView } from '@/api/erp/salesOrderDraft'

const storageKey = 'cp6-sales-order-draft-operation-v1'
const operations = new Set(['ORD_DRAFT_CREATE', 'ORD_DRAFT_SAVE', 'ORD_DRAFT_CANCEL', 'ORD_DRAFT_IMPORT_CONFIRM'])
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const revision = /^[1-9][0-9]*$/
const orderTag = /^"ORD1:([^:]+):([A-Za-z0-9_-]{11})"$/
export const isSalesDraftId = (value: unknown): value is string =>
  typeof value === 'string' && uuid.test(value) && value !== '00000000-0000-0000-0000-000000000000'

export function nextSalesDraftRevision(etag: unknown, orderId: unknown): string | undefined {
  if (typeof etag !== 'string' || !isSalesDraftId(orderId)) return
  const match = orderTag.exec(etag)
  if (!match || match[1] !== orderId.toLowerCase() || !match[2]) return

  // ORD1 携带草稿头的 8 字节大端行版本。放弃编辑后头版本可以高于有效版。
  const binary = atob(match[2].replaceAll('-', '+').replaceAll('_', '/') + '=')
  const bytes = Uint8Array.from(binary, char => char.charCodeAt(0))
  const head = new DataView(bytes.buffer).getBigInt64(0)
  if (head > 0n) return String(head + 1n)
}

interface Pending extends SalesDraftCommand {
  stamp: string
  retryConfirmed: boolean
}

function present(object: unknown, field: string): boolean {
  if (!object || typeof object !== 'object' || !Object.hasOwn(object, field)) return false
  const value = (object as Record<string, unknown>)[field]
  return value !== undefined && value !== null && value !== '' && (typeof value !== 'number' || Number.isFinite(value))
}

function validCommand(value: unknown): value is SalesDraftCommand {
  if (!['operation', 'commandKey', 'targetVersion', 'body'].every(field => present(value, field))) return false
  const command = value as SalesDraftCommand
  return operations.has(command.operation) && isSalesDraftId(command.commandKey) &&
    typeof command.targetVersion === 'string' && revision.test(command.targetVersion)
    && typeof command.body === 'string' && Object.hasOwn(command, 'targetId') && Object.hasOwn(command, 'etag')
    && (command.operation === 'ORD_DRAFT_CREATE'
      ? command.targetId === null && command.etag === null && command.targetVersion === '1'
      : nextSalesDraftRevision(command.etag, command.targetId) === command.targetVersion)
}

export function matchesSalesDraftReceipt(command: unknown, result: unknown): result is SalesDraftReceipt {
  if (!validCommand(command) ||
    !['locator', 'receiptId', 'targetId', 'targetVersion', 'outcome', 'scope', 'canOpen'].every(field => present(result, field)))
    return false
  const receipt = result as SalesDraftReceipt
  if (!['operation', 'commandKey'].every(field => present(receipt.locator, field)) ||
    !isSalesDraftId(receipt.receiptId) || !isSalesDraftId(receipt.targetId) || typeof receipt.canOpen !== 'boolean')
    return false
  return receipt.locator.operation === command.operation && isSalesDraftId(receipt.locator.commandKey) &&
    receipt.locator.commandKey === command.commandKey &&
    receipt.targetVersion === command.targetVersion && receipt.outcome === 'COMMITTED' && receipt.scope === 'ENTITY_APPLY' &&
    (command.targetId === null || receipt.targetId.toLowerCase() === command.targetId.toLowerCase())
}

function restored(stamp: string): Pending | undefined {
  const raw = sessionStorage.getItem(storageKey)
  if (!raw) return
  try {
    const candidate = JSON.parse(raw) as Pending
    if (validCommand(candidate) && present(candidate, 'stamp') && candidate.stamp === stamp &&
      Object.hasOwn(candidate, 'retryConfirmed') && typeof candidate.retryConfirmed === 'boolean') return candidate
  } catch { /* 损坏的记录无法用于恢复。 */ }
  if (sessionStorage.getItem(storageKey) === raw) sessionStorage.removeItem(storageKey)
}

export const useSalesOrderDraftStore = defineStore('sales-order-draft', () => {
  const stamp = ref(identityStamp())
  const generation = ref(0)
  const view = shallowRef<SalesDraftView>()
  const draft = shallowRef<SalesDraftBody>()
  const preview = shallowRef<SalesDraftPreview>()
  const pending = shallowRef(restored(stamp.value))

  function clearPending(expected: Pending) {
    if (pending.value !== expected || stamp.value !== expected.stamp) return false
    if (sessionStorage.getItem(storageKey) !== JSON.stringify(expected)) return false
    sessionStorage.removeItem(storageKey)
    pending.value = undefined
    return true
  }

  function invalidateEditing() {
    generation.value++
    if (pending.value?.retryConfirmed) clearPending(pending.value)
    preview.value = undefined
  }

  function replace(next?: SalesDraftView) {
    invalidateEditing()
    view.value = next
    draft.value = next?.draft ?? next?.effective ?? undefined
  }

  function revise(next: SalesDraftBody) {
    invalidateEditing()
    draft.value = next
  }

  function syncIdentity() {
    const next = identityStamp()
    if (stamp.value === next) return
    stamp.value = next
    pending.value = restored(next)
    replace()
  }

  function stage(command: SalesDraftCommand): Pending {
    const next = { ...command, stamp: stamp.value, retryConfirmed: false }
    if (!validCommand(next)) throw new Error('ORDER_DRAFT_INVALID')
    sessionStorage.setItem(storageKey, JSON.stringify(next))
    pending.value = next
    return next
  }

  function setRetry(expected: Pending, confirmed: boolean) {
    if (pending.value !== expected || sessionStorage.getItem(storageKey) !== JSON.stringify(expected)) return
    const next = { ...expected, retryConfirmed: confirmed }
    sessionStorage.setItem(storageKey, JSON.stringify(next))
    pending.value = next
    return next
  }

  return { stamp, generation, view, draft, preview, pending, replace, revise, invalidateEditing, syncIdentity, stage, setRetry, clearPending }
})
