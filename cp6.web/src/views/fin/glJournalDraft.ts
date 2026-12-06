import { reactive } from 'vue'
import { identityStamp } from '@/auth/identity'

export interface GlDraftLine {
  lineId: string
  side: 'DEBIT' | 'CREDIT'
  originalAmount: string
  rate: string | null
  memo: string | null
  account?: { kind: 'SELECT' | 'KEEP' | 'CLEAR'; locator: string | null } | null
}

export interface GlDraftContent {
  voucherDate: string
  currency: string
  description: string
  lines: GlDraftLine[]
}

export interface GlDraftCommand {
  commandId: string
  expectedRevision: number
  draft: GlDraftContent
}

interface GlTarget {
  journalId: string
  eventId: string
  revision: number
}

export interface PendingGlDraft {
  stamp: string
  ledgerId: string
  target: GlTarget | null
  command: GlDraftCommand
  knownRollback: boolean
}

export interface GlDraftResult {
  kind: 'COMPLETED'
  commandId: string
  eventId: string
  journalId: string
  revision: number
  state: 'DRAFT'
}

const records = reactive(new Map<string, PendingGlDraft>())
const prefix = 'cp6.fin.gl.draft.'
const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/

function field(candidate: unknown, name: string): unknown {
  if (candidate && typeof candidate === 'object' && Object.hasOwn(candidate, name)) return Reflect.get(candidate, name)
}

export function glUuid(candidate: unknown): string | undefined {
  if (typeof candidate !== 'string') return
  let value = candidate.toLowerCase()
  if ((value.startsWith('{') && value.endsWith('}')) || (value.startsWith('(') && value.endsWith(')')))
    value = value.slice(1, -1)
  if (/^[0-9a-f]{32}$/.test(value))
    value = `${value.slice(0, 8)}-${value.slice(8, 12)}-${value.slice(12, 16)}-${value.slice(16, 20)}-${value.slice(20)}`
  if (uuidPattern.test(value) && value !== '00000000-0000-0000-0000-000000000000') return value
}

function revision(candidate: unknown): candidate is number {
  return typeof candidate === 'number' && Number.isSafeInteger(candidate) && candidate >= 0
}

export function matchesGlDraftResult(record: unknown, result: unknown): result is GlDraftResult {
  const command = field(record, 'command')
  const key = glUuid(field(command, 'commandId'))
  const expectedRevision = field(command, 'expectedRevision')
  const target = field(record, 'target')
  const journalId = glUuid(field(result, 'journalId'))
  const eventId = glUuid(field(result, 'eventId'))
  const resultRevision = field(result, 'revision')
  if (!key || !revision(expectedRevision) || !journalId || !eventId || !revision(resultRevision)) return false
  if (field(result, 'kind') !== 'COMPLETED' || field(result, 'state') !== 'DRAFT'
      || key !== glUuid(field(result, 'commandId')) || resultRevision !== expectedRevision + 1) return false
  if (target === null) return expectedRevision === 0
  const targetJournal = glUuid(field(target, 'journalId'))
  const targetEvent = glUuid(field(target, 'eventId'))
  return !!targetJournal && !!targetEvent && targetJournal === journalId && targetEvent === eventId
    && field(target, 'revision') === expectedRevision && expectedRevision > 0
}

export function pendingGlDraft(ledgerId: string): PendingGlDraft | undefined {
  if (!glUuid(ledgerId)) return
  const storageKey = prefix + ledgerId
  let record = records.get(ledgerId)
  if (!record) {
    const raw = sessionStorage.getItem(storageKey)
    if (raw) {
      try {
        const saved = JSON.parse(raw) as PendingGlDraft
        if (saved.ledgerId === ledgerId && glUuid(saved.command?.commandId) && revision(saved.command.expectedRevision)) {
          records.set(ledgerId, saved)
          record = records.get(ledgerId)
        }
      } catch { /* 损坏的记录不得当作可重放命令。 */ }
    }
  }
  if (record?.stamp === identityStamp()) return record
  records.delete(ledgerId)
  sessionStorage.removeItem(storageKey)
}

export function beginGlDraft(ledgerId: string, target: GlTarget | null, draft: GlDraftContent): PendingGlDraft {
  const previous = pendingGlDraft(ledgerId)
  if (previous) return previous
  const record: PendingGlDraft = {
    stamp: identityStamp(), ledgerId,
    target: target ? { journalId: target.journalId, eventId: target.eventId, revision: target.revision } : null,
    knownRollback: false,
    command: { commandId: crypto.randomUUID(), expectedRevision: target?.revision ?? 0, draft: JSON.parse(JSON.stringify(draft)) },
  }
  sessionStorage.setItem(prefix + ledgerId, JSON.stringify(record))
  records.set(ledgerId, record)
  return records.get(ledgerId)!
}

export function isCurrentGlDraft(record: PendingGlDraft): boolean {
  return pendingGlDraft(record.ledgerId) === record
}

export function replaceGlDraft(ledgerId: string): boolean {
  const record = pendingGlDraft(ledgerId)
  if (record && !record.knownRollback) return false
  if (record) finishGlDraft(record)
  return true
}

export function finishGlDraft(record: PendingGlDraft): void {
  if (!isCurrentGlDraft(record)) return
  if (persisted(record)) sessionStorage.removeItem(prefix + record.ledgerId)
  records.delete(record.ledgerId)
}

export function setGlDraftRollback(record: PendingGlDraft, knownRollback: boolean): boolean {
  if (!isCurrentGlDraft(record) || !persisted(record)) return false
  sessionStorage.setItem(prefix + record.ledgerId, JSON.stringify({ ...record, knownRollback }))
  record.knownRollback = knownRollback
  return true
}

function persisted(record: PendingGlDraft): boolean {
  const raw = sessionStorage.getItem(prefix + record.ledgerId)
  if (raw === null) return false
  try {
    const saved = JSON.parse(raw) as PendingGlDraft
    return saved.stamp === record.stamp && saved.command?.commandId === record.command.commandId
  } catch { return false }
}

export function clearGlDraftAuthority(): void {
  records.clear()
  const keys = Object.keys(sessionStorage).filter(key => key.startsWith(prefix))
  for (const key of keys) pendingGlDraft(key.slice(prefix.length))
}
