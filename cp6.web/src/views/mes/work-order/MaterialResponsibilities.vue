<template>
  <section v-if="allowed" class="material-view" aria-label="材料责任">
    <h3>材料责任</h3>
    <button type="button" :disabled="busy" @click="load">{{ busy ? '正在读取…' : '读取当前材料责任' }}</button>
    <p v-if="message" role="status">{{ message }}</p>
    <article v-for="row in rows" :key="row.binding.materialObligationId">
      <header>
        <strong>材料 {{ row.binding.itemRef.id }}</strong>
        <span>{{ labels[row.knowledge] }}</span>
      </header>
      <p>工序 {{ row.binding.operationId }} · 用途 {{ purposes[row.binding.purpose] }}</p>
      <p class="cut">本次观察切点 <code>{{ row.observationRef.ref.id }}</code> · 材料版本 {{ row.materialRevision }}</p>
      <dl>
        <div v-for="[name, amount, source] in amounts(row)" :key="name">
          <dt>{{ name }}</dt>
          <dd>{{ amount?.value ?? '未知' }}</dd>
          <dd class="source">{{ source }}</dd>
        </div>
      </dl>
      <p>单位 {{ row.binding.unitRef.id }}（版本 {{ row.binding.unitRef.version }}）</p>
      <p>预留可能包含线边数量，两者不能相加。已抵扣的份额仍受保护。</p>
      <section v-if="row.knowledge !== 'KNOWN'" class="missing">
        <strong>当前依据不完整，不能用于正式计划。</strong>
        <p>以下未知范围以本次观察切点为准。</p>
        <div v-for="scope in row.missingScopes" :key="scope.scopeId">
          {{ scope.scopeId }} · 版本 {{ scope.scopeVersion }}
          <ul>
            <li v-for="range in scope.ranges" :key="JSON.stringify(range)">
              {{ range.portionId }} [{{ range.from }}, {{ range.to }})
            </li>
          </ul>
        </div>
        <strong>缺失项与待核实事项</strong>
        <ul><li v-for="item in row.missingItems" :key="item">{{ item }}</li></ul>
      </section>
      <details>
        <summary>切点来源与保护（{{ row.protections.length }} 项保护，{{ row.pending.length }} 项可核实未决）</summary>
        <p>义务 {{ row.binding.materialObligationId }} · 材料行 {{ row.binding.materialLineId }}</p>
        <p>承接回执 {{ row.application.receiptId }} · 转移版本 {{ row.application.transition.ref.version }}</p>
        <p>工单快照 {{ row.binding.snapshotId }} · 摘要 {{ row.binding.snapshotDigest }}</p>
        <ol>
          <li v-for="(proof, index) in row.asKnownCut" :key="materialCutSources[index]">
            <strong>{{ materialCutSources[index] }}</strong> · {{ proof.ref.owner }} · {{ proof.ref.id }} · 版本 {{ proof.ref.version }}
            <div>摘要 <code>{{ proof.digest }}</code></div>
          </li>
        </ol>
        <ul>
          <li v-for="proof in row.protections" :key="proof.digest">{{ proof.ref.owner }} · {{ proof.ref.id }} · 版本 {{ proof.ref.version }}</li>
          <li v-for="pending in row.pending" :key="pending.actionId">未决 {{ pending.nativeKind }} · {{ pending.actionId }}</li>
        </ul>
      </details>
    </article>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { WorkOrderIntakeReceipt } from '@/api/mes/workOrderIntake'
import { matchesMaterial, materialCutSources, readMaterials, type MaterialRow } from '@/api/mes/materialResponsibilities'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { engineeringAuthorityEvent } from '@/auth/engineeringSourcePermissions'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { sameWorkOrderId, digestValue } from '@/auth/workOrderIntakeRecovery'
import { usePermissionStore } from '@/stores/permission'

