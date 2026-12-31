import http from '../http'
import type { AxiosRequestConfig } from 'axios'
import type { QuoteSalesLine } from '@/views/erp/quote/quoteOrderChecks'

export interface SalesDraftEvidence {
  owner: string
  contractId: string
  contractVersion: string
  evidenceId: string
  evidenceVersion: string
  contentDigest: string
}

export interface SalesDraftQuantity {
  value: string
  uom: SalesDraftEvidence
}

export interface SalesDraftLine {
  orderLineId: string | null
  displaySequence: number
  lineKind: 'GOODS' | 'SERVICE'
  item: SalesDraftEvidence | null
  quantity: SalesDraftQuantity | null
  priceTerms: {
    priceUom: SalesDraftEvidence; priceBasisQty: string; unitPrice: string; currency: SalesDraftEvidence
    discounts: { policy: SalesDraftEvidence; kind: string; value: string | null; sequence: number; currency: string | null }[]
    taxTreatment: SalesDraftEvidence | null; roundingPolicy: SalesDraftEvidence | null; zeroPriceReason: string | null
  } | null
  sourceLine: SalesDraftEvidence | null
}

export interface SalesDraftDate {
  kind: string; date: string | null; instantUtc: string | null; node: string; timeZone: string; calendar: SalesDraftEvidence
}
export interface SalesDraftCondition {
  conditionId: string; ownerContract: string; policy: SalesDraftEvidence | null; requiredness: string
  evidenceState: string; evidence: SalesDraftEvidence | null; requiredBefore: string; blockedActions: string[]
}
export interface SalesDraftSchedule {
  scheduleId: string | null
  orderLineId: string
  quantity: SalesDraftQuantity
  requiredDate: SalesDraftDate | null
  promisedDate: SalesDraftDate | null
  supplyTarget: {
    transactionQuantity: SalesDraftQuantity; standardQuantity: SalesDraftQuantity; conversion: SalesDraftEvidence | null
    site: string; requiredDate: SalesDraftDate; supplyMode: string; purposeEvidence: SalesDraftEvidence[]
    technical: { item: SalesDraftEvidence; revision: SalesDraftEvidence | null; baseline: SalesDraftEvidence | null
      configuration: SalesDraftEvidence | null; applicability: SalesDraftCondition[] }
  } | null
}

export interface SalesDraftBody {
  editingVersion: string
  soldTo: SalesDraftEvidence | null
  billTo: SalesDraftEvidence | null
  payer: SalesDraftEvidence | null
  currency: SalesDraftEvidence | null
  paymentTerms: SalesDraftEvidence | null
  deliveryTerms: SalesDraftEvidence | null
  shipTo: SalesDraftEvidence | null
  responsibleActor: string | null
  customerOrderReference: string | null
  supplementalSourceEvidence?: SalesDraftEvidence[] | null
  lines: SalesDraftLine[]
  schedules: SalesDraftSchedule[]
  notes: string | null
}

export interface SalesDraftView {
  orderId: string
  orderNumber: string
  lifecycle: string
  etag: string
  editingVersion: string | null
  effectiveVersion: string | null
  draft: SalesDraftBody | null
  effective: SalesDraftBody | null
  salesOrganization: string
  sourceKind: string
  missingConditions: SalesDraftCondition[]
  asOf: string
  quoteLines?: QuoteSalesLine[]
}

export interface SalesDraftPreview {
  previewId: string
  orderId: string
  editingVersion: string
  originalDigest: string
  rowCount: number
  errors: { row: number; rowKey: string | null; field: string; code: string }[]
  expiresAt: string
}

export type SalesDraftOperation = 'ORD_DRAFT_CREATE' | 'ORD_DRAFT_SAVE' | 'ORD_DRAFT_CANCEL' | 'ORD_DRAFT_IMPORT_CONFIRM'

export interface SalesDraftLocator {
  operation: SalesDraftOperation
  commandKey: string
}
export interface SalesDraftTarget extends SalesDraftLocator {
  targetId: string | null
  targetVersion: string
  etag: string | null
  quoted?: boolean
}
export interface SalesDraftCommand extends SalesDraftTarget { body: string }

export interface SalesDraftReceipt {
  locator: SalesDraftLocator
  receiptId: string
  outcome: 'COMMITTED'
  scope: 'ENTITY_APPLY'
  targetId: string
  targetVersion: string
  canOpen: boolean
  completedAt: string
  replayed: boolean
  noEffectProven: boolean
  finalityEvidence: SalesDraftEvidence | null
}

const base = '/main/v1/sales-orders'
const draft = (order: string) => `${base}/${encodeURIComponent(order)}`
const localErrors: AxiosRequestConfig & { handleErrorLocally: boolean } = {
  handleErrorLocally: true,
  transformResponse(raw: string, headers) {
    if (!String(headers?.['cache-control'] ?? '').split(',').some(x => x.trim().toLowerCase() === 'no-store'))
      throw Error('销售草稿响应缺少禁止缓存指令')
    return JSON.parse(raw)
  },
}

export const salesOrderDraft = {
  read(order: string) {
    return http.get<unknown, SalesDraftView>(`${draft(order)}/draft`, localErrors)
  },
  preview(order: string, etag: string, file: File) {
    const body = new FormData()
    body.append('file', file)
    return http.post<unknown, SalesDraftPreview>(`${draft(order)}/draft/import-previews`, body,
      { ...localErrors, headers: { 'If-Match': etag } })
  },
  send(command: SalesDraftCommand) {
    const config = {
      ...localErrors,
      headers: {
        'Content-Type': 'application/json',
        'Idempotency-Key': command.commandKey,
        ...(command.etag ? { 'If-Match': command.etag } : {}),
      },
    }
    if (command.operation === 'ORD_DRAFT_CREATE')
      return http.post<unknown, SalesDraftReceipt>(base, command.body, config)
    const target = draft(command.targetId!)
    if (command.operation === 'ORD_DRAFT_SAVE')
      return http.put<unknown, SalesDraftReceipt>(`${target}/draft`, command.body, config)
    const path = command.operation === 'ORD_DRAFT_CANCEL' ? 'draft-cancellations' : 'draft/import-confirmations'
    return http.post<unknown, SalesDraftReceipt>(`${target}/${path}`, command.body, config)
  },
  original(command: SalesDraftLocator) {
    return http.post<unknown, SalesDraftReceipt>(`${base}/command-results/query`,
      { kind: 'COMMAND', locator: { operation: command.operation, commandKey: command.commandKey } }, localErrors)
  },
}
