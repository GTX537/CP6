<template>
  <div class="cost-sheet">
    <div class="page-header">
      <h2>{{ t('成本核算') }}</h2>
      <span class="subtitle">{{ t('按材料消耗、工时和有效费率归集成本，完工后单独结转') }}</span>
    </div>

    <InventoryReceiptPanel v-if="permission.loaded && permission.has('fin-cost:inventory-read') && !maintenance" />
    <InventoryMeasurementPanel v-if="permission.loaded && permission.has('fin-cost:inventory-read') && !maintenance" />
    <nav v-if="canMaintain" class="table-toolbar" aria-label="成本核算工作区">
      <el-button :type="maintenance ? 'default' : 'primary'" :aria-pressed="!maintenance" @click="maintenance = false">实际归集</el-button>
      <el-button :type="maintenance ? 'primary' : 'default'" :aria-pressed="maintenance" @click="openMaintenance">制造成本维护</el-button>
    </nav>
    <ManufacturingCostWorkspace v-if="maintenanceOpened && canMaintain" v-show="maintenance" />

    <el-card v-show="!maintenance || !canMaintain" shadow="never">
      <div class="table-toolbar">
        <el-select v-model="status" size="small" style="width: 140px" clearable :placeholder="t('全部状态')" @change="load">
          <el-option v-for="(lbl, v) in COST_SHEET_STATUS_LABEL" :key="v" :value="Number(v)" :label="t(lbl)" />
        </el-select>
        <el-button size="small" @click="load">{{ t('刷新') }}</el-button>
        <el-button v-permission="'fin-cost:collect'" size="small" type="primary" @click="openCollect">{{ t('归集成本') }}</el-button>
      </div>

      <el-table
        :data="rows" border stripe size="small" max-height="600" v-loading="loading"
        row-key="workOrderNo"
        @expand-change="onExpand"
      >
        <el-table-column type="expand">
          <template #default="{ row }">
            <div class="line-detail" v-loading="row._linesLoading">
              <div class="line-detail-title">{{ t('成本明细行') }}</div>
              <el-table :data="linesMap[row.workOrderNo] || []" border size="small" style="width: 100%">
                <el-table-column prop="lineNo" :label="t('行号')" width="60" align="center" />
                <el-table-column :label="t('要素')" width="90">
                  <template #default="{ row: ln }">{{ t(COST_ELEMENT_LABEL[ln.element] || '') }}</template>
                </el-table-column>
                <el-table-column prop="processCd" :label="t('工序')" width="80" />
                <el-table-column prop="wgCd" :label="t('工作中心')" width="90" />
                <el-table-column :label="t('工时')" width="100" align="right">
                  <template #default="{ row: ln }">{{ ln.hours != null ? fmtQty(ln.hours) : '-' }}</template>
                </el-table-column>
                <el-table-column :label="t('标准工时')" width="100" align="right">
                  <template #default="{ row: ln }">{{ ln.standardHours != null ? fmtQty(ln.standardHours) : '-' }}</template>
                </el-table-column>
                <el-table-column :label="t('单价')" width="120" align="right">
                  <template #default="{ row: ln }">{{ fmtAmt(ln.unitPrice) }}</template>
                </el-table-column>
                <el-table-column :label="t('实际金额')" width="120" align="right">
                  <template #default="{ row: ln }">{{ fmtAmt(ln.actualAmount) }}</template>
                </el-table-column>
                <el-table-column :label="t('标准金额')" width="120" align="right">
                  <template #default="{ row: ln }">{{ fmtAmt(ln.standardAmount) }}</template>
                </el-table-column>
                <el-table-column prop="hourSource" :label="t('工时来源')" width="120" show-overflow-tooltip />
                <el-table-column :label="t('警告码')" min-width="120">
                  <template #default="{ row: ln }">
                    <el-tag v-if="ln.warningCode" type="warning" size="small">{{ ln.warningCode }}</el-tag>
                    <span v-else>-</span>
                  </template>
                </el-table-column>
              </el-table>
              <el-empty v-if="!row._linesLoading && !linesMap[row.workOrderNo]?.length" :description="t('暂无成本单')" :image-size="60" />
            </div>
          </template>
        </el-table-column>
        <el-table-column prop="no" :label="t('成本单号')" width="140" />
        <el-table-column prop="workOrderNo" :label="t('工单号')" width="140" />
        <el-table-column prop="productCd" :label="t('制品')" width="100" show-overflow-tooltip />
        <el-table-column :label="t('完工数')" width="90" align="right">
          <template #default="{ row }">{{ fmtQty(row.completedQty) }}</template>
        </el-table-column>
        <el-table-column :label="t('实际料')" width="120" align="right">
          <template #default="{ row }">{{ fmtAmt(row.materialActual) }}</template>
        </el-table-column>
        <el-table-column :label="t('标准料')" width="120" align="right">
          <template #default="{ row }">{{ fmtAmt(row.materialStandard) }}</template>
        </el-table-column>
        <el-table-column :label="t('实际人工')" width="110" align="right">
          <template #default="{ row }">{{ fmtAmt(row.laborActual) }}</template>
        </el-table-column>
        <el-table-column :label="t('标准人工')" width="110" align="right">
          <template #default="{ row }">{{ fmtAmt(row.laborStandard) }}</template>
        </el-table-column>
        <el-table-column :label="t('实际制造费用')" width="120" align="right">
          <template #default="{ row }">{{ fmtAmt(row.overheadActual) }}</template>
        </el-table-column>
        <el-table-column :label="t('标准制造费用')" width="120" align="right">
          <template #default="{ row }">{{ fmtAmt(row.overheadStandard) }}</template>
        </el-table-column>
        <el-table-column :label="t('实际总成本')" width="130" align="right">
          <template #default="{ row }"><b>{{ fmtAmt(row.totalActual) }}</b></template>
        </el-table-column>
        <el-table-column :label="t('差异')" width="110" align="right">
          <template #default="{ row }">
            <span :class="row.variance > 0 ? 'over' : (row.variance < 0 ? 'under' : '')">{{ fmtAmt(row.variance) }}</span>
          </template>
        </el-table-column>
        <el-table-column :label="t('FG单位成本')" width="120" align="right">
          <template #default="{ row }">{{ fmtAmt(row.fgUnitCost) }}</template>
        </el-table-column>
        <el-table-column :label="t('状态')" width="90" align="center">
          <template #default="{ row }">
            <el-tag :type="COST_SHEET_STATUS_TAG[row.status] || ''" size="small">{{ t(COST_SHEET_STATUS_LABEL[row.status] || '') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column :label="t('操作')" width="100" fixed="right">
          <template #default="{ row }">
            <el-button v-if="row.status === 1" v-permission="'fin-cost:settle'" size="small" type="success" link @click="settle(row)">{{ t('结转') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
      <el-empty v-if="!rows.length" :description="t('暂无成本单')" :image-size="80" />
    </el-card>

    <el-dialog v-model="collectVisible" :title="t('归集成本')" width="420px">
      <el-form label-width="120px">
        <el-form-item :label="t('工单号')" required>
          <el-input v-model="form.workOrderNo" :placeholder="t('请输入工单号')" />
        </el-form-item>
        <el-form-item :label="t('标准人工')">
          <el-input-number v-model="form.laborStd" :min="0" :precision="2" controls-position="right" style="width: 100%" />
        </el-form-item>
        <el-form-item :label="t('标准制造费用')">
          <el-input-number v-model="form.overheadStd" :min="0" :precision="2" controls-position="right" style="width: 100%" />
        </el-form-item>
        <el-alert type="info" :closable="false" :title="t('PostgreSQL 按工单实绩和有效费率归集，上方估算金额供历史系统兼容')" />
      </el-form>
      <template #footer>
        <el-button @click="collectVisible = false">{{ t('取消') }}</el-button>
        <el-button type="primary" :disabled="!form.workOrderNo" @click="doCollect">{{ t('确定') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { costApi } from '@/api/fin/fin'
import { usePermissionStore } from '@/stores/permission'
import { COST_SHEET_STATUS_LABEL, COST_SHEET_STATUS_TAG, COST_ELEMENT_LABEL, type CostSheet } from '@/types/fin/fin'
import ManufacturingCostWorkspace from './ManufacturingCostWorkspace.vue'
import InventoryReceiptPanel from './InventoryReceiptPanel.vue'
import InventoryMeasurementPanel from './InventoryMeasurementPanel.vue'

const { t } = useI18n()
const permission = usePermissionStore()
const canMaintain = computed(() => permission.loaded && permission.has('fin-cost:view'))
const maintenance = ref(false)
const maintenanceOpened = ref(false)
function openMaintenance() {
  if (!canMaintain.value) return
  maintenanceOpened.value = true
  maintenance.value = true
}
watch(canMaintain, allowed => { if (!allowed) { maintenance.value = false; maintenanceOpened.value = false } })

// 列表接口不带明细行（lines），展开时按工单号懒加载注入；_linesLoading 为前端临时标记
type CostSheetRow = CostSheet & { _linesLoading?: boolean }

const rows = ref<CostSheetRow[]>([])
// 明细行按工单号存于独立 reactive map（不挂在 row 对象上，避免 el-table 展开行的对象引用与
// 事件回调 row 不一致导致赋值不渲染）。
const linesMap = reactive<Record<string, NonNullable<CostSheet['lines']>>>({})
const status = ref<number | undefined>(undefined)
const loading = ref(false)
const collectVisible = ref(false)
const form = reactive({ workOrderNo: '', laborStd: 0, overheadStd: 0 })

async function load() {
  loading.value = true
  try {
    const res = await costApi.list(status.value)
    rows.value = res?.data || []
    // 重新拉列表后清缓存的明细，避免重归集后展示旧明细
    Object.keys(linesMap).forEach((k) => delete linesMap[k])
  } finally {
    loading.value = false
  }
}

function openCollect() {
  form.workOrderNo = ''
  form.laborStd = 0
  form.overheadStd = 0
  collectVisible.value = true
}

async function doCollect() {
  const res = await costApi.collect(form.workOrderNo.trim(), form.laborStd, form.overheadStd)
  if (res?.code === 0) {
    ElMessage.success(t('已归集'))
    collectVisible.value = false
    await load()
  }
}

// 展开行：列表接口不含明细，首次展开时按工单号懒加载 lines（存入 linesMap，键=工单号）
async function onExpand(row: CostSheetRow, expanded: CostSheetRow[]) {
  const isOpen = Array.isArray(expanded) ? expanded.includes(row) : !!expanded
  if (!isOpen || linesMap[row.workOrderNo] !== undefined) return
  row._linesLoading = true
  try {
    const res = await costApi.get(row.workOrderNo)
    linesMap[row.workOrderNo] = res?.data?.lines || []
  } finally {
    row._linesLoading = false
  }
}

async function settle(row: CostSheet) {
  const res = await costApi.settle(row.workOrderNo)
  if (res?.code === 0) {
    ElMessage.success(t('已结转'))
    await load()
  }
}

function fmtAmt(v?: number): string { return (v || 0).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }) }
function fmtQty(v?: number): string { return (v || 0).toLocaleString('en-US', { maximumFractionDigits: 4 }) }

onMounted(load)
</script>

<style scoped>
.cost-sheet { padding: 16px; }
.page-header { margin-bottom: 12px; }
.page-header h2 { margin: 0; color: #303133; font-size: 20px; font-weight: 650; }
.subtitle { color: #909399; font-size: 12px; }
.table-toolbar { margin-bottom: 8px; display: flex; gap: 8px; align-items: center; }
.over { color: #f56c6c; }
.under { color: #67c23a; }
.line-detail { padding: 8px 16px; background: #fafafa; }
.line-detail-title { font-size: 13px; font-weight: 600; color: #606266; margin-bottom: 8px; }
</style>
