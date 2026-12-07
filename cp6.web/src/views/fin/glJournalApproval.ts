import { identityStamp } from '@/auth/identity'
import { glUuid } from './glJournalDraft'

export type GlApprovalTarget = { journalId: string; eventId: string; revision: number }
export type GlApprovalIntent = {
  stamp: string
  ledger: string
  target: GlApprovalTarget
  action: 'submit' | 'apply-decision' | 'withdraw'
  command: {
    commandId: string
    expectedRevision: number
    reason: string
    submissionId?: string
    decisionId?: string
    expectedRowVersion?: string
  }
  knownRollback: boolean
}

export type GlApprovalStatus = {
  journalId: string
  revision: number
  submissionId: string | null
  decisionId: string | null
  approvalState: string
  businessState: string
  application: string | null
  outcomeCode: string | null
  canSubmit: boolean
  canApply: boolean
  canWithdraw: boolean
  rowVersion: string
}

function field(candidate: unknown, name: string): unknown {
  if (candidate && typeof candidate === 'object' && Object.hasOwn(candidate, name)) return Reflect.get(candidate, name)
}

function validRevision(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value > 0
}

export function matchesApprovalResult(intent: unknown, result: unknown): boolean {
  const target = field(intent, 'target')
  const command = field(intent, 'command')
  const id = glUuid(field(command, 'commandId'))
  const journal = glUuid(field(target, 'journalId'))
  const event = glUuid(field(target, 'eventId'))
  const revision = field(target, 'revision')
  const action = field(intent, 'action')
  const state = field(result, 'state')
  const identity = field(result, 'approval')
  const submitted = glUuid(field(identity, 'submissionId'))
  const decision = glUuid(field(command, 'decisionId'))
  const knownSubmission = glUuid(field(command, 'submissionId'))
  const expectedState = action === 'submit' ? state === 'PENDING_REVIEW' && field(identity, 'decisionId') === null
    : action === 'withdraw' ? state === 'WITHDRAW_PENDING' && knownSubmission === submitted && field(identity, 'decisionId') === null
      : action === 'apply-decision' && knownSubmission === submitted && !!decision && decision === glUuid(field(identity, 'decisionId'))
        && typeof state === 'string' && ['REJECTED', 'WITHDRAWN', 'BLOCKED', 'STALE'].includes(state)
  return !!id && !!journal && !!event && validRevision(revision) && revision === field(command, 'expectedRevision')
    && id === glUuid(field(result, 'commandId')) && journal === glUuid(field(result, 'journalId'))
    && event === glUuid(field(result, 'eventId')) && revision === field(result, 'revision')
    && field(result, 'kind') === 'COMPLETED' && !!submitted && expectedState
}

export function matchesApprovalStatus(target: unknown, result: unknown): result is GlApprovalStatus {
  const journal = glUuid(field(target, 'journalId'))
  const revision = field(target, 'revision')
  const approvalState = field(result, 'approvalState')
  const businessState = field(result, 'businessState')
  const submission = field(result, 'submissionId')
  const decision = field(result, 'decisionId')
  const application = field(result, 'application')
  const outcome = field(result, 'outcomeCode')
  const rowVersion = field(result, 'rowVersion')
  return !!journal && validRevision(revision) && journal === glUuid(field(result, 'journalId'))
    && revision === field(result, 'revision') && typeof approvalState === 'string' && approvalState.length > 0
    && typeof businessState === 'string' && businessState.length > 0
    && (approvalState === 'NOT_SUBMITTED' ? submission === null : !!glUuid(submission))
    && (['APPROVED', 'REJECTED', 'WITHDRAWN', 'STALE'].includes(approvalState) ? !!glUuid(decision) : decision === null)
    && (application === null ? outcome === null : typeof application === 'string' && application.length > 0
      && typeof outcome === 'string' && outcome.length > 0)
    && typeof field(result, 'canSubmit') === 'boolean' && typeof field(result, 'canApply') === 'boolean'
    && typeof field(result, 'canWithdraw') === 'boolean' && typeof rowVersion === 'string' && rowVersion.length > 0
}

function key(ledger: string, target: GlApprovalTarget) {
  return `cp6.fin.gl.approval.${glUuid(ledger)}.${glUuid(target.journalId)}`
}

export function pendingApproval(ledger: string, target: GlApprovalTarget): GlApprovalIntent | null {
  if (!glUuid(ledger) || !glUuid(target.journalId) || !glUuid(target.eventId) || !validRevision(target.revision)) return null
  const name = key(ledger, target)
  const saved = sessionStorage.getItem(name)
  if (!saved) return null
  try {
    const record = JSON.parse(saved) as GlApprovalIntent
    const action = record.action
    if (record.stamp === identityStamp() && glUuid(record.ledger) === glUuid(ledger)
      && glUuid(record.target.journalId) === glUuid(target.journalId) && glUuid(record.target.eventId) === glUuid(target.eventId)
      && validRevision(record.target.revision) && record.target.revision === record.command.expectedRevision
      && glUuid(record.command.commandId) && typeof record.knownRollback === 'boolean'
      && typeof record.command.reason === 'string' && record.command.reason.trim().length > 0
      && (action === 'submit' || action === 'withdraw' && glUuid(record.command.submissionId)
        || action === 'apply-decision' && glUuid(record.command.submissionId) && glUuid(record.command.decisionId)
          && typeof record.command.expectedRowVersion === 'string' && record.command.expectedRowVersion.length > 0)) return record
  } catch { /* 丢弃无法恢复的本地记录。 */ }
  sessionStorage.removeItem(name)
  return null
}

export function rememberApproval(record: GlApprovalIntent) {
  sessionStorage.setItem(key(record.ledger, record.target), JSON.stringify(record))
}

export function clearApproval(record: GlApprovalIntent) {
  const name = key(record.ledger, record.target)
  if (sessionStorage.getItem(name) === JSON.stringify(record)) sessionStorage.removeItem(name)
}

export function markApprovalRollback(record: GlApprovalIntent) {
  const name = key(record.ledger, record.target)
  if (sessionStorage.getItem(name) === JSON.stringify(record)) rememberApproval({ ...record, knownRollback: true })
}
