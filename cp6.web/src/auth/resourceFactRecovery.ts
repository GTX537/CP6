import type { FactIdentity, FactLookup } from '@/api/mes/resourceFacts'
import { resourceUuid } from './machineResourceWriteRecovery'

type Original = Pick<FactIdentity, 'machineId' | 'commandId'> & Partial<Pick<FactIdentity, 'intentId' | 'evidenceId'>>
const identityFields = ['machineId', 'commandId', 'intentId', 'evidenceId'] as const

function sameIdentity(left: object, right: object, fields: ReadonlyArray<keyof FactIdentity>): boolean {
  return fields.every(field => {
    if (!Object.hasOwn(left, field) || !Object.hasOwn(right, field)) return false
    const first = resourceUuid((left as FactIdentity)[field])
    const second = resourceUuid((right as FactIdentity)[field])
    return first !== null && first === second
  })
}

export function matchResourceFactLookup(original: Original, value: FactLookup): boolean {
  if (!value || !sameIdentity(original, value, ['machineId', 'commandId'])
      || !sameIdentity(value, value, identityFields)
      || (Object.hasOwn(original, 'intentId') || Object.hasOwn(original, 'evidenceId'))
        && !sameIdentity(original, value, ['intentId', 'evidenceId'])
      || value.retryMode !== 'QUERY_RESULT'
      || !Object.hasOwn(value, 'commandResult')) return false
  if (value.lookupState === 'IN_PROGRESS')
    return value.intentState === 'READY' && value.commandResult === null
  if (value.lookupState !== 'TERMINAL' || !value.commandResult
      || !sameIdentity(value, value.commandResult, identityFields)) return false
  const result = value.commandResult
  return value.intentState === 'COMPLETED' && result.status === 'COMMITTED'
      && (result.decisionOutcome === 'APPLIED' || result.decisionOutcome === 'PENDING')
    || value.intentState === 'REJECTED' && result.status === 'REJECTED'
      && result.decisionOutcome === 'REJECTED' && typeof result.errorCode === 'string' && result.errorCode.length > 0
}
