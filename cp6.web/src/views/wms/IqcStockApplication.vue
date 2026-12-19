<template>
  <section v-if="validStockIntent(task, decision)" class="stock-receipt">
    <strong>{{ t('wms.iqc.stockResult', '库存应用回执') }}</strong>
    <p v-if="notice" role="alert">{{ notice }}</p>
    <p v-if="receipt?.applicationId" role="status">
      {{ t('wms.iqc.stockApplied', '库存已应用') }} · {{ receipt.applicationId }}<br>
      {{ t('wms.iqc.atApplication', '应用时在库量') }} {{ receipt.currentQuantity }} ·
      {{ t('wms.iqc.notCurrent', '非当前量') }} {{ receipt.noncurrentQuantity }}<br>
      {{ t('wms.iqc.currentHold', '在库保留量') }} {{ receipt.currentHold }} ·
      {{ t('wms.iqc.pastHold', '非当前保留量') }} {{ receipt.noncurrentHold }}<br>
      {{ t('wms.iqc.noPhysical', '实物变动量为零。普通可用量请在库存查询中按用途核对。') }}
    </p>
    <p v-else-if="receipt?.state === 'GAP'">{{ t('wms.iqc.stockGap', '存在前序缺口，续办将按原键顺序核对前序决定。') }}</p>
    <p v-else-if="receipt?.state === 'SUPERSEDED'">{{ t('wms.iqc.stockSuperseded', '此决定已被替代，仅保留历史。') }}</p>
    <p v-else-if="receipt?.state === 'PENDING_SOURCE'">{{ t('wms.iqc.missingRoot', '等待实收原根，请稍后查回。') }}</p>
    <p v-else-if="receipt">{{ t('wms.iqc.stockReceived', '库存已收件，尚未应用。') }}</p>
    <button type="button" data-read :disabled="busy || locked" @click="execute('read')">
      {{ t('wms.iqc.stockRead', '按库存原键查回') }}
    </button>
    <button v-if="!unknown && (!receipt || ['RECEIVED', 'GAP'].includes(receipt.state))" type="button" data-command
      :disabled="busy || locked" @click="execute(receipt ? 'resume' : 'ingest')">
      {{ receipt ? t('wms.iqc.stockApply', '应用到库存') : t('wms.iqc.stockReceive', '库存接收原决定') }}
    </button>
  </section>
</template>

<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp } from '@/auth/identity'
import { iqcPurchase, type IqcTask } from '@/api/wms/iqcPurchase'
import { iqcId } from './iqcPurchaseRecovery'
import { matchesStockReceipt, validStockIntent, type Decision, type StockReceipt } from './iqcStockReceipt'

const props = defineProps<{ task: IqcTask; decision: Decision; locked: boolean }>()
const { t } = useI18n()
const receipt = ref<StockReceipt>()
const busy = ref(false), unknown = ref(false), notice = ref('')
let serial = 0
const pending = () => t('wms.iqc.stockUnknown', '库存操作结果未明，只能按原键查回。')
const storage = () => 'cp6.iqc.stock.v1/' + iqcId(props.task.id) + '/' + iqcId(props.decision.stockKey)

watch(() => [props.task, props.decision, props.locked], () => {
  ++serial
  busy.value = false
  receipt.value = undefined
  notice.value = ''
  unknown.value = false
  if (!validStockIntent(props.task, props.decision)) return
  try {
    const saved = sessionStorage.getItem(storage())
    if (saved === null) return
    const attempt = JSON.parse(saved)
    if (attempt.stamp !== identityStamp()) { sessionStorage.removeItem(storage()); return }
    unknown.value = true
    notice.value = pending()
  } catch { unknown.value = true; notice.value = pending() }
}, { immediate: true, deep: true, flush: 'sync' })

async function execute(step: 'ingest' | 'resume' | 'read') {
  if (busy.value || props.locked || (unknown.value && step !== 'read') || !validStockIntent(props.task, props.decision)) return
  const generation = ++serial, stamp = identityStamp(), location = storage()
  const task = iqcId(props.task.id)!, message = iqcId(props.decision.stockKey)!
  const current = () => serial === generation && stamp === identityStamp() && location === storage() && !props.locked
  const body = '{}'
  busy.value = true
  notice.value = ''
  try {
    if (step !== 'read') {
      sessionStorage.setItem(location, JSON.stringify({ stamp, task, message, step, body, recovery: 'UNKNOWN' }))
      unknown.value = true
    }
    const result = step === 'read' ? await iqcPurchase.stockResult(task, message)
      : await iqcPurchase.stockCommand(task, message, step, body)
    if (!current()) return
    if (!matchesStockReceipt(props.task, props.decision, result)) {
      receipt.value = undefined
      notice.value = t('wms.iqc.stockMismatch', '回执不完整或与原决定不符，请按原键查回。')
      return
    }
    receipt.value = result
    const saved = sessionStorage.getItem(location)
    if (step === 'read' && !result.applicationId && result.state !== 'SUPERSEDED' && saved && JSON.parse(saved).step === 'resume') {
      notice.value = pending()
      return
    }
    sessionStorage.removeItem(location)
    unknown.value = false
  } catch (error) {
    if (!current()) return
    const response = (error as { response?: { status?: number; data?: { code?: string } } })?.response
    const code = response?.data?.code
    if (step === 'read') receipt.value = undefined
    if (step !== 'read' && code && (response?.status === 503 && code === 'TECHNICAL_RETRY' ||
      response?.status === 409 && ['IQC_CURRENT_BLOCKED', 'IQC_CONTENT_APPROVAL_REQUIRED', 'IQC_PROGRAM_CHANGED',
        'IQC_PROFESSIONAL_EVIDENCE_CHANGED', 'STOCK_QUALITY_INPUT_CONFLICT'].includes(code) ||
      [400, 403, 404, 412, 422].includes(response?.status ?? 0))) {
      sessionStorage.removeItem(location)
      unknown.value = false
      notice.value = code === 'TECHNICAL_RETRY' ? t('wms.iqc.stockRetry', '事务已回滚，可按原键重试。')
        : code === 'STOCK_QUALITY_INPUT_CONFLICT' ? t('wms.iqc.stockConflict', '原件不一致，请核对原决定。')
          : t('wms.iqc.stockDenied', '未写入新效果，请核对当前权限、专业审批和原范围。')
    } else notice.value = unknown.value ? pending() : t('wms.iqc.stockHidden', '库存原回执不存在或当前不可读。')
  } finally {
    if (serial === generation) busy.value = false
  }
}
onBeforeUnmount(() => { ++serial })
</script>

<style scoped>
.stock-receipt { margin-block: 12px; padding: 12px; border: 1px solid var(--el-border-color); overflow-wrap: anywhere; }
.stock-receipt strong { display: block; margin-bottom: 8px; }
.stock-receipt button { margin: 0 8px 4px 0; padding: 5px 10px; }
</style>
