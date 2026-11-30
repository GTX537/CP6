import http from '@/api/http'
import type { GlChoice, GlCommand, GlDetail, GlHeads, GlHistoryRevision, GlKind, GlPublishPreview, GlReceipt, GlSnapshot } from './glAccountWorkflow'

export type MasterKind = 'tax' | 'center'
export type CenterType = 'DEPARTMENT' | 'PROCESS' | 'MACHINE'
export type SourceRef = { owner: string; id: string; version: string; digest: string; purpose: string }
export type SourceChoice = { name: string; source: SourceRef; occurrenceId: string | null }
export type TaxPolicy = { id: string; rate: string; direction: string; recoverable: boolean; jurisdictionKey: string; taxCategoryKey: string; allowedUses: string[] }
type Common = { name: string; from: string; toExclusive: string | null }
export type Tax = Omit<TaxPolicy, 'id'> & Common & { policyId: string }
export type Center = Common & { centerType: CenterType; parentRootId: string | null; source: SourceRef | null; occurrenceId: string | null }
export type Body = Tax | Center
export type Command = Omit<GlCommand, 'content'> & { content: Body | null }
type Version = { number: number; id: string; content: Body }
export type Detail = Omit<GlDetail, 'version' | 'currentEffective'> & { version: Version; currentEffective: { version: Version } | null }
export type Historical = Pick<Detail, 'code' | 'version' | 'proposal' | 'decision'>
export type Legacy = {
  id: string; code: string; name: string; kind: 'LEGACY_UNPROVEN'; isActive: boolean;
  rate?: string; direction?: number; recoverable?: boolean; type?: number; parentId?: string; linkMachineId?: string;
  creator?: string; createDate?: string; modifier?: string; modifyDate?: string
}
export type Observation = { kind: string; versionId: string; rootId: string; rate?: string; recoverable?: boolean }
export type InvoiceSide = 'ap' | 'ar'
export type FrozenInvoice = { invoiceNo: string; currency: string; invoiceDate: string; grossAmount: string;
  lines: {line: number; versionId: string; rate: string; actualTax: string; recoverable: boolean; calculationPolicy: string}[] }
export type Original = GlReceipt & { mayRetryOriginal?: boolean }
export const actionName: Record<GlKind, string> = {
  create: '新建草稿', revise: '修订草稿', successor: '建立后继', submit: '送审', approve: '批准', reject: '驳回',
  publish: '发布', withdraw: '撤回', abandon: '关闭提案', suspend: '暂停', restore: '恢复', 'approve-restore': '批准恢复',
  retire: '退休', 'import-template': '导入'
}
export const actionKey: Record<GlKind, string> = {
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
    roots: () => get<GlSnapshot>('/roots'),
    detail: (root: string) => get<Detail>('/roots/' + root + '/workflow'),
    revisions: (root: string) => get<GlHistoryRevision[]>('/roots/' + root + '/revisions'),
    history: (root: string, selected: GlHistoryRevision) => get<Historical>('/roots/' + root + '/history', { proposalId: selected.proposalId, revision: selected.revision }),
    invoiceOriginal: (side: InvoiceSide, key: string) => http.get<unknown,FrozenInvoice | {kind:'NOT_OBSERVED'}>(
      '/fin/' + side + '/invoice/professional-drafts/commands/' + encodeURIComponent(key), {headers}),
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
