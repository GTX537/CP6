<template>
  <p v-if="blocked" role="alert">{{ t('本机存储不可用，请恢复存储后重新打开') }}</p>
  <section v-else-if="canRead && openedAs && openedAs === identityStamp()" data-order-workflow class="orders" :aria-label="t('报价建单')">
    <header>
      <h4>{{ t('销售订单') }} · {{ t('报价版本') }} {{ head.versionNo }}</h4>
      <button type="button" data-reload-order @click="reopen">{{ t(needsRead ? '重新读取报价' : '另办一单') }}</button>
    </header>
    <p v-if="message" role="status">{{ t(message) }}</p>
    <div v-for="item in pending" :key="item.key" class="row pending">
      <span>{{ t(actions[item.action]) }} · {{ t('版本') }} {{ item.version }} · <code>{{ item.key }}</code></span>
      <button type="button" data-recover-order :disabled="busy" @click="recover(item)">{{ t('按原号查回') }}</button>
      <template v-if="item.status === 'RETRY' && canPrepare && !needsRead">
        <button v-if="retryKey === item.key" type="button" :disabled="busy || item.action === 'ORDER_SOURCE_REQUEST' && !confirmed"
          @click="repeat(item)">{{ t('按原号原文重试') }}</button>
        <button type="button" :disabled="busy" @click="modify(item)">{{ t('已回滚，重新办理') }}</button>
      </template>
    </div>
    <details v-if="history.length && !needsRead">
      <summary>{{ t('本机已建订单') }} · {{ history.length }}</summary>
      <button v-for="item in history" :key="item.key" type="button" :disabled="busy" @click="readHistory(item)">
        {{ t('核对原单') }} · {{ t('版本') }} {{ item.version }} · {{ item.intent }}
      </button>
    </details>
    <fieldset v-if="!needsRead" :disabled="busy">
      <div class="row">
        <label>{{ t('意图编号') }} <input v-model.trim="lookup" data-intent-id maxlength="36" autocomplete="off"
          @input="lookupChanged" /></label>
        <button type="button" data-refresh-intent :disabled="!id(lookup)" @click="refresh">{{ t('刷新意图') }}</button>
      </div>
      <template v-if="!intent && canPrepare && head.phase === 'SEALED'">
        <p>{{ t('每单使用独立业务引用。最多 200 行，留空的行不建单。准备意图不占量。') }}</p>
        <label>{{ t('业务引用') }} <input v-model="reference" data-client-ref maxlength="128" autocomplete="off" /></label>
        <div class="scroll">
          <table>
            <thead><tr><th>{{ t('原行') }}</th><th>{{ t('品名') }}</th><th>{{ t('报价数量') }}</th>
              <th>{{ t('本次数量') }}</th><th>{{ t('单位') }}</th></tr></thead>
            <tbody><tr v-for="l in head.body.lines" :key="l.lineId">
              <td>{{ l.displaySequence }} · <code>{{ l.lineId }}</code></td><td>{{ l.itemName1 }}</td>
              <td>{{ l.quantity }}</td><td><input v-model="quantities[l.lineId]" :aria-label="t('本次数量') + l.displaySequence"
                inputmode="decimal" maxlength="25" data-order-quantity /></td><td>{{ l.unit }}</td>
            </tr></tbody>
          </table>
        </div>
        <button type="button" data-prepare-order :disabled="!text(reference) || !lines.length || lines.length > 200 ||
          lines.some(l => !quantity(l.requestedQuantity))" @click="prepare">{{ t('准备建单意图') }}</button>
      </template>
      <template v-if="intent">
        <p>{{ t('业务引用') }} {{ intent.clientIntentRef }} · {{ t('版本') }} {{ intent.versionNo }} ·
          {{ t(intent.released ? '原占量已归还' : states[intent.state]) }}</p>
        <template v-if="intent.state === 'PREPARED'">
          <details><summary>{{ t('本次原行和数量') }} · {{ intent.lines.length }}</summary>
            <p v-for="l in intent.lines" :key="l.lineId">{{ l.lineId }} · {{ l.requestedQuantity }} {{ l.unit }}</p>
          </details>
          <template v-if="canPreview && intent.versionNo === head.versionNo && head.phase === 'SEALED'">
            <div class="row">
              <label>{{ t('销售组织代码') }} <input v-model="organization" data-sales-org maxlength="10" autocomplete="off" /></label>
              <label v-if="canRenew">{{ t('受理报价续证编号（选填）') }}
                <input v-model.trim="renewal" data-order-renewal maxlength="36" autocomplete="off" /></label>
              <button type="button" data-preview-order :disabled="!text(organization, 10) || !!renewal && !id(renewal)"
                @click="plan">{{ t('预览整份计划') }}</button>
            </div>
            <details v-if="canRenew"><summary>{{ t('受理报价需要更新客户关系证明') }}</summary>
              <QuoteMappingRenewal :head="head" :body="head.body" :target="intent.orderIntentId" stage="ORDER"
                :disabled="busy" :selected="renewal" @select="renewal = $event" />
            </details>
            <p v-else>{{ t('如需续证，请由有客户决定权限的经办人办理') }}</p>
            <template v-if="preview">
              <p>{{ preview.salesOrganization }} · {{ preview.currency }} · {{ t('分配集合修订') }} {{ preview.allocationSetRevision }}
                · {{ t('有效至') }} {{ preview.validUntil }}</p>
              <div class="scroll">
                <table><thead><tr><th>{{ t('原行') }}</th><th>{{ t('数量') }}</th><th>{{ t('单价') }}</th>
                  <th>{{ t('原行区间（含起点，不含终点）') }}</th><th>{{ t('净额') }}</th><th>{{ t('税额') }}</th>
                  <th>{{ t('含税') }}</th><th>{{ t('尾差') }}</th></tr></thead>
                  <tbody><tr v-for="l in preview.lines" :key="l.lineId">
                    <td><code>{{ l.lineId }}</code></td><td>{{ l.requestedQuantity }} {{ units.get(id(l.lineId)) }}</td>
                    <td>{{ l.unitPrice }}</td><td><div v-for="r in l.ranges" :key="r.from">[{{ r.from }}, {{ r.to }}) ·
                      {{ t('净额') }} {{ r.net }} · {{ t('税额') }} {{ r.tax }}</div></td>
                    <td>{{ l.net }}</td><td>{{ l.tax }}</td><td>{{ l.gross }}</td>
                    <td>{{ l.roundingAdjustment === '0' || l.roundingAdjustment.startsWith('-') ? '' : '+' }}{{ l.roundingAdjustment }}</td>
                  </tr></tbody>
                </table>
              </div>
              <label><input v-model="confirmed" type="checkbox" data-confirm-plan />
                {{ t('我已核对本人这份计划的全部原行、区间、组织和价税，确认整份建单') }}</label>
              <button type="button" data-create-order :disabled="!confirmed" @click="create">{{ t('创建销售草稿') }}</button>
            </template>
          </template>
          <details v-if="canPrepare"><summary>{{ t('撤销未建单的准备') }}</summary>
            <p>{{ t('由销售系统核实从未建单后才会撤销准备，不会退还已占数量。') }}</p>
            <label>{{ t('撤销原因') }} <input v-model="reason" maxlength="1000" data-intent-reason /></label>
            <button type="button" data-cancel-intent :disabled="!text(reason, 1000)" @click="cancel">{{ t('撤销准备') }}</button>
          </details>
        </template>
      </template>
      <div v-if="order && !intent?.released" class="row">
        <strong>{{ order.number }}</strong><code>{{ order.orderId }}</code>
        <button v-if="rights.has('erp-order:query') && !showSales" type="button" data-open-sales @click="showSales = true">{{ t('打开销售草稿') }}</button>
      </div>
    </fieldset>
    <SalesOrderDraftPanel v-if="showSales && order && rights.has('erp-order:query')" :key="order.orderId" :quote-head="head"
      :quote-order="order" :can-create="false" :can-edit="rights.has('erp-order:edit')" :can-discard="rights.has('erp-order:del')"
      @discarded="refresh" />
    <SalesOrderDraftPanel v-else-if="!needsRead && rights.has('erp-order:query')" :quote-head="head"
      :can-create="false" :can-edit="false" :can-discard="false" />
    <details><summary>{{ t('建错的草稿怎么办') }}</summary>
      <p>{{ t('请有整单查看和作废权限的销售经办人打开销售草稿，填写原因，点“作废整单并归还占量”。若已确认或有后续记录，请销售、需求和库存负责人核实，不要另建或部分撤销。') }}</p>
    </details>
  </section>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQuoteOrders } from '@/stores/quoteOrders'
