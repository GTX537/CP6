<template>
  <section v-if="canRead" aria-label="工单受控下达">
    <h3>受控下达</h3>
    <button :disabled="busy" @click="load()">读取下达范围和状态</button>
    <p v-if="message" role="status">{{ message }}</p>
    <dl v-if="context">
      <dt>下达状态</dt><dd>{{ labels[context.lifecycle] ?? context.lifecycle }}</dd>
      <dt>执行准入</dt><dd>{{ labels[context.executionAdmission] ?? context.executionAdmission }}</dd>
      <template v-for="handoff in context.handoffs" :key="handoff.owner">
        <dt>{{ handoff.owner }}</dt><dd>{{ labels[handoff.state] ?? handoff.state }}</dd>
      </template>
    </dl>
    <form v-if="context?.lifecycle === 'DRAFT' && canRelease && !pending && !recoveryBlocked" @submit.prevent="submit">
      <fieldset :disabled="busy">
        <legend>完整工序及原件引用</legend>
        <div v-for="occurrence in context.occurrences" :key="occurrence.occurrenceId">
          <p>{{ occurrence.processCode }} {{ occurrence.name }}</p>
          <label>质量义务摘要 <input v-model.trim="quality[occurrence.occurrenceId]" maxlength="64" required /></label>
          <label v-if="occurrence.requiresResources">资源 Claim ID
            <input v-model.trim="resources[occurrence.occurrenceId]" maxlength="36" required />
          </label>
        </div>
        <button :disabled="!complete">下达</button>
      </fieldset>
    </form>
    <template v-if="pending">
      <button :disabled="busy" @click="recover">查询原下达结果</button>
      <button v-if="retry && canRelease" :disabled="busy" @click="submit">按原请求重试</button>
      <button v-if="retry && canRelease" :disabled="busy" @click="discardRolledBack">放弃已回滚的请求</button>
    </template>
    <MaterialResponsibilities :intake="intake" />
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { WorkOrderIntakeReceipt } from '@/api/mes/workOrderIntake'
import { workOrderReleaseApi, type ReleaseCommand, type ReleaseContext, type ReleaseRoot } from '@/api/mes/workOrderRelease'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { engineeringAuthorityEvent } from '@/auth/engineeringSourcePermissions'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { digestValue, sameWorkOrderId } from '@/auth/workOrderIntakeRecovery'
import { clearReleaseDraft, matchesReleaseOriginal, matchesReleaseReceipt, readReleaseDraft, sameReleaseRoot, saveReleaseDraft, type ReleaseDraft } from '@/auth/workOrderReleaseRecovery'
import { usePermissionStore } from '@/stores/permission'
import MaterialResponsibilities from './MaterialResponsibilities.vue'

