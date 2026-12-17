import type { ContentReference } from '@/api/pub/fileContent'

export interface WorkSource {
  kind: 'MOVE' | 'LABEL'
  sourceLine: string
  scopeVersion: string
  warehouseCd: string
  from: string
  to: string
  product?: string
  quantity?: string
  uom?: string
  labelOperationId?: string
  purpose?: string
}
export interface WorkTask {
  id: string
  tag: string
  source: WorkSource
  status: string
  assignedTo?: string
  executionId: string
  executionVersion: number
  sourceSyncStatus: string
  print?: { jobNo: string; physical: string; gateway: string }
}
export interface WorkCommand {
  contract: 'S1-WMS-MOBILE-3'
  operationId: string
  action: 'create' | 'assign' | 'pause' | 'cancel' | 'adopt-copy' | 'replace-copy' | 'seal-copy'
  source?: WorkSource
  taskId?: string
  expectedTag?: string
  executionId?: string
  executionVersion?: number
  assignedTo?: string
  reason?: string
  copy?: { copyId: string; content: ContentReference; replaces?: string }
}
export interface WorkReceipt {
  operationId: string
  expectedTag?: string
  action: string
  outcome: string
  task: WorkTask
  copy?: { taskId: string; copyId: string; content: ContentReference; status: string; replaces?: string }
}

type Fields = Record<string, unknown>
const object = (x: unknown): x is Fields => !!x && typeof x === 'object' && !Array.isArray(x)
function field(x: Fields, name: string) {
  const value = x[name]
  return Object.hasOwn(x, name) && typeof value === 'string' && value.trim() ? value : undefined
}
function uuid(x: unknown) {
  return typeof x === 'string' && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(x)
    ? x.toLowerCase() : undefined
}
export function workId(x: unknown) {
  return x === '00000000-0000-0000-0000-000000000000' ? undefined : uuid(x)
}
function tagFor(value: unknown, id: unknown) {
  if (typeof value !== 'string') return false
  const parts = value.split(':')
  return parts.length === 4 && parts[0] === 'MW3' && !!workId(id) && workId(parts[1]) === workId(id)
    && /^[1-9]\d*$/.test(parts[2]!) && /^[0-9a-f]{32}$/.test(parts[3]!)
}
function same(a: Fields, b: Fields, key: string, other = key) {
  return !!field(a, key) && field(a, key) === field(b, other)
}
function sameId(a: Fields, b: Fields, key: string, other = key) {
  // 仅未领取的执行 ID 允许使用全零 UUID。
  const normalize = key === 'executionId' ? uuid : workId
  const left = normalize(field(a, key))
  return !!left && left === normalize(field(b, other))
}
export function matchesFile(a: unknown, b: unknown) {
  return object(a) && object(b) && sameId(a, b, 'id') && a.owner === 'Main.File.Content.v1'
    && a.version === '1' && a.hashAlgorithm === 'SHA256' && /^[0-9a-f]{64}$/.test(field(a, 'digest') ?? '')
    && ['owner', 'version', 'digest', 'hashAlgorithm', 'mediaType'].every(key => same(a, b, key))
    && Object.hasOwn(a, 'byteLength') && Object.hasOwn(b, 'byteLength') && Number.isSafeInteger(a.byteLength)
    && Number(a.byteLength) > 0 && a.byteLength === b.byteLength
}
export function matchesWorkReceipt(body: unknown, result: unknown): result is WorkReceipt {
  if (!object(body) || !object(result) || !object(result.task) || !sameId(body, result, 'operationId')
    || !same(body, result, 'action') || !tagFor(field(result.task, 'tag'), field(result.task, 'id'))) return false
  const task = result.task
  if (body.action === 'create') {
    const a = body.source, b = task.source
    if (!object(a) || !object(b) || !sameId(a, b, 'sourceLine') || result.outcome !== 'RECORDED'
      || !['kind', 'scopeVersion', 'warehouseCd', 'from', 'to'].every(key => same(a, b, key))) return false
    return a.kind === 'MOVE' ? ['product', 'quantity', 'uom'].every(key => same(a, b, key))
      : a.kind === 'LABEL' && sameId(a, b, 'labelOperationId') && same(a, b, 'purpose')
  }
  if (!sameId(body, task, 'taskId', 'id') || !same(body, result, 'expectedTag')
      || !tagFor(body.expectedTag, body.taskId) || !Object.hasOwn(body, 'executionVersion') || !Object.hasOwn(task, 'executionVersion')
      || !Number.isSafeInteger(body.executionVersion) || body.executionVersion !== task.executionVersion
      || !sameId(body, task, 'executionId')) return false
  switch (body.action) {
    case 'assign': return result.outcome === 'RECORDED' && same(body, task, 'assignedTo')
    case 'pause': return result.outcome === 'RECORDED' && task.status === 'PAUSED'
    case 'cancel': return result.outcome === 'RECORDED' && task.status === 'CANCELLED'
    case 'adopt-copy': case 'replace-copy': case 'seal-copy': {
      const a = body.copy, b = result.copy
      if (!object(a) || !object(b) || !sameId(body, b, 'taskId') || !sameId(a, b, 'copyId')
        || !matchesFile(a.content, b.content)) return false
      if (body.action === 'seal-copy') return b.status === 'SEALED' && result.outcome === 'COPY_SEALED'
      return b.status === 'ACTIVE' && (body.action === 'adopt-copy' ? result.outcome === 'COPY_ADOPTED'
        : result.outcome === 'COPY_REPLACED' && sameId(a, b, 'replaces'))
    }
    default: return false
  }
}
