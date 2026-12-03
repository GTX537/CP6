import http from '../http'

export interface SourceRef { owner: string; id: string; version: string }
export interface Technical { itemKey: string; siteKey: string; purpose: string; result: string; revisionRef: SourceRef | null; evidenceRef: SourceRef | null }
export interface PrChoices {
  contextToken: string
  scope: { environmentId: string; tenantId: string }
  legalEntities: { key: string; label: string }[]
  sites: { key: string; label: string }[]
  capabilities: string[]
  readFields: string[]
  writeFields: string[]
  dependencies: {owner:string; availability:string}[]
  businessDate: string | null
}
export interface PrOption {
  optionKey: string
  label: string
  ownerRef: SourceRef
  availability: 'AVAILABLE' | 'BLOCKED' | 'STALE'
  fieldProjection: { kind: 'VALUE'; value: { itemKey: string; uomCode: string; technicalBasis: Technical; estimate: object; supplierRef: SourceRef | null } }
    | { kind: 'REDACTED' | 'UNKNOWN' | 'EMPTY' }
}
export interface PrOriginal { outcome: string; resource: { id: string } | null }
export interface PrDraft {
  prId: string; prNo: string; documentState: string
  revision: { kind: 'VALUE'; value: { lines: { sourceShares: { grantRef: SourceRef }[] }[] } }
}
const root = '/pur/pr/v1'
export const prSources = {
  choices: () => http.get<unknown, PrChoices>(root + '/options'),
  lookup: (kind: string, legalEntityKey: string, siteKey: string, cursor: string | null = null) =>
    http.get<unknown, { items: PrOption[]; nextCursor: string | null }>(root + '/lookups/manual-create',
      { params: { kind, legalEntityKey, siteKey, cursor, pageSize: 50 } }),
  resolve: (body: object) => http.post<unknown, { issues: unknown[] }>(root + '/manual-source-authority/resolve', body),
  create: (body: object) => http.post<unknown, PrOriginal>(root + '/requests', body),
  original: (id: string) => http.get<unknown, { kind: string; result: PrOriginal }>(root + '/commands/' + id),
  draft: (id: string) => http.get<unknown, PrDraft>(root + '/requests/' + id),
}
