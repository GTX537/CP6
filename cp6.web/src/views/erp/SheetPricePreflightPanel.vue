<template>
  <el-card shadow="never" class="preflight">
    <form class="criteria" @submit.prevent="loadProfiles">
      <label>{{ tr('法人标识') }} <input v-model="legalEntityKey" required maxlength="64"></label>
      <button type="submit" :disabled="busy || !contextReady">{{ tr('读取价格 Profile') }}</button>
      <label v-if="metadata?.profiles.length">
        {{ tr('价格 Profile') }}
        <select v-model="selectedIndex">
          <option :value="-1" disabled>{{ tr('请选择准确版本') }}</option>
          <option v-for="(choice, index) in metadata.profiles" :key="choice.profileRef.digest" :value="index">
            {{ choice.profileRef.profileId }} · {{ choice.profileRef.revision }} · {{ choice.currency.code }} / {{ choice.measureUnit.unitKey }}
          </option>
        </select>
      </label>
    </form>

    <dl v-if="profile" class="policy">
      <div><dt>{{ tr('币种') }}</dt><dd>{{ profile.currency.code }}</dd></div>
      <div><dt>{{ tr('计价单位') }}</dt><dd>{{ profile.measureUnit.unitKey }}</dd></div>
      <div><dt>{{ tr('输出单位') }}</dt><dd>{{ profile.outputUnitPolicy.unitKey ?? profile.outputUnitPolicy.reason }}</dd></div>
      <div><dt>{{ tr('数量范围') }}</dt><dd>{{ quantityPolicy }}</dd></div>
      <div><dt>{{ tr('有效期') }}</dt><dd>{{ baseDate }} ～ {{ profile.windowPolicy.fixedEnd ?? tr('开放结束日') }}</dd></div>
      <div><dt>{{ tr('零价政策') }}</dt><dd>{{ profile.zeroPolicy.allowZero ? tr('零价须填写理由') : tr('禁止零价') }}</dd></div>
    </dl>

    <fieldset class="criteria">
      <legend>{{ tr('预检方式') }}</legend>
      <label><input v-model="mode" type="radio" value="file"> {{ tr('上传原件') }}</label>
      <label><input v-model="mode" type="radio" value="manual"> {{ tr('手工录入') }}</label>
    </fieldset>
    <div v-if="mode === 'file'">
      <label>{{ tr('选择 FILE 已登记原件的同一 XLSX 文件') }} <input :key="fileInputKey" type="file" accept=".xlsx" @change="chooseFile"></label>
    </div>
    <div v-else>
      <label>{{ tr('手工录入理由') }} <input v-model="manualReason" maxlength="500"></label>
      <button type="button" @click="addRow">{{ tr('添加行') }}</button>
      <div class="row-scroll">
        <table v-if="manualRows.length">
          <thead><tr><th v-for="field in sheetPriceFields" :key="field">{{ fieldLabel(field) }}</th><th>{{ tr('操作') }}</th></tr></thead>
          <tbody>
            <tr v-for="(row, index) in manualRows" :key="row.rowId">
              <td v-for="field in sheetPriceFields" :key="field">
                <input v-model="row[field]" :aria-label="`${index + 1} ${fieldLabel(field)}`" :maxlength="field === 'unitPrice' ? 16 : field === 'sheetFlute' ? 4 : 20">
              </td>
              <td><button type="button" @click="removeRow(index)">{{ tr('删除') }}</button></td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
    <p>
      <button type="button" :disabled="!canPreview || busy" @click="preview">{{ tr('运行只读预检') }}</button>
      <button type="button" @click="clearDraft">{{ tr('清空预检') }}</button>
    </p>
    <p v-if="errorCode" role="alert">{{ issueLabel(errorCode) }}</p>
    <ul v-if="metadata?.issues.length" aria-live="polite">
      <li v-for="issue in metadata.issues" :key="issue.code">{{ issueLabel(issue.code) }}</li>
    </ul>
    <section v-if="observation" aria-live="polite">
      <h3>{{ draftChanged ? tr('草稿已变更，请重新预检') : observation.status === 'READY' ? tr('预检通过') : tr('预检未通过') }}</h3>
      <p v-if="observation.file">{{ observation.file.sheetName }}</p>
      <ul v-if="observation.issues.some(issue => !issue.rowKey)">
        <li v-for="(issue, index) in observation.issues.filter(value => !value.rowKey)" :key="index">
          {{ issue.sourceLine ?? '' }} {{ issueLabel(issue.code) }}
        </li>
      </ul>
      <div class="row-scroll">
        <table v-if="observation.rows.length">
          <thead><tr><th>{{ tr('行') }}</th><th v-for="field in sheetPriceFields" :key="field">{{ fieldLabel(field) }}</th>
            <th>{{ tr('精确产品') }}</th><th>{{ tr('零价理由') }}</th><th>{{ tr('校验结果') }}</th></tr></thead>
          <tbody>
            <tr v-for="(row, index) in observation.rows" :key="`${row.rowKey}-${index}`">
              <td>{{ row.sourceLine ?? index + 1 }}</td>
              <td v-for="(cell, i) in row.rawValues" :key="i">{{ cell ?? '' }}</td>
              <td>
                <select v-if="profile?.productPolicy.mode === 'SPECIFIC_PRODUCT'" :value="products[row.rowKey] ?? -1"
                  :aria-label="`${row.rowKey} ${tr('精确产品')}`" @change="setProduct(row.rowKey, $event)">
                  <option :value="-1">{{ tr('请选择准确版本') }}</option>
                  <option v-for="(product, productIndex) in profile.productPolicy.allowedProducts" :key="product.reference.digest" :value="productIndex">
                    {{ product.productCode }} · {{ product.reference.id }} · {{ product.reference.version }}
                  </option>
                </select>
              </td>
              <td>
                <input v-if="profile?.zeroPolicy.allowZero && /^0+(?:\.0+)?$/.test(row.rawValues[12] ?? '')" v-model="reasons[row.rowKey]"
                  :aria-label="`${row.rowKey} ${tr('零价理由')}`" maxlength="500">
              </td>
              <td>
                <ul v-if="row.issues.length"><li v-for="(issue, i) in row.issues" :key="i">
                  {{ fieldLabel(issue.path) }} {{ issueLabel(issue.code) }}
                </li></ul>
                <span v-else>{{ classificationLabel(row.classification) }}</span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </section>
  </el-card>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { sheetPriceFields, sheetPricePreflightApi } from '@/api/erp/sheetPricePreflight'
