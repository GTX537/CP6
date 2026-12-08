import { reactive } from 'vue'
import { CFG_SUBSTITUTION_RECOVERY_PREFIX, clearOtherSubstitutionIdentities, identityStamp, requireIdentity } from '@/auth/identity'
import type { EngineeringReference } from '@/api/plm/engineeringProducts'
import type { SubstitutionOperationKind, SubstitutionReceipt } from '@/api/plm/configurationSubstitution'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const digest = /^[0-9a-f]{64}$/
const revision = /^[1-9][0-9]*$/
const catalogueOwner = 'Main.Plm.ConfigurationSubstitution.v1'

export interface SubstitutionIntent {
  stamp: string
  operationId: string
  kind: SubstitutionOperationKind
  configuration: EngineeringReference
  body: string
  replayable: boolean
}

function object(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
}

function field(value: unknown, name: string): string {
  if (!object(value) || !Object.hasOwn(value, name)) return ''
  const text = value[name]
  return typeof text === 'string' && text.trim() ? text : ''
}

export function sameSubstitutionId(left: unknown, right: unknown) {
  return typeof left === 'string' && typeof right === 'string' && uuid.test(left) && uuid.test(right) &&
    left.toLowerCase() === right.toLowerCase()
}

function validReference(value: unknown) {
  return uuid.test(field(value, 'id')) && revision.test(field(value, 'version')) &&
    digest.test(field(value, 'digest')) && !!field(value, 'owner')
}

export function sameSubstitutionRef(left: unknown, right: unknown): boolean {
  return validReference(left) && validReference(right) && sameSubstitutionId(field(left, 'id'), field(right, 'id')) &&
    field(left, 'owner') === field(right, 'owner') && field(left, 'version') === field(right, 'version') &&
    field(left, 'digest') === field(right, 'digest')
}

export function matchesSubstitutionReceipt(intent: unknown, receipt: unknown): receipt is SubstitutionReceipt {
  if (!object(intent) || !object(receipt) || !sameSubstitutionId(field(intent, 'operationId'), field(receipt, 'operationId')) ||
      !Object.hasOwn(intent, 'configuration') || !Object.hasOwn(receipt, 'configuration') ||
      !sameSubstitutionRef(intent.configuration, receipt.configuration) ||
      !Object.hasOwn(receipt, 'catalogue') || !Object.hasOwn(receipt, 'resolution')) return false
  const kind = field(intent, 'kind')
  if (kind !== field(receipt, 'kind')) return false
  const catalogue = receipt.catalogue
  if (catalogue !== null && (!validReference(catalogue) || field(catalogue, 'owner') !== catalogueOwner ||
      !sameSubstitutionId(field(catalogue, 'id'), field(intent.configuration, 'id')))) return false
  if (kind === 'PUBLICATION') return catalogue !== null && receipt.resolution === null
  if (kind !== 'RESOLUTION' || !object(receipt.resolution)) return false
  const result = receipt.resolution
  if (!Object.hasOwn(result, 'catalogue') || !Object.hasOwn(result, 'selectedRuleId') ||
      !(catalogue === null ? result.catalogue === null : sameSubstitutionRef(result.catalogue, catalogue)) ||
      !field(result, 'reason') || !Array.isArray(result.candidates) || !Array.isArray(result.dependencies) ||
      !Array.isArray(result.furtherChecks)) return false
  const state = field(result, 'status')
  if (state !== 'MATCH') return ['UNKNOWN', 'CONFLICT', 'NO_MATCH'].includes(state) && result.selectedRuleId === null
  if (catalogue === null || !uuid.test(field(result, 'selectedRuleId'))) return false
  try {
    const body: unknown = JSON.parse(field(intent, 'body'))
    if (!object(body)) return false
    const choice = body.choice
    if (choice == null) return true
    return object(choice) && Object.hasOwn(choice, 'catalogue') && sameSubstitutionRef(choice.catalogue, catalogue) &&
      sameSubstitutionId(field(choice, 'ruleId'), field(result, 'selectedRuleId'))
  } catch {
    return false
  }
}

