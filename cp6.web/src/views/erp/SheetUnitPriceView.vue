<template>
  <div class="sheet-unit-price">
    <el-card shadow="never" class="form-card">
      <el-form :model="form" label-width="120px" size="small" inline>
        <el-form-item :label="t('sales.sup.baseDate')" required>
          <el-date-picker v-model="form.baseDate" type="date" value-format="YYYY-MM-DD" style="width: 150px" />
        </el-form-item>
        <el-form-item :label="t('sales.term.base')" required>
          <el-input v-model="form.baseCd" style="width: 130px" />
        </el-form-item>
        <el-form-item :label="t('sales.sup.importDiv')">
          <el-radio-group v-model="form.importDiv">
            <el-radio :value="SheetPriceImportDiv.Standard">{{ t('sales.sup.divStandard') }}</el-radio>
            <el-radio :value="SheetPriceImportDiv.Estimate">{{ t('sales.sup.divEstimate') }}</el-radio>
          </el-radio-group>
        </el-form-item>
        <el-form-item :label="t('sales.sup.opType')">
          <el-radio-group v-model="opType">
            <el-radio v-if="canPreflight || canReadPrices" value="preflight">{{ t('价格预检与提交恢复') }}</el-radio>
            <el-radio v-if="canReadPrices" value="history">{{ t('正式价格版本') }}</el-radio>
            <el-radio value="register">{{ t('旧版文件只读预览') }}</el-radio>
            <el-radio value="view">{{ t('sales.sup.refer') }}</el-radio>
          </el-radio-group>
        </el-form-item>
      </el-form>

      <!-- 登録モード：Excel ファイル選択 -->
      <el-form v-if="opType === 'register'" :model="form" label-width="120px" size="small" inline>
        <el-form-item :label="t('sales.sup.filePath')">
          <el-upload
            ref="uploadRef"
            :auto-upload="false"
            :on-change="onFileChange"
            :show-file-list="false"
            accept=".xlsx"
          >
            <el-button v-permission="'erp-sheet-unit-price:import'" :icon="Upload" type="primary">{{ t('sales.sup.selectExcel') }}</el-button>
          </el-upload>
          <span v-if="selectedFile" class="file-name">{{ selectedFile.name }}</span>
        </el-form-item>
      </el-form>

      <!-- 参照モード：得意先・営業担当 -->
      <el-form v-else-if="opType === 'view'" :model="form" label-width="120px" size="small" inline>
        <el-form-item :label="t('sales.term.customer')">
          <el-input v-model="form.customerCd" style="width: 160px" />
        </el-form-item>
        <el-form-item :label="t('sales.term.salesStaff')">
          <el-input v-model="form.salesStaffCd" style="width: 160px" />
        </el-form-item>
        <el-form-item>
          <el-button type="primary" @click="onSearch" :loading="loading">{{ t('sales.btn.show') }}</el-button>
        </el-form-item>
      </el-form>
    </el-card>

    <SheetPricePreflightPanel v-if="opType === 'preflight'" :base-date="form.baseDate" :base-cd="form.baseCd"
      :import-div="form.importDiv ?? SheetPriceImportDiv.Standard" :can-prepare="canPreflight"
      :can-write="canWritePrices" :can-recover="canReadPrices" />
    <SheetPriceHistoryPanel v-else-if="opType === 'history'" :base-date="form.baseDate" :base-cd="form.baseCd"
      :import-div="form.importDiv ?? SheetPriceImportDiv.Standard" />
    <el-card v-else shadow="never">
      <div style="margin-bottom: 8px; display: flex; align-items: center; gap: 12px;">
        <CpTag tone="info">{{ t('sales.list.totalCount', { n: rows.length }) }}</CpTag>
        <el-button @click="reset">{{ t('sales.btn.clear') }}</el-button>
      </div>

      <el-table :data="rows" border stripe size="small" max-height="600" style="width: 100%">
        <el-table-column prop="rowNo" :label="t('sales.list.no')" width="60" align="center" />
        <el-table-column prop="baseCd" :label="t('sales.term.base')" width="80" />
        <el-table-column prop="salesStaffCd" :label="t('sales.term.salesStaff')" width="100" />
        <el-table-column prop="customerCd" :label="t('sales.term.customer')" width="110" />
        <el-table-column prop="customerName" :label="t('sales.term.customer')" min-width="150" />
        <el-table-column prop="sheetFlute" :label="t('sales.sup.flute')" width="70" align="center" />
        <el-table-column prop="paperCdF" :label="t('sales.sup.paper') + '(' + t('sales.sup.front') + ')'" width="100" />
        <el-table-column prop="printCdF" :label="t('sales.sup.print') + '(' + t('sales.sup.front') + ')'" width="100" />
        <el-table-column prop="embossCdF" :label="t('sales.sup.emboss') + '(' + t('sales.sup.front') + ')'" width="110" />
        <el-table-column prop="paperCdC" :label="t('sales.sup.paper') + '(' + t('sales.sup.middle') + ')'" width="100" />
        <el-table-column prop="printCdC" :label="t('sales.sup.print') + '(' + t('sales.sup.middle') + ')'" width="100" />
        <el-table-column prop="embossCdC" :label="t('sales.sup.emboss') + '(' + t('sales.sup.middle') + ')'" width="110" />
        <el-table-column prop="paperCdB" :label="t('sales.sup.paper') + '(' + t('sales.sup.back') + ')'" width="100" />
        <el-table-column prop="printCdB" :label="t('sales.sup.print') + '(' + t('sales.sup.back') + ')'" width="100" />
        <el-table-column prop="embossCdB" :label="t('sales.sup.emboss') + '(' + t('sales.sup.back') + ')'" width="110" />
        <el-table-column prop="unitPrice" :label="t('sales.term.unitPrice')" width="120" align="right">
          <template #default="{ row }">{{ formatNumber(row.unitPrice, 'decimal') }}</template>
        </el-table-column>
        <el-table-column prop="revisionDate" :label="t('sales.sup.revisionDate')" width="110">
          <template #default="{ row }">{{ row.revisionDate?.slice(0, 10) }}</template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, reactive, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { Upload } from '@element-plus/icons-vue'
