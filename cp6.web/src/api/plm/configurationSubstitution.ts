import http from '../http'
import type { ConfigurationEnvelope } from './configurationRules'
import type { EngineeringReference } from './engineeringProducts'
import type { RevisionOption } from './engineeringRevisions'

export type SubstitutionOperationKind = 'PUBLICATION' | 'RESOLUTION'
export interface SubstitutionMaterial { item: EngineeringReference; unit: EngineeringReference }
export interface SubstitutionDemand { bom: EngineeringReference; occurrenceId: string; material: SubstitutionMaterial }
export interface SubstitutionScope {
  site: EngineeringReference
  customer: EngineeringReference
  options: RevisionOption[]
  activity: string
  validFrom: string
  validTo: string
  requiresSequence: boolean
}
export interface SubstitutionRule {
  id: string
  required: SubstitutionDemand
  provided: SubstitutionMaterial[]
  scope: SubstitutionScope
  disposition: string
  rounding: string
  basisBom: EngineeringReference
  basisApproval: string
}
export interface SubstitutionCatalogue {
  reference: EngineeringReference
  tag: string
  configuration: EngineeringReference
  rules: SubstitutionRule[]
  publishedBy: string
  reason: string
  publishedAt: string
}
export interface SubstitutionChoice { catalogue: EngineeringReference; ruleId: string }
export interface SubstitutionQuery {
  required: SubstitutionDemand
  site: EngineeringReference
  customer: EngineeringReference
  options: RevisionOption[]
  activity: string
  at: string
  requiredQuantity: string
  available: { material: SubstitutionMaterial; quantity: string }[] | null
  choice?: SubstitutionChoice | null
}
export interface SubstitutionCandidate {
  ruleId: string
  basisBom: EngineeringReference
  basisApproval: string
  disposition: string
  reason: string
  consumption: { material: SubstitutionMaterial; quantity: string; targetQuantity: string; targetUnit: EngineeringReference;
    perUnitNumerator: string; perUnitDenominator: string; lossPerUnitNumerator: string; lossPerUnitDenominator: string }[]
}
export interface SubstitutionResolution {
  status: 'MATCH' | 'NO_MATCH' | 'CONFLICT' | 'UNKNOWN'
  reason: string
  catalogue: EngineeringReference | null
  selectedRuleId: string | null
  candidates: SubstitutionCandidate[]
  dependencies: EngineeringReference[]
  furtherChecks: string[]
}
export interface SubstitutionReceipt {
  operationId: string
  kind: SubstitutionOperationKind
  configuration: EngineeringReference
  catalogue: EngineeringReference | null
  resolution: SubstitutionResolution | null
}
export interface SubstitutionOperation {
  operationId: string
  state: 'COMMITTED' | 'CLOSED'
  result: SubstitutionReceipt | null
}

const root = '/configuration-substitutions/owner-v1'
export const substitutionApi = {
  read: (id: string, version?: string) => http.get<unknown, ConfigurationEnvelope<SubstitutionCatalogue>>(
    root + '/' + encodeURIComponent(id), { params: { version } }),
  submit: (kind: SubstitutionOperationKind, exactBody: string) => http.post<unknown, ConfigurationEnvelope<SubstitutionReceipt>>(
    root + (kind === 'PUBLICATION' ? '/publications' : '/resolutions'), exactBody, { headers: { 'Content-Type': 'application/json' } }),
  recover: (id: string, operationId: string) => http.get<unknown, ConfigurationEnvelope<SubstitutionOperation>>(
    root + '/' + encodeURIComponent(id) + '/operations/' + encodeURIComponent(operationId)),
  close: (configuration: EngineeringReference, operationId: string) => http.post<unknown, ConfigurationEnvelope<SubstitutionOperation>>(
    root + '/' + encodeURIComponent(configuration.id) + '/operations/' + encodeURIComponent(operationId) + '/close', { configuration })
}
