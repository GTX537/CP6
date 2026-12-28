import { computed, onBeforeUnmount, onMounted, reactive, ref, shallowRef, watch } from 'vue'
import { AUTH_EVENT, identityStamp, SPACE_FREEZE_RECOVERY_KEY as slot } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { publicationApi as api, type FreezeContext, type Original, type Preview, type PreviewInput,
  type Reservation, type SealResult } from '@/api/space/publication'
import { matchesContext, matchesIdentity, matchesOriginal, matchesPage, matchesResult, prepareSeal, uuid,
  validInput, validPending, type PendingSeal } from './publicationContract'

export interface Scope {
  siteId: string
  model?: { id?: string, siteId?: string, currentPublishedVersionId?: string | null }
  versions: { id?: string, siteId?: string, modelId?: string, contentRevision?: number, status?: string,
    purpose?: string, name?: string, versionNo?: string }[]
}
const blank = () => ({ versionId: '', warehouseId: '', targetId: '', version: '', digest: '',
  precheckId: '', cutDigest: '', manifestKind: 'FULL_SNAPSHOT', blockingOnly: false })
const emptyDecision = () => ({ decisionId: '', decisionVersion: '', decisionDigest: '', reason: '' })
type Step = 'preview' | 'page' | 'reserve' | 'reservation' | 'seal' | 'lookup' | 'original'
interface Problem { response?: { status?: number, data?: { code?: string | number } } }
const errors: Record<string, string> = {
  SOURCE_APPROVAL_REQUIRED: 'required', SOURCE_APPROVAL_INVALID: 'invalidApproval',
  SOURCE_INTENT_CONFLICT: 'conflict', SOURCE_VERSION_FROZEN: 'frozen', SPACE_PREVIEW_STALE: 'stale',
  CONTENT_MUTATION_UNRESOLVED: 'unresolved', SOURCE_LOCATION_VERSION_INVALID: 'invalidRevision',
  SPACE_ADOPTION_TOO_LARGE: 'tooLarge', SPACE_SCENARIO_NOT_ELIGIBLE: 'scenario',
  SOURCE_MANIFEST_INCOMPLETE: 'incomplete', SPACE_PREVIEW_INVALID: 'invalid', SOURCE_FREEZE_INVALID: 'invalid',
}
function failure(error: unknown, step: Step) {
  const response = (error as Problem | null)?.response
  const status = response?.status, code = response?.data?.code
  // 写请求收到 401 时，传输层无法确认是否已提交，只能查回原编号。
  if (status === 401 && step === 'seal') return 'unknown'
  if (status === 401 || status === 403 || status === 404) return 'restricted'
  if (step === 'lookup') return 'unknown'
  if (status === 503 && step === 'seal') {
    if (code === 'SOURCE_APPROVAL_UNAVAILABLE') return 'unavailable'
    if (code === 'TECHNICAL_RETRY') return 'retry'
  }
  if (status === 409 && code === 'REQUEST_CONTENT_CONFLICT') return 'keyConflict'
  if (status === 412) return 'stale'
  if (status && [400, 409, 413, 422].includes(status))
    return typeof code === 'string' && Object.hasOwn(errors, code) ? errors[code]! : status === 409 ? 'conflict' : 'invalid'
  return step === 'seal' ? 'unknown' : step === 'reserve' ? 'reserveUnknown' : 'readFailed'
}