const props = defineProps<{ intake: WorkOrderIntakeReceipt }>()
const permission = usePermissionStore()
const canRead = computed(() => permission.loaded && permission.has('mes-work-order:query'))
const canRelease = computed(() => canRead.value && permission.has('mes-work-order:release'))
const releaseRejectionMessages = {
  rejected: '下达未提交，请核对当前工单、许可和原件。',
  WORK_ORDER_RELEASE_INVALID: '下达请求不完整，请核对工单和工序。',
  WORK_ORDER_RELEASE_GROUP_INCOMPLETE: '工单下达缺少工序，请重新读取工序范围。',
  WORK_ORDER_QUALITY_OBLIGATION_REQUIRED: '缺少已登记的质量义务，下达未提交。',
  QAP_SOURCE_MISMATCH: '质量义务与当前冻结工序不匹配，下达未提交。',
  EXPECTED_MISMATCH: '质量义务与当前已登记的决定不一致，请重新核对。',
  WORK_ORDER_RESOURCE_CLAIM_REQUIRED: '缺少完整的资源 Claim，下达未提交。',
  RESOURCE_CLAIM_REVISION_CHANGED: '资源 Claim 版本已变更，请重新准备。',
  RESOURCE_ADOPTION_CONDITION_CHANGED: '资源当前条件已变化，请重新准备资源 Claim。',
  RESOURCE_ADOPTION_EVIDENCE_UNKNOWN: '资源资格证据待核实，下达未提交。',
  RESOURCE_ADOPTION_DEADLINE: '已超出资源准入期限，请复核当前资源计划。',
  REL_SUSPENDED: '用途许可已暂停，下达未提交。',
  REL_REVOKED: '用途许可已撤销，下达未提交。',
  REL_OUTSIDE_WINDOW: '当前时间超出用途许可窗口，下达未提交。',
  REL_REQUIRED_FENCED: '所需用途条件仍受限，下达未提交。',
  WORK_ORDER_SOURCE_CURRENT_REQUIRED: '当前来源尚未接入正式准入，下达未提交。',
  WORK_ORDER_ENGINEERING_CHANGED: '冻结技术的当前资格已变化，下达未提交。',
  ENGINEERING_BASELINE_SOURCES_CHANGED: '冻结技术的来源已变化，下达未提交。',
  WORK_ORDER_RELEASE_STATE_CHANGED: '工单下达状态已变化，请重新读取。',
  DEV_CLAIM_NOT_CONFIRMED: '必需的偏离占用未确认，下达未提交。',
  DEV_CLAIM_POLICY_INACTIVE: '偏离占用政策当前未生效，下达未提交。',
}
const { t } = useI18n({ useScope: 'local', fallbackLocale: 'zh-CN', messages: { 'zh-CN': { release: releaseRejectionMessages } } })
const originalKeyProtection = new Set(['OPERATIONS_OUTCOME_UNKNOWN', 'ORIGINAL_OPERATION_INPUT_CONFLICT'])
const MAX_RELEASE_ERROR_BYTES = 256 * 1024
const MAX_RELEASE_ERROR_NODES = 10_000
const MAX_RELEASE_ERROR_DEPTH = 64
const labels: Record<string, string> = { DRAFT: '待下达', RELEASED: '已下达', SUSPENDED: '已暂停',
  NOT_RELEASED: '下达后方可申请准入', REQUIRES_CURRENT_ADMISSION: '待执行方当前准入', PENDING: '待接收' }
const context = ref<ReleaseContext>()
const quality = ref<Record<string, string>>({})
const resources = ref<Record<string, string>>({})
const message = ref('')
const busy = ref(false)
const retry = ref(false)
const recoveryBlocked = ref(false)
const pending = ref<ReleaseDraft | null>(null)
type ReleaseErrorResponse = {
  status: number
  data?: unknown
  headers?: Record<string, unknown>
  request?: { responseType?: string; responseText?: string }
}
type ReleaseError = { response?: ReleaseErrorResponse }
const slot = computed(() => `cp6.work-order-release/${props.intake.workOrderId.toLowerCase()}/${props.intake.snapshotId.toLowerCase()}`)
const identity = computed(() => ({ rootId: props.intake.workOrderId, snapshotId: props.intake.snapshotId,
  snapshotDigest: props.intake.snapshotDigest }))
const draftOccurrences = computed<ReleaseRoot['occurrences'] | undefined>(() => {
  if (!context.value?.occurrences.length) return
  const draft: ReleaseRoot['occurrences'] = []
  for (const occurrence of context.value.occurrences) {
    const qualityContextDigest = quality.value[occurrence.occurrenceId]
    const resourceClaimId = occurrence.requiresResources ? resources.value[occurrence.occurrenceId] : null
    if (!digestValue(qualityContextDigest) || resourceClaimId === undefined ||
      (occurrence.requiresResources && !sameWorkOrderId(resourceClaimId, resourceClaimId))) return
    draft.push({ occurrenceId: occurrence.occurrenceId, qualityContextDigest, resourceClaimId })
  }
  return draft
})
const complete = computed(() => draftOccurrences.value !== undefined)
let serial = 0

function reset() {
  serial++
  context.value = undefined
  quality.value = {}
  resources.value = {}
  message.value = ''
  busy.value = retry.value = false
  recoveryBlocked.value = false
  try { pending.value = readReleaseDraft(slot.value) }
  catch { pending.value = null; recoveryBlocked.value = true; message.value = '原请求无法读取，请联系业务管理员。' }
}

function capture() {
  const request = ++serial
  const stamp = identityStamp()
  const snapshot = identity.value
  return () => request === serial && stamp === identityStamp() && authenticationCanRead() && canRead.value
    && sameReleaseRoot(snapshot, identity.value)
}

