<template>
  <section aria-label="用途准入建单">
    <p v-if="message" role="status">{{ message }}</p>
    <button v-if="!pending && !reservation && !created && !closed" :disabled="disabled || busy" @click="load">
      读取建单预约
    </button>
    <template v-if="reservation && context && !pending && !created && !closed">
      <label v-if="context.departments.length">
        归属部门
        <select v-model="department" :disabled="busy">
          <option value="">{{ context.allowsUnbound ? '不绑定部门' : '请选择部门' }}</option>
          <option v-for="item in context.departments" :key="item.id" :value="item.id">{{ item.name }}</option>
        </select>
      </label>
      <button :disabled="disabled || busy || (!department && !context.allowsUnbound)" @click="submit">按原意图创建工单</button>
    </template>
    <template v-if="pending || created || closed">
      <button :disabled="busy" @click="recover">查询原建单结果</button>
      <button v-if="pending && retry && !created && !closed" :disabled="disabled || busy" @click="submit">按原请求重试</button>
    </template>
    <p v-if="receipt">工单 {{ receipt.workOrderNo }}，制造快照 {{ receipt.snapshotId }}</p>
    <WorkOrderReleasePanel v-if="receipt" :intake="receipt" />
  </section>
</template>

<script setup lang="ts">
import { computed, defineAsyncComponent, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { ExecutionIdentity } from '@/api/mes/executionIntents'
import { workOrderApi } from '@/api/mes/mes'
import { workOrderIntakeApi, type WorkOrderIntakeCommand, type WorkOrderIntakeReceipt } from '@/api/mes/workOrderIntake'
import { deviationClaims, type ClaimOriginal } from '@/api/plm/deviationClaims'
import { reservationApi, type ReservationRef } from '@/api/plm/releaseReservations'
import { releaseUse } from '@/api/plm/releaseUse'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { engineeringAuthorityEvent, useEngineeringSourcePermissions } from '@/auth/engineeringSourcePermissions'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { digestValue, matchesIntakeReceipt, sameWorkOrderId, sameWorkOrderIntent, saveWorkOrderIntakeRecord,
  validIntakeSeals, workOrderIntakeRecord } from '@/auth/workOrderIntakeRecovery'
import type { WorkOrderCreationContext } from '@/types/mes/workOrderCreation'

const WorkOrderReleasePanel = defineAsyncComponent(() => import('./WorkOrderReleasePanel.vue'))
const props = defineProps<{ intent: ExecutionIdentity; dispatchId: string; channel: string; tenantId: string; actorId: string;
  disabled: boolean; created: boolean; closed?: boolean }>()
const emit = defineEmits<{ pending: [boolean]; committed: [] }>()
const { t, te } = useI18n({
  useScope: 'local', fallbackLocale: 'zh-CN',
  messages: { 'zh-CN': { intake: {
    rejected: '建单未提交，请核对预约和当前权限。',
    REL_USE_AUTHORIZATION_REQUIRED: '用途许可缺失，建单未提交。',
    REL_RESERVATION_REQUIRED: '预约缺失，建单未提交。',
    REL_RESERVATION_CLOSED: '原预约已关闭，建单未提交。',
    REL_SUSPENDED: '用途许可已暂停，建单未提交。',
    REL_REVOKED: '用途许可已撤销，建单未提交。',
    REL_REQUIRED_FENCED: '所需用途条件尚未采用，建单未提交。',
    DEV_CLAIM_NOT_CONFIRMED: '必需的偏离占用尚未全部确认，建单未提交。',
    WORK_ORDER_ENGINEERING_CHANGED: '工程来源已更新，建单未提交。',
    RESOURCE_NOT_FOUND: '当前权限下无法读取原件。',
  } } },
})
const context = ref<WorkOrderCreationContext>()
const reservation = ref<ReservationRef>()
const deviationSeals = ref<WorkOrderIntakeCommand['deviationSeals']>()
const receipt = ref<WorkOrderIntakeReceipt>()
const department = ref('')
const message = ref('')
const busy = ref(false)
const pending = ref(false)
const retry = ref(false)
const slot = computed(() => `${props.channel}/work-order-intake`)
let generation = 0

function sync() {
  const saved = workOrderIntakeRecord(slot.value)
  pending.value = saved !== null
  emit('pending', pending.value)
  return saved
}
function reset() {
  generation++
  reservation.value = undefined
  deviationSeals.value = undefined
  context.value = undefined
  receipt.value = undefined
  department.value = ''
  message.value = ''
  busy.value = false
  retry.value = false
  try { sync() } catch { pending.value = true; emit('pending', true); message.value = '保存的建单记录需要核对。' }
}
const readable = useEngineeringSourcePermissions(reset)

function onStorage(event: StorageEvent) {
  if (event.key === slot.value || event.key === null) reset()
}
onMounted(() => {
  reset()
  window.addEventListener(AUTH_EVENT, reset)
  window.addEventListener(engineeringAuthorityEvent, reset)
  window.addEventListener('storage', onStorage)
})
onBeforeUnmount(() => {
  generation++
  window.removeEventListener(AUTH_EVENT, reset)
  window.removeEventListener(engineeringAuthorityEvent, reset)
  window.removeEventListener('storage', onStorage)
})
watch(() => [props.channel, props.dispatchId, props.intent.executionRequestKey, props.intent.reservedRoot, props.intent.requestDigest],
  reset, { flush: 'sync' })

async function run(action: (check: () => void, selected: ExecutionIdentity) => Promise<void>) {
  if (busy.value) return
  const epoch = generation, stamp = identityStamp(), selected = { ...props.intent }
  const current = () => epoch === generation && stamp === identityStamp() && authenticationCanRead()
    && sameWorkOrderIntent(selected, props.intent)
  const check = () => { if (!current()) throw new Error('本次请求的身份或原意图已变化。') }
  busy.value = true
  message.value = ''
  try { check(); await action(check, selected) }
  catch (error) {
    if (!current()) return
    const code = (error as { response?: { data?: { message?: string } } } | null)?.response?.data?.message
    const errorKey = code ? 'intake.' + code : ''
    message.value = pending.value ? '结果待核实，请查询原建单结果。'
      : definitiveRejection(error) ? t(te(errorKey, 'zh-CN') ? errorKey : 'intake.rejected') : '当前无法核实建单资料。'
  } finally { if (current()) busy.value = false }
}

function load() {
  if (props.disabled || pending.value) return
  return run(async (check, selected) => {
    const dispatch = props.dispatchId
    const [view, authorization, permit] = await Promise.all([
      reservationApi.read(selected), workOrderApi.creationContext(), releaseUse.read(dispatch),
    ])
    check()
    const value = authorization.data
    const raw = view.receipt
    if (!readable(view.readActions) || view.closed || view.intentState !== 'PENDING'
      || !sameWorkOrderIntent(view.intent, selected) || !raw
      || !sameWorkOrderIntent({ executionRequestKey: raw.executionRequestKey, reservedRoot: raw.reservedRoot,
        requestDigest: raw.executionDigest }, selected)
      || !sameWorkOrderId(raw.reference?.id, raw.reference?.id)
      || !Number.isSafeInteger(raw.reference?.version) || raw.reference.version < 1 || !digestValue(raw.reference.inputDigest)) {
      message.value = t('intake.REL_RESERVATION_REQUIRED')
      return
    }
    if (authorization.code !== 0 || !value || !sameWorkOrderId(value.actorId, props.actorId)
      || !sameWorkOrderId(value.tenantId, props.tenantId) || !value.authorityVersion) throw new Error('建单身份已变化。')
    const signed = permit.authorization
    const policy = permit.snapshot?.policy
    if (!readable(permit.readActions) || !signed || !raw.authorization
      || !sameWorkOrderId(signed.id, raw.authorization.id) || signed.owner !== raw.authorization.owner
      || !signed.version || signed.version !== raw.authorization.version
      || !digestValue(signed.digest) || signed.digest !== raw.authorization.digest
      || !sameWorkOrderId(permit.snapshot?.dispatchId, dispatch) || !Array.isArray(policy?.applicability)) {
      message.value = t('intake.REL_USE_AUTHORIZATION_REQUIRED')
      return
    }
    const requirements = policy.applicability.filter(item => item.condition === 'DEV')
    const requirement = requirements[0]
    if (!requirement || requirements.length !== 1 || typeof requirement.required !== 'boolean'
      || requirement.required === false && !requirement.basis?.trim()) {
      message.value = t('intake.DEV_CLAIM_NOT_CONFIRMED')
      return
    }
    if (requirement.required) {
      const claim = await deviationClaims.read(selected.executionRequestKey)
      check()
      if (!claim || !readable(claim.readActions) || !matchesClaim(claim, selected, raw.reference)) {
        message.value = t('intake.DEV_CLAIM_NOT_CONFIRMED')
        return
      }
      deviationSeals.value = claim.receipt.seals
    }
    reservation.value = raw.reference
    context.value = value
  })
}

function matchesClaim(claim: ClaimOriginal, intent: ExecutionIdentity, expected: ReservationRef) {
  const value = claim.receipt
  if (value?.state !== 'HELD' || value.reason || !validIntakeSeals(value.seals)
    || !sameWorkOrderIntent({ executionRequestKey: value.executionRequestKey, reservedRoot: value.reservedRoot,
      requestDigest: value.executionDigest }, intent)
    || !sameWorkOrderId(value.reservation?.id, expected.id) || value.reservation.version !== expected.version
    || value.reservation.inputDigest !== expected.inputDigest || !digestValue(claim.inputDigest)
    || !Array.isArray(value.limits) || value.seals.length !== value.limits.length) return false
  return value.seals.every((seal, index) => {
    const policy = value.limits[index]?.policy
    return policy && seal.inputDigest === claim.inputDigest && sameWorkOrderId(seal.policy.scopeId, policy.scopeId)
      && seal.policy.policyNumber === policy.policyNumber && seal.policy.decisionDigest === policy.decisionDigest
  })
}

function clearIntakeRecord(expected: string | null) {
  if (localStorage.getItem(slot.value) !== expected) throw new Error('保存的原建单请求已变化。')
  if (expected !== null) localStorage.removeItem(slot.value)
  sync()
}

function accept(selected: ExecutionIdentity, value: unknown, expected: string | null, check: () => void) {
  check()
  if (!matchesIntakeReceipt(selected, value)) throw new Error('建单结果与原意图不一致。')
  clearIntakeRecord(expected)
  receipt.value = value
  emit('committed')
}

function submit() {
  if (props.disabled) return
  return run(async (check, selected) => {
    await navigator.locks.request(props.channel, { mode: 'exclusive' }, async () => {
      check()
      const saved = sync()
      if (saved && (!retry.value || !sameWorkOrderIntent(saved.intent, selected))) return
      const form = newCommand(selected)
      const body = saved ?? form
      if (!body) return
      localStorage.setItem(props.channel, selected.executionRequestKey)
      saveWorkOrderIntakeRecord(slot.value, body)
      sync()
      const submitted = localStorage.getItem(slot.value)
      retry.value = false
      try { accept(selected, await workOrderIntakeApi.create(body), submitted, check) }
      catch (error) {
        check()
        const reply = (error as { response?: { status: number; data?: { message?: string } } } | null)?.response
        if (!saved && reply && definitiveRejection(error) && ![401, 403, 404].includes(reply.status)
          && reply.data?.message !== 'ORIGINAL_OPERATION_INPUT_CONFLICT') {
          clearIntakeRecord(submitted)
        }
        throw error
      }
    })
  })
}

function newCommand(intent: ExecutionIdentity): WorkOrderIntakeCommand | null {
  return reservation.value && context.value && (department.value || context.value.allowsUnbound)
    ? { intent, reservation: reservation.value, authorityVersion: context.value.authorityVersion,
      departmentId: department.value || null, ...(deviationSeals.value && { deviationSeals: deviationSeals.value }) }
    : null
}

function recover() {
  return run(async (check, selected) => {
    await navigator.locks.request(props.channel, { mode: 'exclusive' }, async () => {
      check()
      const saved = sync()
      if (saved && !sameWorkOrderIntent(saved.intent, selected)) return
      const observed = localStorage.getItem(slot.value)
      const value = await workOrderIntakeApi.recover(selected)
      check()
      if (!sameWorkOrderIntent(value.intent, selected)) throw new Error('无法核实原建单结果。')
      if (value.state === 'COMMITTED') accept(selected, value.receipt, observed, check)
      else if (value.state === 'CLOSED' && value.receipt === null) {
        clearIntakeRecord(observed)
        message.value = '原建单意图已关闭。'
      } else if (value.state === 'PENDING' && value.receipt === null && saved) {
        retry.value = true
        message.value = '原键尚无已提交工单，可按保存的请求重试。'
      } else {
        retry.value = false
        message.value = '结果待核实，请保留原键。'
      }
    })
  })
}
</script>
