import type { AxiosRequestConfig } from 'axios'
import http from '../http'
import { inventoryReceipt, type InventoryQuery } from './inventoryReceipt'

const url = '/fin/inventory/v1/measurements'
const local: AxiosRequestConfig & { handleErrorLocally: true } = { handleErrorLocally: true }
export interface MeasuredMoney { raw: string; roundedBefore: string; residue: string; final: string; rank: number }
interface MeasuredUse {
  layerId: string; layerVersion: number; beforeQty: string; takeQty: string; afterQty: string
  receiptId: string; partId: string; cost: MeasuredMoney; provisional: boolean
}
export interface MeasuredPlan {
  state: string; reason: string | null; method: string; item: string; uom: string; currency: string; quantity: string
  poolKey: string; poolVersion: number; total: string; variance: string; extra: string; grandTotal: string
  uses: MeasuredUse[]
  lines: { layerId: string; kind: string; amount: MeasuredMoney }[]
  poolAfter: { state: string; revision: number; afterQty: string; afterUnroundedValue: string
    exactAverageNumerator: string | null; exactAverageDenominator: string | null; displayAverage18: string | null } | null
}
export interface Measurement {
  ledgerId: string; workId: string; occurredAt: string; knowledgeAt: string
  sourceRevision: number; proof: unknown; bindingDigest: string; plan: MeasuredPlan
  request: { binding: InventoryQuery; ledgerId: string; workId: string } | null
}

export const inventoryMeasurement = {
  books: inventoryReceipt.books,
  prepare: (ledger: string, work: string) => http.post<unknown, unknown>(url + '/' + work + '/prepare', null,
    { ...local, headers: { 'X-Finance-Ledger': ledger } }),
  write: (body: NonNullable<Measurement['request']>) => http.post<unknown, unknown>(url, body, local),
  original: (query: InventoryQuery) => http.post<unknown, unknown>(url + '/original', query, local),
}
