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
  revision: string, decision: string, application: string, prerequisite?: Proof, drainRef?: StampRef,
  drainKey?: { command:string, contractVersion:string, targetKey:string, operationId:string } },
  closureOriginal?: Record<string,unknown>,
  decision?: { state: string, reference: StampRef }, prerequisites: Proof, effective: Feature,
  drain: { state: string, coverage: string, openIntentCount: number | null, openIntents?: { owner: string, status: string, ownerCommandKey: string }[] },
  propagation: { observedRevision?: string, coverage: string } }
export type Intent = { action: string, stamp: string, state: 'UNKNOWN' | 'ROLLED_BACK' | 'RESUME', envelope: {
  operationId: string, targetKey: string, contractVersion: string, expectedRevision: string | null, body: Record<string, unknown> } }
export type Receipt = { operationId: string, command: string, targetKey: string, code: string, changeId: string,
  terminal: boolean, scopeRevision?: string, roleId?: number, after?: Grant[], before?: Grant[], scopeRef?: StampRef, diffRef?: StampRef }
export const operations: Record<string, string> = {
  'create-feature-change': '', 'submit-feature-approval': '/approval-requests',
  'prepare-feature-drain': '/drain-preparations', 'apply-feature-change': '/applications', 'cancel-feature-change': '/cancel',
  'release-feature-drain': '/drain-releases',
}
export const uuid = (x: unknown) => typeof x === 'string' && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(x)
  && !/^0+-0+-0+-0+-0+$/.test(x) ? x.toLowerCase() : ''