import CpTag from '@/components/base/CpTag.vue'
import SheetPricePreflightPanel from './SheetPricePreflightPanel.vue'
import SheetPriceHistoryPanel from './SheetPriceHistoryPanel.vue'
import { storedPriceAttempts } from './sheetPriceBatchRecovery'
import { sheetUnitPriceApi } from '@/api/erp/sheetUnitPrice'
import { usePermissionStore } from '@/stores/permission'
import { formatNumber } from '@/utils/format'
import type { SheetUnitPriceDto, SheetPriceQueryDto } from '@/types/erp/sheetUnitPrice'
import { SheetPriceImportDiv } from '@/types/erp/sheetUnitPrice'

const { t } = useI18n()

const permissions = usePermissionStore()
const canPreflight = computed(() => permissions.loaded && permissions.has('erp-sheet-unit-price:import'))
const canReadPrices = computed(() => permissions.loaded && permissions.has('erp-sheet-unit-price:query'))
const canWritePrices = computed(() => canReadPrices.value && permissions.has('erp-sheet-unit-price:edit'))
const opType = ref<'preflight' | 'history' | 'register' | 'view'>(canPreflight.value || canReadPrices.value ? 'preflight' : 'view')
watch([canPreflight, canReadPrices], ([prepare, read], [, previouslyRead]) => {
  if (read && !previouslyRead && opType.value === 'view' && storedPriceAttempts().length) opType.value = 'preflight'
  if (opType.value === 'preflight' && !prepare && !read || opType.value === 'history' && !read) opType.value = 'view'
})
const form = reactive<SheetPriceQueryDto>({
  baseDate: new Date().toISOString().slice(0, 10),
  baseCd: '',
  importDiv: SheetPriceImportDiv.Standard,
})
const rows = ref<SheetUnitPriceDto[]>([])
const loading = ref(false)
const selectedFile = ref<File | null>(null)
const uploadRef = ref()

async function onFileChange(file: { raw: File }) {
  if (!/\.xlsx$/i.test(file.raw.name)) { ElMessage.warning(t('请选择原始 XLSX 文件')); return }
  selectedFile.value = file.raw
  if (!form.baseCd) { ElMessage.warning(t('sales.err.E10022')); return }
  if (!form.baseDate) { ElMessage.warning(t('sales.err.E10022')); return }
  loading.value = true
  try {
    const r = await sheetUnitPriceApi.importExcel(
      file.raw, form.baseDate, form.baseCd, form.importDiv ?? SheetPriceImportDiv.Standard,
    )
    if (r.code === 0 && r.data) {
      if (r.data.errors.length > 0) {
        ElMessage.error(r.data.errors.slice(0, 3).join(' / '))
        rows.value = r.data.rows
        return
      }
      rows.value = r.data.rows
      ElMessage.success(t('{n} 件のデータを取込みました', { n: rows.value.length }))
    }
  } finally {
    loading.value = false
  }
}

async function onSearch() {
  if (!form.baseCd || !form.baseDate) { ElMessage.warning(t('sales.err.E10022')); return }
  loading.value = true
  try {
    const r = await sheetUnitPriceApi.search(form)
    if (r.code === 0 && r.data) {
      rows.value = r.data
      if (r.data.length === 0) ElMessage.info(t('sales.err.E10008'))
    }
  } finally {
    loading.value = false
  }
}

function reset() {
  rows.value = []
  selectedFile.value = null
  form.customerCd = undefined
  form.salesStaffCd = undefined
}
</script>

<style scoped>
.sheet-unit-price { padding: 16px; }
.form-card { margin-bottom: 12px; }
.file-name { margin-left: 12px; color: var(--cp-muted); }
</style>
