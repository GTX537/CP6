<!--
  在庫照会 —— CpPageShell + CpListPage 迁移（WMS 批次5，服务端分页）。
  数量列 map（formatQty）；有効在庫 col slot（负数红字）；期限/所有者/リコール/QC 走 col slot 保留条件 tag/占位。
  hasStockOnly 复选（CpFilterBar 无 boolean 字段类型，缺口 #15）→ CpListPage toolbar slot，fetch 闭包读取 + 切换后 reload()。
  QC 設定弹窗(radio+textarea, 自定义 res.code 处理) / 履歴弹窗(只读 descriptions+表) → 保留原 el-dialog（逃生舱）。
  分页服务端：fetch 透传 page/size；QC 保存后 listRef.reload()。
-->
<template>
  <CpPageShell :title="t('wms.stock.title')" :count="total">
    <StockCommands ref="commands" @committed="reloadList" />
    <CpListPage :key="intent.epoch.value" clear-on-load
      ref="listRef"
      :columns="columns"
      :fetch="fetchList"
      :search-fields="searchFields"
      :filter-labels="filterLabels"
      @total-change="total = $event"
    >
      <template #toolbar>
        <el-checkbox v-model="hasStockOnly" @change="reloadList">{{ t('wms.stock.fld.hasStockOnly') }}</el-checkbox>
      </template>

      <template #col-availableQty="{ row }">
        <el-button link type="primary" :class="{ neg: row.availableQty < 0 }"
          :aria-label="availabilityLabels.title" @click="openAvailability(row)">{{ formatQty(row.availableQty) }}</el-button>
      </template>

      <template #col-expiryDate="{ row }">{{ row.expiryDate?.slice(0, 10) || '—' }}</template>

      <template #col-owner="{ row }">
        <el-tag v-if="row.ownerType === 'CUSTOMER'" type="warning" size="small">{{ t('wms.stock.flag.vmi') }}</el-tag>
        <span v-else>—</span>
      </template>

      <template #col-flag="{ row }">
        <el-tag v-if="row.recallFlag" type="danger" size="small">{{ t('wms.stock.flag.recall') }}</el-tag>
      </template>

      <template #col-qc="{ row }">
        <el-tag :type="qcTagOf(row.qcStatus)" size="small">{{ t(`wms.stock.qc.${row.qcStatus || 'PENDING'}`) }}</el-tag>
      </template>

      <template #col-_action="{ row }">
        <el-button link type="primary" size="small" @click="openHistory(row)">{{ t('wms.common.history') }}</el-button>
        <el-button link type="primary" size="small" @click="sourceCutPool = availabilityPoolId(row.id)">{{ sourceCutLabel }}</el-button>
        <el-button v-permission="'wms-stock:adjust'" link type="primary" size="small" @click="commands?.open(row)">{{ t('在庫調整') }}</el-button>
        <el-button v-permission="'wms-stock:move'" link type="primary" size="small" @click="commands?.open(row, 'MOVE')">{{ t('棚移動') }}</el-button>
        <el-button v-permission="'wms-stock-qc:set'" link type="warning" size="small" @click="openQcDialog(row)">{{ t('wms.stock.qc.btn') }}</el-button>
      </template>
    </CpListPage>

    <StockSourceCutDialog v-if="sourceCutPool" :key="sourceCutPool" :pool-id="sourceCutPool"
      @close="sourceCutPool = null" />

    <el-dialog :model-value="availabilityVisible" :title="availabilityLabels.title" width="520"
      @update:model-value="(value: boolean) => { if (!value) clearAvailability() }">
      <p v-if="availabilityLoading" role="status">{{ availabilityLabels.loading }}</p>
      <p v-else-if="availability?.status === 'UNKNOWN'" role="status">{{ availabilityLabels.unknown }}</p>
      <el-descriptions v-else-if="availability" :column="2" size="small" border>
        <el-descriptions-item :label="t('wms.stock.col.physical')">{{ availability.physicalQuantity }}</el-descriptions-item>
        <el-descriptions-item :label="availabilityLabels.reserved">{{ availability.openBacked }}</el-descriptions-item>
        <el-descriptions-item :label="availabilityLabels.blocked">{{ availability.blockedUnion }}</el-descriptions-item>
        <el-descriptions-item :label="availabilityLabels.overlap">{{ availability.overlap }}</el-descriptions-item>
        <el-descriptions-item :label="availabilityLabels.title">{{ availability.freeForNewClaim }}</el-descriptions-item>
      </el-descriptions>
      <p v-else role="status">{{ availabilityLabels.failed }}</p>
    </el-dialog>

    <!-- Phase 7 Gap 1.3 — QC 状态设置弹窗（radio + 自定义结果处理，保留原机制） -->
    <el-dialog v-model="qcDialogVisible" :title="t('wms.stock.qc.dlgTitle')" width="520">
      <div v-if="qcTarget" class="qc-info">
        <div><strong>{{ t('wms.common.product') }}</strong>: {{ qcTarget.productCd }} / <strong>{{ t('wms.common.lot') }}</strong>: {{ qcTarget.lotNo }}</div>
        <div><strong>{{ t('wms.common.warehouse') }}</strong>: {{ qcTarget.warehouseCd }} / <strong>{{ t('wms.common.location') }}</strong>: {{ qcTarget.locationCd }}</div>
        <div><strong>{{ t('wms.stock.qc.current') }}</strong>: <el-tag :type="qcTagOf(qcTarget.qcStatus)" size="small">{{ t(`wms.stock.qc.${qcTarget.qcStatus || 'PENDING'}`) }}</el-tag></div>
      </div>

      <el-form label-position="top">
        <el-form-item :label="t('wms.stock.qc.newStatus')" required>
          <el-radio-group v-model="qcNewStatus">
            <el-radio-button value="PENDING">{{ t('wms.stock.qc.PENDING') }}</el-radio-button>
            <el-radio-button value="PASSED">{{ t('wms.stock.qc.PASSED') }}</el-radio-button>
            <el-radio-button value="FAILED">{{ t('wms.stock.qc.FAILED') }}</el-radio-button>
            <el-radio-button value="HOLD">{{ t('wms.stock.qc.HOLD') }}</el-radio-button>
          </el-radio-group>
        </el-form-item>

        <el-form-item :label="t('wms.stock.qc.reason')">
          <el-input
            v-model="qcReason"
            type="textarea"
            :rows="2"
            maxlength="200"
            show-word-limit
            :placeholder="t('wms.stock.qc.reasonPlaceholder')"
          />
        </el-form-item>
      </el-form>

      <template #footer>
        <el-button @click="qcDialogVisible = false" :disabled="qcSaving">{{ t('wms.common.cancel') }}</el-button>
        <el-button type="primary" :loading="qcSaving" :disabled="!qcNewStatus" @click="onQcSave">
          {{ t('wms.common.confirm') }}
        </el-button>
      </template>
    </el-dialog>

    <!-- 履歴弹窗（只读 descriptions + 表，保留原机制） -->
    <el-dialog v-model="historyVisible" :title="t('wms.stock.dlg.history')" width="900">
      <div v-if="historyStock" style="margin-bottom: 8px">
        <el-descriptions :column="4" size="small" border>
          <el-descriptions-item :label="t('wms.common.product')">{{ historyStock.productCd }}</el-descriptions-item>
          <el-descriptions-item :label="t('wms.common.lot')">{{ historyStock.lotNo }}</el-descriptions-item>
          <el-descriptions-item :label="t('wms.common.warehouse')">{{ historyStock.warehouseCd }}</el-descriptions-item>
          <el-descriptions-item :label="t('wms.common.location')">{{ historyStock.locationCd }}</el-descriptions-item>
        </el-descriptions>
      </div>
      <el-table :data="historyTxns" border stripe size="small" max-height="500">
        <el-table-column prop="txnDateTime" :label="t('wms.stock.col.txnDateTime')" width="170">
          <template #default="{ row }">{{ row.txnDateTime?.replace('T', ' ').slice(0, 19) }}</template>
        </el-table-column>
        <el-table-column prop="txnType" :label="t('wms.stock.col.txnType')" width="80">
          <template #default="{ row }"><el-tag size="small" :type="txnTagOf(row.txnType)">{{ row.txnType }}</el-tag></template>
        </el-table-column>
        <el-table-column prop="qty" :label="t('wms.common.qty')" width="100" align="right">
          <template #default="{ row }">{{ formatQty(row.qty) }}</template>
        </el-table-column>
        <el-table-column prop="relatedNo" :label="t('wms.stock.col.relatedNo')" width="180" />
        <el-table-column prop="operatorCd" :label="t('wms.common.operator')" width="100" />
        <el-table-column prop="remark" :label="t('wms.common.remarks')" show-overflow-tooltip />
      </el-table>
    </el-dialog>
  </CpPageShell>
