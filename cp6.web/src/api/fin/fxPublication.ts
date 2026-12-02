import http from '@/api/http'

const endpoint = '/fin/fx/v1'
const header = (token: string) => ({ headers: { 'X-Finance-Context': token } })

export interface Policy {
  id: string
  baseCurrency: string
  currencies: string[]
  rateType: string
  purposes: string[]
  providers: string[]
}
export interface Book {
  contextToken: string
  businessDate: string
  baseCurrency: string
  scope: { environmentId: string; tenantId: string; legalEntityKey: string; ledgerKey: string; mode: string }
  policies: Policy[]
  bases: Record<string, { id: string; label: string }[]>
  sources: Record<
    string,
    {
      reference: string
      provider: string
      quoteCurrency: string
      rate: string
      rateDate: string
      observedAt: string
    }[]
  >
}
export interface Series {
  id: string
  code: string
  baseCurrency: string
  quoteCurrency: string
  rateType: string
  sourceProviderKey: string
}
export interface Draft {
  rate: string
  rateDate: string
  validFrom: string
  toExclusive: string | null
  sourceObservationRef: string
  observedAt: string
  allowedUses: string[]
  activateIntent: boolean
  remarks?: string
}
export interface Version {
  id: string
  sequence: string
  maker: string
  policyId: string
  content: Draft
}
export interface Segment {
  from: string
  toExclusive: string | null
  versionId: string
  releaseId: string
}
export interface RequestRow {
  id: string
  seriesId: string
  state: string
  decisionId?: string
}
export interface RestoreSubject {
  seriesId: string
  makers: string[]
  restoredSegments: Segment[]
  memberVersionRefs: { owner: string; id: string; version: string; digest: string; purpose: string }[]
  basisIds: string[]
}
export interface Workflow {
  root: Series
  proposal: { id: string; state: string; decisionId?: string }
  version: Version
  control: { state: string; revision: string }
  timeline?: { revision: string; segments: Segment[] } | null
  subject?: RestoreSubject
}
export interface Review {
  id: string
  state: string
  decisionId?: string
  subject: RestoreSubject
}
export interface Observation<T> {
  kind: string
  observationId: string
  seriesId: string | null
  policyId: string
  expectedHeads: object[]
  detail: T
  expiresAt: string
}
export type CommandRoute =
  | 'create'
  | 'revise'
  | 'submit'
  | 'review'
  | 'release'
  | 'suspend'
  | 'retire'
  | 'restore-request'
  | 'restore-review'
  | 'restore-execute'
export interface Receipt {
  commandId: string
  kind: string
  seriesId?: string
  errorCode?: string
  originalRouteKey?: string
}
export interface Options {
  choices: Book[]
  actions: string[]
  fields: Record<string, number>
}
export interface Resolution {
  kind: string
  rateValue: string
  baseCurrency: string
  quoteCurrency: string
  selectedVersionId?: string
  resolutionId?: string
}

export interface OrderFxUseReceipt {
  kind: 'USED'
  commandId: string
  receipt: {
    result: { id: string; businessKey: string; version: string }
    rate: string
    amountUsage: 'REFERENCE_ONLY'
  }
}

export const fxBookKey = (book: Book) => JSON.stringify([
  book.scope.environmentId, book.scope.tenantId, book.scope.legalEntityKey, book.scope.ledgerKey, book.scope.mode
])

export const fxPublication = {
  options: () => http.get<never, Options>(endpoint + '/options'),
  read<T>(token: string, path: string) {
    return http.get<never, T>(endpoint + path, header(token))
  },
  post<T>(token: string, path: string, body: object) {
    return http.post<never, T>(endpoint + path, body, header(token))
  }
}

export function commandPath(route: CommandRoute, id?: string) {
  const target = encodeURIComponent(id || '')
  switch (route) {
    case 'create':
      return '/rates/drafts'
    case 'revise':
      return '/rates/' + target + '/revisions'
    case 'submit':
      return '/proposals/' + target + '/submit'
    case 'review':
      return '/proposals/' + target + '/decisions'
    case 'release':
      return '/rates/' + target + '/release'
    case 'restore-request':
      return '/rates/' + target + '/restore-requests'
    case 'restore-review':
      return '/restore-requests/' + target + '/decisions'
    default:
      return '/rates/' + target + '/control'
  }
}
