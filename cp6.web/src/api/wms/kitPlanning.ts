import http from '../http'

export interface KitRef { owner: string; id: string; version: string; digest: string }
export interface KitDefinition {
  sku: string; name: string; baseline: KitRef; product: KitRef; components: KitRef[]
  substitutions: { occurrenceId: string; operationId: string }[]
}
export interface KitPick { occurrenceId: string; poolId: string; rootId: string; from: string; to: string }
export interface KitOrder {
  definition: KitRef; direction: 'ASSEMBLE' | 'DISASSEMBLE'; quantity: string; unit: KitRef
  destinationId: string; predecessor: KitRef | null; picks: KitPick[]; stockDigest: string
}
export const states = {
  DEFINE: 'DRAFT', REVISE: 'DRAFT', ACTIVATE: 'ACTIVE', RETIRE: 'RETIRED', CREATE: 'DRAFT',
  EDIT: 'DRAFT', PREPARE: 'PREPARED', APPROVE: 'APPROVED', CANCEL: 'CANCELLED',
} as const
export type KitAction = keyof typeof states
export interface KitCommand {
  operationId: string; objectId: string; action: KitAction; expected: KitRef | null; reason: string
  definition: KitDefinition | null; order: KitOrder | null; departmentId: string | null
}
export interface KitOriginal {
  command: KitCommand
  result: { operationId: string; objectId: string; action: KitAction; reference: KitRef; state: string; inputDigest: string; effect: string }
}
export interface KitSummary {
  reference: KitRef; kind: 'ORDER' | 'DEFINITION'; sku: string; name: string
  state: string; direction: string | null; quantity: string | null; actions: KitAction[]
}
export interface KitPlace { id: string; warehouseId: string; warehouse: string; location: string; siteId: string }
export interface KitUnit {
  reference: KitRef
  profile: { code: string; name: string; numerator: string; denominator: string; mode: string; baseRef?: KitRef | null
    dimensionKey: string; enabled: boolean; quantityScale: number; packMultiple?: string | null }
}
interface KitCode { id: string; version: string }
interface KitTechnical { kind: string; revisionRef?: KitRef | null; applicabilityRef?: KitRef | null }
interface KitOwner { kind: string; reference: KitRef }
interface KitLot { kind: string; lotId?: string | null; lotCode?: string | null; policyRef?: KitRef | null }
export interface KitRoot {
  rootId: string; source: KitRef; originalId: string; originalOwner: string; lineKey: string
  dimensions: {
    siteId: string; productRef: KitRef; technicalIdentity: KitTechnical; owner: KitOwner
    originPurposeRef: KitCode; baseUomRef: KitCode; precisionPolicyRef: KitCode; lot: KitLot
    serialRef?: KitRef | null; handlingUnitRef?: KitRef | null
  }
}
export interface KitItem {
  name: string; engineering: KitRef; specification: KitRef; catalogue: KitRef; mapping: KitRef; product: KitRef
  technical: KitTechnical; owner: KitOwner; purpose: KitCode; stockUnit: KitCode; precision: KitCode; profile: string; base: KitUnit
}
interface KitLine { occurrenceId: string; item: KitItem; quantity: string; unit: KitUnit }
export interface KitCut {
  cutId: string; anchorPoolId: string; poolIds: string[]; previousCutId?: string | null
  requestedUse: { action: string; purposeRef: KitCode; demandRef: KitRef; technicalRequirementRef: KitRef }
  evaluation: string; effectiveAt?: string | null; schema: string; digestDomain: string; observedAt: string
  nativeFrontier: { poolId: string; sequence?: string | null; movementId?: string | null; rowVersion?: string | null }[]
  coverage: string; reason?: string | null; factCount: number; pageSize: number; contentDigest: string
}
export interface KitPlan {
  instruction: KitRef; kitBaseQuantity: string; recipeBasisQuantity: string; dispatch: string; conversion: KitUnit
  cutActor: string; cut: KitCut; useGate: string; capacity: string
  inputs: { pick: KitPick; root: KitRoot; quantity: string; place: KitPlace }[]
  outputs: { occurrenceId: string; place: KitPlace; item: KitItem; baseQuantity: string; lot: string }[]
}
export interface KitRecord {
  reference: KitRef
  composition?: KitRef | null
  snapshot: { kind: string; state: string; definition: KitDefinition; order: KitOrder | null; plan: KitPlan | null
    recipe: { site: KitRef; baseline: KitRef; output: KitLine; inputs: KitLine[]; purpose: string } }
}
export interface KitOptions {
  hasMore?: boolean
  products: { reference: KitRef; label: string; baseline: KitRef | null }[]
  units: KitUnit[]; locations: KitPlace[]; pools: { id: string; product: string; warehouse: string; location: string; lot: string }[]
  departments: { id: string; name: string }[]; allowsUnbound: boolean
  substitutions?: { occurrenceId: string; operationId: string }[]
}
export interface KitSelection { orderId: string; definition: KitRef; direction: KitOrder['direction']; predecessor: KitRef | null; poolIds: string[] }
export interface KitStock {
  actorId: string; manifest: KitCut
  ranges: { occurrenceId: string; poolId: string; place: KitPlace; root: KitRoot; from: string; to: string }[]
}

const root = '/wms/kit/v1/'
const config = { handleErrorLocally: true, headers: { Accept: 'application/json' } }
export const kitPlanning = {
  list: (sku: string, page: number) => http.get<unknown, KitSummary[]>(root + 'plans', { ...config, params: { sku, page } }),
  read: (id: string, version?: string) => http.get<unknown, KitRecord>(root + 'plans/' + encodeURIComponent(id), { ...config, params: { version } }),
  options: (page = 1) => http.get<unknown, KitOptions>(root + 'options', { ...config, params: { page } }),
  select: (input: KitSelection) => http.post<unknown, KitStock>(root + 'ranges', input, config),
  preview: (input: KitCommand) => http.post<unknown, KitPlan>(root + 'preview', input, config),
  command: (input: KitCommand) => http.post<unknown, KitOriginal>(root + 'commands', input, config),
  original: (id: string) => http.get<unknown, KitOriginal>(root + 'operations/' + encodeURIComponent(id), config),
}