import SalesOrderDraftPanel from '../order/SalesOrderDraftPanel.vue'
import QuoteMappingRenewal from './QuoteMappingRenewal.vue'
import { id } from './formalQuoteChecks'
import { useQuoteIdentity } from './quoteDocument'
import type { QuoteReceipt } from './formalQuoteContract'
import { eqId, quantity, text } from './quoteOrderChecks'
const props = defineProps<{ head: QuoteReceipt }>()
const { t } = useI18n()
// 跨窗换人通知可能晚于子面板挂载，不能用上一周期的报价头确认当前经办人。
const { identityStamp } = useQuoteIdentity()
const openedAs = identityStamp()
const { rights, blocked, busy, message, reference, organization, renewal, reason, lookup, quantities, lines,
  intent, preview, order, confirmed, showSales, retryKey, pending, history, canRead, canPrepare, canPreview, canRenew,
  prepare, plan, create, cancel, refresh, recover, readHistory, repeat, modify, reset, needsRead, reopen } = useQuoteOrders(() => props.head)
const units = computed(() => new Map(intent.value?.lines.map(l => [id(l.lineId), l.unit])))
const actions = { PREPARE_INTENT: '准备意图', CANCEL_INTENT: '撤销准备', ORDER_SOURCE_PREVIEW: '建单预览', ORDER_SOURCE_REQUEST: '创建销售草稿' }
const states = { PREPARED: '已准备，未建单', CANCELLED: '准备已撤销', COMMITTED: '已建单' }
function lookupChanged(event: Event) {
  const value = (event.target as HTMLInputElement).value.trim()
  if (intent.value && !eqId(value, intent.value.orderIntentId)) reset()
  lookup.value = value
}
</script>

