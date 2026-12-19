import { shallowReactive } from 'vue'
import { identityStamp } from '@/auth/identity'
import type { BudgetReceipt, BudgetRoute } from '@/api/fin/budgetDraft'
import { glUuid } from './glJournalDraft'

export interface BudgetIntent {
  stamp: string
  ledger: string
  route: BudgetRoute
  method: 'POST' | 'PUT'
  path: string
  command: { commandId: string } & Record<string, unknown>
  rootId: string | null
  versionId: string | null
  previewId: string | null
  expectedRevision: number | null
  needsPreview: boolean
  rolledBack: boolean
}

const prefix = 'cp6.fin.budget-draft.'
const records = shallowReactive(new Map<string, BudgetIntent>())
const revision = (value: unknown): value is number => typeof value === 'number' && Number.isSafeInteger(value) && value > 0
const isRv = (value: unknown): value is string => typeof value === 'string' && /^[A-Za-z0-9+/]{43}=$/.test(value)
const routes: BudgetRoute[] = ['roots', 'versions', 'lines', 'line-discard', 'version-discard', 'version-revisions', 'imports',
  'submit', 'withdraw', 'activate']

function own(value: unknown, key: string): unknown {
  if (value && typeof value === 'object' && Object.hasOwn(value, key)) return Reflect.get(value, key)
}

export function matchesBudgetReceipt(intent: unknown, result: unknown): result is BudgetReceipt {
  const command = glUuid(own(own(intent, 'command'), 'commandId'))
  const route = own(intent, 'route')
  const root = glUuid(own(result, 'rootId'))
  const expectedRoot = own(intent, 'rootId')
  if (!command || command !== glUuid(own(result, 'commandId')) || !routes.includes(route as BudgetRoute)
      || route !== own(result, 'route') || !root || (expectedRoot !== null && glUuid(expectedRoot) !== root)) return false

  const outcome = own(result, 'outcome')
  if (route === 'submit' || route === 'withdraw' || route === 'activate') {
    const input = own(intent, 'command')
    const version = glUuid(own(intent, 'versionId'))
    const expected = own(intent, 'expectedRevision')
    const head = own(input, 'expectedRv')
    const rv = own(result, 'rv')
    const submission = glUuid(own(result, 'submissionId'))
    if (!glUuid(expectedRoot) || !version || version !== glUuid(own(result, 'versionId')) || !revision(expected)
      || !isRv(head) || !isRv(rv) || !submission) return false
    if (route === 'submit') return outcome === 'PENDING_REVIEW' && head === own(result, 'previousRv') &&
      rv !== head && own(result, 'revision') === expected + 1
    if (head !== rv || expected !== own(result, 'revision') || glUuid(own(input, 'submissionId')) !== submission) return false
    if (route === 'withdraw') return outcome === 'WITHDRAW_PENDING'
    const decision = glUuid(own(input, 'decisionId'))
    if (!decision || decision !== glUuid(own(result, 'decisionId')) || !glUuid(own(result, 'receiptId'))) return false
    if (outcome === 'STALE' || outcome === 'BUDGET_APPROVAL_POLICY_STALE') return true
    const applied = own(result, 'appliedAt')
    return typeof applied === 'string' && Number.isFinite(Date.parse(applied)) &&
      (outcome === 'BUDGET_ACTIVATED' || outcome === 'BUDGET_REJECTED' || outcome === 'BUDGET_WITHDRAWN')
  }
  if (outcome !== 'COMMITTED' && !(route === 'imports' && outcome === 'NO_CHANGE')) return false
  if (route === 'roots') return expectedRoot === null

  const version = glUuid(own(result, 'versionId'))
  const expectedVersion = own(intent, 'versionId')
  const expectedRevision = own(intent, 'expectedRevision')
  const rev = own(result, 'revision')
  const rv = own(result, 'rv')
  if (!version || !revision(rev) || !isRv(rv) || (expectedVersion !== null && glUuid(expectedVersion) !== version)) return false
  if (route === 'versions') {
    if (expectedVersion !== null || rev !== 1) return false
  } else {
    const expectedRv = own(own(intent, 'command'), 'expectedRv')
    if (!isRv(expectedRv) || expectedRv !== own(result, 'previousRv') || !revision(expectedRevision)) return false
    if (outcome === 'NO_CHANGE' ? rv !== expectedRv || rev !== expectedRevision : rv === expectedRv || rev !== expectedRevision + 1) return false
  }

  const needsPreview = own(intent, 'needsPreview')
  if (typeof needsPreview !== 'boolean') return false
  if (route === 'imports' || needsPreview) {
    const preview = glUuid(own(intent, 'previewId'))
    if (!preview || preview !== glUuid(own(result, 'previewId'))) return false
  }
  return true
}

function stored(ledger: string): BudgetIntent | undefined {
  try {
    const value = JSON.parse(sessionStorage.getItem(prefix + ledger) || 'null') as BudgetIntent | null
    if (value?.ledger === ledger && routes.includes(value.route) && glUuid(value.command?.commandId)) return value
  } catch { /* 损坏的恢复记录不可用于重放。 */ }
}

export function pendingBudget(ledger: string) {
  if (!glUuid(ledger)) return
  const record = records.get(ledger) || stored(ledger)
  if (record?.stamp === identityStamp()) {
    if (!records.has(ledger)) records.set(ledger, record)
    return record
  }
  records.delete(ledger)
  sessionStorage.removeItem(prefix + ledger)
}

export function beginBudgetCommand(input: Omit<BudgetIntent, 'stamp' | 'command' | 'rolledBack'>, body: object): BudgetIntent | undefined {
  if (pendingBudget(input.ledger)) return
  const record: BudgetIntent = {
    ...input, stamp: identityStamp(), rolledBack: false,
    command: { ...JSON.parse(JSON.stringify(body)), commandId: crypto.randomUUID() },
  }
  sessionStorage.setItem(prefix + input.ledger, JSON.stringify(record))
  records.set(input.ledger, record)
  return record
}

export function isCurrentBudget(record: BudgetIntent) {
  const current = pendingBudget(record.ledger)
  const saved = stored(record.ledger)
  return current === record && saved?.stamp === record.stamp && saved.command.commandId === record.command.commandId
}

export function finishBudgetCommand(record: BudgetIntent) {
  if (!isCurrentBudget(record)) return
  sessionStorage.removeItem(prefix + record.ledger)
  records.delete(record.ledger)
}

export function retryBudgetCommand(record: BudgetIntent) {
  if (!record.rolledBack || !isCurrentBudget(record)) return
  const pending = { ...record, rolledBack: false }
  sessionStorage.setItem(prefix + pending.ledger, JSON.stringify(pending))
  records.set(pending.ledger, pending)
  return pending
}

export function markBudgetRollback(record: BudgetIntent) {
  if (!isCurrentBudget(record)) return
  const retry = { ...record, rolledBack: true }
  sessionStorage.setItem(prefix + retry.ledger, JSON.stringify(retry))
  records.set(retry.ledger, retry)
}

export function replaceBudgetInput(ledger: string) {
  const record = pendingBudget(ledger)
  if (record?.rolledBack) finishBudgetCommand(record)
}

export function forgetBudgetAuthority() {
  for (const ledger of [...records.keys()]) pendingBudget(ledger)
}
