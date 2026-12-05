<template>
  <el-card shadow="never">
    <form class="criteria" @submit.prevent="query(1)">
      <label>{{ t('法人标识') }} <input v-model.trim="legalEntityKey" maxlength="64" required></label>
      <label>{{ t('sales.term.customer') }} <input v-model.trim="customerCd" maxlength="20"></label>
      <label>{{ t('sales.term.salesStaff') }} <input v-model.trim="salesStaffCd" maxlength="20"></label>
      <button type="submit" :disabled="!ready || busy">{{ t('查询正式价格') }}</button>
    </form>
    <form class="criteria" @submit.prevent="readVersion()">
      <label>{{ t('价格标识') }} <input v-model.trim="priceId" maxlength="36" required></label>
      <label>{{ t('版本') }} <input v-model.trim="versionNo" maxlength="19" required></label>
      <button :disabled="!priceId || !versionNo || busy">{{ t('读取准确历史版本') }}</button>
    </form>
    <p v-if="error" role="alert">{{ t(error) }}</p>
    <div v-if="result" aria-live="polite">
      <table v-if="result.items.length" class="prices">
        <thead><tr><th>{{ t('价格标识') }}</th><th>{{ t('sales.term.customer') }}</th><th>{{ t('sales.sup.flute') }}</th>
          <th>{{ t('sales.sup.paper') }}</th><th>{{ t('sales.sup.revisionDate') }}</th><th>{{ t('sales.term.unitPrice') }}</th>
          <th>{{ t('版本') }}</th><th>{{ t('状态') }}</th></tr></thead>
        <tbody><tr v-for="item in result.items" :key="item.priceId">
          <td>{{ item.priceId }}</td><td>{{ item.price?.version.fullKey.customerCd }}</td><td>{{ item.price?.version.fullKey.sheetFlute }}</td>
          <td>{{ composition(item.price) }}</td><td>{{ item.price?.version.businessRevisionDate }}</td><td>{{ amount(item.price) }}</td>
          <td><button v-if="item.price" type="button" @click="inspect(item.price)">{{ item.price.version.reference.versionNo }}</button></td>
          <td>{{ state(item.state) }}</td>
        </tr></tbody>
      </table>
      <p v-else>{{ t('此范围无可披露的正式价格') }}</p>
      <section v-if="result.legacyItems.length">
        <h3>{{ t('旧价格原件（适用性未证）') }}</h3>
        <ul><li v-for="(item, index) in result.legacyItems" :key="index">
          {{ item.fullKey.customerCd }} · {{ item.fullKey.sheetFlute }} · {{ compositionKey(item.fullKey) }} ·
          {{ item.rawRevisionDate }} · {{ item.unitPrice }}
        </li></ul>
      </section>
      <button type="button" :disabled="page <= 1 || busy" @click="query(page - 1)">{{ t('上一页') }}</button>
      <button type="button" :disabled="page * pageSize >= Math.max(result.total, result.legacyTotal) || busy" @click="query(page + 1)">{{ t('下一页') }}</button>
    </div>
    <dl v-if="original" class="criteria" aria-live="polite">
      <div><dt>{{ t('价格标识') }}</dt><dd>{{ original.version.reference.priceId }}</dd></div>
      <div><dt>{{ t('版本') }}</dt><dd>{{ original.version.reference.versionNo }}</dd></div>
      <div><dt>{{ t('sales.sup.revisionDate') }}</dt><dd>{{ original.version.businessRevisionDate }}</dd></div>
      <div><dt>{{ t('sales.sup.paper') }}</dt><dd>{{ composition(original) }}</dd></div>
      <div><dt>{{ t('sales.term.unitPrice') }}</dt><dd>{{ amount(original) }}</dd></div>
      <div><dt>{{ t('当前价格控制') }}</dt><dd>{{ state(original.currentControl?.state ?? 'UNKNOWN') }}</dd></div>
    </dl>
  </el-card>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { sheetPricePreflightApi } from '@/api/erp/sheetPricePreflight'
import type { PriceHistoryRead, PriceQueryResult } from '@/api/erp/sheetPricePreflight'
import { exactPriceFields } from './sheetPriceObservation'

