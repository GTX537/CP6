<template>
  <el-dialog :model-value="true" :title="labels.title" width="820" @update:model-value="close">
    <el-space wrap>
      <el-button :loading="busy" :disabled="!!pending" @click="capture">{{ labels.capture }}</el-button>
      <el-input v-model="originalId" :aria-label="labels.previous" :placeholder="labels.previous"
        :disabled="busy || !!pending" />
      <el-button :disabled="busy || !stockCutId(originalId)" @click="recover">{{ labels.recover }}</el-button>
      <el-button v-if="canRetry" :disabled="busy" @click="retry">{{ labels.retry }}</el-button>
      <el-button v-if="page" :disabled="busy" @click="download">{{ labels.download }}</el-button>
    </el-space>
    <p v-if="notice" role="status">{{ notice }}</p>
    <template v-if="page">
      <p v-if="page.manifest.coverage === 'UNKNOWN'" role="status">{{ labels.unknown }}</p>
      <el-table :data="page.facts" size="small" max-height="440">
        <el-table-column prop="kind" :label="labels.kind" width="145" />
        <el-table-column :label="labels.detail">
          <template #default="{ row }"><pre class="stock-fact">{{ row[row.kind.toLowerCase()] }}</pre></template>
        </el-table-column>
      </el-table>
      <el-button v-if="page.nextCursor" :disabled="busy" @click="nextPage">{{ labels.next }}</el-button>
    </template>
  </el-dialog>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp } from '@/auth/identity'
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import { stockCutApi, type StockCutIntent, type StockCutPage } from '@/api/wms/stockSourceCuts'
import { matchesStockCutPage, stockCutId } from './stockSourceCutPage'
import { stockSourceCutMessages } from './stockSourceCutMessages'

const props = defineProps<{ poolId: string }>()
const emit = defineEmits<{ close: [] }>()
const { locale } = useI18n()
const labels = computed(() => stockSourceCutMessages[locale.value as keyof typeof stockSourceCutMessages] ??
  stockSourceCutMessages['zh-CN'])
const pool = props.poolId
const storageKey = 'cp6.stock.snapshot.' + pool
const page = ref<StockCutPage | null>(null)
const originalId = ref('')
const saved = load()
const pending = ref<StockCutIntent | null>(saved?.request ?? null)
const canRetry = ref(saved?.canRetry ?? false)
const failed = ref(!!saved)
const controls = useOperationsIntent(() => {
  sessionStorage.removeItem(storageKey)
  page.value = null
  pending.value = null
  canRetry.value = false
  originalId.value = ''
  emit('close')
})
const { busy } = controls
const notice = computed(() => {
  if (!failed.value) return ''
  if (canRetry.value) return labels.value.rolledBack
  return pending.value ? labels.value.pending : labels.value.failed
})
if (pending.value) originalId.value = pending.value.cutId

function load() {
  const saved = sessionStorage.getItem(storageKey)
  if (!saved) return null
  try {
    const record = JSON.parse(saved)
    const request = record?.request
    if (record?.identity === identityStamp() && stockCutId(request?.cutId) &&
      Array.isArray(request?.poolIds) && request.poolIds.length === 1 && request.poolIds[0] === pool &&
      Object.hasOwn(request, 'requestedUse') && request.requestedUse === null)
      return { request: request as StockCutIntent, canRetry: record.canRetry === true }
  } catch {
    // 无法解析的记录不能用于重放。
  }
  sessionStorage.removeItem(storageKey)
  return null
}

function requestFor(cutId: string): StockCutIntent {
  return { cutId, poolIds: [pool], requestedUse: null }
}

function clearPending() {
  pending.value = null
  canRetry.value = false
  sessionStorage.removeItem(storageKey)
}

function remember(request: StockCutIntent, retryable: boolean) {
  sessionStorage.setItem(storageKey, JSON.stringify({ identity: identityStamp(), request, canRetry: retryable }))
  pending.value = request
  canRetry.value = retryable
}

async function show(request: StockCutIntent, submit: boolean, index = 0, cursor: string | null = null, digest?: string) {
  const stamp = controls.begin()
  if (!stamp) return
  failed.value = false
  if (index === 0) page.value = null
  try {
    const response = submit ? await stockCutApi.capture(request) : await stockCutApi.read(pool, request.cutId, cursor)
    if (!controls.current(stamp)) return
    if (response.code !== 0 || !matchesStockCutPage(response.data, request, index, cursor, digest)) {
      page.value = null
      failed.value = true
      return
    }
    page.value = response.data
    originalId.value = request.cutId
    if (pending.value?.cutId === request.cutId) clearPending()
  } catch (error) {
    if (!controls.current(stamp)) return
    const response = (error as { response?: { status?: number; data?: { message?: string } } })?.response
    const status = response?.status
    if (submit && status === 503 && response?.data?.message === 'TECHNICAL_RETRY')
      remember(request, true)
    else if (submit && status && status >= 400 && status < 500 && status !== 408)
      clearPending()
    page.value = null
    failed.value = true
  } finally {
    controls.finish(stamp)
  }
}

function capture() {
  if (pending.value || busy.value) return
  const request = requestFor(crypto.randomUUID())
  remember(request, false)
  originalId.value = request.cutId
  void show(request, true)
}

function recover() {
  const cut = stockCutId(originalId.value)
  if (cut) void show(pending.value ?? requestFor(cut), false)
}

function retry() {
  const request = pending.value
  if (!request || !canRetry.value || busy.value) return
  remember(request, false)
  void show(request, true)
}

function nextPage() {
  const current = page.value
  if (current?.nextCursor)
    void show(requestFor(current.manifest.cutId), false, current.index + 1, current.nextCursor, current.manifest.contentDigest)
}

async function download() {
  const original = page.value
  if (!original) return
  const stamp = controls.begin()
  if (!stamp) return
  failed.value = false
  try {
    const blob = await stockCutApi.download(pool, original.manifest.cutId)
    if (!controls.current(stamp) || page.value !== original) return
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = 'stock-history.csv'
    link.click()
    setTimeout(() => URL.revokeObjectURL(url), 0)
  } catch {
    if (controls.current(stamp)) {
      page.value = null
      failed.value = true
    }
  } finally {
    controls.finish(stamp)
  }
}

function close(value: boolean) {
  if (!value) emit('close')
}
</script>

<style scoped>
.stock-fact { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
</style>
