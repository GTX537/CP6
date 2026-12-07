import http from '@/api/http'

export type CreditLimitMode = 'BLOCK' | 'ZERO_LIMIT' | 'MANUAL_REVIEW' | 'EXPLICIT_UNLIMITED'
export type CreditPolicyObservation = {
  status: 'ACTIVE'
  protectedAction: 'ORDER_CREATE'
  modesVisible: boolean
  missingLimitMode: Exclude<CreditLimitMode, 'ZERO_LIMIT'> | null
  zeroLimitMode: CreditLimitMode | null
}

export function readOrderCreditPolicy(context: string, signal: AbortSignal) {
  const config = {
    params: { action: 'ORDER_CREATE' },
    headers: { 'X-Finance-Context': context },
    handleErrorLocally: true,
    signal,
  }
  return http.get<unknown, CreditPolicyObservation>('/fin/credit/v1/policies/effective', config)
}
