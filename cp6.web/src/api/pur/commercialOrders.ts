import http from '../http'

export const poActions = {
  work: { segment: 'orders', route: 'fulfilment', kind: 'FULFILMENT_WORK', capability: 'work.read', effects: ['PO_WORK_RECORDED'] },
  create: { segment: 'groups', route: 'create-order', kind: 'ORDER', capability: 'create.execute', effects: ['PO_CREATED','ORIGINAL_RESULT_RETURNED'] },
  createAuthorized: { segment: 'preparations', route: 'create-order', kind: 'ORDER', capability: 'create.execute', effects: ['PO_CREATED','ORIGINAL_RESULT_RETURNED'] },
  prepare: { segment:'preparations',route:'',kind:'PREPARATION',capability:'create.prepare',effects:['PREPARATION_CREATED'] },
  editPreparation: { segment:'preparations',route:'',kind:'PREPARATION',capability:'create.prepare',effects:['PREPARATION_SAVED'] },
  validatePreparation: { segment:'preparations',route:'validate',kind:'PREPARATION',capability:'create.prepare',effects:['PREPARATION_VALIDATED'] },
  approval: { segment: 'orders', route: 'approvals', kind: 'APPROVAL', capability: 'approval.submit', effects: ['APPROVAL_RECORDED'] },
  release: { segment: 'orders', route: 'release', kind: 'REVISION', capability: 'release', effects: ['PO_RELEASED'] },
  acknowledge: { segment: 'orders', route: 'acknowledgements', kind: 'ACKNOWLEDGEMENT', capability: 'confirmation.record', effects: ['SUPPLIER_RESPONSE_RECORDED'] },
  confirm: { segment: 'orders', route: 'confirmations', kind: 'CONFIRMATION', capability: 'confirmation.apply', effects: ['CONFIRMATION_APPLIED','CONFIRMATION_BLOCKED'] },
} as const
export type PoAction = keyof typeof poActions
export function poActionPath(action:PoAction,target:string,revision?:string) {
  if(action==='prepare') return 'preparations'
  if(action==='editPreparation') return 'preparations/'+target
  if(action==='approval') return 'approvals'
  if(action==='release') {
    if(!revision) throw new Error('PO_INVALID_INPUT')
    return 'orders/'+target+'/revisions/'+revision+'/release'
  }
  const item=poActions[action]
  return [item.segment,target,item.route].join('/')
}
export interface CommercialOptions { capabilities: string[]; canWriteCommercial: boolean; actorKey?:string; sites?:{siteKey:string}[] }
export interface CommercialPreparation {id:string;version:string;state:string;validatedSnapshotHash:string|null;input:Record<string,unknown>}
export interface PoCommercialView {
  id: string; poNo: string; version: string; revisionVersion: string; initialRevisionId: string; contentHash: string
  state: string; confirmation: string; supplier: string; currency: string
  content: { lines: { id: string; itemKey: string; quantity: string; uomCode: string; goodsAmount: string
    appliedTiers: {unitPrice:string; appliedQty:string}[]; schedules:{id:string;quantity:string}[] }[]
    rates: {selectionId:string;rate:string}[]
    taxSnapshots?: {manifestRowId:string;rate:string;goodsAmount:string;versionRef:{id:string;version:string}}[] }
  events: {id:string;kind:string;version:string;ordinal:number;data:Record<string,unknown>}[]
  responseHeads: {scheduleId:string;headId:string;headRevision:string;state:string;acknowledgementId:string|null;
    response:{response:string;responseRef:{owner:string;id:string;version:string}}|null}[]
  supplierCommitmentChanged: string[]
}
export interface WorkItem {
  portionId:string; scheduleId:string; uomCode:string; initial:string; effective:string; received:string
  inTransit:string; disposed:string; overExecution?:string; available:string|null; state:string
}
export interface WorkRecord {
  workId:string; version:string; kind:string; phase:string; outcome:string; sourceState:string
  applicationId:string|null; successorRevisionId:string|null; reasonCode:string|null
}
export interface WorkView {
  orderId:string; revisionId:string; releaseId:string; version:string; actions:string[]
  items:WorkItem[]; works:WorkRecord[]
  paths:{receiptId:string; state:string; stockOperation:string|null; aliases:unknown[]}[]
}
const root = '/pur/po/v1/'
export const commercialOrders = {
  fulfilment: (id:string) => http.get<unknown,WorkView>(root+'orders/'+id+'/fulfilment'),
  options: () => http.get<unknown,CommercialOptions>(root+'options'),
  order: (id:string) => http.get<unknown,PoCommercialView>(root+'orders/'+id),
  preparation: (id:string) => http.get<unknown,CommercialPreparation>(root+'preparations/'+id),
  original: (key:string) => http.get<unknown,unknown>(root+'commands/'+key),
  send: (path:string,key:string,raw:string,method='POST') => http.request<unknown,unknown>({
    method, url:root+path, data:raw, transformRequest:[value=>value],
    headers:{'Content-Type':'application/json; charset=utf-8','Idempotency-Key':key},
  }),
}
