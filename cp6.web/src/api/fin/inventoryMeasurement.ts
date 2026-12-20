import type { AxiosRequestConfig } from 'axios'
import http from '../http'
import { inventoryReceipt, type InventoryQuery } from './inventoryReceipt'

const url = '/fin/inventory/v1/measurements'
const local: AxiosRequestConfig & { handleErrorLocally: true } = { handleErrorLocally: true }
export interface MeasuredMoney { raw: string; roundedBefore: string; residue: string; final: string; rank: number }
interface MeasuredUse {
  layerId: string; layerVersion: number; beforeQty: string; takeQty: string; afterQty: string
  ranges: { from: string; to: string }[]
  receiptId: string; partId: string; cost: MeasuredMoney; provisional: boolean
}
export interface MeasuredPlan {
  state: string; reason: string | null; method: string; item: string; uom: string; currency: string; quantity: string
  poolKey: string; poolVersion: number; total: string | null; variance: string | null; extra: string | null; grandTotal: string | null
  uses: MeasuredUse[]
  lines: { layerId: string; kind: string; amount: MeasuredMoney }[]
  poolAfter: { state: string; poolId: string; rowVersion: string; revision: number; previousRevision: number
    beforeQty: string; beforeUnroundedValue: string; deltaQty: string; deltaUnroundedValue: string
    afterQty: string; afterUnroundedValue: string; discardedRemainderNumerator: string | null; discardedRemainderDenominator: string | null
    exactAverageNumerator: string | null; exactAverageDenominator: string | null; displayAverage18: string | null } | null
}
interface MeasurementRequest { binding: InventoryQuery; ledgerId: string; workId: string }
export interface Measurement {
  ledgerId: string; workId: string; occurredAt: string; knowledgeAt: string
  sourceRevision: number; proof: unknown; bindingDigest: string; plan: MeasuredPlan
  request: MeasurementRequest | null
  registration?: MeasurementRequest | null
}

export const inventoryMeasurement = {
  books: inventoryReceipt.books,
  prepare: (ledger: string, work: string) => http.post<unknown, unknown>(url + '/' + work + '/prepare', null,
    { ...local, headers: { 'X-Finance-Ledger': ledger } }),
  write: (body: NonNullable<Measurement['request']>) => http.post<unknown, unknown>(url, body, local),
  original: (query: InventoryQuery) => http.post<unknown, unknown>(url + '/original', query, local),
}
