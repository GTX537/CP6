import { shallowRef } from 'vue'
import { AUTH_EVENT, identityStamp } from './identity'
import { rfqRevisions, type RfqReceipt } from '@/api/pur/rfqRevisions'

const storage = 'cp6-pur-rfq-commands-v1'
export function rfqId(value: unknown): string | undefined {
  if (typeof value !== 'string') return
  const spelling = value.replace(/^\{(.*)\}$/, '$1').replace(/^\((.*)\)$/, '$1')
  if (!/^(?:[0-9a-f]{32}|[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})$/i.test(spelling)) return
  const digits = spelling.replaceAll('-', '').toLowerCase()
  if (!/^[0-9a-f]{32}$/.test(digits) || /^0+$/.test(digits)) return
  return [digits.slice(0,8), digits.slice(8,12), digits.slice(12,16), digits.slice(16,20), digits.slice(20)].join('-')
}
export interface RfqEdit {
  action: string; method: 'POST' | 'PATCH'; path: string; raw: string; kind: string
  effects: string[]; existingId?: string
}
export interface RfqPending extends RfqEdit {
  stamp: string; key: string; fenceKey?: string; state: 'UNKNOWN' | 'ROLLED_BACK'
}
export const rfqPending = shallowRef<RfqPending[]>([])
let owner = ''
function replace(rows: RfqPending[]) {
  if (rows.length) sessionStorage.setItem(storage, JSON.stringify({stamp:owner,rows}))
  else sessionStorage.removeItem(storage)
  rfqPending.value = rows
}
export function syncRfqIdentity() {
  const stamp = identityStamp()
  if (owner !== stamp) {
    owner = stamp
    rfqPending.value = []
    let previous
    try { previous = JSON.parse(sessionStorage.getItem(storage) || 'null') } catch { /* 本标签原记录无法解析。 */ }
    if (previous?.stamp === stamp && Array.isArray(previous.rows))
      rfqPending.value = previous.rows.filter((r: RfqPending) => r?.stamp === stamp && typeof r.key === 'string' && rfqId(r.key) === r.key &&
        typeof r.raw === 'string' && ['POST','PATCH'].includes(r.method) && typeof r.path==='string')
    else sessionStorage.removeItem(storage)
  }
  return stamp
}
if (typeof window !== 'undefined') {
  window.addEventListener(AUTH_EVENT, syncRfqIdentity)
  window.addEventListener('storage', syncRfqIdentity)
}
function current(p: RfqPending) {
  return syncRfqIdentity() === p.stamp && rfqPending.value.find(r => r.key === p.key && r.raw === p.raw && r.path === p.path)
}
export function invalidateRfqDraft() {
  syncRfqIdentity()
  replace(rfqPending.value.filter(r => r.state !== 'ROLLED_BACK'))
}
export function rfqFailure(error: unknown) {
  const response = (error as { response?: {status?: number; data?: {code?: string}} })?.response
  return {status:response?.status, code:response?.data?.code || (error instanceof Error ? error.message : 'RFQ_OUTCOME_UNKNOWN')}
}
const busy = new Set<string>()
export const rfqGroupReceiptOutcomes: Readonly<Record<string, RfqReceipt['outcome']>> = {
  GROUP_INTENT_RECORDED: 'ACCEPTED',
  ORIGINAL_RESULT_RETURNED: 'SUCCEEDED',
}

