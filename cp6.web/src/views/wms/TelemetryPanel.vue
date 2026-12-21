<template>
  <section class="telemetry" :aria-label="mode === 'REAL' ? '登记设备遥测' : '隔离模拟遥测'">
    <header>
      <strong>{{ mode === 'REAL' ? '登记设备 · REAL' : '隔离模拟 · SIMULATION' }}</strong>
      <span>仅供观察，不能用于质量放行、设备安全判断或库存操作。</span>
      <button data-action="refresh" @click="refresh">刷新</button>
    </header>
    <p v-if="stale" role="alert">STALE · 刷新失败，保留上次观察。当前状态未知。</p>
    <p v-if="message" role="status">{{ message }}</p>
    <aside v-if="pending">
      {{ pending.mode }} · 原操作 {{ pending.operationId }}
      <button v-if="pending.mode === mode" data-action="recover" :disabled="busy || !canRecover" @click="recover">查回原结果</button>
      <span v-else>请切换到原模式查回结果。</span>
    </aside>
    <p v-if="!rows.length && !message">{{ loading ? '正在读取…' : '暂无可读观测，当前状态未知。' }}</p>
    <article v-for="s in rows" :key="s.stream">
      <header>
        <strong>{{ s.sensor }} · {{ s.kind }} · {{ s.mode }}</strong>
        <span>{{ s.site }} / {{ s.warehouse }} / {{ s.location }} · {{ s.origin }}</span>
        <button data-action="history" @click="openHistory(s)">查看历史</button>
      </header>
      <p>
        <b>{{ s.current?.value == null ? '缺测' : s.current.value + ' ' + s.current.unit }}</b>
        · {{ stale ? 'STALE / UNKNOWN' : s.quality + ' / ' + s.knowledge }}
        · 采集 {{ s.current?.readAt ?? '—' }} · 接收 {{ s.current?.receivedAt ?? '—' }} · 共 {{ s.count }} 条
      </p>
      <p>政策 {{ s.policy.policyId }} / {{ s.policy.revision }} · 严格外侧
        [{{ s.policy.low ?? '—' }}, {{ s.policy.high ?? '—' }}] {{ s.policy.unit }}
        · 连续 {{ s.policy.clearCount }} 次达标解除 · {{ s.policy.freshnessSeconds }} 秒有效</p>
      <div v-for="alarm in s.alarms" :key="alarm.alarmId" class="episode">
        <strong>{{ alarm.policy.severity }} · 信号 {{ alarm.signal }} · 处理 {{ alarm.workflow }}</strong>
        <p>政策 {{ alarm.policy.policyId }} / {{ alarm.policy.revision }} · 触发 {{ alarm.triggerReading }}
          · {{ alarm.startedAt }} · 解除读数 {{ alarm.clearReading ?? '—' }}</p>
        <p v-if="alarm.ackAt">确认人 {{ alarm.ackBy }} · {{ alarm.ackAt }}</p>
        <button v-if="allowed(s, alarm, 'ACK')" data-action="ack" @click="edit(s, alarm, 'ACK')">确认已看见</button>
        <button v-if="allowed(s, alarm, 'CLOSE')" data-action="close" @click="edit(s, alarm, 'CLOSE')">关闭已解除告警</button>
        <form v-if="draft && sameId(draft.stream, s.stream) && sameId(draft.alarmId, alarm.alarmId)" @submit.prevent="submit">
          <label>{{ draft.action === 'ACK' ? '确认仅表示已看见，不解除告警' : '关闭原因' }}
            <textarea :value="draft.reason" required maxlength="500" @input="changeReason" />
          </label>
          <button type="submit" :disabled="busy || !draft.reason.trim() || stale">提交</button>
          <button type="button" :disabled="busy" @click="discard">取消</button>
        </form>
      </div>
    </article>
    <article v-if="target" class="history">
      <header>
        <strong>{{ target.sensor }} · {{ target.mode }} · 历史读数</strong>
        <button @click="openHistory(target)">刷新历史</button>
        <button @click="clearHistory">收起</button>
      </header>
      <p v-if="historyError" role="alert">{{ historyError }}</p>
      <p v-else-if="!page">正在读取…</p>
      <template v-else>
        <p>本次范围共 {{ page.total }} 条，已显示 {{ page.items.length }} 条。</p>
        <div class="scroll">
          <table>
            <thead><tr><th>采集 / 接收</th><th>值 / 质量</th><th>政策 / 校准</th><th>读数 / 事件</th><th>会话 / 序号</th></tr></thead>
            <tbody>
              <tr v-for="r in page.items" :key="r.readingId">
                <td>{{ r.readAt }}<br>{{ r.receivedAt }}</td>
                <td>{{ r.value ?? '缺测' }} {{ r.unit }} · {{ r.quality }} {{ r.late ? '迟到' : '' }} {{ r.violation ? '越界' : '' }}</td>
                <td>{{ r.policy.policyId }} / {{ r.policy.revision }}<br>{{ r.calibration ?? '未证' }} · {{ r.qualification }}</td>
                <td>{{ r.readingId }}<br>{{ r.eventId }} · {{ r.evidence }}</td>
                <td>{{ r.session }} / {{ r.sequence }} · 绑定 {{ r.bindingRevision }}</td>
              </tr>
            </tbody>
          </table>
        </div>
        <button v-if="page.items.length < page.total" :disabled="paging" @click="openHistory(target, true)">查看更多</button>
      </template>
    </article>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { useTOr } from '@/i18n/tOr'
