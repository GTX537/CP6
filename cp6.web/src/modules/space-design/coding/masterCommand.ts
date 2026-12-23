import { onBeforeUnmount, shallowRef, watch, type Ref } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import type { IApplySpaceLayoutCommandBatchResponse, IApplySpaceElementCommandBatchResponse,
  IApplySpaceLocationCodesResponse, IPreviewSpaceLocationCodesResponse, IPreviewSpaceLocationCodesRequest,
} from '../../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'
import type { LocationCodingEnvelope } from '@/api/space/designCoding'
import type { EditorCommandEnvelope } from '@/api/space/designElements'
import type { LayoutCommandEnvelope } from '@/api/space/designLayout'

type Scope = { version: string; floor: string }
export type MasterRequest = { elements: EditorCommandEnvelope; layout?: never } |
  { layout: LayoutCommandEnvelope; elements?: never }
export type MasterResponse = IApplySpaceElementCommandBatchResponse | IApplySpaceLayoutCommandBatchResponse
export type MasterProposal = {
  modelVersionId: string; floorLogicalId: string; commandBatchId: string
  baseFloorRevision: number; baseContentRevision: number; proposalHash: string
  publishedLocationCount?: number
  changes: { kind: string; logicalId: string; before?: string | null; after: string; reference?: string | null; conflict?: string | null; published?: boolean }[]
  expected: MasterResponse
}
type Body = LocationCodingEnvelope | (MasterRequest & { proposalHash: string })
export type PendingCommand = Scope & {
  stamp: string; kind: 'coding' | 'master'; body: Body; expected: unknown
  phase: 'UNKNOWN' | 'ROLLED_BACK' | 'CONFLICT' | 'UNREGISTERED'
}
type Api = {
  post: (scope: Scope, kind: PendingCommand['kind'], body: Body) => Promise<unknown>
  get: (scope: Scope, batch: string) => Promise<unknown>
  resolve?: (scope: Scope, batch: string) => Promise<unknown>
}
const object = (x: unknown): x is Record<string, unknown> => typeof x === 'object' && x !== null && !Array.isArray(x)
const text = (x: unknown): x is string => typeof x === 'string' && !!x.trim()
const id = (x: unknown) => text(x) && /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(x) &&
  x !== '00000000-0000-0000-0000-000000000000' ? x.toLowerCase() : ''
const sameId = (x: unknown, y: unknown) => !!id(x) && id(x) === id(y)
const hash = (x: unknown) => text(x) && /^[\da-f]{64}$/.test(x)
const natural = (x: unknown): x is number => typeof x === 'number' && Number.isSafeInteger(x) && x >= 0
const positive = (x: unknown) => natural(x) && x > 0
const required = (x: unknown, names: string[]) => object(x) && names.every(k =>
  Object.hasOwn(x, k) && x[k] != null && (typeof x[k] !== 'string' || text(x[k])) &&
  (typeof x[k] !== 'number' || Number.isFinite(x[k])))
const nullableCode = (value: unknown) => value == null || text(value)
const itemValid = (x: unknown) => object(x) &&
  required(x, ['locationLogicalId', 'rackLogicalId', 'rackCode', 'columnNo', 'levelNo', 'depthNo', 'decision', 'reason']) &&
  !!id(x.locationLogicalId) && !!id(x.rackLogicalId) && text(x.rackCode) && text(x.reason) &&
  (!!id(x.ruleId) || x.ruleId == null && (x.decision === 'protected' || x.decision === 'conflict' && ['missing-rule', 'invalid-rule'].includes(x.reason))) &&
  positive(x.columnNo) && positive(x.levelNo) && positive(x.depthNo) && nullableCode(x.currentCode) &&
  (x.decision === 'conflict' || x.decision === 'protected' && nullableCode(x.proposedCode) ||
    (x.decision === 'modify' || x.decision === 'unchanged') && text(x.proposedCode) && x.proposedCode.length <= 100)

