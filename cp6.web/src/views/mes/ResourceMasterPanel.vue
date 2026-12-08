<template>
  <div class="resource-master">
    <el-alert v-if="message" :title="message" :type="pending ? 'warning' : 'info'" :closable="false" />
    <dl v-if="detail" class="resource-versions">
      <div><dt>{{ t('资料版本') }}</dt><dd>{{ detail.axes.master }}</dd></div>
      <div><dt>{{ t('能力版本') }}</dt><dd>{{ detail.axes.capability }}</dd></div>
      <div><dt>{{ t('归属版本') }}</dt><dd>{{ detail.axes.assignment }}</dd></div>
      <div><dt>{{ t('效力版本') }}</dt><dd>{{ detail.axes.control }}</dd></div>
      <div><dt>{{ t('当前新用效力') }}</dt><dd>{{ lifecycle }}</dd></div>
      <div><dt>{{ t('当前工作中心') }}</dt><dd>{{ detail.currentWorkCenterId || t('暂无已证归属') }}</dd></div>
    </dl>
    <el-form v-if="detail && canEdit && detail.allowedActions?.editMaster && !pending" label-position="top" @submit.prevent="save">
      <el-form-item :label="t('设备名称')">
        <el-input :model-value="name" maxlength="100" :disabled="busy" @update:model-value="replaceName" />
      </el-form-item>
      <el-button type="primary" native-type="submit" :disabled="busy || !name.trim() || name === detail.masterName">
        {{ t('保存资料') }}
      </el-button>
    </el-form>
    <el-button v-if="pending" :disabled="busy" @click="recover(false)">{{ t('查询原命令结果') }}</el-button>
    <el-button v-if="pending && !retry" :disabled="busy" @click="recover(true)">{{ t('未提交时封闭原命令') }}</el-button>
    <el-button v-if="pending && retry" :disabled="busy" @click="save">{{ t('按原命令重试') }}</el-button>
    <el-button v-if="!pending || retry" :disabled="busy" @click="load">{{ t('重新读取资源') }}</el-button>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { machineResourceWrites, type ResourceWriteDetail } from '@/api/mes/resourceWrites'
import { identityStamp } from '@/auth/identity'
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import { MACHINE_RESOURCE_WRITE_PREFIX, resourceWriteOperationState, matchResourceWriteReceipt, resourceUuid } from '@/auth/machineResourceWriteRecovery'

const props = defineProps<{ resourceId: string; canEdit: boolean }>()
const emit = defineEmits<{ saved: [] }>()
const { t } = useI18n()
const detail = ref<ResourceWriteDetail | null>(null)
const name = ref('')
const pending = ref<string | null>(null)
const message = ref('')
const retry = ref<{ operation: string; body: { name: string }; condition: string } | null>(null)
const resource = resourceUuid(props.resourceId)
const storage = MACHINE_RESOURCE_WRITE_PREFIX + resource
let request = 0
let stamp = identityStamp()

const intent = useOperationsIntent(() => {
  detail.value = null
  name.value = ''
  pending.value = null
  retry.value = null
  message.value = ''
  request++
})
const busy = intent.busy

const lifecycle = computed(() => {
  switch (detail.value?.lifecycle) {
    case 'DRAFT': return t('草稿')
    case 'ACTIVE': return t('已启用')
    case 'INACTIVE': return t('已停用')
    default: return t('未知')
  }
})

function syncPending(): string | null {
  const raw = localStorage.getItem(storage)
  if (!raw) return null
  try {
    const saved: { stamp?: unknown; id?: unknown } = JSON.parse(raw)
    return saved.stamp === stamp ? resourceUuid(saved.id) : null
  } catch { return null }
}

function clearPending(operation: string) {
  if (identityStamp() !== stamp || syncPending() !== operation) return
  localStorage.removeItem(storage)
  pending.value = null
  retry.value = null
}

function replaceName(value: string) {
  if (retry.value && value !== retry.value.body.name) clearPending(retry.value.operation)
  name.value = value
}

const statusOf = (failure: unknown) => (failure as { response?: { status?: number } })?.response?.status
const codeOf = (failure: unknown) => (failure as { response?: { data?: { message?: string } } })?.response?.data?.message