import { attempts, matchesReceipt, sameId, telemetry, validAttempt, type Action, type Alarm, type Attempt,
  type HistoryPage, type Mode, type Sensor } from './telemetry'

const props = defineProps<{ mode: Mode }>()
const tr = useTOr()
const rows = ref<Sensor[]>([]), target = ref<Sensor>(), page = ref<HistoryPage>()
const loading = ref(false), stale = ref(false), paging = ref(false), busy = ref(false)
const message = ref(''), historyError = ref('')
const draft = ref<Attempt>(), pending = ref<Attempt>()
const canRecover = computed(() => rows.value.some(s => s.canRecover === true && sameId(s.stream, pending.value?.stream)))
const consumed = ref('')
let epoch = 0, poll = 0, history = 0, action = 0, timer: number | undefined
let stamp = identityStamp()
function current(version: number) { return epoch === version && stamp === identityStamp() }
function code(e: any) { return e?.response?.data?.message }
function denied(e: any) { return [401, 403, 404].includes(e?.response?.status) }
function clearHistory() { history++; target.value = page.value = undefined; historyError.value = ''; paging.value = false }

async function refresh() {
  const version = epoch, seq = ++poll, mode = props.mode
  loading.value = true
  try {
    const list = await telemetry.list(mode)
    if (!current(version) || seq !== poll || mode !== props.mode) return
    if (!Array.isArray(list) || list.some(s => s.mode !== mode || !sameId(s.stream, s.stream)
      || !s.policy || !Number.isSafeInteger(s.count) || s.count < 0
      || s.current && (!sameId(s.current.stream, s.stream) || s.current.mode !== mode || s.current.sensor !== s.sensor)
      || !Array.isArray(s.alarms) || s.alarms.some((a: Alarm) => !sameId(a.stream, s.stream) || a.mode !== mode)))
      throw new Error('TELEMETRY_RESPONSE')
    rows.value = list
    stale.value = false
    if (target.value && !list.some(s => sameId(s.stream, target.value?.stream))) clearHistory()
    if (draft.value && !stillAllowed(draft.value)) discard()
    if (!pending.value && !busy.value) message.value = ''
  } catch (e) {
    if (!current(version) || seq !== poll) return
    if (denied(e)) {
      rows.value = []
      clearHistory()
      discard()
      message.value = tr('TELEMETRY_NOT_FOUND', '未获当前读取授权，请核对范围后刷新。')
    } else stale.value = true
  } finally { if (current(version) && seq === poll) loading.value = false }
}

