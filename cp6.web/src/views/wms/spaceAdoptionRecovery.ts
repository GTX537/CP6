import { masterUuid } from '@/types/wms/warehouseOwner'
import { frozenDigest, parseSaved, same, validPending, type Pending, type SavedAdoption } from './spaceAdoption'

export const storageMessage = '无法安全读写浏览器存储。请保留原操作号，检查站点存储权限和剩余空间后刷新；损坏的记录请联系管理员核实。'
export const lockMessage = '浏览器页面锁不可用。请通过安全连接在支持页面锁的浏览器中重试，已有原号仍可查回。'
export const lockedMessage = '其他窗口正在处理这份发布。已保留原操作，请稍后再查回或刷新。'

export class StorageFailure extends Error {
  constructor() { super(storageMessage) }
}

export function stored<T>(action: () => T): T {
  try { return action() } catch { throw new StorageFailure() }
}

export type Entry = { raw: string; saved: SavedAdoption }

export function readEntries(prefix: string) {
  const entries = new Map<string, Entry>()
  let damaged = false
  for (const key of stored(() => Object.keys(localStorage))) {
    if (!key.startsWith(prefix)) continue
    const id = key.slice(prefix.length)
    const raw = stored(() => localStorage.getItem(key))
    if (raw === null) continue
    try {
      if (!masterUuid(id) || id !== id.toLowerCase()) throw new StorageFailure()
      entries.set(id, { raw, saved: parseSaved(raw, id) })
    } catch { damaged = true }
  }
  return { entries, damaged }
}

// 不排队执行过期的按钮。回调中的查询或存储异常交回调用者分类处理。
export async function exclusive(key: string, active: () => boolean, action: () => Promise<void>) {
  let entered = false
  try {
    return await navigator.locks.request(key, { mode: 'exclusive', ifAvailable: true }, async lock => {
      if (!active()) return
      if (!lock) return lockedMessage
      entered = true
      await action()
    })
  } catch (error) {
    if (entered) throw error
    return lockMessage
  }
}

export async function migrateLegacy(prefix: string, warehouse: string, stamp: string, active: () => boolean,
  block: (id: string) => void) {
  const legacy = 'cp6.wms.adoption.v1.' + warehouse.toLowerCase()
  const raw = stored(() => sessionStorage.getItem(legacy))
  if (raw === null) return
  const previous: Pending = stored(() => JSON.parse(raw))
  if (previous?.stamp !== stamp) return
  if (masterUuid(previous.command?.canonicalId)) block(previous.command.canonicalId.toLowerCase())
  if (!validPending(previous, warehouse)) throw new StorageFailure()
  const key = prefix + previous.command.canonicalId.toLowerCase()
  const frozen = await frozenDigest(previous.original, previous.command)
  if (!active()) return
  return exclusive(key, active, async () => stored(() => {
    if (sessionStorage.getItem(legacy) !== raw) return
    const existing = localStorage.getItem(key)
    if (existing !== null) {
      const found = parseSaved(existing, previous.command.canonicalId)
      if (!same(found.command, previous.command) || found.frozen !== frozen) throw new StorageFailure()
    } else {
      // 旧格式无法证明此前没有丢包，按已有未明发送保留。
      const saved: SavedAdoption = { command: previous.command, frozen, state: 'UNKNOWN',
        sent: true, retriedUnknown: true, revision: crypto.randomUUID() }
      localStorage.setItem(key, JSON.stringify(saved))
    }
    sessionStorage.removeItem(legacy)
  }))
}
