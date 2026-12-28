import http from '../http'
import { unpack, type AnalyticsRequest, type ExportRequest } from '@/types/wms/reportAnalytics'

const base = '/wms/report-center/analytics-v1'
type Resource = 'reports' | 'exports'
const address = (resource: Resource, id: string) => base + '/' + resource + '/' + encodeURIComponent(id)
export const analyticsApi = {
  async scope(reportId?: string) {
    return unpack(await http.get<unknown, unknown>(base + '/scope', { params: { reportId } }))
  },
  context(cut: string, anchor: string) {
    return http.get<unknown, unknown>(base + '/contexts/' + encodeURIComponent(cut) + '/' + encodeURIComponent(anchor))
  },
  submit(resource: Resource, id: string, body: AnalyticsRequest | ExportRequest) {
    return http.post<unknown, unknown>(address(resource, id), body, { headers: { 'Idempotency-Key': id } })
  },
  read(resource: Resource, id: string, cursor?: string) {
    return http.get<unknown, unknown>(address(resource, id), { params: { cursor } })
  },
  resolve(resource: Resource, id: string, body: AnalyticsRequest | ExportRequest) {
    return http.post<unknown, unknown>(address(resource, id) + '/resolve', body, { headers: { 'Idempotency-Key': id } })
  },
  retire(resource: Resource, id: string, body: AnalyticsRequest | ExportRequest) {
    return http.post<unknown, unknown>(address(resource, id) + '/retire', body, { headers: { 'Idempotency-Key': id } })
  },
  resume(resource: Resource, id: string) {
    return http.post<unknown, unknown>(address(resource, id) + '/resume', null, { headers: { 'Idempotency-Key': id } })
  },
  download(id: string) {
    return http.get<Blob, Blob>(address('exports', id) + '/download', { responseType: 'blob' })
  },
}
