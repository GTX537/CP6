export type StampRef = { owner: string, id: string, version: string, digest: string }
export type Grant = { warehouseCd: string, areaCd: string }
export type Values = { productionMoveEnabled: boolean, serialLpnEnabled: boolean, scanRetentionDays: number }
export type Feature = { warehouseCd: string, targetKey: string, contextRef: StampRef, warehouseRef: StampRef,
  featurePolicyRef: StampRef, effectiveRevision: string, effectiveValues: Values, activeChangeRef?: StampRef, presence: string }
export type Role = { roleId: number, roleRef: StampRef, delegationRef: StampRef, iamEpoch: string, scopeRevision: string,
  grantItems: Grant[], legacyGlobalGrant: boolean }
type Proof = { snapshotRef: StampRef, participantManifestRef: StampRef, heads: unknown[], coverage: string, missing: string[] }
export type Detail = { change: { request: { snapshotRef: StampRef, changeId: string, body: { targetValues: Values,
  baseRevision: string, warehouseCd: string, reason: string, changeTicket: string }, baseValues: Values },
  revision: string, decision: string, application: string, prerequisite?: Proof, drainRef?: StampRef },
  decision?: { state: string, reference: StampRef }, prerequisites: Proof, effective: Feature,
  drain: { state: string, coverage: string, openIntentCount: number | null, openIntents?: { owner: string, status: string, ownerCommandKey: string }[] },
  propagation: { observedRevision?: string, coverage: string } }
export type Intent = { action: string, stamp: string, state: 'UNKNOWN' | 'ROLLED_BACK' | 'RESUME', envelope: {
  operationId: string, targetKey: string, contractVersion: string, expectedRevision: string | null, body: Record<string, unknown> } }
export type Receipt = { operationId: string, command: string, targetKey: string, code: string, changeId: string,
  terminal: boolean, scopeRevision?: string, roleId?: number, after?: Grant[] }
export const operations: Record<string, string> = {
  'create-feature-change': '', 'submit-feature-approval': '/approval-requests',
  'prepare-feature-drain': '/drain-preparations', 'apply-feature-change': '/applications', 'cancel-feature-change': '/cancel',
}
export const uuid = (x: unknown) => typeof x === 'string' && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(x)
  && !/^0+-0+-0+-0+-0+$/.test(x) ? x.toLowerCase() : ''