async function load(successMessage = '') {
  if (!canRead.value || !authenticationCanRead()) return
  const current = capture()
  busy.value = true
  try {
    const result = await workOrderReleaseApi.context(identity.value.rootId, identity.value.snapshotId)
    if (!current()) return
    context.value = sameReleaseRoot(identity.value, result) ? result : undefined
    if (!recoveryBlocked.value) message.value = context.value ? successMessage : '返回的下达范围与当前快照不一致。'
  } catch {
    if (current()) { context.value = undefined; message.value = '当前无法读取下达范围。' }
  } finally { if (current()) busy.value = false }
}

function clear(command: ReleaseCommand) {
  clearReleaseDraft(slot.value, command.operationId)
  pending.value = null
  retry.value = false
}

function discardRolledBack() {
  if (!pending.value || busy.value || !retry.value || !canRelease.value || !authenticationCanRead()) return
  clear(pending.value.command)
  serial++
  message.value = ''
}

function releaseErrorCode(body: unknown) {
  if (!body || typeof body !== 'object' || Array.isArray(body) || !('message' in body)
    || !Object.hasOwn(body, 'message') || typeof body.message !== 'string') return
  const { message: code } = body
  if (code.length <= 128 && /^[A-Z]/u.test(code) && !/[^A-Z0-9_]/u.test(code)) return code
}

function releaseErrorTooLarge({ data, headers, request }: ReleaseErrorResponse) {
  const length = headers?.['content-length'] ?? headers?.['Content-Length']
  if ((typeof length === 'string' || typeof length === 'number') && Number(length) > MAX_RELEASE_ERROR_BYTES) return true

  // Axios 的浏览器请求可能仍保留经解压的原文，即使 data 已经解析。
  let raw: string | undefined
  if (typeof data === 'string') raw = data
  else if (request && (!request.responseType || request.responseType === 'text')) raw = request.responseText
  if (typeof raw !== 'string') return
  return raw.length > MAX_RELEASE_ERROR_BYTES || new TextEncoder().encode(raw).byteLength > MAX_RELEASE_ERROR_BYTES
}

function mustKeepReleaseOriginal(reply: ReleaseErrorResponse) {
  const tooLarge = releaseErrorTooLarge(reply)
  if (tooLarge) return true

  let remainingNodes = MAX_RELEASE_ERROR_NODES
  // 没有原文时逐项计入紧凑 JSON 的 UTF-8 字节，包括转义和结构字符。
  const encoder = tooLarge === undefined ? new TextEncoder() : undefined
  let remainingBytes = MAX_RELEASE_ERROR_BYTES
  function fitsBytes(bytes: number) {
    if (!encoder) return true
    remainingBytes -= bytes
    return remainingBytes >= 0
  }
  function fitsString(text: string) {
    if (!encoder) return true
    return text.length + 2 <= remainingBytes && fitsBytes(encoder.encode(JSON.stringify(text)).byteLength)
  }
  function visit(value: unknown, depth: number): boolean {
    remainingNodes--
    if (typeof value === 'string') {
      return !fitsString(value) || originalKeyProtection.has(value.trim().toUpperCase())
    }
    if (value === null || typeof value === 'boolean' || typeof value === 'number') {
      return !!encoder && !fitsBytes(JSON.stringify(value).length)
    }
    if (!value || typeof value !== 'object') return false
    if (Array.isArray(value)) {
      if (value.length > remainingNodes || (value.length > 0 && depth === MAX_RELEASE_ERROR_DEPTH)) return true
      if (!fitsBytes(Math.max(2, value.length + 1))) return true
      for (let index = 0; index < value.length; index++) {
        if (remainingNodes === 0 || visit(value[index], depth + 1)) return true
      }
      return false
    }

    if (!fitsBytes(2)) return true
    const fields = value as Record<string, unknown>
    let separatorBytes = 1
    for (const field in fields) {
      if (!Object.hasOwn(fields, field)) continue
      if (depth === MAX_RELEASE_ERROR_DEPTH || remainingNodes === 0 || !fitsBytes(separatorBytes) || !fitsString(field)
        || visit(fields[field], depth + 1)) return true
      separatorBytes = 2
    }
    return false
  }
  return visit(reply.data, 0)
}

