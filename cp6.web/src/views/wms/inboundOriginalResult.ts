const states = ['DRAFT', 'FENCED', 'UNKNOWN', 'READY', 'POSTED', 'REJECTED', 'SEALED_NO_EFFECT'] as const

export type InboundOriginalState = typeof states[number]
export type InboundOriginalMatch = { status: InboundOriginalState; receiptNo?: string }

const uuidPattern = /^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/

export function inboundRequestKey(value: unknown): string | null {
  if (typeof value !== 'string') return null
  const key = value.trim().toLowerCase()
  return uuidPattern.test(key) && key !== '00000000-0000-0000-0000-000000000000' ? key : null
}

export function matchInboundOriginal(key: unknown, result: unknown): InboundOriginalMatch | null {
  const expected = inboundRequestKey(key)
  if (!expected || !result || typeof result !== 'object' ||
      !Object.hasOwn(result, 'requestKey') || !Object.hasOwn(result, 'status')) return null
  const { requestKey, status } = result as Record<string, unknown>
  if (inboundRequestKey(requestKey) !== expected || !states.includes(status as InboundOriginalState)) return null
  if (status !== 'POSTED') return { status: status as InboundOriginalState }
  const receiptNo = (result as Record<string, unknown>).receiptNo
  if (!Object.hasOwn(result, 'receiptNo') || typeof receiptNo !== 'string' || !receiptNo.trim()) return null
  return { status, receiptNo }
}
