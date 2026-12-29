import { id } from './formalQuoteChecks'

export type Relation = {
  legalEntityKey: string; accountId: string; bpId: string; mappingRevision: string; semanticHash: string
}
export type MappingRead = {
  head: Omit<Relation, 'bpId'> & { state: string; bp: { bpId: string; legalEntityKey: string } | null }
}
export type RenewalReceipt = Relation & { commandId: string; proofId: string; expiresAt: string }
export type PendingRenewal = {
  owner: string; root: string; tag: string; target: string; commandId: string; input: Relation; status: 'UNKNOWN'
}

const has = (v: object, ...names: string[]) => !!v && names.every(k =>
  Object.hasOwn(v, k) && typeof Reflect.get(v, k) === 'string' && Reflect.get(v, k).trim().length > 0)

function validRelation(r: Relation) {
  return has(r, 'legalEntityKey', 'accountId', 'bpId', 'mappingRevision', 'semanticHash') &&
    r.legalEntityKey.trim() === r.legalEntityKey && r.legalEntityKey.length <= 64 && !!id(r.accountId) && !!id(r.bpId) &&
    /^[1-9]\d{0,18}$/.test(r.mappingRevision) && BigInt(r.mappingRevision) <= 9223372036854775807n &&
    /^[a-f0-9]{64}$/.test(r.semanticHash)
}

export function renewalInput(value: MappingRead, legal: string, account: string, customer: string): Relation | undefined {
  const h = value?.head
  if (!h || !Object.hasOwn(value, 'head') || !has(h, 'state', 'legalEntityKey', 'accountId', 'mappingRevision', 'semanticHash') ||
    h.state !== 'LINKED' || !Object.hasOwn(h, 'bp') || !h.bp || !has(h.bp, 'bpId', 'legalEntityKey') ||
    h.legalEntityKey !== legal || h.bp.legalEntityKey !== legal || id(h.accountId) !== account || id(h.bp.bpId) !== customer) return
  const input = { legalEntityKey: legal, accountId: account, bpId: customer, mappingRevision: h.mappingRevision, semanticHash: h.semanticHash }
  if (validRelation(input)) return input
}

export function validRenewal(i: PendingRenewal) {
  return has(i, 'owner', 'root', 'tag', 'target', 'commandId', 'status') && !!id(i.root) && !!id(i.commandId) &&
    i.status === 'UNKNOWN' && Object.hasOwn(i, 'input') && validRelation(i.input)
}

export function matchesRenewal(i: PendingRenewal, r: RenewalReceipt) {
  return validRenewal(i) && validRelation(r) && has(r, 'commandId', 'proofId', 'expiresAt') &&
    id(r.commandId) === id(i.commandId) && !!id(r.proofId) && id(r.accountId) === id(i.input.accountId) &&
    id(r.bpId) === id(i.input.bpId) && r.legalEntityKey === i.input.legalEntityKey &&
    r.mappingRevision === i.input.mappingRevision && r.semanticHash === i.input.semanticHash &&
    /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(r.expiresAt) && Number.isFinite(Date.parse(r.expiresAt))
}
