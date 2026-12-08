import http from '../http'
import type { WmsApi } from '@/types/wms/wms'

export interface StockCutIntent {
  cutId: string
  poolIds: [string]
  requestedUse: null
}

export interface StockCutPage {
  manifest: {
    cutId: string
    anchorPoolId: string
    poolIds: string[]
    requestedUse: null
    schema: string
    digestDomain: string
    coverage: string
    contentDigest: string
    evaluation: string
    effectiveAt: null
    factCount: number
  }
  index: number
  cursor: string | null
  nextCursor: string | null
  digest: string
  facts: Array<{ kind: string; poolId: string; [key: string]: unknown }>
}

const path = '/wms/stock/v1/history-snapshots'
function original(pool: string, cut: string) {
  return path + '/' + encodeURIComponent(cut) + '/pools/' + encodeURIComponent(pool)
}

export const stockCutApi = {
  capture(request: StockCutIntent) {
    return http.post<unknown, WmsApi<StockCutPage>>(path, request, { headers: { 'Idempotency-Key': request.cutId } })
  },
  read(pool: string, cut: string, cursor: string | null) {
    return http.get<unknown, WmsApi<StockCutPage>>(original(pool, cut), { params: { cursor: cursor ?? undefined } })
  },
  download(pool: string, cut: string) {
    return http.get<Blob, Blob>(original(pool, cut) + '/export', { responseType: 'blob' })
  },
}
