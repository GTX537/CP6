import type { QuotationCalcDto, QuotationDetailDto, QuotationDto } from '@/types/erp/quotation'

export type LegacyQuote = Partial<QuotationDto>
type NullableFields<T> = { [K in keyof T]: undefined extends T[K] ? T[K] | null : T[K] }
type LegacySnapshot = NullableFields<Omit<QuotationDto, 'calcs' | 'details'>> & {
  currencyCd?: string | null; validUntilUtc?: string | null; orderType?: string | null
  orderDeliveryDate?: string | null; customerAcceptedAtUtc?: string | null
  customerAcceptanceReference?: string | null; customerAcceptedBy?: string | null
  calcs: NullableFields<QuotationCalcDto>[]; details: NullableFields<QuotationDetailDto>[]
}
interface LegacyFields {
  qtnNo: string; qtnNoMain: number; qtnNoBranch: number; acceptedContentSha256?: string | null
  calcs: { qtnNo: string; qtnCalcNo: string; fscManagementNo?: string | null }[]
  details: { qtnNo: string; detailNo: number; qtnCalcNo?: string | null }[]
}
export type Action = 'CREATE' | 'COPY' | 'SAVE' | 'SUBMIT' | 'RECEIVE' | 'APPLY' | 'SEAL' | 'WITHDRAW' | 'REVISE'
export interface Reference { owner: string; id: string; version: string; digest: string; purpose: string }
type Product = Omit<Reference, 'purpose'>
interface EstimateVersion { estimateId: string; versionNo: number; digest: string }
export interface Estimate {
  version: EstimateVersion; controlRevision: number; slot: number
  acceptedAssumptions: { bindingId: string; digest: string }[]
  disclosureDigest: string; sourceSetDigest: string
}
interface Disclosure {
  lineId: string; version: EstimateVersion; relation: Reference; detail: Reference
  evidence: Pick<Reference, 'owner' | 'id' | 'digest'>
  disclosure: {
    declaredMaterialIdentityIds: string[]; excludedMaterialIds: string[]; manualUsageLineIds: string[]
    unresolvedFields: { path: string; reason: string; ownerToClarify?: string | null }[]; digest: string
  }
}
interface QuoteLine {
  lineId: string; displaySequence: number; itemName1: string; itemName2?: string | null
  quantity?: string | null; unit?: string | null; unitPrice?: string | null; printTotal: boolean
  priceSource?: string | null; priceReason?: string | null; zeroPriceReason?: string | null
  product?: Product | null; productType?: string | null; priceRef?: Reference | null
  estimate?: Estimate | null; lineTerms?: string | null
}
type Notes = (string | null | undefined)[]
interface Terms {
  projectNoParent?: string | null; projectNoChild?: string | null; projectNoMaterial?: string | null
  contactPerson?: string | null; deliveryLocation?: string | null; deliveryDeadline?: string | null
  freight?: string | null; paymentCondition?: string | null; orderType?: string | null; dimensionPrint?: string | null
  qtnNotes: Notes; calcNotes: Notes; memo: Notes; printTotal: boolean
}
export interface QuoteBody {
  title: string; legalEntityKey: string; baseCd: string; staffCd: string; offerKey: string
  manualOriginReason: string; mode: string; currency?: string | null; requiredDate?: string | null
  customer?: Reference | null; validUntilUtc?: string | null; engineeringLineId?: string | null
  lines: QuoteLine[]; terms: Terms
}
export interface Command {
  quoteId: string; operationId: string; action: Action; reason: string; ifMatch?: string | null
  body?: QuoteBody | null; legacyNo?: string | null; context?: string | null
  submissionId?: string | null; decisionId?: string | null
  engineering?: { policy: Reference; finding: Reference } | null; copyFrom?: string | null; copyVersion?: number | null
  corrections?: { referenceId: string; originalDigest: string; correctionKey: string; reason: string }[] | null
}
export interface Money { net: string; tax: string; gross: string }
export interface Amounts extends Money { lines: (Money & { lineId: string })[] }
export interface Candidate { label: string; body: QuoteBody }
interface SourceReply { quoteId: string; eTag: string; request: QuoteBody }
export interface Candidates extends SourceReply { items: Candidate[] }
interface Price {
  reference: Reference; proof: Reference; bpId: string; product: Product; unit: string; unitPrice: string
  currency: string; minimumQuantity: string; maximumQuantity?: string | null; validFrom: string; validUntil?: string | null
}
export interface Sources {
  customer: Reference; customerKey: string; customerDisplay: string; currency: Reference; currencyCode: string
  base: Reference; staff: Reference; tax: Reference; taxRate: string; taxKind: string
  priceDigits: number; minorDigits: number; validUntil: string
  policy: { reference: Reference; allowManualPrice: boolean; allowZeroPrice: boolean; allowNoEstimate: boolean; minimumApprovers: number }
  fx?: { rateVersion: Reference; root: string; quoteCurrency: string; rate: string; baseCurrency: string; businessDate: string } | null
  lines: { lineId: string; product: Product; productType: string; price?: Price | null
    unit: { reference: Reference; unitKey: string; dimension: string; quantityScale: number } }[]
}
export interface Summary {
  quoteId: string; revision: number; versionNo: number; title: string; phase: string
  evidenceMode: 'DEMO' | 'REAL'; currency?: string | null; redactedFields: string[]
  net?: string | null; tax?: string | null; gross?: string | null
}
export interface Selection extends SourceReply {
  context: string; expiresAt: string; totals: Amounts; sources: Sources
  subject: {
    tenantId: string; environmentId: string; bodyDigest: string; quoteId: string; lineId: string
    customerKey: string; offerKey: string; legalEntityKey: string; quantity: number; unit: string; requiredDate: string
    product: Product; productType: string; mode: string; hasEstimate: boolean
  }
}
export interface QuoteReceipt {
  recoveryScope?: { tenantId: string; environmentId: string; actorId: string; impersonatorId: string } | null
  quoteId: string; operationId: string; action: Action; intentDigest: string; revision: number
  eTag: string; versionNo: number; phase: string; evidenceMode: 'DEMO' | 'REAL'; body: QuoteBody
  totals?: Amounts | null; versionDigest?: string | null; decision?: string | null
  decisionId?: string | null; submissionId?: string | null; applicationId?: string | null
  disclosures?: Disclosure[] | null
  conditions?: { conditionId: string; kind: string; text: string; owner: string; requiredBefore: string }[] | null
  request?: Command | null; sources?: Sources | null; outcome: string
  copiedFrom?: string | null; copiedVersion?: number | null; legacy?: LegacySnapshot | null; legacyFields?: LegacyFields | null
}

// 不保存上次操作的请求、金额、展示用披露或历史比较页。
export type QuoteBasis = Pick<QuoteReceipt, 'quoteId' | 'eTag' | 'phase' | 'evidenceMode' | 'versionNo' |
  'body' | 'sources' | 'submissionId' | 'decisionId' | 'decision' | 'applicationId' |
  'copiedFrom' | 'copiedVersion' | 'legacy' | 'legacyFields'> & { selectedSources?: Sources }
export interface QuoteIntent {
  identityStamp: string; status: 'UNKNOWN' | 'RETRY'; command: Command; basis?: QuoteBasis
}
export interface QuoteReply<T> { code?: number | string; data: T; message?: string }
