import http from '../http'
import type { AxiosRequestConfig } from 'axios'

const base = '/fin/inventory/v1'
const local: AxiosRequestConfig & { handleErrorLocally: true } = { handleErrorLocally: true }

export interface InventoryBook { id: string; legalEntityKey: string; ledgerKey: string }
export interface InventoryQuery { commandId: string; scope: Record<string, string> }
export interface InventoryPreparation {
  ledgerId: string
  receiptId: string
  partId: string
  stockRoot: string
  movementId: string
  item: string
  quantity: string
  uom: string
  occurredAt: string
  knowledgeAt: string
  operation: 'INV-C01' | 'INV-C02' | null
  request: {
    binding: InventoryQuery & { route: string }
    portion: { portionId: string; sourceFactRef: unknown }
    sourceAmount?: { amount: string; currency: string }
    ownership?: { assetRecognitionState: string }
  } | null
  reason: string | null
  state: string
  bindingDigest: string | null
  effectId: string | null
  sourceFactRef: unknown
  ownershipSnapshotRef: unknown
  portionRef: unknown
}

export const inventoryReceipt = {
  books: () => http.get<unknown, InventoryBook[]>(base + '/ledgers', local),
  prepare: (ledger: string, receipt: string, part: string) =>
    http.post<unknown, InventoryPreparation>(base + '/receipts/' + receipt + '/lines/' + part + '/prepare', null,
      { ...local, headers: { 'X-Finance-Ledger': ledger } }),
  write: (prepared: InventoryPreparation) => http.post<unknown, unknown>(base +
    (prepared.operation === 'INV-C01' ? '/valuation-sources' : '/receipt-valuations'), prepared.request, local),
  query: (query: InventoryQuery) => http.post<unknown, unknown>(base + '/commands/query', query, local),
  original: (query: InventoryQuery) => http.post<unknown, unknown>(base + '/commands/original', query, local),
}
