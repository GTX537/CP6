import { computed, onBeforeUnmount, onDeactivated, onActivated, onMounted, reactive, ref, shallowRef, watch } from 'vue'
import { AUTH_EVENT, identityStamp, SPACE_DELIVERY_PREFIX as prefix, clearOtherDeliveryIdentities } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import type { Original } from '@/api/space/publication'
import { deliveryApi as api, type Delivery, type Progress, type ResumeDecision } from '@/api/space/publicationDelivery'
import { advances, basisFor, manualMatch, matchesOperation, registerKey, resumeKey, sameBasis, validProgress, validRecord,
  type Basis, type DeliveryRecord } from './deliveryContract'
import { uuid } from './publicationContract'

export interface DeliveryScope { siteId: string, modelId?: string, original?: Original }
const scopeName = (b: Basis) => [b.siteId, b.modelId, b.publicationId, b.targetId, b.deliveryId].map(uuid).join(':')
const slot = (p: DeliveryRecord) => prefix + scopeName(p) + ':' + p.operationKind
const defaults = () => ({ contextRef: '', reason: '', adapterRef: 'wms-v1' })
type Reply = Delivery | ResumeDecision
type Failure = { response?: { status: number, data?: { code?: string, message?: string, retryable?: boolean } } }
const reasons: Record<string, string> = {
  SOURCE_DELIVERY_AUTHORIZATION_INVALID: 'expired', SOURCE_DELIVERY_PENDING: 'pending',
  REQUEST_CONTENT_CONFLICT: 'conflict', SOURCE_INTENT_CONFLICT: 'intent', RECOVERY_VERSION_STALE: 'stale',
  SOURCE_DELIVERY_REVISION_STALE: 'source', SOURCE_DELIVERY_PREDECESSOR_STALE: 'predecessor',
  SOURCE_DELIVERY_LEGACY_BUSY: 'legacy', SOURCE_DELIVERY_WRITER_BUSY: 'writer',
  SOURCE_DELIVERY_WAREHOUSE_BLOCKED: 'blocked', SPACE_PUBLICATION_STALE: 'source',
  SOURCE_DELIVERY_RESUME_INVALID: 'invalid', SOURCE_DELIVER_INVALID: 'invalid',
  SPACE_AUDIT_UNAVAILABLE: 'audit', TECHNICAL_RETRY: 'rolledBack',
}
export function deliveryReason(code?: string | null) {
  return code && Object.hasOwn(reasons, code) ? reasons[code]! : 'verify'
}

