import { states, type KitAction, type KitCommand, type KitOriginal, type KitRef } from '@/api/wms/kitPlanning'
import { identityStamp } from '@/auth/identity'
import { stockCutId } from './stockSourceCutPage'

export const kitOwner = 'Main.Wms.KitPlan.v1'
export const kitBaseline = 'Main.Plm.EngineeringBaseline.v1'
export const inventory = 'Main.Wms.InventoryIdentity.v1'
export const unitOwner = 'Main.Erp.UomProfile.v1'
const storage = 'cp6-kit-planning-v1'
export const validDigest = (value: unknown) => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value)
const positive = /^(?:0|[1-9]\d{0,12})(?:\.\d{1,8})?$/
export const uuid = (id: unknown): id is string => stockCutId(id) !== null
export const sameId = (a: unknown, b: unknown) => uuid(a) && stockCutId(a) === stockCutId(b)
export const text = (s: unknown) => typeof s === 'string' && s.trim().length > 0
export const has = (r: any, ...keys: string[]) => !!r && typeof r === 'object' && keys.every(k => Object.hasOwn(r, k) && r[k] !== undefined)
export function amount(value: unknown): bigint | undefined {
  if (typeof value !== 'string' || !positive.test(value)) return
  const [whole, part = ''] = value.split('.')
  return BigInt(whole + part.padEnd(8, '0'))
}
export function validRef(r: any, owner = kitOwner): r is KitRef {
  return has(r, 'owner', 'id', 'version', 'digest') && r.owner === owner && uuid(r.id) &&
    typeof r.version === 'string' && /^[1-9]\d*$/.test(r.version) && validDigest(r.digest)
}
export function sameRef(a: unknown, b: unknown, owner = kitOwner) {
  return validRef(a, owner) && validRef(b, owner) && sameId(a.id, b.id) && a.version === b.version && a.digest === b.digest
}
export const absent = (value: object, field: string) => !Object.hasOwn(value, field) || Reflect.get(value, field) === null
export function validCommand(c: any): c is KitCommand {
  if (!has(c, 'operationId', 'objectId', 'action', 'reason') ||
    !uuid(c.operationId) || !uuid(c.objectId) || !text(c.reason) || !Object.hasOwn(states, c.action) ||
    !(absent(c, 'departmentId') || uuid(c.departmentId))) return false
  if (['DEFINE', 'CREATE'].includes(c.action) ? !absent(c, 'expected') :
    !has(c, 'expected') || !validRef(c.expected) || !sameId(c.expected.id, c.objectId) || !absent(c, 'departmentId')) return false
  const d = c.definition, o = c.order
  if (['DEFINE', 'REVISE'].includes(c.action)) {
    return absent(c, 'order') && has(c, 'definition') && has(d, 'sku', 'name', 'baseline', 'product', 'components', 'substitutions') &&
      text(d.sku) && text(d.name) && validRef(d.baseline, kitBaseline) && validRef(d.product, inventory) &&
      Array.isArray(d.components) && d.components.length > 0 && d.components.every((r: unknown) => validRef(r, inventory)) &&
      Array.isArray(d.substitutions) && d.substitutions.every((x: any) => has(x, 'operationId', 'occurrenceId') && uuid(x.operationId) && uuid(x.occurrenceId))
  }
  if (['CREATE', 'EDIT'].includes(c.action)) {
    return absent(c, 'definition') && has(c, 'order') && has(o, 'definition','direction','quantity','unit','destinationId','picks','stockDigest') &&
      validRef(o.definition) && validRef(o.unit, unitOwner) && uuid(o.destinationId) &&
      (o.direction === 'ASSEMBLE' ? absent(o, 'predecessor') : o.direction === 'DISASSEMBLE' &&
        has(o, 'predecessor') && validRef(o.predecessor, 'Main.Wms.KitComposition.v1')) &&
      !!amount(o.quantity) && validDigest(o.stockDigest) &&
      Array.isArray(o.picks) && o.picks.length > 0 && o.picks.every((p: any) =>
        has(p, 'occurrenceId','poolId','rootId','from','to') && uuid(p.occurrenceId) && uuid(p.poolId) && uuid(p.rootId) &&
        typeof p.from === 'string' && positive.test(p.from) && typeof p.to === 'string' && positive.test(p.to))
  }
  return absent(c, 'definition') && absent(c, 'order')
}

