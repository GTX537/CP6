import http from '../http'
import { digestValue, sameWorkOrderId } from '@/auth/workOrderIntakeRecovery'

type Proof = { owner: string; id: string; version: string; digest: string }
interface MaterialTarget {
  obligationId: string
  applicationId: string
  selector: string
  binding: { ref: Omit<Proof, 'digest'>; digest: string }
}
export interface ExecutionIntent {
  rootId: string
  snapshotId: string
  snapshotDigest: string
  releaseId: string
  occurrenceId: string
  processId: string
  workOrderNo: string
  generation: string
  identityDomain: string
  expectedRevision: string
  evidenceDigest: string
  source: Proof
  action: string
  mode: string
  good: string
  defect: string
  occurredAt: string
  priorGood: string
  priorDefect: string
  output: string
  targets: MaterialTarget[]
}
export interface ExecutionCommand { operationId: string; intent: ExecutionIntent }
export interface ExecutionRow {
  occurrenceId: string
  processId: string
  processCode: string
  name: string
  state: string
  revision: string
  good: string
  defect: string
  intent: ExecutionIntent | null
}
export interface ExecutionContext {
  rootId: string
  workOrderNo: string
  snapshotId: string
  snapshotDigest: string
  releaseId: string
  operations: ExecutionRow[]
}
export interface ExecutionReceipt extends ExecutionCommand {
  revision: string
  state: string
  good: string
  defect: string
  addedGood: string
  addedDefect: string
  materials: (MaterialTarget & { basis: Proof; previous: Proof | null; quantity: string })[]
  outputs: { occurrenceId: string; outputId: string; basis: Proof; quantity: string; unit: string }[]
}

const path = '/mes/production-results/execution'
const options = { timeout: 480000, handleErrorLocally: true }
export const executionApi = {
  context: (no: string) => http.get<unknown, ExecutionContext>(path + '/' + encodeURIComponent(no), options),
  record: (command: ExecutionCommand) => http.post<unknown, ExecutionReceipt>(path, command, options),
  original: (root: string, id: string) => http.get<unknown, ExecutionReceipt>(path + '/' + root + '/commands/' + id, options),
}

function present(value: unknown, ...keys: string[]) {
  return value !== null && typeof value === 'object' && !Array.isArray(value) && keys.every(k => Object.hasOwn(value, k))
}
const id = (v: unknown) => sameWorkOrderId(v, v)
const text = (v: unknown): v is string => typeof v === 'string' && v.trim() !== ''
const qty = (v: unknown) => text(v) && /^\d{1,13}(\.\d{1,8})?$/.test(v)
const revision = (v: unknown) => text(v) && /^(0|[1-9]\d{0,18})$/.test(v)
const units = (v: string) => BigInt(v.split('.')[0]! + (v.split('.')[1] ?? '').padEnd(8, '0'))
const proof = (v: Proof, owner: string) => present(v, 'owner', 'id', 'version', 'digest') &&
  v.owner === owner && id(v.id) && revision(v.version) && v.version !== '0' && digestValue(v.digest)
function validTarget(m: MaterialTarget) {
  return present(m, 'obligationId', 'applicationId', 'binding', 'selector') && id(m.obligationId) && id(m.applicationId) &&
    present(m.binding, 'ref', 'digest') && digestValue(m.binding.digest) && present(m.binding.ref, 'owner', 'id', 'version') &&
    m.binding.ref.owner === 'MAT' && sameWorkOrderId(m.binding.ref.id, m.obligationId) &&
    revision(m.binding.ref.version) && m.binding.ref.version !== '0' && ['GOOD', 'PROCESSED'].includes(m.selector)
}
function sameTarget(a: MaterialTarget, b: MaterialTarget | undefined) {
  return b !== undefined && validTarget(a) && validTarget(b) && sameWorkOrderId(a.obligationId, b.obligationId) &&
    sameWorkOrderId(a.applicationId, b.applicationId) && a.selector === b.selector &&
    a.binding.digest === b.binding.digest && a.binding.ref.version === b.binding.ref.version
}
const ids = ['rootId', 'snapshotId', 'releaseId', 'occurrenceId', 'processId', 'generation', 'identityDomain'] as const
const texts = ['workOrderNo', 'snapshotDigest', 'expectedRevision', 'evidenceDigest', 'action', 'mode',
  'good', 'defect', 'occurredAt', 'priorGood', 'priorDefect'] as const