function fields<K extends string>(value: unknown, names: K[]): value is Record<string,unknown> & Record<K, string> {
  return !!value && typeof value === 'object' && names.every(name => Object.hasOwn(value, name)
    && typeof Reflect.get(value, name) === 'string' && Reflect.get(value, name).trim() !== '')
}
export function sameRef(a: unknown, b: unknown, owner: string) {
  const names = ['owner', 'id', 'version', 'digest']
  return fields(a, names) && fields(b, names) && a.owner === owner && b.owner === owner
    && /^[a-f0-9]{64}$/.test(a.digest!) && a.digest === b.digest && a.version === b.version
    && (uuid(a.id) ? uuid(a.id) === uuid(b.id) : a.id === b.id)
}
const ctrl = 'WMS-CTRL-01'
function refOf(value:unknown, owner = ctrl): value is StampRef {
  return fields(value,['owner','id','version','digest']) && value.owner===owner && /^[a-f0-9]{64}$/.test(value.digest!)
}
function revision(value:unknown, id:string) {
  if (typeof value!=='string' || !/^[^/]+\/[1-9]\d*$/.test(value)) return 0
  const [key,n] = value.split('/')
  return uuid(key)===id && Number.isSafeInteger(Number(n)) ? Number(n) : 0
}
function featureResult(intent:Intent, row:Record<string,unknown>) {
  const { action,envelope:e } = intent, b=e.body, id=uuid(row.changeId)
  const next=revision(row.changeRevision,id), code=row.code, terminal=row.terminal
  if (!id || !Object.hasOwn(e,'expectedRevision') || !Object.hasOwn(e,'body') || !b || typeof b!=='object') return false
  const hasRef = (source:Record<string,unknown>, key:string,owner=ctrl) => Object.hasOwn(source,key) && refOf(source[key],owner)
  const submitted = Object.hasOwn(row,'submissionId') && !!uuid(row.submissionId)
  const noEffect = row.newRevision==null && row.after==null && row.configurationEpoch==null
  if (action==='create-feature-change') {
    if (e.expectedRevision!==null || !terminal || !noEffect || !hasRef(b,'warehouseRef','WMS-MASTER-01') ||
      e.targetKey!=='warehouse/'+(b.warehouseRef as StampRef).id+'/feature-changes' ||
      !hasRef(b,'baseContextRef') || !hasRef(b,'featurePolicyRef') || row.submissionId!=null || row.drainRef!=null) return false
    if (code==='DRAFT') return next===1 && Object.hasOwn(row,'changeRevision') && hasRef(row,'requestSnapshotRef') &&
      uuid((row.requestSnapshotRef as StampRef).id)===id && (row.requestSnapshotRef as StampRef).version==='1'
    return row.changeRevision==null && ['FEATURE-BASE-STALE','FEATURE-DEPENDENCY','FEATURE-NO-CHANGE','FEATURE-CHANGE-ACTIVE'].includes(String(code))
  }
  const prior=revision(e.expectedRevision,id)
  if (e.targetKey!=='feature-changes/'+id || !prior || !next || !Object.hasOwn(row,'changeRevision')) return false
  if (action!=='release-feature-drain' && (!hasRef(b,'requestSnapshotRef') || uuid((b.requestSnapshotRef as StampRef).id)!==id)) return false
  if (action!=='apply-feature-change' && (!terminal || !noEffect || next!==prior+1)) return false
  switch (action) {
    case 'submit-feature-approval':
      return hasRef(b,'prerequisiteSnapshotRef') && (code==='SUBMITTED' ? submitted :
        (code==='STALE' || code==='FEATURE-EVIDENCE-UNPROVEN') && row.submissionId==null)
    case 'cancel-feature-change':
      return code==='CANCELLED' && row.submissionId==null && row.drainRef==null
    case 'prepare-feature-drain':
      return code==='PREPARED' && submitted && hasRef(b,'decisionRef','Main Workflow') && hasRef(row,'drainRef') &&
        !!uuid((row.drainRef as StampRef).id)
    case 'release-feature-drain':
      return code==='RELEASED' && submitted && row.drainOutcome==='RELEASED' && hasRef(row,'successor') &&
        sameRef(b.drainBindingRef,row.drainRef,ctrl) && sameRef(b.expectedGateHead,row.drainRef,ctrl)
    case 'apply-feature-change': {
      if (!submitted || !hasRef(b,'decisionRef','Main Workflow') || !hasRef(b,'prerequisiteSnapshotRef') ||
        !fields(b,['baseRevision']) || !Object.hasOwn(b,'drainBindingRef') ||
        (b.drainBindingRef===null ? row.drainRef!=null : !sameRef(b.drainBindingRef,row.drainRef,ctrl))) return false
      if (!terminal) return next===prior && noEffect && (code==='OUTCOME_UNKNOWN' || code==='ACCEPTED_PENDING' ||
        code==='FAILED_NO_EFFECT' && hasRef(row,'rollbackRef') && uuid((row.rollbackRef as StampRef).id)===uuid(e.operationId))
      if (code!=='APPLIED') return noEffect && (code==='FEATURE-DRAIN-REQUIRED' && next===prior ||
        next===prior+1 && ['STALE','FEATURE-EVIDENCE-UNPROVEN','FEATURE-DEPENDENCY','REJECTED_NO_EFFECT','FEATURE-DRAIN-REQUIRED'].includes(String(code)))
      return next===prior+1 && fields(row,['newRevision','configurationEpoch','drainOutcome']) &&
        row.newRevision!==b.baseRevision && hasRef(row,'after') && hasRef(row,'successor') &&
        (row.after as StampRef).version===row.newRevision &&
        (b.baseRevision==='ABSENT/0' ? row.before==null : hasRef(row,'before') && (row.before as StampRef).version===b.baseRevision) &&
        row.drainOutcome===(b.drainBindingRef===null ? 'NOT_REQUIRED' : 'DRAINED')
    }
    default: return false
  }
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
    if (!input.body || !Object.hasOwn(input.body,'grantItems')) return false
    const grants = input.body.grantItems
    if (!['after','before','scopeRef','diffRef'].every(key=>Object.hasOwn(row,key)) ||
      !Array.isArray(grants) || !Array.isArray(row.after) || !fields(row, ['scopeRevision']) ||
      !refOf(row.scopeRef) || row.scopeRef.version!==row.scopeRevision || row.scopeRef.id!==input.targetKey ||
      !refOf(row.diffRef) || uuid(row.diffRef.id)!==uuid(input.operationId) || !Array.isArray(row.before)) return false
    const valid = (x: Grant) => fields(x, ['warehouseCd']) && Object.hasOwn(x, 'areaCd') && typeof x.areaCd === 'string'
    return row.before.every(valid) && row.after.length === grants.length && grants.every(g => valid(g) &&
      row.after!.some(r => valid(r) && r.warehouseCd === g.warehouseCd && r.areaCd === g.areaCd))
  }
  if (!fields(value, ['command', 'changeId', 'targetKey', 'inputDigest']) || !uuid(value.changeId)
    || !/^[a-f0-9]{64}$/.test(value.inputDigest!) || value.command !== intent.action || input.targetKey !== value.targetKey
    || !Object.hasOwn(value, 'terminal') || typeof Reflect.get(value, 'terminal') !== 'boolean') return false
  return featureResult(intent,value)
}

export const messages = {
  WMS_CONTROL_INVALID: '输入不符合要求，请检查原因、变更单和证据地址。扫码保留天数须为 30 至 3650 的整数，修改后重新提交。',
  SCOPE_MAPPING_DISABLED: '工作流授权映射已停用，请核对授权后再操作。',
  SCOPE_MAPPING_REQUIRED: '缺少工作流授权映射，请先核对授权。',
  SCOPE_AUTHORITY_CHANGED: '工作流授权版本已变化，请重新核对审批依据。',
  'SCOPE-AUTHORITY-CHANGED': '管理委派版本已变化，本次保存已回滚。请点“修改草稿”，再点“读取范围”，核对增删项后重新保存。',
  NEWER_CONTROL_CONFLICT: '关闭控制已变化，请刷新并核对原申请和门版本。',
  RELEASED: '已按原申请解除准备控制，当前配置保持不变。',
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
