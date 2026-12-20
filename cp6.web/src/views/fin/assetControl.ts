import http from '@/api/http'
import { identityStamp } from '@/auth/identity'
import type { AssetDraftBookV1 } from '@/types/fin/asset'
import { glUuid } from './glJournalDraft'

export type Kind = 'card' | 'category'
export type Scope = AssetDraftBookV1['scope']
export type Action = 'create' | 'revise' | 'review' | 'publish' | 'activate' | 'withdraw' | 'metadata' | 'retire'
type Data = Record<string, unknown>
export interface Command {
  id: string
  scope: Scope
  commandId: string
  expectedHead: string
  reason: string
  draft?: Data
  preview?: string
  submissionId?: string
  decisionId?: string
  metadata?: Data
}
export interface Intent {
  action: Action
  kind: Kind
  stamp: string
  context: string
  command: Command
  basis?: Data
  metadataState?: string
  outcome: 'UNKNOWN' | 'ROLLED_BACK'
}
export interface Item {
  id: string
  revision: string
  rv: string
  state: string
  submissionId?: string
  decisionId?: string
  receiptId?: string
  decision?: string
  application?: string
  draft: { name: string; code: string; category?: Data; card?: Data }
  basis?: Data
}
export interface Receipt extends Item {
  originalRouteKey: string
  commandId: string
  intent: Command
  activationId?: string
  masterUseReceipts: unknown[]
}
const object = (v: unknown): v is Data => typeof v === 'object' && v !== null && !Array.isArray(v)
const own = (v: unknown, k: string) => object(v) && Object.hasOwn(v, k) ? v[k] : undefined
const present = (v: unknown) => typeof v === 'string' ? v.trim().length > 0 : typeof v === 'number' && Number.isFinite(v)
const valid = (v: unknown, fields: string[]) => fields.every(k => present(own(v, k)))
export const uuid = (v: unknown) => glUuid(v)
const idEqual = (a: unknown, b: unknown) => !!uuid(a) && uuid(a) === uuid(b)
export function sameScope(a: unknown, b: unknown) {
  return ['environmentId', 'tenantId'].every(k => idEqual(own(a, k), own(b, k))) &&
    ['legalEntityKey', 'ledgerKey', 'mode'].every(k => present(own(a, k)) && own(a, k) === own(b, k))
}
function matches(a: unknown, b: unknown, name = ''): boolean {
  if (Array.isArray(a)) return Array.isArray(b) && a.length === b.length && a.every((x, i) => matches(x, b[i]))
  if (object(a)) return object(b) && Object.keys(a).every(k => Object.hasOwn(b, k) && matches(a[k], b[k], k))
    && Object.keys(b).every(k => Object.hasOwn(a, k) || b[k] == null)
  if (a === null) return b === null
  if (a === undefined || typeof a === 'number' && !Number.isFinite(a)) return false
  if (/Id$|^id$|Account$|Period$|^version$/.test(name) && uuid(a)) return idEqual(a, b)
  return a === b
}
export function exactRef(a: unknown, b: unknown, owner: string) {
  const fields = ['id', 'owner', 'version', 'digest', 'purpose']
  return valid(a, fields) && valid(b, fields) && own(a, 'owner') === owner && own(b, 'owner') === owner &&
    idEqual(own(a, 'id'), own(b, 'id')) && matches(a, b)
}
export function canMaintain(state: unknown) {
  return typeof state === 'string' && ['DRAFT', 'REJECTED', 'WITHDRAWN', 'STALE', 'IN_USE', 'FULLY_DEPRECIATED'].includes(state)
}
export function validWorkload(total: unknown, unit: unknown) {
  return typeof total === 'string' && /^[0-9]{1,20}(?:\.[0-9]{1,8})?$/.test(total) && /[1-9]/.test(total) &&
    typeof unit === 'string' && unit.trim().length > 0 && unit.length <= 20
}
function validCard(v: unknown) {
  if (!object(v) || !valid(v, ['categoryId', 'registration', 'currency', 'originalValue', 'acquisitionDate', 'effectiveDate',
    'calendarId', 'startPolicyId', 'methodMode', 'lifeMode', 'salvageMode', 'expenseMode'])) return false
  for (const [mode, field] of [['methodMode','method'], ['lifeMode','lifeMonths'], ['expenseMode','expenseAccountId']] as const) {
    if (v[mode] !== 'INHERIT' && (v[mode] !== 'OVERRIDE' || !present(own(v, field)))) return false
  }
  if (v.methodMode === 'OVERRIDE') {
    if (typeof v.method !== 'number' || ![1, 2, 3, 4].includes(v.method)) return false
    if (v.method === 4 && !validWorkload(own(v, 'totalWorkload'), own(v, 'workloadUnit'))) return false
  }
  if (v.salvageMode !== 'INHERIT' && !(v.salvageMode === 'RATE' && present(own(v, 'salvageRate'))) &&
      !(v.salvageMode === 'AMOUNT' && present(own(v, 'salvageAmount')))) return false
  if (v.registration === 'NEW_REGISTER') return valid(v.recognition, ['kind','locator'])
  return v.registration === 'OPENING_IMPORT' && valid(v.opening, ['asOf', 'accumulated', 'fulfilledPeriods', 'lastPeriod',
    'bookLocator', 'reviewLocator', 'fulfillmentLocator'])
}
const validCategory = (category: unknown) => valid(category, ['method', 'lifeMonths', 'salvageRate',
  'assetAccount', 'accumulatedAccount', 'expenseAccount', 'effectiveDate', 'policyId'])