export function checkCoding(scope: Scope, input: IPreviewSpaceLocationCodesRequest, raw: unknown): raw is IPreviewSpaceLocationCodesResponse {
  if (!object(raw) || raw.schemaVersion !== 1 || input.schemaVersion !== 1 ||
    !sameId(raw.modelVersionId, scope.version) || !sameId(raw.floorLogicalId, scope.floor) ||
    !['fill-empty', 'rebuild'].includes(input.mode) || input.mode !== raw.mode ||
    !(input.scopeZoneLogicalId == null && raw.scopeZoneLogicalId == null || sameId(raw.scopeZoneLogicalId, input.scopeZoneLogicalId)) ||
    !natural(raw.baseFloorRevision) || raw.baseFloorRevision !== input.expectedFloorRevision ||
    !natural(raw.baseContentRevision) || raw.baseContentRevision !== input.expectedContentRevision ||
    !hash(raw.proposalHash) || !hash(raw.ruleSetHash) || !Array.isArray(raw.rules) || !Array.isArray(raw.items)) return false
  const rules = new Set<string>()
  for (const rule of raw.rules) {
    if (!object(rule) || !id(rule.ruleId) || rules.has(id(rule.ruleId)) || !text(rule.ruleName) ||
      !hash(rule.ruleHash) || !natural(rule.scopeType) || rule.scopeType > 2 ||
      (rule.scopeType === 0 ? rule.scopeId != null : !id(rule.scopeId))) return false
    rules.add(id(rule.ruleId))
  }
  const locations = new Set<string>()
  for (const item of raw.items) {
    if (!itemValid(item) || item.ruleId != null && !rules.has(id(item.ruleId)) || locations.has(id(item.locationLogicalId))) return false
    locations.add(id(item.locationLogicalId))
  }
  const count = (d: string) => (raw.items as { decision: string }[]).filter(x => x.decision === d).length
  return raw.changedCount === count('modify') && raw.unchangedCount === count('unchanged') && raw.protectedCount === count('protected')
}

function envelope(body: Body) {
  return 'mode' in body ? body : body.elements ?? body.layout
}

function validMasterResult(input: MasterRequest, result: Record<string, unknown>, preview: boolean) {
  const commands = (input.layout ?? input.elements).commands
  const applied = input.layout ? result.appliedCommands : result.affectedObjects
  if (!Array.isArray(commands) || !commands.length || !Array.isArray(applied) ||
      input.layout && applied.length !== commands.length) return false
  for (const item of applied) {
    if (!required(item, ['commandId', 'targetLogicalId', 'type']) || !commands.some(c =>
      sameId(c.commandId, item.commandId) && sameId(c.targetLogicalId, item.targetLogicalId) && c.type === item.type)) return false
    if (!input.layout && (!Array.isArray(item.attributes) || !sameId(item.element?.revision?.logicalId, item.targetLogicalId))) return false
  }
  const groups = ['affectedRacks', 'affectedRackLevels', 'affectedLocations']
  if (input.layout) groups.push('affectedZones', 'affectedAisles')
  const seen = new Set<string>()
  for (const name of groups) {
    const rows = result[name]
    if (!Array.isArray(rows)) return false
    for (const row of rows) {
      const rev = row?.revision
      const logical = id(rev?.logicalId)
      if (!logical || seen.has(logical) || !id(rev.revisionId) || !text(rev.lifecycleState) ||
          !(preview && rev.rowVersion === '' || text(rev.rowVersion))) return false
      seen.add(logical)
    }
  }
  return true
}

