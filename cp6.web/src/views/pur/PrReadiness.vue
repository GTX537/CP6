<template>
  <section v-if="readable" class="readiness" :aria-label="t('申请修订与份额')" :aria-busy="loading">
    <header>
      <div>
        <h3>{{ t('采购申请') }} {{ report?.prNo }}
          <span v-if="report">{{ t('第') }} {{ report.businessRevision }} {{ t('版') }}</span>
        </h3>
        <p v-if="report">{{ report.legalEntityKey }} · {{ report.siteKey }} · {{ report.requestDate }} ·
          {{ t(report.sourceKind === 'PLAN' ? '计划来源' : report.sourceKind === 'RESTRUCTURE' ? '拆合来源' : '人工来源') }}</p>
      </div>
      <button type="button" data-test="refresh-readiness" :disabled="loading" @click="load">
        {{ t(loading ? '正在核对' : '刷新申请') }}
      </button>
    </header>
    <p v-if="error" role="alert">{{ t(error) }}</p>
    <template v-if="report">
      <p class="state">{{ t('单据状态') }} · {{ label(report.documentState) }}
        <span>{{ t('审批状态') }} · {{ label(report.approval) }}</span>
      </p>
      <p v-if="report.documentState==='SUPERSEDED_BY_MERGE'" class="notice">{{ t('已合并，请从来源账打开新申请。') }}</p>
      <div v-else class="notice" role="status">
        <strong>{{ t(report.documentState==='CANCEL_PENDING' ? '撤销中，请核对取消待办。' :
          report.documentState==='APPROVED' && report.approval==='APPLIED' ? '当前版本已批准，请核对可用份额和商业依据。' : report.canSubmit ? '可校验送审' : '尚不能送审') }}</strong>
        <ul><li v-for="code in report.blockers.filter(x=>report?.approval!=='APPLIED' || !['DOCUMENT_NOT_DRAFT','APPROVAL_NOT_READY'].includes(x))"
          :key="code">{{ reason(code) }}</li></ul>
        <p v-for="code in report.warnings" :key="code">{{ warning(code) }}</p>
      </div>
      <PrMovement v-if="report.rowVersion" :pr-id="report.prId" :revision="report.businessRevision"
        :row-version="report.rowVersion" :state="report.documentState" :cancel-work="report.cancelWork"
        :linked="report.approval==='STALE' || report.sourceKind==='RESTRUCTURE' || report.documentState==='SUPERSEDED_BY_MERGE'" />
      <PrDecision :pr-id="report.prId" :revision="report.businessRevision" :row-version="report.rowVersion" />
      <PrConversion v-if="report.rowVersion" :pr-id="report.prId" :revision="report.businessRevision"
        :row-version="report.rowVersion" :site="report.siteKey" :lines="report.lines"
        :approved="report.documentState==='APPROVED' && report.approval==='APPLIED'" />
      <PrRevision :pr-id="report.prId" :revision="report.businessRevision" :row-version="report.rowVersion"
        :issues="report.lines.flatMap(l => l.blockers.map(code => ({ prLineId:l.prLineId, code })))" />
      <div class="scroll">
        <table>
          <caption>{{ t('本版申请份额') }}</caption>
          <thead>
            <tr>
              <th>{{ t('行 / 物料') }}</th><th>{{ t('单位') }}</th>
              <th class="number">{{ t('申请数量') }}</th><th class="number">{{ t('已占用') }}</th>
              <th class="number">{{ t('已转单') }}</th><th class="number">{{ t('剩余') }}</th>
            </tr>
          </thead>
          <tbody v-for="line in report.lines" :key="line.prLineId">
            <tr>
              <th scope="row">{{ line.lineNo }} · {{ line.itemKey }}</th><td>{{ line.uomCode }}</td>
              <td class="number">{{ line.quantity }}</td><td class="number">{{ line.protected ?? t('未知') }}</td>
              <td class="number">{{ line.executed ?? t('未知') }}</td>
              <td class="number"><strong>{{ line.remaining ?? t('未知') }}</strong></td>
            </tr>
            <tr>
              <td colspan="6" class="detail">
                <div>{{ t('交期') }} · {{ label(line.requiredDateConstraint) }} {{ line.requiredDate }}
                  <span>{{ t('技术依据') }} · {{ label(line.technicalResult) }}</span>
                  <span v-if="line.suggestedSupplierId">{{ t('建议供应商') }} · {{ line.suggestedSupplierId }}</span>
                </div>
                <details v-if="line.sources.length">
                  <summary>{{ t('查看') }} {{ line.sources.length }} {{ t('份来源') }}</summary>
                  <ul>
                    <li v-for="s in line.sources" :key="s.grantId">
                      {{ s.rootOwner }} · {{ s.sourceId }} / {{ s.sourceLineId }} · {{ t('来源根') }} {{ s.rootKey }}
                      · {{ t('代次') }} {{ s.generation }} · {{ s.quantity }} {{ line.uomCode }} · {{ label(s.state) }}
                    </li>
                  </ul>
                </details>
                <ul v-if="report.documentState!=='SUPERSEDED_BY_MERGE'" class="issues"><li v-for="code in line.blockers" :key="code">{{ reason(code) }}</li></ul>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <h4>{{ t('申请估价') }}</h4>
      <p>{{ t('估价不是成交价。按币种和计价单位分列，未提供汇总依据，不合计。') }}</p>
      <div class="estimates">
        <section v-for="[unit, items] in estimates" :key="unit">
          <strong>{{ unit }}</strong>
          <p v-for="item in items" :key="item.prLineId">
            {{ item.lineNo }} · {{ item.itemKey }}　{{ item.estimateAmount }}
            <span v-if="item.estimateReason">{{ reason(item.estimateReason) }}</span>
          </p>
        </section>
      </div>
      <p class="as-of">{{ t('核对时间') }} {{ report.asOf }} · {{ t('剩余仅指空闲份额，不代表已获准采购。') }}</p>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onActivated, onBeforeUnmount, onDeactivated, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import http from '@/api/http'
