import { bomApi, type BomOperation, type BomReceiptKind, type BomResult } from '@/api/plm/engineeringBom'
import type { EngineeringEnvelope, EngineeringScope } from '@/api/plm/engineeringProducts'
import { identityStamp, requireIdentity } from './identity'
export interface PendingBom { operationId: string; objectId: string; kind?: BomReceiptKind; workOrderId?: string; expected?: Pick<BomResult, 'version' | 'digest'> }
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
function key(scope: EngineeringScope) {
  if (!uuid.test(scope.tenantId) || !uuid.test(scope.actorId)) throw new Error('无法确认当前用户和租户。')
  return `cp6_engineering_bom_operation_v1:${scope.tenantId.toLowerCase()}:${scope.actorId.toLowerCase()}`
}
export function bomResponse<T>(response: EngineeringEnvelope<T>): T {
  if (response?.code !== 0 || response.data == null) throw new Error('无法确认BOM原结果。')
  return response.data
}
export function pendingBom(scope: EngineeringScope): PendingBom | null {
  const text = localStorage.getItem(key(scope)); if (text === null) return null
  const value = JSON.parse(text) as PendingBom
  if (!value || !uuid.test(value.operationId) || !uuid.test(value.objectId)) throw new Error('原操作记录异常，请保留记录。')
  if ((value.kind !== undefined && !['ENGINEERING_BOM', 'BOM_MATERIAL_APPROVAL', 'BOM_MATERIAL_PIN'].includes(value.kind))
    || (value.kind === 'BOM_MATERIAL_PIN' ? !uuid.test(value.workOrderId ?? '') : value.workOrderId !== undefined))
    throw new Error('原操作类型或工单身份异常，请保留记录。')
  if (value.expected !== undefined && (!value.expected || !/^[1-9][0-9]*$/.test(value.expected.version) || !/^[0-9a-f]{64}$/.test(value.expected.digest)))
    throw new Error('原操作的准确 BOM 版本异常，请保留记录。')
  return value
}
async function exclusive<T>(scope: EngineeringScope, guard: () => void, action: (check: () => void) => Promise<T>) {
  if (!navigator.locks?.request) throw new Error('此浏览器无法安全协调多个页面，暂不能提交。')
  const stamp = identityStamp(), channel = key(scope)
  return navigator.locks.request(channel, { mode: 'exclusive', ifAvailable: true }, async lock => {
    if (!lock) throw new Error('另一个页面正在处理，请稍后查询原操作。')
    const check = () => { requireIdentity(stamp); guard() }
    check(); const current = bomResponse(await bomApi.scope()); check()
    if (key(current) !== channel) throw new Error('当前身份已变化，请重新载入。')
    return action(check)
  })
}
function accept(scope: EngineeringScope, original: PendingBom, value: BomOperation, check: () => void) {
  check(); const receipt = value?.result
  if (value?.operationId !== original.operationId || !['COMMITTED', 'CLOSED', 'UNKNOWN'].includes(value.state)
    || (value.state === 'COMMITTED' ? !receipt || receipt.operationId !== original.operationId
      || receipt.objectId !== original.objectId || receipt.kind !== (original.kind ?? 'ENGINEERING_BOM') || receipt.workOrderId !== original.workOrderId
      || (original.expected && (receipt.version !== original.expected.version || receipt.digest !== original.expected.digest))
      || !/^[1-9][0-9]*$/.test(receipt.version) || !/^[0-9a-f]{64}$/.test(receipt.digest) : receipt != null))
    throw new Error('返回结果与原操作不一致，请保留记录。')
  const pending = pendingBom(scope)
  if (pending?.operationId !== original.operationId || pending.objectId !== original.objectId) throw new Error('原操作记录已变化。')
  if (value.state !== 'UNKNOWN') localStorage.removeItem(key(scope))
  return value
}
export function saveBom(scope: EngineeringScope, objectId: string, guard: () => void, write: (id: string) => Promise<EngineeringEnvelope<BomResult>>,
  kind?: BomReceiptKind, workOrderId?: string, expected?: PendingBom['expected']) {
  return exclusive(scope, guard, async check => {
    if (!uuid.test(objectId)) throw new Error('请先选择当前BOM。')
    if (pendingBom(scope)) throw new Error('请先查询或结束原操作。')
    if (kind === 'BOM_MATERIAL_PIN' && !uuid.test(workOrderId ?? '')) throw new Error('请选择准确工单。')
    const original: PendingBom = { operationId: crypto.randomUUID(), objectId, kind, workOrderId, expected }
    localStorage.setItem(key(scope), JSON.stringify(original))
    if (pendingBom(scope)?.operationId !== original.operationId) throw new Error('无法保存恢复记录。')
    check(); const result = bomResponse(await write(original.operationId))
    return accept(scope, original, { operationId: original.operationId, state: 'COMMITTED', result }, check)
  })
}
export function resolveBom(scope: EngineeringScope, close: boolean, guard: () => void) {
  return exclusive(scope, guard, async check => {
    const original = pendingBom(scope); if (!original) throw new Error('没有待确认的原操作。')
    return accept(scope, original, bomResponse(await bomApi.operation(original.operationId, close)), check)
  })
}