</template>

<script setup lang="ts">
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import { ref, computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import CpPageShell from '@/components/templates/CpPageShell.vue'
import CpListPage, { type ListColumn, type ListFetch, type ListPageExpose } from '@/components/templates/CpListPage.vue'
import { type FilterField } from '@/components/templates/CpFilterBar.vue'
import { stockApi, type StockAvailability } from '@/api/wms/stock'
import type { Stock, StockTransaction } from '@/types/wms/wms'
import { formatQty as fmtQty } from '@/utils/format'
import { stockAvailabilityMessages } from './stockAvailabilityMessages'
import { stockSourceCutMessages } from './stockSourceCutMessages'
import StockCommands from './StockCommands.vue'
import StockSourceCutDialog from './StockSourceCutDialog.vue'

const { t, locale } = useI18n()
const commands = ref<InstanceType<typeof StockCommands> | null>(null)
const sourceCutPool = ref<string | null>(null)
const sourceCutLabel = computed(() => (stockSourceCutMessages[locale?.value as keyof typeof stockSourceCutMessages] ??
  stockSourceCutMessages['zh-CN']).title)

const total = ref<number>()
const intent = useOperationsIntent(() => { reads++; historyReads++; total.value = 0; historyVisible.value = false; historyStock.value = null; historyTxns.value = []; qcDialogVisible.value = false; qcTarget.value = null; qcSaving.value = false; clearAvailability() })
let reads = 0, historyReads = 0
const listRef = ref<ListPageExpose | null>(null)
function reloadList() { clearAvailability(); listRef.value?.reload() }

const availabilityLabels = computed(() => stockAvailabilityMessages[locale?.value ?? 'zh-CN'] ?? stockAvailabilityMessages['zh-CN']!)
const availabilityVisible = ref(false)
const availabilityLoading = ref(false)
const availability = ref<StockAvailability | null>(null)
let availabilityReads = 0
const uuidPattern = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i
const quantityPattern = /^(?:0|[1-9]\d{0,29})(?:\.\d{1,8})?$/
const availabilityQuantities = ['physicalQuantity', 'openBacked', 'eligibleBeforeClaims', 'blockedUnion', 'overlap', 'freeForNewClaim'] as const

function availabilityPoolId(value: unknown): string | null {
  if (typeof value !== 'string' || !uuidPattern.test(value) || value === '00000000-0000-0000-0000-000000000000') return null
  return value.toLowerCase()
}

function clearAvailability() {
  availabilityReads++
  availabilityVisible.value = false
  availabilityLoading.value = false
  availability.value = null
}

function matchesAvailability(result: StockAvailability | null, poolId: string): result is StockAvailability {
  if (!result || !Object.hasOwn(result, 'poolId') || availabilityPoolId(result.poolId) !== poolId ||
    !Object.hasOwn(result, 'status')) return false
  if (result.status === 'UNKNOWN') {
    return Object.hasOwn(result, 'freeForNewClaim') && result.freeForNewClaim === null &&
      Object.hasOwn(result, 'reason') && typeof result.reason === 'string' && result.reason.length > 0
  }
  return result.status === 'COMPLETE' && availabilityQuantities.every(field => {
    const value = result[field]
    return Object.hasOwn(result, field) && typeof value === 'string' && quantityPattern.test(value)
  })
}

async function openAvailability(row: Stock) {
  clearAvailability()
  const poolId = availabilityPoolId(row.id)
  if (!poolId) return
  const stamp = intent.capture()
  const read = availabilityReads
  const current = () => availabilityVisible.value && read === availabilityReads && intent.current(stamp)
  availabilityVisible.value = true
  availabilityLoading.value = true
  try {
    const response = await stockApi.availability(poolId)
    if (current() && response.code === 0 && matchesAvailability(response.data, poolId))
      availability.value = response.data
  } catch {
    if (current()) availability.value = null
  } finally {
    if (current()) availabilityLoading.value = false
  }
}

// hasStockOnly：CpFilterBar 无 boolean 字段类型（缺口 #15）→ toolbar slot 复选，fetch 闭包读取
const hasStockOnly = ref(true)

function formatQty(n: number | null | undefined): string {
  if (n == null) return ''
  return fmtQty(n, 4)
}

function txnTagOf(v: string): 'success' | 'danger' | 'warning' | 'info' | 'primary' {
  return ({ IN: 'success', OUT: 'danger', RSV: 'warning', UNRSV: 'info', MOVE: 'primary', ADJ: 'info' } as const)[v as 'IN'] || 'info'
}
function qcTagOf(s?: string): 'success' | 'danger' | 'warning' | 'info' {
  switch (s) {
    case 'PASSED': return 'success'
    case 'FAILED': return 'danger'
    case 'HOLD': return 'warning'
    case 'PENDING':
    default: return 'info'
  }
}

const columns = computed<ListColumn<Stock>[]>(() => [
  { prop: 'warehouseCd', label: t('wms.common.warehouse'), width: 80 },
  { prop: 'locationCd', label: t('wms.common.location'), width: 140 },
  { prop: 'productCd', label: t('wms.common.product'), width: 120 },
  { prop: 'lotNo', label: t('wms.common.lot'), width: 120 },
  { prop: 'physicalQty', label: t('wms.stock.col.physical'), width: 120, align: 'right',
    map: (v) => ({ label: formatQty(v as number) }) },
  { prop: 'allocatedQty', label: t('wms.stock.col.allocated'), width: 120, align: 'right',
    map: (v) => ({ label: formatQty(v as number) }) },
  { prop: 'availableQty', label: t('wms.stock.col.available'), width: 120, align: 'right' },
  { prop: 'unitCd', label: t('wms.common.unit'), width: 80 },
  { prop: 'expiryDate', label: t('wms.common.expiryDate'), width: 120 },
  { prop: 'owner', label: t('wms.stock.col.owner'), width: 100 },
  { prop: 'flag', label: t('wms.stock.col.flag'), width: 100 },
  { prop: 'qc', label: t('wms.stock.col.qc'), width: 100 },
  { prop: '_action', label: t('wms.common.action'), width: 240, fixed: 'right' },
])

const filterLabels = computed(() => ({
  search: t('wms.common.search'),
  reset: t('wms.common.clear'),
}))

const searchFields = computed<FilterField[]>(() => [
  { key: 'warehouseCd', label: t('wms.common.warehouse'), type: 'text' },
  { key: 'locationCd', label: t('wms.common.location'), type: 'text' },
  { key: 'productCd', label: t('wms.common.product'), type: 'text' },
  { key: 'lotNo', label: t('wms.common.lot'), type: 'text' },
  {
    key: 'ownerType', label: t('wms.stock.fld.owner'), type: 'select',
    options: [
      { label: t('wms.stock.fld.ownerSelf'), value: 'SELF' },
      { label: t('wms.stock.fld.ownerCustomer'), value: 'CUSTOMER' },
    ],
  },
])

const fetchList: ListFetch<Stock> = async ({ page, size, filters }) => {
  clearAvailability()
  const f = filters as Record<string, unknown>
  const q: Record<string, unknown> = { page, pageSize: size, hasStockOnly: hasStockOnly.value }
  if (f.warehouseCd) q.warehouseCd = String(f.warehouseCd)
  if (f.locationCd) q.locationCd = String(f.locationCd)
  if (f.productCd) q.productCd = String(f.productCd)
  if (f.lotNo) q.lotNo = String(f.lotNo)
  if (f.ownerType) q.ownerType = String(f.ownerType)
  const token = intent.capture(), id = ++reads
  const res = await stockApi.search(q as never)
  if (!intent.current(token) || id !== reads) return { rows: [], total: 0 }
  return { rows: res.data.items, total: res.data.total }
}

// —— 履歴 ——
const historyVisible = ref(false)
const historyStock = ref<Stock | null>(null)
const historyTxns = ref<StockTransaction[]>([])
async function openHistory(row: Stock) {
  const token = intent.capture(), id = ++historyReads
  historyStock.value = null; historyTxns.value = []; historyVisible.value = false
  try {
    const res = await stockApi.history(row.id, 365)
    if (!intent.current(token) || id !== historyReads) return
    historyStock.value = res.data.stock; historyTxns.value = res.data.transactions; historyVisible.value = true
  } catch { if (intent.current(token) && id === historyReads) ElMessage.warning(t('読込できませんでした。権限を確認してください。')) }
}

// —— Phase 7 Gap 1.3 QC ステータス設定 ——
const qcDialogVisible = ref(false)
const qcTarget = ref<Stock | null>(null)
const qcNewStatus = ref<string>('')
const qcReason = ref('')
const qcSaving = ref(false)

function openQcDialog(row: Stock) {
  if (intent.busy.value || intent.uncertain.value) return
  qcTarget.value = row
  qcNewStatus.value = row.qcStatus || 'PENDING'
  qcReason.value = ''
  qcDialogVisible.value = true
}
async function onQcSave() {
  if (!qcTarget.value || !qcNewStatus.value) return
  const token = intent.begin(); if (!token) return
  const target = qcTarget.value, status = qcNewStatus.value, reason = qcReason.value
  qcSaving.value = true
  try {
    const res = await stockApi.setQcStatus(target.id, status, reason || undefined)
    if (!intent.current(token) || qcTarget.value?.id !== target.id) return
    if (res.code === 0 && res.data) {
      ElMessage.success(t('wms.stock.qc.savedMsg'))
      qcDialogVisible.value = false
      if (qcTarget.value) qcTarget.value.qcStatus = res.data.qcStatus
      reloadList()
    } else {
      ElMessage.error(res.message || 'Unknown error')
    }
  } catch (e: any) {
    intent.failed(token, e)
    if (intent.current(token)) ElMessage.error(intent.error.value || e?.message || 'Network error')
  } finally {
    if (intent.current(token)) qcSaving.value = false
    intent.finish(token)
  }
}
</script>

<style scoped>
.neg { color: var(--cp-danger); font-weight: 600; }
.qc-info { margin-bottom: 12px; padding: 8px 12px; background: var(--cp-bg-th); border-radius: var(--cp-r-sm); font-size: var(--cp-fs-base); }
</style>
