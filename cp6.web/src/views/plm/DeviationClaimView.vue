<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { deviation, type DevSession } from '@/api/plm/engineeringDeviation'
import { deviationClaims as api, type ClaimOriginal, type ClaimPreview } from '@/api/plm/deviationClaims'
import { reservationApi } from '@/api/plm/releaseReservations'
import type { UseSession } from '@/api/plm/releaseUse'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { engineeringAuthorityEvent, useEngineeringSourcePermissions } from '@/auth/engineeringSourcePermissions'
import { createRecoveryBackoff } from '@/auth/financeOperationRecovery'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import i18n from '@/i18n'
import { tOr } from '@/i18n/tOr'
import { usePermissionStore } from '@/stores/permission'

interface Pending { key: string; digest: string }
const rollbackReasons = new Map<string, string>([
  ['DEV_CLAIM_POLICY_INACTIVE', '偏离政策已停用或当前未生效。请确认政策有效期和状态。'],
  ['DEV_CLAIM_SCOPE_UNKNOWN', '适用的偏离范围或计量依据未确认。'],
  ['DEV_CLAIM_SHARE_UNKNOWN', '偏离限制对应的原预约份额未确认。'],
  ['DEV_CLAIM_SOURCE_INACTIVE', '原意图或用途许可已不能用于占额。'],
  ['DEV_CLAIM_LIMIT_SET_CHANGED', '适用的偏离限制已变化。'],
  ['DEV_CLAIM_LIMIT_EXCEEDED', '决定前复核发现剩余限额已不足。'],
  ['DEV_SOURCE_VERSION_CHANGED', '偏离政策所依据的工程版本已变化。'],
  ['REL_RESERVATION_REQUIRED', '当前执行意图缺少有效的原预约。'],
  ['REL_RESERVATION_CLOSED', '原预约已封闭。'],
  ['REL_RESERVATION_CHANGED', '原预约或许可版本已变化。'],
  ['REL_USE_AUTHORIZATION_REQUIRED', '原预约缺少已签署的用途许可。'],
  ['REL_AUTHORIZATION_MISMATCH', '用途许可尚未签署或已不匹配。'],
  ['REL_REQUIRED_FENCED', '用途许可仍有必须满足的条件。'],
  ['REL_OUTSIDE_WINDOW', '当前时间不在用途许可的有效期内。'],
  ['REL_EXPIRED', '用途许可已到期。'],
  ['REL_SUSPENDED', '用途许可已暂停。'],
  ['REL_REVOKED', '用途许可已撤销。'],
  ['REL_SCOPE_MISMATCH', '用途许可的范围与当前意图不匹配。'],
  ['REL_DISPATCH_MISMATCH', '工程派工与当前用途许可的来源不匹配。'],
  ['REL_SITE_CHANGED', '用途许可的现场版本已变化。'],
  ['REL_TECHNICAL_BASIS_MISSING', '用途许可缺少经批准的技术依据。'],
  ['REL_MANUFACTURING_BASIS_REQUIRED', '用途许可缺少可核对的制造依据。'],
  ['REL_ENGINEERING_SITE_MISMATCH', '用途许可现场与工程依据不一致。'],
  ['REL_METER_BOUNDARY_UNPROVEN', '用途许可的计量边界尚未确认。'],
  ['EXECUTION_INTENT_NOT_OBSERVED', '当前范围内无法读到 MES 原意图。'],
  ['EXECUTION_INTENT_NOT_PENDING', 'MES 原意图已离开待执行状态。'],
  ['EXECUTION_INTENT_CHANGED', 'MES 原意图的版本或内容已变化。'],
  ['EXECUTION_SOURCE_CHANGED', 'MES 原意图的工程派工或现场依据已变化。'],
  ['SCOPE_AUTHORITY_CHANGED', '当前操作权限范围已变化。'],
  ['OBJECT_FORBIDDEN', '当前权限范围无法确认登记所需的对象。'],
])
const permissions = usePermissionStore()
const readKeys = ['plm-engineering-deviation:query', 'plm-engineering-revision:query', 'mes-work-order:query', 'plm-release-use:query']
const canRead = computed(() => permissions.loaded && readKeys.every(k => permissions.has(k)))
const key = ref(''), message = ref(''), busy = ref(false), dev = ref<DevSession>(), rel = ref<UseSession>()
const repreview = ref(false)
const repreviewLabel = computed(() => tOr(i18n.global, '重新预览当前限制'))
const pending = ref<Pending>(), original = ref<ClaimOriginal>(), preview = ref<ClaimPreview>()
const mayRead = useEngineeringSourcePermissions(refresh)
const rows = computed(() => original.value && original.value.receipt.executionRequestKey === key.value && mayRead(original.value.readActions)
  ? original.value.receipt.limits : preview.value?.command.intent.executionRequestKey === key.value && mayRead(preview.value?.readActions)
    ? preview.value!.limits : [])
