<template>
  <p v-if="blocked" role="status">{{ t(storageError) }}</p>
  <div v-else-if="visible" class="issuance">
    <template v-if="pending">
      <p>{{ t('签发请求编号') }} <code>{{ pending.key }}</code></p>
      <button type="button" data-issue-recover :disabled="busy" @click="recover">{{ t('查回签发结果') }}</button>
      <button v-if="checked && !conflict && !historical" type="button" data-issue-retry :disabled="busy" @click="resume(false)">{{ t('按原编号重试签发') }}</button>
      <button v-if="checked" type="button" data-issue-end :disabled="busy" @click="resume(true)">{{ t('再次核对并结束签发请求') }}</button>
    </template>
    <template v-else-if="plan && !published && !historical">
      <p>{{ t('签发后将登记这份报价文件。签发不代表客户接受。') }}</p>
      <button type="button" data-issue :disabled="busy" @click="issue">{{ t('签发报价单') }}</button>
    </template>
    <button type="button" data-issue-history :disabled="busy" @click="history">{{ t('查询签发历史') }}</button>
    <p v-if="published">
      {{ t('已签发') }} · {{ new Date(published.issuedAt).toLocaleString() }} · {{ published.byteLength }} {{ t('字节') }}
      <button type="button" data-download :disabled="busy" @click="download">{{ t('下载正式报价单') }}</button>
    </p>
    <p v-if="message" role="status">{{ t(message) }}</p>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT } from '@/auth/identity'
import http from '@/api/http'
import type { QuoteReceipt, QuoteReply } from './formalQuoteContract'
import { id } from './formalQuoteChecks'
import { acceptsIssue, issueMatches, issuePrefix, quoteOwner, sameIssue, samePrevious, useQuoteIdentity,
  validCatalog, validIssuePending, validPlan, validPublic } from './quoteDocument'
import type { Catalog, DocumentAccess, IssueCheck, Issued, IssueInput, IssuePending, Preview, PublicDocument } from './quoteDocument'