function sameMaster(a: unknown, b: unknown) {
  const fields = ['controlRevision', 'timelineRevision', 'releaseId', 'chainDigest']
  return valid(a, fields) && valid(b, fields) && idEqual(own(a, 'releaseId'), own(b, 'releaseId')) &&
    exactRef(own(a, 'version'), own(b, 'version'), 'FIN-MASTER')
}
function validBasis(intent: Intent, b: unknown) {
  const a = intent.basis
  if (!object(a) || !object(b) || !matches(a, b) || !sameScope(a.scope, b.scope) ||
    !sameScope(a.scope, intent.command.scope) || !idEqual(own(a, 'rootId'), intent.command.id) ||
    !valid(a, ['code', 'name', 'method', 'lifeMonths', 'writer', 'expiresAt', 'bindingHead']) ||
    !validCategory(a.category) || !validCategory(b.category) ||
    !Array.isArray(a.accounts) || a.accounts.length !== 3 || !Array.isArray(b.accounts)) return false
  const accounts = b.accounts
  if (!a.accounts.every((c, i) => sameMaster(c, accounts[i]))) return false
  if (!valid(own(a.policy, 'ref'), ['owner', 'id', 'version']) || own(own(a.policy, 'ref'), 'owner') !== 'FinancePolicy' ||
    !valid(own(a.policy, 'digest'), ['value']) || !valid(a.policy, ['version']) ||
    own(a.policy, 'version') !== own(own(a.policy, 'ref'), 'version')) return false
  if (intent.kind === 'category') return a.card == null && a.center == null && a.machine == null
  if (!valid(a, ['original', 'residual', 'accumulated', 'net', 'categoryRevision', 'calendarHead', 'startPeriod']) ||
    !validCard(a.card) || !validCard(b.card) ||
    a.original !== own(a.card, 'originalValue') || !Array.isArray(a.sources) || !Array.isArray(b.sources)) return false
  if ((own(a.card, 'machineId') || a.machine) && !exactRef(a.machine, b.machine, 'Main.Mes.ResourceSource.v1')) return false
  if ((own(a.card, 'costCenterId') || a.machine || a.center) && !sameMaster(a.center, b.center)) return false
  const sources = b.sources
  const owners: Record<string, string> = { OPENING_BOOK: 'Finance.Asset.OpeningBook', OPENING_REVIEW: 'Finance.Asset.OpeningReview',
    FULFILLMENT: 'Finance.Asset.Fulfillment', WORKLOAD: 'Main.Mes.Workload', UseReceiptBody: 'FIN-MASTER',
    NO_NEW_ACCOUNTING_POLICY: 'FinancePolicy', RECOGNITION_FACT: 'Finance.Asset.Recognition' }
  const opening = own(a.card, 'registration') === 'OPENING_IMPORT'
  const required = opening ? ['UseReceiptBody', 'OPENING_BOOK', 'OPENING_REVIEW', 'FULFILLMENT'] :
    [String(own(own(a.card, 'recognition'), 'kind'))]
  if (opening && a.method === 4) required.push('WORKLOAD')
  return required.length === a.sources.length && a.sources.every((s, i) => {
    const purpose = String(own(s, 'purpose'))
    return purpose === required[i] && !!owners[purpose] && exactRef(s, sources[i], owners[purpose]!)
  })
}