function fields(value: unknown, names: string[]): value is Record<string, string> {
  return !!value && typeof value === 'object' && names.every(name => Object.hasOwn(value, name)
    && typeof Reflect.get(value, name) === 'string' && Reflect.get(value, name).trim() !== '')
}
export function sameRef(a: unknown, b: unknown, owner: string) {
  const names = ['owner', 'id', 'version', 'digest']
  return fields(a, names) && fields(b, names) && a.owner === owner && b.owner === owner
    && /^[a-f0-9]{64}$/.test(a.digest!) && a.digest === b.digest && a.version === b.version
    && (uuid(a.id) ? uuid(a.id) === uuid(b.id) : a.id === b.id)
}
export function controlMatch(intent: Intent, value: unknown): value is Receipt {
  const input = intent?.envelope
  if (!fields(intent, ['stamp', 'action']) || !fields(input, ['operationId', 'targetKey', 'contractVersion'])
    || input.contractVersion !== 'S1-WMS-CTRL-3' || !fields(value, ['operationId', 'code'])
    || !uuid(input.operationId) || uuid(input.operationId) !== uuid(value.operationId)) return false
  if (intent.action === 'replace-role-scopes') {
    const row = value as unknown as Receipt
    if (!Object.hasOwn(row, 'roleId') || !Number.isSafeInteger(row.roleId) || input.targetKey !== 'role/' + row.roleId) return false
    if (value.code !== 'APPLIED') return ['SCOPE-DELEGATION-DENIED', 'SCOPE-REVISION-CONFLICT'].includes(value.code!)
    const grants = input.body.grantItems
    if (!Array.isArray(grants) || !Array.isArray(row.after) || !fields(row, ['scopeRevision'])) return false
    const valid = (x: Grant) => fields(x, ['warehouseCd']) && Object.hasOwn(x, 'areaCd') && typeof x.areaCd === 'string'
    return row.after.length === grants.length && grants.every(g => valid(g) &&
      row.after!.some(r => valid(r) && r.warehouseCd === g.warehouseCd && r.areaCd === g.areaCd))
  }
  if (!fields(value, ['command', 'changeId', 'targetKey', 'inputDigest']) || !uuid(value.changeId)
    || !/^[a-f0-9]{64}$/.test(value.inputDigest!) || value.command !== intent.action || input.targetKey !== value.targetKey
    || !Object.hasOwn(value, 'terminal') || typeof Reflect.get(value, 'terminal') !== 'boolean') return false
  if (intent.action !== 'create-feature-change' && input.targetKey !== 'feature-changes/' + uuid(value.changeId)) return false
  if (value.code === 'APPLIED' && !fields(value, ['newRevision'])) return false
  if (!Object.hasOwn(operations, intent.action)) return false
  if (['FEATURE-BASE-STALE','FEATURE-DEPENDENCY','FEATURE-NO-CHANGE','FEATURE-CHANGE-ACTIVE'].includes(value.code!))
    return intent.action === 'create-feature-change'
  return ['DRAFT','SUBMITTED','APPLIED','PREPARED','CANCELLED','STALE','FAILED_NO_EFFECT','REJECTED_NO_EFFECT',
    'FEATURE-EVIDENCE-UNPROVEN','FEATURE-DRAIN-REQUIRED','OUTCOME_UNKNOWN'].includes(value.code!)
    && fields(value, ['changeRevision'])
}

export const messages = {
  'SCOPE-DELEGATION-DENIED': '管理委派不覆盖全部增删项，请核对权限。',
  'SCOPE-REVISION-CONFLICT': '范围已变化。草稿已保留，请重新读取并比较。',
  'FEATURE-REVISION-CONFLICT': '申请版本已变化，请刷新核对。',
  'FEATURE-DEPENDENCY': '启用序列号与 LPN 前须启用移动作业。',
  'FEATURE-BASE-STALE': '基础配置已变化，请重新读取后申请。',
  'FEATURE-NO-CHANGE': '目标与当前配置相同，请检查变更内容。',
  'FEATURE-CHANGE-ACTIVE': '该仓库仍有未结束的申请，请先查看原申请。',
  'FEATURE-EVIDENCE-UNPROVEN': '前提原件不完整，请补齐后重新送审。',
  'FEATURE-DRAIN-REQUIRED': '仍有在途作业或证据缺失，请等待原作业闭合。',
  'FEATURE-APPROVAL-MISMATCH': '审批依据与原申请不符，请核对原决定。',
  'FEATURE-WITHDRAWAL-REQUIRED': '已经送审，须先确认原审批撤回。',
  'REQUIRED_FENCED': '缺少可信的当前依据，已阻止变更。',
  'TECHNICAL_RETRY': '已确认回滚，可按原键重试。',
  'FAILED_NO_EFFECT': '本次尝试已回滚，命令仍待恢复。请按原键继续。',
  'REJECTED_NO_EFFECT': '该申请已拒绝，配置未变。',
  STALE: '审批依据已过时，配置未变。请按当前版本重新申请。',
  UNKNOWN: '结果未确定。请只查询原命令，勿重复提交。',
  READ: '未查到有权查看的原件，请核对权限和标识。',
  DRAFT: '申请已保存，尚未送审。', SUBMITTED: '送审意图已保存，请刷新查看审批进度。',
  PREPARED: '已阻止新意图，仍须核对在途作业。', APPLIED: '变更已生效。', CANCELLED: '已取消草稿。',
}