const props = defineProps<{ intake: WorkOrderIntakeReceipt }>()
const permission = usePermissionStore()
const allowed = computed(() => permission.loaded && permission.has('mes-work-order:query') && permission.has('mes-work-order:material.read'))
const rows = ref<MaterialRow[]>([])
const busy = ref(false)
const message = ref('')
const labels = { KNOWN: '已核实', UNKNOWN: '未知', PARTIAL: '部分已知' }
const purposes: Record<string, string> = { ENGINEERING: '工程', TRIAL: '试制', PILOT: '试产', PRODUCTION: '量产' }
const { t } = useI18n({ useScope: 'local', fallbackLocale: 'zh-CN', messages: {
  'zh-CN': { material: {
    hidden: '未找到当前有权读取的材料责任，请核对工单与权限。',
    unavailable: '当前无法取得完整来源，请稍后重新读取。',
    mismatch: '返回的责任与当前工单快照不一致，请重新读取。',
  } },
} })
function amounts(row: MaterialRow) {
  return [['工单计划', row.planned, '工单快照'], ['当前预留', row.reserved, '库存占用'],
    ['线边未耗', row.lineSide, '材料与库存事实'], ['确认净耗', row.consumed, '材料与库存事实'],
    ['已退回', row.returned, '材料与库存事实'], ['转入', row.transition.transferred, '责任转移'],
    ['原处保留', row.transition.retained, '责任转移'], ['转移未决', row.transition.pending, '责任转移'],
    ['谱系净剩余', row.net, '计划谱系与材料抵扣']] as const
}
let sequence = 0
function reset() {
  sequence++
  rows.value = []
  message.value = ''
  busy.value = false
}
async function load() {
  const previous = new Map(rows.value.map(row => [row.binding.materialObligationId.toLowerCase(), row.observationRef.ref.id]))
  reset()
  const { workOrderId, snapshotId, snapshotDigest } = props.intake
  if (!allowed.value || !authenticationCanRead() || !sameWorkOrderId(workOrderId, workOrderId)
    || !sameWorkOrderId(snapshotId, snapshotId) || !digestValue(snapshotDigest)) return
  const stamp = identityStamp()
  const serial = sequence
  const current = () => serial === sequence && allowed.value && authenticationCanRead() && stamp === identityStamp()
    && sameWorkOrderId(workOrderId, props.intake.workOrderId) && sameWorkOrderId(snapshotId, props.intake.snapshotId)
    && snapshotDigest === props.intake.snapshotDigest
  busy.value = true
  try {
    const result = await readMaterials(workOrderId.toLowerCase(), snapshotId.toLowerCase())
    if (!current()) return
    if (!Array.isArray(result) || !result.length || !result.every(row => matchesMaterial(props.intake, row))
      || new Set(result.map(row => row.binding.materialObligationId.toLowerCase())).size !== result.length) {
      message.value = t('material.mismatch')
      return
    }
    if (previous.size) {
      const unchanged = previous.size === result.length
        && result.every(row => previous.get(row.binding.materialObligationId.toLowerCase()) === row.observationRef.ref.id)
      message.value = unchanged ? '已重新读取，观察切点未变。' : '已重新读取，观察切点已更新。'
    }
    rows.value = result
  } catch (err) {
    if (!current()) return
    const status = (err as { response?: { status?: number } })?.response?.status
    message.value = t(status === 404 || status === 403 ? 'material.hidden' : 'material.unavailable')
  } finally {
    if (current()) busy.value = false
  }
}
watch([() => props.intake, allowed], reset, { deep: true, flush: 'sync' })
onMounted(() => {
  window.addEventListener(AUTH_EVENT, reset)
  window.addEventListener(engineeringAuthorityEvent, reset)
})
onBeforeUnmount(() => {
  reset()
  window.removeEventListener(AUTH_EVENT, reset)
  window.removeEventListener(engineeringAuthorityEvent, reset)
})
</script>

<style scoped>
.material-view { margin-block: 1rem; overflow-wrap: anywhere; }
article { margin-top: 1rem; padding: 1rem; border: 1px solid var(--el-border-color); border-radius: 6px; }
header { display: flex; flex-wrap: wrap; justify-content: space-between; gap: .5rem; }
dl { display: grid; grid-template-columns: repeat(auto-fit, minmax(9rem, 1fr)); gap: 1rem; }
dt, p { color: var(--el-text-color-secondary); font-size: .875rem; }
dd { margin: .25rem 0 0; font-variant-numeric: tabular-nums; font-weight: 600; }
summary { cursor: pointer; }
.cut, .source, details { font-size: .875rem; }
.source { font-weight: 400; color: var(--el-text-color-secondary); }
.missing { margin-block: .75rem; padding: .75rem; border-inline-start: 3px solid var(--el-color-warning, #b7791f); }
li + li { margin-top: .5rem; }
</style>
