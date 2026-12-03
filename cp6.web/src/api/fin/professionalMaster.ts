import http from '@/api/http'
import type { GlChoice, GlCommand, GlDetail, GlHeads, GlHistoryRevision, GlKind, GlPublishPreview, GlReceipt, GlSnapshot } from './glAccountWorkflow'

export type MasterKind = 'tax' | 'center' | 'bank'
export type MasterAction = GlKind | 'verify' | 'revoke-verification'
export type BankProof = {fileId:string;revision:number;digest:string}
export type BankParty = {id:string;name:string;supplier:boolean;payee:boolean}
export type BankUse = {rootId:string;versionId:string;supplierBpId:string;beneficiaryBpId:string;purpose:string;currency:string}
export type BankObservation = {kind:'UNKNOWN'|'OBSERVED_AS_OF'|'HISTORY_ONLY';queryId?:string;versionId?:string;observedAt?:string;canResume?:boolean}
export type BankSecret = {accountNumber:string;holderName:string;routing:string|null}
export type Sealed = {operationRef:string;envelope:string}
export type BankFlags = {canReplace?:boolean;canReveal?:boolean;canExport?:boolean}
export type CenterType = 'DEPARTMENT' | 'PROCESS' | 'MACHINE'
export type SourceRef = { owner: string; id: string; version: string; digest: string; purpose: string }
export type SourceChoice = { name: string; source: SourceRef; occurrenceId: string | null }
export type TaxPolicy = { id: string; rate: string; direction: string; recoverable: boolean; jurisdictionKey: string; taxCategoryKey: string; allowedUses: string[] }
type Common = { name: string; from: string; toExclusive: string | null }
export type Tax = Omit<TaxPolicy, 'id'> & Common & { policyId: string }
export type Center = Common & { centerType: CenterType; parentRootId: string | null; source: SourceRef | null; occurrenceId: string | null }
export type Bank = Common & {supplierBpId:string;beneficiaryBpId:string;currency:string;country:string;identifierType:string;
  purpose:'SUPPLIER_PAYMENT';maskedAccount?:string;verified?:boolean|null;verificationId?:string|null;
  secret?:{mode:'KEEP'|'REPLACE';accountNumber:string|null;holderName:string|null;routing:string|null}}
export type Body = Tax | Center | Bank
export type Command = Omit<GlCommand,'content'|'kind'> & {kind:MasterAction;content:Body|null;evidence?:BankProof;verificationId?:string}
type Version = { number: number; id: string; content: Body }
export type Detail = Omit<GlDetail, 'version' | 'currentEffective' | 'allowedActions'> & { version: Version; verificationChoices?: string[]; allowedActions: MasterAction[]; currentEffective: { version: Version } | null }
export type Historical = Pick<Detail, 'code' | 'version' | 'proposal' | 'decision'>
export type Legacy = {
  id: string; code: string; name: string; kind: 'LEGACY_UNPROVEN'; isActive: boolean;
  rate?: string; direction?: number; recoverable?: boolean; type?: number; parentId?: string; linkMachineId?: string;
  creator?: string; createDate?: string; modifier?: string; modifyDate?: string
}
export type Observation = { kind: string; versionId: string; rootId: string; rate?: string; recoverable?: boolean }
export type InvoiceSide = 'ap' | 'ar'
export type FrozenInvoice = { invoiceNo: string; currency: string; invoiceDate: string; grossAmount: string;
  masterUseReceipts?: SourceRef[];
  lines: {line: number; versionId: string; rate: string; actualTax: string; recoverable: boolean; calculationPolicy: string}[] }
export type InvoiceUseHistory = { kind: 'HISTORY_ONLY'; operationRef: string; isNewUsePermit: false;
  batches: { receiptId: string; businessDate: string; items: { itemKey: string; versionRef: SourceRef; controlRevision: number }[] }[] }