export function accepts(intent: Intent, result: unknown): result is Receipt {
  const cmd = intent.command
  if (!object(result) || !valid(cmd, ['commandId', 'id', 'expectedHead', 'reason']) ||
    !valid(result, ['state', 'rv', 'revision', 'id', 'commandId', 'originalRouteKey']) ||
    !idEqual(cmd.commandId, result.commandId) || !idEqual(cmd.id, result.id) || !matches(cmd, result.intent) ||
    !sameScope(cmd.scope, own(result.intent, 'scope')) || result.originalRouteKey !== intent.kind + '/' + intent.action) return false
  switch (intent.action) {
    case 'create': case 'revise':
      return (result.state === 'DRAFT' || intent.action === 'revise' && intent.kind === 'card' && result.state === 'PROPOSED') && valid(cmd.draft, ['code', 'name']) &&
        (intent.kind === 'category' ? validCategory(own(cmd.draft, 'category')) :
          validCard(own(cmd.draft, 'card')) && validCard(own(own(result.intent, 'draft'), 'card')))
    case 'metadata':
      // 旧页签未保存维护前状态，仍须匹配完整原命令、前驱及可维护状态。
      return intent.kind === 'card' && object(cmd.metadata) && canMaintain(result.state) &&
        (!Object.hasOwn(intent, 'metadataState') || intent.metadataState === result.state)
    case 'retire': return result.state === 'RETIRED'
    case 'withdraw': return result.state === 'WITHDRAW_PENDING' && idEqual(cmd.submissionId, result.submissionId)
    case 'review': return !!uuid(result.submissionId) && result.state === 'SUBMITTED' && present(cmd.preview)
      && validBasis(intent, result.basis)
    default: {
      if (!idEqual(cmd.submissionId, result.submissionId) || !idEqual(cmd.decisionId, result.decisionId) ||
          !uuid(result.receiptId) || !validBasis(intent, result.basis)) return false
      if (['STALE', 'BLOCKED', 'REJECTED', 'WITHDRAWN'].includes(String(result.state))) return !result.activationId
      return Array.isArray(result.masterUseReceipts) &&
        new Set(result.masterUseReceipts.map(r => uuid(own(r, 'id')))).size === result.masterUseReceipts.length &&
        result.masterUseReceipts.length === (intent.basis?.center ? 2 : 1) &&
        result.masterUseReceipts.every(r => valid(r, ['owner', 'version', 'digest', 'id', 'purpose']) &&
          own(r, 'owner') === 'FIN-MASTER' && own(r, 'purpose') === 'UseReceiptBody' && !!uuid(own(r, 'id'))) &&
        (intent.action === 'publish' ? result.state === 'PUBLISHED' && present(result.treeRevision) :
          !!uuid(result.activationId) && ['IN_USE', 'FULLY_DEPRECIATED'].includes(String(result.state)))
    }
  }
}

const storageKey = (kind: Kind) => 'fin-asset-v1/' + kind
export function readIntent(kind: Kind): Intent | undefined {
  const raw = sessionStorage.getItem(storageKey(kind))
  if (!raw) return
  const entry = JSON.parse(raw) as Intent
  if (entry.stamp === identityStamp() && entry.kind === kind) return entry
  sessionStorage.removeItem(storageKey(kind))
}
export function remember(entry: Intent) {
  if (entry.stamp !== identityStamp()) throw new Error('IDENTITY_CHANGED')
  const old = readIntent(entry.kind)
  if (old?.outcome === 'UNKNOWN' && !matches(old.command, entry.command)) throw new Error('OUTCOME_UNKNOWN')
  sessionStorage.setItem(storageKey(entry.kind), JSON.stringify(entry))
}
export function discard(kind: Kind, confirmed?: Intent) {
  const old = readIntent(kind)
  if (old && (old.outcome === 'ROLLED_BACK' || confirmed && matches(confirmed.command, old.command)))
    sessionStorage.removeItem(storageKey(kind))
}
const base = '/fin/assets/v1/'
const config = (context: string) => ({ headers: { 'X-Finance-Context': context }, handleErrorLocally: true })
export const assetControl = {
  create: (kind: Kind, context: string) => http.get<unknown, { id: string; expectedHead: string; scope: Scope }>(
    base + kind + '/creation-contexts', config(context)),
  list: (kind: Kind, context: string, page: number, id?: string) => http.get<unknown, { items: Item[]; hasMore: boolean; scope: Scope }>(
    base + kind + '/history', { ...config(context), params: { page, id } }),
  preview: (kind: Kind, context: string, id: string) => http.get<unknown, { id: string; rv: string; basis: Data; preview: string }>(
    base + kind + '/' + id + '/activation-previews', config(context)),
  write: (entry: Intent) => http.post<unknown, Receipt>(base + entry.kind + '/commands/' + entry.action,
    entry.command, config(entry.context)),
  original: (entry: Intent, context: string) => http.get<unknown, Receipt>(base + 'commands/' + entry.command.commandId,
    { ...config(context), params: { originalRouteKey: entry.kind + '/' + entry.action } }),
}
