import type { ScheduleWorkOrder, SchedInterval, SchedRef, WorkOrderCandidate, WorkOrderCapture,
  WorkOrderIntent, WorkOrderResource, WorkOrderScheduleOperation } from '@/api/mes/scheduling'

type Operation = WorkOrderScheduleOperation
type Group = WorkOrderCandidate['groups'][number]
type Item = Group['items'][number]

export function workOrderId(raw: string): string {
  const id = typeof raw === 'string' ? raw.trim().toLowerCase() : ''
  return /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/.test(id) && !/^0{8}-(?:0{4}-){3}0{12}$/.test(id) ? id : ''
}

const text = (v: unknown): v is string => typeof v === 'string' && !!v.trim()
const digest = (v: unknown) => text(v) && /^[a-f0-9]{64}$/.test(v)
const version = (v: unknown) => text(v) && /^[1-9]\d{0,18}$/.test(v) && BigInt(v) <= 9223372036854775807n
const quantity = (v: unknown) => text(v) && /^(?:0|[1-9]\d{0,12})(?:\.\d{1,8})?$/.test(v)
const priority = (v: string) => ['NORMAL', 'URGENT', 'EXPEDITE'].includes(v)
const unique = (values: unknown[]) => new Set(values).size === values.length
const list = (values: unknown) => Array.isArray(values) && Object.keys(values).length === values.length
function fields(value: object, required: string[], nullable: string[] = []) {
  return !!value && typeof value === 'object' && !Array.isArray(value)
    && required.every(k => Object.hasOwn(value, k) && (value as Record<string, unknown>)[k] != null)
    && nullable.every(k => !(k in value) || Object.hasOwn(value, k) && (value as Record<string, unknown>)[k] !== undefined)
}

// 时间按 100 纳秒刻度比较，保留服务端微秒和 DateTimeOffset 第七位。现场时间只比较本地分量。
function ticks(raw: string, local = false): bigint | undefined {
  if (!text(raw)) return
  const m = /^(\d{4}-\d\d-\d\d)T([01]\d|2[0-3]):([0-5]\d):([0-5]\d)(?:\.(\d{1,7}))?(Z|[+-](?:0\d|1[0-3]):[0-5]\d|[+-]14:00)?$/.exec(raw)
  if (!m || (!local && !m[6]) || raw.startsWith('0000-')) return
  const day = Date.parse(m[1] + 'T00:00:00Z')
  if (!Number.isFinite(day) || new Date(day).toISOString().slice(0, 10) !== m[1]) return
  const ms = Date.parse(m[1] + 'T' + m[2] + ':' + m[3] + ':' + m[4] + (local ? 'Z' : m[6]))
  return Number.isFinite(ms) ? BigInt(ms) * 10000n + BigInt((m[5] ?? '').padEnd(7, '0')) : undefined
}
function ordered(from: string | null, to: string | null, local = false) {
  const a = from == null ? null : ticks(from, local), b = to == null ? null : ticks(to, local)
  return a !== undefined && b !== undefined && (a === null || b === null || a < b)
}
function interval(slot: SchedInterval) {
  return fields(slot, ['start', 'end']) && ordered(slot.start, slot.end)
    && !/\.\d{7}/.test(slot.start) && !/\.\d{7}/.test(slot.end)
}
const contains = (outer: SchedInterval, inner: SchedInterval) =>
  ticks(outer.start)! <= ticks(inner.start)! && ticks(inner.end)! <= ticks(outer.end)!

function reference(ref: SchedRef, owner: string) {
  return fields(ref, ['owner', 'id', 'version', 'digest']) && ref.owner === owner
    && !!workOrderId(ref.id) && version(ref.version) && digest(ref.digest)
}
function snapshot(ref: SchedRef) {
  return reference(ref, 'Main.Mes.WorkOrderSnapshot.v1') && ref.version === '1'
}
function resource(ref: WorkOrderResource) {
  return reference(ref, 'Main.Mes.ResourceSource.v1') && Object.hasOwn(ref, 'kind')
    && ['MACHINE', 'WORK_CENTER'].includes(ref.kind)
}
const physical = (ref: WorkOrderResource) => ref.kind + '/' + workOrderId(ref.id)

