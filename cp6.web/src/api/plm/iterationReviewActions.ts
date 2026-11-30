import http from '../http'
import type { EngineeringEnvelope, EngineeringReference } from './engineeringProducts'
import type { NativeReviewTask, NativeReviewCommand, NativeReviewResult, NativeReviewResolution } from './requirementSetReview'
import { requirementSetReviewApi } from './requirementSetReview'
export interface IterationReceipt {
  receiptId: string; receiptStreamId: string; receiptRevision: string; previousReceiptId: string | null
  submissionId: string; decisionId: string; producerOwner: string; action: string; application: string; outcomeCode: string
  subject: { businessOwner: string; subjectId: string; businessRevision: string }
}
export interface IterationApplication { requiredReadActions?: string[];
  iterationId: string; submissionId: string; etag: string; state: string; controlRowVersion: string | null; businessStage: string
  receiptStreamId: string | null; decisionId: string | null; decision: string | null; receipt: IterationReceipt | null
  application: { id: string; approved: boolean; businessStage: string; appliedIteration: EngineeringReference } | null
  decisionReason?: string | null
  decisionEvidence?: { owner: string; id: string; version: string } | null
  decisionEvidenceDigest?: { algorithm: string; canonicalizationVersion: string; value: string } | null
  withdrawalDelivery?: { state: string; attempts: number; error: string | null } | null
  withdrawalAuthorizations?: { commandId: string; previousCommandId: string | null; state: string; actualHandlerId: string; requesterId: string; grantId: string | null; grantRevision: string | null }[]
}
export interface IssueTarget { kind: 'PROCESS' | 'CANDIDATE'; candidate: EngineeringReference | null; path: string | null }
export interface ReviewIssue {
  id: string; iterationId: string; submissionId: string; revision: string; target: IssueTarget; text: string; authorId: string
  responsibleId: string; dueDate: string; severity: 'BLOCKING' | 'NON_BLOCKING'; state: string; verifiedBy: string | null
  responses: { id: string; actorId: string; at: string; text: string; evidence: EngineeringReference[]; correctiveNote: boolean }[]
}
export interface IssueContext { requiredReadActions?: string[]; iterationId: string; etag: string; issues: ReviewIssue[] }
export interface IssueCommand {
  operationId: string; submissionId: string; issueId: string; action: 'CREATE' | 'RESPOND' | 'VERIFY' | 'DOWNGRADE' | 'NOTE'
  expectedRevision: string | null; text: string; target: IssueTarget | null; responsibleId: string | null; dueDate: string | null
  evidence: EngineeringReference[] | null; reason: string
}
export interface ApplicationResult { operationId: string; objectId: string; receipt: IterationReceipt }
export interface IssueResult { operationId: string; iterationId: string; issue: ReviewIssue }
export interface WithdrawalResult {
  operationId: string; iterationId: string; state: 'WITHDRAWN' | 'CONFLICT'; transportCommandId: string | null
  appliedReceipt: IterationReceipt | null
  previousCommandId?: string | null
  fact: { submissionId: string; owner: string; ownerCommandId: string; subject: { subjectId: string }; scope: { environmentId: string; tenantId: string }; actor: { actualHandlerId: string } } | null
}
export interface BusinessGrant { grantId: string; revision: string; version: string; iterationId: string; submissionId: string; grantorId: string; delegateId: string; fromUtc: string; toUtc: string; actions: string[]; enabled: boolean; operationId: string; recordedAtUtc: string; reason: string }
export interface BusinessGrantCommand { operationId: string; submissionId: string; grantId: string | null; expectedVersion: string | null; delegateId: string; fromUtc: string; toUtc: string; actions: string[]; enabled: boolean; reason: string }
export interface BusinessGrantResult { operationId: string; grant: BusinessGrant }
export type ActionKind = 'APPLICATION' | 'ISSUE' | 'WITHDRAWAL' | 'BUSINESS_GRANT'
export type ActionResult = ApplicationResult | IssueResult | WithdrawalResult | BusinessGrantResult
export interface ActionOperation { operationId: string; state: 'COMMITTED' | 'CLOSED' | 'UNKNOWN'; result?: ActionResult | null }
export interface IterationTask { submissionId: string; iterationId: string; task: NativeReviewTask }
const root = '/engineering-iterations/owner-v1'
// 问题核销和应用要在事务内复核冻结来源与所有答复证据。超时后仍按原键恢复。
const reviewMutationTimeout = 60_000
const operationPath = { APPLICATION: 'review-application-operations', ISSUE: 'review-issue-operations', WITHDRAWAL: 'review-withdrawal-operations', BUSINESS_GRANT: 'review-business-grant-operations' }
const acting = (behalf?: string) => behalf ? { 'X-Acting-As': behalf } : {}
export const iterationReviewActions = {
  context: (id: string, submission: string) => http.get<any, EngineeringEnvelope<IterationApplication>>(`${root}/${encodeURIComponent(id)}/review-submissions/${encodeURIComponent(submission)}/application`),
  issues: (id: string) => http.get<any, EngineeringEnvelope<IssueContext>>(`${root}/${encodeURIComponent(id)}/review-issues`),
  issue: (id: string, etag: string, body: IssueCommand, behalf?: string) => http.post<any, EngineeringEnvelope<IssueResult>>(`${root}/${encodeURIComponent(id)}/review-issues`, body, { timeout: reviewMutationTimeout, headers: { 'If-Match': etag, ...acting(behalf) } }),
  apply: (id: string, etag: string, body: { operationId: string; submissionId: string; expectedReceiptId: string | null; reason: string }, behalf?: string, reauthorize = false) => http.post<any, EngineeringEnvelope<ApplicationResult>>(`${root}/${encodeURIComponent(id)}/review-application${reauthorize ? '/reauthorize' : ''}`, body, { timeout: reviewMutationTimeout, headers: { 'If-Match': etag, ...acting(behalf) } }),
  businessGrants: (id: string, submission: string) => http.get<any, EngineeringEnvelope<BusinessGrant[]>>(`${root}/${encodeURIComponent(id)}/review-submissions/${encodeURIComponent(submission)}/business-grants`),
  grantBusiness: (id: string, body: BusinessGrantCommand) => http.post<any, EngineeringEnvelope<BusinessGrantResult>>(`${root}/${encodeURIComponent(id)}/review-business-grants`, body),
  withdraw: async (id: string, submission: string, version: string, body: { commandId: string; reason: string }, behalf?: string, previous?: string): Promise<EngineeringEnvelope<WithdrawalResult>> => {
    try { return await http.post<any, EngineeringEnvelope<WithdrawalResult>>(`${root}/${encodeURIComponent(id)}/review-submissions/${encodeURIComponent(submission)}/${previous ? `withdrawals/${encodeURIComponent(previous)}/reauthorize` : 'withdraw'}`, body, { headers: { 'If-Match': `"${version}"`, ...acting(behalf) } }) }
    catch (e: any) { if (e?.response?.status === 409 && e?.response?.data?.data?.state === 'CONFLICT') return e.response.data; throw e }
  },
  operation: (kind: ActionKind, id: string, close: boolean) => close
    ? http.post<any, EngineeringEnvelope<ActionOperation>>(`${root}/${operationPath[kind]}/${encodeURIComponent(id)}/close`, {})
    : http.get<any, EngineeringEnvelope<ActionOperation>>(`${root}/${operationPath[kind]}/${encodeURIComponent(id)}`),
  tasks: (submission: string) => http.get<any, IterationTask[]>(`/oa/tasks/iteration-review/${encodeURIComponent(submission)}`),
  task: (id: string) => requirementSetReviewApi.task(id),
  decide: (id: string, input: NativeReviewCommand): Promise<NativeReviewResult> => requirementSetReviewApi.decide(id, input),
  decisionOperation: (id: string, task: string, close: boolean): Promise<NativeReviewResolution> => requirementSetReviewApi.decisionOperation(id, task, close),
}