export function usePublicationDelivery(scope: DeliveryScope) {
  const permissions = usePermissionStore()
  const stamp = identityStamp()
  const selected = computed(() => basisFor(scope.siteId, scope.modelId ?? '', scope.original))
  const active = ref(true)
  let initialScope = !scope.siteId && !scope.modelId
  const read = computed(() => active.value && permissions.has('space:model:read'))
  const write = computed(() => read.value && permissions.has('space:source:publish') && permissions.has('space:model:publish'))
  const progress = shallowRef<Progress>()
  const current = computed(() => progress.value?.current)
  const pending = shallowRef<DeliveryRecord[]>([])
  const history = shallowRef<Reply[]>([])
  const restored = shallowRef<Basis>()
  const basis = computed(() => selected.value ?? restored.value ?? pending.value[0])
  const verified = ref(false)
  // 查无仅对本轮原查后核实的进度有效，不能把它持久化为已回滚。
  const missing = shallowRef<DeliveryRecord[]>([])
  const forCurrent = (p: DeliveryRecord) => !!basis.value && sameBasis(p, basis.value)
  const hasPending = computed(() => pending.value.some(forCurrent))
  const draft = reactive(defaults())
  const manual = reactive({ operationKey: '', resume: false })
  const warning = ref(''), storageError = ref(false), busy = ref(false), restricted = ref(false)
  const visible = computed(() => verified.value && !restricted.value)
  const ready = computed(() => write.value && !busy.value && !storageError.value && visible.value && !!basis.value &&
    !hasPending.value && !!progress.value)
  const canRegister = computed(() => ready.value && progress.value?.canRegister)
  const canResume = computed(() => ready.value && progress.value?.allowedSteps.includes('QUERY_ORIGINAL'))
  let seq = 0
  function live(n: number) { return n === seq && read.value && stamp === identityStamp() }
  function invalidate() {
    seq++
    busy.value = false
    progress.value = undefined
    restored.value = undefined
    verified.value = false
    missing.value = []
    history.value = []
    pending.value = []
    warning.value = ''
    restricted.value = false
    storageError.value = false
    Object.assign(draft, defaults())
    manual.operationKey = ''
    manual.resume = false
  }
  function changed() {
    if (stamp === identityStamp()) return
    active.value = false
    invalidate()
    try { clearOtherDeliveryIdentities() } catch { storageError.value = true }
  }
  function hide(status: number) {
    verified.value = false
    missing.value = []
    progress.value = undefined
    history.value = []
    restricted.value = true
    warning.value = status === 401 ? 'signIn' : 'restricted'
  }
  function sameRecord(p: DeliveryRecord) {
    try {
      return validRecord(p) && stamp === p.identityStamp && sessionStorage.getItem(slot(p)) === JSON.stringify(p)
    } catch { storageError.value = true; return false }
  }
  function records() {
    const found: DeliveryRecord[] = []
    const scopePrefix = prefix + uuid(scope.siteId) + ':' + uuid(scope.modelId) + ':'
    if (!initialScope && (!uuid(scope.siteId) || !uuid(scope.modelId))) return found
    try {
      for (const name of Object.keys(sessionStorage)) {
        if (!name.startsWith(initialScope ? prefix : scopePrefix) ||
          selected.value && !name.startsWith(prefix + scopeName(selected.value) + ':')) continue
        const p = JSON.parse(sessionStorage.getItem(name) ?? 'null') as DeliveryRecord
        if (!validRecord(p) || slot(p) !== name || p.identityStamp !== stamp || selected.value && !sameBasis(p, selected.value)) {
          storageError.value = true
          continue
        }
        found.push(p)
      }
    } catch { storageError.value = true }
    return found
  }
  function save(p: DeliveryRecord, prior?: DeliveryRecord) {
    try {
      if (!validRecord(p) || (prior ? !sameRecord(prior) : sessionStorage.getItem(slot(p)) != null)) return false
      sessionStorage.setItem(slot(p), JSON.stringify(p))
      if (!sameRecord(p)) return false
      pending.value = records()
      return true
    } catch { storageError.value = true; return false }
  }
  function clear(p: DeliveryRecord) {
    if (!sameRecord(p)) return false
    try {
      sessionStorage.removeItem(slot(p))
      pending.value = pending.value.filter(v => slot(v) !== slot(p))
      return true
    } catch { storageError.value = true; return false }
  }
  async function exclusive(b: Basis, n: number, run: () => Promise<void>) {
    if (!navigator.locks?.request) { warning.value = 'lockUnavailable'; return }
    try {
      await navigator.locks.request(prefix + scopeName(b), { ifAvailable: true }, async lock => {
        if (!live(n)) return
        if (!lock) { warning.value = 'locked'; return }
        await run()
      })
    } catch { if (live(n)) warning.value = 'lockUnavailable' }
  }
  function failure(e: unknown, sending = false) {
    const response = (e as Failure)?.response
    if (response && [401, 403, 404].includes(response.status)) { hide(response.status); return }
    const code = response?.data?.code ?? response?.data?.message
    warning.value = code && Object.hasOwn(reasons, code) ? deliveryReason(code) : sending ? 'unknown' : 'verify'
  }
  async function refresh(b: Basis, n: number) {
    verified.value = false
    missing.value = []
    try {
      const view = await api.progress(uuid(b.deliveryId))
      if (!live(n)) return false
      if (!validProgress(b, view, scope.original) || !advances(current.value, view.current) ||
        history.value.some(r => !view.current || uuid(view.current.attemptId) === uuid(r.attemptId) &&
          BigInt(view.current.attemptRevision) < BigInt(r.attemptRevision))) {
        warning.value = 'mismatch'
        return false
      }
      restricted.value = false
      progress.value = view
      verified.value = true
      return true
    } catch (e) {
      if (live(n)) failure(e)
      return false
    }
  }
  function remember(reply: Reply) {
    history.value = [reply, ...history.value.filter(r => r.operationKind !== reply.operationKind)]
  }
  function allowed(p: DeliveryRecord) {
    const head = current.value
    return p.operationKind === 'SOURCE_DELIVER' ? progress.value?.canRegister :
      progress.value?.allowedSteps.includes('QUERY_ORIGINAL') && head && uuid(head.attemptId) === uuid(p.body.attemptId) &&
      head.attemptRevision === p.body.expectedAttemptRevision && head.intentDigest === p.intentDigest
  }
  async function lookup(p: DeliveryRecord, n: number, locked: boolean) {
    try {
      const result = await api.lookup(p)
      const match = await matchesOperation(p, result, scope.original)
      if (!live(n) || !sameRecord(p)) return
      if (!match) { warning.value = 'mismatch'; return }
      remember(result)
      const finish = async () => { if (!clear(p)) storageError.value = true }
      if (locked) await finish()
      else await exclusive(p, n, finish)
    } catch (e) {
      if (!live(n) || !sameRecord(p)) return
      const status = (e as Failure)?.response?.status
      if (status === 404) return 'absent'
      failure(e, true)
      if (status === 401 || status === 403) return 'denied'
    }
  }
  async function recover(b: Basis, n: number, locked?: DeliveryRecord) {
    verified.value = false
    missing.value = []
    const absent: DeliveryRecord[] = []
    // 自动刷新可核对整个交付。锁内的失答、重试和结束只查被选中的这一笔。
    const targets = pending.value.filter(v => sameBasis(v, b) && (!locked ||
      v.operationKind === locked.operationKind && v.operationKey === locked.operationKey))
    for (const p of targets) {
      if (!live(n) || !sameRecord(p)) return
      const result = await lookup(p, n, !!locked)
      if (result === 'denied') return
      if (result === 'absent') absent.push(p)
    }
    if (!live(n) || !await refresh(b, n) || !live(n)) return
    // 原查失败或进度在途时存档也可能已被替换，不可用新进度展示旧编号。
    if (pending.value.some(p => sameBasis(p, b) && !sameRecord(p))) {
      verified.value = false
      warning.value = 'verify'
      return
    }
    for (const p of absent) {
      // 进度头的编号属于登记，续办有独立的原号和所选修订，不能跨操作域比较。
      if (p.operationKind === 'SOURCE_DELIVER' && current.value?.operationKey === p.operationKey) {
        warning.value = 'appeared'
      } else if (p.status === 'UNKNOWN') {
        missing.value = [...missing.value, p]
        if (!allowed(p)) warning.value = 'stale'
      }
    }
  }
  async function reload(chosen?: DeliveryRecord) {
    if (busy.value || !read.value || identityStamp() !== stamp) return
    const n = ++seq
    warning.value = ''
    storageError.value = false
    pending.value = records()
    const b = chosen ?? basis.value
    if (!b) return
    if (!selected.value) {
      if (restored.value && !sameBasis(restored.value, b)) {
        progress.value = undefined
        history.value = []
        Object.assign(draft, defaults())
        manual.operationKey = ''
        manual.resume = false
      }
      // 结束后只保留交付定位，新草稿不继承已清理的编号、正文或续办意图。
      const { siteId, modelId, versionId, publicationId, targetId, deliveryId, publicationDigest, rawSha } = b
      restored.value = { siteId, modelId, versionId, publicationId, targetId, deliveryId, publicationDigest, rawSha }
    }
    busy.value = true
    try { await recover(b, n) }
    finally { if (live(n)) busy.value = false }
  }

  async function manualLookup() {
    const b = basis.value
    if (busy.value || !b || !manual.operationKey.trim()) return
    const { operationKey, resume } = manual
    const n = ++seq
    busy.value = true
    warning.value = ''
    try {
      const r = await api.lookup({ operationKind: resume ? 'SOURCE_DELIVERY_RESUME' : 'SOURCE_DELIVER',
        targetKey: resume ? resumeKey(b) : registerKey(b), operationKey })
      if (!live(n)) return
      if (!manualMatch(b, operationKey, resume, r, scope.original)) { warning.value = 'mismatch'; return }
      remember(r)
      await refresh(b, n)
    } catch (e) { if (live(n)) failure(e) }
    finally { if (live(n)) busy.value = false }
  }
  function registerOriginal() {
    if (!current.value || busy.value) return
    manual.resume = false
    manual.operationKey = current.value.operationKey
    void manualLookup()
  }
  function prepare(b: Basis, resume: boolean): DeliveryRecord | undefined {
    const context = { contextRef: draft.contextRef, reason: draft.reason }
    const common = { ...b, identityStamp: stamp, operationKey: crypto.randomUUID(), status: 'UNKNOWN' as const }
    if (!resume) return { ...common, operationKind: 'SOURCE_DELIVER', targetKey: registerKey(b),
      body: { targetId: b.targetId, expectedPublicationDigest: b.publicationDigest, ...context, adapterRef: draft.adapterRef } }
    const r = current.value
    if (r) return { ...common, operationKind: 'SOURCE_DELIVERY_RESUME', targetKey: resumeKey(b), intentDigest: r.intentDigest,
      body: { attemptId: uuid(r.attemptId), expectedAttemptRevision: r.attemptRevision, step: 'QUERY_ORIGINAL', ...context } }
  }
  async function send(resume: boolean, retry?: DeliveryRecord) {
    const b = retry ?? basis.value
    if (!b || busy.value || !write.value || storageError.value || !visible.value) return
    if (retry ? !forCurrent(retry) || !sameRecord(retry) || !allowed(retry) ||
      retry.status === 'UNKNOWN' && !missing.value.includes(retry) : !(resume ? canResume.value : canRegister.value)) return
    const n = ++seq
    busy.value = true
    warning.value = ''
    const before = current.value
    await exclusive(b, n, async () => {
      if (retry?.status === 'UNKNOWN') {
        await recover(retry, n, retry)
        if (!missing.value.includes(retry) || !sameRecord(retry)) return
      } else if (!await refresh(b, n)) return
      if (!live(n) || !write.value || !visible.value) return
      const head = current.value
      const permitted = retry ? allowed(retry) : resume ? progress.value?.allowedSteps.includes('QUERY_ORIGINAL') : progress.value?.canRegister
      if (!permitted || (before && (!head || uuid(head.attemptId) !== uuid(before.attemptId) ||
        head.attemptRevision !== before.attemptRevision)) || !before && head) { warning.value = 'stale'; return }
      const stored = records()
      if (storageError.value || stored.some(p => sameBasis(p, b) && (!retry || slot(p) !== slot(retry)))) {
        pending.value = stored
        warning.value = 'pending'
        return
      }
      const p = retry ? { ...retry, status: 'UNKNOWN' as const } : prepare(b, resume)
      if (!p || !validRecord(p)) { warning.value = 'invalid'; return }
      if (!save(p, retry) || !sameRecord(p)) { storageError.value = true; return }
      missing.value = []
      try {
        const reply = p.operationKind === 'SOURCE_DELIVER'
          ? await api.register(p.publicationId, p.body, p.operationKey) : await api.resume(p.deliveryId, p.body, p.operationKey)
        const match = await matchesOperation(p, reply, scope.original)
        if (!live(n) || !sameRecord(p)) return
        if (!match) { warning.value = 'mismatch'; return }
        remember(reply)
        if (!clear(p)) storageError.value = true
        await refresh(b, n)
      } catch (e) {
        if (!live(n) || !sameRecord(p)) return
        failure(e, true)
        const response = (e as Failure)?.response
        const code = response?.data?.code ?? response?.data?.message
        if (restricted.value || code === 'REQUEST_CONTENT_CONFLICT') return
        // 一次重试被拒绝或回滚，无法证明此前失答的原请求也已回滚。
        if (retry?.status !== 'UNKNOWN' && response?.status === 503 &&
          (code === 'TECHNICAL_RETRY' || code === 'SPACE_AUDIT_UNAVAILABLE')) {
          if (!save({ ...p, status: 'ROLLED_BACK' }, p)) storageError.value = true
        } else if (retry?.status !== 'UNKNOWN' && response && [400, 409, 412, 422].includes(response.status) &&
          code && Object.hasOwn(reasons, code)) {
          if (!clear(p)) storageError.value = true
          await refresh(b, n)
        } else {
          warning.value = ''
          await recover(b, n, p)
        }
      }
    })
    if (live(n)) busy.value = false
  }

  async function end(p: DeliveryRecord, confirmEnd?: () => boolean) {
    if (busy.value || !visible.value || storageError.value || !forCurrent(p) || !sameRecord(p)) return
    if (p.status === 'UNKNOWN' && !missing.value.includes(p)) return
    const n = ++seq
    busy.value = true
    warning.value = ''
    await exclusive(p, n, async () => {
      if (p.status === 'UNKNOWN') {
        await recover(p, n, p)
        if (!live(n) || !visible.value || !missing.value.includes(p) || !sameRecord(p) || !confirmEnd?.()) return
        if (!live(n) || !sameRecord(p)) return
      }
      if (!clear(p)) { storageError.value = true; return }
      missing.value = missing.value.filter(v => v !== p)
      if (p.status === 'UNKNOWN') {
        Object.assign(draft, defaults())
        warning.value = 'ended'
      } else Object.assign(draft, { reason: p.body.reason, contextRef: p.body.contextRef,
        adapterRef: p.operationKind === 'SOURCE_DELIVER' ? p.body.adapterRef : 'wms-v1' })
    })
    if (live(n)) busy.value = false
  }
  function restore() {
    invalidate()
    if (scope.siteId || scope.modelId) initialScope = false
    if (!read.value || stamp !== identityStamp()) return
    try { clearOtherDeliveryIdentities(stamp) } catch { storageError.value = true }
    // 切换范围时 Vue 会逐个更新站点、模型和原件。同步作废旧请求，等本轮属性全部到齐才恢复。
    const n = seq
    queueMicrotask(() => { if (live(n)) void reload() })
  }
  watch([() => scope.siteId, () => scope.modelId, () => scope.original, read, write], restore, { flush: 'sync' })
  watch(manual, () => { if (busy.value) { seq++; busy.value = false } }, { flush: 'sync' })
  onMounted(() => {
    window.addEventListener(AUTH_EVENT, changed)
    window.addEventListener('storage', changed)
    restore()
  })
  onBeforeUnmount(() => {
    active.value = false
    invalidate()
    window.removeEventListener(AUTH_EVENT, changed)
    window.removeEventListener('storage', changed)
  })
  onDeactivated(() => { active.value = false; invalidate() })
  onActivated(() => { if (stamp === identityStamp()) active.value = true })
  return { read, write, basis, progress, current, pending, history, busy, warning, storageError, restricted, draft, manual,
    visible, forCurrent, hasPending, missing, allowed, canRegister, canResume, reload, send, end, manualLookup, registerOriginal }
}
