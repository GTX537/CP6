import type { IqcDisposition, IqcRange, IqcRef, IqcSegment, IqcTask } from '@/api/wms/iqcPurchase'
import { iqcId, sameIqcId } from './iqcPurchaseRecovery'

function fields(value: unknown, ...keys: string[]) {
  return !!value && typeof value === 'object' && !Array.isArray(value) && keys.every(key => Object.hasOwn(value, key))
}

function digest(value: unknown) {
  return typeof value === 'string' && /^[0-9a-f]{64}$/.test(value)
}

function validReference(ref: IqcRef, sequence: number) {
  return fields(ref, 'owner', 'id', 'version', 'digest') && ref.owner === 'QA-IQC' && !!iqcId(ref.id) &&
    ref.version === String(sequence) && digest(ref.digest)
}

function validLeg(leg: IqcDisposition['gr'], expected: string | null) {
  if (!fields(leg, 'state', 'key', 'applicationId') || leg.applicationId !== null) return false
  return expected === null ? leg.state === 'NOT_SENT' && leg.key === null
    : leg.state === 'PENDING' && sameIqcId(expected, leg.key)
}

function validDecision(view: IqcDisposition, task: IqcTask) {
  const { currentDisposition: current, lastDecision: last, state, gr, stock } = view
  if ((current !== null) !== (task.executionState === 'DISPOSITION_RECORDED')) return false
  if (state === 'DECIDED' && !current || current && ['NONE', 'REOPEN', 'WITHDRAWN', 'TRANSFERRED'].includes(state)) return false
  if (last === null) return current === null && state !== 'WITHDRAWN' && validLeg(gr, null) && validLeg(stock, null)
  if (state === 'NONE' || !fields(last, 'reference', 'sequence', 'grKey', 'stockKey', 'partition') ||
    !Number.isSafeInteger(last.sequence) || last.sequence < 1 || !validReference(last.reference, last.sequence) ||
    !validPartition(last.partition) || !iqcId(last.grKey) || !iqcId(last.stockKey) || sameIqcId(last.grKey, last.stockKey) ||
    !validLeg(gr, last.grKey) || !validLeg(stock, last.stockKey)) return false
  if (current === null) return true
  return validReference(current, last.sequence) && current.owner === last.reference.owner &&
    sameIqcId(current.id, last.reference.id) && current.version === last.reference.version && current.digest === last.reference.digest
}

// 与 QAP Quantity 的规范十进制文本一致。补齐整数和小数位后按字典序比较，避免浮点舍入。
function coordinate(value: string) {
  if (typeof value !== 'string' || !/^(0|[1-9]\d{0,12})(\.\d{0,7}[1-9])?$/.test(value)) return null
  const [whole, fraction = ''] = value.split('.')
  return whole!.padStart(13, '0') + fraction.padEnd(8, '0')
}

function normalized(ranges: IqcRange[]) {
  if (!Array.isArray(ranges) || !ranges.length) return null
  const pieces: IqcRange[] = []
  for (const range of ranges) {
    if (!fields(range, 'from', 'to')) return null
    const from = coordinate(range.from), to = coordinate(range.to)
    if (!from || !to || from >= to) return null
    pieces.push({ from, to })
  }
  const result: IqcRange[] = []
  for (const piece of pieces.sort((a, b) => a.from < b.from ? -1 : a.from > b.from ? 1 : 0)) {
    const last = result.at(-1)
    if (last && piece.from < last.to) return null
    if (last && piece.from === last.to) last.to = piece.to
    else result.push(piece)
  }
  return result
}

function validPartition(segments: IqcSegment[]) {
  return !!normalized(segments) && segments.every(s => fields(s, 'quality') && ['PENDING', 'ACCEPTED', 'REJECTED', 'HOLD'].includes(s.quality))
}

function sameRanges(first: IqcRange[], second: IqcRange[]) {
  const a = normalized(first), b = normalized(second)
  return !!a && !!b && a.length === b.length && a.every((r, i) => r.from === b[i]!.from && r.to === b[i]!.to)
}

function validPacket(view: IqcDisposition, task: IqcTask) {
  const p = view.packet
  if (!p || !fields(p, 'id', 'taskId', 'taskRevision', 'author', 'digest', 'snapshotRef', 'kind', 'partition', 'reason',
    'directoryRevision', 'useDigest', 'declaredRanges', 'successor') || !iqcId(p.id) || !iqcId(p.author) ||
    !sameIqcId(p.taskId, task.id) || p.taskRevision !== task.revision || !digest(p.digest) || !digest(p.useDigest) ||
    !digest(p.snapshotRef) || p.snapshotRef !== task.snapshot.digest || typeof p.reason !== 'string' || !p.reason.trim() ||
    !Number.isSafeInteger(p.directoryRevision) || p.directoryRevision < 1 || !validPartition(p.partition) ||
    !sameRanges(p.partition, view.ranges) || !Array.isArray(p.declaredRanges)) return false
  if (p.kind !== 'TRANSFER') return ['FULL_SNAPSHOT', 'WITHDRAW', 'DELTA'].includes(p.kind) && p.successor === null &&
    p.transfer == null && (p.kind === 'DELTA' ? !!normalized(p.declaredRanges) : p.declaredRanges.length === 0)
  const scope = p.transfer
  if (!scope || !fields(p, 'transfer') || !fields(scope, 'familyId', 'openRanges', 'retainedRanges') ||
    !fields(task.policyContext, 'familyId') || !digest(scope.familyId) || scope.familyId !== task.policyContext.familyId ||
    !digest(p.successor) || p.successor === scope.familyId || view.currentDisposition !== null ||
    !p.partition.every(s => s.quality === 'PENDING') || !p.declaredRanges.length || !Array.isArray(scope.retainedRanges)) return false
  const open = normalized(scope.openRanges), leaf = normalized(view.ranges)
  return !!open && !!leaf && open.every(r => leaf.some(l => l.from <= r.from && r.to <= l.to)) &&
    sameRanges(scope.openRanges, [...p.declaredRanges, ...scope.retainedRanges])
}

export function trustedIqcDisposition(view: IqcDisposition, task: IqcTask) {
  return fields(view, 'taskId', 'taskRevision', 'revision', 'state', 'etag', 'currentDisposition', 'lastDecision', 'gr', 'stock', 'ranges') &&
    sameIqcId(view.taskId, task.id) && Number.isSafeInteger(view.taskRevision) && view.taskRevision > 0 && view.taskRevision === task.revision &&
    Number.isSafeInteger(view.revision) && view.revision >= 0 && typeof view.etag === 'string' && !!view.etag.trim() &&
    ['NONE', 'DECIDED', 'REOPEN', 'WITHDRAWN', 'TRANSFERRED', 'FROZEN', 'APPROVED', 'RETURNED', 'REJECTED'].includes(view.state) &&
    !!normalized(view.ranges) && validDecision(view, task) && (!['FROZEN', 'APPROVED'].includes(view.state) || validPacket(view, task))
}
