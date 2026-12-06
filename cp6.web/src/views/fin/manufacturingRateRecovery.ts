import { FIN_RATE_RECOVERY_PREFIX, identityStamp } from '@/auth/identity'
import type { RateCommandState, RatePreview } from '@/types/fin/manufacturingCost'

export type RateAction = 'create' | 'revisions' | 'submit' | 'review' | 'actions'
export interface PendingRateCommand {
  stamp: string
  commandId: string
  action: RateAction
  rateId: string | null
  state: RateCommandState
  payload: Record<string, unknown>
  stage: 'pending' | 'rolledBack'
}

const uuid = /^[\da-f]{8}-[\da-f]{4}-[\da-f]{4}-[\da-f]{4}-[\da-f]{12}$/i
const actions: RateAction[] = ['create', 'revisions', 'submit', 'review', 'actions']
const states: RateCommandState[] = ['DRAFT', 'SUBMITTED', 'APPROVED', 'RELEASED', 'ACTIVE', 'SUSPENDED', 'RETIRED']

function field(value: unknown, key: string): unknown {
  return value !== null && typeof value === 'object' && Object.hasOwn(value, key)
    ? (value as Record<string, unknown>)[key] : undefined
}

export function rateUuid(value: unknown): value is string {
  return typeof value === 'string' && uuid.test(value) && value !== '00000000-0000-0000-0000-000000000000'
}

export function sameRateId(left: unknown, right: unknown) {
  return rateUuid(left) && rateUuid(right) && left.toLowerCase() === right.toLowerCase()
}

export function matchesRateResult(intent: unknown, response: unknown) {
  const target = field(intent, 'rateId'), result = field(response, 'rateId')
  const expectedState = field(intent, 'state'), revision = field(response, 'revision')
  const revise = field(intent, 'action') === 'revisions'
  const predecessor = field(field(intent, 'payload'), 'previousRateId')
  return sameRateId(field(intent, 'commandId'), field(response, 'commandId'))
    && states.includes(expectedState as RateCommandState) && field(response, 'state') === expectedState
    && (target === null ? rateUuid(result) : sameRateId(target, result))
    && (!revise || sameRateId(predecessor, field(response, 'previousRateId')) && !sameRateId(predecessor, result))
    && typeof revision === 'number' && Number.isSafeInteger(revision) && revision > 0
}

export function matchesRatePreview(target: string, response: unknown, managed: boolean): response is RatePreview {
  const revision = field(response, 'timelineRevision'), control = field(response, 'controlRevision')
  const date = /^\d{4}-\d{2}-\d{2}$/
  function timeline(value: unknown): value is unknown[] {
    return Array.isArray(value) && value.every(segment => {
      const from = field(segment, 'from'), to = field(segment, 'toExclusive')
      return rateUuid(field(segment, 'rateId')) && typeof from === 'string' && date.test(from)
        && (to === null || typeof to === 'string' && date.test(to) && from < to)
    })
  }
  const before = field(response, 'before'), after = field(response, 'after')
  return sameRateId(target, field(response, 'rateId')) && rateUuid(field(response, 'token'))
    && typeof revision === 'number' && Number.isSafeInteger(revision) && revision >= 0
    && timeline(before) && timeline(after) && after.some(segment => sameRateId(field(segment, 'rateId'), target))
    && (!managed || typeof control === 'number' && Number.isSafeInteger(control) && control >= 0
      && ['ACTIVE', 'SUSPENDED', 'RETIRED'].includes(field(response, 'controlState') as string))
}

export function createRatePendingStore(scope: string) {
  const storageKey = FIN_RATE_RECOVERY_PREFIX + scope

  function read(): PendingRateCommand | null {
    const raw = sessionStorage.getItem(storageKey)
    if (raw == null) return null
    let record: PendingRateCommand | null = null
    try { record = JSON.parse(raw) as PendingRateCommand } catch { /* 当前面板丢弃不可解析的记录。 */ }
    if (!record || record.stamp !== identityStamp() || !rateUuid(record.commandId)
      || !actions.includes(record.action) || !states.includes(record.state)
      || !['pending', 'rolledBack'].includes(record.stage) || !record.payload
      || !sameRateId(record.commandId, field(record.payload, 'commandId'))
      || (record.action === 'revisions' && !rateUuid(field(record.payload, 'previousRateId')))
      || (record.rateId !== null && !rateUuid(record.rateId))) {
      if (sessionStorage.getItem(storageKey) === raw) sessionStorage.removeItem(storageKey)
      return null
    }
    return record
  }

  function begin(action: RateAction, rateId: string | null, state: RateCommandState, payload: Record<string, unknown>) {
    if (read()) return null
    const commandId = crypto.randomUUID()
    const record: PendingRateCommand = {
      stamp: identityStamp(), commandId, action, rateId, state, payload: { ...payload, commandId }, stage: 'pending',
    }
    sessionStorage.setItem(storageKey, JSON.stringify(record))
    return record
  }

  function current(expected: PendingRateCommand) {
    return expected.stamp === identityStamp() && JSON.stringify(read()) === JSON.stringify(expected)
  }

  function setStage(expected: PendingRateCommand, stage: PendingRateCommand['stage']) {
    if (!current(expected)) return null
    const record = { ...expected, stage }
    sessionStorage.setItem(storageKey, JSON.stringify(record))
    return record
  }

  function clear(expected: PendingRateCommand) {
    if (!current(expected)) return false
    sessionStorage.removeItem(storageKey)
    return true
  }

  function discardRolledBack() {
    const record = read()
    return record?.stage === 'rolledBack' && clear(record)
  }

  return { read, begin, current, clear, setStage, rollback: (expected: PendingRateCommand) => setStage(expected, 'rolledBack'), discardRolledBack }
}
