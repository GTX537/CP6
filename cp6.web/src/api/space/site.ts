import http from '../http'
import type { SiteVO, Envelope } from '@/types/space/scene'
import type { Directory, Source } from '@/types/space/sourceIdentity'

const sourcePath = (site: string) => `/space/site/${encodeURIComponent(site)}/source-identities-v1`

export const siteApi = {
  list() {
    return http.get<unknown, Envelope<SiteVO[]>>(`/space/site`)
  },
  sources(site: string, page: number) {
    return http.get<unknown, Envelope<Directory>>(sourcePath(site), { params: { page } })
  },
  revision(site: string, source: string, revision: string) {
    return http.get<unknown, Envelope<Source>>(
      `${sourcePath(site)}/${encodeURIComponent(source)}/revisions/${encodeURIComponent(revision)}`,
    )
  },
  create(d: SiteVO) {
    return http.post<unknown, Envelope<{ id: string }>>(`/space/site`, d)
  },
  update(id: string, d: SiteVO) {
    return http.put<unknown, Envelope<unknown>>(`/space/site/${encodeURIComponent(id)}`, d)
  },
  remove(id: string) {
    return http.delete<unknown, Envelope<unknown>>(`/space/site/${encodeURIComponent(id)}`)
  },
}
