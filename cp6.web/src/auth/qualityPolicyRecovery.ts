import { computed, ref, shallowRef } from 'vue'
import { identityStamp, QUALITY_POLICY_RECOVERY_KEY as storageKey } from './identity'
import { policyApi, type PolicyCommand, type InspectionCommand, type PolicyContext, type PolicyRef, type PolicyReceipt,
  type InspectionReceipt, type TaskContext, type TaskRange } from '@/api/mes/qualityPolicy'

type Intent = { type: 'policy'; command: PolicyCommand } | { type: 'inspection'; command: InspectionCommand; workOrderId: string; taskBasis?: string;
  directory?: { revision: number; digest: string } }
type InspectionIntent = Extract<Intent, { type: 'inspection' }>

function own<T extends object, K extends keyof T>(value: T | null | undefined, key: K): T[K] | undefined {
  return value != null && Object.hasOwn(value, key) ? value[key] : undefined
}
const nonEmpty = (value: unknown): value is string => typeof value === 'string' && value.trim().length > 0
const finite = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value)
const isDigest = (value: unknown) => nonEmpty(value) && /^[a-f0-9]{64}$/.test(value)
function hasStrings<T extends object>(value: T | null | undefined, ...keys: (keyof T)[]): value is T {
  return keys.every(key => nonEmpty(own(value, key)))
}

function rangeBasis(ranges: TaskRange[] | undefined) {
  if (!Array.isArray(ranges)) return
  const pairs: [string, string][] = []
  for (const [index, range] of ranges.entries()) {
    if (!Object.hasOwn(ranges, index) || !hasStrings(range, 'from', 'to')) return
    pairs.push([range.from, range.to])
  }
  return pairs
}