async function submit() {
  if (!canRelease.value || busy.value || recoveryBlocked.value || !authenticationCanRead()) return
  const saved = pending.value?.command
  const draft = draftOccurrences.value
  if (saved && !retry.value || !saved && !draft) return
  const command: ReleaseCommand = saved ?? { operationId: crypto.randomUUID(), roots: [{ ...identity.value, occurrences: draft! }] }
  if (!sameReleaseRoot(command.roots[0], identity.value)) return
  // 新尝试开始后，上一轮的回滚证据不能证明本次也未提交。
  const submitted = { command, rolledBack: false }
  try { saveReleaseDraft(slot.value, submitted) }
  catch { message.value = '无法保存原下达请求。'; return }
  pending.value = submitted
  const current = capture()
  busy.value = true
  retry.value = false
  try {
    const result = await workOrderReleaseApi.release(command)
    if (!current()) return
    if (!matchesReleaseReceipt(command, result)) { message.value = '回执待核对，请继续查询原键。'; return }
    clear(command)
    await load()
  } catch (error) {
    if (!current()) return
    const reply = (error as ReleaseError | null)?.response
    const code = reply && !mustKeepReleaseOriginal(reply) ? releaseErrorCode(reply.data) : undefined
    if (reply?.status === 503 && code === 'TECHNICAL_RETRY') {
      retry.value = true
      message.value = '事务已回滚，可以按原请求重试。'
      const rolledBack = { command, rolledBack: true }
      try {
        saveReleaseDraft(slot.value, rolledBack)
        pending.value = rolledBack
      } catch {
        // 原请求仍可同键重试。未保存回滚依据时，刷新后只允许查询原键。
      }
    } else if (reply && code
      && ![401, 403, 404].includes(reply.status) && definitiveRejection(error)) {
      clear(command)
      message.value = t(Object.hasOwn(releaseRejectionMessages, code) ? `release.${code}` : 'release.rejected')
    } else message.value = '下达结果待核实，请继续查询原键。'
  } finally { if (current()) busy.value = false }
}

async function recover() {
  const draft = pending.value
  if (!draft || busy.value || !canRead.value || !authenticationCanRead()
    || !sameReleaseRoot(draft.command.roots[0], identity.value)) return
  const { command } = draft
  const current = capture()
  busy.value = true
  try {
    const result = await workOrderReleaseApi.original(identity.value.rootId, command.operationId)
    if (!current()) return
    if (!matchesReleaseOriginal(command, identity.value.rootId, result)) {
      message.value = '下达结果待核实，请继续查询原键。'; return
    }
    clear(command)
    await load('已找到原下达回执。')
  } catch (error) {
    if (!current()) return
    message.value = '下达结果待核实，请继续查询原键。'
    const reply = (error as ReleaseError | null)?.response
    if (reply && [401, 403, 404].includes(reply.status)) {
      retry.value = false
      context.value = undefined
    }
    if (!draft.rolledBack || !canRelease.value || reply?.status !== 404
      || mustKeepReleaseOriginal(reply)
      || releaseErrorCode(reply.data) !== 'RESOURCE_NOT_FOUND') return
    // 缺失与不可见共用 404。复位还需要当前工单的准确范围确认没有下达绑定。
    const confirmed = await workOrderReleaseApi.context(identity.value.rootId, identity.value.snapshotId)
      .catch(() => undefined)
    if (!current() || !canRelease.value || !confirmed || !sameReleaseRoot(identity.value, confirmed)
      || confirmed.lifecycle !== 'DRAFT' || confirmed.executionAdmission !== 'NOT_RELEASED'
      || confirmed.releaseOperationId !== null) return
    clear(command)
    context.value = confirmed
    message.value = '原请求下达未提交，可以修改后重新提交。'
  }
  finally { if (current()) busy.value = false }
}

watch([identity, canRead, canRelease], reset, { immediate: true })
onMounted(() => {
  window.addEventListener(AUTH_EVENT, reset)
  window.addEventListener(engineeringAuthorityEvent, reset)
})
onBeforeUnmount(() => {
  serial++
  window.removeEventListener(AUTH_EVENT, reset)
  window.removeEventListener(engineeringAuthorityEvent, reset)
})
</script>