import type { ManualPriceRow, MetadataRead, PriceContext, PricePreview, PriceSelection, PriceSupplement } from '@/api/erp/sheetPricePreflight'
import { exactPriceFields } from './sheetPriceObservation'

const props = defineProps<{ baseCd: string; baseDate: string; importDiv: number }>()
const { t: tr } = useI18n()
const mode = ref<'file' | 'manual'>('file')
const legalEntityKey = ref('')
const selectedIndex = ref(-1)
const metadata = ref<MetadataRead>()
const observation = ref<PricePreview>()
const upload = ref<File>()
const fileInputKey = ref(0)
const products = reactive<Record<string, number>>({})
const reasons = reactive<Record<string, string>>({})
const manualReason = ref('')
const manualRows = ref<ManualPriceRow[]>([])
const busy = ref(false)
const draftChanged = ref(false)
const errorCode = ref('')
let generation = 0
let identity = ''

const context = computed<PriceContext>(() => ({ legalEntityKey: legalEntityKey.value.trim(), baseCd: props.baseCd,
  baseDate: props.baseDate, importDiv: props.importDiv, formatVersion: 'PRICE-13-XLSX-1' }))
const contextReady = computed(() => !!(context.value.legalEntityKey && props.baseCd && props.baseDate))
const profile = computed(() => metadata.value?.profiles[selectedIndex.value])
const canPreview = computed(() => contextReady.value && !!profile.value &&
  (mode.value === 'file' ? !!upload.value : manualRows.value.length > 0 && !!manualReason.value.trim()))
const quantityPolicy = computed(() => {
  const quantity = profile.value?.quantityPolicy
  if (!quantity) return ''
  if (quantity.mode === 'ALL_POSITIVE') return `${tr('所有正数量')} · ${quantity.outputQuantityUnitKey} · ${quantity.reason}`
  const intervals = quantity.intervals.map(x => `[${x.minInclusive}, ${x.maxExclusive ?? '∞'})`).join(' · ')
  return `${intervals} ${quantity.outputQuantityUnitKey}`
})

const scopeFields = ['legalEntityKey', 'baseCd', 'importDiv'] as const
const profileFields = ['profileId', 'revision', 'digest'] as const
function contextMatches(request: PriceContext, response: MetadataRead | PricePreview) {
  return exactPriceFields(request, response.scope, scopeFields) && exactPriceFields(request, response, ['baseDate', 'formatVersion'])
}

function invalidate(clearObservation = true) {
  generation++
  busy.value = false
  errorCode.value = ''
  draftChanged.value = !clearObservation
  if (clearObservation) observation.value = undefined
}

function clearSupplements() {
  Object.keys(products).forEach(key => delete products[key])
  Object.keys(reasons).forEach(key => delete reasons[key])
}

function clearFile() { upload.value = undefined; fileInputKey.value++ }

function clearDraft() {
  invalidate()
  clearSupplements()
  clearFile()
  manualRows.value = []
  manualReason.value = ''
}

