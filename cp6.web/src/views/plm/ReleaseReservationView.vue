<template>
  <section v-if="canRead" aria-label="REL 执行预约">
    <h2>执行预约</h2>
    <form @submit.prevent="lookup">
      <label>MES 原执行键 <input v-model.trim="key" aria-label="MES 原执行键" maxlength="128" :disabled="busy || !!pending" @input="clearResult" /></label>
      <button :disabled="busy || !session || !key">查询原预约</button>
    </form>
    <p v-if="message" role="status">{{ message }}</p>
    <template v-if="visible">
      <dl>
        <dt>预留根</dt><dd>{{ visible.intent.reservedRoot }}</dd>
        <dt>MES 意图</dt><dd>{{ stateName(visible.intentState) }}</dd>
        <dt>原制造范围</dt><dd>[{{ source?.request.scopeFrom }}, {{ source?.request.scopeTo }}) {{ source?.request.unit }}</dd>
        <dt>用途与现场</dt><dd>{{ purposeNames[source?.request.purpose ?? ''] ?? '待核实' }} · {{ source?.request.site.id }} · 版本 {{ source?.request.site.version }}</dd>
        <dt>冻结基线</dt><dd>{{ source?.request.baseline.id }} · 版本 {{ source?.request.baseline.version }}</dd>
        <dt>当前许可</dt><dd>{{ stateName(visible.authorizationState) }} <span v-if="visible.authorization">· {{ visible.authorization.id }} · 版本 {{ visible.authorization.version }}</span></dd>
        <dt>REL 准入</dt><dd>{{ visible.closed ? '已封闭' : visible.receipt ? '已预约，最终准入时复核' : visible.binding ? '请求已固定，尚未占额' : '尚无预约' }}</dd>
      </dl>
      <template v-if="visible.receipt">
        <p>原预约 {{ visible.receipt.reference.id }} · 版本 {{ visible.receipt.reference.version }}</p>
        <table>
          <thead><tr><th>计量边界</th><th>获准</th><th>未结</th><th>已核消费</th><th>已释放</th></tr></thead>
          <tbody><tr v-for="s in visible.receipt.shares" :key="s.limit.profile + s.limit.occurrenceId + s.limit.boundary + s.limit.objectScope + s.limit.unit">
            <th>{{ meterName(s.limit.profile) }} · {{ s.limit.boundary }}（{{ s.limit.unit }}）</th><td>{{ s.granted }}</td><td>{{ s.pending }}</td><td>{{ s.covered }}</td><td>{{ s.released }}</td>
          </tr></tbody>
        </table>
      </template>
      <fieldset v-if="canStart()" :disabled="busy">
        <legend>各项最大占用量</legend>
        <label v-for="(m, i) in visible.limits" :key="i">
          {{ meterName(m.profile) }} · {{ m.objectScope }} · {{ m.boundary }}（{{ m.unit }}，上限 {{ m.maximum }}）
          <input v-model.trim="amounts[i]" :aria-label="'申请量 ' + (i + 1)" inputmode="decimal" />
        </label>
        <button :disabled="!writable()" @click="send('reserve')">登记预约</button>
      </fieldset>
      <template v-if="visible.binding && !visible.receipt">
        <p v-for="m in boundMeasures" :key="m.profile + m.occurrenceId + m.boundary + m.objectScope + m.unit">{{ meterName(m.profile) }} · {{ m.boundary }} · 已申请 {{ m.maximum }} {{ m.unit }}</p>
        <button v-if="canContinue()" :disabled="busy" @click="send('reserve')">按原请求继续占额</button>
      </template>
      <button v-if="canSeal()" :disabled="busy" @click="send('close')">封闭后续准入</button>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { AxiosError } from 'axios'
