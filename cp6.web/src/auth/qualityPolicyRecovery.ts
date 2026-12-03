import { computed, ref, shallowRef } from 'vue'
import { identityStamp, QUALITY_POLICY_RECOVERY_KEY as storageKey } from './identity'
import { policyApi, type PolicyCommand, type InspectionCommand, type PolicyContext, type PolicyReceipt, type InspectionReceipt, type TaskContext } from '@/api/mes/qualityPolicy'

type Intent = { type: 'policy'; command: PolicyCommand } | { type: 'inspection'; command: InspectionCommand; workOrderId: string; taskBasis?: string;
  directory?: { revision: number; digest: string } }
export function taskBasis(t: TaskContext) {
  const { source, domain, stage } = t.mapping
  return JSON.stringify([source.producer,source.sourceKind,source.documentId,source.lineId,source.executionKey,source.sourceVersion,
    stage,domain.owner,policyUuid(domain.id) || domain.id,domain.version,domain.digest,t.mapping.partKey,t.mapping.revision,t.populationQuantity,t.populationRanges.map(r=>[r.from,r.to]),
    t.localRanges.map(r=>[r.from,r.to]),t.canonicalRanges.map(r=>[r.from,r.to]),t.familyId])
}
function matchesTask(intent: Extract<Intent,{ type: 'inspection' }>, result?: TaskContext) {
  const before = intent.directory
  if (!before || !result || taskBasis(result) !== intent.taskBasis) return false
  // 本命令只可能登记一个逻辑族。同修订必须是同原件，新登记只能推进一个修订。
  if (result.directoryRevision === before.revision) return result.directoryDigest === before.digest
  return result.directoryRevision === before.revision + 1 && /^[a-f0-9]{64}$/.test(result.directoryDigest)
}
type Saved = { stamp: string; scope: string; retry: boolean; intent: Intent; attempt?: string }
export const policyUuid = (value: string) => {
  const raw = String(value ?? '').trim()
  const plain = raw.match(/^\{([^{}]+)\}$|^\(([^()]+)\)$/)
  const id = (plain?.[1] || plain?.[2] || raw).toLowerCase()
  if (/^[0-9a-f]{32}$/.test(id)) return id
  return /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(id) ? id.replaceAll('-', '') : ''
}
const equalId = (a: string, b: string) => !!policyUuid(a) && policyUuid(a) === policyUuid(b)
const scopeId = (s: PolicyContext) => [s.environmentId, s.tenantId, s.actorId].map(policyUuid).join('/') + '/' + s.evidenceMode
const equalRef = (a: { id: string; version: number; revision: number; digest: string }, b: typeof a) =>
  !!a && !!b && equalId(a.id, b.id) && a.version === b.version && a.revision === b.revision && a.digest === b.digest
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
  const pending = computed(() => savedRecords.value.filter(v => v.scope === scope.value && v.stamp === identityStamp()))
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
    if (s.stamp !== identityStamp() || s.scope !== scope.value || busy.value) return
    const token = capture(), intent = s.intent
    const active: Saved = { ...s, retry: lookup && s.retry, attempt: crypto.randomUUID() }
    if (!persist(active, expected)) return
    busy.value = true; error.value = ''
    let receipt: PolicyReceipt | InspectionReceipt
    try {
      if (intent.type === 'policy') {
        const c = intent.command
        const r = (await (lookup ? policyApi.operation(c) : policyApi.save(c))).data
        if (!equalId(r?.operationId, c.operationId) || !equalId(r?.reference?.id, c.objectId) || r.reference.version !== c.version ||
            r.action !== c.action || !/^[a-f0-9]{64}$/.test(r.reference.digest)) throw Error('QAP_RESPONSE_MISMATCH')
        receipt = r
      } else {
        const c = intent.command
        const r = (await (lookup ? policyApi.entryOperation(c) : policyApi.entry(c))).data
        if (!equalId(r?.operationId, c.operationId) || !equalId(r?.workOrderId, intent.workOrderId) || !r.inspectionNo ||
            c.inspectionNo && r.inspectionNo !== c.inspectionNo || r.sourceRevision !== c.expectedSource ||
            r.submittedContext !== c.expectedTaskContext || c.expectedTaskContext && !matchesTask(intent,r.taskContext) ||
            !r.resolution?.policy || !equalRef(r.resolution.policy, c.policy)) throw Error('QAP_RESPONSE_MISMATCH')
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