// 先验证两侧合同，再比较完整原件。只有可空字段的缺省与 null 等价。
function sameOriginal(a: unknown, b: unknown, name = ''): boolean {
  if (a == null || b == null) return a == null && b == null
  if (Array.isArray(a)) return Array.isArray(b) && a.length === b.length && a.every((v, i) => sameOriginal(v, b[i], name))
  if (typeof a === 'object') {
    if (typeof b !== 'object' || Array.isArray(b)) return false
    const left = a as Record<string, unknown>, right = b as Record<string, unknown>
    return [...new Set([...Object.keys(a), ...Object.keys(b)])].every(k =>
      sameOriginal(Object.hasOwn(a, k) ? left[k] : null, Object.hasOwn(b, k) ? right[k] : null, k))
  }
  if (a === b) return true
  if (!text(a) || !text(b)) return false
  if (['id', 'commandId', 'captureId', 'rootId', 'occurrenceId', 'dependsOn', 'executionGeneration', 'executionOperationId'].includes(name))
    return !!workOrderId(a) && workOrderId(a) === workOrderId(b)
  return (name === 'start' || name === 'end') && ticks(a) !== undefined && ticks(a) === ticks(b)
}

function validResources(op: Operation) {
  if (!list(op.resources) || !op.resources.every(resource) || !unique(op.resources.map(physical))
    || typeof op.resourceChanged !== 'boolean' || (op.resourceCutDigest != null && !digest(op.resourceCutDigest))) return false
  const windows = op.resourceWindows
  if (windows == null) return true
  if (!list(windows) || windows.length !== op.resources.length) return false
  const expected = new Map(op.resources.map(r => [physical(r), r]))
  return windows.every(w => {
    if (!fields(w, ['resource'], ['active']) || !resource(w.resource)) return false
    const key = physical(w.resource), pin = expected.get(key)
    if (!pin || !expected.delete(key) || (!op.resourceChanged && !sameOriginal(pin, w.resource))) return false
    if (w.active == null) return true
    return list(w.active) && w.active.every(segment => fields(segment, ['start'], ['end']) && ordered(segment.start, segment.end))
  })
}

function validAxes(op: Operation) {
  const localPlan = op.plannedStartLocal != null || op.plannedEndLocal != null
  if (op.plannedInterval != null) {
    if (localPlan || !interval(op.plannedInterval) || op.plannedReason != null) return false
  } else if (!ordered(op.plannedStartLocal, op.plannedEndLocal, true)
    || op.plannedReason !== (localPlan ? 'SITE_ZONE_UNKNOWN' : 'UNPLANNED')) return false
  if (!['UNKNOWN', 'STARTED', 'COMPLETED', 'SUSPENDED', 'CANCELLED', 'LEGACY_INSPECTED', 'REASSESS'].includes(op.executionState)
    || op.actualStartLocal != null || op.actualEndLocal != null) return false
  // 旧工单可以仅有状态锁。没有报工原件时不允许凭状态补入实际时刻、代次或数量。
  if (op.actualStart == null) return op.actualEnd == null && op.actualInterval == null && op.actualReason === 'EXECUTION_UNKNOWN'
    && op.executionGeneration == null && op.executionRevision == null && op.executionOperationId == null
    && op.goodQty == null && op.defectQty == null
  const start = ticks(op.actualStart)
  if (start === undefined || !workOrderId(op.executionGeneration ?? '') || !workOrderId(op.executionOperationId ?? '')
    || !version(op.executionRevision) || !(op.goodQty == null && op.defectQty == null || quantity(op.goodQty) && quantity(op.defectQty))) return false
  if (op.actualEnd == null) return op.executionState === 'STARTED' && op.actualInterval == null && op.actualReason === 'EXECUTION_END_UNKNOWN'
  const end = ticks(op.actualEnd)
  if (end === undefined || op.executionState !== 'COMPLETED') return false
  if (end <= start) return op.actualInterval == null && op.actualReason === 'EXECUTION_TIME_UNRESOLVED'
  return op.actualReason == null && op.actualInterval != null && interval(op.actualInterval)
    && ticks(op.actualInterval.start) === start && ticks(op.actualInterval.end) === end
}

