import { defineStore } from 'pinia'
import { computed, ref, shallowRef } from 'vue'
import { AUTH_EPOCH, identityStamp } from '@/auth/identity'
import type { SalesDraftBody, SalesDraftCommand, SalesDraftLocator, SalesDraftPreview, SalesDraftReceipt,
  SalesDraftTarget, SalesDraftView } from '@/api/erp/salesOrderDraft'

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

export interface Pending extends SalesDraftTarget {
  sent: true
  status: 'UNKNOWN'
  owner: string
  quoteId?: string
  retryConfirmed: boolean
}

function present(object: unknown, field: string): boolean {
  if (!object || typeof object !== 'object' || !Object.hasOwn(object, field)) return false
  const value = (object as Record<string, unknown>)[field]
  return value !== undefined && value !== null && value !== '' && (typeof value !== 'number' || Number.isFinite(value))
}

function validTarget(value: unknown): value is SalesDraftTarget {
  if (!['operation', 'commandKey', 'targetVersion'].every(field => present(value, field))) return false
  const command = value as SalesDraftTarget
  return operations.has(command.operation) && isSalesDraftId(command.commandKey) &&
    typeof command.targetVersion === 'string' && revision.test(command.targetVersion)
    && Object.hasOwn(command, 'targetId') && Object.hasOwn(command, 'etag')
    && (command.quoted === undefined || typeof command.quoted === 'boolean')
    && (command.operation === 'ORD_DRAFT_CREATE'
      ? command.targetId === null && command.etag === null && command.targetVersion === '1'
      : nextSalesDraftRevision(command.etag, command.targetId) === command.targetVersion)
}

