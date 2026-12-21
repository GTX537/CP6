import { states, type KitAction, type KitCommand, type KitOriginal, type KitRef } from '@/api/wms/kitPlanning'
import { identityStamp } from '@/auth/identity'

export const kitOwner = 'Main.Wms.KitPlan.v1'
export const kitBaseline = 'Main.Plm.EngineeringBaseline.v1'
const inventory = 'Main.Wms.InventoryIdentity.v1'
const storage = 'cp6-kit-planning-v1'
const identifier = /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i
const digest = /^[a-f0-9]{64}$/
const positive = /^(?:0|[1-9]\d{0,12})(?:\.\d{1,8})?$/
export const uuid = (id: unknown): id is string => typeof id === 'string' && identifier.test(id) && /[1-9a-f]/i.test(id)
export const sameId = (a: unknown, b: unknown) => uuid(a) && uuid(b) && a.toLowerCase() === b.toLowerCase()
const text = (s: unknown) => typeof s === 'string' && s.trim().length > 0
const has = (r: any, ...keys: string[]) => !!r && typeof r === 'object' && keys.every(k => Object.hasOwn(r, k) && r[k] !== undefined)
export function validRef(r: any, owner = kitOwner): r is KitRef {
  return has(r, 'owner', 'id', 'version', 'digest') && r.owner === owner && uuid(r.id) &&
    typeof r.version === 'string' && /^[1-9]\d*$/.test(r.version) && typeof r.digest === 'string' && digest.test(r.digest)
}
export function sameRef(a: unknown, b: unknown, owner = kitOwner) {
  return validRef(a, owner) && validRef(b, owner) && sameId(a.id, b.id) && a.version === b.version && a.digest === b.digest
}
export function validCommand(c: any): c is KitCommand {
  if (!has(c, 'operationId', 'objectId', 'action', 'expected', 'reason', 'definition', 'order', 'departmentId') ||
    !uuid(c.operationId) || !uuid(c.objectId) || !text(c.reason) || !Object.hasOwn(states, c.action) ||
    !(c.departmentId === null || uuid(c.departmentId))) return false
  if (['DEFINE', 'CREATE'].includes(c.action) ? c.expected !== null :
    !validRef(c.expected) || !sameId(c.expected.id, c.objectId) || c.departmentId !== null) return false
  const d = c.definition, o = c.order
  if (['DEFINE', 'REVISE'].includes(c.action)) {
    return o === null && has(d, 'sku', 'name', 'baseline', 'product', 'components', 'substitutions') &&
      text(d.sku) && text(d.name) && validRef(d.baseline, kitBaseline) && validRef(d.product, inventory) &&
      Array.isArray(d.components) && d.components.length > 0 && d.components.every((r: unknown) => validRef(r, inventory)) &&
      Array.isArray(d.substitutions) && d.substitutions.every((x: any) => has(x, 'operationId', 'occurrenceId') && uuid(x.operationId) && uuid(x.occurrenceId))
  }
  if (['CREATE', 'EDIT'].includes(c.action)) {
    return d === null && has(o, 'definition','direction','quantity','unit','destinationId','predecessor','picks','stockDigest') &&
      validRef(o.definition) && validRef(o.unit, 'Main.Erp.UomProfile.v1') && uuid(o.destinationId) &&
      (o.direction === 'ASSEMBLE' ? o.predecessor === null : o.direction === 'DISASSEMBLE' && validRef(o.predecessor, 'Main.Wms.KitComposition.v1')) &&
      typeof o.quantity === 'string' && positive.test(o.quantity) && /[1-9]/.test(o.quantity) && typeof o.stockDigest === 'string' && digest.test(o.stockDigest) &&
      Array.isArray(o.picks) && o.picks.length > 0 && o.picks.every((p: any) =>
        has(p, 'occurrenceId','poolId','rootId','from','to') && uuid(p.occurrenceId) && uuid(p.poolId) && uuid(p.rootId) &&
        typeof p.from === 'string' && positive.test(p.from) && typeof p.to === 'string' && positive.test(p.to))
  }
  return d === null && o === null
}

// 只在合同中的标识字段按 UUID 值比较。说明、数量与编码保留原文。
function equal(a: any, b: any, field = ''): boolean {
  if (field === 'id' || field.endsWith('Id')) return a === null && b === null || sameId(a, b)
  if (a === null || typeof a !== 'object') return a === b && a !== undefined && (typeof a !== 'number' || Number.isFinite(a))
  if (!b || typeof b !== 'object' || Array.isArray(a) !== Array.isArray(b)) return false
  return Object.keys(a).length === Object.keys(b).length && Object.keys(a).every(k => Object.hasOwn(b, k) && equal(a[k], b[k], k))
}
export const sameBody = (a: KitCommand, b: KitCommand) => validCommand(a) && validCommand(b) && equal(a, b)
export function matches(c: KitCommand, response: KitOriginal): boolean {
  if (!has(response, 'command','result') || !sameBody(c, response.command)) return false
  const r = response.result
  return has(r, 'operationId','objectId','action','reference','state','inputDigest','effect') &&
    sameId(r.operationId, c.operationId) && sameId(r.objectId, c.objectId) && r.action === c.action &&
    r.state === states[c.action] && r.effect === 'NO_QUANTITY_EFFECT' && typeof r.inputDigest === 'string' &&
    digest.test(r.inputDigest) && validRef(r.reference) && sameId(r.reference.id, c.objectId) &&
    r.reference.version === (c.expected ? String(BigInt(c.expected.version) + 1n) : '1')
}
export type Pending = { stamp: string; command: KitCommand; state: 'UNKNOWN' | 'RETRY' }
export function pendingRecord(): Pending | null {
  const raw = sessionStorage.getItem(storage)
  if (!raw) return null
  const p = JSON.parse(raw)
  if (p?.stamp !== identityStamp()) { sessionStorage.removeItem(storage); return null }
  if (!validCommand(p.command) || !['UNKNOWN','RETRY'].includes(p.state)) throw Error('无法验证本地套件原请求')
  return p
}
export function persist(command: KitCommand, state: Pending['state']): Pending {
  const prior = pendingRecord()
  if (!validCommand(command) || prior && !sameBody(prior.command, command)) throw Error('套件命令不一致')
  const p = { stamp: identityStamp(), command, state }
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