function validRoot(root: ScheduleWorkOrder, site: SchedRef) {
  if (!fields(root, ['rootId', 'snapshotRef', 'siteRef', 'workOrderNo', 'priority', 'quantity', 'unit', 'operations'],
    ['deliveryDate', 'rootInterval', 'rootStartLocal', 'rootEndLocal'])
    || !workOrderId(root.rootId) || !snapshot(root.snapshotRef) || !reference(root.siteRef, site.owner) || !sameOriginal(root.siteRef, site)
    || !text(root.workOrderNo) || !priority(root.priority) || !quantity(root.quantity) || !/[1-9]/.test(root.quantity) || !text(root.unit)
    || (root.deliveryDate != null && ticks(root.deliveryDate, true) === undefined)
    || !ordered(root.rootStartLocal, root.rootEndLocal, true)
    || (root.rootInterval != null && (!interval(root.rootInterval) || root.rootStartLocal != null || root.rootEndLocal != null))
    || !list(root.operations) || !root.operations.length) return false
  const order = new Map<string, number>()
  for (const op of root.operations) {
    if (!fields(op, ['occurrenceId', 'processCode', 'name', 'routeSortOrder', 'dependsOn', 'resources', 'executionState', 'resourceChanged'],
      ['plannedInterval', 'actualInterval', 'plannedReason', 'actualReason', 'plannedStartLocal', 'plannedEndLocal',
        'actualStartLocal', 'actualEndLocal', 'actualStart', 'actualEnd', 'goodQty', 'defectQty', 'executionGeneration',
        'executionOperationId', 'executionRevision', 'resourceCutDigest', 'resourceWindows'])
      || !text(op.processCode) || !text(op.name) || !Number.isSafeInteger(op.routeSortOrder) || op.routeSortOrder < 0
      || !list(op.dependsOn) || !unique(op.dependsOn.map(workOrderId)) || !validAxes(op) || !validResources(op)) return false
    const id = workOrderId(op.occurrenceId)
    if (!id || order.has(id)) return false
    order.set(id, op.routeSortOrder)
  }
  return unique([...order.values()]) && root.operations.every(op =>
    op.dependsOn.every(id => (order.get(workOrderId(id)) ?? Infinity) < op.routeSortOrder))
}

export function validCapture(data: WorkOrderCapture, ids: string[]) {
  if (!fields(data, ['captureId', 'digest', 'asOf', 'expiresAt', 'siteRef', 'roots']) || !workOrderId(data.captureId)
    || !digest(data.digest) || !ordered(data.asOf, data.expiresAt) || !reference(data.siteRef, 'Main.Space.PhysicalSiteIdentity.v1')
    || !list(data.roots) || !ids.length || ids.length > 100 || data.roots.length !== ids.length) return false
  const selected = new Set(ids.map(workOrderId))
  return selected.size === ids.length && data.roots.every(r => validRoot(r, data.siteRef) && selected.delete(workOrderId(r.rootId)))
    && data.roots.reduce((sum, r) => sum + r.operations.length, 0) <= 500
}

function validIntent(input: WorkOrderIntent) {
  if (!fields(input, ['commandId', 'captureId', 'roots', 'reason'], ['window', 'estimateMinutes'])
    || !workOrderId(input.commandId) || !workOrderId(input.captureId) || !text(input.reason) || input.reason.length > 500
    || (input.window != null && !interval(input.window))
    || (input.estimateMinutes != null && (!input.window || !Number.isInteger(input.estimateMinutes)
      || input.estimateMinutes < 1 || input.estimateMinutes > 10080)) || !list(input.roots)) return false
  return input.roots.every(r => fields(r, ['rootId', 'priority', 'snapshotRef', 'changes']) && workOrderId(r.rootId)
    && snapshot(r.snapshotRef) && priority(r.priority) && list(r.changes)
    && r.changes.every(c => fields(c, ['occurrenceId', 'interval']) && workOrderId(c.occurrenceId) && interval(c.interval))
    && unique(r.changes.map(c => workOrderId(c.occurrenceId))))
}

function validEnvelope(root: ScheduleWorkOrder, group: Group) {
  const { envelope, gates, items } = group
  const unresolved = root.rootStartLocal != null || root.rootEndLocal != null || items.some(i => i.proposedInterval == null)
  const required = ['WO_DOMAINS_UNPROVEN', 'APPLY_NOT_ADOPTED']
  if (unresolved) required.push('ROOT_ENVELOPE_UNRESOLVED')
  if (!list(gates) || gates.length !== required.length || !required.every(g => gates.includes(g))) return false
  if (unresolved) return envelope == null
  if (!envelope || !interval(envelope)) return false
  // 只核覆盖关系和端点来源，不生成新包络。
  const slots = items.map(i => i.proposedInterval!)
  if (root.rootInterval) slots.push(root.rootInterval)
  return slots.every(s => contains(envelope, s)) && slots.some(s => ticks(s.start) === ticks(envelope.start))
    && slots.some(s => ticks(s.end) === ticks(envelope.end))
}