export type Original = GlReceipt & { mayRetryOriginal?: boolean }
export const actionName: Record<MasterAction, string> = {
  verify:'独立核验','revoke-verification':'撤销核验',
  create: '新建草稿', revise: '修订草稿', successor: '建立后继', submit: '送审', approve: '批准', reject: '驳回',
  publish: '发布', withdraw: '撤回', abandon: '关闭提案', suspend: '暂停', restore: '恢复', 'approve-restore': '批准恢复',
  retire: '退休', 'import-template': '导入'
}
export const actionKey: Record<MasterAction, string> = {
  verify:'verify','revoke-verification':'revoke-verification',
  create: 'add', revise: 'edit', successor: 'edit', submit: 'submit', approve: 'review', reject: 'review',
  publish: 'release', withdraw: 'submit', abandon: 'edit', suspend: 'deactivate', restore: 'restore', 'approve-restore': 'review',
  retire: 'retire', 'import-template': 'import'
}

export function professionalMaster(kind: MasterKind, context: string) {
  const base = '/fin/' + kind + '/owner-v1'
  const headers = { 'X-Finance-Context': context }
  const get = <T>(path: string, params?: object) => http.get<unknown, T>(base + path, { headers, params })
  const post = <T>(path: string, data: unknown) => http.post<unknown, T>(base + path, data, { headers })
  return {
    books: () => get<{ choices: GlChoice[] }>('/options'),
    roots: () => get<GlSnapshot & BankFlags>('/roots'),
    detail: (root: string) => get<Detail>('/roots/' + root + '/workflow'),
    revisions: (root: string) => get<GlHistoryRevision[]>('/roots/' + root + '/revisions'),
    history: (root: string, selected: GlHistoryRevision) => get<Historical>('/roots/' + root + '/history', { proposalId: selected.proposalId, revision: selected.revision }),
    invoiceOriginal: (side: InvoiceSide, key: string) => http.get<unknown,FrozenInvoice | {kind:'NOT_OBSERVED'}>(
      '/fin/' + side + '/invoice/professional-drafts/commands/' + encodeURIComponent(key), {headers}),
    invoiceUseHistory: (side: InvoiceSide, key: string) => http.get<unknown,InvoiceUseHistory>(
      '/fin/' + side + '/invoice/professional-drafts/commands/' + encodeURIComponent(key) + '/master-uses', {headers}),
    partners: () => get<{partners:BankParty[];currencies:string[]}>('/partners'),
    seal: (command:Command) => post<Sealed>('/commands/seal',command),
    sealed: (command:Sealed) => post<Original>('/commands/sealed',{operationRef:command.operationRef,envelope:command.envelope}),
    beginQuery: (operationRef:string,use:BankUse) => post<{queryId:string}>('/queries',{operationRef,use}),
    resumeQuery: (id:string) => post<BankObservation>('/queries/'+id+'/resume',{}),
    lastQuery: (root:string) => get<BankObservation>('/roots/'+root+'/query'),
    reveal: (input:BankUse) => post<BankSecret>('/reveal',input),
    startExport: () => post<{ticket:string;total:number;pageSize:number}>('/exports',{}),
    exportPage: (ticket:string,page:number) => post<{csv:string}>('/exports/pages',{ticket,page}),
    legacy: () => get<Legacy[]>('/templates/legacy'),
    policies: (date: string) => get<TaxPolicy[]>('/professional-options', { date }),
    sources: (date: string, centerType: CenterType) => get<SourceChoice[]>('/professional-options', { date, centerType }),
    parents: (date: string) => get<GlSnapshot['parentChoices']>('/parent-options', { date }),
    preview: (root: string, heads: GlHeads, expectedScopeRevision: number, activate: boolean, content: Body) =>
      post<GlPublishPreview>('/roots/' + root + '/publish-preview', { expectedHeads: heads, expectedScopeRevision, activate, replaceFrom: content.from, replaceToExclusive: content.toExclusive }),
    execute: (command: Command) => post<Original>('/commands', command),
    original: (key: string) => get<Original>('/commands/' + key),
    selection: (params: object) => get<Observation>('/selection', params),
  }
}