import { reservationApi as api, type ReservationCommand, type ReservationView } from '@/api/plm/releaseReservations'
import type { ExecutionIdentity, ExecutionView } from '@/api/mes/executionIntents'
import type { UseSession } from '@/api/plm/releaseUse'
import { baselineStorageKey } from '@/auth/baselineRecovery'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { engineeringAuthorityEvent, useEngineeringSourcePermissions } from '@/auth/engineeringSourcePermissions'
import { createRecoveryBackoff } from '@/auth/financeOperationRecovery'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'

type Action = 'reserve' | 'close'
interface Pending { key: string; action: Action }
defineProps<{ purposeNames: Record<string, string> }>()
const permissions = usePermissionStore()
const canRead = computed(() => permissions.loaded && permissions.has('plm-release-use:query') && permissions.has('mes-work-order:query'))
const session = ref<UseSession>(), pending = ref<Pending>(), key = ref(''), message = ref(''), busy = ref(false)
const execution = ref<ExecutionView>(), view = ref<ReservationView>(), amounts = ref<string[]>([])
const mayRead = useEngineeringSourcePermissions(changed)
const source = computed(() => mayRead(execution.value?.readActions) ? execution.value?.original : null)
const visible = computed(() => source.value && view.value && mayRead(view.value.readActions) ? view.value : null)
const boundMeasures = computed(() => visible.value?.binding ? (JSON.parse(visible.value.binding.body) as ReservationCommand).measures : [])
const backoff = createRecoveryBackoff()
let epoch = 0, mounted = false
const stateNames: Record<string, string> = { PENDING: '等待准入', CLOSED: '已关闭', CREATED: '已建立工单', CREATION_OUTCOME_UNKNOWN: '创建结果待核实',
  SIGNED: '已签署', APPLIED: '已申请', ASSESSED: '已评审', RequiredFenced: '缺少必需专业依据', SUSPENDED: '已暂停', REVOKED: '已撤销', EXPIRED: '已到期', REJECTED: '已拒绝' }