export function usePublicationFreeze(scope: Scope) {
  const permissions = usePermissionStore()
  const stamp = identityStamp()
  const active = ref(true)
  const canRead = computed(() => active.value && permissions.has('space:model:read'))
  const canReserve = computed(() => canRead.value && permissions.has('space:source:publish'))
  const canWrite = computed(() => canReserve.value && permissions.has('space:model:publish'))
  const versions = computed(() => scope.versions.filter(v => uuid(scope.siteId) && uuid(scope.model?.id) &&
    uuid(scope.model?.siteId) === uuid(scope.siteId) && uuid(v.siteId) === uuid(scope.siteId) &&
    uuid(v.modelId) === uuid(scope.model?.id) && uuid(v.id) && ['Draft', 'Ready'].includes(v.status || '')))
  const draft = reactive(blank()), decision = reactive(emptyDecision())
  const selected = computed(() => versions.value.find(v => uuid(v.id) === uuid(draft.versionId)))
  const preview = shallowRef<Preview>(), context = shallowRef<FreezeContext>(), identity = shallowRef<Reservation>()
  const pending = shallowRef<PendingSeal>(), result = shallowRef<SealResult>(), original = shallowRef<Original>()
  // 本次预留尚无原件。按版查回的编号仍可用于读取已有封存。
  const originalRef = computed(() => result.value ?? (context.value ? undefined : identity.value))
  const busy = ref<Step>(), message = ref(''), storageError = ref(false)
  const resolved = ref(false)
  const previewHidden = ref(false)
  let generation = 0, retryKey = '', sealedTarget = ''
  const eligible = computed(() => canWrite.value && !!context.value?.approvalBinding && preview.value?.designEligible &&
    preview.value.status === 'Ready' && preview.value.purpose === 'Production' && preview.value.blockingCount === 0 &&
    !pending.value && !storageError.value && !resolved.value && !result.value)

  // 所有改稿入口共用这一处失效。未决命令另存，改稿不能把它变成可重发的草稿。
  function invalidate(full: boolean) {
    generation++
    retryKey = ''
    busy.value = undefined
    message.value = ''
    result.value = undefined
    original.value = undefined
    sealedTarget = ''
    if (full) {
      resolved.value = false
      previewHidden.value = false
      preview.value = undefined
      identity.value = undefined
      context.value = undefined
      Object.assign(decision, emptyDecision())
    }
  }
  function reset() { invalidate(true); Object.assign(draft, blank()) }
  watch(draft, () => invalidate(true), { flush: 'sync' })
  watch(decision, () => invalidate(false), { flush: 'sync' })
  watch(() => [scope.siteId, scope.model?.id, scope.model?.siteId, scope.model?.currentPublishedVersionId,
    selected.value?.id, selected.value?.contentRevision, selected.value?.status, selected.value?.purpose],
  () => invalidate(true), { flush: 'sync' })
  watch(() => scope.siteId, reset, { flush: 'sync' })
  function changed() {
    if (stamp === identityStamp()) return
    active.value = false
    reset()
    pending.value = undefined
    try {
      const raw = sessionStorage.getItem(slot)
      if (raw && JSON.parse(raw)?.identityStamp === stamp) sessionStorage.removeItem(slot)
    } catch { storageError.value = true }
  }
  function current(seq: number) {
    changed()
    return canRead.value && generation === seq
  }
  function sameRecord(p: PendingSeal) {
    try {
      return pending.value === p && validPending(p) && p.identityStamp === stamp &&
        sessionStorage.getItem(slot) === JSON.stringify(p)
    } catch { storageError.value = true; return false }
  }
  function clear(p: PendingSeal) {
    if (!sameRecord(p)) { storageError.value = true; return false }
    try { sessionStorage.removeItem(slot); pending.value = undefined; return true }
    catch { storageError.value = true; return false }
  }
  async function run<T>(step: Step, send: () => Promise<T>, accept: (v: T) => boolean, record?: PendingSeal) {
    if (busy.value || !current(generation) || (record && !sameRecord(record))) return
    const seq = ++generation
    busy.value = step
    message.value = ''
    try {
      const data = await send()
      if (!current(seq)) return
      if (!accept(data)) message.value = record ? 'mismatch' : 'invalidReply'
    } catch (error) {
      const key = failure(error, step)
      const rolledBack = key === 'retry' || key === 'unavailable'
      if (!current(seq)) {
        // 改稿只作废展示。确定回滚可结束同一条未决命令，但不能将旧键交给新稿。
        if (step !== 'seal' || !rolledBack || !record || !canRead.value || !sameRecord(record)) return
        if (!clear(record)) return
        if (previewHidden.value && message.value === 'restricted') message.value = ''
        if (busy.value === 'lookup') {
          // 原编号已结清，作废针对它的在途查回。
          generation++
          busy.value = undefined
        }
        return
      }
      if (record && !sameRecord(record)) return
      if (step === 'lookup' && record && (error as Problem | null)?.response?.status === 404) {
        // 查无和受限不可区分。隐藏已读明细，仅保留本地改稿和原请求，不能据此重发。
        previewHidden.value = true
        identity.value = undefined
        message.value = key
        return
      }
      if (step === 'seal' && record && key !== 'unknown' && key !== 'keyConflict') {
        if (!clear(record)) return
        retryKey = rolledBack ? record.operationKey : ''
      }
      if (['restricted', 'conflict', 'frozen', 'stale', 'incomplete', 'tooLarge', 'unresolved'].includes(key)) invalidate(true)
      message.value = key
    } finally { if (current(seq)) busy.value = undefined }
  }
  function input(): PreviewInput {
    return { siteId: uuid(scope.siteId), modelId: uuid(scope.model?.id), versionId: uuid(selected.value?.id),
      expectedContentRevision: selected.value?.contentRevision ?? -1,
      expectedPublishedVersionId: scope.model && Object.hasOwn(scope.model, 'currentPublishedVersionId') &&
        scope.model.currentPublishedVersionId === null ? 'INITIAL' : uuid(scope.model?.currentPublishedVersionId),
      manifestKind: draft.manifestKind, targetDefinitionRef: { warehouseId: uuid(draft.warehouseId),
        targetId: uuid(draft.targetId), version: draft.version, digest: draft.digest,
        ...(draft.precheckId || draft.cutDigest ? { precheckId: uuid(draft.precheckId), cutDigest: draft.cutDigest } : {}) } }
  }
  async function load(more = false) {
    if (busy.value || pending.value) return
    const request = input(), old = more ? preview.value : undefined
    if (!more) invalidate(true)
    if (!validInput(request) || (more && !old?.nextCursor)) { message.value = 'invalid'; return }
    await run(more ? 'page' : 'preview', () => old ? api.page(old.previewId, draft.blockingOnly, old.nextCursor!) :
      api.preview(request, draft.blockingOnly), page => {
      if (!matchesPage(request, page, draft.blockingOnly, old) || page.status !== selected.value?.status || page.purpose !== selected.value?.purpose ||
        (old && (page.previewDigest !== old.previewDigest || page.previewId !== old.previewId ||
          page.totalItems !== old.totalItems || page.filteredItems !== old.filteredItems ||
          page.totalIssues !== old.totalIssues || page.blockingCount !== old.blockingCount ||
          page.modelRevision !== old.modelRevision || page.contentHash !== old.contentHash ||
          page.writeGateRevision !== old.writeGateRevision || page.designEligible !== old.designEligible))) {
        invalidate(true)
        return false
      }
      preview.value = old ? { ...old, items: [...old.items, ...page.items], nextCursor: page.nextCursor } : page
      return true
    })
  }
  async function reserve() {
    const p = preview.value
    if (!canReserve.value || !p?.productionEligible || pending.value || busy.value || context.value) return
    await run('reserve', () => api.reserve(p), c => {
      if (!matchesContext(p, c) || (identity.value && uuid(c.identity.publicationId) !== uuid(identity.value.publicationId))) return false
      context.value = c
      identity.value = c.identity
      return true
    })
  }
  async function readReservation() {
    const id = uuid(selected.value?.id)
    if (!id || busy.value || pending.value) return
    invalidate(true)
    await run('reservation', () => api.reservation(id), r => {
      if (!matchesIdentity(id, r)) return false
      identity.value = r
      return true
    })
  }
  function receive(p: PendingSeal, reply: SealResult) {
    if (!matchesResult(p, reply) || !clear(p)) return false
    // 查回确认的是原稿。保留用户另改的说明，已确认的预览不再允许发起新命令。
    if (busy.value === 'seal') invalidate(true)
    else resolved.value = true
    result.value = reply
    sealedTarget = p.expected.targetId
    return true
  }
  async function seal() {
    const p = preview.value, c = context.value
    if (busy.value || !eligible.value || !p || !c || !current(generation)) return
    const record = prepareSeal(stamp, p, c, { versionId: uuid(p.input.versionId), previewId: p.previewId,
      previewDigest: p.previewDigest, contextRef: c.contextRef, expectedContentRevision: c.expectedContentRevision,
      expectedWriteGateRevision: c.expectedWriteGateRevision, reason: decision.reason,
      sourceDecisionRef: { owner: 'SPACE-PUB-01', id: uuid(decision.decisionId), version: decision.decisionVersion,
        digest: decision.decisionDigest } }, retryKey || crypto.randomUUID())
    if (!record) { message.value = 'invalidDecision'; return }
    try {
      if (sessionStorage.getItem(slot) !== null) { storageError.value = true; return }
      sessionStorage.setItem(slot, JSON.stringify(record))
      pending.value = record
      if (!sameRecord(record)) { storageError.value = true; return }
    } catch { storageError.value = true; return }
    await run('seal', () => api.seal(record.body, record.operationKey), reply => receive(record, reply), record)
  }
  async function lookup() {
    const record = pending.value
    if (!record || busy.value) return
    await run('lookup', () => api.lookup(record), reply => receive(record, reply), record)
  }
  async function readOriginal() {
    const reference = originalRef.value
    if (!reference || busy.value || pending.value || identity.value?.abandoned) return
    original.value = undefined
    await run('original', () => api.original(uuid(reference.publicationId)), data => {
      if (!matchesOriginal(reference, data, sealedTarget)) return false
      original.value = data
      result.value = data.result
      return true
    })
  }
  function restore() {
    if (!current(generation)) return
    try {
      const raw = sessionStorage.getItem(slot)
      if (raw == null) return
      const record = JSON.parse(raw)
      if (record?.identityStamp && record.identityStamp !== stamp) { sessionStorage.removeItem(slot); return }
      if (!validPending(record) || record.identityStamp !== stamp) { storageError.value = true; return }
      pending.value = record
      void lookup()
    } catch { storageError.value = true }
  }
  watch([canRead, canReserve, canWrite], () => {
    reset()
    if (canRead.value) restore()
    else pending.value = undefined
  }, { flush: 'sync' })
  onMounted(() => {
    window.addEventListener('storage', changed)
    window.addEventListener(AUTH_EVENT, changed)
    restore()
  })
  onBeforeUnmount(() => {
    generation++
    pending.value = undefined
    window.removeEventListener('storage', changed)
    window.removeEventListener(AUTH_EVENT, changed)
  })
  const visiblePreview = computed(() => previewHidden.value ? undefined : preview.value)
  return { canRead, canReserve, canWrite, eligible, draft, decision, versions, preview: visiblePreview, context, identity, pending, result, original, originalRef,
    busy, message, storageError, load, reset, reserve, readReservation, seal, lookup, readOriginal }
}
