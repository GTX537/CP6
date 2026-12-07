import http from '../http'
import type { AxiosRequestConfig } from 'axios'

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
  priceTerms: { unitPrice: string } | null
  sourceLine: SalesDraftEvidence | null
}

export interface SalesDraftSchedule {
  scheduleId: string
  orderLineId: string
  quantity: SalesDraftQuantity
  requiredDate: { kind: string; date: string | null; instantUtc: string | null } | null
  promisedDate: object | null
  supplyTarget: object | null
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
  missingConditions: { conditionId: string; blockedActions: string[] }[]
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

export interface SalesDraftCommand {
  operation: SalesDraftOperation
  commandKey: string
  targetId: string | null
  targetVersion: string
  etag: string | null
  body: string
}

export interface SalesDraftReceipt {
  locator: { operation: SalesDraftOperation; commandKey: string }
  receiptId: string
  outcome: 'COMMITTED'
  scope: 'ENTITY_APPLY'
  targetId: string
  targetVersion: string
  canOpen: boolean
}

const base = '/main/v1/sales-orders'
const draft = (order: string) => `${base}/${encodeURIComponent(order)}`
const localErrors: AxiosRequestConfig & { handleErrorLocally: boolean } = { handleErrorLocally: true }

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
  original(command: SalesDraftCommand) {
    return http.post<unknown, SalesDraftReceipt>(`${base}/command-results/query`,
      { kind: 'COMMAND', locator: { operation: command.operation, commandKey: command.commandKey } }, localErrors)
  },
}