async function openHistory(sensor: Sensor, more = false) {
  const seq = ++history, version = epoch
  const previous = more ? page.value : undefined
  target.value = sensor
  historyError.value = ''
  paging.value = true
  if (!more) page.value = undefined
  try {
    const data = await telemetry.history(sensor.stream, previous?.cut, previous?.items.length ?? 0)
    if (!current(version) || seq !== history || !sameId(sensor.stream, target.value?.stream)) return
    if (!sameId(data.stream, sensor.stream) || data.mode !== props.mode || !Number.isSafeInteger(data.total)
      || data.total < 0 || !Array.isArray(data.items) || (data.total > 0 && !sameId(data.cut, data.cut))
      || previous && (!sameId(previous.cut, data.cut) || data.total !== previous.total)
      || data.items.some(r => !sameId(r.stream, sensor.stream) || r.mode !== props.mode || r.sensor !== sensor.sensor))
      throw new Error('TELEMETRY_RESPONSE')
    page.value = { ...data, items: [...(previous?.items ?? []), ...data.items] }
  } catch (e) {
    if (!current(version) || seq !== history) return
    if (denied(e)) { clearHistory(); await refresh() }
    else historyError.value = tr('TELEMETRY_HISTORY', '历史读取失败，请刷新历史。')
  } finally { if (current(version) && seq === history) paging.value = false }
}