import PrRevision from './PrRevision.vue'
import PrDecision from './PrDecision.vue'
import PrMovement from './PrMovement.vue'
import PrConversion from './PrConversion.vue'
import { reviewReasons } from './prRevision'
import { validWork, type CancelWork } from './prMovement'

interface Source {
  grantId: string; rootOwner: string; rootKey: string; generation: string; sourceId: string
  sourceLineId: string; quantity: string; state: string
}
interface Line {
  prLineId: string; lineNo: number; itemKey: string; quantity: string; uomCode: string
  requiredDate: string | null; requiredDateConstraint: string; technicalResult: string; suggestedSupplierId: string | null
  protected: string | null; executed: string | null; remaining: string | null; sources: Source[]
  estimateAmount: string | null; currencyCode: string | null; priceUom: string | null; estimateReason: string | null
  blockers: string[]
}
interface Report {
  cancelWork?:CancelWork|null; warnings?:string[]
  prId: string; prNo: string; businessRevision: string; documentState: string; approval: string; sourceKind: 'PLAN' | 'MANUAL' | 'RESTRUCTURE'
  legalEntityKey: string; siteKey: string; requestDate: string; rowVersion?: string; canSubmit: boolean; blockers: string[]; lines: Line[]; asOf: string
}

const props = defineProps<{ prId: string }>()
const { t } = useI18n()
const perm = usePermissionStore()
const readable = computed(() => perm.loaded && perm.has('pur-pr:query'))
const loading = ref(false)
const error = ref('')
const report = ref<Report | null>(null)
const estimates = computed(() => {
  const groups = new Map<string, Line[]>()
  for (const line of report.value?.lines ?? []) {
    const unit = line.currencyCode ? line.currencyCode + ' / ' + line.priceUom : t('无可用估价')
    if (!groups.has(unit)) groups.set(unit, [])
    groups.get(unit)!.push(line)
  }
  return groups
})

