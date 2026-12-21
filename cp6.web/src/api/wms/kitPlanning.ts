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
export interface KitPlace { id: string; warehouse: string; location: string; siteId: string }
export interface KitUnit { reference: KitRef; profile: { code: string; name: string; numerator: string; denominator: string } }
interface KitItem { name: string; engineering: KitRef; specification: KitRef; profile: string; base: KitUnit }
interface KitLine { occurrenceId: string; item: KitItem; quantity: string; unit: KitUnit }
export interface KitPlan {
  instruction: KitRef; kitBaseQuantity: string; recipeBasisQuantity: string; dispatch: string; conversion: KitUnit
  inputs: { pick: KitPick; quantity: string; place: KitPlace }[]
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
  manifest: { coverage: string; contentDigest: string; poolIds: string[]; requestedUse: { demandRef: KitRef; technicalRequirementRef: KitRef } }
  ranges: { occurrenceId: string; poolId: string; place: KitPlace; root: { rootId: string }; from: string; to: string }[]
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