function allowed(s: Sensor, a: Alarm, verb: Action) {
  return !busy.value && !stale.value && !pending.value && s.canRecover === true && s.mode === props.mode && a.tag !== consumed.value
    && (verb === 'ACK' ? s.canAck === true && a.workflow === 'NEW'
      : s.canClose === true && a.signal === 'CLEARED' && !!a.clearReading && a.workflow !== 'CLOSED')
}
function stillAllowed(x: Attempt) {
  return rows.value.some(s => sameId(s.stream, x.stream) && s.alarms.some(a =>
    sameId(a.alarmId, x.alarmId) && a.tag === x.tag && allowed(s, a, x.action)))
}
function discard() {
  draft.value = undefined
  if (!pending.value && !busy.value) attempts.replace()
}
function edit(s: Sensor, a: Alarm, verb: Action) {
  if (!allowed(s, a, verb)) return
  discard()
  message.value = ''
  draft.value = { operationId: crypto.randomUUID(), stream: s.stream, alarmId: a.alarmId, mode: s.mode, action: verb,
    tag: a.tag, reason: '', triggerReading: a.triggerReading, policyId: a.policy.policyId, policyRevision: a.policy.revision, signal: a.signal }
}
function changeReason(e: Event) {
  if (!draft.value || busy.value) return
  const reason = (e.target as HTMLTextAreaElement).value
  if (reason !== draft.value.reason) {
    attempts.replace()
    draft.value = { ...draft.value, operationId: crypto.randomUUID(), reason }
  }
}
async function submit() {
  if (!draft.value || !stillAllowed(draft.value)) return
  const input = { ...draft.value, reason: draft.value.reason.trim() }
  if (!validAttempt(input)) { message.value = tr('TELEMETRY_SHAPE', '请核对原因和告警版本。'); return }
  try { attempts.replace(input) }
  catch { message.value = tr('TELEMETRY_STORAGE', '未能保存原操作，未发送。'); return }
  pending.value = input
  draft.value = undefined
  await send(input, false)
}
async function recover() {
  if (!pending.value || busy.value || !canRecover.value || pending.value.mode !== props.mode) return
  await send(pending.value, true)
}
async function send(input: Attempt, query: boolean) {
  const seq = ++action, version = epoch
  const matches = () => current(version) && seq === action && props.mode === input.mode &&
    sameId(input.operationId, pending.value?.operationId)
  busy.value = true
  try {
    const result = await (query ? telemetry.result(input) : telemetry.decide(input))
    if (!matches()) return
    if (!matchesReceipt(input, result)) throw new Error('TELEMETRY_RESPONSE')
    consumed.value = input.tag
    attempts.replace(undefined, 'UNKNOWN', input.operationId)
    pending.value = undefined
    rows.value = []
    message.value = tr('TELEMETRY_COMMITTED', '操作已记录，请以最新信号和处理状态为准。')
    await refresh()
  } catch (e: any) {
    if (!matches()) return
    const reason = code(e), status = e?.response?.status
    if (!query && status === 503 && reason === 'TECHNICAL_RETRY') {
      attempts.replace(input, 'RETRY', input.operationId)
      draft.value = input
      pending.value = undefined
      message.value = tr(reason, '已确认回滚，可以原键重试。')
    } else if (!query && ((status === 409 && reason === 'TELEMETRY_ACTION_UNAVAILABLE') ||
      (status === 412 && reason === 'TELEMETRY_STALE') || (status === 400 && reason === 'TELEMETRY_SHAPE') ||
      (status === 404 && reason === 'TELEMETRY_NOT_FOUND'))) {
      attempts.replace(undefined, 'UNKNOWN', input.operationId)
      pending.value = undefined
      const guidance: Record<string, string> = {
        TELEMETRY_ACTION_UNAVAILABLE: '当前告警状态不允许操作，请刷新后重新选择。',
        TELEMETRY_STALE: '告警版本已变化，请刷新后重新选择。',
        TELEMETRY_SHAPE: '请核对原因和告警版本后重新选择。',
        TELEMETRY_NOT_FOUND: '当前没有操作权限，请核对范围后刷新。',
      }
      message.value = tr(reason, guidance[reason])
      await refresh()
    } else {
      if (denied(e)) { clearHistory(); await refresh(); if (!matches()) return }
      message.value = reason === 'TELEMETRY_INPUT_CONFLICT'
        ? tr(reason, '原键正文不一致，请核对原操作。')
        : tr('TELEMETRY_UNKNOWN', '结果未核实，仅可查回原键。')
    }
  } finally { if (current(version) && seq === action) busy.value = false }
}
function reset() {
  epoch++; action++; poll++
  rows.value = []
  clearHistory()
  message.value = ''
  consumed.value = ''
  pending.value = draft.value = undefined
  stale.value = busy.value = false
  stamp = identityStamp()
  try {
    const entry = attempts.read()
    if (entry?.status === 'UNKNOWN') pending.value = entry.input
    if (entry?.status === 'RETRY' && entry.input.mode === props.mode) draft.value = entry.input
  } catch { message.value = tr('TELEMETRY_STORAGE', '原操作记录不可用，请核对后再试。'); return }
  const version = epoch
  void refresh().then(() => { if (current(version)) void recover() })
}
function identityChanged() { if (stamp !== identityStamp()) reset() }
watch(() => props.mode, reset, { flush: 'sync' })
onMounted(() => {
  reset()
  window.addEventListener(AUTH_EVENT, identityChanged)
  window.addEventListener('storage', identityChanged)
  timer = window.setInterval(refresh, 30000)
})
onUnmounted(() => {
  epoch++
  window.clearInterval(timer)
  window.removeEventListener(AUTH_EVENT, identityChanged)
  window.removeEventListener('storage', identityChanged)
})
</script>

<style scoped>
.telemetry { display: grid; gap: 12px; color: var(--cp-text); }
header { display: flex; gap: 12px; align-items: center; flex-wrap: wrap; }
header button:first-of-type { margin-left: auto; }
article, aside { padding: 16px; background: var(--el-bg-color); border: 1px solid var(--el-border-color); border-radius: 8px; }
p { margin: 8px 0; overflow-wrap: anywhere; }
.episode { padding: 12px; margin-top: 8px; border-left: 3px solid var(--el-color-warning); background: var(--el-fill-color-lighter); }
button { padding: 6px 12px; color: var(--el-color-primary); background: var(--el-bg-color); border: 1px solid currentColor; border-radius: 4px; cursor: pointer; }
button:disabled { opacity: .5; cursor: default; }
form, textarea { display: block; margin: 10px 0; }
textarea { box-sizing: border-box; width: min(100%, 36rem); min-height: 64px; }
.scroll { overflow: auto; max-height: 480px; }
table { border-collapse: collapse; width: 100%; }
th, td { border-bottom: 1px solid var(--el-border-color); padding: 8px; text-align: left; white-space: nowrap; }
.history, article { min-width: 0; }
</style>