type ResourceState = { pin: WorkOrderResource; conflict: boolean; busy: boolean }
function resourceStates(roots: ScheduleWorkOrder[]) {
  const states = new Map<string, ResourceState>()
  for (const root of roots) for (const op of root.operations) for (const pin of op.resources) {
    const id = physical(pin)
    const state = states.get(id) ?? { pin, conflict: false, busy: false }
    state.conflict ||= !sameOriginal(pin, state.pin)
    state.busy ||= ['STARTED', 'SUSPENDED', 'REASSESS'].includes(op.executionState) && op.actualInterval == null
    states.set(id, state)
  }
  return states
}

function validItem(item: Item, op: Operation, manual: SchedInterval | undefined, input: WorkOrderIntent,
  states: Map<string, ResourceState>) {
  const { proposedInterval: slot, reasons, basis } = item
  if (!list(reasons) || !unique(reasons) || (slot != null && !interval(slot))) return false
  const locked = op.executionState !== 'UNKNOWN'
  const required = ['UNKNOWN_CONSTRAINT', 'RESOURCE_CLAIM_UNPROVEN', locked ? 'EXECUTION_LOCKED' : 'EXECUTION_UNKNOWN']
  if (!op.resources.length) required.push('UNASSIGNED')
  if (op.resourceChanged) required.push('RESOURCE_VERSION_CHANGED')
  if (op.resources.some(r => states.get(physical(r))!.conflict)) required.push('RESOURCE_VERSION_CONFLICT')
  if (op.resources.some(r => states.get(physical(r))!.busy)) required.push('RESOURCE_BUSY_UNKNOWN')
  if (op.resourceWindows == null || op.resourceWindows.some(w => w.active == null)) required.push('RESOURCE_WINDOW_UNKNOWN')
  if (op.plannedReason === 'SITE_ZONE_UNKNOWN') required.push('SITE_ZONE_UNKNOWN')
  if (slot && input.window && !contains(input.window, slot)) required.push('OUTSIDE_WINDOW')
  const mayEstimate = !locked && !manual && !op.plannedInterval && !op.plannedStartLocal && !op.plannedEndLocal
    && !!input.window && !!input.estimateMinutes && !!op.resources.length && !op.resourceChanged
    && !required.includes('RESOURCE_VERSION_CONFLICT') && !required.includes('RESOURCE_BUSY_UNKNOWN')
  const allowed = [...required]
  if (slot) {
    if (op.dependsOn.length) allowed.push('ROUTE_PREDECESSOR_VIOLATED')
    if (op.resources.length) allowed.push('RESOURCE_INTERVAL_CONFLICT', 'RESOURCE_WINDOW_VIOLATED')
  } else if (mayEstimate) {
    allowed.push('WINDOW_EXHAUSTED')
    if (op.dependsOn.length) allowed.push('PREDECESSOR_UNKNOWN')
    if (!reasons.includes('WINDOW_EXHAUSTED') && !reasons.includes('PREDECESSOR_UNKNOWN')) return false
  }
  if (!required.every(code => reasons.includes(code)) || !reasons.every(code => allowed.includes(code))) return false
  if (locked) return !manual && slot == null && basis === 'NONE'
  if (manual) return basis === 'MANUAL' && sameOriginal(manual, slot)
  if (op.plannedInterval) return basis === 'UNCHANGED' && sameOriginal(op.plannedInterval, slot)
  if (slot == null) return basis === 'NONE'
  // 估算只核明确给出的窗口和时长，不寻找可用起点。
  return basis === 'EXPLICIT_ESTIMATE' && mayEstimate && contains(input.window!, slot)
    && ticks(slot.end)! - ticks(slot.start)! === BigInt(input.estimateMinutes!) * 600000000n
}

