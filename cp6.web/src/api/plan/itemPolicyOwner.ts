import http from '../http'
import type { ApiResp } from '@/types/plan/plan'

interface OwnerReference { owner: string; id: string; version: string; digest: string }

export interface PolicyScope {
  product: OwnerReference
  site: OwnerReference
  mapping: OwnerReference
  revision: OwnerReference
  configuration: OwnerReference
  unit: OwnerReference
  unitBindingVersion: string
  unitBindingDigest: string
  purpose: string
  activity: string
  source: string
}

export interface PolicyBasis { itemCd: string; siteCode: string; unitCode: string; scope: PolicyScope }

export interface PolicyDraftValues {
  makeOrBuy: number | null
  lotRule: number | null
  leadDays: string | null
  safetyStock: string | null
  moqQty: string | null
  multipleQty: string | null
}

export interface PolicyDraft extends PolicyDraftValues { scope: PolicyScope; from: string; until: string | null }
export interface PolicyPoint { scope: PolicyScope; at: string }
export interface Version {
  id: string
  state: 'DRAFT' | 'FROZEN'
  itemCd: string
  content: PolicyDraft
  draftId: string | null
  replaces: string | null
}
export interface History { control: string | null; versions: Version[]; next: string | null }
export interface Resolution {
  status: string
  reason: string | null
  version: Version | null
  control: string | null
  effectiveFrom: string | null
  effectiveUntil: string | null
}

export type PolicyIntent =
  | { kind: 'DRAFT'; body: { operationId: string; expectedControl: string | null; draft: PolicyDraft } }
  | { kind: 'FROZEN'; body: { operationId: string; draftId: string; expectedControl: string; replaces: string | null } }
  | { kind: 'RUN'; body: { operationId: string; point: PolicyPoint; expectedVersion: string; expectedControl: string } }

export interface PolicyReceipt {
  operationId: string
  kind: PolicyIntent['kind']
  versionId: string
  control: string
  draftId: string | null
  at: string | null
}

const path = '/plan/item-policy/owner-v1'
const settings = { handleErrorLocally: true, headers: {} }
const writes = { DRAFT: 'drafts', FROZEN: 'freezes', RUN: 'runs' } as const

export const itemPolicyOwner = {
  choices: (productId: string, version: string) => http.get<unknown, ApiResp<PolicyBasis[]>>(
    `${path}/choices/${encodeURIComponent(productId)}`, { ...settings, params: { version } }),
  history: (scope: PolicyScope, before?: string) => http.post<unknown, ApiResp<History>>(
    `${path}/history`, scope, { ...settings, params: { before } }),
  preview: (point: PolicyPoint) => http.post<unknown, ApiResp<Resolution>>(`${path}/preview`, point, settings),
  write: (intent: PolicyIntent) => http.post<unknown, ApiResp<PolicyReceipt>>(`${path}/${writes[intent.kind]}`, intent.body, settings),
  original: (key: string) => http.get<unknown, ApiResp<PolicyReceipt>>(`${path}/operations/${encodeURIComponent(key)}`, settings),
}