const labels: Record<string, string> = {
  FREE: '空闲', PROTECTED: '占用中', EXECUTED: '已转单', RETURNED: '已返还', BLOCKED: '已阻断',
  UNKNOWN: '未知', NONE: '无要求', HARD: '硬约束', REQUESTED: '期望日期', APPLICABLE: '适用',
  NOT_APPLICABLE_WITH_BASIS: '有依据不适用', DRAFT: '草稿', SUBMITTED: '已提交', APPROVED: '已批准',
  REJECTED: '已驳回', CANCEL_PENDING: '撤销中', PARTIALLY_EXECUTED: '部分执行', CANCELLED: '已撤销',
  SUPERSEDED_BY_MERGE: '已合并', CLOSED: '已关闭', NOT_SUBMITTED: '未送审', APPROVED_NOT_APPLIED: '批准待应用',
  APPLIED: '已应用', WITHDRAWN: '已撤回', STALE: '旧版审批已失效', GAP: '缺少前序决定',
  WITHDRAW_PENDING:'撤回中', CONFLICT: '决定冲突', UNVERIFIED_LEGACY: '旧审批未经核实',
}
const reasons: Record<string, string> = {
  ...reviewReasons,
  APPROVAL_SOURCE_MISSING: '审批来源尚未接入，无法核实获批版本及本版送审资格。',
  REVISION_CHANGED: '修订已变更，请按当前版本重新核对。',
  DOCUMENT_NOT_DRAFT: '当前单据状态不允许送审。', APPROVAL_NOT_READY: '请先核对当前审批进度。',
  TECHNICAL_BASIS_BLOCKED: '技术依据已阻断，请联系技术负责人。', TECHNICAL_BASIS_MISSING: '缺少技术依据，请补齐本物料和用途的依据。',
  DATE_UNKNOWN: '交期约束未知，请联系计划负责人核实要求日期。', SUPPLY_BASIS_MISSING: '缺少供应依据，请核实供应来源。',
  SUPPLY_BASIS_UNVERIFIED: '建议供应商尚无已核实的供应依据。',
  SHARE_INCONSISTENT: '份额记录不一致，数量未知，请核对来源分配。', SHARE_UNKNOWN: '份额去向未知，请核对原转换结果。',
  SHARE_RETURNED: '含已返还的份额。', SHARE_BLOCKED: '含已阻断的份额。', SHARE_IN_USE: '含已占用或已转单的份额。',
  ESTIMATE_UOM_MISMATCH: '计价单位与申请单位不同，未换算。', PLAN_ESTIMATE_NOT_PROVIDED: '计划未提供估价。',
  ESTIMATE_NOT_APPLICABLE: '估价不适用。',
}
function label(code: string) { return t(labels[code] ?? '未知') }
function reason(code: string) {
  if(code==='DATE_UNKNOWN' && report.value?.sourceKind==='MANUAL') return t('交期约束未知，请联系申请人核实要求日期。')
  return t(reasons[code] ?? '依据未知，请核实原件。')
}
function warning(code:string){
  if(code==='ESTIMATE_STALE') return t('估价已更新，已批准采购可继续。重新送审前请选择现行估价。')
  if(code==='SUPPLIER_STALE') return t('建议供应商选项已更新，已批准采购可继续。重新送审前请核实建议。')
  return code==='SOURCING_REQUIRED'?t('请在采购前核实供应来源。'):reason(code)
}
function uuid(value: unknown) {
  if (typeof value !== 'string') return ''
  const id = value.toLowerCase()
  return /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/.test(id) && !/^0{8}-(?:0{4}-){3}0{12}$/.test(id) ? id : ''
}
function present(value: unknown) { return typeof value === 'string' && value.trim().length > 0 }
function quantity(value: unknown) { return typeof value === 'string' && /^\d{1,13}\.\d{8}$/.test(value) }
function valid(result: Report, id: string) {
  if (!result || uuid(result.prId) !== id || !present(result.prNo) || !/^[1-9]\d*$/.test(result.businessRevision)
    || result.cancelWork!=null && (result.documentState!=='CANCEL_PENDING' || !validWork(result.cancelWork))
    || result.warnings!=null && (!Array.isArray(result.warnings) || !result.warnings.every(present))
    || typeof result.canSubmit !== 'boolean' || !['PLAN', 'MANUAL', 'RESTRUCTURE'].includes(result.sourceKind)
    || !Array.isArray(result.blockers) || result.canSubmit !== !result.blockers.length || !result.blockers.every(present)
    || !Array.isArray(result.lines) || !result.lines.length) return false
  const ids = new Set<string>()
  return result.lines.every(l => {
    const key = uuid(l?.prLineId)
    if (!key || ids.has(key) || !Number.isSafeInteger(l.lineNo) || l.lineNo < 1 || !present(l.itemKey)
      || !present(l.uomCode) || !quantity(l.quantity) || !Array.isArray(l.blockers) || !l.blockers.every(present)
      || !Array.isArray(l.sources) || !l.sources.every(s => uuid(s?.grantId) && quantity(s.quantity) && present(s.sourceId))) return false
    ids.add(key)
    const buckets = [l.protected, l.executed, l.remaining]
    if (!buckets.every(v => v === null) && !buckets.every(quantity)) return false
    return l.estimateAmount === null ? !l.currencyCode && !l.priceUom && present(l.estimateReason)
      : typeof l.estimateAmount === 'string' && /^\d{1,15}(\.\d{1,4})?$/.test(l.estimateAmount)
        && /^[A-Z]{3,8}$/.test(l.currencyCode ?? '') && present(l.priceUom)
  })
}