export function createSubstitutionEditor(configuration: EngineeringReference, kind: SubstitutionOperationKind) {
  const stamp = identityStamp()
  const key = CFG_SUBSTITUTION_RECOVERY_PREFIX + configuration.id.toLowerCase() + ':' + kind
  const state = reactive({ draft: '', pending: null as SubstitutionIntent | null, result: null as SubstitutionReceipt | null })
  let sequence = 0
  let mounted = true
  clearOtherSubstitutionIdentities(stamp)
  const raw = sessionStorage.getItem(key)
  if (raw !== null) {
    const record: unknown = JSON.parse(raw)
    if (!object(record) || !sameSubstitutionId(field(record.configuration, 'id'), configuration.id) ||
        !validReference(record.configuration) || field(record, 'kind') !== kind ||
        !uuid.test(field(record, 'operationId')) || !field(record, 'body') || typeof record.replayable !== 'boolean')
      throw new Error('CFG_SUBSTITUTION_RECOVERY_INVALID')
    state.pending = record as unknown as SubstitutionIntent
  }

  function samePending(intent: SubstitutionIntent) {
    const stored = sessionStorage.getItem(key)
    if (stored === null) return false
    const actual: unknown = JSON.parse(stored)
    return field(actual, 'stamp') === intent.stamp && field(actual, 'body') === intent.body &&
      field(actual, 'kind') === intent.kind && sameSubstitutionId(field(actual, 'operationId'), intent.operationId)
  }
  function clear(intent: SubstitutionIntent) {
    if (samePending(intent)) sessionStorage.removeItem(key)
    if (state.pending?.operationId === intent.operationId) state.pending = null
  }
  function replaceDraft(value: string) {
    if (state.pending && !state.pending.replayable) return false
    sequence++
    if (state.pending) clear(state.pending)
    state.draft = value
    state.result = null
    return true
  }
  function begin(body: Record<string, unknown>) {
    requireIdentity(stamp)
    if (state.pending) throw new Error('CFG_SUBSTITUTION_RECOVERY_PENDING')
    const operationId = crypto.randomUUID()
    const exact = JSON.stringify({ ...body, configuration, operationId })
    const intent: SubstitutionIntent = { stamp, operationId, kind, configuration, body: exact, replayable: false }
    sessionStorage.setItem(key, JSON.stringify(intent))
    state.pending = intent
    return intent
  }
  function request() {
    const current = ++sequence
    return () => {
      requireIdentity(stamp)
      if (!mounted || sequence !== current) throw new Error('CFG_SUBSTITUTION_OBSOLETE_RESPONSE')
    }
  }
  function accept(intent: SubstitutionIntent, value: unknown) {
    if (!samePending(intent) || !matchesSubstitutionReceipt(intent, value))
      throw new Error('CFG_SUBSTITUTION_RECEIPT_INVALID')
    clear(intent)
    state.result = value
  }
  function rollbackConfirmed(intent: SubstitutionIntent, retry: boolean) {
    if (!samePending(intent)) return
    if (!retry) { clear(intent); return }
    const retryable = { ...intent, replayable: true }
    sessionStorage.setItem(key, JSON.stringify(retryable))
    state.pending = retryable
  }
  function acceptClosed(intent: SubstitutionIntent, value: unknown) {
    if (!samePending(intent) || !object(value) || !Object.hasOwn(value, 'result') || value.result !== null ||
        !sameSubstitutionId(field(value, 'operationId'), intent.operationId) || field(value, 'state') !== 'CLOSED')
      throw new Error('CFG_SUBSTITUTION_RECEIPT_INVALID')
    clear(intent)
  }
  function dispose() { mounted = false; sequence++ }
  return { state, replaceDraft, begin, request, accept, acceptClosed, rollbackConfirmed, dispose }
}