const backoff = createRecoveryBackoff()
let epoch = 0, mounted = false
function channel() {
  const s = dev.value!
  return ['cp6_dev_claim_v1', s.environmentId, s.tenantId, s.actorId, rel.value!.evidenceMode].join('/')
}
function restore() {
  const raw = localStorage.getItem(channel())
  const p: Pending | null = raw && JSON.parse(raw)
  if (p && (!p.key || p.key.length > 128 || !/^[0-9a-f]{64}$/.test(p.digest))) throw new Error('原请求记录异常。')
  pending.value = p ?? undefined
  if (p) key.value = p.key
}
function forget(p: Pending) {
  if (localStorage.getItem(channel()) === JSON.stringify(p)) localStorage.removeItem(channel())
  restore()
}
function guard() {
  const version = epoch, stamp = identityStamp()
  return () => {
    if (!mounted || version !== epoch || stamp !== identityStamp() || !canRead.value || !authenticationCanRead())
      throw new Error('当前身份或权限已变化。')
  }
}
function clear() { original.value = undefined; preview.value = undefined; message.value = ''; repreview.value = false }
function later() { backoff.schedule(() => { if (mounted && canRead.value) void (dev.value ? lookup() : initialize()) }) }
async function initialize() {
  const check = guard(), n = epoch
  try {
    const [d,r] = await Promise.all([deviation.session(), reservationApi.session()]); check()
    if (d.actorId !== r.actorId || d.environmentId !== r.environmentId || d.tenantId !== r.tenantId) throw new Error('来源身份已变化。')
    dev.value = d; rel.value = r; restore()
    if (pending.value) await lookup()
  } catch { if (epoch === n) { message.value = '读取权限失败，将重试。'; later() } }
}
function refresh() {
  epoch++; backoff.stop(); clear(); key.value = ''; pending.value = undefined; dev.value = undefined; rel.value = undefined; busy.value = false
  if (mounted && canRead.value && authenticationCanRead()) void initialize()
}
async function digest(body: string) {
  const bytes = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(body))
  return Array.from(new Uint8Array(bytes), x => x.toString(16).padStart(2,'0')).join('')
}
function accept(v: ClaimOriginal, k: string, p?: Pending, expected?: ClaimPreview) {
  const r = v.receipt
  if (!mayRead(v.readActions) || v.receipt.executionRequestKey !== k || !v.receipt.limits.length
    || !/^[0-9a-f]{64}$/.test(v.inputDigest) || p && v.inputDigest !== p.digest
    || new Set(r.limits.map(l => l.policy.scopeId)).size !== r.limits.length
    || (r.state === 'HELD' ? !!r.reason || r.seals.length !== r.limits.length || new Set(r.seals.map(s => s.claimId)).size !== r.seals.length
      || r.seals.some((s,i) => !s.claimId || s.inputDigest !== v.inputDigest || s.policy.scopeId !== r.limits[i]?.policy.scopeId
        || s.policy.decisionDigest !== r.limits[i]?.policy.decisionDigest || s.policy.policyNumber !== r.limits[i]?.policy.policyNumber)
      : r.state !== 'REJECTED' || !r.reason || r.seals.length !== 0)
    || expected && (r.reservedRoot !== expected.command.intent.reservedRoot || r.executionDigest !== expected.command.intent.requestDigest
      || r.reservation.id !== expected.command.reservation.id || r.reservation.version !== expected.command.reservation.version
      || r.reservation.inputDigest !== expected.command.reservation.inputDigest || r.limits.length !== expected.command.limits.length
      || r.limits.some(({ policy }, i) => policy.scopeId !== expected.command.limits[i]?.scopeId
        || policy.policyNumber !== expected.command.limits[i]?.policyNumber || policy.decisionDigest !== expected.command.limits[i]?.decisionDigest)))
    throw new Error('原决定待核实。')
  original.value = v; preview.value = undefined
  message.value = r.state === 'HELD' ? '原占额已保留，执行时复核当前许可。'
    : r.reason === 'DEV_CLAIM_LIMIT_EXCEEDED' ? '原请求超过剩余限额，全部限制均未新增占额。'
    : r.reason === 'DEV_CLAIM_SHARE_OVERLAPS' ? '原请求的制造范围与已占份额冲突，全部限制均未新增占额。' : '这份原请求已被拒绝。'
  if (p) forget(p)
}
async function lookup() {
  if (busy.value || !dev.value || !key.value) return
  const check = guard(), n = epoch, k = key.value, p = pending.value
  busy.value = true; clear()
  try {
    const observed = await api.read(k); check()
    if (observed) { accept(observed,k,p); if (pending.value) later(); else backoff.stop(); return }
    const mes = await reservationApi.intent(k); check()
    const m = mes.original, s = dev.value
    if (!mayRead(mes.readActions) || mes.state !== 'PENDING' || !m || m.identity.executionRequestKey !== k
      || m.actorId !== s.actorId || m.request.expectedScope.actorId !== s.actorId || m.request.expectedScope.tenantId !== s.tenantId
      || m.request.expectedScope.environmentId !== s.environmentId || m.request.expectedScope.evidenceMode !== rel.value?.evidenceMode)
      throw new Error('原意图待核实。')
    const v = await api.preview(m.identity); check()
    if (!mayRead(v.readActions) || !mayRead(mes.readActions) || key.value !== k || v.command.intent.executionRequestKey !== k
      || v.command.intent.reservedRoot !== m.identity.reservedRoot || v.command.intent.requestDigest !== m.identity.requestDigest
      || !v.limits.length || p && p.digest !== await digest(JSON.stringify(v.command))) throw new Error('原范围待核实。')
    check(); preview.value = v
    message.value = p ? '尚未观察到原决定。可按相同载荷重试。' : '已核对本次全部限制。'
    if (p) later(); else backoff.stop()
  } catch { if (epoch === n) { clear(); message.value = '原决定或来源待核实，请按原键查询。'; if (p) later() } }
  finally { if (epoch === n) busy.value = false }
}
function writable() {
  return canRead.value && !!preview.value && mayRead(preview.value.readActions) && preview.value.command.intent.executionRequestKey === key.value
    && dev.value?.fieldsWritable && rel.value?.fieldsWritable && ['plm-engineering-deviation:claim','plm-release-use:reserve','mes-work-order:add'].every(k => permissions.has(k))
}
async function send() {
  const v = preview.value
  if (!v || busy.value || !writable()) return
  const check = guard(), n = epoch, k = key.value, body = JSON.stringify(v.command)
  busy.value = true
  try {
    const p = { key: k, digest: await digest(body) }; check()
    await navigator.locks.request(channel(), async () => {
      check(); restore()
      if (!writable() || preview.value !== v || pending.value && (pending.value.key !== k || pending.value.digest !== p.digest)) return
      const [d,r] = await Promise.all([deviation.session(),reservationApi.session()]); check()
      if (d.actorId !== dev.value?.actorId || d.tenantId !== dev.value.tenantId || d.environmentId !== dev.value.environmentId
        || r.actorId !== d.actorId || r.tenantId !== d.tenantId || r.environmentId !== d.environmentId || r.evidenceMode !== rel.value?.evidenceMode) throw new Error('来源身份已变化。')
      dev.value = d; rel.value = r
      restore()
      if (!writable() || preview.value !== v || pending.value && (pending.value.key !== k || pending.value.digest !== p.digest)) return
      localStorage.setItem(channel(), JSON.stringify(p)); restore()
      try { const result = await api.claim(body); check(); accept(result,k,p,v); if (pending.value) later(); else backoff.stop() }
      catch (error) { check(); if (definitiveRejection(error)) forget(p); throw error }
    })
  } catch (error) {
    if (epoch === n) {
      clear()
      const rejected = definitiveRejection(error)
      const response = (error as { response?: { status?: number; data?: { message?: string } } } | null)?.response
      const code = response?.data?.message ?? ''
      if (rejected && response?.status === 409 && code === 'ORIGINAL_OPERATION_INPUT_CONFLICT') {
        message.value = tOr(i18n.global, '此请求已被拒绝，请按原键查看决定。')
      } else if (rejected) {
        repreview.value = true
        const reason = tOr(i18n.global, code, rollbackReasons.get(code) ?? '本次登记已被拒绝。')
        message.value = reason + tOr(i18n.global, '请重新预览当前限制。')
      } else {
        message.value = '结果待核实，将按原键查询。'
      }
      if (pending.value) later()
    }
  } finally { if (epoch === n) busy.value = false }
}
function storage(e: StorageEvent) { if (!e.key || dev.value && rel.value && e.key === channel()) refresh() }
watch(canRead, refresh)
onMounted(() => {
  mounted = true; window.addEventListener(AUTH_EVENT,refresh); window.addEventListener(engineeringAuthorityEvent,refresh)
  window.addEventListener('storage',storage); refresh()
})
onBeforeUnmount(() => {
  mounted = false; epoch++; backoff.stop(); window.removeEventListener(AUTH_EVENT,refresh)
  window.removeEventListener(engineeringAuthorityEvent,refresh); window.removeEventListener('storage',storage)
})
</script>