export function checkMaster(scope: Scope, input: MasterRequest, raw: unknown): raw is MasterProposal {
  const request = input.elements ?? input.layout
  if (!object(raw) || !sameId(raw.modelVersionId, scope.version) || !sameId(raw.floorLogicalId, scope.floor) ||
    !sameId(raw.commandBatchId, request.commandBatchId) || !hash(raw.proposalHash) ||
    !natural(raw.baseContentRevision) || raw.baseContentRevision !== request.expectedContentRevision ||
    !natural(raw.baseFloorRevision) || raw.baseFloorRevision !== request.expectedFloorRevision ||
    !Array.isArray(raw.changes) || !object(raw.expected) || !sameId(raw.expected.commandBatchId, raw.commandBatchId) ||
    raw.expected.floorRevision !== raw.baseFloorRevision + 1 || raw.expected.versionContentRevision !== raw.baseContentRevision + 1 ||
    raw.expected.idempotentReplay !== false || !validMasterResult(input, raw.expected, true)) return false
  const published = new Set<string>()
  const valid = raw.changes.every(change => {
    if (!object(change) || !id(change.logicalId) || !text(change.kind) || !text(change.after) ||
        !nullableCode(change.reference) || !nullableCode(change.conflict)) return false
    if (Object.hasOwn(change, 'published') && typeof change.published !== 'boolean') return false
    if (change.published) {
      if (change.kind !== 'SpaceLocationRevision' || !text(change.reference) || published.has(id(change.logicalId))) return false
      published.add(id(change.logicalId))
    }
    try {
      const after = JSON.parse(change.after)
      const before = change.before == null ? null : JSON.parse(String(change.before))
      return sameId(after.LogicalId, change.logicalId) && (before == null || sameId(before.LogicalId, change.logicalId))
    } catch { return false }
  })
  return valid && (raw.publishedLocationCount === published.size ||
    !Object.hasOwn(raw, 'publishedLocationCount') && raw.changes.every(x => !Object.hasOwn(x, 'published')))
}

function sameTree(a: unknown, b: unknown, name = ''): boolean {
  if (a == null || b == null) return a == null && b == null
  if (Array.isArray(a)) return Array.isArray(b) && a.length === b.length && a.every((v, i) => sameTree(v, b[i]))
  if (object(a)) {
    if (!object(b)) return false
    if (a.rowVersion && !sameId(a.revisionId, b.revisionId)) return false
    return [...new Set([...Object.keys(a), ...Object.keys(b)])].every(k => sameTree(a[k], b[k], k))
  }
  if (name === 'idempotentReplay') return typeof a === 'boolean' && typeof b === 'boolean'
  // 写入才生成数据库并发标记及新增修订的物理行号。命令和逻辑标识仍须相等。
  if (name === 'rowVersion') return text(b) && /^[A-Za-z0-9+/]+={0,2}$/.test(b)
  if (name === 'manualCorrectionUpdatedAtUtc') return text(a) && text(b) && Number.isFinite(Date.parse(a)) && Number.isFinite(Date.parse(b))
  if (name === 'revisionId' || name === 'elementRevisionId' || name === 'id') return !!id(a) && !!id(b)
  if (/Id$/.test(name) && id(a)) return sameId(a, b)
  return a === b && (typeof a !== 'number' || Number.isFinite(a))
}

export function matchesResult(pending: PendingCommand, value: unknown): boolean {
  const original = pending.expected
  if (!object(original) || !object(value) || !object(pending.body) || !hash(pending.body.proposalHash)) return false
  const input = envelope(pending.body)
  if (!input || !id(input.leaseId) || !id(input.clientInstanceId) ||
      !natural(input.expectedContentRevision) || !natural(input.expectedFloorRevision)) return false
  for (const response of [original, value]) {
    if (!required(response, ['commandBatchId', 'versionContentRevision', 'floorRevision', 'idempotentReplay']) ||
      !sameId(response.commandBatchId, input.commandBatchId) || response.floorRevision !== input.expectedFloorRevision + 1 ||
      response.versionContentRevision !== input.expectedContentRevision + 1 || typeof response.idempotentReplay !== 'boolean') return false
    if (pending.kind === 'coding') {
      if (response.proposalHash !== pending.body.proposalHash || !positive(response.appliedCount) ||
        !Array.isArray(response.appliedItems) || response.appliedCount !== response.appliedItems.length ||
        !response.appliedItems.every(x => itemValid(x) && x.decision === 'modify')) return false
    } else if ('mode' in pending.body || !validMasterResult(pending.body, response, response === original)) return false
  }
  return sameTree(original, value)
}