function matchesReceipt(p:RfqPending,r:RfqReceipt) {
  const commandId = rfqId(r?.commandId)
  if (!commandId || commandId !== p.key || typeof r.effect !== 'string' || !r.effect || !r.outcome) return false
  if (r.outcome === 'CANCELLED_NO_EFFECT') {
    const fenceKey = rfqId(r.fenceCommandId)
    return canFenceRfq(p) && r.effect === 'LOCAL_COMMAND_FENCED' && !!fenceKey &&
      (p.fenceKey === undefined || fenceKey === p.fenceKey) && r.resource === null
  }
  const resourceId = rfqId(r.resource?.id)
  if (!resourceId || !r.resource?.kind || r.resource.kind !== p.kind ||
      (p.existingId !== undefined && rfqId(p.existingId) !== resourceId)) return false
  if (r.outcome==='REJECTED') return r.errorCode==='RFQ_APPROVAL_REJECTED' &&
    ((p.action==='issue' && r.effect==='ISSUE_REJECTED') || (p.action==='approval.submit' && r.effect==='DECISION_REJECTED') ||
     (p.action==='price.publish' && r.effect==='PRICE_REJECTED'))
  if (p.action === 'conversion.submit') {
    // 会话里已有的原命令也按当前组回执合同核验。
    const group = /^groups\/([^/]+)\/submit$/.exec(p.path)?.[1]
    return rfqId(group) === resourceId && Object.hasOwn(rfqGroupReceiptOutcomes, r.effect) &&
      rfqGroupReceiptOutcomes[r.effect] === r.outcome
  }
  return r.outcome === 'SUCCEEDED' && Array.isArray(p.effects) && p.effects.includes(r.effect)
}
async function perform(p: RfqPending, original: boolean) {
  if (!current(p) || busy.has(p.key)) return
  busy.add(p.key)
  try {
    const result = await (original ? rfqRevisions.original(p.key) : rfqRevisions.send(p.method,p.path,p.key,p.raw))
    if (!current(p)) return
    if (!matchesReceipt(p,result)) throw new Error('RFQ_RECEIPT_MISMATCH')
    replace(rfqPending.value.filter(r => r.key !== p.key))
    return result
  } catch (error) {
    if (!current(p)) return
    const {status,code} = rfqFailure(error)
    const rejected=(error as {response?:{data?:RfqReceipt}})?.response?.data
    if (rejected?.outcome==='REJECTED') {
      if (!matchesReceipt(p,rejected)) throw new Error('RFQ_RECEIPT_MISMATCH')
      replace(rfqPending.value.filter(r=>r.key!==p.key))
      return rejected
    }
    if (!original && (code === 'TECHNICAL_RETRY' || [400,401,404,412,422].includes(status ?? 0) ||
        status === 409 && code !== 'RFQ_COMMAND_CONTENT_CONFLICT')) {
      replace(rfqPending.value.map(r => r.key === p.key ? {...r,state:'ROLLED_BACK'} : r))
    }
    throw error
  } finally { busy.delete(p.key) }
}
export async function submitRfq(edit: RfqEdit) {
  const stamp = syncRfqIdentity()
  const saved = rfqPending.value.find(r => r.action === edit.action && r.path === edit.path && r.raw === edit.raw)
  if (rfqPending.value.some(r => r.state === 'UNKNOWN')) throw new Error('RFQ_RESOLVE_ORIGINAL')
  if (saved) {
    const again: RfqPending = {...saved,state:'UNKNOWN'}
    replace(rfqPending.value.map(r => r.key === again.key ? again : r))
    return perform(again,false)
  }
  const pending: RfqPending = {...edit, key:crypto.randomUUID(), stamp, state:'UNKNOWN'}
  replace([...rfqPending.value.filter(r=>r.state !== 'ROLLED_BACK'),pending])
  return perform(pending,false)
}
export const recoverRfq = (p: RfqPending) => perform(p,true)
export function canFenceRfq(p:RfqPending) {
  return p.state==='UNKNOWN' && !p.path.startsWith('groups/') && !/^rfqs\/[^/]+\//.test(p.path)
}
export async function fenceRfq(p:RfqPending) {
  if(!current(p) || !canFenceRfq(p) || busy.has(p.key)) return
  const saved={...p,fenceKey:p.fenceKey??crypto.randomUUID()}
  replace(rfqPending.value.map(r=>r.key===p.key?saved:r))
  busy.add(p.key)
  try {
    const originalPath='/api/pur/rfq/v1/'+p.path
    const bytes=new TextEncoder().encode(p.method+'\n'+originalPath+'\n'+p.raw)
    const hash=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)),x=>x.toString(16).padStart(2,'0')).join('')
    if(!current(saved)) return
    const reply=await rfqRevisions.send('POST','commands/'+p.key+'/fence-unobserved',saved.fenceKey,
      JSON.stringify({originalMethod:p.method,originalPath,originalRequestHash:hash}))
    if(!current(saved)) return
    if(reply.outcome!=='CANCELLED_NO_EFFECT' || !matchesReceipt(saved,reply)) throw new Error('RFQ_RECEIPT_MISMATCH')
    replace(rfqPending.value.filter(r=>r.key!==p.key))
    return reply
  } finally {busy.delete(p.key)}
}
export const retryRfq = (p: RfqPending) => {
  if (!current(p) || p.state !== 'ROLLED_BACK') return Promise.resolve(undefined)
  return submitRfq(p)
}