async function inResourceLock(action: (current: () => boolean) => Promise<void>) {
  if (!resource || busy.value) return
  const current = intent.begin()
  if (!current) return
  stamp = identityStamp()
  const sequence = ++request
  const currentRequest = () => intent.current(current) && sequence === request && resourceUuid(props.resourceId) === resource
  try {
    if (!navigator.locks?.request) throw new Error('浏览器无法提供资源写入锁')
    await navigator.locks.request(storage, { mode: 'exclusive', ifAvailable: true }, async lock => {
      if (!currentRequest()) return
      if (!lock) { message.value = t('其他标签页正在处理此设备，稍后再试'); return }
      pending.value = syncPending()
      await action(currentRequest)
    })
  } catch {
    if (currentRequest()) message.value = t('无法确认操作状态，请重新读取')
  } finally { intent.finish(current) }
}

async function readDetail(current: () => boolean) {
  if (!resource) return
  const result = await machineResourceWrites(resource).read()
  if (!current()) return
  if (resourceUuid(result?.resource?.id) !== resource || result.resource.kind !== 'MACHINE' ||
    typeof result.writeToken !== 'string' || !result.writeToken.startsWith('rwt1.') || !result.axes) {
    throw new Error('资源详情与当前设备不一致')
  }
  detail.value = result
  replaceName(result.masterName ?? '')
}

function load() {
  return inResourceLock(async current => {
    if (retry.value) clearPending(retry.value.operation)
    message.value = ''
    try { await readDetail(current) }
    catch (error) {
      if (!current()) return
      detail.value = null
      replaceName('')
      message.value = statusOf(error) === 404 ? t('当前资源不可读取') : t('读取资源失败')
    }
  })
}

function save() {
  return inResourceLock(async current => {
    const before = detail.value
    if (!resource || !props.canEdit || !before?.allowedActions?.editMaster || !name.value.trim()) return
    if (pending.value && retry.value?.operation !== pending.value) return
    const original = retry.value ?? { operation: crypto.randomUUID(), body: { name: name.value }, condition: before.writeToken }
    pending.value = original.operation
    localStorage.setItem(storage, JSON.stringify({ stamp, id: original.operation }))
    retry.value = null
    try {
      const result = await machineResourceWrites(resource).patch(original.operation, original.condition, original.body)
      if (!current() || syncPending() !== original.operation) return
      if (!matchResourceWriteReceipt(result, original.operation, resource)) {
        message.value = t('回执待确认，请查询原命令')
        return
      }
      clearPending(original.operation)
      message.value = t('设备资料已保存')
      emit('saved')
      detail.value = null
      await readDetail(current).catch(() => {
        if (current()) message.value = t('设备资料已保存，请重新读取资源详情')
      })
    } catch (error) {
      if (!current() || syncPending() !== original.operation) return
      const code = codeOf(error)
      if (code === 'TECHNICAL_RETRY') {
        retry.value = original
        message.value = t('本次写入已回滚，可以按原命令重试')
      } else if (['WRITE_TOKEN_REQUIRED', 'WRITE_TOKEN_INVALID', 'RESOURCE_CONDITION_CHANGED',
        'RESOURCE_PATCH_FORBIDDEN', 'RESOURCE_PATCH_INVALID', 'ACTION_FORBIDDEN', 'OBJECT_FORBIDDEN'].includes(code ?? '')) {
        clearPending(original.operation)
        detail.value = null
        message.value = code === 'RESOURCE_CONDITION_CHANGED' ? t('资源条件已变化，请重新读取再编辑') : t('资源写入未完成，请核对当前权限和资料')
      } else {
        message.value = t('提交结果待确认，请查询原命令')
      }
    }
  })
}

function recover(close: boolean) {
  return inResourceLock(async current => {
    const original = pending.value
    if (!resource || !original) return
    const api = machineResourceWrites(resource)
    const result = await (close ? api.close(original) : api.result(original)).catch(() => null)
    if (!current() || syncPending() !== original) return
    const state = resourceWriteOperationState(result, original, resource)
    if (!state) {
      message.value = t('原命令结果仍待确认')
      return
    }
    clearPending(original)
    message.value = state === 'CLOSED' ? t('已封闭未提交的原命令') : t('已确认原命令结果')
    if (state === 'COMMITTED') emit('saved')
    await readDetail(current)
  })
}

onMounted(load)
</script>

<style scoped>
.resource-master { display: grid; gap: 0.75rem; }
.resource-versions { margin: 0; display: grid; grid-template-columns: repeat(auto-fit, minmax(9rem, 1fr)); gap: 0.75rem; }
.resource-versions dt { color: var(--el-text-color-secondary); }
.resource-versions dd { margin: 0.25rem 0 0; overflow-wrap: anywhere; }
</style>
