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
type Recovery = 'check' | 'registered' | 'resume' | 'retry' | 'edit'
type Action = 'submit' | 'check' | 'resume' | 'resolve'
type Failure = { response?: { status: number; data?: unknown } }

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
    return { status:response.status, data:JSON.parse(text) as unknown }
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
  const page = shallowRef<ReportPage | null>(null), file = shallowRef<ExportReceipt | null>(null)
  const cursors = ref<Array<string | undefined>>([undefined])
  let generation = 0, stamp = identityStamp()
  const pools = computed(() => poolText.value.split(/[\s,，]+/).map(normalize).filter(Boolean).sort())
  const registered = computed(() => recovery.value === 'registered' || recovery.value === 'resume')
  const mayRecover = computed(() => allowed.value && (pending.value?.resource === 'exports' ? canExport.value :
    pending.value?.body.mode === 'CURRENT' || historical.value))
  const editable = computed(() => !pending.value || recovery.value === 'edit' && mayRecover.value)
  const canResolve = computed(() => !registered.value && recovery.value !== 'edit')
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
  function identity() {
    if (stamp === identityStamp()) return
    stamp = identityStamp()
    pending.value = null
    sessionStorage.removeItem(recordKey)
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
    else if (recovery.value === 'edit') writeRecord(pending.value,'check')
  }, { flush: 'sync' })
  watch(lookup,invalidate,{flush:'sync'})

  // 恢复原文和查看其他快照都不是改稿。只有服务端核实未登记后，实际变更才可释放编号。
  function draftChanged() {
    invalidate()
    const op = pending.value
    if (!op || recovery.value !== 'edit') return
    if (op.resource === 'reports' && normalize(cut.value) === normalize(op.body.context?.cutId ?? '') &&
        requestEqual(draft(),op.body)) return
    clearRecord()
  }
  watch([poolText,cut], () => {
    if (!validContext(context.value,normalize(cut.value),pools.value)) context.value = null
    draftChanged()
  }, {flush:'sync'})
  watch([mode,when,previous],draftChanged,{flush:'sync'})

  function writeRecord(operation: Pending, state: typeof recovery.value) {
    sessionStorage.setItem(recordKey, JSON.stringify({ stamp, operation, state }))
    pending.value = operation
    recovery.value = state
  }
  function clearRecord() {
    sessionStorage.removeItem(recordKey)
    pending.value = null
    recovery.value = 'check'
  }
  function begin() {
    identity()
    const current = ++generation
    const original = stamp
    busy.value = true
    notice.value = ''
    return () => current === generation && original === identityStamp() && allowed.value
  }
  function failure(error: unknown, action?: Action) {
    const response = (error as Failure)?.response
    const code = failureCode(response?.status,response?.data)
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
      else if ((action === 'submit' || action === 'resolve') && response?.status === 409 && code === 'REPORT_INPUT_CONFLICT')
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
      draftChanged()
    } catch (error) { if (current()) failure(error) }
    finally { if (current()) busy.value = false }
  }

  function acceptReport(data: ReportPage) {
    page.value = data
    sessionStorage.setItem(lastKey, JSON.stringify({ stamp, id: data.operationId }))
  }

  function restoreDraft(op: Pending) {
    if (op.resource === 'reports') {
      const body = op.body
      mode.value = body.mode
      poolText.value = body.poolIds.join(', ')
      cut.value = body.context?.cutId ?? ''
      previous.value = body.originalOperationId ?? ''
      when.value = body.asOf ? new Date(body.asOf).toISOString().slice(0,-1) : ''
      context.value = body.context
    }
    writeRecord(op,'edit')
    notice.value = t('NOT_REGISTERED')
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
        if (!validRegistration(data,operation)) throw new Error()
        if (data.state === 'NOT_REGISTERED') restoreDraft(operation)
        else {
          writeRecord(operation,'registered')
          notice.value = t('REGISTERED')
        }
        return
      }
      if (action !== 'check') writeRecord(operation,action === 'resume' ? 'registered' : 'check')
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
    return {
      definition: 'STOCK_POSITION/1', mode: mode.value, poolIds: pools.value,
      asOf: mode.value !== 'CURRENT' && selected && Number.isFinite(selected.getTime()) ? selected.toISOString() : null,
      originalOperationId: mode.value === 'ORIGINAL_KNOWN' ? normalize(previous.value) : null, context: context.value,
    }
  }
  async function create() {
    if (!editable.value || busy.value) return
    const body = draft()
    if (!validInput(body) || cut.value.trim() && !context.value) { notice.value = t('REPORT_QUERY_INVALID'); return }
    if (pending.value?.resource === 'reports' && requestEqual(body,pending.value.body)) return recover()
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
      if (!validPage(data,id,expected,original,index*100)) throw new Error()
      if (op?.resource === 'exports' && normalize(op.body.reportId) === normalize(id) &&
          (data.digest !== op.digest || data.totalRows !== op.count)) throw new Error()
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
    const shown = page.value
    if (!shown || busy.value || !canExport.value || !editable.value) return
    const op = pending.value
    if (op?.resource === 'exports' && normalize(op.body.reportId) === normalize(shown.operationId) &&
        op.body.format === format) return recover()
    file.value = null
    await process({ resource:'exports',id:crypto.randomUUID(),body:{ reportId:shown.operationId,format },
      digest:shown.digest,count:shown.totalRows },'submit')
  }
  async function download() {
    const item = file.value
    if (!item || !allowed.value || !canExport.value || busy.value || pending.value) return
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
      if (response?.status === 409 && failureCode(response.status,response.data) === 'REPORT_EXPORT_EXPIRED') {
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
      const saved = JSON.parse(sessionStorage.getItem(recordKey) ?? 'null')
      if (saved?.stamp === stamp && validPending(saved.operation)) {
        pending.value = saved.operation
        if (saved.state === 'edit' && mayRecover.value) { restoreDraft(saved.operation); return }
        recovery.value = saved.state === 'retry' ? 'retry' :
          saved.state === 'registered' || saved.state === 'resume' ? 'registered' : 'check'
        notice.value = t(registered.value ? 'REGISTERED' : recovery.value === 'retry' ? 'TECHNICAL_RETRY' : 'REPORT_OUTCOME_UNKNOWN')
        return
      }
      if (saved) clearRecord()
      const last = JSON.parse(sessionStorage.getItem(lastKey) ?? 'null')
      if (last?.stamp === stamp && uuid(last.id)) void open(last.id)
    } catch { notice.value = '本地回执无法读取，请按原编号核查。' }
  }
  // 在首次绘制前就锁定未明操作，刷新时不能短暂出现可提交的空白表单。
  onBeforeMount(restore)
  onMounted(() => {
    window.addEventListener(AUTH_EVENT, identity)
    window.addEventListener('storage', identity)
  })
  onBeforeUnmount(() => {
    generation++
    window.removeEventListener(AUTH_EVENT, identity)
    window.removeEventListener('storage', identity)
  })
  return { poolText,mode,when,previous,cut,lookup,context,notice,busy,pending,page,file,recovery,
    allowed,historical,canExport,editable,mayRecover,canResolve,resolveRegistration,
    selectContext,create,recover,open,turn,generate,download,reason }
}