let generation = 0
let active = true
function clear() {
  generation++
  report.value = null
  error.value = ''
  loading.value = false
}
async function load() {
  const id = uuid(props.prId)
  const expectedRevision = report.value?.businessRevision
  clear()
  if (!active || !readable.value) return
  if (!id) { error.value = '申请标识无效，请重新打开申请。'; return }
  const n = generation
  const stamp = identityStamp()
  const current = () => active && generation === n && readable.value && id === uuid(props.prId) && stamp === identityStamp()
  loading.value = true
  try {
    const options = { handleErrorLocally: true, params: { view: 'readiness', expectedRevision } }
    const result = await http.get<unknown, Report>('/pur/pr/v1/requests/' + id, options)
    if (!current()) return
    if (valid(result, id)) report.value = result
    else error.value = '申请内容不完整或与当前单据不符，请刷新重查。'
  } catch (e) {
    if (!current()) return
    const status = (e as { response?: { status?: number } } | null)?.response?.status
    error.value = status === 404 ? '当前范围内未找到申请，请核对权限或单号。' : '暂时无法读取申请，请刷新重查。'
  } finally {
    if (current()) loading.value = false
  }
}
let loadedStamp = ''
function changed() { loadedStamp = identityStamp(); clear(); void load() }
function loginChanged() { if (loadedStamp !== identityStamp() || !readable.value) changed() }
watch([() => props.prId, readable, () => perm.has('pur-pr:source.read')], changed, { immediate: true })
onMounted(() => {
  window.addEventListener(AUTH_EVENT, loginChanged)
  window.addEventListener('cp6-workspace-authority-changed', changed)
})
onDeactivated(() => { active = false; clear() })
onActivated(() => { if (!active) { active = true; changed() } })
onBeforeUnmount(() => {
  active = false
  clear()
  window.removeEventListener(AUTH_EVENT, loginChanged)
  window.removeEventListener('cp6-workspace-authority-changed', changed)
})
</script>

<style scoped>
.readiness { padding: 18px; margin-bottom: 16px; border: 1px solid #dce2ea; border-radius: 6px; background: #fff; color: #303133; font-size: 14px; }
header, .estimates, .issues { display: flex; align-items: baseline; flex-wrap: wrap; gap: 4px 24px; }
header { justify-content: space-between; }
h3, h4, p { margin: 0; }
h3 span { color: #1667ac; }
span { margin-left: 12px; }
p, .detail { color: #526073; line-height: 1.7; }
button { color: #1667ac; border: 1px solid #b4cce6; border-radius: 4px; padding: 6px 12px; background: white; }
button:not(:disabled), summary { cursor: pointer; }
.notice { padding: 10px 14px; margin: 12px 0; background: #fff6e6; border-left: 3px solid #d28a17; color: #784900; }
ul { margin: 2px 0; padding-left: 18px; }
.scroll { overflow-x: auto; }
table { width: 100%; border-collapse: collapse; text-align: left; }
caption, h4 { font-size: 15px; font-weight: 600; text-align: left; padding: 8px 0; }
td, th { padding: 8px 10px; border-bottom: 1px solid #e5e9ef; }
thead, .estimates section { background: #f4f7fb; }
.number { font-variant-numeric: tabular-nums; text-align: right; white-space: nowrap; }
.detail { font-size: 13px; overflow-wrap: anywhere; }
summary { color: #1667ac; }
.issues { color: #84500a; }
.estimates { margin: 8px 0; gap: 8px; align-items: stretch; }
.estimates section { padding: 8px 12px; flex: 1 1 220px; overflow-wrap: anywhere; }
.as-of { font-size: 12px; }
</style>