type Member = { rank: number; state: string; resource: WorkOrderResource }
type Queues = Map<string, Map<string, Member>>
function expectPositions(queues: Queues, root: ScheduleWorkOrder, op: Operation, rank: number) {
  if (['COMPLETED', 'CANCELLED'].includes(op.executionState)) return
  const key = [root.rootId, root.snapshotRef.id, op.occurrenceId].map(workOrderId).join('/')
  const state = op.executionState === 'UNKNOWN' ? 'WAITING' : 'LOCKED_IN_EXECUTION'
  for (const pin of op.resources) {
    const id = physical(pin)
    const members = queues.get(id) ?? new Map<string, Member>()
    members.set(key, { rank, state, resource: pin })
    queues.set(id, members)
  }
}

function validQueues(queues: WorkOrderCandidate['queues'], expected: Queues) {
  return list(queues) && queues.length === expected.size && queues.every(q => {
    if (!fields(q, ['resource', 'positions', 'completeForWrite']) || q.completeForWrite !== false
      || !resource(q.resource) || !list(q.positions)) return false
    const id = physical(q.resource), members = expected.get(id)
    if (!members || !expected.delete(id) || q.positions.length !== members.size) return false
    let last = 0
    return q.positions.every((p, index) => {
      if (!fields(p, ['occurrenceKey', 'ordinal', 'state']) || !text(p.occurrenceKey) || p.ordinal !== index + 1) return false
      const parts = p.occurrenceKey.split('/').map(workOrderId)
      if (parts.length !== 3 || parts.includes('')) return false
      const member = members.get(parts.join('/'))
      if (!member || member.rank <= last || member.state !== p.state || (!index && !sameOriginal(q.resource, member.resource))) return false
      last = member.rank
      return true
    })
  })
}

export function sameCandidate(input: WorkOrderIntent, result: WorkOrderCandidate, original: WorkOrderCapture | undefined): boolean {
  if (!original || !validIntent(input) || !fields(result, ['commandId', 'input', 'capture', 'groups', 'queues',
    'algorithm', 'manifestDigest', 'frozenAt', 'eligible', 'canStart']) || !validIntent(result.input)
    || !sameOriginal(input, result.input) || workOrderId(result.commandId) !== workOrderId(input.commandId)
    || result.eligible !== false || result.canStart !== false || result.algorithm !== 'WO_PRIORITY_DUE_ROUTE_PREVIEW_V1'
    || !digest(result.manifestDigest) || !list(result.groups) || result.groups.length !== input.roots.length) return false
  const ids = input.roots.map(r => r.rootId)
  if (!validCapture(original, ids) || !validCapture(result.capture, ids) || !sameOriginal(original, result.capture)
    || workOrderId(input.captureId) !== workOrderId(original.captureId)) return false
  const frozen = ticks(result.frozenAt)
  if (frozen === undefined || frozen < ticks(original.asOf)! || frozen >= ticks(original.expiresAt)!) return false
  const states = resourceStates(original.roots), expected: Queues = new Map()
  const count = original.roots.reduce((sum, r) => sum + r.operations.length, 0)
  const ranks = new Set<number>()
  for (const root of original.roots) {
    const id = workOrderId(root.rootId)
    const choice = input.roots.find(r => workOrderId(r.rootId) === id)!
    const group = result.groups.find(g => workOrderId(g?.rootId) === id)
    if (!group || !fields(group, ['rootId', 'snapshotRef', 'priority', 'items', 'gates'], ['envelope'])
      || !snapshot(group.snapshotRef) || !sameOriginal(root.snapshotRef, group.snapshotRef) || !sameOriginal(root.snapshotRef, choice.snapshotRef)
      || choice.priority !== group.priority || !list(group.items) || group.items.length !== root.operations.length) return false
    const changes = new Map(choice.changes.map(c => [workOrderId(c.occurrenceId), c.interval]))
    for (const op of root.operations) {
      const occurrence = workOrderId(op.occurrenceId)
      const item = group.items.find(i => workOrderId(i?.occurrenceId) === occurrence)
      if (!item || !fields(item, ['occurrenceId', 'rank', 'basis', 'reasons'], ['proposedInterval'])
        || !Number.isInteger(item.rank) || item.rank < 1 || item.rank > count || ranks.has(item.rank)
        || !validItem(item, op, changes.get(occurrence), input, states)) return false
      changes.delete(occurrence)
      ranks.add(item.rank)
      expectPositions(expected, root, op, item.rank)
    }
    if (changes.size || !validEnvelope(root, group)) return false
  }
  return validQueues(result.queues, expected)
}