function clearContext() {
  clearDraft()
  metadata.value = undefined
  selectedIndex.value = -1
}

watch(context, clearContext, { flush: 'sync' })
watch(mode, clearDraft, { flush: 'sync' })
watch(selectedIndex, () => { invalidate(); clearSupplements() }, { flush: 'sync' })
watch([manualRows, manualReason], () => invalidate(), { deep: true, flush: 'sync' })
watch([products, reasons], () => invalidate(false), { deep: true, flush: 'sync' })

function onIdentity() {
  const next = identityStamp()
  if (next !== identity) { identity = next; clearContext() }
}
function onStorage(event: StorageEvent) { if (event.storageArea === localStorage) onIdentity() }
onMounted(() => { identity = identityStamp(); window.addEventListener(AUTH_EVENT, onIdentity); window.addEventListener('storage', onStorage) })
onBeforeUnmount(() => { generation++; window.removeEventListener(AUTH_EVENT, onIdentity); window.removeEventListener('storage', onStorage) })

function chooseFile(event: Event) {
  invalidate()
  clearSupplements()
  upload.value = (event.target as HTMLInputElement).files?.[0]
  if (upload.value && !/\.xlsx$/i.test(upload.value.name)) {
    clearFile()
    errorCode.value = 'UNSUPPORTED_FORMAT'
  }
}

function addRow() {
  manualRows.value.push({ rowId: crypto.randomUUID(), salesStaffCd: '', customerCd: '', sheetFlute: '',
    paperCdF: '', printCdF: '', embossCdF: '', paperCdC: '', printCdC: '', embossCdC: '',
    paperCdB: '', printCdB: '', embossCdB: '', unitPrice: '' })
}

function removeRow(index: number) {
  const row = manualRows.value[index]
  if (!row) return
  manualRows.value.splice(index, 1)
  delete products[`M:${row.rowId}`]
  delete reasons[`M:${row.rowId}`]
}

function setProduct(key: string, event: Event) {
  const option = Number((event.target as HTMLSelectElement).value)
  if (option >= 0) products[key] = option
  else delete products[key]
}

async function run<T>(request: () => Promise<T>, apply: (result: T) => void) {
  const id = ++generation
  const stamp = identityStamp()
  const current = () => id === generation && stamp === identityStamp()
  busy.value = true
  errorCode.value = ''
  try {
    const result = await request()
    if (current()) apply(result)
  } catch (failure: unknown) {
    if (current()) {
      const error = failure as { response?: { data?: { message?: unknown } } }
      const code = error.response?.data?.message
      errorCode.value = typeof code === 'string' ? code : 'PRICE_PREVIEW_REQUEST_FAILED'
    }
  } finally {
    if (current()) busy.value = false
  }
}

async function loadProfiles() {
  const input = { ...context.value }
  metadata.value = undefined
  selectedIndex.value = -1
  invalidate()
  clearSupplements()
  await run(() => sheetPricePreflightApi.metadata(input), result => {
    const data = result.data
    if (result.code !== 0 || !data || !contextMatches(input, data) ||
      !exactPriceFields(data, data, ['contextId', 'contextDigest', 'expiresAt']) || !exactPriceFields(data.scope, data.scope, ['tenantId'])) {
      errorCode.value = 'PRICE_RESPONSE_MISMATCH'
      return
    }
    metadata.value = data
  })
}

async function preview() {
  const source = metadata.value
  const chosen = profile.value
  if (!source || !chosen || !canPreview.value) return
  const input = { ...context.value }
  const rowKeys = mode.value === 'file' ? observation.value?.rows.map(row => row.rowKey) ?? [] : manualRows.value.map(row => `M:${row.rowId}`)
  const rowSupplements: PriceSupplement[] = []
  for (const rowKey of new Set(rowKeys)) {
    const selection = chosen.productPolicy.allowedProducts[products[rowKey] ?? -1]?.reference ?? null
    const zeroReason = reasons[rowKey]?.trim() || null
    if (selection || zeroReason) rowSupplements.push({ rowKey, productReference: selection, zeroReason })
  }
  const selection: PriceSelection = { contextId: source.contextId, contextDigest: source.contextDigest,
    profileRef: chosen.profileRef, rowSupplements }
  const send = mode.value === 'file' && upload.value
    ? () => sheetPricePreflightApi.file(input, selection, upload.value!)
    : () => sheetPricePreflightApi.manual(input, selection, manualReason.value.trim(), manualRows.value.map(row => ({ ...row })))
  await run(send, result => {
    const data = result.data
    const snapshot = data?.supplementSnapshot
    if (result.code !== 0 || !data || !contextMatches(input, data) || !exactPriceFields(data.scope, source.scope, ['tenantId']) ||
      !snapshot || !exactPriceFields(snapshot.metadataContext, source, ['contextId', 'contextDigest']) ||
      !exactPriceFields(data, data, ['previewId', 'previewDigest']) || (data.status === 'READY' || snapshot.profileSnapshot !== null) &&
        !exactPriceFields(snapshot.profileSnapshot?.profileRef, chosen.profileRef, profileFields)) {
      errorCode.value = 'PRICE_RESPONSE_MISMATCH'
      return
    }
    observation.value = data
    draftChanged.value = false
  })
}