const props = defineProps<{ head: QuoteReceipt; number: number; plan?: Preview; historical: boolean }>()
const emit = defineEmits<{ issued: [] }>()
const { t } = useI18n()
const { blocked, identityStamp } = useQuoteIdentity()
const stamp = identityStamp()
const owner = computed(() => quoteOwner(props.head))
const root = () => id(props.head.quoteId) ?? ''
const slot = () => issuePrefix(owner.value, root()) + props.number
const api = () => '/main/v1/quotations/' + root()
const path = () => api() + '/versions/' + props.number + '/issues'
const pending = ref<IssuePending>()
type Published = Pick<PublicDocument, 'documentId' | 'issuedAt' | 'sha256' | 'byteLength'>
const published = ref<Published>()
const busy = ref(false)
const visible = ref(false)
const message = ref('')
const checked = ref(false)
const conflict = ref(false)
let generation = 0
let alive = true
const current = (seq: number) => alive && visible.value && seq === generation && !!stamp && identityStamp() === stamp
const storageError = '本机记录不可用，请恢复浏览器存储并核对原编号'
const lockError = '页面锁不可用，请在支持页面锁的安全浏览器中办理'
const unknown = '签发结果未确认，请保留原编号并查回'
const unavailable = '正式文件暂不可用，请稍后按原编号重新下载'
const reasons: Record<string, string> = {
  QUOTE_COMMAND_INVALID: '请求无效，请重新读取报价并核对预览',
  QUOTE_TEMPLATE_CHANGED: '模板已变更，请重新生成预览',
  QUOTE_PREVIEW_CHANGED: '预览已变更，请重新核对',
  QUOTE_PREVIEW_EXPIRED: '预览已过期，请重新生成',
  QUOTE_STALE: '报价版本或状态已改变，请读取签发历史',
  QUOTE_EXPIRED: '报价已过期，请核对当前版本',
  QUOTE_ENGINEERING_CHANGED: '工程条件已改变，请重新核实工程裁定',
  QUOTE_SOURCE_STALE: '报价来源已改变，请重新核对',
  SOURCE_OFFER_CLAIM_REQUIRED: '请先核对报价来源和认领记录',
  COMMAND_KEY_REUSED: '原编号已用于不同请求，请核对原件',
  TECHNICAL_RETRY: '本次未提交，请核对后按原编号重试',
  RESOURCE_NOT_FOUND: '请核对文档和当前权限，再查回签发结果',
  DOCUMENT_NOT_REGISTERED: '当前版本没有已登记的正式文件',
  UNAVAILABLE: unavailable,
}
const reason = (code: string) => Object.hasOwn(reasons, code) ? reasons[code]! : unknown
function read() {
  const raw = localStorage.getItem(slot())
  if (raw == null) return undefined
  const i = JSON.parse(raw) as IssuePending
  if (!validIssuePending(i, owner.value, root(), props.number)) throw Error(storageError)
  return i
}
function sameRecord(i?: IssuePending) {
  const other = read()
  if (!i && !other || i && other && id(other.key) === id(i.key) && i.controlTag === other.controlTag &&
    sameIssue(i.input, other.input) && validIssuePending(i, owner.value, root(), props.number)) return true
  sync()
  return false
}
function sync() {
  generation++
  pending.value = published.value = undefined
  checked.value = conflict.value = busy.value = false
  message.value = ''
  visible.value = !!owner.value && !!root() && !!stamp && identityStamp() === stamp
  if (!visible.value) return
  try { pending.value = read() } catch { visible.value = false; blocked.value = true }
}
function changed(e: StorageEvent) { if (!e.key || e.key === slot() || stamp !== identityStamp()) sync() }
watch([root, owner, () => props.number, () => props.head.eTag, () => props.head.phase], sync, { flush: 'sync' })
onMounted(() => { sync(); window.addEventListener(AUTH_EVENT, sync); window.addEventListener('storage', changed) })
onBeforeUnmount(() => { alive = false; generation++; window.removeEventListener(AUTH_EVENT, sync); window.removeEventListener('storage', changed) })
async function run(work: (seq: number) => Promise<void>) {
  if (busy.value || !current(generation)) return
  const seq = ++generation
  busy.value = true
  message.value = ''
  try { await work(seq) }
  catch { if (current(seq)) message.value = storageError }
  finally { if (current(seq)) busy.value = false }
}
async function lock(seq: number, work: () => Promise<void>) {
  if (!navigator.locks) { message.value = lockError; return }
  let entered = false
  try {
    await navigator.locks.request(slot(), async () => {
      if (!current(seq)) return
      entered = true
      await work()
    })
  } catch { if (current(seq)) message.value = entered ? storageError : lockError }
}
const noStore = (v: unknown) => typeof v === 'string' && v.split(',').some(x => x.trim().toLowerCase() === 'no-store')
function transformResponse(raw: string, headers: Record<string, unknown>) {
  if (!noStore(headers['cache-control'])) throw Error(unknown)
  return JSON.parse(raw)
}
function failure(error: unknown) {
  const r = (error as { response?: { status: number; headers?: Record<string, unknown>
    data?: { code?: string | number; message?: string; commandKey?: string; noEffectProven?: boolean } } })?.response
  if (!r || !noStore(r.headers?.['cache-control']) || !r.data || !Object.hasOwn(r.data, 'code')) return
  const code = r.status === 404 && r.data.code === 404 && r.data.message === 'RESOURCE_NOT_FOUND' ? r.data.message : r.data.code
  if (typeof code !== 'string' || !code.trim()) return
  return { code, status: r.status, data: r.data }
}
const inputOf = (p: Preview): IssueInput => ({ planId: p.planId, template: { ...p.request.template }, sha256: p.sha256, byteLength: p.byteLength })
const config = (i: IssuePending) => ({ headers: { 'If-Match': i.controlTag, 'Idempotency-Key': i.key }, transformResponse })
function clear(i: IssuePending) {
  if (!sameRecord(i)) return
  localStorage.removeItem(slot())
  pending.value = undefined
  checked.value = conflict.value = false
}
function show(i: IssuePending, v: Issued) {
  if (!acceptsIssue(i, v, owner.value, root(), props.number)) { message.value = unknown; return false }
  published.value = { documentId: v.documentId, issuedAt: v.issuedAt, sha256: i.input.sha256, byteLength: i.input.byteLength }
  message.value = ''
  emit('issued')
  return true
}
async function send(i: IssuePending, seq: number, first: boolean) {
  checked.value = false
  let reply: QuoteReply<Issued>
  try { reply = await http.post<never, QuoteReply<Issued>>(path(), i.input, config(i)) }
  catch (error) {
    if (!current(seq) || !sameRecord(i)) return
    const f = failure(error)
    message.value = f ? reason(f.code) : unknown
    if (first && f && [400, 409, 412, 422].includes(f.status) && f.data.noEffectProven === true &&
        Object.hasOwn(f.data, 'commandKey') && id(f.data.commandKey) === id(i.key)) {
      clear(i)
      if (!Object.hasOwn(reasons, f.code)) message.value = '签发未生效，请重新核对来源和预览'
    }
    return
  }
  if (current(seq) && sameRecord(i) && show(i, reply.data)) clear(i)
}
function issue() {
  const p = props.plan
  if (props.historical || !p || !validPlan(p, p) || pending.value || published.value) return
  return run(seq => lock(seq, async () => {
    if (!sameRecord()) return
    const tag = props.head.eTag
    let data: Catalog
    try {
      data = (await http.post<never, QuoteReply<Catalog>>(api() + '/document-templates/query',
        { versionNo: props.number }, { headers: { 'If-Match': tag }, transformResponse })).data
    } catch { if (current(seq)) message.value = '当前版本查询失败，请重新读取后办理'; return }
    if (!current(seq) || !sameRecord()) return
    if (!validCatalog(data, root(), props.number, tag) || !data.latest || props.plan !== p || p.controlTag !== data.controlTag ||
        id(data.latest.commandKey) !== id(p.commandKey) || data.latest.expiresAt !== p.expiresAt ||
        !samePrevious(p.request.previousPlanId, data.latest.request.previousPlanId) ||
        !sameIssue(inputOf(p), inputOf(data.latest))) { message.value = reason('QUOTE_PREVIEW_CHANGED'); return }
    const i: IssuePending = { quoteId: root(), versionNo: props.number, controlTag: p.controlTag,
      key: crypto.randomUUID(), stamp: owner.value, input: inputOf(p), sent: true, status: 'UNKNOWN' }
    localStorage.setItem(slot(), JSON.stringify(i))
    pending.value = i
    await send(i, seq, true)
  }))
}
async function check(i: IssuePending, seq: number, mode: 'read' | 'retry' | 'end') {
  let v: IssueCheck
  try { v = (await http.post<never, QuoteReply<IssueCheck>>(path() + '/check', i.input, config(i))).data }
  catch (error) { if (current(seq)) message.value = reason(failure(error)?.code ?? ''); return }
  if (!current(seq) || !sameRecord(i)) return
  if (v?.knowledge === 'REGISTERED' && v.result && !v.attempt && !v.reason && show(i, v.result)) {
    if (mode === 'read') await lock(seq, async () => clear(i))
    else clear(i)
    return
  }
  if (!v?.attempt || v.result != null || !issueMatches(i, v.attempt, owner.value, root(), props.number) ||
    !(v.knowledge === 'NOT_OBSERVED' && v.reason == null || v.knowledge === 'CONFLICT' && v.reason === 'COMMAND_KEY_REUSED' ||
      v.knowledge === 'REJECTED' && typeof v.reason === 'string' && !!v.reason.trim() && v.reason !== 'COMMAND_KEY_REUSED')) {
    message.value = unknown
    return
  }
  conflict.value = v.knowledge === 'CONFLICT'
  checked.value = true
  if (mode === 'end') { clear(i); message.value = '核对时未登记本次签发，已结束本次请求'; return }
  if (mode === 'retry' && !props.historical && v.knowledge === 'NOT_OBSERVED') { await send(i, seq, false); return }
  message.value = v.reason ? (Object.hasOwn(reasons, v.reason) ? reason(v.reason) : '本次条件不满足，请核对来源后重试或结束')
    : '尚未查到签发登记，请按原编号重试或再次核对后结束'
}
function recover() {
  const i = pending.value
  if (!i) return
  return run(async seq => {
    checked.value = false
    let v: Issued
    try { v = (await http.get<never, QuoteReply<Issued>>('/main/v1/quotations/commands/' + i.key, { transformResponse })).data }
    catch (error) {
      if (!current(seq) || !sameRecord(i)) return
      const f = failure(error)
      if (f?.status === 404 && f.code === 'RESOURCE_NOT_FOUND') await check(i, seq, 'read')
      else message.value = unknown
      return
    }
    if (current(seq) && sameRecord(i) && show(i, v)) await lock(seq, async () => clear(i))
  })
}
function resume(end: boolean) {
  const i = pending.value
  if (i && checked.value) return run(seq => lock(seq, async () => {
    if (sameRecord(i)) await check(i, seq, end ? 'end' : 'retry')
  }))
}
function history() {
  return run(async seq => {
    try {
      const { data } = await http.post<never, QuoteReply<PublicDocument[]>>(api() + '/history/query',
        { versionNo: props.number }, { transformResponse })
      if (!current(seq)) return
      if (!Array.isArray(data) || data.length > 1 || data.some(d => !validPublic(d, root(), props.number))) throw Error()
      if (!data.length) { message.value = reason('DOCUMENT_NOT_REGISTERED'); return }
      published.value = data[0]
      emit('issued')
    } catch { if (current(seq)) message.value = '签发历史查询失败，请核对权限后重试' }
  })
}
function download() {
  const item = published.value
  if (!item) return
  return run(async seq => {
    const address = api() + '/documents/' + item.documentId
    try {
      const { data } = await http.get<never, QuoteReply<DocumentAccess>>(address, { transformResponse })
      if (!current(seq) || published.value !== item) return
      const d = data?.document
      if (!validPublic(d, root(), props.number) || id(d.documentId) !== id(item.documentId) || d.issuedAt !== item.issuedAt ||
        d.sha256 !== item.sha256 || d.byteLength !== item.byteLength || typeof data.ticket !== 'string' || !data.ticket.trim() ||
        !(Date.parse(data.expiresAt) > Date.now())) throw Error()
      const pdf = await http.post<never, ArrayBuffer>(address + '/download', { ticket: data.ticket }, {
        responseType: 'arraybuffer', transformResponse: (bytes: ArrayBuffer, headers: Record<string, unknown>) => {
          if (!noStore(headers['cache-control']) || headers['content-type'] !== 'application/pdf') throw Error()
          return bytes
        } })
      const hash = await crypto.subtle.digest('SHA-256', pdf)
      const sha = Array.from(new Uint8Array(hash), x => x.toString(16).padStart(2, '0')).join('')
      if (!current(seq) || published.value !== item) return
      if (pdf.byteLength !== item.byteLength || sha !== item.sha256) throw Error()
      const link = document.createElement('a')
      link.href = URL.createObjectURL(new Blob([pdf], { type: 'application/pdf' }))
      link.download = '报价单-' + d.documentId + '.pdf'
      link.click()
      setTimeout(() => URL.revokeObjectURL(link.href), 30000)
    } catch (error) {
      if (current(seq)) message.value = failure(error)?.code === 'DOCUMENT_NOT_REGISTERED' ? reason('DOCUMENT_NOT_REGISTERED') : unavailable
    }
  })
}
</script>
