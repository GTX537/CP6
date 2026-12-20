import { identityStamp } from './identity'
import { validCommand, type ExecutionCommand } from '@/api/mes/productionExecution'
import { sameWorkOrderId } from './workOrderIntakeRecovery'

export type ExecutionDraft = { stamp: string; command: ExecutionCommand; state: 'UNKNOWN' | 'ROLLBACK' | 'CONFLICT' }
const prefix = 'cp6-mes-execution-v1:'
const keyFor = (no: string) => prefix + encodeURIComponent(no)

export function readExecution(no: string): ExecutionDraft | null {
  const key = keyFor(no)
  const raw = sessionStorage.getItem(key)
  if (raw == null) return null
  const d = JSON.parse(raw) as ExecutionDraft
  if (!d || !Object.hasOwn(d, 'stamp') || typeof d.stamp !== 'string' || !d.stamp ||
    !Object.hasOwn(d, 'command') || !validCommand(d.command) || d.command.intent.workOrderNo !== no ||
    !Object.hasOwn(d, 'state') || !['UNKNOWN', 'ROLLBACK', 'CONFLICT'].includes(d.state)) throw new Error('EXEC_STORAGE')
  if (d.stamp === identityStamp()) return d
  sessionStorage.removeItem(key)
  return null
}

export function stageExecution(command: ExecutionCommand, state: ExecutionDraft['state']) {
  if (!validCommand(command)) throw new Error('EXEC_INVALID')
  const no = command.intent.workOrderNo
  const prior = readExecution(no)
  if (prior && (JSON.stringify(prior.command) !== JSON.stringify(command) ||
    state === 'UNKNOWN' && prior.state !== 'ROLLBACK')) throw new Error('EXEC_STORAGE')
  const draft: ExecutionDraft = { command, stamp: identityStamp(), state }
  sessionStorage.setItem(keyFor(no), JSON.stringify(draft))
  return draft
}

export function clearExecution(command: ExecutionCommand, confirmed: boolean) {
  const no = command.intent.workOrderNo
  const prior = readExecution(no)
  if (prior && sameWorkOrderId(prior.command.operationId, command.operationId) &&
    (confirmed || prior.state === 'ROLLBACK')) sessionStorage.removeItem(keyFor(no))
}
