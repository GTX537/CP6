import { computed, onBeforeMount, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { analyticsApi } from '@/api/wms/reportAnalytics'
import {
  requestEqual, sha256, unpack, uuid, validContext, validExport, validInput, validPage, validPending, validRegistration,
  type AnalyticsRequest, type ExportReceipt, type Mode, type Pending, type ReportPage, type UseContext,
} from '@/types/wms/reportAnalytics'
import { analyticsMessages } from './reportAnalyticsMessages'

const recordKey = 'cp6.wms.analytics.v1.pending'
const lastKey = 'cp6.wms.analytics.v1.last'
const normalize = (id: string) => id.trim().toLowerCase()
type DraftState = 'edit' | 'rejected'
type Recovery = 'check' | 'registered' | 'resume' | 'retry' | DraftState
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
  const poolText = ref(''), mode = ref<Mode>('CURRENT'), when = ref(''), previous = ref(''), cut = ref('')
  const lookup = ref(''), busy = ref(false), notice = ref(''), recovery = ref<Recovery>('check')
  const pending = shallowRef<Pending | null>(null), context = shallowRef<UseContext | null>(null)
  // 只有已核实可编辑的另一类操作可以暂存。任一结果未明时仍先查回。
  let other: { operation: Pending; state: DraftState } | null = null
  const page = shallowRef<ReportPage | null>(null), file = shallowRef<ExportReceipt | null>(null)
  const cursors = ref<Array<string | undefined>>([undefined])
  let generation = 0, stamp = identityStamp()
  const pools = computed(() => poolText.value.split(/[\s,，]+/).map(normalize).filter(Boolean).sort())
  const registered = computed(() => recovery.value === 'registered' || recovery.value === 'resume')
  const mayRecover = computed(() => allowed.value && (pending.value?.resource === 'exports' ? canExport.value :
    pending.value?.body.mode === 'CURRENT' || historical.value))
  const editable = computed(() => !pending.value || (recovery.value === 'edit' || recovery.value === 'rejected') && mayRecover.value)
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
  function forgetRecord() {
    // 另一个窗口可能已切换身份，不能清除它刚保存的新请求。
    const saved = localStorage.getItem(recordKey)
    if (saved && saved === sessionStorage.getItem(recordKey)) localStorage.removeItem(recordKey)
    sessionStorage.removeItem(recordKey)
  }
  function identity() {
    if (stamp === identityStamp()) return
    forgetRecord()
    stamp = identityStamp()
    pending.value = null
    other = null
    sessionStorage.removeItem(lastKey)
    poolText.value = cut.value = previous.value = when.value = lookup.value = ''
    context.value = null
    invalidate()
  }
  watch([allowed, historical, canExport], () => {
    invalidate()
    context.value = null
    if (!allowed.value) sessionStorage.removeItem(lastKey)
    else if (!pending.value) restore()
    else if (recovery.value === 'edit' || recovery.value === 'rejected') writeRecord(pending.value,'check')
  }, { flush: 'sync' })
  watch(lookup,invalidate,{flush:'sync'})

  // 输入期间可以反复改回原值。换号只在实际提交时比较相同资源的完整条件。
  watch([poolText,cut], () => {
    if (!validContext(context.value,normalize(cut.value),pools.value)) context.value = null
    invalidate()
  }, {flush:'sync'})
  watch([mode,when,previous],invalidate,{flush:'sync'})

  function writeRecord(operation: Pending, state: typeof recovery.value) {
    const record = JSON.stringify({ stamp, operation, state, sent:true, other })
    // 关窗后仍须查回。保留原会话副本，兼容升级前已发出的请求。
    localStorage.setItem(recordKey,record)
    sessionStorage.setItem(recordKey,record)
    pending.value = operation
    recovery.value = state
  }
  function clearRecord() {
    if (other) {
      const saved = other
      other = null
      writeRecord(saved.operation,saved.state)
      return
    }
    forgetRecord()
    pending.value = null
    recovery.value = 'check'
  }
  function begin() {
    identity()
    const current = ++generation
    const original = stamp
    busy.value = true
    notice.value = ''
    return () => current === generation && original === identityStamp() && allowed.value &&
      localStorage.getItem(recordKey) === sessionStorage.getItem(recordKey)
  }
  function failure(error: unknown, action?: Action) {
    const response = (error as Failure)?.response
    const code = noStore(response) ? failureCode(response?.status,response?.data) : ''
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
    if (code === 'TECHNICAL_RETRY' && action !== 'submit')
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
    sessionStorage.setItem(lastKey, JSON.stringify({ stamp, id: data.operationId }))
  }

  function restoreDraft(op: Pending, state: DraftState = 'edit', cause?: string) {
    if (op.resource === 'reports') {
      const body = op.body
      mode.value = body.mode
      poolText.value = body.poolIds.join(', ')
      cut.value = body.context?.cutId ?? ''
      previous.value = body.originalOperationId ?? ''
      when.value = body.asOf ? new Date(body.asOf).toISOString().slice(0,-1) : ''
      context.value = body.context
    }
    writeRecord(op,state)
    notice.value = t(state === 'rejected' ? 'REJECTED' : cause ? 'REJECTED_BEFORE_REGISTRATION' : 'NOT_REGISTERED') + reason(cause)
  }

  function applyDecision(data: unknown, op: Pending, resolving = false) {
    if (!validRegistration(data,op)) return false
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
    if (stamp !== identityStamp()) { identity(); return }
    if (!allowed.value || busy.value || !validPending(operation)) return
    if (operation.resource === 'exports' && !canExport.value) return
    if (operation.resource === 'reports' && operation.body.mode !== 'CURRENT' && !historical.value) return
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
      definition: 'STOCK_POSITION/1', mode: mode.value, poolIds: pools.value,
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
    other = {operation:op,state}
    pending.value = next?.operation ?? null
    recovery.value = next?.state ?? 'check'
    if (next) writeRecord(next.operation,next.state)
    return pending.value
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
  async function create() {
    if (stamp !== identityStamp()) { identity(); return }
    if (!editable.value || busy.value) return
    const body = draft()
    if (!validInput(body) || cut.value.trim() && !context.value) { notice.value = t('REPORT_QUERY_INVALID'); return }
    if (body.mode !== 'CURRENT' && !historical.value) return
    if (body.asOf && Date.parse(body.asOf) > Date.now()) { notice.value = t('REPORT_TIME_OUTSIDE_CUT'); return }
    const op = selectOperation('reports')
    if (op?.resource === 'reports' && requestEqual(body,op.body)) return recover()
    if (op && !await replaceable(op)) return
    invalidate()
    await process({ resource:'reports', id:crypto.randomUUID(), body },'submit')
  }
  async function recover() {
    const op = pending.value
    if (!op || busy.value || !mayRecover.value) return
    const state = recovery.value
    return process(op, state === 'retry' || state === 'edit' ? 'submit' : state === 'resume' ? 'resume' : 'check')
  }
  async function resolveRegistration() {
    if (pending.value && canResolve.value && mayRecover.value) return process(pending.value,'resolve')
  }
  async function open(id = normalize(lookup.value), index = 0) {
    if (!allowed.value || !uuid(id) || index < 0 || busy.value) return
    const original = index ? page.value ?? undefined : undefined
    const cursor = cursors.value[index]
    if (index && (!original || !cursor)) return
    if (!index) invalidate()
    const current = begin()
    try {
      const data = await unpack(await analyticsApi.read('reports',id,cursor))
      if (!current()) return
      const op = pending.value
      const expected = op?.resource === 'reports' && normalize(op.id) === normalize(id) ? op.body : original?.request
      if (!index && op?.resource === 'reports' && normalize(op.id) === normalize(id) && applyDecision(data,op)) return
      if (!index && !op && data && typeof data === 'object' && 'body' in data && validInput(data.body) &&
          (data.body.mode === 'CURRENT' || historical.value) &&
          applyDecision(data,{resource:'reports',id:normalize(id),body:data.body})) return
      if (!validPage(data,id,expected,original,index*100)) throw new Error()
      const exporting = op?.resource === 'exports' ? op : other?.operation
      if (exporting?.resource === 'exports' && normalize(exporting.body.reportId) === normalize(id) &&
          (data.digest !== exporting.digest || data.totalRows !== exporting.count)) throw new Error()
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
  async function generate(format: ExportReceipt['format']) {
    if (stamp !== identityStamp()) { identity(); return }
    const shown = page.value
    if (!shown || busy.value || !canExport.value || !editable.value) return
    const op = selectOperation('exports')
    if (op?.resource === 'exports' && normalize(op.body.reportId) === normalize(shown.operationId) &&
        op.body.format === format) return recover()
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
  function restore() {
    identity()
    if (!allowed.value) return
    try {
      const durable = localStorage.getItem(recordKey)
      const legacy = durable ? null : JSON.parse(sessionStorage.getItem(recordKey) ?? 'null')
      const saved = durable ? JSON.parse(durable) : legacy?.sent ? null : legacy
      if (saved?.stamp === stamp && validPending(saved.operation)) {
        if (durable) sessionStorage.setItem(recordKey,durable)
        else writeRecord(saved.operation,'check')
        if (validPending(saved.other?.operation) && saved.other.operation.resource !== saved.operation.resource &&
            (saved.other.state === 'edit' || saved.other.state === 'rejected')) other = saved.other
        pending.value = saved.operation
        if (saved.state === 'edit' && mayRecover.value) { restoreDraft(saved.operation); return }
        recovery.value = saved.state === 'retry' ? 'retry' :
          saved.state === 'registered' || saved.state === 'resume' || saved.state === 'rejected' ? 'registered' : 'check'
        notice.value = t(registered.value ? 'REGISTERED' : recovery.value === 'retry' ? 'TECHNICAL_RETRY' : 'REPORT_OUTCOME_UNKNOWN')
        return
      }
      sessionStorage.removeItem(recordKey)
      if (durable && saved?.stamp !== stamp) localStorage.removeItem(recordKey)
      const last = JSON.parse(sessionStorage.getItem(lastKey) ?? 'null')
      if (last?.stamp === stamp && uuid(last.id)) void open(last.id)
    } catch { notice.value = '本地回执无法读取，请按原编号核查。' }
  }
  function storageChanged(event: StorageEvent) {
    identity()
    if (event.key !== recordKey || event.newValue === sessionStorage.getItem(recordKey)) return
    invalidate()
    pending.value = null
    other = null
    sessionStorage.removeItem(recordKey)
    restore()
  }
  // 在首次绘制前就锁定未明操作，刷新时不能短暂出现可提交的空白表单。
  onBeforeMount(restore)
  onMounted(() => {
    window.addEventListener(AUTH_EVENT, identity)
    window.addEventListener('storage', storageChanged)
  })
  onBeforeUnmount(() => {
    generation++
    window.removeEventListener(AUTH_EVENT, identity)
    window.removeEventListener('storage', storageChanged)
  })
  return { poolText,mode,when,previous,cut,lookup,context,notice,busy,pending,page,file,recovery,
    allowed,historical,canExport,editable,mayRecover,canResolve,resolveRegistration,
    selectContext,create,recover,open,turn,generate,download,reason }
}
