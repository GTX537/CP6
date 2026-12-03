import http from '../http'

export interface RfqSiteChoice { siteKey: string; legalEntityKey: string; evidenceMode: string }
export interface RfqOptions {
  actorKey: string; sites: RfqSiteChoice[]; capabilities: string[]
  canWriteInquiry: boolean; canWriteCommercial: boolean; canReadCommercial: boolean
}
export interface RfqSummary { id: string; rfqId: string; rfqNo: string; kind: string; siteKey: string; version: string; businessVersion: string; contentHash: string }
export interface RfqDetail extends RfqSummary {
  familyId: string; predecessorId: string | null
  data: Record<string, unknown>; states: { state: string; data: Record<string, unknown> }[]
}
export interface RfqReceipt {
  commandId: string; outcome: 'SUCCEEDED' | 'ACCEPTED' | 'REJECTED' | 'CANCELLED_NO_EFFECT'; effect: string; fenceCommandId?: string
  resource: { kind: string; id: string; businessVersion: string; version: string } | null
  errorCode: string | null
}
const root = '/pur/rfq/v1/'
export const rfqRevisions = {
  options: () => http.get<unknown, RfqOptions>(root + 'options'),
  records: () => http.get<unknown, { items: RfqSummary[] }>(root + 'records'),
  detail: (collection: string, id: string) => http.get<unknown, RfqDetail>(root + collection + '/' + id),
  original: (key: string) => http.get<unknown, RfqReceipt>(root + 'commands/' + key),
  send: (method: 'POST' | 'PATCH', path: string, key: string, raw: string) =>
    http.request<unknown, RfqReceipt>({ method, url: root + path, data: raw, transformRequest: [value => value],
      headers: { 'Content-Type': 'application/json; charset=utf-8', 'Idempotency-Key': key } }),
}