const props = defineProps<{ baseCd: string; baseDate: string; importDiv: number }>()
const { t } = useI18n()
const legalEntityKey = ref('')
const customerCd = ref('')
const salesStaffCd = ref('')
const priceId = ref('')
const versionNo = ref('')
const ready = computed(() => !!(props.baseCd && props.baseDate && legalEntityKey.value))
const pageSize = 50
const page = ref(1)
const busy = ref(false)
const error = ref('')
const result = ref<PriceQueryResult>()
const original = ref<PriceHistoryRead>()
let generation = 0

function reset() { generation++; busy.value = false; error.value = ''; result.value = undefined; original.value = undefined }
function changeVersion() { generation++; original.value = undefined; busy.value = false; error.value = '' }
watch(() => [props.baseCd, props.baseDate, props.importDiv, legalEntityKey.value, customerCd.value, salesStaffCd.value], reset, { flush: 'sync' })
watch([priceId, versionNo], changeVersion, { flush: 'sync' })
onMounted(() => window.addEventListener(AUTH_EVENT, reset))
onBeforeUnmount(() => { reset(); window.removeEventListener(AUTH_EVENT, reset) })

async function load<T>(read: () => Promise<T>, apply: (value: T) => void) {
  const request = ++generation
  const stamp = identityStamp()
  const ongoing = () => request === generation && stamp === identityStamp()
  busy.value = true
  error.value = ''
  try {
    const value = await read()
    if (ongoing()) apply(value)
  } catch {
    if (ongoing()) error.value = '当前无法读取价格原件'
  } finally {
    if (ongoing()) busy.value = false
  }
}

async function query(next: number) {
  if (!ready.value) return
  const request = { legalEntityKey: legalEntityKey.value, baseCd: props.baseCd, basisDate: props.baseDate,
    importDiv: props.importDiv, customerCd: customerCd.value || undefined, salesStaffCd: salesStaffCd.value || undefined,
    page: next, pageSize }
  original.value = undefined
  await load(() => sheetPricePreflightApi.query(request), value => {
    if (value.code === 0 && value.data) { result.value = value.data; page.value = next }
    else error.value = '当前无法读取价格原件'
  })
}

async function readVersion(expectedDigest = '') {
  const ref = { priceId: priceId.value.toLowerCase(), versionNo: versionNo.value, contentDigest: expectedDigest }
  original.value = undefined
  await load(() => sheetPricePreflightApi.version(ref), value => {
    const fields = expectedDigest ? ['priceId', 'versionNo', 'contentDigest'] : ['priceId', 'versionNo']
    if (value.code === 0 && value.data && exactPriceFields(ref, value.data.version?.reference, fields)) original.value = value.data
    else error.value = '当前无法读取价格原件'
  })
}

function inspect(row: PriceHistoryRead) {
  priceId.value = row.version.reference.priceId
  versionNo.value = row.version.reference.versionNo
  void readVersion(row.version.reference.contentDigest)
}

function amount(row: PriceHistoryRead | null) {
  return row ? `${row.version.unitPrice} ${row.version.profile.currency.code} / ${row.version.profile.measureUnit.unitKey}` : '—'
}
function compositionKey(key: PriceHistoryRead['version']['fullKey']) {
  return [[key.paperCdF, key.printCdF, key.embossCdF], [key.paperCdC, key.printCdC, key.embossCdC],
    [key.paperCdB, key.printCdB, key.embossCdB]].map(layer => layer.join(' / ')).join(' · ')
}
const composition = (row: PriceHistoryRead | null) => row ? compositionKey(row.version.fullKey) : '—'
const state = (value: string) => t(({ ACTIVE: '生效', RETIRED: '已停用', CONFLICT: '版本冲突', UNKNOWN: '未确认' })[value] ?? value)
</script>

<style scoped>
.criteria { display: flex; flex-wrap: wrap; gap: 12px; margin-block: 10px; }
.prices { border-collapse: collapse; margin-block: 12px; }
th, td { border: 1px solid var(--el-border-color); padding: 6px 8px; text-align: start; }
dd { margin-inline-start: 0; }
</style>