function validIntent(i: ExecutionIntent) {
  return present(i, ...ids, ...texts, 'source', 'output', 'targets') && ids.every(k => id(i[k])) && texts.every(k => text(i[k])) &&
    Array.isArray(i.targets) && i.targets.every(validTarget) &&
    new Set(i.targets.map(m => m.obligationId.toLowerCase())).size === i.targets.length &&
    qty(i.priorGood) && qty(i.priorDefect) && (i.output === 'NONE' || i.action === 'COMPLETE' && id(i.output)) &&
    proof(i.source, 'MES_SITE') && digestValue(i.snapshotDigest) && digestValue(i.evidenceDigest) &&
    revision(i.expectedRevision) && qty(i.good) && qty(i.defect) && Number.isFinite(Date.parse(i.occurredAt)) &&
    (i.action === 'REPORT' ? ['CUMULATIVE', 'INCREMENT'].includes(i.mode) && i.expectedRevision !== '0' :
      ['START', 'COMPLETE'].includes(i.action) && i.mode === 'NONE' && i.good === '0' && i.defect === '0' &&
      (i.action === 'START') === (i.expectedRevision === '0'))
}
export function validCommand(c: ExecutionCommand) {
  return present(c, 'operationId', 'intent') && id(c.operationId) && validIntent(c.intent)
}
export function matchesExecution(c: ExecutionCommand, r: ExecutionReceipt) {
  if (!validCommand(c) || !validCommand(r) || !sameWorkOrderId(c.operationId, r.operationId) ||
    !present(r, 'state', 'revision', 'good', 'defect', 'addedGood', 'addedDefect', 'materials', 'outputs') ||
    ![r.good, r.defect, r.addedGood, r.addedDefect].every(qty) || !revision(r.revision) ||
    !Array.isArray(r.materials) || !Array.isArray(r.outputs)) return false
  const a = c.intent, b = r.intent
  if (!ids.every(k => sameWorkOrderId(a[k], b[k])) || !texts.every(k => a[k] === b[k]) ||
    !sameWorkOrderId(a.source.id, b.source.id) || a.source.version !== b.source.version || a.source.digest !== b.source.digest ||
    BigInt(r.revision) !== BigInt(a.expectedRevision) + 1n || r.state !== (a.action === 'COMPLETE' ? 'ENDED' : 'RUNNING') ||
    (a.output === 'NONE' ? b.output !== 'NONE' : !sameWorkOrderId(a.output, b.output)) ||
    a.targets.length !== b.targets.length || !a.targets.every((m, index) => sameTarget(m, b.targets[index])) ||
    units(r.addedGood) + units(a.priorGood) !== units(r.good) ||
    units(r.addedDefect) + units(a.priorDefect) !== units(r.defect)) return false
  if (a.action === 'REPORT') {
    const cumulative = a.mode === 'CUMULATIVE'
    if (units(a.good) !== units(cumulative ? r.good : r.addedGood) ||
      units(a.defect) !== units(cumulative ? r.defect : r.addedDefect)) return false
  } else if (units(r.addedGood) || units(r.addedDefect) || a.action === 'START' && (units(r.good) || units(r.defect))) return false
  return r.materials.length === (a.action === 'START' ? 0 : a.targets.length) &&
    r.materials.every((m, index) => sameTarget(m, a.targets[index]) && present(m, 'basis', 'previous', 'quantity') &&
      proof(m.basis, 'MES_EXEC') &&
      (m.previous === null ? m.basis.version === '1' : proof(m.previous, 'MES_EXEC') &&
        sameWorkOrderId(m.previous.id, m.basis.id) && BigInt(m.previous.version) + 1n === BigInt(m.basis.version)) &&
      qty(m.quantity) &&
      units(m.quantity) === units(r.good) + (m.selector === 'GOOD' ? 0n : units(r.defect))) &&
    r.outputs.length === (a.output === 'NONE' ? 0 : 1) && r.outputs.every(o => a.action === 'COMPLETE' &&
      present(o, 'occurrenceId', 'outputId', 'basis', 'quantity', 'unit') && sameWorkOrderId(o.occurrenceId, a.occurrenceId) &&
      sameWorkOrderId(a.output, o.outputId) && proof(o.basis, 'MES-EXEC') && sameWorkOrderId(o.basis.id, c.operationId) &&
      qty(o.quantity) && o.quantity === r.good && text(o.unit))
}
export function currentContext(no: string, c: ExecutionContext) {
  if (!present(c, 'rootId', 'snapshotId', 'releaseId', 'workOrderNo', 'snapshotDigest', 'operations') ||
    !text(no) || c.workOrderNo !== no || !id(c.rootId) || !id(c.snapshotId) || !id(c.releaseId) ||
    !digestValue(c.snapshotDigest) || !Array.isArray(c.operations) || !c.operations.length) return false
  const seen = new Set<string>()
  return c.operations.every(row => {
    if (!present(row, 'occurrenceId', 'processId', 'name', 'processCode', 'revision', 'good', 'defect', 'state', 'intent') ||
      !id(row.occurrenceId) || !id(row.processId) || !text(row.name) || !text(row.processCode) ||
      !revision(row.revision) || !qty(row.good) || !qty(row.defect) || !['READY', 'RUNNING', 'ENDED'].includes(row.state) ||
      seen.has(row.occurrenceId.toLowerCase()) || (row.state === 'READY') !== (row.revision === '0')) return false
    seen.add(row.occurrenceId.toLowerCase())
    const i = row.intent
    return i === null || validIntent(i) && i.workOrderNo === no && i.expectedRevision === row.revision &&
      i.priorGood === row.good && i.priorDefect === row.defect &&
      sameWorkOrderId(i.occurrenceId, row.occurrenceId) && sameWorkOrderId(i.processId, row.processId) &&
      sameWorkOrderId(i.rootId, c.rootId) && sameWorkOrderId(i.snapshotId, c.snapshotId) &&
      i.snapshotDigest === c.snapshotDigest && sameWorkOrderId(i.releaseId, c.releaseId) &&
      (row.state === 'READY' ? i.action === 'START' : row.state === 'RUNNING' && i.action !== 'START')
  })
}

export function reflectsReceipt(c: ExecutionContext, r: ExecutionReceipt) {
  const i = r.intent
  const row = c.operations.find(v => sameWorkOrderId(v.occurrenceId, i.occurrenceId))
  if (!row || !sameWorkOrderId(c.rootId, i.rootId) || !sameWorkOrderId(c.snapshotId, i.snapshotId) ||
    c.snapshotDigest !== i.snapshotDigest || !sameWorkOrderId(c.releaseId, i.releaseId) ||
    !sameWorkOrderId(row.processId, i.processId)) return false
  return row.revision === r.revision
    ? row.good === r.good && row.defect === r.defect && row.state === r.state
    : r.state !== 'ENDED' && BigInt(row.revision) > BigInt(r.revision)
}
