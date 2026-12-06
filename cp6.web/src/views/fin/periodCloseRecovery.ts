import { FIN_PERIOD_RECOVERY_KEY, identityStamp } from '@/auth/identity'
import type { FiscalPeriodAction } from '@/types/fin/fin'

export interface PeriodCommand {
  stamp: string
  commandId: string
  periodId: string
  action: FiscalPeriodAction
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/

function identifier(value: unknown): string | undefined {
  if (typeof value !== 'string') return
  const normalized = value.toLowerCase()
  if (uuid.test(normalized) && normalized !== '00000000-0000-0000-0000-000000000000') return normalized
}

function field(value: unknown, name: string): unknown {
  if (value && typeof value === 'object' && Object.hasOwn(value, name)) return Reflect.get(value, name)
}

function binding(value: unknown): Omit<PeriodCommand, 'stamp'> | undefined {
  const commandId = identifier(field(value, 'commandId'))
  const periodId = identifier(field(value, 'periodId'))
  const action = field(value, 'action')
  if (commandId && periodId && (action === 'close' || action === 'reopen')) return { commandId, periodId, action }
}

export function matchesPeriodResult(command: unknown, receipt: unknown): boolean {
  const expected = binding(command)
  const actual = binding(receipt)
  const status = field(receipt, 'status')
  return !!expected && !!actual && expected.commandId === actual.commandId && expected.periodId === actual.periodId
    && expected.action === actual.action && typeof status === 'number' && Number.isFinite(status)
    && status === (expected.action === 'close' ? 1 : 0)
}

export function readPeriodCommand(): PeriodCommand | undefined {
  const raw = sessionStorage.getItem(FIN_PERIOD_RECOVERY_KEY)
  if (raw === null) return
  let value: unknown
  try { value = JSON.parse(raw) } catch { /* 损坏的记录无法安全恢复。 */ }
  const key = binding(value)
  const stamp = identityStamp()
  if (key && field(value, 'stamp') === stamp) return { ...key, stamp }
  sessionStorage.removeItem(FIN_PERIOD_RECOVERY_KEY)
}

export function savePeriodCommand(periodId: string, action: FiscalPeriodAction): PeriodCommand {
  const normalized = identifier(periodId)
  if (!normalized) throw new Error('PERIOD_COMMAND_KEY_INVALID')
  const command = { stamp: identityStamp(), commandId: crypto.randomUUID(), periodId: normalized, action }
  sessionStorage.setItem(FIN_PERIOD_RECOVERY_KEY, JSON.stringify(command))
  return command
}

export function isCurrentPeriodCommand(command: PeriodCommand): boolean {
  const current = readPeriodCommand()
  return !!current && current.stamp === command.stamp && current.commandId === command.commandId
    && current.periodId === command.periodId && current.action === command.action
}

export function clearPeriodCommand(command: PeriodCommand): void {
  if (isCurrentPeriodCommand(command)) sessionStorage.removeItem(FIN_PERIOD_RECOVERY_KEY)
}
