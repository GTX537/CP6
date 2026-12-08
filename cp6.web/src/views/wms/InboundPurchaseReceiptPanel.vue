<template>
  <el-card shadow="never" class="purchase-receipt">
    <template #header>{{ t('title') }}</template>
    <el-form size="small" @submit.prevent="load">
      <el-form-item :label="t('receiptId')">
        <el-input v-model="selectedId" maxlength="36" :disabled="!!pending" clearable>
          <template #append>
            <el-button native-type="submit" :disabled="!!pending || !inboundRequestKey(selectedId)" :loading="busy">
              {{ t('load') }}
            </el-button>
          </template>
        </el-input>
      </el-form-item>
    </el-form>
    <el-space v-if="intent" wrap>
      <el-button v-permission="'wms-inbound-receipt:post'" type="primary" :loading="busy"
        :disabled="!canPost" @click="submit">
        {{ t(pending?.phase === 'post' ? 'post' : 'prepare') }}
      </el-button>
      <el-button :disabled="busy" @click="query">{{ t('query') }}</el-button>
    </el-space>
    <el-alert v-if="status" :title="t(status)" :description="receiptNo || undefined"
      :type="status === 'POSTED' ? 'success' : 'info'" :closable="false" />
    <el-alert v-if="error" :title="t(error)" type="warning" :closable="false" />
  </el-card>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { inboundReceiptApi } from '@/api/wms/inboundReceipt'
import { inboundRequestKey, type InboundOriginalState } from './inboundOriginalResult'
import {
  matchPurchaseResult, readPurchaseGrant, readPurchaseRecovery, updatePurchaseRecovery,
  type PurchaseIntent, type PurchaseRecovery,
} from './purchaseReceiptRecovery'

const zh = {
  title: '采购实际收货', receiptId: '采购收货原件编号', load: '读取原许可', prepare: '准备收货',
  post: '提交实收', query: '查询原结果', noGrant: '没有可读取的收货许可',
  stale: '采购收货原件已变化，请重新读取许可', retry: '已回滚，可以按原许可重试',
  failed: '未能完成操作，请核对来源、容量或当前权限',
  unknown: '结果未能确认，请按原许可查询',
  DRAFT: '已登记原请求', FENCED: '来源尚未准入', READY: '原许可已准备',
  POSTED: '原收货已过账', REJECTED: '收货已拒绝', SEALED_NO_EFFECT: '原收货已关闭',
  UNKNOWN: '结果未知，请按原许可查询',
}
const en = {
  title: 'Purchase receipt', receiptId: 'Original receipt ID', load: 'Load permit', prepare: 'Prepare receipt',
  post: 'Post receipt', query: 'Check original result', noGrant: 'No readable receipt permit',
  stale: 'The purchase receipt changed. Reload its permit.', retry: 'Rolled back. Retry with the original permit.',
  failed: 'The operation failed. Check the source, capacity, or current access.',
  unknown: 'Result unconfirmed. Check with the original permit.',
  DRAFT: 'Original request registered', FENCED: 'Source admission pending', READY: 'Original permit prepared',
  POSTED: 'Original receipt posted', REJECTED: 'Receipt rejected', SEALED_NO_EFFECT: 'Original receipt closed',
  UNKNOWN: 'Result unknown. Check with the original permit.',
}
const { t } = useI18n({
  useScope: 'local',
  messages: {
    'zh-CN': zh,
    'zh-TW': {
      title: '採購實際收貨', receiptId: '採購收貨原件編號', load: '讀取原許可', prepare: '準備收貨',
      post: '提交實收', query: '查詢原結果', noGrant: '沒有可讀取的收貨許可',
      stale: '採購收貨原件已變更，請重新讀取許可', retry: '已回復，可以依原許可重試',
      failed: '操作未完成，請檢查來源、容量或目前權限', unknown: '結果未能確認，請依原許可查詢',
      DRAFT: '已登記原請求', FENCED: '來源尚未准入', READY: '原許可已準備',
      POSTED: '原收貨已過帳', REJECTED: '收貨已拒絕', SEALED_NO_EFFECT: '原收貨已關閉',
      UNKNOWN: '結果未知，請依原許可查詢',
    },
    en,
    ja: {
      title: '購買実入庫', receiptId: '元の受入 ID', load: '元の許可を読み込む', prepare: '入庫を準備',
      post: '入庫を計上', query: '元の結果を確認', noGrant: '参照可能な入庫許可がありません',
      stale: '受入原本が変更されました。許可を再読込してください。',
      retry: 'ロールバックされました。元の許可で再試行できます。',
      failed: '処理できませんでした。入庫元、容量、権限を確認してください。',
      unknown: '結果が確認できません。元の許可で照会してください。',
      DRAFT: '元の要求を登録済み', FENCED: '入庫元の承認待ち', READY: '元の許可で準備済み',
      POSTED: '入庫計上済み', REJECTED: '入庫は拒否されました', SEALED_NO_EFFECT: '元の入庫は終了しました',
      UNKNOWN: '結果が不明です。元の許可で照会してください。',
    },
    ko: {
      title: '구매 실입고', receiptId: '원본 입고 ID', load: '원래 허가 불러오기', prepare: '입고 준비',
      post: '실입고 반영', query: '원래 결과 조회', noGrant: '조회할 수 있는 입고 허가가 없습니다',
      stale: '구매 입고 원본이 변경되었습니다. 허가를 다시 불러오세요.',
      retry: '롤백되었습니다. 원래 허가로 다시 시도할 수 있습니다.',
      failed: '작업을 완료하지 못했습니다. 출처, 용량 또는 현재 권한을 확인하세요.',
      unknown: '결과가 확인되지 않았습니다. 원래 허가로 조회하세요.',
      DRAFT: '원래 요청 등록됨', FENCED: '입고 출처 승인 대기', READY: '원래 허가 준비됨',
      POSTED: '원래 입고 반영됨', REJECTED: '입고가 거부되었습니다', SEALED_NO_EFFECT: '원래 입고가 종료되었습니다',
      UNKNOWN: '결과를 알 수 없습니다. 원래 허가로 조회하세요.',
    },
  },
})