export function taskBasis(t?: TaskContext | null) {
  const mapping = own(t, 'mapping')
  const source = own(mapping, 'source'), domain = own(mapping, 'domain')
  if (!hasStrings(t, 'populationQuantity', 'familyId', 'directoryDigest') || !finite(own(t, 'directoryRevision')) ||
      !hasStrings(mapping, 'partKey', 'stage') || !finite(own(mapping, 'revision')) ||
      !hasStrings(source, 'producer', 'sourceKind', 'documentId', 'lineId', 'executionKey', 'sourceVersion') ||
      !hasStrings(domain, 'owner', 'id', 'version', 'digest')) return
  const population = rangeBasis(own(t, 'populationRanges'))
  const local = rangeBasis(own(t, 'localRanges')), canonical = rangeBasis(own(t, 'canonicalRanges'))
  if (!population || !local || !canonical) return
  // 保持完整原件的序列化格式，旧记录只有与已核对的完整原件逐值相同才可恢复。
  const { stage, partKey, revision } = mapping
  return JSON.stringify([source.producer,source.sourceKind,source.documentId,source.lineId,source.executionKey,source.sourceVersion,
    stage,domain.owner,policyUuid(domain.id) || domain.id,domain.version,domain.digest,partKey,revision,t.populationQuantity,
    population,local,canonical,t.familyId])
}
function matchesTask(intent: InspectionIntent, result?: TaskContext) {
  const before = own(intent, 'directory'), received = taskBasis(result)
  if (!result || !received || received !== own(intent, 'taskBasis') ||
      !hasStrings(before, 'digest') || !finite(own(before, 'revision'))) return false
  // 本命令只可能登记一个逻辑族。同修订必须是同原件，新登记只能推进一个修订。
  if (result.directoryRevision === before.revision) return result.directoryDigest === before.digest
  return result.directoryRevision === before.revision + 1 && isDigest(result.directoryDigest)
}
type Saved = { stamp: string; scope: string; retry: boolean; intent: Intent; attempt?: string }
export const policyUuid = (value: unknown) => {
  if (typeof value !== 'string') return ''
  const raw = value.trim()
  const plain = raw.match(/^\{([^{}]+)\}$|^\(([^()]+)\)$/)
  const id = (plain?.[1] || plain?.[2] || raw).toLowerCase()
  if (/^[0-9a-f]{32}$/.test(id)) return id
  return /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(id) ? id.replaceAll('-', '') : ''
}
function equalId(a: unknown, b: unknown) {
  const id = policyUuid(a)
  return id !== '' && id === policyUuid(b)
}
function scopeId(s: PolicyContext) {
  const ids = [own(s, 'environmentId'), own(s, 'tenantId'), own(s, 'actorId')].map(policyUuid)
  const mode = own(s, 'evidenceMode')
  return ids.every(Boolean) && nonEmpty(mode) ? [...ids, mode].join('/') : ''
}
function completeRef(r?: PolicyRef | null): r is PolicyRef {
  return hasStrings(r, 'id', 'digest') && finite(own(r, 'version')) && finite(own(r, 'revision'))
}
export function equalRef(a?: PolicyRef | null, b?: PolicyRef | null) {
  return completeRef(a) && completeRef(b) && equalId(a.id, b.id) &&
    a.version === b.version && a.revision === b.revision && a.digest === b.digest
}
function matchesPolicy(c: PolicyCommand, r?: PolicyReceipt) {
  const reference = own(r, 'reference'), action = own(c, 'action')
  return equalId(own(r, 'operationId'), own(c, 'operationId')) && completeRef(reference) &&
    equalId(reference.id, own(c, 'objectId')) && reference.version === own(c, 'version') && isDigest(reference.digest) &&
    nonEmpty(action) && action === own(r, 'action') && hasStrings(r, 'state') && finite(own(r, 'catalog'))
}
function matchesInspection(intent: InspectionIntent, r?: InspectionReceipt) {
  const c = intent.command, resolution = own(r, 'resolution')
  const number = own(r, 'inspectionNo'), sourceRevision = own(r, 'sourceRevision'), catalog = own(resolution, 'catalog')
  if (!equalId(own(r, 'operationId'), own(c, 'operationId')) || !equalId(own(r, 'workOrderId'), own(intent, 'workOrderId')) ||
      !nonEmpty(number) || (c.inspectionNo && number !== c.inspectionNo) ||
      !finite(sourceRevision) || sourceRevision !== own(c, 'expectedSource') ||
      own(resolution, 'mode') !== 'REQUIRED' || !finite(catalog) || catalog !== own(c, 'expectedCatalog') ||
      !equalRef(own(resolution, 'policy'), own(c, 'policy'))) return false
  if (c.expectedTaskContext === undefined && intent.directory === undefined && intent.taskBasis === undefined)
    return r?.submittedContext === undefined && r?.taskContext === undefined
  const expected = own(c, 'expectedTaskContext')
  return nonEmpty(expected) && own(r, 'submittedContext') === expected && matchesTask(intent, own(r, 'taskContext'))
}
const savedRecords = shallowRef<Saved[]>([])
function refresh() {
  let values: Saved[] = []
  try { values = JSON.parse(sessionStorage.getItem(storageKey) || '[]') } catch { /* 损坏的记录无法用于恢复。 */ }
  const current = (Array.isArray(values) ? values : []).filter(r => r?.stamp === identityStamp() && policyUuid(r?.intent?.command?.operationId))
  if (!Array.isArray(values) || current.length !== values.length) sessionStorage.setItem(storageKey, JSON.stringify(current))
  savedRecords.value = current
}
window.addEventListener('storage', event => {
  if (event.storageArea === sessionStorage && (event.key === storageKey || event.key === null)) refresh()
})
function sameOriginal(a: Saved, b: Saved) {
  return a.stamp === b.stamp && a.scope === b.scope && equalId(a.intent.command.operationId, b.intent.command.operationId)
}
function persist(s: Saved, expected: Saved | null, remove = false) {
  if (s.stamp !== identityStamp()) return false
  refresh()
  const current = savedRecords.value.find(v => sameOriginal(v, s))
  if (expected) {
    if (!current || current.attempt !== expected.attempt || current.retry !== expected.retry) return false
  } else if (current) return false
  const others = savedRecords.value.filter(v => !sameOriginal(v, s))
  const next = remove ? others : [...others, s]
  sessionStorage.setItem(storageKey, JSON.stringify(next))
  savedRecords.value = next
  return true
}
export function policyError(e: unknown): string {
  const err = e as { message?: string; response?: { data?: { message?: string } } }
  return err?.response?.data?.message || err?.message || 'QAP_READ_FAILED'
}
export function useQualityPolicyRecovery() {
  const error = ref(''), busy = ref(false), scope = ref('')
  const pending = computed(() => scope.value ? savedRecords.value.filter(v => v.scope === scope.value && v.stamp === identityStamp()) : [])
  let epoch = 0, channel = '', draftBody = '', draftKey = ''
  function replaceDraft(next: string) {
    channel = next; epoch++; draftBody = ''; draftKey = ''; error.value = ''; busy.value = false
  }
  function configure(s: PolicyContext) { refresh(); scope.value = scopeId(s); replaceDraft(scope.value) }
  function clearContext() { scope.value = ''; refresh(); replaceDraft('') }
  const capture = () => ({ epoch, channel, stamp: identityStamp() })
  const current = (v: ReturnType<typeof capture>) => epoch === v.epoch && channel === v.channel && v.stamp === identityStamp()
  function operation(body: object) {
    const exact = JSON.stringify(body)
    if (!draftKey || exact !== draftBody) { draftKey = crypto.randomUUID(); draftBody = exact }
    return draftKey
  }
  async function execute(s: Saved, lookup: boolean, expected: Saved | null) {
    if (!scope.value || s.stamp !== identityStamp() || s.scope !== scope.value || busy.value) return
    const token = capture(), intent = s.intent
    const active: Saved = { ...s, retry: lookup && s.retry, attempt: crypto.randomUUID() }
    if (!persist(active, expected)) return
    busy.value = true; error.value = ''
    let receipt: PolicyReceipt | InspectionReceipt
    try {
      if (intent.type === 'policy') {
        const c = intent.command
        const r = (await (lookup ? policyApi.operation(c) : policyApi.save(c))).data
        if (!matchesPolicy(c, r)) throw Error('QAP_RESPONSE_MISMATCH')
        receipt = r
      } else {
        const c = intent.command
        const r = (await (lookup ? policyApi.entryOperation(c) : policyApi.entry(c))).data
        if (!matchesInspection(intent, r)) throw Error('QAP_RESPONSE_MISMATCH')
        receipt = r
      }
      if (!persist(active, active, true)) return
      if (!current(token)) return
      draftKey = ''; draftBody = ''
      return receipt
    } catch (e) {
      const code = policyError(e)
      const status = (e as { response?: { status?: number } })?.response?.status
      if (!lookup && code === 'TECHNICAL_RETRY') {
        if (!persist({ ...active, retry: true }, active)) return
      } else if (!lookup && code !== 'SAME_KEY_DIFFERENT_PAYLOAD' && status && [400,403,404,409,410,412,422].includes(status)) {
        if (!persist(active, active, true)) return
      } else {
        refresh()
        if (!savedRecords.value.some(row => sameOriginal(row, active) && row.attempt === active.attempt)) return
      }
      if (current(token)) error.value = lookup && status === 404 ? 'QAP_ORIGINAL_UNCONFIRMED' : code
    } finally {
      if (current(token)) busy.value = false
    }
  }
  async function submit(intent: Intent) {
    if (!scope.value || busy.value) return
    refresh()
    if (pending.value.some(v => !v.retry)) { error.value = 'QAP_CHECK_ORIGINAL'; return }
    const s: Saved = { stamp: identityStamp(), scope: scope.value, retry: false, intent: JSON.parse(JSON.stringify(intent)) }
    const previous = pending.value.find(row => sameOriginal(row, s))
    if (previous && JSON.stringify(previous.intent) !== JSON.stringify(intent)) return
    return execute(s, false, previous ?? null)
  }
  function recover(s: Saved, retry: boolean) {
    if (s.stamp !== identityStamp() || s.scope !== scope.value) return
    refresh()
    const original = pending.value.find(row => sameOriginal(row, s))
    if (!original || original.attempt !== s.attempt || JSON.stringify(original.intent) !== JSON.stringify(s.intent) || retry && !original.retry) return
    replaceDraft('original/' + policyUuid(original.intent.command.operationId))
    return execute(original, !retry, original)
  }
  return { error, busy, pending, capture, current, configure, clearContext, replaceDraft, operation, submit, recover, refresh }
}
