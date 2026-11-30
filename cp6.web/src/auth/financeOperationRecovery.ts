import type { GlReceipt } from '@/api/fin/glAccountWorkflow'

const terminalKinds = new Set([
  'DRAFT_CREATED', 'DRAFTS_CREATED', 'DRAFT_REVISED', 'SUCCESSOR_OPENED', 'NO_CHANGE',
  'SUBMITTED', 'WITHDRAWN', 'CLOSED', 'APPROVED', 'REJECTED', 'RELEASED', 'RESTORE_APPROVED',
  'ENABLED', 'SUSPENDED', 'RETIRED',
])

export function matchesFinanceReceipt(key: string, expectedRoot: string | null | undefined, result: GlReceipt) {
  if (result?.operationRef !== key || !terminalKinds.has(result.kind)) return false
  return !expectedRoot || result.rootId === expectedRoot || (result.kind === 'REJECTED' && !!result.errorCode && !result.rootId)
}

export function createRecoveryBackoff() {
  let timer: number | undefined
  let delay = 5000
  return {
    schedule(work: () => void) {
      if (timer !== undefined) return
      timer = window.setTimeout(() => { timer = undefined; work() }, delay)
      delay = Math.min(30000, delay * 2)
    },
    stop() {
      window.clearTimeout(timer)
      timer = undefined
      delay = 5000
    },
  }
}