const names: Record<string, string> = {
  salesStaffCd: '销售担当', customerCd: '客户', sheetFlute: '楞型', paperCdF: '面纸', printCdF: '面层印刷', embossCdF: '面层压纹',
  paperCdC: '芯纸', printCdC: '芯层印刷', embossCdC: '芯层压纹', paperCdB: '背纸', printCdB: '背层印刷', embossCdB: '背层压纹',
  unitPrice: '单价', productReference: '精确产品', zeroReason: '零价理由', fullKey: '业务键', rowSupplements: '逐行补充',
}
const fieldLabel = (field: string) => names[field] ? tr(names[field]) : field
const classificationLabel = (classification: string) => tr(({ CREATE: '新增候选', REPLACE: '替换候选', ERROR: '待修正' })[classification] ?? classification)
const messages: Record<string, string> = {
  UNSUPPORTED_FORMAT: '请选择原始 XLSX 文件', FILE_FORMAT_INVALID: '无法读取 XLSX 工作簿',
  ACTIVE_CONTENT_FORBIDDEN: '文件含宏、外链或其他活动内容', FILE_BUDGET_EXCEEDED: '文件超过预检资源预算',
  FILE_SIZE_LIMIT: '文件超过原件大小限制', FILE_ORIGINAL_NOT_FOUND: '找不到当前有权使用的准确 FILE 原件',
  FILE_CONTENT_NOT_AVAILABLE: 'FILE 原件尚不可用', FILE_POLICY_UNPROVEN: '文件预检政策尚未确认',
  PROFILE_UNPROVEN: '当前范围没有已确认的价格 Profile', PROFILE_SOURCE_UNPROVEN: '价格 Profile 的来源版本尚未确认',
  PROFILE_VERSION_AMBIGUOUS: '同一 Profile 存在多个当前版本', METADATA_CONTEXT_STALE: '元数据已变更或过期，请重新读取价格 Profile',
  ROW_SUPPLEMENT_MISMATCH: '逐行补充与原行不匹配', PRODUCT_SELECTION_REQUIRED: '请选择准确产品版本',
  PRODUCT_SCOPE_MISMATCH: '产品版本超出所选 Profile', ZERO_REASON_REQUIRED: '请填写零价理由',
  ZERO_PRICE_FORBIDDEN: '所选 Profile 禁止零价', ZERO_REASON_NOT_APPLICABLE: '非零价格不接受零价理由',
  MASTER_UNPROVEN: '缺少当前有效的主数据证据', FIELD_REQUIRED: '必填字段缺失', FIELD_FORMAT_INVALID: '字段格式或长度无效',
  PRICE_AMOUNT_INVALID: '单价须为非负十进制数，最多十一位整数和四位小数', FORMULA_FORBIDDEN: '请提供单元格原值，公式不会执行',
  HEADER_MISMATCH: '首工作表必须按原顺序包含完整十三列表头', COLUMN_COUNT_INVALID: '数据行包含额外列',
  DUPLICATE_ROW_KEYS: '完整业务键重复', MANUAL_REASON_REQUIRED: '请填写手工录入理由', ROWS_REQUIRED: '缺少数据行',
  PRICE_PREVIEW_INPUT_INVALID: '预检请求包含缺失或重复字段',
  PRICE_RESPONSE_MISMATCH: '返回内容与当前预检不一致，请重试', PRICE_PREVIEW_REQUEST_FAILED: '预检请求失败',
}
const issueLabel = (code: string) => messages[code] ? tr(messages[code]) : `${tr('预检请求失败')} (${code})`
</script>

<style scoped>
.preflight { margin-bottom: 12px; }
.criteria, .policy { display: flex; align-items: end; flex-wrap: wrap; gap: 12px; margin-block: 12px; }
.policy dt { color: var(--cp-muted); }
.policy dd { margin-inline-start: 0; }
.row-scroll { max-width: 100%; overflow-x: auto; margin-block: 8px; }
table { border-collapse: collapse; }
th, td { border: 1px solid var(--el-border-color); padding: 6px; text-align: start; white-space: nowrap; }
td input { width: 7rem; }
td ul { margin: 0; padding-inline-start: 1rem; }
button + button { margin-inline-start: 8px; }
</style>