export function matchesSalesLocator(command: SalesDraftLocator, result: unknown): result is SalesDraftReceipt {
  if (!present(command, 'operation') || !operations.has(command.operation) ||
    !present(command, 'commandKey') || !isSalesDraftId(command.commandKey) ||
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
    typeof receipt.targetVersion === 'string' && revision.test(receipt.targetVersion) &&
    receipt.outcome === 'COMMITTED' && receipt.scope === 'ENTITY_APPLY'
}
export function matchesSalesDraftReceipt(command: unknown, result: unknown): result is SalesDraftReceipt {
  return validTarget(command) && matchesSalesLocator(command, result) &&
    (!command.quoted || result.canOpen === (command.operation !== 'ORD_DRAFT_CANCEL')) &&
    result.targetVersion === command.targetVersion &&
    (command.targetId === null || result.targetId.toLowerCase() === command.targetId.toLowerCase())
}

export const salesPrefix = (owner: string) => 'cp6.sales.original.v3/' + encodeURIComponent(owner) + '/'
export const salesLock = (owner: string, id: string | null) => salesPrefix(owner) + (id?.toLowerCase() ?? 'new')
const address = (c: Pending) => salesLock(c.owner, c.targetId) + '/' + c.operation
function sessionOwner() {
  const epoch = localStorage.getItem(AUTH_EPOCH)
  return epoch ? 'session/' + epoch : ''
}
// 只关联当前界面周期与正式报价已核实的主体，独立销售页不能据此恢复旧正文或重试资格。
export const salesScopeIndex = 'cp6.sales.active.v3'
function readableScopes(owner: string) {
  const session = sessionOwner()
  if (!session) return [owner]
  if (owner !== session) return [owner, session]
  const link = JSON.parse(localStorage.getItem(salesScopeIndex) ?? 'null')
  return link?.session === session && typeof link.owner === 'string' ? [owner, link.owner] : [owner]
}

// 查回只需定位器及核对目标。备注、作废原因、整单内容与会话戳均不写进恢复记录。
function record(command: SalesDraftTarget, owner: string, quoteId?: string, retryConfirmed = false): Pending {
  const { operation, commandKey, targetId, targetVersion, etag, quoted } = command
  return { operation, commandKey, targetId, targetVersion, etag, quoted, owner, quoteId,
    sent: true, status: 'UNKNOWN', retryConfirmed }
}

function readAll(stamp: string, owner: string, owners: string[]) {
  const items: Pending[] = []
  const oldPrefix = 'cp6.sales.original.v2/' + encodeURIComponent(stamp) + '/'
  function migrate(storage: Storage, key: string) {
    const raw = storage.getItem(key)
    if (!raw) return
    const old = JSON.parse(raw)
    if (old.stamp !== stamp) return
    const confirmed = old.retryConfirmed
    if (typeof confirmed !== 'boolean' || !present(old, 'body') || typeof old.body !== 'string' ||
        !validTarget(old)) throw Error('STORAGE_UNAVAILABLE')
    const next = record(old, owner, undefined, confirmed)
    const slot = address(next), saved = JSON.stringify(next)
    if (!localStorage.getItem(slot)) localStorage.setItem(slot, saved)
    if (localStorage.getItem(slot) !== saved) throw Error('STORAGE_UNAVAILABLE')
    if (storage.getItem(key) === raw) storage.removeItem(key)
  }
  migrate(sessionStorage, storageKey)
  for (const key of Object.keys(localStorage)) if (key.startsWith(oldPrefix)) migrate(localStorage, key)
  for (const slot of Object.keys(localStorage)) {
    if (!owners.some(scope => slot.startsWith(salesPrefix(scope)))) continue
    const item: Pending = JSON.parse(localStorage.getItem(slot)!)
    if (!validTarget(item) || !owners.includes(item.owner) || item.status !== 'UNKNOWN' || item.sent !== true ||
        item.quoteId != null && !isSalesDraftId(item.quoteId) ||
        typeof item.retryConfirmed !== 'boolean' || address(item) !== slot) throw Error('STORAGE_UNAVAILABLE')
    items.push(item)
  }
  return items
}

export const useSalesOrderDraftStore = defineStore('sales-order-draft', () => {
  const stamp = ref(''), owner = ref('')
  const scopes = ref<string[]>([])
  const generation = ref(0)
  const retryCommand = shallowRef<SalesDraftCommand>()
  const retryKey = computed(() => retryCommand.value?.commandKey ?? '')
  const view = shallowRef<SalesDraftView>()
  const draft = shallowRef<SalesDraftBody>()
  const preview = shallowRef<SalesDraftPreview>()
  const pending = shallowRef<Pending>()
  const records = shallowRef<Pending[]>([])
  const storageFailed = ref(false)

  function shareOwner(scope: string) {
    const session = sessionOwner()
    if (!session || scope === session) return
    if (!stamp.value || stamp.value !== identityStamp() || scope !== owner.value) throw Error('STORAGE_UNAVAILABLE')
    const link = JSON.stringify({ session, owner: scope })
    if (localStorage.getItem(salesScopeIndex) !== link) localStorage.setItem(salesScopeIndex, link)
  }
  function reload(target = view.value?.orderId) {
    try {
      if (!owner.value || !stamp.value || stamp.value !== identityStamp()) throw Error('STORAGE_UNAVAILABLE')
      scopes.value = readableScopes(owner.value)
      records.value = readAll(stamp.value, owner.value, scopes.value)
      // 独立页的已证回滚与报价页找回的同单未明可能并存，不能按存储枚举顺序决定可否重试。
      const sameOrder = records.value.filter(r => r.targetId?.toLowerCase() === target?.toLowerCase())
      pending.value = sameOrder.find(r => !r.retryConfirmed) ?? sameOrder[0]
      if (!pending.value?.retryConfirmed || pending.value.commandKey !== retryKey.value) retryCommand.value = undefined
      storageFailed.value = false
    } catch {
      storageFailed.value = true
    }
  }
  function stored(c: Pending) {
    return stamp.value === identityStamp() && readableScopes(owner.value).includes(c.owner) &&
      localStorage.getItem(address(c)) === JSON.stringify(c)
  }
  function clearPending(c: Pending) {
    if (!stored(c)) return false
    localStorage.removeItem(address(c))
    if (retryKey.value === c.commandKey) retryCommand.value = undefined
    reload()
    if (!storageFailed.value && !records.value.some(r => r.owner === c.owner)) {
      const link = JSON.parse(localStorage.getItem(salesScopeIndex) ?? 'null')
      if (link?.session === sessionOwner() && link.owner === c.owner) localStorage.removeItem(salesScopeIndex)
    }
    return true
  }
  function invalidateEditing() {
    generation.value++
    retryCommand.value = undefined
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
  function syncIdentity(verifiedOwner?: string) {
    let next = '', scope = ''
    try {
      next = identityStamp()
      // 独立入口没有服务器主体时，仅在同一登录周期内自动查回，绝不由显示名推测身份。
      scope = verifiedOwner ?? (next === stamp.value && owner.value || sessionOwner())
    } catch { storageFailed.value = true }
    if (stamp.value === next && owner.value === scope && next && scope) {
      // 同一 Pinia 重挂时，面板关闭期间可能已由另一窗口查清或新增原号。
      reload()
    } else {
      stamp.value = next
      owner.value = scope
      scopes.value = []
      records.value = []
      pending.value = undefined
      replace()
    }
    // 重登后原查可能一直未明。先让其他窗口看到同单约束，不能等下一次写入。
    if (verifiedOwner && !storageFailed.value && records.value.some(c => c.owner === verifiedOwner)) {
      try { shareOwner(verifiedOwner) }
      catch { storageFailed.value = true }
    }
  }
  syncIdentity()
  function persist(item: Pending) {
    shareOwner(item.owner)
    localStorage.setItem(address(item), JSON.stringify(item))
    if (!stored(item)) throw Error('STORAGE_UNAVAILABLE')
    records.value = [...records.value.filter(c => address(c) !== address(item)), item]
    pending.value = item
    return item
  }
  function stage(command: SalesDraftCommand, quoteId?: string): Pending {
    if (!validTarget(command) || !command.body) throw Error('ORDER_DRAFT_INVALID')
    reload(command.targetId ?? undefined)
    if (storageFailed.value || pending.value) throw Error('STORAGE_UNAVAILABLE')
    return persist(record(command, owner.value, quoteId))
  }
  function beginRetry(c: Pending) {
    reload(c.targetId ?? undefined)
    if (storageFailed.value || !stored(c) || !c.retryConfirmed || retryKey.value !== c.commandKey || !retryCommand.value ||
        JSON.stringify(record(retryCommand.value, owner.value, c.quoteId, true)) !== JSON.stringify(c)) return
    retryCommand.value = undefined
    return persist({ ...c, retryConfirmed: false })
  }
  function confirmRetry(c: Pending, sent: SalesDraftCommand) {
    if (!stored(c) || JSON.stringify(record(sent, owner.value, c.quoteId)) !== JSON.stringify(c)) return
    persist({ ...c, retryConfirmed: true })
    reload(c.targetId ?? undefined)
    if (!storageFailed.value && pending.value?.retryConfirmed && pending.value.commandKey === c.commandKey)
      retryCommand.value = sent
  }
  return { stamp, owner, scopes, generation, view, draft, preview, pending, records, storageFailed, retryKey, retryCommand,
    reload, stored, replace, revise, invalidateEditing, syncIdentity, stage, beginRetry, confirmRetry, clearPending }
})