// 库存旧原件中的 id 也可能是紧凑 UUID 或业务码。外部 Guid 字段仍由 uuid 校验非零 D 形。
export function stockTextId(value: unknown) {
  if (typeof value !== 'string' || !text(value) || value.trim() !== value) return null
  const raw = value.replace(/^\{(.+)\}$|^\((.+)\)$/, '$1$2')
  const id = raw.replace(/^([\da-f]{8})([\da-f]{4})([\da-f]{4})([\da-f]{4})([\da-f]{12})$/i, '$1-$2-$3-$4-$5')
  return id === '00000000-0000-0000-0000-000000000000' ? null : stockCutId(id) ?? value
}

// 仅合同的可空分支允许省略与 null 互认。先校验必填，再遍历两侧全部自有字段，新增字段也必须一致。
const nullable = new Set(['expected', 'definition', 'order', 'departmentId', 'predecessor', 'baseRef', 'packMultiple',
  'revisionRef', 'applicabilityRef', 'lotId', 'lotCode', 'policyRef', 'serialRef', 'handlingUnitRef',
  'previousCutId', 'effectiveAt', 'reason', 'sequence', 'movementId', 'rowVersion'])
export function sameWire(a: unknown, b: unknown, field = ''): boolean {
  if (a === null || b === null) return a === b
  if (field === 'id' || field.endsWith('Id')) return stockTextId(a) !== null && stockTextId(a) === stockTextId(b)
  if (typeof a !== 'object') return a === b && a !== undefined && (typeof a !== 'number' || Number.isFinite(a))
  if (typeof b !== 'object' || Array.isArray(a) !== Array.isArray(b)) return false
  if (Array.isArray(a) && Array.isArray(b) && a.length !== b.length) return false
  for (const key of new Set([...Object.keys(a), ...Object.keys(b)])) {
    if (!Object.hasOwn(a, key) || !Object.hasOwn(b, key)) {
      if (!nullable.has(key) || !absent(a, key) || !absent(b, key)) return false
    } else if (!sameWire(Reflect.get(a, key), Reflect.get(b, key), key)) return false
  }
  return true
}
export const sameBody = (a: KitCommand, b: KitCommand) => validCommand(a) && validCommand(b) && sameWire(a, b)
export function matches(c: KitCommand, response: KitOriginal): boolean {
  if (!has(response, 'command','result') || !sameBody(c, response.command)) return false
  const r = response.result
  return has(r, 'operationId','objectId','action','reference','state','inputDigest','effect') &&
    sameId(r.operationId, c.operationId) && sameId(r.objectId, c.objectId) && r.action === c.action &&
    r.state === states[c.action] && r.effect === 'NO_QUANTITY_EFFECT' && validDigest(r.inputDigest) &&
    validRef(r.reference) && sameId(r.reference.id, c.objectId) &&
    r.reference.version === (c.expected ? String(BigInt(c.expected.version) + 1n) : '1')
}
export type Pending = { stamp: string; command: KitCommand; state: 'UNKNOWN' | 'RETRY'; conflict?: true }
export function pendingRecord(): Pending | null {
  const raw = sessionStorage.getItem(storage)
  if (!raw) return null
  const p = JSON.parse(raw)
  if (p?.stamp !== identityStamp()) { sessionStorage.removeItem(storage); return null }
  if (!validCommand(p.command) || !['UNKNOWN','RETRY'].includes(p.state) ||
    Object.hasOwn(p, 'conflict') && (p.conflict !== true || p.state !== 'UNKNOWN')) throw Error('无法验证本地套件原请求')
  return p
}
export function persist(command: KitCommand, state: Pending['state'], conflict = false): Pending {
  const prior = pendingRecord()
  if (!validCommand(command) || prior && !sameBody(prior.command, command)) throw Error('套件命令不一致')
  const p: Pending = { stamp: identityStamp(), command, state }
  if (conflict) p.conflict = true
  sessionStorage.setItem(storage, JSON.stringify(p))
  return p
}
export function clearRecord(command: KitCommand) {
  const p = pendingRecord()
  if (p && sameBody(p.command, command)) sessionStorage.removeItem(storage)
}
export const actionGrant: Record<KitAction, string> = {
  DEFINE: 'add', CREATE: 'add', EDIT: 'edit', REVISE: 'edit', ACTIVATE: 'approve', APPROVE: 'approve',
  PREPARE: 'prepare', RETIRE: 'approve', CANCEL: 'cancel',
}
