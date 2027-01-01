<template>
  <details class="workspace-preferences">
    <summary><el-icon><Setting /></el-icon>{{ t('指标显示与顺序') }}</summary>
    <div class="workspace-preference-body">
      <p v-if="message" class="workspace-preference-message" role="status">{{ message }}</p>
      <ol v-if="snapshot" class="workspace-preference-list">
        <li v-for="(key, index) in visible" :key="key">
          <label><input type="checkbox" checked :disabled="editingLocked" @change="setVisible(key, false)" />{{ t('dashboard.' + key) }}</label>
          <button class="icon-btn" type="button" :disabled="editingLocked || index === 0" :title="t('上移')" :aria-label="t('dashboard.' + key) + ' ' + t('上移')" @click="move(index, -1)"><el-icon><ArrowUp /></el-icon></button>
          <button class="icon-btn" type="button" :disabled="editingLocked || index === visible.length - 1" :title="t('下移')" :aria-label="t('dashboard.' + key) + ' ' + t('下移')" @click="move(index, 1)"><el-icon><ArrowDown /></el-icon></button>
        </li>
        <li v-for="key in hidden" :key="key" class="is-hidden">
          <label><input type="checkbox" :disabled="editingLocked" @change="setVisible(key, true)" />{{ t('dashboard.' + key) }}</label>
        </li>
      </ol>
      <div class="workspace-preference-actions">
        <button v-if="state === 'unknown'" class="btn" type="button" @click="readOriginal">{{ t('查询原保存结果') }}</button>
        <button v-else-if="state === 'missing'" class="btn" type="button" @click="writeOriginal">{{ t('用原操作重试') }}</button>
        <button v-else-if="state === 'conflict'" class="btn" type="button" @click="load(true)">{{ t('读取最新版本并保留草稿') }}</button>
        <button v-else-if="state === 'unavailable'" class="btn" type="button" @click="load(true)">{{ t('重读个性配置') }}</button>
        <button v-else-if="snapshot" class="btn btn-primary" type="button" :disabled="editingLocked || !dirty" @click="save">{{ t('保存个性配置') }}</button>
      </div>
    </div>
  </details>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArrowDown, ArrowUp, Setting } from '@element-plus/icons-vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import {
  metricKeys, workspaceMetricsApi, type MetricKey, type WorkspacePreferenceCommand,
  type WorkspacePreferenceReceipt, type WorkspacePreferenceSnapshot,
} from '@/api/sys/workspaceMetrics'

type State = 'loading' | 'ready' | 'saving' | 'conflict' | 'unknown' | 'missing' | 'unavailable'
const { t } = useI18n()
const emit = defineEmits<{ visible: [keys: MetricKey[]] }>()
const storeKey = 'cp6-workspace-preferences-pending'
const snapshot = ref<WorkspacePreferenceSnapshot>()
const visible = ref<MetricKey[]>([...metricKeys])
const hidden = computed(() => metricKeys.filter(key => !visible.value.includes(key)))
const state = ref<State>('loading')
const message = ref('')
const dirty = computed(() => snapshot.value !== undefined &&
  snapshot.value.visibleMetricKeys.join(',') !== visible.value.join(','))
const editingLocked = computed(() => state.value !== 'ready' && state.value !== 'conflict')
let stamp = identityStamp()
let activeRead: AbortController | undefined
let pending: WorkspacePreferenceCommand | undefined
let inactive = false

function setVisible(key: MetricKey, show: boolean) {
  if (editingLocked.value) return
  visible.value = show ? [...visible.value, key] : visible.value.filter(current => current !== key)
}
function move(index: number, delta: number) {
  const next = index + delta
  if (editingLocked.value || next < 0 || next >= visible.value.length) return
  const key = visible.value[index]
  const neighbour = visible.value[next]
  if (!key || !neighbour) return
  const order = [...visible.value]
  order[index] = neighbour
  order[next] = key
  visible.value = order
}
function validKeys(keys: unknown): keys is MetricKey[] {
  return Array.isArray(keys) && keys.every(key => metricKeys.some(metric => metric === key)) && new Set(keys).size === keys.length
}
function validRevision(value: unknown): boolean {
  return typeof value === 'string' && /^\d{1,19}$/.test(value)
}
function sameContext(expected: string) {
  return !inactive && expected === stamp && expected === identityStamp()
}
function accept(current: WorkspacePreferenceSnapshot, preserveDraft = false) {
  if (!validRevision(current.revision) || !validKeys(current.visibleMetricKeys)) throw new Error('个性配置无效。')
  const preserve = preserveDraft && snapshot.value !== undefined && dirty.value
  snapshot.value = current
  if (!preserve) visible.value = [...current.visibleMetricKeys]
  emit('visible', current.visibleMetricKeys)
  state.value = 'ready'
}
function retain(command: WorkspacePreferenceCommand | undefined) {
  pending = command
  if (command) sessionStorage.setItem(storeKey, JSON.stringify({ identity: stamp, command }))
  else sessionStorage.removeItem(storeKey)
}
function newRead() {
  activeRead?.abort()
  const request = new AbortController()
  activeRead = request
  return request
}
function status(error: unknown) {
  return (error as { response?: { status?: number } })?.response?.status
}

