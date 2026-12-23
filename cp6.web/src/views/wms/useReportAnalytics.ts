import { computed, onBeforeMount, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { analyticsApi } from '@/api/wms/reportAnalytics'
import {
  sha256, unpack, uuid, validContext, validExport, validInput, validPage, validPending,
  type AnalyticsRequest, type ExportReceipt, type Mode, type Pending, type ReportPage, type UseContext,
} from '@/types/wms/reportAnalytics'
import { analyticsMessages } from './reportAnalyticsMessages'

const recordKey = 'cp6.wms.analytics.v1.pending'
const lastKey = 'cp6.wms.analytics.v1.last'
const normalize = (id: string) => id.trim().toLowerCase()

export function useReportAnalytics() {
  const { t } = useI18n({ useScope: 'local', messages: analyticsMessages, fallbackLocale: 'zh-CN' })
  const permissions = usePermissionStore()
  const allowed = computed(() => permissions.loaded && ['wms-report-center:query','wms-stock:query',
    'wms-report-center:analytics.aggregate','wms-report-center:analytics.evidence'].every(k => permissions.has(k)))
  const historical = computed(() => permissions.has('wms-report-center:analytics.history'))
  const canExport = computed(() => permissions.has('wms-report-center:export'))
  const poolText = ref(''), mode = ref<Mode>('CURRENT'), when = ref(''), previous = ref(''), cut = ref('')
  const lookup = ref(''), busy = ref(false), notice = ref(''), recovery = ref<'check' | 'resume' | 'retry'>('check')
  const pending = shallowRef<Pending | null>(null), context = shallowRef<UseContext | null>(null)
  const page = shallowRef<ReportPage | null>(null), file = shallowRef<ExportReceipt | null>(null)
  const cursors = ref<Array<string | undefined>>([undefined])
  let generation = 0, stamp = identityStamp()
  const pools = computed(() => poolText.value.split(/[\s,，]+/).map(normalize).filter(Boolean).sort())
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
  }, { flush: 'sync' })
  watch([poolText, cut], () => { context.value = null; invalidate() }, { flush: 'sync' })
  watch([mode, when, previous, lookup], invalidate, { flush: 'sync' })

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
  function failure(error: unknown, submitted: boolean) {
    const response = (error as {response?: {status: number; data?: {message?: string}}})?.response
    const code = response?.data?.message ?? ''
    if (response?.status === 403 || response?.status === 404 || response?.status === 401) {
      page.value = null
      context.value = null
      file.value = null
      sessionStorage.removeItem(lastKey)
    }
    if (submitted && pending.value) {
      if (response?.status === 503 && code === 'TECHNICAL_RETRY') writeRecord(pending.value, 'retry')
      else if (response?.status === 400 && code === 'REPORT_QUERY_INVALID' ||
        response?.status === 422 && ['REPORT_LIMIT','METRIC_OVERFLOW'].includes(code) ||
        response?.status === 409 && ['REPORT_INPUT_CONFLICT','REPORT_DEFINITION_CHANGED','REPORT_TIME_OUTSIDE_CUT'].includes(code))
        clearRecord()
    }
    notice.value = code && Object.hasOwn(analyticsMessages['zh-CN'], code) ? reason(code)
      : pending.value ? t('REPORT_OUTCOME_UNKNOWN') : '无法读取完整的报表结果，请重新核对。'
  }

  async function selectContext() {
    if (pending.value || !allowed.value || !uuid(normalize(cut.value)) || !uuid(pools.value[0])) return
    invalidate()
    context.value = null
    const current = begin()
    try {
      const data = await unpack(await analyticsApi.context(normalize(cut.value), pools.value[0]!))
      if (!current()) return
      if (!validContext(data, normalize(cut.value), pools.value)) throw new Error()
      context.value = data
    } catch (error) { if (current()) failure(error,false) }
    finally { if (current()) busy.value = false }
  }

  function acceptReport(data: ReportPage) {
    page.value = data
    sessionStorage.setItem(lastKey, JSON.stringify({ stamp, id: data.operationId }))
  }

  async function process(operation: Pending, action: 'submit' | 'check' | 'resume') {
    if (!allowed.value || busy.value || !validPending(operation)) return
    if (operation.resource === 'exports' && !canExport.value) return
    if (operation.resource === 'reports' && operation.body.mode !== 'CURRENT' && !historical.value) return
    const current = begin()
    try {
      if (action !== 'check') writeRecord(operation,'check')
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
        file.value = data
      }
      clearRecord()
    } catch (error) { if (current()) failure(error,action !== 'check') }
    finally { if (current()) busy.value = false }
  }

  async function create() {
    if (pending.value || busy.value) return
    const selected = when.value ? new Date(when.value + 'Z') : null
    const body: AnalyticsRequest = {
      definition: 'STOCK_POSITION/1', mode: mode.value, poolIds: pools.value,
      asOf: mode.value !== 'CURRENT' && selected && Number.isFinite(selected.getTime()) ? selected.toISOString() : null,
      originalOperationId: mode.value === 'ORIGINAL_KNOWN' ? normalize(previous.value) : null, context: context.value,
    }
    if (!validInput(body) || cut.value.trim() && !context.value) { notice.value = t('REPORT_QUERY_INVALID'); return }
    invalidate()
    await process({ resource:'reports', id:crypto.randomUUID(), body },'submit')
  }
  async function recover() {
    const op = pending.value
    if (!op || busy.value) return
    return process(op, recovery.value === 'retry' ? 'submit' : recovery.value)
  }
  async function open(id = normalize(lookup.value), index = 0) {
    if (!allowed.value || pending.value || !uuid(id) || index < 0) return
    const original = index ? page.value ?? undefined : undefined
    const cursor = cursors.value[index]
    if (index && (!original || !cursor)) return
    if (!index) invalidate()
    const current = begin()
    try {
      const data = await unpack(await analyticsApi.read('reports',id,cursor))
      if (!current()) return
      if (!validPage(data,id,original?.request,original,index*100)) throw new Error()
      acceptReport(data)
    } catch (error) { if (current()) failure(error,false) }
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
    if (!shown || busy.value || pending.value) return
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
    } catch (error) { if (current()) failure(error,false) }
    finally { if (current()) busy.value = false }
  }
  function restore() {
    identity()
    if (!allowed.value) return
    try {
      const saved = JSON.parse(sessionStorage.getItem(recordKey) ?? 'null')
      if (saved?.stamp === stamp && validPending(saved.operation)) {
        pending.value = saved.operation
        recovery.value = saved.state === 'retry' ? 'retry' : 'check'
        notice.value = t(recovery.value === 'check' ? 'REPORT_OUTCOME_UNKNOWN' : 'TECHNICAL_RETRY')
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
    allowed,historical,canExport,selectContext,create,recover,open,turn,generate,download,reason }
}
