import http from '../http'
import type {
  ApiResp, ItemPolicy, MrpRun, PlannedOrder, NetRequirement, MrpRunRequest,
} from '@/types/plan/plan'

// 计划中台 API（/api/plan）。http 拦截器已返 body：{ code, message, data }，调用方取 res.data。

export interface SupplyReceipt {
  operationId: string
  id: string
  kind: string
  state: string
  policyVersion: string
  digest: string
}

export interface SupplyPage {
  cutId: string
  ordinal: number
  pageCount: number
  pageDigest: string
  cutDigest: string
  itemCd: string
  view: string
  state: string
  current: string
  adoption: string
  total: string | null
  reasons: string[]
  window: { scope: { site: { id: string }, unit: { id: string }, activity: string, purpose: string },
    policyVersion: string, at: string, until: string }
  watermarks: { owner: string, watermark: number, pages: number, expected: number }[]
  sourcePages: { owner: string, watermark: number, ordinal: number, count: number, digest: string, queryId: string }[]
  rows: { remaining: string, eligible: string, receivedAt: string,
    replaces: { stage: string, native: { lineId: string, version: number } }[],
    fact: { native: { owner: string, objectId: string, lineId: string, version: number }, stage: string,
      lineage: string, quantity: string, eligibility: string, occurredAt: string, recordedAt: string,
      availableAt: string, transferProof?: string, pegging?: { demandId: string, quantity: string } } }[]
}

export const mrpApi = {
  supply(id: string, ordinal: number) {
    return http.get<unknown, ApiResp<SupplyPage>>(`/plan/mrp/supply/cuts/${id}/${ordinal}`)
  },
  original(id: string) {
    return http.get<unknown, ApiResp<SupplyReceipt>>(
      `/plan/mrp/supply/operations/${id}`)
  },
  run(req: MrpRunRequest) {
    return http.post<any, ApiResp<{ runId: string; runNo: string; status: number }>>('/plan/mrp/run', req)
  },
  runs() {
    return http.get<any, ApiResp<MrpRun[]>>('/plan/mrp/runs')
  },
  plannedOrders(runId: string) {
    return http.get<any, ApiResp<PlannedOrder[]>>(`/plan/mrp/run/${runId}/planned-orders`)
  },
  netRequirements(runId: string) {
    return http.get<any, ApiResp<NetRequirement[]>>(`/plan/mrp/run/${runId}/net-requirements`)
  },
  confirm(id: string) {
    return http.post<any, ApiResp<unknown>>(`/plan/mrp/planned-order/${id}/confirm`)
  },
  convert(id: string) {
    return http.post<any, ApiResp<{ docNo: string }>>(`/plan/mrp/planned-order/${id}/convert`)
  },
  ignore(id: string) {
    return http.post<any, ApiResp<unknown>>(`/plan/mrp/planned-order/${id}/ignore`)
  },
}

/** 计划主数据 /api/plan/item-policy（品目计划策略 CRUD） */
export const itemPolicyApi = {
  list(keyword?: string) {
    return http.get<any, ApiResp<ItemPolicy[]>>('/plan/item-policy', { params: { keyword } })
  },
  save(data: ItemPolicy) {
    return http.post<any, ApiResp<unknown>>('/plan/item-policy', data)
  },
  remove(itemCd: string) {
    return http.delete<any, ApiResp<unknown>>(`/plan/item-policy/${itemCd}`)
  },
}
