import type { RepPending, RepRef, RepBatch, RepSourceDemand } from './replenishPlanning'

const own = (x: any, field: string) => !!x && typeof x === 'object' && Object.hasOwn(x, field)
const text = (x: any, field: string) => own(x, field) && typeof x[field] === 'string' && x[field].trim().length > 0
const fields = ['owner', 'id', 'version', 'digestDomain', 'codecVersion', 'digest'] as const
const id = (s: string) => /^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i.test(s)
  ? s.replaceAll('-', '').toLowerCase() : s
const reference = (r: any) => fields.every(f => text(r, f)) && /^[a-f0-9]{64}$/.test(r.digest)
export function same(a: RepRef, b: RepRef) {
  return reference(a) && reference(b) && fields.every(f => f === 'id' ? id(a.id) === id(b.id) : a[f] === b[f])
}
function original(r: any, kind: string) {
  return reference(r) && r.owner === 'Main.Wms.Replenish.v1' && r.digestDomain === 'REP/' + kind
    && r.codecVersion === '1' && r.version === '1'
}
const array = (a: any): a is any[] => Array.isArray(a) && a.length > 0 && a.length <= 200
function sameList(a: any[], b: any[], match: (left: any, right: any) => boolean) {
  return array(a) && array(b) && a.length === b.length && a.every((item, i) => match(item, b[i]))
}
function sameInput(kind: string, a: any, b: any) {
  if (!a || !b || ![a,b].every(x => own(x,'command') && text(x.command,'commandKey') &&
    own(x.command,'expectedRevision') && x.command.expectedRevision === null && text(x.command,'reason')) ||
    a.command.commandKey !== b.command.commandKey || a.command.reason !== b.command.reason) return false
  if (kind === 'suggest') return same(a.scope?.siteRef,b.scope?.siteRef) && same(a.scope?.warehouseRef,b.scope?.warehouseRef) &&
    sameList(a.ruleRefs,b.ruleRefs,same) && sameList(a.targetLocationRefs,b.targetLocationRefs,same)
  return kind === 'batch' && original(a.suggestionRef,'suggestion') && same(a.suggestionRef,b.suggestionRef) &&
    text(a,'selectionDigest') && /^[a-f0-9]{64}$/.test(a.selectionDigest) && a.selectionDigest === b.selectionDigest &&
    sameList(a.selectedPlans,b.selectedPlans,(x,y) => text(x,'lineKey') && text(y,'lineKey') && x.lineKey === y.lineKey &&
      original(x.allocationPlanRef,'allocation-plan') && same(x.allocationPlanRef,y.allocationPlanRef))
}

function amount(q: any, unit: RepRef) {
  if (!text(q,'value') || !same(q.uomRef,unit) || !/^(0|[1-9]\d{0,12})(\.\d{1,8})?$/.test(q.value)) return -1n
  const [whole, part = ''] = q.value.split('.')
  return BigInt(whole + part.padEnd(8,'0'))
}

function batchMatches(input: any, result: any) {
  if (result.registration !== 'COMMITTED' || result.dispatchSummary !== 'NOT_REQUESTED' ||
    !array(result.items) || result.items.length !== input.selectedPlans.length) return false
  const orders = new Set<string>()
  return input.selectedPlans.every((plan: any) => {
    const rows = result.items.filter((i: any) => i?.lineKey === plan.lineKey && same(i.allocationPlanRef, plan.allocationPlanRef))
    if (rows.length !== 1) return false
    const row = rows[0], unit = row.totalQuantity?.uomRef
    if (!['EXISTING','CREATED'].includes(row.outcome) || !array(row.splits) || !reference(unit)) return false
    const keys = new Set<string>()
    let sum = 0n
    for (const split of row.splits) {
      if (!text(split,'splitKey') || keys.has(split.splitKey) || split.outcome !== row.outcome ||
        !original(split.orderRef,'order') || orders.has(id(split.orderRef.id))) return false
      keys.add(split.splitKey); orders.add(id(split.orderRef.id))
      const value = amount(split.quantity,unit)
      if (value <= 0n) return false
      sum += value
    }
    return sum === amount(row.totalQuantity,unit)
  })
}

function suggestionMatches(input: any, result: any) {
  if (!original(result.cutRef,'cut') || !array(result.rows) ||
    !['COMPLETE','PARTIAL','UNKNOWN'].includes(result.coverage)) return false
  const seen = new Set<string>()
  for (const r of result.rows) {
    if (!text(r,'lineKey') || seen.has(r.lineKey) || !input.ruleRefs.some((x: RepRef) => same(x,r.ruleRef)) ||
      !input.targetLocationRefs.some((x: RepRef) => same(x,r.targetLocationRef)) ||
      ![r.productRef,r.technicalRef,r.ownerRef,r.baseUomRef].every(reference) ||
      !['COMPLETE','UNKNOWN'].includes(r.coverage) || !array(r.reasons) || !Array.isArray(r.sources)) return false
    seen.add(r.lineKey)
    for (const field of ['onHand','openIncoming','effectivePosition','needed','proposed']) {
      const q = r[field]
      if (q === null && r.coverage === 'UNKNOWN') continue
      if (!text(q,'value') || !/^(0|[1-9]\d{0,29})(\.\d{1,8})?$/.test(q.value) || !same(q.uomRef,r.baseUomRef)) return false
    }
    if (r.allocationPlanRef !== null && (!original(r.allocationPlanRef,'allocation-plan') || r.coverage !== 'COMPLETE' ||
      !r.reasons.includes('READY') || !array(r.sources) || amount(r.proposed,r.baseUomRef) <= 0n)) return false
    let sum = 0n
    for (const source of r.sources) {
      if (!reference(source?.sourceLocationRef) || !array(source.spans) || amount(source.quantity,r.baseUomRef) <= 0n ||
        !source.spans.every((s: any) => reference(s?.rootRef) && text(s,'from') && text(s,'to'))) return false
      sum += amount(source.quantity,r.baseUomRef)
    }
    if (r.allocationPlanRef && sum !== amount(r.proposed,r.baseUomRef)) return false
  }
  return input.targetLocationRefs.every((target: RepRef) => result.rows.some((r: any) => same(r.targetLocationRef,target)))
}

