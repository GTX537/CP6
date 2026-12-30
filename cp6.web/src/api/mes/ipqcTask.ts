import type { AxiosRequestConfig } from 'axios'
import http from '../http'
import { policyUuid } from '@/auth/qualityPolicyRecovery'
import { digestValue } from '@/auth/workOrderIntakeRecovery'
import type { QapEvidence, QapPlanInstance, QapRange } from '@/contracts/quality/ipqc.g'

export interface IpqcTarget { rootId: string; taskId: string; revision: string }
interface Source {
  key: { rootId: string; kind: 'EXEC' | 'OUTPUT'; sourceId: string; revision: string }
  head: QapEvidence
  mapping: QapEvidence
}
interface Member { memberId: string; range: QapRange; evidence: QapEvidence }
interface Slot {
  id: string; requirementId: string; memberId: string; pointId: string; episode: string; range: QapRange
}
export const taskStates = {
  OPEN: '待测量', MEASURING: '测量中', MEASURED: '待复核', RETURNED: '已退回', REVIEWED: '已复核', FROZEN: '已冻结',
}

// 按版 GET 直接返回 IpqcTaskV1。只消费明细所需的字段，不解码来源原字节或推算逐槽结果。
export interface IpqcTask {
  id: string; revision: string; state: keyof typeof taskStates; cycle: number; familyId: string; digest: string
  source: Source
  resolution: {
    operationId: string; source: Source; context: { familyId: string }; planInstance: QapPlanInstance
    originalDigest: string; digest: string
  }
  plan: QapPlanInstance
  population: {
    populationQuantity: string; unitKind: string; domain: QapEvidence; memberSet: QapEvidence
    ranges: QapRange[]; members: Member[]; lot?: QapEvidence | null
  }
  requirements: { id: string; characteristic: string }[]
  roster: { requirementId: string; kind: string; members: Member[] }[]
  slots: Slot[]
}

function fields<T extends object>(value: T, ...names: (keyof T)[]) {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
    && names.every(name => Object.hasOwn(value, name) && value[name] != null)
}
function list<T>(values: readonly T[], valid: (item: T, index: number) => boolean) {
  return Array.isArray(values) && values.length > 0 && Object.keys(values).length === values.length && values.every(valid)
}
const text = (value: unknown): value is string => typeof value === 'string' && value.trim() !== ''
const version = (value: unknown) => text(value) && /^[1-9]\d{0,18}$/.test(value) && BigInt(value) <= 9223372036854775807n
const quantity = (value: unknown) => text(value) && /^\d{1,13}(\.\d{1,8})?$/.test(value)

function uuid(value: unknown) {
  const id = policyUuid(value)
  return !id || /^0+$/.test(id) ? '' : id.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5')
}
const sameId = (a: unknown, b: unknown) => !!uuid(a) && uuid(a) === uuid(b)

export function ipqcTarget(input: IpqcTarget): IpqcTarget | undefined {
  if (!fields(input, 'rootId', 'taskId', 'revision') || !version(input.revision)) return
  const rootId = uuid(input.rootId), taskId = uuid(input.taskId)
  if (rootId && taskId) return { rootId, taskId, revision: input.revision }
}

const issuer = 'Main.Mes.IpqcSource.v1'
function sameRef(a: QapEvidence, b: QapEvidence, owner: string) {
  return fields(a, 'owner', 'id', 'version', 'digest') && fields(b, 'owner', 'id', 'version', 'digest')
    && a.owner === owner && b.owner === owner && sameId(a.id, b.id) && version(a.version)
    && a.version === b.version && digestValue(a.digest) && a.digest === b.digest
}
function sameRange(a: QapRange, b: QapRange) {
  return fields(a, 'from', 'to') && fields(b, 'from', 'to') && quantity(a.from) && quantity(a.to)
    && a.from === b.from && a.to === b.to
}
function matchesSource(source: Source, original: Source, root: string) {
  if (!fields(source, 'key', 'head', 'mapping') || !fields(original, 'key', 'head', 'mapping')) return false
  const a = source.key, b = original.key
  return fields(a, 'rootId', 'kind', 'sourceId', 'revision') && fields(b, 'rootId', 'kind', 'sourceId', 'revision')
    && sameId(a.rootId, root) && sameId(b.rootId, root) && a.kind === b.kind && sameId(a.sourceId, b.sourceId)
    && a.revision === b.revision && sameRef(source.head, original.head, issuer) && a.revision === source.head.version
    && sameRef(source.mapping, original.mapping, issuer)
    // 终检的产出号与质量来源号由不同原件签发。
    && (a.kind === 'OUTPUT' || (a.kind === 'EXEC' && sameId(a.sourceId, source.head.id)))
}
function matchesPlan(plan: QapPlanInstance, original: QapPlanInstance, population: IpqcTask['population']) {
  const required = ['schema', 'id', 'taskOwner', 'planRef', 'policyRef', 'canonicalPolicyVersionRef', 'population'] as const
  if (!fields(plan, ...required) || !fields(original, ...required) || plan.schema !== 'QAP-PLAN-INSTANCE-1'
    || original.schema !== plan.schema || plan.taskOwner !== 'QA-IPQC' || original.taskOwner !== plan.taskOwner
    || !sameId(plan.id, original.id) || !sameRef(plan.planRef, original.planRef, 'QA-PLAN')
    || !sameRef(plan.policyRef, original.policyRef, 'QA-POL')
    || !sameRef(plan.policyRef, plan.canonicalPolicyVersionRef, 'QA-POL')
    || !sameRef(plan.policyRef, original.canonicalPolicyVersionRef, 'QA-POL')) return false
  const p = plan.population, q = original.population
  if (!fields(population, 'populationQuantity', 'unitKind', 'ranges', 'memberSet', 'domain', 'members')
    || !quantity(population.populationQuantity) || !['DISCRETE', 'CONTINUOUS'].includes(population.unitKind)
    || !Array.isArray(population.ranges)) return false
  return [p, q].every(frozen =>
    fields(frozen, 'schema', 'complete', 'unitRef', 'populationQuantity', 'unitKind', 'scopeRanges', 'memberSetRef', 'domainRef')
    && frozen.schema === 'QAP-POPULATION-1' && frozen.complete === true
    && fields(frozen.unitRef, 'id', 'version') && version(frozen.unitRef.version)
    && frozen.populationQuantity === population.populationQuantity && frozen.unitKind === population.unitKind
    && sameRef(frozen.memberSetRef, population.memberSet, issuer) && sameRef(frozen.domainRef, population.domain, issuer)
    && (population.lot == null ? frozen.lotRef == null : Object.hasOwn(population, 'lot') && Object.hasOwn(frozen, 'lotRef')
      && !!frozen.lotRef && sameRef(population.lot, frozen.lotRef, issuer))
    && list(frozen.scopeRanges, (range, i) => sameRange(range, population.ranges[i]!))
    && frozen.scopeRanges.length === population.ranges.length)
    && sameId(p.unitRef.id, q.unitRef.id) && p.unitRef.version === q.unitRef.version
}

