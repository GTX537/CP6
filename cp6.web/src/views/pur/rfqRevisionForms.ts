import type { RfqDetail, RfqOptions } from '@/api/pur/rfqRevisions'
import { rfqGroupReceiptOutcomes, type RfqEdit } from '@/auth/rfqRecovery'

export const rfqKinds: Record<string, [string,string]> = {
  RFQ_REVISION:['询价修订','rfq-revisions'], QUOTE_VERSION:['供应报价','quote-versions'],
  COMPARISON:['比价记录','comparisons'], SELECTION:['采购选择','decisions'],
  BASIS:['采购依据','bases'], PRICE_DRAFT:['供应价格来源','prices'], GROUP_CLAIM:['来源保护','groups'],
}
export interface RfqForm {
  label: string; access: string; kind: string; effects: string[]; path: string; method: RfqEdit['method']
  data: Record<string,unknown>; existingId?: string
}
export const fieldNames: Record<string,string> = {
  purpose:'询价用途',siteKey:'采购站点',buyerKey:'采购员',title:'询价标题',replyDeadline:'回复截止时间（含时区）',
  notes:'备注',lines:'明细行',suppliers:'受邀供应商与收件人',attachmentRefs:'附件原件',reason:'业务原因',
  rfqRevisionId:'询价修订',supplierKey:'供应商',supplierQuoteNo:'供应商报价单号',replacementVoucherRef:'替代凭据',
  receivedAt:'收件时间（含时区）',channel:'收件渠道',evidenceRefs:'报价凭据',expectedVersion:'当前版本',
  newEvidenceRefs:'后继报价凭据',respondsToRevisionId:'对应询价修订',effectiveAt:'生效时间（含时区）',
  replacement:'替代范围',approvalIntentId:'审批意图',predecessorRevisionId:'前驱修订',expectedRfqVersion:'前驱版本',
  evaluationAt:'比价时点（含时区）',comparisonCurrency:'比较币种',amountPolicyRef:'金额政策原件',
  mode:'比价用途',predecessorDecisionId:'前驱选择',comparisonId:'比价记录',allocations:'选定报价及来源份额',
  expectedBindings:'来源范围与前驱版本',subject:'审批对象',policyRef:'审批政策',replacementIntentId:'替代审批意图',
  expectedDecisionVersion:'采购选择版本',allocationId:'选定行',allocationIds:'依据行',decisionId:'采购选择',
  expectedDecisionApplicationRef:'已应用选择原件',adapterContractRef:'订单适配合同',expectedContentHash:'冻结内容摘要',
  basisId:'采购依据',expectedBasisVersion:'依据版本',expectedManifestHash:'组清单摘要',
  quoteLineIds:'撤回报价行',supplierEvidenceRef:'供应商撤回凭据',supersedePriceVersionIds:'被替代的价格版本',
  scopeManifestRef:'价格替代范围原件',siteKeys:'适用站点',
}
const reference = {owner:'',id:'',version:''}
type Row = Record<string,unknown>
const asRows = (v: unknown): Row[] => Array.isArray(v) ? v : []
export function rfqForms(options: RfqOptions, doc?: RfqDetail): RfqForm[] {
  const forms: RfqForm[] = []
  function add(label:string,access:string,kind:string,effect:string | string[],path:string,data:Row, method:RfqEdit['method']='POST',same=false) {
    const inquiry = ['create','draft.edit','revision.create','issue'].includes(access)
    if (!options.capabilities.includes('pur-rfq:'+access) || !(inquiry ? options.canWriteInquiry : options.canWriteCommercial)) return
    forms.push({label,access,kind,effects:typeof effect === 'string' ? [effect] : effect,path,data,method,existingId:same ? doc?.id : undefined})
  }
  const now = new Date().toISOString()
  if (!doc) {
    add('新建询价','create','RFQ_REVISION','RFQ_DRAFT_CREATED','rfqs',{purpose:'MARKET',siteKey:options.sites[0]?.siteKey ?? '',
      buyerKey:options.actorKey,title:'',replyDeadline:null,notes:null,lines:[],suppliers:[],attachmentRefs:[]})
    return forms
  }
  const d=doc.data, id=doc.id, version=doc.version, has=(state:string)=>doc.states.some(x=>x.state===state)
  if (doc.kind==='RFQ_REVISION') {
    if (!has('ISSUED')) {
      add('保存询价草稿','draft.edit',doc.kind,'RFQ_DRAFT_SAVED','rfq-revisions/'+id,
        {expectedVersion:version,title:d.title,replyDeadline:d.replyDeadline,notes:d.notes,lines:d.lines,suppliers:d.suppliers,attachmentRefs:d.attachmentRefs},'PATCH',true)
      add('发行询价','issue',doc.kind,'RFQ_REVISION_ISSUED','rfq-revisions/'+id+'/issue',
        {expectedVersion:version,effectiveAt:now,replacement:null,approvalIntentId:null},'POST',true)
    }
    add('建立后继修订','revision.create',doc.kind,'RFQ_REVISION_CREATED','rfqs/'+doc.rfqId+'/revisions',
      {predecessorRevisionId:id,expectedRfqVersion:version,reason:''})
    if (has('ISSUED')) {
      add('录入供应报价','quote.edit','QUOTE_VERSION','QUOTE_DRAFT_CREATED','rfqs/'+doc.rfqId+'/quotes',
        {rfqRevisionId:id,supplierKey:asRows(d.suppliers)[0]?.supplierKey ?? '',supplierQuoteNo:'',replacementVoucherRef:null,
          receivedAt:now,channel:'EMAIL',evidenceRefs:[],lines:asRows(d.lines).map(l=>({quoteLineId:null,rfqLineId:l.lineId,
          bid:'NOT_PROVIDED',offeredQty:null,terms:null,offeredTechnicalBasis:null,deviationText:null})),notes:null})
      add('保存比价记录','compare','COMPARISON','COMPARISON_SAVED','comparisons',{rfqRevisionId:id,mode:d.purpose,evaluationAt:now,
        comparisonCurrency:'',amountPolicyRef:reference,lines:asRows(d.lines).map(l=>({rfqLineId:l.lineId,evaluationQty:l.requestedQty,
        evaluationUom:l.requestUom,quoteVersionIds:[]}))})
    }
  }
  if (doc.kind==='QUOTE_VERSION') {
    if (!has('RECORDED')) {
      add('保存报价草稿','quote.edit',doc.kind,'QUOTE_DRAFT_SAVED','quote-versions/'+id,
        {expectedVersion:version,supplierQuoteNo:d.supplierQuoteNo,replacementVoucherRef:d.replacementVoucherRef,
        evidenceRefs:d.evidenceRefs,lines:d.lines,notes:d.notes},'PATCH',true)
      add('收录供应报价','quote.record',doc.kind,'QUOTE_RECORDED','quote-versions/'+id+'/record',{expectedVersion:version},'POST',true)
    } else {
      add('建立报价后继','quote.edit',doc.kind,'QUOTE_SUCCESSOR_CREATED','quote-versions/'+id+'/successors',
        {expectedVersion:version,reason:'',newEvidenceRefs:[],respondsToRevisionId:d.rfqRevisionId})
      add('登记供应商撤回','quote.withdraw',doc.kind,'QUOTE_WITHDRAWAL_RECORDED','quote-versions/'+id+'/withdraw',
        {expectedVersion:version,reason:'',effectiveAt:now,quoteLineIds:[],supplierEvidenceRef:reference},'POST',true)
    }
  }
  if (doc.kind==='COMPARISON') {
    const candidates = asRows(d.candidates).filter(c=>c.comparable)
    add('建立采购选择','decision.edit','SELECTION','DECISION_DRAFT_CREATED','decisions',{predecessorDecisionId:null,comparisonId:id,
      purpose:'PROCUREMENT_SELECTION',allocations:candidates.map(c=>({allocationId:null,rfqLineId:c.rfqLineId,quoteVersionId:c.quoteVersionId,
      quoteLineId:c.quoteLineId,supplierKey:c.supplierKey,qty:'',uomCode:'',sourceShareGrantRefs:[]})),reason:'',expectedBindings:[],replacement:null})
  }
  if (doc.kind==='SELECTION') {
    const ids=asRows(d.allocations).map(r=>r.allocationId)
    if (!has('APPLIED')) add('应用采购选择','approval.submit',doc.kind,'DECISION_APPLIED','approval-intents',
      {subject:{kind:'DECISION',id,expectedVersion:version},policyRef:reference,replacementIntentId:null,reason:''},'POST',true)
    else {
      add('建立供应价格来源','price.edit','PRICE_DRAFT','PRICE_DRAFT_CREATED','prices/from-decisions/'+id,{expectedDecisionVersion:version,allocationId:ids[0]??'',reason:''})
      add('准备采购依据','basis.prepare','BASIS','BASIS_DRAFT_CREATED','bases',{decisionId:id,expectedDecisionVersion:version,allocationIds:ids,reason:''})
    }
  }
  if(doc.kind==='PRICE_DRAFT') {
    if(doc.states.length===0) add('发布供应价格','price.publish',doc.kind,'PRICE_PUBLISHED','prices/'+id+'/publish',
      {expectedVersion:version,approvalIntentId:null,supersedePriceVersionIds:[],scopeManifestRef:null},'POST',true)
    if(has('PUBLISHED')) {
      add('建立价格后继','price.edit',doc.kind,'PRICE_SUCCESSOR_CREATED','prices/'+id+'/successors',{expectedVersion:version,reason:''})
      if(!has('STOPPED')) add('停止供应价格','price.stop',doc.kind,'PRICE_FUTURE_USE_STOPPED','prices/'+id+'/stop',
        {expectedVersion:version,reason:'',effectiveAt:now,siteKeys:[doc.siteKey]},'POST',true)
    }
  }
  if (doc.kind==='BASIS') {
    const frozen=doc.states.find(s=>s.state==='FROZEN')?.data
    if (!frozen) add('冻结采购依据','basis.freeze',doc.kind,'BASIS_CONTENT_FROZEN','bases/'+id+'/freeze',
      {expectedVersion:version,expectedDecisionApplicationRef:{owner:'RFQ',id:d.decisionId,version:''},adapterContractRef:reference},'POST',true)
    else if (!has('RELEASED')) add('发布冻结依据','basis.release',doc.kind,'BASIS_RELEASED','bases/'+id+'/release',
      {expectedVersion:version,expectedContentHash:frozen.contentHash},'POST',true)
    else for (const group of asRows((frozen.basis as Row)?.groups)) {
      add('提交采购组 '+String(group.groupId),'conversion.submit','GROUP_CLAIM',Object.keys(rfqGroupReceiptOutcomes),'groups/'+String(group.groupId)+'/submit',
        {basisId:id,expectedVersion:group.version,expectedBasisVersion:version,expectedManifestHash:group.manifestHash})
    }
  }
  return forms
}
