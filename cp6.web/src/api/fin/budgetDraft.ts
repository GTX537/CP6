import http from '../http'
import type { ContentReference } from '../pub/fileContent'

export interface BudgetLedger { id: string; legalEntityKey: string; ledgerKey: string; currency: string; businessDate: string }
export interface BudgetPeriod { id: string; number: number; start: string; end: string }
export interface BudgetCalendar { calendarId: string; fiscalYear: number; currency: string; digest: string; periods: BudgetPeriod[] }
export interface BudgetRoot { id: string; calendarId: string; fiscalYear: number; name: string; currency: string }
export interface BudgetVersion { id: string; rootId: string; versionNo: number; revision: number; rv: string; name: string; state: string }
export interface BudgetSource { owner: string; id: string; version: string; digest: string; purpose: string }
export interface BudgetMasterChoice { code: string; name: string; reference: BudgetSource }
export interface BudgetMasterChoices { accounts: BudgetMasterChoice[]; centers: BudgetMasterChoice[] }
export interface BudgetPeriodValue { periodId: string; value: string }
export type BudgetSpread =
  | { kind: 'EVEN'; annualAmount: string }
  | { kind: 'SEASONAL'; annualAmount: string; periodWeights: BudgetPeriodValue[] }
  | { kind: 'MANUAL'; periodAmounts: BudgetPeriodValue[] }
export type BudgetDimension = { kind: 'ALL' } | { kind: 'EXACT'; reference: BudgetSource }
export interface BudgetLine {
  id: string
  bucket: { account: BudgetSource; center: BudgetSource | null; costObject: BudgetSource | null }
  spreadInput: BudgetSpread
  annualAmount: string
  periodAmounts: BudgetPeriodValue[]
  memo: string | null
  controlMode: string | null
  controlBasis: string | null
}
export interface BudgetDetail { version: BudgetVersion; calendar: BudgetCalendar; lines: BudgetLine[] }
export interface BudgetImportRow { rowNumber: number; action: string; issue: string | null; before: BudgetLine | null; after: BudgetLine | null }
export interface BudgetImportPreview {
  previewId: string; versionId: string; expectedRv: string; expiresAt: string; ready: boolean
  rows: BudgetImportRow[]; totalBefore: string; totalAfter: string
}
export type BudgetRoute = 'roots' | 'versions' | 'lines' | 'line-discard' | 'version-discard' | 'version-revisions' | 'imports'
  | 'submit' | 'withdraw' | 'activate'
export interface BudgetReview {
  versionId: string; rv: string; submissionId: string | null; decisionId: string | null
  approval: string; application: string; active: string | null; replaces: string | null
  receiptId: string | null; appliedAt: string | null
}
export interface BudgetReceipt {
  commandId: string; route: BudgetRoute; rootId: string; versionId: string | null; revision: number | null
  previewId: string | null; inserted: number; updated: number; unchanged: number; outcome: 'COMMITTED' | 'NO_CHANGE'
    | 'PENDING_REVIEW' | 'WITHDRAW_PENDING' | 'STALE' | 'BUDGET_ACTIVATED' | 'BUDGET_REJECTED' | 'BUDGET_WITHDRAWN' | 'BUDGET_APPROVAL_POLICY_STALE'
  submissionId?: string; decisionId?: string; receiptId?: string; appliedAt?: string
  rv: string | null; previousRv: string | null
}
export type BudgetCommandReply = BudgetReceipt | { kind: 'OUTCOME_UNKNOWN'; commandId: string; route: BudgetRoute; queryPath: string }
export interface BudgetActualBucket {
  id: string; source: BudgetLine['bucket']; centerKind: 'ALL' | 'EXACT'; costObjectKind: 'ALL' | 'EXACT'
  amounts: BudgetPeriodValue[]
}
export interface BudgetActualSnapshot { id: string; calendar: BudgetCalendar; evidence: { cut: BudgetSource; buckets: BudgetActualBucket[] }; total: string }
export interface BudgetMapping { id: string; rootId: string; snapshotId: string; expiresAt: string; totalBefore: string; totalAfter: string; lines: BudgetLine[] }

const base = '/fin/budget/v1'
const scope = (ledger: string) => ({ headers: { 'X-Finance-Ledger': ledger } })
export const budgetDraftApi = {
  options: () => http.get<unknown, BudgetLedger[]>(base + '/options'),
  roots: (ledger: string) => http.get<unknown, BudgetRoot[]>(base + '/budgets', scope(ledger)),
  calendar: (ledger: string, fiscalYear: number) =>
    http.get<unknown, BudgetCalendar>(base + '/creation-contexts', { ...scope(ledger), params: { fiscalYear } }),
  versions: (ledger: string, root: string) => http.get<unknown, BudgetVersion[]>(base + '/budgets/' + root + '/versions', scope(ledger)),
  detail: (ledger: string, version: string) => http.get<unknown, BudgetDetail>(base + '/versions/' + version + '/context', scope(ledger)),
  review: (ledger: string, version: string) => http.get<unknown, BudgetReview>(base + '/versions/' + version + '/approval', scope(ledger)),
  masters: (ledger: string) => http.get<unknown, BudgetMasterChoices>(base + '/master-selections', scope(ledger)),
  template: (ledger: string, version: string) => http.get<unknown, Blob>(
    base + '/import-template', { ...scope(ledger), params: { versionId: version }, responseType: 'blob' }),
  preview: (ledger: string, version: string, file: ContentReference, mode: string, expectedRv: string) =>
    http.post<unknown, BudgetImportPreview>(base + '/versions/' + version + '/import-previews',
      { file, mode, expectedRv }, scope(ledger)),
  actual: (ledger: string, value: { calendarId: string; fiscalYear: number; policy: BudgetSource; exactCut?: BudgetSource }) =>
    http.post<unknown, BudgetActualSnapshot>(base + '/actual-copy-snapshots', value, scope(ledger)),
  mapping: (ledger: string, root: string, value: {
    snapshotId: string
    periods: { sourcePeriodId: string; targetPeriodId: string }[]
    dimensions: { sourceBucketId: string; account: BudgetSource; center: BudgetDimension; costObject: BudgetDimension }[]
  }) => http.post<unknown, BudgetMapping>(base + '/budgets/' + root + '/copy-mapping-proposals', value, scope(ledger)),
  command: (ledger: string, method: 'POST' | 'PUT', path: string, body: object) =>
    http.request<unknown, BudgetCommandReply>({ ...scope(ledger), method, url: base + path, data: body }),
  recover: (ledger: string, route: BudgetRoute, command: string) =>
    http.get<unknown, BudgetReceipt>(base + '/commands/' + route + '/' + command, scope(ledger)),
}
