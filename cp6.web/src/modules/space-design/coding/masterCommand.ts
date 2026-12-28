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
  publishedLocationCount: number
  changes: { kind: string; logicalId: string; before?: string | null; after: string; reference?: string | null; conflict?: string | null; published: boolean }[]
  expected: MasterResponse
}
type Body = LocationCodingEnvelope | (MasterRequest & { proposalHash: string })
export type PendingCommand = Scope & {
  stamp: string; kind: 'coding' | 'master'; body: Body; expected: unknown
  sequence?: string
  unresolved?: boolean
  phase: 'UNKNOWN' | 'ROLLED_BACK' | 'CONFLICT' | 'UNREGISTERED'
}
type Api = {
  post: (scope: Scope, kind: PendingCommand['kind'], body: Body) => Promise<unknown>
  get: (scope: Scope, batch: string) => Promise<unknown>
  resolve: (scope: Scope, batch: string, body: Body) => Promise<unknown>
  context: (scope: Scope) => Promise<unknown>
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
    if (!Object.hasOwn(change, 'published') || typeof change.published !== 'boolean') return false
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
  return valid && Object.hasOwn(raw, 'publishedLocationCount') && raw.publishedLocationCount === published.size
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

const prefix = 'cp6.space.master.v2.'
const storageFailure = '本机存储不可用或存档损坏，请检查浏览器存储空间并刷新，保留原编号'
const lockFailure = '页面锁不可用，请使用支持页面锁的浏览器并关闭其他编辑页后重试'
const queryFailure = '查询失败，请检查网络和读取权限后刷新，保留原编号'
const changed = '设计对象或其他页面的操作已变化，请核对最新楼层并重新预览'
const checkLifetimeMs = 30_000
const refusalCodes = [
  'SPACE_CODING_PROPOSAL_STALE', 'SPACE_FLOOR_REVISION_CONFLICT', 'SPACE_VERSION_CONFLICT',
  'SPACE_EDIT_LEASE_LOST', 'SPACE_LOCATION_REFERENCED', 'SOURCE_VERSION_FROZEN', 'SPACE_REQUEST_INVALID',
  'SPACE_SOURCE_PREDECESSOR_CONFLICT', 'SPACE_SOURCE_REVISION_EXHAUSTED', 'SPACE_CODING_RULE_INVALID',
  'SPACE_CONCURRENCY_CONFLICT', 'SPACE_VERSION_STATE_INVALID', 'SPACE_CODING_CONFLICT',
]
function rejection(error: unknown): PendingCommand['phase'] {
  if (!object(error) || !object(error.response) || !object(error.response.data)) return 'UNKNOWN'
  const { status, data } = error.response
  const action = object(data.recovery) ? data.recovery.action : null
  const code = data.code
  if (status === 409 && action === 'create-new-command-batch') return 'CONFLICT'
  if (status === 403 && code === 'SPACE_PERMISSION_DENIED' ||
      status === 503 && (code === 'TECHNICAL_RETRY' || code === 'SPACE_AUTHORITY_UNAVAILABLE') ||
      status === 409 && code === 'SPACE_COMMAND_CONFLICT' && action === 'reload-floor-scene' ||
      status === 409 && ['retry-command-batch', 'preview-master-again', 'preview-location-codes-again'].includes(String(action)) ||
      [400, 409, 422].includes(Number(status)) && text(code) && refusalCodes.includes(code)) return 'ROLLED_BACK'
  return 'UNKNOWN'
}

type Target = { owner: string; floorRevision: number; contentRevision: number }
export function useMasterCommand(version: Ref<string>, floor: Ref<string>, api: Api) {
  const pending = shallowRef<PendingCommand | null>(null)
  const comparison = shallowRef<Body | null>(null)
  const notice = shallowRef('')
  const reason = shallowRef('')
  const verifiedPending = shallowRef(false)
  const ready = shallowRef(false)
  const synchronized = shallowRef(0)
  const stale = shallowRef(false)
  let generation = 0
  let stamp = ''
  let key = ''
  let raw: string | null = null
  let restoring: Promise<void>
  const scope = () => ({ version: id(version.value), floor: id(floor.value) })
  const slot = (s: Scope) => s.version + '.' + s.floor
  function fail(message: string): never {
    notice.value = message
    throw new Error(message)
  }
  function storage<T>(run: () => T): T {
    try { return run() } catch { return fail(storageFailure) }
  }
  function ticket() {
    const n = ++generation
    const identity = storage(identityStamp)
    const objectId = slot(scope())
    return () => n === generation && identity === storage(identityStamp) && objectId === slot(scope())
  }
  async function target(s: Scope, check: () => void): Promise<Target> {
    const value = await api.context(s).catch(() => null)
    check()
    if (!object(value) || !id(value.tenantId) || !id(value.actorId) ||
        !sameId(value.modelVersionId, s.version) || !sameId(value.floorLogicalId, s.floor) ||
        !natural(value.floorRevision) || !natural(value.contentRevision)) return fail(queryFailure)
    return { owner: prefix + id(value.tenantId) + '.' + id(value.actorId) + '.' + slot(s),
      floorRevision: value.floorRevision, contentRevision: value.contentRevision }
  }
  async function locked<T>(name: string, run: () => Promise<T>): Promise<T> {
    let entered = false
    try {
      return await navigator.locks.request(name, { mode: 'exclusive', ifAvailable: true }, async lock => {
        if (!lock) return fail(lockFailure)
        entered = true
        return run()
      })
    } catch (error) {
      if (!entered) return fail(lockFailure)
      throw error
    }
  }
  function readLegacy(name: string, owner: string): PendingCommand | null {
    const data = storage(() => sessionStorage.getItem(name))
    if (!data) return null
    const old = storage(() => JSON.parse(data)) as PendingCommand
    if (!object(old)) return fail(storageFailure)
    if (old.stamp !== owner || !sameId(old.version, version.value) || !sameId(old.floor, floor.value)) return null
    return old
  }
  // 旧版只有登录轮次，没有可独立验证的租户和人员标识。仅为仍在同一轮登录的本人迁入。
  async function migrate(name: string, current: () => boolean) {
    const legacy = 'cp6.space.master.v1.' + slot(scope())
    if (!storage(() => sessionStorage.getItem(legacy) || sessionStorage.getItem(legacy + '.comparison'))) return
    await locked(name, async () => {
      for (const suffix of ['', '.comparison']) {
        if (!current()) return
        const old = readLegacy(legacy + suffix, stamp)
        if (!old) continue
        const existing = storage(() => localStorage.getItem(name + suffix))
        const migrated = suffix ? { body: old.body } :
          { ...old, stamp: name, phase: 'UNKNOWN', unresolved: true, sequence: crypto.randomUUID() }
        if (existing && JSON.stringify(storage(() => JSON.parse(existing)).body) !== JSON.stringify(old.body)) {
          if (!suffix) notice.value = '本机与旧标签页的原编号不同，请先核对本机记录，办结后刷新本页核对旧编号'
          continue
        }
        if (!existing) storage(() => localStorage.setItem(name + suffix, JSON.stringify(migrated)))
        storage(() => sessionStorage.removeItem(legacy + suffix))
      }
    })
  }
  async function restore() {
    const start = ++generation
    verifiedPending.value = false
    ready.value = false
    key = ''
    raw = null
    pending.value = null
    comparison.value = null
    notice.value = reason.value = ''
    synchronized.value++
    const s = scope()
    if (!s.version || !s.floor) return
    try {
      stamp = storage(identityStamp)
      const current = () => generation === start && stamp === storage(identityStamp) && slot(scope()) === slot(s)
      const { owner } = await target(s, () => { if (!current()) throw new Error(changed) })
      if (!current()) return
      key = owner
      await migrate(owner, current)
      if (!current()) return
      raw = storage(() => localStorage.getItem(owner))
      if (raw !== null) {
        const saved: PendingCommand = storage(() => JSON.parse(raw!))
        if (!saved || saved.stamp !== owner || !sameId(saved.version, s.version) || !sameId(saved.floor, s.floor) ||
            !id(saved.sequence) || !object(saved.body) || !id(envelope(saved.body)?.commandBatchId) || !hash(saved.body.proposalHash) ||
            !['master', 'coding'].includes(saved.kind) || !['UNKNOWN', 'CONFLICT', 'ROLLED_BACK'].includes(saved.phase) ||
            saved.unresolved !== (saved.phase === 'UNKNOWN')) return fail(storageFailure)
        pending.value = { ...saved, stamp }
      }
      const prior = storage(() => localStorage.getItem(owner + '.comparison'))
      if (prior) comparison.value = storage(() => JSON.parse(prior).body)
      ready.value = true
      synchronized.value++
    } catch {
      // 失败原因在锁、存储和查询边界分别记录。过期请求不能覆盖新页面。
      if (start === generation && !notice.value) notice.value = storageFailure
    }
  }
  function reload() { restoring = restore() }
  function synchronize(event: StorageEvent) {
    if (event.key === null || event.key === key || event.key === key + '.comparison' ||
        stamp !== storage(identityStamp)) {
      reload()
      stale.value = true
    }
  }
  function save(record: PendingCommand) {
    // 登录轮次只用于本页响应校验。持久记录按服务端确认的租户、人员、版本和楼层隔离。
    const data = JSON.stringify({ ...record, stamp: key, sequence: crypto.randomUUID() })
    storage(() => localStorage.setItem(key, data))
    raw = data
    pending.value = { ...JSON.parse(data), stamp }
  }
  function clear() {
    storage(() => localStorage.removeItem(key))
    verifiedPending.value = false
    raw = null
    pending.value = null
    reason.value = ''
    generation++
  }
  function sameArchive(saved: PendingCommand, value: PendingCommand | null) {
    return value && value.stamp === stamp && value.kind === saved.kind &&
      sameId(value.version, version.value) && sameId(value.floor, floor.value) &&
      sameId(saved.sequence, value.sequence) &&
      sameId(envelope(saved.body).commandBatchId, envelope(value.body).commandBatchId) &&
      JSON.stringify(saved.expected) === JSON.stringify(value.expected)
  }
  async function prepare(record: PendingCommand | null, reading = false) {
    const n = generation
    await restoring
    if (n !== generation || pending.value !== record) throw new Error(changed)
    if (!ready.value || !key) return fail(notice.value || queryFailure)
    const name = key
    const archive = raw
    const original = record && JSON.stringify(record.body)
    const saved: PendingCommand | null = archive && record ? storage(() => JSON.parse(archive)) : null
    const current = ticket()
    verifiedPending.value = false
    notice.value = ''
    const check = () => {
      if (!current() || stamp !== storage(identityStamp) || key !== name) throw new Error(changed)
      if (storage(() => localStorage.getItem(name)) !== raw ||
          record && (JSON.stringify(record.body) !== original || JSON.stringify(pending.value?.body) !== original ||
            !saved || saved.stamp !== name || JSON.stringify(saved.body) !== original ||
            reading && (archive !== raw || !sameArchive(saved, pending.value)))) {
        reload()
        stale.value = true
        notice.value = changed
        throw new Error(changed)
      }
    }
    return { name, check }
  }
  async function operate<T>(record: PendingCommand | null, run: (check: () => void) => Promise<T>): Promise<T> {
    const { name, check } = await prepare(record)
    return locked(name, async () => {
      check()
      return run(check)
    })
  }
  function complete(record: PendingCommand, result: unknown, check: () => void) {
    check()
    if (!matchesResult(record, result)) throw new Error('结果与原命令不一致，保留原编号等待查回')
    clear()
    return result
  }
  async function write(record: PendingCommand, check: () => void) {
    const earlier = record.unresolved
    save({ ...record, phase: 'UNKNOWN', unresolved: true })
    const snapshot = pending.value!
    let response: unknown
    try {
      response = await api.post(scope(), snapshot.kind, snapshot.body)
    } catch (error) {
      check()
      // 后一次拒绝只能证明本次未生效。旧请求可能仍在途中，不能据此开放放弃或换号。
      const phase = rejection(error)
      if (!earlier && phase !== 'UNKNOWN') save({ ...snapshot, phase, unresolved: false })
      throw error
    }
    return complete(snapshot, response, check)
  }
  function send(kind: PendingCommand['kind'], body: Body, expected: unknown) {
    if (pending.value) throw new Error('请先处理原命令')
    const s = scope()
    const input = JSON.parse(JSON.stringify({ ...s, kind, body, expected })) as PendingCommand
    return operate(null, async check => {
      const command = envelope(input.body)
      if (!command || !id(command.commandBatchId) || !hash(input.body.proposalHash)) throw new Error('原命令身份不匹配')
      const latest = await target(s, check)
      check()
      if (key !== latest.owner || command.expectedFloorRevision !== latest.floorRevision ||
          command.expectedContentRevision !== latest.contentRevision) {
        stale.value = true
        return fail(changed)
      }
      return write({ ...input, stamp, phase: 'UNKNOWN', unresolved: false }, check)
    })
  }
  async function registration(record: PendingCommand, check: () => void) {
    const batch = envelope(record.body).commandBatchId
    const started = Date.now()
    const reply = await api.resolve(scope(), batch, record.body).catch(() => null)
    check()
    if (Date.now() - started > checkLifetimeMs || !object(reply) ||
        !required(reply, ['modelVersionId', 'floorLogicalId', 'commandBatchId', 'registration', 'assessment']) ||
        !sameId(reply.modelVersionId, record.version) || !sameId(reply.floorLogicalId, record.floor) ||
        !sameId(reply.commandBatchId, batch)) return fail(queryFailure)
    if (reply.registration === 'REGISTERED' && reply.reason == null) {
      if (reply.assessment === 'DIFFERENT') return 'DIFFERENT'
      if (reply.assessment === 'MATCH') return 'MATCH'
    }
    if (reply.registration === 'NOT_REGISTERED') {
      if (reply.assessment === 'ALLOWED_NOW' && reply.reason == null) return 'ABSENT'
      if (reply.assessment === 'UNKNOWN' && reply.reason == null)
        return fail('当前无法判断能否登记，请保留原编号并稍后查回')
      if (reply.assessment === 'WOULD_REJECT' && text(reply.reason) && /^([A-Z][A-Z0-9_]+)$/.test(reply.reason)) {
        reason.value = reply.reason
        return 'ABSENT'
      }
    }
    return fail(queryFailure)
  }
  async function lookup(record: PendingCommand, check: () => void) {
    const response = await api.get(scope(), envelope(record.body).commandBatchId).catch(() => null)
    check()
    if (!response) return fail(queryFailure)
    return response
  }
  function recover() {
    const record = pending.value
    if (!record) throw new Error('没有可恢复的命令')
    if (record.phase === 'ROLLED_BACK') return operate(record, check => write(record, check))
    return readResult(record)
  }
  async function readResult(record: PendingCommand) {
    const { name, check } = await prepare(record, true)
    check()
    const original = { ...record, phase: 'UNKNOWN' as const, unresolved: true }
    if (record.phase === 'UNREGISTERED') pending.value = original
    reason.value = ''

    // 读请求不占用页面锁。只在改变存档时尝试取锁，原窗口仍在提交时保留原号。
    async function update(change: () => void) {
      let updated = false
      await navigator.locks?.request(name, { mode: 'exclusive', ifAvailable: true }, lock => {
        check()
        if (!lock) return
        change()
        updated = true
      })
      if (!updated) check()
      return updated
    }
    const conflict = () => save({ ...original, phase: 'CONFLICT', unresolved: false })
    let response: unknown
    try {
      response = await api.get(scope(), envelope(record.body).commandBatchId)
    } catch (error) {
      check()
      if (record.phase === 'CONFLICT' || !object(error) || !object(error.response) ||
          error.response.status !== 404 || !object(error.response.data) || error.response.data.code !== 404 ||
          error.response.data.message !== 'RESOURCE_NOT_FOUND') return fail(queryFailure)
      const status = await registration(original, check)
      check()
      if (status === 'ABSENT') pending.value = { ...original, phase: 'UNREGISTERED' }
      if (status === 'DIFFERENT') await update(conflict)
      if (status !== 'MATCH') throw error
      response = await lookup(original, check)
    }
    check()
    if (!matchesResult(record, response)) {
      // 只接受服务端用原正文算出的异体结论。单凭返回内容异常不能放弃。
      const status = await registration(original, check)
      check()
      if (status === 'DIFFERENT') await update(conflict)
      throw new Error('结果与原命令不一致，保留原编号等待查回')
    }
    if (!await update(clear)) {
      check()
      verifiedPending.value = true
    }
    return response
  }
  function retryUnregistered() {
    const record = pending.value
    if (record?.phase !== 'UNREGISTERED') throw new Error('请先核对原命令的登记情况')
    return operate(record, check => write(record, check))
  }
  async function endUnregistered(confirm: () => boolean) {
    const record = pending.value
    const n = generation
    if (record?.phase !== 'UNREGISTERED' || record.stamp !== storage(identityStamp) || !confirm() ||
        n !== generation || pending.value !== record || record.stamp !== storage(identityStamp)) return false
    try {
      return await operate(record, async check => {
        const original = { ...record, phase: 'UNKNOWN' as const, unresolved: true }
        pending.value = original
        reason.value = ''
        const status = await registration(original, check)
        check()
        if (status === 'MATCH') complete(original, await lookup(original, check), check)
        if (status === 'DIFFERENT') save({ ...original, phase: 'CONFLICT', unresolved: false })
        if (status !== 'ABSENT') return false
        storage(() => localStorage.setItem(key + '.comparison', JSON.stringify({ body: record.body })))
        comparison.value = record.body
        clear()
        return true
      })
    } catch {
      // 即便查回时又断线，也不把上一次未登记结论重新显示为可结束。
      return false
    }
  }
  function discard() {
    const record = pending.value
    if (record?.unresolved || record?.phase === 'UNKNOWN' || record?.phase === 'UNREGISTERED')
      throw new Error('请先按原编号查回或确认结束未登记的操作')
    if (!record) return Promise.resolve()
    return operate(record, async () => clear())
  }
  watch([version, floor], reload, { immediate: true, flush: 'sync' })
  window.addEventListener(AUTH_EVENT, reload)
  window.addEventListener('storage', synchronize)
  onBeforeUnmount(() => {
    generation++
    window.removeEventListener(AUTH_EVENT, reload)
    window.removeEventListener('storage', synchronize)
  })
  return { pending, comparison, notice, reason, verifiedPending, ready, synchronized, stale, send, recover, retryUnregistered,
    endUnregistered, discard, ticket, scope, reload }
}