export function expectedCoding(body: LocationCodingEnvelope, proposal: IPreviewSpaceLocationCodesResponse): IApplySpaceLocationCodesResponse {
  if (proposal.items.some(x => x.decision === 'conflict') || body.proposalHash !== proposal.proposalHash)
    throw new Error('请先解决编码冲突并重新预览')
  return {
    commandBatchId: body.commandBatchId, floorRevision: proposal.baseFloorRevision + 1,
    versionContentRevision: proposal.baseContentRevision + 1, proposalHash: proposal.proposalHash,
    appliedCount: proposal.changedCount, appliedItems: proposal.items.filter(x => x.decision === 'modify'), idempotentReplay: false,
  }
}

const prefix = 'cp6.space.master.v1.'
export function useMasterCommand(version: Ref<string>, floor: Ref<string>, api: Api) {
  const pending = shallowRef<PendingCommand | null>(null)
  const comparison = shallowRef<Body | null>(null)
  let generation = 0
  const scope = () => ({ version: id(version.value), floor: id(floor.value) })
  const slot = (s: Scope) => prefix + s.version + '.' + s.floor
  function restore() {
    generation++
    pending.value = null
    comparison.value = null
    const stamp = identityStamp()
    for (let i = sessionStorage.length - 1; i >= 0; i--) {
      const storageKey = sessionStorage.key(i)
      if (!storageKey?.startsWith(prefix)) continue
      const stored: PendingCommand = JSON.parse(sessionStorage.getItem(storageKey)!)
      if (stored.stamp !== stamp) sessionStorage.removeItem(storageKey)
      else if (sameId(stored.version, version.value) && sameId(stored.floor, floor.value)) {
        if (storageKey === slot(scope())) pending.value = stored
        if (storageKey === slot(scope()) + '.comparison') comparison.value = stored.body
      }
    }
  }
  function save(record: PendingCommand) {
    const raw = JSON.stringify(record)
    sessionStorage.setItem(slot(record), raw)
    pending.value = JSON.parse(raw) as PendingCommand
  }
  function clear() {
    generation++
    if (pending.value) sessionStorage.removeItem(slot(pending.value))
    pending.value = null
  }
  function ticket() {
    const n = ++generation
    const stamp = identityStamp()
    const objectKey = slot(scope())
    return () => n === generation && stamp === identityStamp() && objectKey === slot(scope())
  }
  async function execute(record: PendingCommand, lookup: boolean) {
    const command = envelope(record.body)
    if (!command || !id(command.commandBatchId) || record.stamp !== identityStamp() ||
        slot(record) !== slot(scope()) || !id(record.floor) || !id(record.version)) throw new Error('原命令身份不匹配')
    const current = ticket()
    // 先同步落盘。写入失败时请求不得离开页面。
    if (!lookup || record.phase === 'UNREGISTERED') save({ ...record, phase: 'UNKNOWN' })
    const snapshot = pending.value!
    let response: unknown
    try {
      response = lookup ? await api.get(scope(), command.commandBatchId) : await api.post(scope(), record.kind, snapshot.body)
    } catch (error) {
      if (!current()) throw new Error('已切换编辑对象')
      if (object(error) && object(error.response) && object(error.response.data)) {
        const status = error.response.status
        const code = error.response.data.code
        const action = object(error.response.data.recovery) ? error.response.data.recovery.action : null
        if (lookup) {
          // 404 也可能是撤权。核对只在当前页面有效，刷新后仍须先查回。
          if (snapshot.phase === 'UNKNOWN' && status === 404 && code === 404 &&
              error.response.data.message === 'RESOURCE_NOT_FOUND' && api.resolve) {
            const reply = await api.resolve(scope(), command.commandBatchId)
            if (!current() || pending.value !== snapshot) throw new Error('已切换编辑对象')
            if (object(reply) && required(reply, ['modelVersionId', 'floorLogicalId', 'commandBatchId', 'registration']) &&
                sameId(reply.modelVersionId, record.version) && sameId(reply.floorLogicalId, record.floor) &&
                sameId(reply.commandBatchId, command.commandBatchId) && reply.registration === 'NOT_REGISTERED')
              pending.value = { ...snapshot, phase: 'UNREGISTERED' }
          }
        } else if (status === 409 && action === 'create-new-command-batch')
          save({ ...record, phase: 'CONFLICT' })
        else if (status === 403 && code === 'SPACE_PERMISSION_DENIED' ||
            status === 503 && (code === 'TECHNICAL_RETRY' || code === 'SPACE_AUTHORITY_UNAVAILABLE') ||
            status === 409 && code === 'SPACE_COMMAND_CONFLICT' && action === 'reload-floor-scene' ||
            status === 409 && ['retry-command-batch', 'preview-master-again', 'preview-location-codes-again'].includes(String(action)) ||
            [400, 409, 422].includes(Number(status)) && text(code) &&
            ['SPACE_CODING_PROPOSAL_STALE', 'SPACE_FLOOR_REVISION_CONFLICT', 'SPACE_VERSION_CONFLICT',
              'SPACE_EDIT_LEASE_LOST', 'SPACE_LOCATION_REFERENCED', 'SOURCE_VERSION_FROZEN', 'SPACE_REQUEST_INVALID',
              'SPACE_SOURCE_PREDECESSOR_CONFLICT', 'SPACE_SOURCE_REVISION_EXHAUSTED', 'SPACE_CODING_RULE_INVALID',
              'SPACE_CONCURRENCY_CONFLICT', 'SPACE_VERSION_STATE_INVALID'].includes(code))
          save({ ...record, phase: 'ROLLED_BACK' })
      }
      throw error
    }
    if (!current() || pending.value !== snapshot || !matchesResult(snapshot, response))
      throw new Error('结果与原命令不一致，保留原编号等待查回')
    clear()
    return response
  }
  function send(kind: PendingCommand['kind'], body: Body, expected: unknown) {
    if (pending.value) throw new Error('请先处理原命令')
    return execute({ ...scope(), stamp: identityStamp(), phase: 'UNKNOWN', kind, body, expected }, false)
  }
  function recover() {
    if (!pending.value) throw new Error('没有可恢复的命令')
    return execute(pending.value, pending.value.phase !== 'ROLLED_BACK')
  }
  function retryUnregistered() {
    if (pending.value?.phase !== 'UNREGISTERED') throw new Error('请先核对原命令的登记情况')
    return execute(pending.value, false)
  }
  function endUnregistered(confirm: () => boolean) {
    const record = pending.value
    if (record?.phase !== 'UNREGISTERED' || record.stamp !== identityStamp() || !confirm() ||
        pending.value !== record || record.stamp !== identityStamp() || slot(record) !== slot(scope())) return false
    sessionStorage.setItem(slot(record) + '.comparison', JSON.stringify({
      stamp: record.stamp, version: record.version, floor: record.floor, body: record.body,
    }))
    comparison.value = record.body
    clear()
    return true
  }
  function discard() {
    if (pending.value?.phase === 'UNKNOWN' || pending.value?.phase === 'UNREGISTERED')
      throw new Error('请先按原编号查回或确认结束未登记的操作')
    clear()
  }
  watch([version, floor], restore, { immediate: true, flush: 'sync' })
  window.addEventListener(AUTH_EVENT, restore)
  onBeforeUnmount(() => { generation++; window.removeEventListener(AUTH_EVENT, restore) })
  return { pending, comparison, send, recover, retryUnregistered, endUnregistered, discard, ticket, scope }
}