const meterNames: Record<string, string> = { 'REL-UNIT-START-v1': '制造单位首次进入', 'REL-QUANTITY-ENTRY-v1': '净进入数量', 'REL-OPERATION-OCCURRENCE-v1': '操作发生次数' }
function stateName(code: string | null) { return code ? stateNames[code] ?? '待核实' : '尚无许可' }
function meterName(profile: string) { return meterNames[profile] ?? '未知计量基准' }
function channel(s: UseSession) { return 'cp6_release_reservation_v1/' + baselineStorageKey(s) + '/' + s.evidenceMode }
function restore(s: UseSession) {
  const raw = localStorage.getItem(channel(s))
  const p: Pending | null = raw == null ? null : JSON.parse(raw)
  if (p && (!['reserve','close'].includes(p.action) || typeof p.key !== 'string' || !p.key || p.key.length > 128)) throw new Error('原执行键记录异常。')
  pending.value = p ?? undefined
  if (p) key.value = p.key
}
function guard() {
  const version = epoch, stamp = identityStamp()
  return () => {
    if (!mounted || version !== epoch || stamp !== identityStamp() || !canRead.value || !authenticationCanRead()) throw new Error('身份权限已变化。')
  }
}
function clearResult() { execution.value = undefined; view.value = undefined; amounts.value = []; message.value = '' }
function changed() {
  epoch++; backoff.stop(); clearResult(); busy.value = false; key.value = ''; session.value = undefined; pending.value = undefined
  if (mounted && canRead.value && authenticationCanRead()) void initialize()
}
function schedule() { backoff.schedule(() => { if (mounted && canRead.value) void (session.value ? lookup() : initialize()) }) }
async function initialize() {
  const version = epoch, check = guard()
  try {
    const s = await api.session(); check(); restore(s); session.value = s
    if (pending.value) await lookup()
  } catch { if (version === epoch) { message.value = '读取当前权限失败，将重试。'; schedule() } }
}
function same(a: ExecutionIdentity, b: ExecutionIdentity) {
  return a.executionRequestKey === b.executionRequestKey && a.reservedRoot === b.reservedRoot && a.requestDigest === b.requestDigest
}
function forget(s: UseSession, p: Pending) {
  if (localStorage.getItem(channel(s)) === JSON.stringify(p)) localStorage.removeItem(channel(s))
  restore(s)
}
async function read(s: UseSession, k: string, check: () => void) {
  const m = await api.intent(k); check()
  if (!mayRead(m.readActions) || k !== key.value) throw new Error('来源读取权限已变化。')
  if (!m.original) { clearResult(); message.value = '尚未查到 MES 原执行意图。'; if (pending.value) schedule(); return }
  const original = m.original, expected = original.request.expectedScope
  if (original.identity.executionRequestKey !== k || original.request.executionRequestKey !== k || original.actorId !== s.actorId
    || expected.actorId !== s.actorId || expected.tenantId !== s.tenantId || expected.environmentId !== s.environmentId || expected.evidenceMode !== s.evidenceMode)
    throw new Error('原意图身份已变化。')
  const recovery = pending.value
  let v: ReservationView
  try {
    v = await api.read(original.identity)
  } catch (error) {
    check()
    if ((error as AxiosError | null)?.response?.status !== 404 || !definitiveRejection(error)) throw error
    if (recovery?.key === k) forget(s, recovery)
    clearResult()
    message.value = '尚未查到原预约。'
    if (pending.value) schedule(); else backoff.stop()
    return
  }
  check()
  if (!mayRead(m.readActions) || !mayRead(v.readActions) || !same(v.intent, original.identity) || k !== key.value
    || v.receipt && (v.receipt.reservedRoot !== v.intent.reservedRoot || v.receipt.executionDigest !== v.intent.requestDigest
    || v.receipt.executionRequestKey !== k)) throw new Error('预约原件或来源权限已变化。')
  execution.value = m; view.value = v; amounts.value = v.limits.map(() => ''); message.value = ''
  const p = pending.value
  if (p?.key === k && (v.closed || p.action === 'reserve' && v.receipt)) forget(s, p)
  if (pending.value) schedule(); else backoff.stop()
}
async function lookup() {
  const k = pending.value?.key || key.value, s = session.value
  if (!s || !k) return
  if (busy.value) { if (pending.value) schedule(); return }
  const version = epoch, check = guard()
  busy.value = true; clearResult()
  try { await read(s, k, check) }
  catch { if (epoch === version) { clearResult(); message.value = '原预约读取失败，请按原键核实。'; if (pending.value) schedule() } }
  finally { if (version === epoch) busy.value = false }
}
function canSeal() {
  return !!visible.value && !visible.value.closed && session.value?.fieldsWritable && permissions.has('plm-release-use:reserve')
    && source.value?.actorId === session.value.actorId
}
function canStart() {
  const v = visible.value
  return canSeal() && !v?.binding && !pending.value && permissions.has('mes-work-order:add') && v?.intentState === 'PENDING'
    && !v.receipt && v.authorizationState === 'SIGNED' && !!v.authorization && !!v.meterOwner && !!v.limits.length
}
function canContinue() {
  const v = visible.value
  return canSeal() && !!v?.binding && !v.receipt && v.intentState === 'PENDING' && v.authorizationState === 'SIGNED'
    && permissions.has('mes-work-order:add') && pending.value?.action !== 'close'
}
function writable() {
  return canStart() && amounts.value.length === visible.value!.limits.length && amounts.value.every((n, i) =>
    n.length <= 28 && /^(0|[1-9]\d*)(\.\d*[1-9])?$/.test(n) && n !== '0'
    && (visible.value!.limits[i]!.profile === 'REL-QUANTITY-ENTRY-v1' || !n.includes('.')))
}
async function send(action: Action) {
  const s = session.value, selected = visible.value, valid = action === 'reserve' ? () => writable() || canContinue() : canSeal
  if (!s || !selected || busy.value || !valid()) return
  const version = epoch, check = guard(), k = selected.intent.executionRequestKey
  busy.value = true; message.value = ''
  try {
    await navigator.locks.request(channel(s), { mode: 'exclusive' }, async () => {
      check(); restore(s)
      if (key.value !== k || pending.value && pending.value.key !== k || !valid()) { if (pending.value) schedule(); return }
      const fresh = await api.session(); check()
      if (channel(fresh) !== channel(s)) throw new Error('当前作用域已变化。')
      session.value = fresh
      if (!valid() || visible.value !== selected) return
      const p = { key: k, action }, storageKey = channel(s)
      let command: ReservationCommand | undefined, digest = selected.binding?.inputDigest, body = selected.binding?.body
      if (action === 'reserve' && !selected.binding) {
        command = { intent: selected.intent, authorization: selected.authorization!, meterOwner: selected.meterOwner!,
          measures: selected.limits.map((m, i) => ({ ...m, maximum: amounts.value[i]! })) }
        const checked = await api.check(command); check()
        if (!mayRead(checked.readActions) || !/^[a-f0-9]{64}$/.test(checked.inputDigest) || !valid()
          || visible.value !== selected || command.measures.some((m, i) => m.maximum !== amounts.value[i])) return
        digest = checked.inputDigest; body = JSON.stringify(command)
      }
      const previous = localStorage.getItem(storageKey)
      localStorage.setItem(storageKey, JSON.stringify(p)); restore(s)
      try {
        if (action === 'reserve') {
          if (!body) throw new Error('原预约请求待核实。')
          if (command) {
            const bound = await api.bind(command); check()
            if (bound.inputDigest !== digest || !mayRead(bound.readActions) || !mayRead(selected.readActions)
              || !permissions.has('mes-work-order:add') || !permissions.has('plm-release-use:reserve')
              || !session.value?.fieldsWritable || localStorage.getItem(storageKey) !== JSON.stringify(p))
              throw new Error('固定请求待核实。')
          }
          const reply = await api.reserve(body); check()
          if (!mayRead(reply.readActions) || !reply.receipt || reply.inputDigest !== digest || reply.receipt.reference.inputDigest !== digest
            || reply.receipt.executionRequestKey !== k || reply.receipt.reservedRoot !== selected.intent.reservedRoot)
            throw new Error('预约回执待核实。')
        } else {
          const reply = await api.close(selected.intent, selected.receipt?.reference ?? null, selected.binding?.inputDigest ?? null); check()
          if (!reply.closed || !same(reply.intent, selected.intent) || !mayRead(reply.readActions)) throw new Error('关闭回执待核实。')
        }
      } catch (error) {
        check()
        if (definitiveRejection(error)) {
          if (previous && previous !== JSON.stringify(p) && localStorage.getItem(storageKey) === JSON.stringify(p))
            localStorage.setItem(storageKey, previous)
          forget(s, p)
        }
        throw error
      }
      if (localStorage.getItem(storageKey) === JSON.stringify(p)) await read(s, k, check)
    })
  } catch (error) {
    if (version === epoch) {
      clearResult(); message.value = definitiveRejection(error) ? '请求已拒绝，请重新查询原预约。' : '结果待核实，将按原键查询。'
      if (pending.value) schedule()
    }
  } finally { if (epoch === version) busy.value = false }
}
function storage(e: StorageEvent) { if (session.value && e.key === channel(session.value)) changed() }
watch(canRead, changed)
onMounted(() => {
  mounted = true; window.addEventListener(AUTH_EVENT, changed); window.addEventListener(engineeringAuthorityEvent, changed)
  window.addEventListener('storage', storage); changed()
})
onBeforeUnmount(() => {
  mounted = false; epoch++; backoff.stop(); window.removeEventListener(AUTH_EVENT, changed)
  window.removeEventListener(engineeringAuthorityEvent, changed); window.removeEventListener('storage', storage)
})
</script>
