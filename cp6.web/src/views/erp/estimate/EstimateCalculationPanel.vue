<template>
  <section class="calculation">
    <h2>{{ t('估算计算') }}</h2>
    <dl v-if="!run">
      <dt>{{ t('工程来源') }}</dt><dd>{{ t(engineering[head.engineeringReadiness] ?? '待核实') }}</dd>
      <dt>{{ t('计算准备度') }}</dt><dd>{{ t(head.calculationReadiness === 'INCOMPLETE' ? '资料待补齐' : '可核验当前来源') }}</dd>
      <dt>{{ t('报价准备度') }}</dt><dd>{{ t('待报价 Owner 核实') }}</dd>
    </dl>
    <p v-if="head.incompleteReasons.length">{{ t('草稿还需补齐') }} · {{ head.incompleteReasons.map(issue).join('、') }}</p>
    <form v-if="canEdit" @submit.prevent="submit(false)">
      <label v-if="!intent">
        {{ t('本次计算说明') }}
        <input v-model.trim="reason" maxlength="1000" />
      </label>
      <el-button native-type="submit" :loading="busy" :disabled="!!head.incompleteReasons.length || (!intent && !reason)">
        {{ t(intent ? '按原命令重试' : '计算保存的草稿') }}
      </el-button>
    </form>
    <el-button v-if="intent" :disabled="busy" @click="submit(true)">{{ t('查询原计算结果') }}</el-button>
    <p v-if="message" :role="run ? 'status' : 'alert'">{{ t(message) }}</p>
    <template v-if="run">
      <dl>
        <dt>{{ t('已保存的计算') }}</dt><dd>{{ run.reference.runNo }} · {{ run.result.currency }}</dd>
        <dt>{{ t('计算依据') }}</dt><dd>{{ t(run.result.basisQuality === 'HAS_ASSUMPTIONS' ? '含显式假设' : '已核验来源') }}</dd>
        <dt>{{ t('成本范围') }}</dt><dd>{{ t(run.result.costScope === 'HAS_EXCLUSIONS' ? '有明确排除项' : '按声明范围计费') }}</dd>
        <dt>{{ t('工程来源') }}</dt><dd>{{ t(engineering[run.result.engineeringReadiness] ?? '待核实') }}</dd>
        <dt>{{ t('报价准备度') }}</dt><dd>{{ t('待报价 Owner 核实') }}</dd>
      </dl>
      <ul v-if="run.result.exclusions.length">
        <li v-for="item in run.result.exclusions" :key="item.id">{{ item.label }} · {{ item.reason }}</li>
      </ul>
      <ul v-if="run.result.assumptions.length">
        <li v-for="item in run.result.assumptions" :key="item.binding.bindingId">
          {{ t(item.kind === 'RATE_ASSUMPTION' ? '费率假设' : '因子假设') }} {{ item.value }} · {{ item.reason }}
        </li>
      </ul>
      <details v-for="tier in run.result.tiers" :key="tier.slot" open>
        <summary>{{ tier.quantity }} {{ run.result.outputUnit }} · {{ t('总成本') }} {{ tier.totalCost }} {{ run.result.currency }}</summary>
        <p>{{ t('单位成本') }} {{ tier.unitCost }}
          <template v-if="tier.proposedAmount !== null">
            · {{ t('提议单价') }} {{ tier.proposedPrice }} · {{ t('提议金额') }} {{ tier.proposedAmount }}
            <template v-if="tier.markupPercent !== null"> · {{ t('成本加成') }} {{ tier.markupPercent }}%</template>
            · {{ t('毛利率') }} {{ tier.grossMarginPercent === null ? t('不可定义') : tier.grossMarginPercent + '%' }}
          </template>
          <template v-else> · {{ t('仅测算成本') }}</template>
          <template v-if="tier.area !== null"> · {{ t('纸材面积') }} {{ tier.area }} M2</template>
        </p>
        <div class="calculation-table">
          <table>
            <thead>
              <tr><th scope="col">{{ t('成本项') }}</th><th scope="col">{{ t('用量') }}</th>
                <th scope="col">{{ t('费率') }}</th><th scope="col">{{ t('成本') }}</th></tr>
            </thead>
            <tbody>
              <tr v-for="line in tier.lines" :key="line.lineId">
                <th scope="row">{{ line.label }} <small>{{ t(usageOrigins[line.usageOrigin] ?? '用量来源') }}</small></th>
                <td>{{ line.usageQuantity }} {{ line.measureUnit }} <small v-if="line.usageReason">{{ line.usageReason }}</small></td>
                <td>{{ line.rateAmount }} <small v-if="line.zeroReason">{{ line.zeroReason }}</small></td>
                <td>{{ line.cost }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </details>
    </template>
    <EstimateVersionPanel :head="head" :can-edit="canEdit" :run="run" />
  </section>
</template>

<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import EstimateVersionPanel from './EstimateVersionPanel.vue'
import { isAxiosError } from 'axios'
import http from '@/api/http'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import {
  matchesCalculationIntent, matchesCalculationReceipt, matchesCalculationRun, normalizeEstimateTag,
  type CalculationHead, type CalculationIntent, type CalculationRun,
} from './estimateCalculationRecovery'

const props = defineProps<{ head: CalculationHead; canEdit: boolean }>()
const { t } = useI18n()
const intent = ref<CalculationIntent>()
const run = ref<CalculationRun>()
const reason = ref('')
const message = ref('')
const busy = ref(false)
let request: AbortController | undefined
let stamp = identityStamp()
let attemptStorageKey: string | undefined

const usageOrigins: Record<string, string> = {
  OWNER_PROJECTION: '原件归一用量', MANUAL_INPUT: '人工声明用量', PAPER_DIMENSIONAL: '纸材尺寸换算',
}
const engineering: Record<string, string> = {
  SOURCE_PROVEN: '工程来源已核实', NOT_REQUIRED_FOR_ESTIMATE: '本次测算无需工程来源',
}
const errors: Record<string, string> = {
  INPUT_INCOMPLETE: '草稿还需补齐',
  EST_DRAFT_STALE: '草稿已有新修订，请刷新',
  EST_SOURCE_STALE: '有来源已经变化，请重新取得绑定',
  FORMULA_POLICY_MISMATCH: '计算规则已有变化，请刷新',
  RATE_SELECTOR_STALE: '费率的适用材料或精度已变化，请重新取得绑定',
  PAPER_PRICE_COVERAGE_UNPROVEN: '需要重新取得纸材覆盖证明',
  OWNER_PARTICIPANT_UNPROVEN: '当前无法核实完整来源',
  TECHNICAL_RETRY: '本次计算已回滚，可以按原命令重试',
  COMMIT_UNKNOWN: '计算结果尚未确认，请查询原命令',
  EST_PRICE_PRECISION_UNSUPPORTED: '用量精度超出单位政策',
  USAGE_MODEL_UNSUPPORTED: '需要原件 Owner 提供毛用量归一证明',
  EST_MANUAL_TIER_PRICE_REQUIRED: '请为各有效数量档填写提议单价和理由',
  EST_ZERO_REASON_INVALID: '零价需要明确政策依据',
  AMOUNT_OVERFLOW: '金额超出允许精度',
}
const gaps: Record<string, string> = {
  RATE_REQUIRED: '费率', PRODUCT_TYPE_REQUIRED: '产品类型', CURRENCY_REQUIRED: '币种',
  OUTPUT_UNIT_REQUIRED: '输出单位', QUANTITY_REQUIRED: '数量档', COST_LINE_REQUIRED: '成本行',
  MATERIAL_SCOPE_REQUIRED: '材料范围', MATERIAL_COST_LINE_REQUIRED: '材料成本行',
  PROCESS_COST_LINE_REQUIRED: '工序成本行', MATERIAL_POSITION_REQUIRED: '材料位置',
  PAPER_PRIMARY_MATERIAL_REQUIRED: '主纸材料', GROSS_USAGE_REQUIRED: '毛用量',
  PAPER_DIMENSIONS_OR_FACTOR_REQUIRED: '纸材尺寸或损耗因子', SOURCE_REACQUISITION_REQUIRED: '重新核实来源',
  ROUTING_REACQUISITION_REQUIRED: '重新核实工序', RATE_REACQUISITION_REQUIRED: '重新核实费率',
  FACTOR_REACQUISITION_REQUIRED: '重新核实损耗因子',
}

function issue(gap: string) { return t(gaps[gap] ?? '其他来源或成本资料') }
function recoverySlot(head: CalculationHead) { return `cp6.estimate.calculation:${head.estimateId}:${head.draftRevision}` }

function reset() {
  request?.abort()
  request = undefined
  busy.value = false
  message.value = ''
  reason.value = ''
  run.value = undefined
  intent.value = undefined
  const currentStamp = identityStamp()
  if (stamp !== currentStamp && attemptStorageKey) {
    try {
      const saved = sessionStorage.getItem(attemptStorageKey)
      if (saved && JSON.parse(saved)?.identityStamp === stamp) sessionStorage.removeItem(attemptStorageKey)
    } catch { /* 无法读取浏览器记录时不恢复原命令。 */ }
  }
  stamp = currentStamp
  attemptStorageKey = recoverySlot(props.head)
  try {
    const saved = sessionStorage.getItem(attemptStorageKey)
    if (!saved) return
    const parsed: unknown = JSON.parse(saved)
    if (matchesCalculationIntent(parsed, props.head, stamp)) intent.value = parsed
    else sessionStorage.removeItem(attemptStorageKey)
  } catch { message.value = '无法读取计算恢复记录' }
}

async function submit(recover: boolean) {
  if (busy.value || !authenticationCanRead() || stamp !== identityStamp() || !attemptStorageKey ||
      (!recover && !props.canEdit)) return
  const slot = attemptStorageKey
  const head = props.head
  if (!intent.value) {
    if (recover || !reason.value || head.incompleteReasons.length) return
    const next: CalculationIntent = {
      identityStamp: stamp, commandKey: crypto.randomUUID(), estimateId: head.estimateId, etag: head.etag,
      body: { expectedDraftRevision: head.draftRevision, expectedInputDigest: head.inputDigest,
        formulaVersion: head.model.formulaVersion, expectedFormulaDigest: head.model.formulaDigest, reason: reason.value },
    }
    try { sessionStorage.setItem(slot, JSON.stringify(next)) }
    catch { message.value = '无法保存原命令，计算尚未提交'; return }
    intent.value = next
  }
  const submitted = intent.value
  if (!matchesCalculationIntent(submitted, head, stamp)) return
  const active = new AbortController()
  request = active
  const applies = () => request === active && authenticationCanRead() &&
    matchesCalculationIntent(submitted, props.head, identityStamp())
  busy.value = true
  message.value = ''
  try {
    const path = `/main/v2/estimates/${submitted.estimateId}/calculations`
    let receipt: unknown
    let data: unknown
    if (recover) {
      const original = await http.get<unknown, { code: number; data?: unknown }>(
        `/main/v2/estimates/commands/${submitted.commandKey}`, { signal: active.signal })
      if (!applies()) return
      const prior = normalizeEstimateTag(original?.data)
      if (original?.code === 0 && matchesCalculationReceipt(prior, submitted)) {
        receipt = prior
        const result = await http.get<unknown, { code: number; data?: unknown }>(
          `${path}/${prior.reference.runId}`, { signal: active.signal })
        if (result?.code === 0) data = result.data
      }
    } else {
      const response = await http.post<unknown, { code: number; data?: unknown; receipt?: unknown }>(
        path, submitted.body, { headers: { 'Idempotency-Key': submitted.commandKey, 'If-Match': submitted.etag }, signal: active.signal })
      if (response?.code === 0) { receipt = normalizeEstimateTag(response.receipt); data = response.data }
    }
    if (!applies()) return
    if (!matchesCalculationReceipt(receipt, submitted) || !matchesCalculationRun(data, receipt)) {
      message.value = '计算回执不完整，请用原命令查询'
      return
    }
    run.value = data
    clearOriginal()
  } catch (error) {
    if (!applies()) return
    const response = isAxiosError(error) ? error.response : undefined
    const code: unknown = response?.data?.message
    if (!recover && response && [400, 412, 422, 428].includes(response.status)) {
      clearOriginal()
      message.value = typeof code === 'string' ? errors[code] ?? '计算未写入，请检查草稿' : '计算未写入，请检查草稿'
    } else {
      message.value = typeof code === 'string' ? errors[code] ?? '计算结果尚未确认，请查询原命令' : '计算结果尚未确认，请查询原命令'
    }
  } finally {
    if (applies()) { busy.value = false; request = undefined }
  }

  function clearOriginal() {
    try {
      const saved = sessionStorage.getItem(slot)
      if (saved === JSON.stringify(submitted)) sessionStorage.removeItem(slot)
    } catch { /* 保留的原命令仍可安全查询。 */ }
    intent.value = undefined
  }
}

watch(() => props.head, reset, { immediate: true, flush: 'sync' })
onMounted(() => window.addEventListener(AUTH_EVENT, reset))
onBeforeUnmount(() => {
  window.removeEventListener(AUTH_EVENT, reset)
  request?.abort()
  request = undefined
})
</script>

<style scoped>
.calculation { display: grid; gap: 12px; }
h2, p, dl, ul { margin: 0; }
form, label { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
input { padding: 6px 8px; color: var(--el-text-color-primary); background: var(--el-bg-color); border: 1px solid var(--el-border-color); }
dl { display: grid; grid-template-columns: max-content auto; gap: 6px 12px; }
dd { margin: 0; }
details { padding: 10px; border: 1px solid var(--el-border-color); border-radius: 4px; }
summary { cursor: pointer; font-weight: 600; }
.calculation-table { overflow: auto; }
table { width: 100%; border-collapse: collapse; text-align: left; }
th, td { padding: 6px; border-bottom: 1px solid var(--el-border-color-lighter); }
small { display: block; font-weight: 400; }
[role='alert'] { color: var(--el-color-danger); }
</style>
