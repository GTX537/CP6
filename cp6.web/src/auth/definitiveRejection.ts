export function definitiveRejection(error: unknown) {
  const reply = (error as { response?: { status: number; headers?: Record<string, unknown>; data?: { message?: string } } } | null)?.response
  if (!reply || !Number.isInteger(reply.status) || reply.status < 400 || reply.status >= 500) return false
  const retryAfter = reply.headers?.['retry-after'] ?? reply.headers?.['Retry-After']
  return retryAfter == null && ![408, 423, 425, 429].includes(reply.status)
    && !['TECHNICAL_RETRY', 'OPERATIONS_OUTCOME_UNKNOWN'].includes(reply.data?.message ?? '')
}
