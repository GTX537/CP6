<template>
  <div class="wms-inbound-receipt">
    <el-alert v-if="intent.error.value" :title="intent.error.value" type="warning" :closable="false" />
    <el-card v-permission="'wms-inbound-receipt:query'" shadow="never" class="original-receipt">
      <el-form size="small" @submit.prevent="readOriginal">
        <el-form-item :label="readText('requestKey')">
          <el-input v-model="originalKey" maxlength="36" clearable>
            <template #append>
              <el-button native-type="submit" :loading="originalBusy" :disabled="!inboundRequestKey(originalKey)">
                {{ readText('query') }}
              </el-button>
            </template>
          </el-input>
        </el-form-item>
      </el-form>
      <el-alert v-if="originalStatus" :title="readText(originalStatus)" :description="originalResult?.receiptNo" type="info" :closable="false" />
      <el-alert v-if="originalError" :title="readText(originalError)" type="warning" :closable="false" />
    </el-card>
    <InboundPurchaseReceiptPanel v-permission="'wms-inbound-receipt:query'" />
    <el-card shadow="never">
      <template #header><span style="font-weight: 600">{{ t('wms.receipt.title') }}（{{ mode === 'direct' ? t('wms.receipt.modeDirect') : t('wms.receipt.modeRef') }}）</span></template>

      <el-alert v-if="form.receiptNo" :title="form.receiptNo" type="success" :closable="false" />
      <el-form :model="form" label-width="160px" size="small">
        <el-row :gutter="16">
          <el-col :span="8">
            <el-form-item :label="t('wms.receipt.fld.refNo')">
              <el-input v-model="form.inboundNo" :disabled="!!form.inboundNo" :placeholder="t('wms.receipt.fld.refNoHint')">
                <template #append>
                  <el-button @click="loadOrder" :disabled="!form.inboundNo">{{ t('wms.receipt.btn.loadOrder') }}</el-button>
                </template>
              </el-input>
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="t('wms.receipt.fld.sourceType')">
              <el-select v-model="form.sourceType" style="width: 100%">
                <el-option :label="t('wms.receipt.source.purchase')" value="PURCHASE" />
                <el-option :label="t('wms.receipt.source.production')" value="PRODUCTION" />
                <el-option :label="t('wms.receipt.source.rma')" value="RMA" />
                <el-option :label="t('wms.receipt.source.manual')" value="MANUAL" />
              </el-select>
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="t('wms.inbound.fld.inboundWh')" required><el-input v-model="form.warehouseCd" maxlength="10" /></el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="t('wms.receipt.fld.receiveDateTime')">
              <el-date-picker v-model="form.receiveDateTime" type="datetime" value-format="YYYY-MM-DDTHH:mm:ss" style="width: 100%" />
            </el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="t('wms.common.operator')"><el-input v-model="form.operatorCd" maxlength="20" /></el-form-item>
          </el-col>
          <el-col :span="8">
            <el-form-item :label="t('wms.receipt.fld.workOrderNo')"><el-input v-model="form.workOrderNo" maxlength="20" :placeholder="t('wms.receipt.fld.workOrderHint')" /></el-form-item>
          </el-col>
          <el-col :span="24">
            <el-form-item :label="t('wms.common.remarks')"><el-input v-model="form.remarks" type="textarea" :rows="2" /></el-form-item>
          </el-col>
        </el-row>
      </el-form>
    </el-card>

    <el-card shadow="never" style="margin-top: 12px">
      <template #header>
        <div style="display: flex; justify-content: space-between; align-items: center">
          <span style="font-weight: 600">{{ t('wms.common.detail') }}</span>
          <el-button type="primary" size="small" @click="addLine">{{ t('wms.common.addLine') }}</el-button>
        </div>
      </template>

      <el-table :data="form.details" border size="small" max-height="450">
        <el-table-column type="index" :label="t('wms.common.line')" width="60" align="center" />
        <el-table-column :label="t('wms.receipt.col.refLine')" width="80" align="center">
          <template #default="{ row }">{{ row.refOrderLineNo || '—' }}</template>
        </el-table-column>
        <el-table-column :label="t('wms.common.product')" min-width="140">
          <template #default="{ row }"><el-input v-model="row.productCd" maxlength="20" /></template>
        </el-table-column>
        <el-table-column :label="t('wms.common.productName')" min-width="180">
          <template #default="{ row }"><el-input v-model="row.productName" maxlength="100" /></template>
        </el-table-column>
        <el-table-column :label="t('wms.common.lot')" min-width="140">
          <template #default="{ row }"><el-input v-model="row.lotNo" :placeholder="t('wms.receipt.col.lotHint')" maxlength="30" /></template>
        </el-table-column>
        <el-table-column :label="t('wms.receipt.col.receivedQty')" width="130">
          <template #default="{ row }">
            <el-input-number v-model="row.receivedQty" :min="0" :precision="2" controls-position="right" style="width: 100%" />
          </template>
        </el-table-column>
        <el-table-column :label="t('wms.common.unit')" width="80">
          <template #default="{ row }"><el-input v-model="row.unitCd" maxlength="10" /></template>
        </el-table-column>
        <el-table-column :label="t('wms.receipt.col.locCd')" min-width="160">
          <template #default="{ row }"><el-input v-model="row.locationCd" maxlength="30" /></template>
        </el-table-column>
        <el-table-column :label="t('wms.common.unitPrice')" width="120">
          <template #default="{ row }">
            <el-input-number v-model="row.unitPrice" :min="0" :precision="4" controls-position="right" style="width: 100%" />
          </template>
        </el-table-column>
        <el-table-column :label="t('wms.common.expiryDate')" width="160">
          <template #default="{ row }">
            <el-date-picker v-model="row.expiryDate" type="date" value-format="YYYY-MM-DD" style="width: 100%" />
          </template>
        </el-table-column>
        <el-table-column :label="t('wms.common.action')" width="80" fixed="right">
          <template #default="{ $index }">
            <el-button link type="danger" size="small" @click="removeLine($index)">{{ t('wms.common.delete') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
    </el-card>

    <el-affix position="bottom" :offset="0">
      <div class="action-bar">
        <el-button @click="goBack">{{ t('wms.common.back') }}</el-button>
        <el-button v-permission="'wms-inbound-receipt:post'" type="primary" @click="onConfirm" :loading="saving" :disabled="!!form.receiptNo || intent.uncertain.value">{{ t('wms.receipt.btn.confirmReceive') }}</el-button>
      </div>
    </el-affix>
  </div>
</template>

<script setup lang="ts">
import { reactive, computed, ref, watch } from 'vue'
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { useI18n } from 'vue-i18n'
import { inboundReceiptApi } from '@/api/wms/inboundReceipt'
import { inboundOrderApi } from '@/api/wms/inboundOrder'
import type { InboundReceipt, InboundReceiptDetail } from '@/types/wms/wms'
import { inboundRequestKey, matchInboundOriginal, type InboundOriginalMatch } from './inboundOriginalResult'
import InboundPurchaseReceiptPanel from './InboundPurchaseReceiptPanel.vue'

const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const { t: readText } = useI18n({
  useScope: 'local',
  messages: {
    'zh-CN': {
      requestKey: '原收货请求键', query: '查询原结果', DRAFT: '原请求已登记', FENCED: '来源尚未准入',
      UNKNOWN: '结果未知，请继续用原请求键查询', READY: '原请求已准备', POSTED: '原请求已过账',
      REJECTED: '原请求已拒绝', SEALED_NO_EFFECT: '原请求已关闭，未产生库存效果',
      IN_ORIGINAL_NOT_FOUND: '找不到可读取的原收货请求', READ_FAILED: '查询失败，请用原请求键重试',
    },
    'zh-TW': {
      requestKey: '原收貨請求鍵', query: '查詢原結果', DRAFT: '原請求已登記', FENCED: '來源尚未准入',
      UNKNOWN: '結果未知，請繼續使用原請求鍵查詢', READY: '原請求已準備', POSTED: '原請求已過帳',
      REJECTED: '原請求已拒絕', SEALED_NO_EFFECT: '原請求已關閉，未產生庫存效果',
      IN_ORIGINAL_NOT_FOUND: '找不到可讀取的原收貨請求', READ_FAILED: '查詢失敗，請使用原請求鍵重試',
    },
    en: {
      requestKey: 'Original receipt request key', query: 'Check original result', DRAFT: 'Original request registered',
      FENCED: 'Source admission is pending', UNKNOWN: 'Result unknown. Check again with the original request key.',
      READY: 'Original request prepared', POSTED: 'Original request posted', REJECTED: 'Original request rejected',
      SEALED_NO_EFFECT: 'Original request closed without a stock effect',
      IN_ORIGINAL_NOT_FOUND: 'No readable original receipt request', READ_FAILED: 'Lookup failed. Retry with the original request key.',
    },
    ja: {
      requestKey: '元の入庫要求キー', query: '元の結果を確認', DRAFT: '元の要求は登録済みです', FENCED: '入庫元の承認待ちです',
      UNKNOWN: '結果が不明です。元の要求キーで再確認してください。', READY: '準備済みです', POSTED: '計上済みです',
      REJECTED: '元の要求は拒否されました', SEALED_NO_EFFECT: '在庫への反映なしで終了しました',
      IN_ORIGINAL_NOT_FOUND: '閲覧できる元の入庫要求が見つかりません', READ_FAILED: '確認に失敗しました。元の要求キーで再試行してください。',
    },
    ko: {
      requestKey: '원래 입고 요청 키', query: '원래 결과 조회', DRAFT: '원래 요청 등록 완료', FENCED: '입고 출처 승인 대기',
      UNKNOWN: '결과를 알 수 없습니다. 원래 요청 키로 다시 조회하세요.', READY: '원래 요청 준비 완료', POSTED: '입고 반영 완료',
      REJECTED: '원래 요청이 거부되었습니다', SEALED_NO_EFFECT: '재고 변동 없이 종료되었습니다',
      IN_ORIGINAL_NOT_FOUND: '조회할 수 있는 원래 입고 요청이 없습니다', READ_FAILED: '조회에 실패했습니다. 원래 요청 키로 다시 시도하세요.',
    },
  },
})

const originalKey = ref('')
const originalResult = ref<InboundOriginalMatch | null>(null)
const originalStatus = computed(() => originalResult.value?.status ?? null)
const originalError = ref<'IN_ORIGINAL_NOT_FOUND' | 'READ_FAILED' | null>(null)
const originalBusy = ref(false)
let originalSequence = 0
const originalIntent = useOperationsIntent(() => { originalKey.value = ''; clearOriginal() })

function clearOriginal() {
  originalSequence++
  originalResult.value = null
  originalError.value = null
  originalBusy.value = false
}

watch([originalKey, () => route.fullPath], clearOriginal, { flush: 'sync' })

async function readOriginal() {
  const key = inboundRequestKey(originalKey.value)
  if (!key) return
  clearOriginal()
  const request = ++originalSequence
  const identity = originalIntent.capture()
  const current = () => request === originalSequence && inboundRequestKey(originalKey.value) === key && originalIntent.current(identity)
  originalBusy.value = true
  try {
    const result = await inboundReceiptApi.queryOriginal(key)
    if (!current()) return
    originalResult.value = matchInboundOriginal(key, result)
    if (!originalStatus.value) originalError.value = 'READ_FAILED'
  } catch (error) {
    if (!current()) return
    const reason = error as { response?: { data?: { message?: string } } }
    originalError.value = reason.response?.data?.message === 'IN_ORIGINAL_NOT_FOUND' ? 'IN_ORIGINAL_NOT_FOUND' : 'READ_FAILED'
  } finally {
    if (current()) originalBusy.value = false
  }
}


const initialForm = (): InboundReceipt => ({
  sourceType: 'PURCHASE',
  receiveDateTime: new Date().toISOString().slice(0, 19),
  warehouseCd: '', status: 0, details: [],
})

const form = reactive<InboundReceipt>(initialForm())
let reads = 0, revision = 0
watch(form, () => { revision++ }, { deep: true, flush: 'sync' })
function resetForm() { for (const key of Object.keys(form)) delete (form as any)[key]; Object.assign(form, initialForm()) }
const intent = useOperationsIntent(() => { reads++; resetForm() })
const saving = intent.busy
const mode = computed(() => (form.inboundNo ? 'order' : 'direct'))

function addLine() {
  form.details.push({ lineNo: form.details.length + 1, productCd: '', lotNo: '', receivedQty: 0, locationCd: '' } as InboundReceiptDetail)
}
function removeLine(idx: number) {
  form.details.splice(idx, 1)
  form.details.forEach((d, i) => (d.lineNo = i + 1))
}

async function loadOrder() {
  if (!form.inboundNo || saving.value || form.receiptNo) return
  const token = intent.capture(), id = ++reads, edit = revision, no = form.inboundNo
  try {
    const res = await inboundOrderApi.get(no)
    if (!intent.current(token) || id !== reads || edit !== revision || no !== form.inboundNo) return
    const order = res.data
    if (order.status !== 1 && order.status !== 2) {
      ElMessage.warning(t('wms.receipt.msg.invalidStatus'))
      return
    }
    form.warehouseCd = order.warehouseCd
    form.sourceType = 'PURCHASE'
    form.details = order.details
      .filter(d => Number(d.expectedQty) - Number(d.receivedQty || 0) > 0)
      .map((d, i) => ({
        lineNo: i + 1, refOrderLineNo: d.lineNo,
        productCd: d.productCd, productName: d.productName,
        lotNo: d.lotNo || '',
        receivedQty: Number(d.expectedQty) - Number(d.receivedQty || 0),
        unitCd: d.unitCd, locationCd: d.expectedLocationCd || '',
        unitPrice: d.unitPrice,
      } as InboundReceiptDetail))
    ElMessage.success(t('wms.receipt.msg.loadOk', { n: form.details.length }))
  } catch { if (intent.current(token) && id === reads) ElMessage.warning(t('読込できませんでした。権限と対象を確認してください。')) }
}

async function onConfirm() {
  if (form.details.length === 0) { ElMessage.warning(t('wms.inbound.msg.noDetail')); return }
  if (!form.warehouseCd) { ElMessage.warning(t('wms.common.required')); return }
  for (const d of form.details) {
    if (!d.productCd || !d.locationCd || d.receivedQty <= 0) {
      ElMessage.warning(t('wms.receipt.msg.requireAll'))
      return
    }
  }
  if (form.receiptNo) return
  const token = intent.begin(); if (!token) return
  const draft = JSON.parse(JSON.stringify(form)) as InboundReceipt
  try {
    const res = await inboundReceiptApi.confirm(draft)
    if (!intent.current(token)) return
    form.receiptNo = res.data.receiptNo; form.status = 1
    ElMessage.success(`${t('wms.common.success')}: ${res.data.receiptNo}`)
    // Keep the confirmed receipt number visible, even if the user has edited a new draft.
  } catch (e) { intent.failed(token, e) } finally { intent.finish(token) }
}

function goBack() { router.back() }

watch(() => route.query.inboundNo, async (no) => {
  intent.invalidate(); reads++; resetForm()
  if (typeof no === 'string' && no) { form.inboundNo = no; await loadOrder() }
}, { immediate: true })
</script>

<style scoped>
.wms-inbound-receipt { padding: 16px; padding-bottom: 60px; }
.original-receipt { margin-bottom: 12px; }
.action-bar { background: var(--cp-card); border-top: 1px solid var(--cp-line-soft); padding: 12px 16px; text-align: right; }
.action-bar > * { margin-left: 8px; }
</style>
