import { shallowRef } from 'vue'
import { identityStamp } from './identity'
import type { PolicyIntent, PolicyReceipt } from '@/api/plan/itemPolicyOwner'

const storageKey = 'cp6-plan-item-policy-original-v1'
const uuid = /^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i
const emptyUuid = '00000000-0000-0000-0000-000000000000'
const original = shallowRef<Attempt>()

interface Attempt { stamp: string; intent: PolicyIntent; retry: boolean }

function member(value: unknown, field: string): unknown {
  return value && typeof value === 'object' && Object.hasOwn(value, field)
    ? (value as Record<string, unknown>)[field] : undefined
}

function id(value: unknown): string | undefined {
  return typeof value === 'string' && uuid.test(value) && value !== emptyUuid ? value.toLowerCase() : undefined
}

function time(value: unknown): number | undefined {
  if (typeof value !== 'string' || !value.trim()) return undefined
  const stamp = Date.parse(value)
  return Number.isFinite(stamp) ? stamp : undefined
}

export function matchesPolicyReceipt(intent: unknown, receipt: unknown): receipt is PolicyReceipt {
  const body = member(intent, 'body')
  const key = id(member(body, 'operationId'))
  const kind = member(intent, 'kind')
  const version = id(member(receipt, 'versionId'))
  const control = id(member(receipt, 'control'))
  if (!key || key !== id(member(receipt, 'operationId')) || !version || !control || kind !== member(receipt, 'kind')) return false
  switch (kind) {
    case 'DRAFT': return version === control
    case 'FROZEN': {
      const draft = id(member(body, 'draftId'))
      return version === control && !!draft && draft === id(member(receipt, 'draftId'))
    }
    case 'RUN': {
      const at = time(member(member(body, 'point'), 'at'))
      return at !== undefined && at === time(member(receipt, 'at'))
        && version === id(member(body, 'expectedVersion')) && control === id(member(body, 'expectedControl'))
    }
    default: return false
  }
}

function sync(): Attempt | undefined {
  const stamp = identityStamp()
  const raw = sessionStorage.getItem(storageKey)
  let stored: Attempt | undefined
  if (raw) {
    try {
      const candidate = JSON.parse(raw) as Attempt | null
      if (candidate?.stamp === stamp && id(candidate.intent?.body?.operationId)
        && ['DRAFT', 'FROZEN', 'RUN'].includes(candidate.intent.kind)) stored = candidate
    } catch { /* 损坏的原键记录无从归属。 */ }
    if (!stored && sessionStorage.getItem(storageKey) === raw) sessionStorage.removeItem(storageKey)
  }
  original.value = stored
  return stored
}

function isCurrent(attempt: Attempt): boolean {
  return attempt.stamp === identityStamp() && sessionStorage.getItem(storageKey) === JSON.stringify(attempt)
}

function persist(attempt: Attempt): Attempt {
  sessionStorage.setItem(storageKey, JSON.stringify(attempt))
  original.value = attempt
  return attempt
}

export const policyRecovery = {
  original, sync, isCurrent,
  begin(intent: PolicyIntent): Attempt | undefined {
    if (sync()) return undefined
    const frozen = JSON.parse(JSON.stringify(intent)) as PolicyIntent
    return persist({ stamp: identityStamp(), intent: frozen, retry: false })
  },
  retry(attempt: Attempt): Attempt | undefined {
    if (!attempt.retry || !isCurrent(attempt)) return undefined
    return persist({ ...attempt, retry: false })
  },
  rolledBack(attempt: Attempt): void {
    if (isCurrent(attempt)) persist({ ...attempt, retry: true })
  },
  clear(attempt: Attempt): void {
    if (!isCurrent(attempt)) return
    sessionStorage.removeItem(storageKey)
    original.value = undefined
  },
}

export type PolicyAttempt = Attempt