const selectedId = ref('')
const pending = ref<PurchaseRecovery | null>(null)
const intent = ref<PurchaseIntent | null>(null)
const status = ref<InboundOriginalState>()
const receiptNo = ref('')
const error = ref<keyof typeof zh>()
const busy = ref(false)
let sequence = 0

const decisive = (value: InboundOriginalState | undefined) =>
  value === 'POSTED' || value === 'REJECTED' || value === 'SEALED_NO_EFFECT'
const canPost = computed(() => !busy.value && !!intent.value && !decisive(status.value) &&
  (!pending.value || pending.value.phase === 'prepare' || pending.value.retry))

function clearResult() {
  status.value = undefined
  receiptNo.value = ''
  error.value = undefined
}

function resetIdentity() {
  sequence++
  busy.value = false
  pending.value = readPurchaseRecovery()
  intent.value = pending.value?.intent ?? null
  selectedId.value = intent.value?.receiptId ?? ''
  clearResult()
}

watch(selectedId, value => {
  if (inboundRequestKey(value) === intent.value?.receiptId) return
  sequence++
  busy.value = false
  intent.value = null
  clearResult()
}, { flush: 'sync' })

function begin() {
  const request = ++sequence
  const stamp = identityStamp()
  error.value = undefined
  busy.value = true
  return () => sequence === request && stamp === identityStamp()
}

async function load() {
  const id = inboundRequestKey(selectedId.value)
  if (!id || busy.value || pending.value) return
  const current = begin()
  intent.value = null
  clearResult()
  try {
    const response = await inboundReceiptApi.purchaseGrant(id)
    if (!current()) return
    intent.value = readPurchaseGrant(id, response)
    if (!intent.value) error.value = 'noGrant'
  } catch {
    if (current()) error.value = 'noGrant'
  } finally {
    if (current()) busy.value = false
  }
}

function update(prior: PurchaseRecovery | null, next: PurchaseRecovery | null) {
  if (!updatePurchaseRecovery(prior, next)) return false
  pending.value = next
  return true
}

function failure(reason: unknown): { status?: number; code?: string } {
  const response = (reason as { response?: { status?: number; data?: { message?: string } } })?.response
  return { status: response?.status, code: response?.data?.message }
}

async function submit() {
  if (!canPost.value || !intent.value) return
  const attempt: PurchaseRecovery = {
    stamp: identityStamp(), attempt: crypto.randomUUID(), intent: intent.value,
    phase: pending.value?.phase ?? 'prepare', retry: false,
  }
  if (!update(pending.value, attempt)) return
  const current = begin()
  const { receiptId, permit, tag } = attempt.intent
  try {
    const response = attempt.phase === 'prepare'
      ? await inboundReceiptApi.preparePurchase(receiptId, permit, tag)
      : await inboundReceiptApi.postPurchase(receiptId, permit)
    if (!current()) return
    const result = matchPurchaseResult(attempt.intent, response)
    if (!result) {
      error.value = 'unknown'
      return
    }
    if (attempt.phase === 'prepare' && result.status === 'READY') {
      if (!update(attempt, { ...attempt, phase: 'post', retry: true })) return
    } else if (decisive(result.status) && !update(attempt, null)) return
    status.value = result.status
    receiptNo.value = result.receiptNo ?? ''
  } catch (reason) {
    if (!current()) return
    const result = failure(reason)
    if (result.code === 'TECHNICAL_RETRY') {
      if (update(attempt, { ...attempt, retry: true })) error.value = 'retry'
    } else if (result.status === 412 || result.status === 409 || result.status === 422) {
      if (update(attempt, null)) {
        intent.value = null
        clearResult()
        error.value = result.status === 412 ? 'stale' : 'failed'
      }
    } else {
      error.value = 'unknown'
    }
  } finally {
    if (current()) busy.value = false
  }
}

async function query() {
  if (busy.value || !intent.value) return
  const saved = pending.value
  const selected = intent.value
  const current = begin()
  try {
    const response = await inboundReceiptApi.queryPurchase(selected.receiptId, selected.permit)
    if (!current()) return
    const result = matchPurchaseResult(selected, response)
    if (!result) {
      error.value = 'unknown'
      return
    }
    if (saved && decisive(result.status) && !update(saved, null)) return
    status.value = result.status
    receiptNo.value = result.receiptNo ?? ''
  } catch {
    if (current()) error.value = 'unknown'
  } finally {
    if (current()) busy.value = false
  }
}

onMounted(() => {
  resetIdentity()
  window.addEventListener(AUTH_EVENT, resetIdentity)
  if (pending.value && !pending.value.retry) void query()
})
onUnmounted(() => {
  sequence++
  window.removeEventListener(AUTH_EVENT, resetIdentity)
})
</script>

<style scoped>
.purchase-receipt {
  margin-block-end: 12px;
}

.el-alert {
  margin-block-start: 12px;
}
</style>