<style scoped>
.orders, fieldset { display: grid; gap: 12px; min-width: 0; }
.orders { border-top: 1px solid var(--el-border-color); padding-block: 16px; overflow-wrap: anywhere; }
.row, header { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
.row:has(label) { align-items: end; }
.row label { display: grid; gap: 4px; min-width: 0; }
header { justify-content: space-between; }
fieldset { margin: 0; padding: 0; border: 0; }
h4, p { margin: 0; }
.scroll { max-height: 26rem; overflow: auto; }
table { width: 100%; border-collapse: collapse; font-variant-numeric: tabular-nums; }
th { position: sticky; top: 0; background: var(--el-fill-color-light, #edf3f8); }
th, td { padding: 8px; text-align: left; white-space: nowrap; border-bottom: 1px solid var(--el-border-color); }
button, input { font: inherit; padding: 6px; max-width: 100%; }
button { justify-self: start; cursor: pointer; }
button:disabled { cursor: default; }
.row label:has(input[data-intent-id]), .row label:has(input[data-order-renewal]) { flex: 0 1 26rem; }
input[data-intent-id], input[data-order-renewal] { width: 100%; min-width: 0; box-sizing: border-box; }
.pending, [role=status] { padding: 10px; background: var(--el-fill-color-light, #edf3f8); }
</style>
