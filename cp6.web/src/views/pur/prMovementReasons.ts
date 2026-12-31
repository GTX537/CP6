import { reviewReasons, uuid } from './prRevision'

export const changed='申请或权限已变化，请刷新后重新核对。'
export const messages:Record<string,string>={
  ...reviewReasons,
  VERSION_CHANGED:changed, REVISION_CHANGED:changed,
  NOT_FOUND:'当前范围内未找到申请，请核对单号和查看权限。',
  FIELD_INVALID:'请按下列字段核对申请内容、数量和分配，修改后再预览。',
  FIELD_READ_FORBIDDEN:'缺少字段读权，请联系权限管理员。',FIELD_WRITE_FORBIDDEN:'缺少字段写权，请联系权限管理员。',
  FIELD_REDACTED:'部分申请内容不可见，请由有权查看完整内容的同事办理。',
  PRECONDITION_REQUIRED:'缺少申请版本，请刷新后重新办理。',
  SHARE_NOT_MOVABLE:'份额已占用或申请不可移动，请先核对来源账。',
  DOCUMENT_NOT_MOVABLE:'当前状态不能取消，请刷新申请，先结束在途审批或核对原取消待办。',
  PREVIEW_EXPIRED:'预览已到期，请重新预览。',PREVIEW_ALREADY_CONSUMED:'预览已经使用，请刷新并核对原申请。',
  PREVIEW_MISMATCH:'预览依据有变化，请重新预览。',APPROVAL_AUTHORITY_CHANGED:'审批依据已变化，请刷新后重新预览。',
  DATE_UNKNOWN:'交期约束未知，请联系计划负责人核实要求日期。',
  TECHNICAL_BASIS_BLOCKED:'技术依据已阻断，请联系技术负责人解除阻断。',
  TECHNICAL_BASIS_MISSING:'缺少物料技术依据，请联系技术负责人补齐。',
  SOURCE_UNPROVEN:'份额证据不完整，请联系来源负责人。',SOURCE_RETURN_UNCONFIRMED:'请等待原来源负责人确认返还。',
  CANCELLATION_REQUIRES_PO_DISPOSITION:'已经转单，请联系采购订单负责人办理处置。',
  CANCEL_EVIDENCE_UNAVAILABLE:'尚未登记取消。请等待采购订单执行方、后台处理方及来源占用方核实，原申请可以继续办理。',
  CANCEL_ALREADY_RESOLVED:'取消待办已办结，请刷新核对实际结果。',
  AWAITING_SOURCE_AND_PO_FENCE:'请等采购执行、后台和来源方共同确认，或在尚未释放、返还时撤回待办。',
  TECHNICAL_RETRY:'本次已回滚，可以按原编号重试。',QUANTITY_NOT_EXACT:'单位换算不能精确到八位小数，请调整拆分数量。',
  INTENT_PAYLOAD_CONFLICT:'该编号已用于不同内容，请核对原命令，勿改写重试。',
  IDEMPOTENCY_CONFLICT:'该编号与登记内容冲突，请按原编号核对。',IDEMPOTENCY_KEY_INVALID:'命令编号不匹配，请刷新后核对原稿。',
  LEGACY_EVIDENCE_INSUFFICIENT:'旧申请缺少来源份额，请联系来源负责人补齐登记。',
  SOURCE_VERSION_CONFLICT:'份额版本或状态已变化，请刷新来源账。',SOURCE_ALLOCATION_IDENTITY_CONFLICT:'来源已登记，请查对应申请。',
  MANUAL_SOURCE_AUTHORITY_UNRESOLVED:'人工来源与当前授权不符，请重新选择物料依据。',
  PR_SHARE_SUPERSEDED:'申请已拆分或合并，请改用新申请。',PR_APPROVAL_REQUIRED:'请先核实本版审批已应用。',
  NOT_CONFIGURED:'当前办理服务尚未配置，请联系采购管理员。',NUMBER_RANGE_EXHAUSTED:'申请编号已用尽，请联系单号管理员扩充号段。',
  OWNER_PROTOCOL_NOT_READY:'来源服务尚未就绪，请联系来源负责人核实登记。',OWNER_CONTEXT_CHANGED:'来源环境已变化，请刷新并核对登记。',
  ORIGINAL_UNAVAILABLE:'暂时无法查到完整原件，请保留编号并联系采购负责人。',REVISION_UNAVAILABLE:'修订原件暂不可用，请刷新或联系采购负责人。',
  AUTHORITY_FENCE_UNAVAILABLE:'暂时无法核实授权，请稍后查回原编号。',REAUTH_REQUIRED:'身份已过期，请重新登录后核对原申请。',
  OWNER_PARTICIPANT_UNPROVEN:'未能核实来源事务，请联系来源负责人核对原件后重试。',
  PLAN_HEADER_AUTHORITY_UNRESOLVED:'计划申请的抬头缺少授权依据，请联系计划负责人。',
  PEGGING_QUANTITY_MISMATCH:'计划来源分配量与申请不一致，请联系计划负责人核实分配。',
  OPERATIONS_OUTCOME_UNKNOWN:'结果未明，请按原编号核对。',
}
const fields:Record<string,string>={
  legalEntityKey:'法人',siteKey:'基地',requesterRef:'申请人',departmentRef:'部门',requestDate:'申请日期',remarks:'备注',
  itemKey:'物料',uomCode:'单位',quantity:'数量',purpose:'用途',technicalBasis:'技术依据',requiredDate:'交期',
  requiredDateConstraint:'交期约束',estimate:'估价',suggestedSupplierRef:'建议供应商',grantRef:'来源份额',
}
const owners:Record<string,string>={sourceHeads:'来源申请',targetHeads:'目标申请',lines:'来源行'}
export type Problem={code?:string;status?:number;errors?:{field:string}[];holders?:{grantId:string;state:string;claimId?:string;heldBy?:string}[]}
export function details(data:Problem){
  const result:string[]=[]
  if(Array.isArray(data.errors)) for(const issue of data.errors){
    if(typeof issue?.field!=='string' || !issue.field) continue
    const path=issue.field
    const match=/^(sourceHeads|targetHeads|lines)\[(\d+)\]/.exec(path)
    const field=fields[path.split('.').at(-1)!]
    const prefix=match?owners[match[1]!]+' '+(Number(match[2])+1)+' · ':''
    result.push(field?prefix+field+'（'+path+'）':path)
  }
  if(Array.isArray(data.holders)) for(const row of data.holders){
    if(!uuid(row?.grantId)) continue
    const state=row.state==='PROTECTED'?'占用中':row.state==='BLOCKED'?'已阻断':'去向未明'
    result.push('份额 '+row.grantId+' · '+state+(uuid(row.claimId)?' · 占用编号 '+row.claimId:'')+
      (uuid(row.heldBy)?' · 占用人 '+row.heldBy:''))
  }
  return result
}
