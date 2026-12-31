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
  if (head > 0n && btoa(binary).replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '') === match[2]) return String(head + 1n)
}

export interface Pending extends SalesDraftCommand {
  sent: true
  status: 'UNKNOWN'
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
    !['locator', 'receiptId', 'targetId', 'targetVersion', 'outcome', 'scope', 'canOpen', 'completedAt', 'replayed', 'noEffectProven'].every(field => present(result, field)))
    return false
  const receipt = result as SalesDraftReceipt
  if (!['operation', 'commandKey'].every(field => present(receipt.locator, field)) ||
    !isSalesDraftId(receipt.receiptId) || !isSalesDraftId(receipt.targetId) || typeof receipt.canOpen !== 'boolean')
    return false
  return receipt.locator.operation === command.operation && isSalesDraftId(receipt.locator.commandKey) &&
    receipt.locator.commandKey === command.commandKey &&
    typeof receipt.completedAt === 'string' && Number.isFinite(Date.parse(receipt.completedAt)) &&
    typeof receipt.replayed === 'boolean' && receipt.noEffectProven === false && receipt.finalityEvidence == null &&
    (!command.quoted || receipt.canOpen === (command.operation !== 'ORD_DRAFT_CANCEL')) &&
    receipt.targetVersion === command.targetVersion && receipt.outcome === 'COMMITTED' && receipt.scope === 'ENTITY_APPLY' &&
    (command.targetId === null || receipt.targetId.toLowerCase() === command.targetId.toLowerCase())
}

const prefix = (stamp: string) => 'cp6.sales.original.v2/' + encodeURIComponent(stamp) + '/'
const address = (c: Pending) => prefix(c.stamp) + (c.targetId?.toLowerCase() ?? 'new') + '/' + c.operation
export const salesLock = (stamp: string, id: string | null) => prefix(stamp) + (id?.toLowerCase() ?? 'new')
function readAll(stamp: string) {
  const items: Pending[] = []
  // 旧页签未决原件只迁入本人的恢复区。迁移后不沿用旧页签的发送资格。
  const legacy = sessionStorage.getItem(storageKey)
  if (legacy) {
    const previous = JSON.parse(legacy)
    if (previous.stamp === stamp && validCommand(previous)) {
      const migrated: Pending = { ...previous, stamp, sent: true, status: 'UNKNOWN', retryConfirmed: false }
      const slot = address(migrated)
      if (!localStorage.getItem(slot)) localStorage.setItem(slot, JSON.stringify(migrated))
      if (localStorage.getItem(slot) === JSON.stringify(migrated)) sessionStorage.removeItem(storageKey)
    }
  }
  for (let i = 0; i < localStorage.length; i++) {
    const slot = localStorage.key(i)
    if (!slot?.startsWith(prefix(stamp))) continue
    const item: Pending = JSON.parse(localStorage.getItem(slot)!)
    if (!validCommand(item) || item.stamp !== stamp || item.status !== 'UNKNOWN' || item.sent !== true ||
        typeof item.retryConfirmed !== 'boolean' || address(item) !== slot) throw Error('STORAGE_UNAVAILABLE')
    items.push(item)
  }
  return items
}

export const useSalesOrderDraftStore = defineStore('sales-order-draft', () => {
  const stamp = ref('')
  const generation = ref(0)
  const retryKey = ref('')
  const view = shallowRef<SalesDraftView>()
  const draft = shallowRef<SalesDraftBody>()
  const preview = shallowRef<SalesDraftPreview>()
  const pending = shallowRef<Pending>()
  const records = shallowRef<Pending[]>([])
  const storageFailed = ref(false)

  function reload(target = view.value?.orderId) {
    try {
      records.value = readAll(stamp.value)
      pending.value = records.value.find(r => r.targetId?.toLowerCase() === target?.toLowerCase())
      storageFailed.value = false
    } catch {
      storageFailed.value = true
    }
  }
  function stored(c: Pending) {
    return c.stamp === stamp.value && localStorage.getItem(address(c)) === JSON.stringify(c)
  }
  function clearPending(c: Pending) {
    if (!stored(c)) return false
    localStorage.removeItem(address(c))
    reload()
    return true
  }
  function invalidateEditing() {
    generation.value++
    retryKey.value = ''
    preview.value = undefined
  }
  function replace(next?: SalesDraftView) {
    invalidateEditing()
    view.value = next
    draft.value = next?.draft ?? next?.effective ?? undefined
    reload()
  }
  function revise(next: SalesDraftBody) {
    invalidateEditing()
    draft.value = next
  }
  function syncIdentity() {
    let next = ''
    try { next = identityStamp() } catch { storageFailed.value = true }
    if (stamp.value === next && next) return
    stamp.value = next
    records.value = []
    pending.value = undefined
    replace()
    if (!next) storageFailed.value = true
  }
  syncIdentity()
  function persist(item: Pending) {
    localStorage.setItem(address(item), JSON.stringify(item))
    if (!stored(item)) throw Error('STORAGE_UNAVAILABLE')
    records.value = [...records.value.filter(c => address(c) !== address(item)), item]
    pending.value = item
    return item
  }
  function stage(command: SalesDraftCommand): Pending {
    const next: Pending = { ...command, stamp: stamp.value, sent: true, status: 'UNKNOWN', retryConfirmed: false }
    if (!stamp.value || !validCommand(next)) throw Error('ORDER_DRAFT_INVALID')
    reload(command.targetId ?? undefined)
    if (storageFailed.value || pending.value) throw Error('STORAGE_UNAVAILABLE')
    return persist(next)
  }
  function setRetry(c: Pending, confirmed: boolean) {
    if (!stored(c) || !confirmed && retryKey.value !== c.commandKey) return
    const saved = persist({ ...c, retryConfirmed: confirmed })
    retryKey.value = confirmed ? c.commandKey : ''
    return saved
  }
  return { stamp, generation, view, draft, preview, pending, records, storageFailed, retryKey, reload, stored,
    replace, revise, invalidateEditing, syncIdentity, stage, setRetry, clearPending }
})
