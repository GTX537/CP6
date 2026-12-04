import http from '../http'
import type { ApiResult } from '@/types/erp/sheetUnitPrice'

export interface PriceContext {
  legalEntityKey: string
  baseCd: string
  baseDate: string
  importDiv: number
  formatVersion: string
}

export interface PriceScope {
  tenantId: string
  legalEntityKey: string
  baseCd: string
  importDiv: number
}

export interface ProfileRef { profileId: string; revision: string; digest: string }
export interface ProductRef { owner: string; id: string; version: string; digest: string }
export interface PriceSupplement { rowKey: string; productReference: ProductRef | null; zeroReason: string | null }
export interface PriceSelection { contextId: string; contextDigest: string; profileRef: ProfileRef; rowSupplements: PriceSupplement[] }
export interface PriceIssue { path: string; code: string; rowKey: string | null; sourceLine: number | null }
export interface PriceProfile {
  profileRef: ProfileRef
  currency: { code: string }
  measureUnit: { unitKey: string }
  outputUnitPolicy: { mode: string; unitKey: string | null; reason: string | null }
  productPolicy: { mode: string; allowedProducts: { reference: ProductRef; productCode: string }[] }
  quantityPolicy: { mode: string; intervals: { minInclusive: string; maxExclusive: string | null }[]; reason: string; outputQuantityUnitKey: string }
  windowPolicy: { toRule: string; fixedEnd: string | null }
  zeroPolicy: { allowZero: boolean }
}

export interface MetadataRead {
  contextId: string
  contextDigest: string
  scope: PriceScope
  baseDate: string
  formatVersion: string
  expiresAt: string
  profiles: PriceProfile[]
  issues: PriceIssue[]
  knowledge: string
}

export interface PricePreview {
  previewId: string
  previewDigest: string
  scope: PriceScope
  baseDate: string
  formatVersion: string
  supplementSnapshot: { metadataContext: Pick<MetadataRead, 'contextId' | 'contextDigest'>; profileSnapshot: PriceProfile | null }
  file: { sheetName: string } | null
  status: 'READY' | 'INVALID'
  rows: { rowKey: string; sourceLine: number | null; rawValues: (string | null)[]; classification: string; issues: PriceIssue[];
    expectedPriceHead?: { unitPrice: string }; expectedPublishedHead?: { source: PriceVersionRef; unitPrice: string } }[]
  issues: PriceIssue[]
}

export interface PriceBatchBody {
  previewId: string
  previewDigest: string
  selectedRowIds: string[]
  selectionDigest: string
  reason: string
}

export interface PriceVersionRef { priceId: string; versionNo: string; contentDigest: string }
export interface PriceBatchReceipt {
  commandKey: string
  previewId: string
  previewDigest: string
  selectionDigest: string
  state: 'COMMITTED' | 'REJECTED'
  errorCode: string | null
  scope: PriceScope
  rows: { rowKey: string; outcome: string; version: PriceVersionRef | null }[]
  decidedAt: string
  receiptDigest: string
}

export interface PriceHistoryRead {
  version: { reference: PriceVersionRef; businessRevisionDate: string; unitPrice: string; salesStaffCd: string;
    fullKey: Record<Exclude<typeof sheetPriceFields[number], 'unitPrice' | 'salesStaffCd'>, string>;
    profile: PriceProfile }
  currentControl: { state: string; controlRevision: string } | null
}

export interface PriceVersionQuery {
  legalEntityKey: string
  baseCd: string
  basisDate: string
  importDiv: number
  customerCd?: string
  salesStaffCd?: string
  page: number
  pageSize: number
}

export interface PriceQueryResult {
  items: { priceId: string; state: string; price: PriceHistoryRead | null }[]
  total: number
  legacyItems: { fullKey: PriceHistoryRead['version']['fullKey']; rawRevisionDate: string; unitPrice: string; state: string }[]
  legacyTotal: number
}

export const sheetPriceFields = ['salesStaffCd', 'customerCd', 'sheetFlute', 'paperCdF', 'printCdF', 'embossCdF',
  'paperCdC', 'printCdC', 'embossCdC', 'paperCdB', 'printCdB', 'embossCdB', 'unitPrice'] as const

export type ManualPriceRow = { rowId: string } & Record<typeof sheetPriceFields[number], string>

const prefix = '/main/v1/sheet-prices'
const config = { handleErrorLocally: true, timeout: 30_000 }

export const sheetPricePreflightApi = {
  metadata(context: PriceContext) {
    return http.post<unknown, ApiResult<MetadataRead>>(`${prefix}/metadata-selections`, context, config)
  },
  file(context: PriceContext, selection: PriceSelection, upload: File) {
    const body = new FormData()
    for (const [key, value] of Object.entries(context)) body.append(key, String(value))
    body.append('metadataSelection', JSON.stringify(selection))
    body.append('file', upload)
    return http.post<unknown, ApiResult<PricePreview>>(`${prefix}/imports/preview`, body, config)
  },
  manual(context: PriceContext, selection: PriceSelection, manualReason: string, rows: ManualPriceRow[]) {
    return http.post<unknown, ApiResult<PricePreview>>(`${prefix}/rows/preview`, { ...context, metadataSelection: selection, manualReason, rows }, config)
  },
  commit(commandKey: string, body: PriceBatchBody) {
    return http.post<unknown, ApiResult<PriceBatchReceipt>>(`${prefix}/batches`, body,
      { ...config, headers: { 'Idempotency-Key': commandKey } })
  },
  recover(commandKey: string) {
    return http.get<unknown, ApiResult<PriceBatchReceipt>>(`${prefix}/commands/${encodeURIComponent(commandKey)}`, config)
  },
  query(body: PriceVersionQuery) {
    return http.post<unknown, ApiResult<PriceQueryResult>>(`${prefix}/query`, body, config)
  },
  version(reference: PriceVersionRef) {
    return http.get<unknown, ApiResult<PriceHistoryRead>>(
      `${prefix}/${encodeURIComponent(reference.priceId)}/versions/${encodeURIComponent(reference.versionNo)}`, config)
  },
}
