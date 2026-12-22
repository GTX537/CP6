import type { SchedInterval, SchedRef, WorkOrderCandidate, WorkOrderIntent } from '@/api/mes/scheduling'

function text(value: object, key: string) {
  if (!value || !Object.hasOwn(value, key)) return ''
  const field = (value as Record<string, unknown>)[key]
  return typeof field === 'string' && field.trim() ? field : ''
}

export function workOrderId(raw: string): string {
  const id = typeof raw === 'string' ? raw.trim().toLowerCase() : ''
  return /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/.test(id) && !/^0{8}-(?:0{4}-){3}0{12}$/.test(id) ? id : ''
}

function sameId(a: object, b: object, key: string) {
  const left = workOrderId(text(a, key))
  return !!left && left === workOrderId(text(b, key))
}

export function sameSnapshot(a: SchedRef, b: SchedRef): boolean {
  return sameId(a, b, 'id') && [a, b].every(ref => text(ref, 'owner') === 'Main.Mes.WorkOrderSnapshot.v1'
    && text(ref, 'version') === '1' && /^[a-f0-9]{64}$/.test(text(ref, 'digest'))) && a.digest === b.digest
}

function instant(value: string) {
  const match = /T\d\d:\d\d:\d\d(?:\.(\d{1,6}))?(?:Z|[+-]\d\d:\d\d)$/.exec(value)
  const time = Date.parse(value)
  if (match && Number.isFinite(time)) return String(time) + '/' + (match[1] ?? '').padEnd(6, '0').slice(3)
}

function sameInterval(a: SchedInterval, b: SchedInterval) {
  return ['start', 'end'].every(key => {
    const value = instant(text(a, key))
    return !!value && value === instant(text(b, key))
  })
}

export function sameCandidate(input: WorkOrderIntent, result: WorkOrderCandidate): boolean {
  const echo = result?.input
  if (!echo || !input || !sameId(input, echo, 'commandId') || !sameId(input, result, 'commandId')
    || !sameId(input, echo, 'captureId') || !sameId(input, result.capture, 'captureId')
    || !text(input, 'reason') || text(input, 'reason') !== text(echo, 'reason')
    || result.canStart !== false || result.eligible !== false || !/^[a-f0-9]{64}$/.test(text(result, 'manifestDigest'))
    || !Array.isArray(input.roots) || !input.roots.length || !Array.isArray(echo.roots)
    || input.roots.length !== echo.roots.length || input.roots.length !== result.groups?.length
    || !Array.isArray(result.groups) || !Array.isArray(result.capture.roots)
    || input.roots.length !== result.capture.roots.length
    || new Set(input.roots.map(r => workOrderId(text(r, 'rootId')))).size !== input.roots.length
    || ![input, echo].every(x => Object.hasOwn(x, 'window') && Object.hasOwn(x, 'estimateMinutes'))) return false
  if (!(input.window === null && echo.window === null) && !(input.window && echo.window && sameInterval(input.window, echo.window))) return false
  if (!(input.estimateMinutes === null && echo.estimateMinutes === null)
    && !(Number.isFinite(input.estimateMinutes) && input.estimateMinutes === echo.estimateMinutes)) return false
  return input.roots.every((root, index) => {
    const other = echo.roots[index]
    const group = result.groups.find(g => sameId(root, g, 'rootId'))
    const original = result.capture.roots.find(r => sameId(root, r, 'rootId'))
    return !!other && !!group && !!original && sameId(root, other, 'rootId')
      && [other, group, original].every(row => sameSnapshot(root.snapshotRef, row.snapshotRef))
      && !!text(root, 'priority') && root.priority === text(other, 'priority') && root.priority === text(group, 'priority')
      && Array.isArray(original.operations) && original.operations.length > 0 && Array.isArray(group.items)
      && group.items.length === original.operations.length
      && new Set(original.operations.map(op => workOrderId(text(op, 'occurrenceId')))).size === original.operations.length
      && original.operations.every(op => group.items.filter(item => sameId(op, item, 'occurrenceId')).length === 1)
      && Array.isArray(root.changes) && Array.isArray(other.changes) && root.changes.length === other.changes.length
      && new Set(root.changes.map(c => workOrderId(text(c, 'occurrenceId')))).size === root.changes.length
      && root.changes.every((change, i) => {
        const copy = other.changes[i]
        return !!copy && sameId(change, copy, 'occurrenceId') && original.operations.some(op => sameId(change, op, 'occurrenceId'))
          && sameInterval(change.interval, copy.interval)
      })
  })
}
