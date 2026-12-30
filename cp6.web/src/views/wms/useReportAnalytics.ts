import { computed, onBeforeMount, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { analyticsApi } from '@/api/wms/reportAnalytics'
import {
  requestEqual, sha256, unpack, uuid, validContext, validExport, validInput, validPage, validPending, validRegistration, validScope,
  type AnalyticsRequest, type AnalyticsScope, type ExportReceipt, type Mode, type Pending, type ReportPage, type UseContext,
} from '@/types/wms/reportAnalytics'
import { analyticsMessages } from './reportAnalyticsMessages'

const legacyKey = 'cp6.wms.analytics.v1.pending'
const lastKey = 'cp6.wms.analytics.v1.last'
const normalize = (id: string) => id.trim().toLowerCase()
type DraftState = 'edit' | 'rejected'
type Recovery = 'check' | 'registered' | 'resume' | 'retry' | DraftState
type Companion = { operation: Pending; state: DraftState | 'check' }
class ArchiveError extends Error {}
function browserStamp() {
  try { return identityStamp() }
  catch (error) {
    if (error instanceof DOMException) return ''
    throw error
  }
}
const ownerKey = (scope: AnalyticsScope) =>
  'cp6.wms.analytics.v2:' + normalize(scope.tenantId) + ':' + normalize(scope.actorId)
type Action = 'submit' | 'check' | 'resume' | 'resolve'
type Failure = { response?: { status: number; data?: unknown; headers?: Record<string,string> } }

function noStore(response: Failure['response']) {
  return response?.headers?.['cache-control']?.split(',').some(v => v.trim().toLowerCase() === 'no-store')
}

function failureCode(status: number | undefined, data: unknown) {
  if (!data || typeof data !== 'object' || !Object.hasOwn(data,'code') || !Object.hasOwn(data,'message')) return ''
  const error = data as { code: unknown; message: unknown }
  return status && error.code === status && typeof error.message === 'string' ? error.message : ''
}

async function downloadError(error: unknown) {
  const response = (error as Failure)?.response
  const blob = response?.data
  if (!response || !(blob instanceof Blob) || !/^application\/json(?:;|$)/i.test(blob.type)) return response
  try {
    const text = typeof blob.text === 'function' ? await blob.text() : await new Promise<string>((resolve,reject) => {
      const reader = new FileReader()
      reader.onload = () => resolve(String(reader.result))
      reader.onerror = reject
      reader.readAsText(blob)
    })
    return { ...response, data:JSON.parse(text) as unknown }
  } catch { return response }
}

export function useReportAnalytics() {
  const { t } = useI18n({ useScope: 'local', messages: analyticsMessages, fallbackLocale: 'zh-CN' })
  const permissions = usePermissionStore()
  const allowed = computed(() => permissions.loaded && ['wms-report-center:query','wms-stock:query',
    'wms-report-center:analytics.aggregate','wms-report-center:analytics.evidence'].every(k => permissions.has(k)))
  const historical = computed(() => permissions.has('wms-report-center:analytics.history'))
  const canExport = computed(() => permissions.has('wms-report-center:export'))
  const definition = ref<AnalyticsRequest['definition']>('STOCK_POSITION/1')
  const poolText = ref(''), mode = ref<Mode>('CURRENT'), when = ref(''), previous = ref(''), cut = ref('')
  const lookup = ref(''), busy = ref(false), notice = ref(''), recovery = ref<Recovery>('check')
  const pending = shallowRef<Pending | null>(null), context = shallowRef<UseContext | null>(null)
  // 只有已核实可编辑的另一类操作可以暂存。任一结果未明时仍先查回。
  let other: Companion | null = null
  const waiting = shallowRef<Pending[]>([])
  const ready = ref(false), unreadable = ref(false)
  let owner: AnalyticsScope | null = null, saved: string | null = null
  let loading = 0
  const page = shallowRef<ReportPage | null>(null), file = shallowRef<ExportReceipt | null>(null)
  const cursors = ref<Array<string | undefined>>([undefined])
  let generation = 0, stamp = browserStamp()
  const pools = computed(() => poolText.value.split(/[\s,，]+/).map(normalize).filter(Boolean).sort())
  const registered = computed(() => recovery.value === 'registered' || recovery.value === 'resume')
  const mayRecover = computed(() => !!pending.value && canRead(pending.value))
  const editable = computed(() => ready.value && (!pending.value ||
    (recovery.value === 'edit' || recovery.value === 'rejected') && mayRecover.value))
  const canDefer = computed(() => !!pending.value && (unreadable.value || !mayRecover.value))
  const canResolve = computed(() => !registered.value && !editable.value)
  function reason(code?: string | null) {
    return !code ? '' : Object.hasOwn(analyticsMessages['zh-CN'], code) ? t(code) : '来源证据不足（' + code + '）'
  }
  function invalidate() {
    generation++
    busy.value = false
    page.value = null
    file.value = null
    notice.value = ''
    cursors.value = [undefined]
  }
  function resetOwner() {
    loading++
    owner = null
    ready.value = false
    saved = null
    pending.value = null
    waiting.value = []
    other = null
    unreadable.value = false
    recovery.value = 'check'
    definition.value = 'STOCK_POSITION/1'
    poolText.value = cut.value = previous.value = when.value = lookup.value = ''
    context.value = null
    invalidate()
  }
  function identity() {
    const next = browserStamp()
    if (stamp === next) return
    resetOwner()
    stamp = next
    if (!stamp) notice.value = t('REPORT_STORAGE_UNAVAILABLE')
    else if (allowed.value && JSON.parse(stamp)[1] === '1') void restore()
  }
  watch([allowed, historical, canExport], () => {
    resetOwner()
    if (allowed.value) void restore()
  }, { flush: 'sync' })
  watch(lookup,invalidate,{flush:'sync'})

  // 输入期间可以反复改回原值。换号只在实际提交时比较相同资源的完整条件。
  watch([poolText,cut], () => {
    if (!validContext(context.value,normalize(cut.value),pools.value)) context.value = null
    invalidate()
  }, {flush:'sync'})
  watch([definition,mode,when,previous],invalidate,{flush:'sync'})

  // 活动编号、另一份草稿和待查列表一次写入。清空后只留随机版本，识别另一页已办完的情形。
  function save(operation: Pending | null, state: Recovery, companion: Companion | null, list: Pending[]) {
    if (!owner || stamp !== browserStamp()) throw new ArchiveError()
    const record = JSON.stringify({ version:crypto.randomUUID(), operation, state, other:companion,
      waiting:list, sent:!!operation, epoch:JSON.parse(stamp)[0] })
    try {
      localStorage.setItem(ownerKey(owner),record)
    } catch {
      if (other?.operation === pending.value) other = null
      notice.value = t('REPORT_STORAGE_UNAVAILABLE')
      throw new ArchiveError()
    }
    const previousOperation = pending.value
    saved = record
    pending.value = operation
    recovery.value = state
    other = companion
    waiting.value = list
    if (operation !== previousOperation || state === 'resume') unreadable.value = false
  }
  function writeRecord(operation: Pending, state: Recovery) {
    save(operation,state,other,waiting.value)
  }
  function clearRecord(list = waiting.value) {
    save(other?.operation ?? null,other?.state ?? 'check',null,list)
  }
  function synchronized() {
    if (!owner || stamp !== browserStamp()) return false
    try {
      if (localStorage.getItem(ownerKey(owner)) === saved && !legacy()) return true
      refreshArchive()
    } catch {
      invalidate()
      notice.value = t('REPORT_STORAGE_UNAVAILABLE')
    }
    return false
  }
  function begin() {
    const current = ++generation
    const original = stamp
    busy.value = true
    notice.value = ''
    return () => current === generation && original === browserStamp() && allowed.value && synchronized()
  }
  // 只有拿到同一租户、同一用户的锁，且目标、权限版本和存档仍相同，才进入发送路径。
  async function locked(work: () => Promise<void> | void, target?: { id?: string; digest?: string }) {
    if (stamp !== browserStamp()) { identity(); return }
    if (!ready.value || !owner || busy.value || !allowed.value) return
    const scope = owner, original = stamp, sequence = generation
    const same = () => original === browserStamp() && scope === owner && allowed.value
    const current = () => {
      if (!same()) return false
      if (sequence === generation) return synchronized()
      if (!busy.value) notice.value = t('REPORT_CHANGED')
      return false
    }
    busy.value = true
    let entered = false
    try {
      if (!navigator.locks?.request) { notice.value = t('REPORT_LOCK_UNAVAILABLE'); return }
      await navigator.locks.request(ownerKey(scope),{ mode:'exclusive',ifAvailable:true },async lock => {
        if (!current()) return
        if (!lock) { notice.value = t('REPORT_LOCK_UNAVAILABLE'); return }
        entered = true
        if (target) {
          const latest = await analyticsApi.scope(target.id)
          if (!current()) return
          if (!validScope(latest,target.id)) { notice.value = t('REPORT_LOOKUP_FAILED'); return }
          if (ownerKey(latest) !== ownerKey(scope) || latest.revision !== scope.revision ||
              target.digest && target.digest !== latest.digest) {
            resetOwner()
            await restore(false)
            if (stamp === original && ready.value) notice.value = t('REPORT_CHANGED')
            return
          }
        }
        busy.value = false
        await work()
      })
    } catch (error) {
      if (error instanceof ArchiveError) return
      if (same() && sequence === generation) notice.value = t(entered ? 'REPORT_LOOKUP_FAILED' : 'REPORT_LOCK_UNAVAILABLE')
    } finally {
      if (same() && sequence === generation) busy.value = false
    }
  }
  function failure(error: unknown, action?: Action) {
    if (error instanceof ArchiveError) return
    const response = (error as Failure)?.response
    const code = noStore(response) ? failureCode(response?.status,response?.data) : ''
    if (pending.value && (action === 'check' || action === 'resolve') &&
        response?.status === 404 && code === 'REPORT_NOT_FOUND') unreadable.value = true
    if (response?.status === 403 || response?.status === 404 || response?.status === 401) {
      page.value = null
      context.value = null
      file.value = null
      sessionStorage.removeItem(lastKey)
    }
    if (action && pending.value && !registered.value) {
      if (action === 'submit' && response?.status === 503 && code === 'TECHNICAL_RETRY')
        writeRecord(pending.value,'retry')
      else if (action === 'submit' && response?.status === 503 && code === 'REPORT_REGISTERED_RETRY')
        writeRecord(pending.value,'registered')
      else if (action === 'resolve' && response?.status === 409 && code === 'REPORT_INPUT_CONFLICT')
        clearRecord()
    }
    if (!code && (action === 'check' || action === 'resolve' || !action))
      notice.value = t('REPORT_LOOKUP_FAILED') + (pending.value ? t('REPORT_OUTCOME_UNKNOWN') : '')
    else if (code === 'TECHNICAL_RETRY' && action !== 'submit')
      notice.value = t(registered.value ? 'REPORT_REGISTERED_RETRY' : 'REPORT_OUTCOME_UNKNOWN')
    else notice.value = code && Object.hasOwn(analyticsMessages['zh-CN'], code) &&
      (code !== 'REPORT_EXPORT_EXPIRED' || response?.status === 409) ? reason(code)
      : pending.value ? t('REPORT_OUTCOME_UNKNOWN') : t('REPORT_UNREADABLE')
  }

  async function selectContext() {
    if (!editable.value || !allowed.value || !uuid(normalize(cut.value)) || !uuid(pools.value[0])) return
    invalidate()
    context.value = null
    const current = begin()
    try {
      const data = await unpack(await analyticsApi.context(normalize(cut.value), pools.value[0]!))
      if (!current()) return
      if (!validContext(data, normalize(cut.value), pools.value)) throw new Error()
      context.value = data
      invalidate()
    } catch (error) { if (current()) failure(error) }
    finally { if (current()) busy.value = false }
  }

  function acceptReport(data: ReportPage) {
    page.value = data
    try { sessionStorage.setItem(lastKey, JSON.stringify({ stamp, id: data.operationId })) }
    catch { notice.value = t('REPORT_STORAGE_UNAVAILABLE') }
  }

  function fillDraft(op: Pending) {
    if (op.resource === 'reports') {
      const body = op.body
      definition.value = body.definition
      mode.value = body.mode
      poolText.value = body.poolIds.join(', ')
      cut.value = body.context?.cutId ?? ''
      previous.value = body.originalOperationId ?? ''
      when.value = body.asOf ? new Date(body.asOf).toISOString().slice(0,-1) : ''
      context.value = body.context
    }
  }
  function restoreDraft(op: Pending, state: DraftState = 'edit', cause?: string) {
    writeRecord(op,state)
    fillDraft(op)
    notice.value = t(state === 'rejected' ? 'REJECTED' : cause ? 'REJECTED_BEFORE_REGISTRATION' : 'NOT_REGISTERED') + reason(cause)
  }

  function applyDecision(data: unknown, op: Pending, resolving = false) {
    if (!validRegistration(data,op)) return false
    unreadable.value = false
    if (data.state === 'REJECTED') restoreDraft(op,'rejected',data.reason)
    else if (!resolving) return false
    else if (data.state === 'REGISTERED') {
      writeRecord(op,'registered')
      notice.value = t('REGISTERED')
    } else if (data.state === 'RETIRED') {
      clearRecord()
      notice.value = t('REPORT_NUMBER_RETIRED')
    } else restoreDraft(op,'edit',data.reason)
    return true
  }

  async function process(operation: Pending, action: Action) {
    if (stamp !== browserStamp()) { identity(); return }
    if (busy.value || !validPending(operation) || !canRead(operation)) return
    const active = begin()
    const current = () => active() && pending.value === operation
    try {
      if (action === 'resolve') {
        const data = await unpack(await analyticsApi.resolve(operation.resource,operation.id,operation.body))
        if (!current()) return
        if (!applyDecision(data,operation,true)) throw new Error()
        return
      }
      if (action !== 'check' || recovery.value === 'rejected')
        writeRecord(operation,action === 'submit' ? 'check' : 'registered')
      const response = action === 'submit' ? await analyticsApi.submit(operation.resource,operation.id,operation.body)
        : action === 'resume' ? await analyticsApi.resume(operation.resource,operation.id)
        : await analyticsApi.read(operation.resource,operation.id)
      if (!current()) return
      if ((response as {code?: number})?.code === 202 && (response as {message?: string}).message === 'REPORT_BUILDING') {
        writeRecord(operation,'resume')
        notice.value = t('REPORT_BUILDING')
        return
      }
      const data = await unpack(response)
      if (!current()) return
      if (operation.resource === 'reports') {
        if (applyDecision(data,operation)) return
        if (!validPage(data,operation.id,operation.body)) throw new Error()
        acceptReport(data)
        cursors.value = [undefined]
        file.value = null
      } else {
        if (!validExport(data,operation)) throw new Error()
        if (page.value && normalize(page.value.operationId) !== normalize(data.reportId)) page.value = null
        file.value = data
      }
      clearRecord()
    } catch (error) { if (current()) failure(error,action) }
    finally { if (active()) busy.value = false }
  }

  function draft(): AnalyticsRequest {
    const selected = when.value ? new Date(when.value + 'Z') : null
    const report = pending.value?.resource === 'reports' ? pending.value : other?.operation
    const originalTime = report?.resource === 'reports' ? report.body.asOf : null
    // 控件只显示到毫秒。没有实际改动时保留原件中的微秒和偏移量。
    const asOf = selected && Number.isFinite(selected.getTime())
      ? originalTime && Date.parse(originalTime) === selected.getTime() ? originalTime : selected.toISOString()
      : null
    return {
      definition: definition.value, mode: mode.value, poolIds: pools.value,
      asOf: mode.value === 'CURRENT' ? null : asOf,
      originalOperationId: mode.value === 'ORIGINAL_KNOWN' ? normalize(previous.value) : null, context: context.value,
    }
  }
  function selectOperation(resource: Pending['resource']) {
    const op = pending.value
    if (!op || op.resource === resource) return op
    const state = recovery.value
    if (state !== 'edit' && state !== 'rejected') throw new Error('REPORT_OUTCOME_UNKNOWN')
    const next = other
    if (next) save(next.operation,next.state,{operation:op,state},waiting.value)
    else other = {operation:op,state}
    return next?.operation ?? null
  }

  // 对明确拒绝的原件只读复核。未登记号在同一登记锁下再核并结束，防止迟到请求生效。
  async function replaceable(op: Pending) {
    const rejected = recovery.value === 'rejected'
    const active = begin()
    const current = () => active() && pending.value === op
    try {
      writeRecord(op,rejected ? 'registered' : 'check')
      const data = await unpack(await (rejected ? analyticsApi.resolve : analyticsApi.retire)(op.resource,op.id,op.body))
      if (!current()) return false
      if (!validRegistration(data,op)) throw new Error()
      if (data.state === (rejected ? 'REJECTED' : 'RETIRED')) return true
      if (data.state !== 'REGISTERED' && data.state !== 'REJECTED') throw new Error()
      applyDecision(data,op,true)
    } catch (error) { if (current()) failure(error) }
    finally { if (active()) busy.value = false }
    return false
  }
  function create() {
    if (!editable.value || busy.value) return
    const input = draft()
    if (!validInput(input) || cut.value.trim() && !context.value) { notice.value = t('REPORT_QUERY_INVALID'); return }
    if (input.asOf && Date.parse(input.asOf) > Date.now()) { notice.value = t('REPORT_TIME_OUTSIDE_CUT'); return }
    return locked(createLocked,{ id:input.originalOperationId ?? undefined })
  }
  async function createLocked() {
    if (stamp !== browserStamp()) { identity(); return }
    if (!editable.value || busy.value) return
    const body = draft()
    if (body.mode !== 'CURRENT' && !historical.value) return
    if (waiting.value.some(op => op.resource === 'reports' && requestEqual(body,op.body))) {
      notice.value = t('REPORT_PENDING_MATCH')
      return
    }
    const op = selectOperation('reports')
    if (op?.resource === 'reports' && (recovery.value === 'check' || requestEqual(body,op.body))) return recoverLocked()
    if (op && !await replaceable(op)) return
    invalidate()
    await process({ resource:'reports', id:crypto.randomUUID(), body },'submit')
  }
  function recover() { return locked(recoverLocked) }
  async function recoverLocked() {
    const op = pending.value
    if (!op || busy.value || !mayRecover.value) return
    const state = recovery.value
    return process(op, state === 'retry' || state === 'edit' ? 'submit' : state === 'resume' ? 'resume' : 'check')
  }
  async function resolveRegistration() {
    return locked(async () => {
      if (pending.value && canResolve.value && mayRecover.value) await process(pending.value,'resolve')
    })
  }
  async function open(id = normalize(lookup.value), index = 0) {
    if (!ready.value || !allowed.value || !uuid(id) || index < 0 || busy.value) return
    const original = index ? page.value ?? undefined : undefined
    const cursor = cursors.value[index]
    if (index && (!original || !cursor)) return
    if (!index) invalidate()
    const current = begin()
    try {
      const data = await unpack(await analyticsApi.read('reports',id,cursor))
      if (!current()) return
      const op = pending.value
      const deferred = !index && waiting.value.find(item => item.resource === 'reports' && normalize(item.id) === normalize(id))
      const expected = op?.resource === 'reports' && normalize(op.id) === normalize(id) ? op.body :
        deferred && deferred.resource === 'reports' ? deferred.body : original?.request
      if (deferred && validRegistration(data,deferred) && data.state === 'REJECTED') {
        save(op,recovery.value,other,waiting.value.filter(item => item !== deferred))
        notice.value = t('REJECTED') + reason(data.reason)
        return
      }
      if (!index && op?.resource === 'reports' && normalize(op.id) === normalize(id) && applyDecision(data,op)) return
      if (!index && !op && !deferred && data && typeof data === 'object' && 'body' in data && validInput(data.body) &&
          (data.body.mode === 'CURRENT' || historical.value) &&
          applyDecision(data,{resource:'reports',id:normalize(id),body:data.body})) return
      if (!validPage(data,id,expected,original,index*100)) throw new Error()
      const exporting = op?.resource === 'exports' ? op : other?.operation
      if (exporting?.resource === 'exports' && normalize(exporting.body.reportId) === normalize(id) &&
          (data.digest !== exporting.digest || data.totalRows !== exporting.count)) throw new Error()
      if (deferred) save(op,recovery.value,other,waiting.value.filter(item => item !== deferred))
      else if (!index && op?.resource === 'reports' && normalize(op.id) === normalize(id)) clearRecord()
      acceptReport(data)
    } catch (error) { if (current()) failure(error) }
    finally { if (current()) busy.value = false }
  }
  async function turn(direction: 1 | -1) {
    const shown = page.value
    if (!shown || busy.value) return
    const index = shown.offset / 100 + direction
    if (direction === 1 && shown.nextCursor) cursors.value[index] = shown.nextCursor
    await open(shown.operationId,index)
  }
  function generate(format: ExportReceipt['format']) {
    const shown = page.value
    if (shown) return locked(() => generateLocked(format),{id:shown.operationId,digest:shown.digest})
  }
  async function generateLocked(format: ExportReceipt['format']) {
    if (stamp !== browserStamp()) { identity(); return }
    const shown = page.value
    if (!shown || busy.value || !canExport.value || !editable.value) return
    if (waiting.value.some(op => op.resource === 'exports' && normalize(op.body.reportId) === normalize(shown.operationId) &&
      op.body.format === format)) { notice.value = t('REPORT_PENDING_MATCH'); return }
    const op = selectOperation('exports')
    if (op && recovery.value === 'check') return recoverLocked()
    if (op?.resource === 'exports' && normalize(op.body.reportId) === normalize(shown.operationId) &&
        op.body.format === format) return recoverLocked()
    if (op && !await replaceable(op)) return
    file.value = null
    await process({ resource:'exports',id:crypto.randomUUID(),body:{ reportId:shown.operationId,format },
      digest:shown.digest,count:shown.totalRows },'submit')
  }
  async function download() {
    const item = file.value
    if (!item || !allowed.value || !canExport.value || busy.value || !editable.value) return
    const current = begin()
    try {
      const blob = await analyticsApi.download(item.operationId)
      if (blob.size !== item.byteCount || await sha256(await blob.arrayBuffer()) !== item.sha256) throw new Error()
      if (!current() || item !== file.value) return
      const url = URL.createObjectURL(blob)
      const link = document.createElement('a')
      link.href = url
      link.download = 'stock-' + item.operationId + '.' + item.format.toLowerCase()
      link.click()
      setTimeout(() => URL.revokeObjectURL(url), 1000)
    } catch (error) {
      if (!current() || item !== file.value) return
      const response = await downloadError(error)
      if (!current() || item !== file.value || !canExport.value) return
      failure({response})
      if (noStore(response) && response?.status === 409 && failureCode(response.status,response.data) === 'REPORT_EXPORT_EXPIRED') {
        file.value = null
        if (!page.value) {
          lookup.value = item.reportId
          notice.value = t('REPORT_EXPORT_EXPIRED')
        }
      }
    }
    finally { if (current()) busy.value = false }
  }
  function defer() {
    return locked(() => {
      const op = pending.value
      if (!op || !canDefer.value) return
      clearRecord([...waiting.value,op])
      if (op.resource === 'reports') {
        definition.value = 'STOCK_POSITION/1'
        mode.value = 'CURRENT'
        poolText.value = cut.value = previous.value = when.value = ''
        context.value = null
      }
      notice.value = t('REPORT_DEFERRED')
    })
  }
  function recheck(op: Pending) {
    return locked(async () => {
      if (!waiting.value.includes(op) || !canRead(op)) return
      const current = begin()
      const remaining = waiting.value.filter(item => item !== op)
      try {
        let response: unknown
        try { response = await analyticsApi.read(op.resource,op.id) }
        catch (error) {
          const denied = (error as Failure)?.response
          if (!current()) return
          if (denied?.status !== 404 || !noStore(denied) || failureCode(denied.status,denied.data) !== 'REPORT_NOT_FOUND')
            throw error
          // 404 不代表未登记。仅同号同体的核对结论可以恢复编辑，不能由此自动结束。
          const decision = await unpack(await analyticsApi.resolve(op.resource,op.id,op.body))
          if (!current()) return
          if (!validRegistration(decision,op)) throw new Error()
          if (decision.state === 'RETIRED' || decision.state === 'REJECTED') {
            save(pending.value,recovery.value,other,remaining)
            notice.value = decision.state === 'RETIRED' ? t('REPORT_NUMBER_RETIRED') : t('REJECTED') + reason(decision.reason)
          } else if (!pending.value && decision.state !== 'REGISTERED') {
            save(op,'edit',null,remaining)
            fillDraft(op)
            notice.value = t(decision.state) + reason(decision.reason)
          } else notice.value = t('REPORT_DEFERRED')
          return
        }
        if (!current()) return
        if ((response as {code?: number})?.code === 202 && (response as {message?: string}).message === 'REPORT_BUILDING') {
          if (!pending.value) save(op,'resume',null,remaining)
          notice.value = t('REPORT_BUILDING')
          return
        }
        const data = await unpack(response)
        if (!current()) return
        if (validRegistration(data,op) && data.state === 'REJECTED') {
          save(pending.value,recovery.value,other,remaining)
          notice.value = t('REJECTED') + reason(data.reason)
        } else if (op.resource === 'reports' && validPage(data,op.id,op.body)) {
          save(pending.value,recovery.value,other,remaining)
          acceptReport(data)
          file.value = null
          cursors.value = [undefined]
        } else if (op.resource === 'exports' && validExport(data,op)) {
          save(pending.value,recovery.value,other,remaining)
          if (page.value && normalize(page.value.operationId) !== normalize(data.reportId)) page.value = null
          file.value = data
        } else notice.value = t('REPORT_LOOKUP_FAILED')
      } catch (error) {
        if (current() && !(error instanceof ArchiveError)) {
          failure(error)
          notice.value += t('REPORT_DEFERRED')
        }
      } finally { if (current()) busy.value = false }
    })
  }
  function canRead(op: Pending) {
    return allowed.value && (op.resource === 'exports' ? canExport.value : op.body.mode === 'CURRENT' || historical.value)
  }

  // 旧存档不含可信租户编号，只接受当前完整登录标记。已发送的旧会话副本可能已在另一页结案。
  function legacy() {
    for (const store of [localStorage,sessionStorage]) {
      const raw = store.getItem(legacyKey)
      if (!raw) continue
      const item = JSON.parse(raw)
      if (item?.stamp === stamp && validPending(item.operation) && (store === localStorage || !item.sent))
        return {store,raw,item}
    }
    return null
  }
  function readArchive() {
    if (!owner) return
    const raw = localStorage.getItem(ownerKey(owner))
    const record = raw ? JSON.parse(raw) : null
    if (raw && (!uuid(record?.version) || (record.operation !== null && !validPending(record.operation)) ||
        !Array.isArray(record.waiting) || !record.waiting.every(validPending) ||
        (record.other != null && (!validPending(record.other.operation) ||
          record.other.operation.resource === record.operation?.resource ||
          !['edit','rejected','check'].includes(record.other.state))))) throw new ArchiveError()
    saved = raw
    waiting.value = record?.waiting ?? []
    pending.value = record?.operation ?? null
    unreadable.value = false
    const sameEpoch = record?.epoch === JSON.parse(stamp)[0]
    other = record?.other ? {operation:record.other.operation,state:sameEpoch ? record.other.state : 'check'} : null
    const state = sameEpoch ? record?.state : 'check'
    recovery.value = state === 'edit' && mayRecover.value ? 'edit' : state === 'retry' ? 'retry' :
      state === 'registered' || state === 'resume' || state === 'rejected' ? 'registered' : 'check'
    const prior = legacy()
    if (prior) {
      const incoming: Pending[] = [prior.item.operation]
      if (validPending(prior.item.other?.operation)) incoming.push(prior.item.other.operation)
      const known = [pending.value,other?.operation,...waiting.value]
      const added = incoming.filter(op => !known.some(item => item && normalize(item.id) === normalize(op.id)))
      const active = pending.value ?? added.shift() ?? null
      save(active,pending.value ? recovery.value : 'check',other,[...waiting.value,...added])
      if (prior.store.getItem(legacyKey) === prior.raw) prior.store.removeItem(legacyKey)
      if (sessionStorage.getItem(legacyKey) === prior.raw) sessionStorage.removeItem(legacyKey)
    }
    ready.value = true
    if (!pending.value) return
    if (recovery.value === 'edit') fillDraft(pending.value)
    notice.value = t(registered.value ? 'REGISTERED' : recovery.value === 'retry' ? 'TECHNICAL_RETRY' :
      recovery.value === 'edit' ? 'NOT_REGISTERED' : 'REPORT_OUTCOME_UNKNOWN')
  }
  function refreshArchive() {
    invalidate()
    ready.value = false
    readArchive()
    notice.value = t('REPORT_OTHER_TAB')
  }
  async function restore(reopen = true) {
    if (!allowed.value) return
    if (!stamp) stamp = browserStamp()
    if (!stamp) { notice.value = t('REPORT_STORAGE_UNAVAILABLE'); return }
    const request = ++loading, original = stamp
    const current = () => request === loading && original === browserStamp() && allowed.value
    try {
      const scope = await analyticsApi.scope()
      if (!current()) return
      if (!validScope(scope)) { notice.value = t('REPORT_LOOKUP_FAILED'); return }
      owner = scope
    } catch {
      if (current()) notice.value = t('REPORT_LOOKUP_FAILED')
      return
    }
    try {
      readArchive()
      if (!reopen || pending.value) return
      const last = JSON.parse(sessionStorage.getItem(lastKey) ?? 'null')
      if (last?.stamp === stamp && uuid(last.id)) void open(last.id)
    } catch { notice.value = t('REPORT_STORAGE_UNAVAILABLE') }
  }
  function storageChanged(event: StorageEvent) {
    identity()
    if (!owner || event.key !== null && event.key !== ownerKey(owner) && event.key !== legacyKey) return
    synchronized()
  }
  onBeforeMount(() => restore())
  onMounted(() => {
    window.addEventListener(AUTH_EVENT, identity)
    window.addEventListener('storage', storageChanged)
  })
  onBeforeUnmount(() => {
    generation++
    loading++
    window.removeEventListener(AUTH_EVENT, identity)
    window.removeEventListener('storage', storageChanged)
  })
  return { ready,restore,canDefer,defer,waiting,recheck,canRead,definition,poolText,mode,when,previous,cut,lookup,context,notice,busy,pending,page,file,recovery,
    allowed,historical,canExport,editable,mayRecover,canResolve,resolveRegistration,
    selectContext,create,recover,open,turn,generate,download,reason }
}
