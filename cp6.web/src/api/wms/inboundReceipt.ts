import http from '../http'
import type { AxiosRequestConfig } from 'axios'
import type { InboundReceipt, InboundReceiptSearchQuery, WmsApi } from '@/types/wms/wms'

const purchaseOptions: AxiosRequestConfig & { handleErrorLocally: boolean } = { handleErrorLocally: true }
const purchasePath = (id: string) => `/wms/inbound/v1/purchase-receipts/${encodeURIComponent(id)}`

export const inboundReceiptApi = {
  search(query: InboundReceiptSearchQuery = {}) {
    return http.get<any, WmsApi<InboundReceipt[]>>('/wms/inbound-receipt', { params: query })
  },

  get(no: string) {
    return http.get<any, WmsApi<InboundReceipt>>(`/wms/inbound-receipt/${encodeURIComponent(no)}`)
  },

  /** 受入登録（同時に確定 + 在庫反映） */
  confirm(dto: InboundReceipt) {
    return http.post<any, WmsApi<{ receiptNo: string }>>('/wms/inbound-receipt', dto)
  },
  queryOriginal(requestKey: string) {
    const config: AxiosRequestConfig & { handleErrorLocally: boolean } = { handleErrorLocally: true }
    return http.post<unknown, unknown>('/wms/inbound/v1/receipt-results/query', { requestKey }, config)
  },

  purchaseGrant(receiptId: string) {
    return http.get<unknown, unknown>(`/pur/gr/v1/receipts/${encodeURIComponent(receiptId)}`, purchaseOptions)
  },
  preparePurchase(receiptId: string, permit: string, tag: string) {
    return http.post<unknown, unknown>(`${purchasePath(receiptId)}/prepare`, undefined,
      { ...purchaseOptions, headers: { 'Idempotency-Key': permit, 'If-Match': tag } })
  },
  postPurchase(receiptId: string, permit: string) {
    return http.post<unknown, unknown>(`${purchasePath(receiptId)}/post`, undefined,
      { ...purchaseOptions, headers: { 'Idempotency-Key': permit } })
  },
  queryPurchase(receiptId: string, permit: string) {
    return http.get<unknown, unknown>(`${purchasePath(receiptId)}/results/${encodeURIComponent(permit)}`, purchaseOptions)
  },
}