function matchesSlots(task: IpqcTask) {
  const members = new Map<string, QapRange>()
  if (!list(task.population.members, m => {
    if (!fields(m, 'memberId', 'range', 'evidence') || !text(m.memberId) || members.has(m.memberId)
      || !sameRef(m.evidence, task.source.head, issuer)) return false
    members.set(m.memberId, m.range)
    return true
  })) return false
  if (!list(task.requirements, r => fields(r, 'id', 'characteristic') && text(r.id) && text(r.characteristic))
    || !list(task.roster, r => fields(r, 'requirementId', 'members') && text(r.requirementId)
      && list(r.members, m => fields(m, 'memberId', 'range') && text(m.memberId) && sameRange(m.range, members.get(m.memberId)!)))) return false
  const requirements = new Set(task.requirements.map(r => r.id))
  const roster = new Map(task.roster.map(r => [r.requirementId, new Set(r.members.map(m => m.memberId))]))
  return list(task.slots, s => fields(s, 'id', 'requirementId', 'memberId', 'pointId', 'episode', 'range')
    && digestValue(s.id) && requirements.has(s.requirementId) && roster.get(s.requirementId)?.has(s.memberId) === true
    && text(s.pointId) && version(s.episode) && sameRange(s.range, members.get(s.memberId)!))
    && new Set(task.slots.map(s => s.id)).size === task.slots.length
}

function matchesTask(task: IpqcTask, target: IpqcTarget) {
  if (!fields(task, 'id', 'revision', 'state', 'cycle', 'familyId', 'digest', 'source', 'plan', 'resolution',
    'population', 'requirements', 'roster', 'slots')) return false
  const r = task.resolution
  return sameId(task.id, target.taskId) && task.revision === target.revision
    && text(task.state) && Object.hasOwn(taskStates, task.state) && Number.isSafeInteger(task.cycle) && task.cycle > 0
    && digestValue(task.digest) && digestValue(task.familyId)
    && fields(r, 'operationId', 'planInstance', 'source', 'context', 'originalDigest', 'digest')
    && digestValue(r.originalDigest) && digestValue(r.digest) && fields(r.context, 'familyId') && task.familyId === r.context.familyId
    && matchesSource(task.source, r.source, target.rootId) && matchesPlan(task.plan, r.planInstance, task.population)
    && sameId(task.plan.id, r.operationId) && matchesSlots(task)
}

const options: AxiosRequestConfig & { handleErrorLocally: true } = {
  handleErrorLocally: true,
  headers: { 'Cache-Control': 'no-store' },
  transformResponse: [(body: string, headers, status) => {
    const noStore = String(headers['cache-control'] ?? '').split(',').some(v => v.trim().toLowerCase() === 'no-store')
    // 拒绝只用 HTTP 状态，既不解析也不透传错误正文。
    if (!noStore || status !== 200) return
    return JSON.parse(body)
  }],
}

export async function readIpqcTask(input: IpqcTarget) {
  const target = ipqcTarget(input)
  if (!target) return
  const path = `/mes/inspections/ipqc/${target.rootId}/tasks/${target.taskId}/revisions/${target.revision}`
  const task = await http.get<unknown, IpqcTask>(path, options)
  return matchesTask(task, target) ? task : undefined
}