async function load(preserveDraft = false) {
  if (localStorage.getItem('cp6_authed') !== '1') return
  const request = newRead()
  const expected = stamp
  state.value = 'loading'
  try {
    const saved = await workspaceMetricsApi.getPreferences(request.signal)
    if (request !== activeRead || !sameContext(expected)) return
    accept(saved, preserveDraft)
    message.value = preserveDraft && dirty.value ? t('已读取最新版本。请核对草稿后保存。') : ''
  } catch {
    if (request !== activeRead || !sameContext(expected)) return
    state.value = 'unavailable'
    message.value = t('个性配置暂不可用。')
  }
}
function applied(receipt: WorkspacePreferenceReceipt, command: WorkspacePreferenceCommand) {
  if (receipt.operationRef !== command.operationRef) throw new Error('个性配置回执不一致。')
  accept(receipt.snapshot)
  retain(undefined)
  message.value = t('已保存，版本') + ' ' + receipt.snapshot.revision
}
function save() {
  if (state.value !== 'ready' || pending || !snapshot.value || !dirty.value) return
  const command = { operationRef: crypto.randomUUID(), expectedRevision: snapshot.value.revision,
    visibleMetricKeys: [...visible.value] }
  retain(command)
  void writeOriginal()
}
async function writeOriginal() {
  const command = pending
  if (!command || state.value === 'saving' || !sameContext(stamp)) return
  const expected = stamp
  state.value = 'saving'
  message.value = t('正在保存个性配置。')
  try {
    const receipt = await workspaceMetricsApi.savePreferences(command)
    if (sameContext(expected) && command === pending) applied(receipt, command)
  } catch (error) {
    if (!sameContext(expected) || command !== pending) return
    const failure = status(error)
    if (failure === 412) {
      retain(undefined)
      state.value = 'conflict'
      message.value = t('配置已由其他会话更新。草稿已保留。')
    } else if (failure === 400 || failure === 403 || failure === 409) {
      retain(undefined)
      state.value = 'unavailable'
      message.value = t('服务器拒绝本次保存。请重新读取个性配置。')
    } else {
      state.value = 'unknown'
      message.value = t('保存结果待确认。请查询原操作。')
    }
  }
}
async function readOriginal() {
  const command = pending
  if (!command) return
  const request = newRead()
  const expected = stamp
  state.value = 'loading'
  try {
    const receipt = await workspaceMetricsApi.readPreferenceOperation(command.operationRef, request.signal)
    if (request === activeRead && sameContext(expected) && command === pending) applied(receipt, command)
  } catch (error) {
    if (request !== activeRead || !sameContext(expected) || command !== pending) return
    const missing = status(error) === 404
    state.value = missing ? 'missing' : 'unknown'
    message.value = missing ? t('尚未查到原结果。可用原操作重试。') : t('暂时无法确认原保存结果。')
  }
}
function updateContext() {
  const next = identityStamp()
  if (stamp === next) return
  activeRead?.abort()
  stamp = next
  retain(undefined)
  snapshot.value = undefined
  visible.value = [...metricKeys]
  emit('visible', visible.value)
  state.value = 'loading'
  message.value = ''
  void load()
}
onMounted(() => {
  window.addEventListener(AUTH_EVENT, updateContext)
  window.addEventListener('storage', updateContext)
  try {
    const stored = JSON.parse(sessionStorage.getItem(storeKey) ?? 'null')
    if (stored?.identity === stamp && stored.command &&
        typeof stored.command.operationRef === 'string' &&
        validRevision(stored.command.expectedRevision) && validKeys(stored.command.visibleMetricKeys)) {
      pending = stored.command
      void readOriginal()
      return
    }
  } catch { /* 无法解析旧草稿时读取当前配置。 */ }
  retain(undefined)
  void load()
})
onUnmounted(() => {
  inactive = true
  activeRead?.abort()
  window.removeEventListener(AUTH_EVENT, updateContext)
  window.removeEventListener('storage', updateContext)
})
</script>

<style scoped>
.workspace-preferences { position: relative; }
.workspace-preferences summary { display: inline-flex; align-items: center; gap: 7px; padding: 8px 14px; border: 1px solid var(--cp-line); border-radius: 11px; background: var(--cp-card); color: var(--cp-text); font-size: var(--cp-fs-base); font-weight: 700; cursor: pointer; list-style: none; }
.workspace-preferences summary::-webkit-details-marker { display: none; }
.workspace-preferences summary:hover, .workspace-preferences[open] summary { border-color: var(--cp-brand); color: var(--cp-brand-deep); }
.workspace-preference-body { position: absolute; z-index: 20; top: calc(100% + 8px); left: 0; width: min(320px, calc(100vw - 48px)); padding: 12px 14px 14px; border: 1px solid var(--cp-line); border-radius: var(--cp-r-md); background: var(--cp-card); box-shadow: var(--cp-shadow-2); }
.workspace-preference-message { margin: 0 0 8px; color: var(--cp-text); font-size: var(--cp-fs-xs); }
.workspace-preference-list { margin: 0; padding: 0; list-style: none; }
.workspace-preference-list li { display: flex; align-items: center; gap: 6px; padding: 5px 0; border-bottom: 1px solid var(--cp-line-soft); }
.workspace-preference-list label { flex: 1; display: flex; align-items: center; gap: 9px; color: var(--cp-ink); font-size: var(--cp-fs-base); cursor: pointer; }
.workspace-preference-list .is-hidden label { color: var(--cp-muted); }
.workspace-preference-list input { width: 15px; height: 15px; margin: 0; accent-color: var(--cp-brand); }
.icon-btn { display: grid; place-items: center; width: 28px; height: 28px; padding: 0; border: 1px solid var(--cp-line); border-radius: 8px; background: var(--cp-card); color: var(--cp-text); cursor: pointer; }
.icon-btn:hover:not(:disabled) { border-color: var(--cp-brand); color: var(--cp-brand-deep); }
.icon-btn:disabled { opacity: .4; cursor: not-allowed; }
.workspace-preference-actions { display: flex; justify-content: flex-end; margin-top: 12px; }
</style>