export function matchesDecision(p: RepPending, result: any) {
  const proof = result?.decision
  if (!text(proof,'commandKey') || proof.action !== p.kind || !sameInput(p.kind,p.body,proof.input) ||
    proof.commandKey !== p.body.command.commandKey || !original(result.ref,p.kind === 'suggest' ? 'suggestion' : 'batch') ||
    !same(proof.resultRef,result.ref)) return false
  return p.kind === 'suggest' ? suggestionMatches(p.body,result) : batchMatches(p.body,result)
}

export function matchesDemand(batch: RepBatch, order: RepRef, value: RepSourceDemand) {
  if (!original(value?.ref,'source-demand') || !original(value.intentRef,'active-intent') ||
    !original(value.cutRef,'cut') || !same(value.orderRef,order) || !text(value,'splitKey') ||
    !text(value,'demandSlotKey') || value.state !== 'REGISTERED_COUNTED' || value.canDispatch !== false ||
    ![value.from,value.to,value.ruleRef,value.quantity?.uomRef].every(r => reference(r) && r.owner === 'MASTER') ||
    ![value.productRef,value.technicalRef,value.ownerRef].every(reference) ||
    !array(value.spans) || !value.spans.every(s => reference(s?.rootRef) && s.rootRef.owner === 'WMS-STOCK-01' &&
      s.rootRef.digestDomain === 'STOCK/ROOT' && s.rootRef.codecVersion === '1' && s.rootRef.version === '1' &&
      text(s,'from') && text(s,'to'))) return false
  return batch.items.some(item => same(item.allocationPlanRef,value.planRef) && item.splits.some(split =>
    same(split.orderRef,order) && split.splitKey === value.splitKey && same(split.quantity.uomRef,value.quantity?.uomRef) &&
    amount(split.quantity,split.quantity.uomRef) > 0n && amount(split.quantity,split.quantity.uomRef) === amount(value.quantity,split.quantity.uomRef)))
}

const rejected = new Map<string,string>([
  ['ACTION_FORBIDDEN','当前没有补货操作权限，请重新核对权限。'],
  ['AUTHORITY_CHANGED','当前权限已变化，请重新读取补货规则。'],
  ['REP_RULE_STALE','规则版本已变化，请重新读取补货规则。'],
  ['REP_RULE_NOT_CURRENT','规则已失效，请重新读取补货规则。'],
  ['REP_SOURCE_CHANGED','来源库存或限制已变化，请重新计算建议。'],
  ['REP_DEMAND_CHANGED','目标未到量或缺额已变化，请重新计算建议。'],
  ['REP_COMPLETE_CUT_REQUIRED','库存或未到量缺少完整证明，请更新资料后再计算。'],
  ['REP_BASIS_STALE','规则依据已失效，请重新读取补货规则。'],
  ['REP_STOCK_SOURCE_UNAVAILABLE','当前缺少库存用途证明，请补齐资料后再计算。'],
  ['REP_SOURCE_OVERLAP','所选计划占用了相同来源，请调整选择。'],
  ['REP_LOCATION_FORBIDDEN','库位不可用，请重新核对来源和目标。'],
  ['REP_RULE_TARGET_MISMATCH','规则与拣选位不匹配，请重新选择。'],
  ['REP_RULE_AMBIGUOUS','同一目标匹配了多条规则，请调整选择。'],
  ['REP_DIMENSION_MISMATCH','来源与规则的货主、单位或技术条件不符，请重新选择。'],
  ['REP_BASIS_INCOMPLETE','规则依据不完整，请更新后重新计算。'],
  ['REP_ALLOCATION_SPLIT_LIMIT','拆分数量过多，请缩小范围。'],
  ['REP_CAPACITY_PRECISION_INVALID','容量换算精度不足，请检查换算规则。'],
  ['REP_SELECTION_INVALID','请选择一至二百条有效建议。'],
  ['REP_SELECTION_DUPLICATED','请选择不同的建议。'],
  ['REP_PLAN_NOT_SELECTED','计划已不匹配，请重新计算建议。'],
  ['REP_REFERENCE_STALE','所选版本已失效，请重新计算建议。'],
  ['REP_SELECTION_DIGEST_INVALID','所选分配与摘要不符，请重新计算。'],
  ['REP_OBSERVATION_UNAVAILABLE','当前没有完整的补货观察，请更新后再计算。'],
])
export function planningFailure(e: any) {
  const response = e?.response, error = response?.data
  if (Number.isFinite(error?.code) && response.status === error.code && text(error,'message')) {
    if (error.code === 503 && error.message === 'TECHNICAL_RETRY')
      return { state: 'ROLLBACK', message: '本次事务已回滚，可以原样重试或修改选择。' } as const
    if (error.code === 409 && error.message === 'REP_COMMAND_CONFLICT')
      return { state: 'CONFLICT', message: '此键已有不同的原请求，请核对原操作。' } as const
    const reason = rejected.get(error.message)
    if (reason) return { state:'REJECTED', message:reason } as const
  }
  return { state:'UNKNOWN', message:'尚未确认提交结果，请查询原操作。' } as const
}