<template>
  <section v-if="canRead" aria-label="偏离执行占额">
    <h2>偏离执行占额</h2>
    <form @submit.prevent="lookup">
      <label>MES 原执行键 <input v-model.trim="key" maxlength="128" :disabled="busy || !!pending" @input="clear"></label>
      <button :disabled="busy || !dev || !key">{{ repreview ? repreviewLabel : '查询占额与原决定' }}</button>
    </form>
    <p role="status">{{ message }}</p>
    <template v-if="rows.length">
      <p>原预约 {{ original?.receipt.reservation.id ?? preview?.command.reservation.id }}</p>
      <table><thead><tr><th>限制位置与计量</th><th>总上限</th><th>决定前已用 U</th><th>决定前未结 H</th><th>本次最大暴露</th></tr></thead>
        <tbody><tr v-for="l in rows" :key="l.policy.scopeId"><th>{{ l.position }} · {{ l.meter.event }}（{{ l.meter.unit }}）</th>
          <td>{{ l.total }}</td><td>{{ l.used }}</td><td>{{ l.held }}</td><td>{{ l.maximumExposure }}</td></tr></tbody></table>
      <p v-for="s in original?.receipt.seals" :key="s.claimId">占额原件 {{ s.claimId }} · 政策 {{ s.policy.policyNumber }}</p>
      <button v-if="preview" :disabled="busy || !writable()" @click="send">{{ pending ? '按原载荷重试' : '登记全部偏离占额' }}</button>
    </template>
  </section>
</template>
