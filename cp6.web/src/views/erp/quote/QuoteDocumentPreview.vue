<template>
  <p v-if="blocked" role="status">{{ t('请恢复浏览器存储并刷新页面，原编号将保留') }}</p>
  <section v-else-if="visible" class="document"
    :data-document-history="historicalVersion" :aria-label="t('报价文件预览')">
    <h4>{{ t('报价文件预览') }} · {{ t('版本') }} {{ number() }}
      <template v-if="historicalVersion"> · {{ t('历史版本，仅可查回') }}</template>
    </h4>
    <template v-if="pending">
      <p>{{ t('预览请求编号') }} <code>{{ pending.key }}</code></p>
      <button type="button" data-document-recover :disabled="busy" @click="recover">{{ t('查回预览') }}</button>
      <button v-if="checked && !conflict && !historicalVersion" type="button" data-document-retry :disabled="busy" @click="resume(false)">{{ t('按原编号重试') }}</button>
      <button v-if="checked" type="button" data-document-end :disabled="busy" @click="resume(true)">{{ t('再次核对并结束') }}</button>
    </template>
    <template v-else-if="!historicalVersion && !issued">
      <button type="button" data-template-query :disabled="busy" @click="query">{{ t('查询获准模板') }}</button>
      <template v-if="catalog?.templates.length">
        <label>{{ t('报价模板') }}
          <select v-model="choice" data-template-select :disabled="busy">
            <option value="">{{ t('请选择') }}</option>
            <option v-for="(option,index) in catalog.templates" :key="option.templateDigest" :value="String(index)">
              {{ option.templateId }} · {{ option.version }} · {{ option.locale }}
            </option>
          </select>
        </label>
        <button type="button" data-generate-document :disabled="busy || !selected" @click="generate">{{ t('生成预览') }}</button>
      </template>
    </template>
    <p v-if="plan && !issued" data-document-plan>
      <strong>{{ t('预览件，尚未签发') }}</strong>
      {{ plan.request.template.templateId }} · {{ plan.request.template.version }} · {{ plan.request.template.locale }}
      · {{ plan.byteLength }} {{ t('字节') }} · {{ t('到期时间') }} {{ new Date(plan.expiresAt).toLocaleString() }}
    </p>
    <p v-if="message" role="status">{{ t(message) }}</p>
    <QuoteIssuedDocument :head="head" :number="number()" :plan="historicalVersion || pending ? undefined : plan"
      :historical="!!historicalVersion" @issued="onIssued" />
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import QuoteIssuedDocument from './QuoteIssuedDocument.vue'
import http from '@/api/http'
import { AUTH_EVENT } from '@/auth/identity'
import type { QuoteReceipt, QuoteReply } from './formalQuoteContract'
import { id } from './formalQuoteChecks'
import { accepts, matchesAttempt, previewPrefix, quoteOwner, samePrevious, sameTemplate, useQuoteIdentity, validCatalog, validPending } from './quoteDocument'
import type { Answer, Catalog, Pending, Preview } from './quoteDocument'

const props = defineProps<{ head: QuoteReceipt; historicalVersion?: number }>()
const { t } = useI18n()
const { blocked, identityStamp } = useQuoteIdentity()
const stamp = identityStamp() || ''
const root = () => id(props.head.quoteId) ?? ''
const owner = computed(() => quoteOwner(props.head))
const number = () => props.historicalVersion ?? props.head.versionNo
const api = () => '/main/v1/quotations/' + root()
const slot = () => previewPrefix(owner.value, root()) + number()
const clone = <T,>(v: T): T => JSON.parse(JSON.stringify(v))
const visible = ref(true)
const busy = ref(false)
const checked = ref(false)
const conflict = ref(false)
const message = ref('')
const pending = ref<Pending>()
const catalog = ref<Catalog>()
const choice = ref('')
const selected = computed(() => choice.value === '' ? undefined : catalog.value?.templates[Number(choice.value)])
const plan = ref<Preview>()
const issued = ref(false)
function onIssued() {
  issued.value = true
  generation++
  busy.value = false
  reset()
  message.value = ''
  sessionStorage.removeItem(slot())
}
let generation = 0
let timer: ReturnType<typeof setTimeout> | undefined
let alive = true
const current = (seq: number) => alive && visible.value && !!owner.value && !!stamp && stamp === identityStamp() && seq === generation
const unknown = '预览结果未确认，请保留原编号并查回'
const storageError = '本机记录不可用，请恢复浏览器存储并核对原编号'
const lockError = '页面锁不可用，请在支持页面锁的安全浏览器中办理'
const reasons: Record<string, string> = {
  QUOTE_COMMAND_INVALID: '请求内容无效，请重新选择报价模板',
  QUOTE_TEMPLATE_CHANGED: '模板已变更，请重新查询获准模板',
  QUOTE_TEMPLATE_INVALID: '模板规格或字体原件不符合要求，请联系模板管理员',
  QUOTE_FONT_GLYPH_MISSING: '模板字体缺少所需字符，请选择其他模板',
  QUOTE_FONT_CAPACITY_EXCEEDED: '预览服务字体容量已满，请改用已加载的模板或联系管理员',
  QUOTE_DOCUMENT_INCOMPLETE: '封存内容不完整，请核对报价',
  QUOTE_EXPIRED: '报价已过期，请核对当前版本',
  QUOTE_PREVIEW_CHANGED: '已有其他预览，请刷新模板和预览信息',
  QUOTE_PREVIEW_EXPIRED: '预览已过期，请重新查询模板',
  QUOTE_STALE: '报价已修改，请重新读取当前版',
  SUBMIT_ESTIMATE_UNAVAILABLE: '暂不支持估算附件，请仅生成报价单',
  COMMAND_KEY_REUSED: '原编号已用于其他请求，请保留编号核对原件',
  TECHNICAL_RETRY: '本次已回滚，请查回后按原编号重试',
  RESOURCE_NOT_FOUND: '请核对报价及读取权限，保留原编号再查回',
}
const reason = (code: string) => Object.hasOwn(reasons, code) ? reasons[code]! : unknown
function show(value?: Preview | null) {
  clearTimeout(timer)
  plan.value = value ?? undefined
  if (value) timer = setTimeout(() => {
    plan.value = undefined
    message.value = reason('QUOTE_PREVIEW_EXPIRED')
  }, Math.max(0, Date.parse(value.expiresAt) - Date.now()))
}
function read() {
  const raw = localStorage.getItem(slot())
  if (!raw) return undefined
  const value = JSON.parse(raw) as Pending
  if (!validPending(value, owner.value, root(), number())) throw Error(storageError)
  return value
}
function unchanged(i?: Pending) {
  if (JSON.stringify(read()) === JSON.stringify(i)) return true
  sync()
  return false
}
function reset() {
  catalog.value = undefined
  choice.value = ''
  checked.value = false
  show()
}
function sync() {
  generation++
  issued.value = false
  reset()
  pending.value = undefined
  busy.value = false
  message.value = ''
  visible.value = !!owner.value && !!stamp && stamp === identityStamp()
  if (!visible.value) return
  try {
    pending.value = read()
    if (!props.historicalVersion && !pending.value && sessionStorage.getItem(slot()) === props.head.eTag) void query()
  } catch { message.value = storageError }
}
function changed(e: StorageEvent) { if (!e.key || e.key === slot() || stamp !== identityStamp()) sync() }
watch([owner, root, number, () => props.head.eTag, () => props.head.phase], sync, { flush: 'sync' })
onMounted(() => { sync(); window.addEventListener(AUTH_EVENT, sync); window.addEventListener('storage', changed) })
onBeforeUnmount(() => {
  alive = false
  clearTimeout(timer)
  window.removeEventListener(AUTH_EVENT, sync)
  window.removeEventListener('storage', changed)
})
async function run(work: (seq: number) => Promise<void>) {
  if (busy.value || !current(generation)) return
  const seq = ++generation
  busy.value = true
  message.value = ''
  try { await work(seq) }
  catch { if (current(seq)) message.value = storageError }
  finally { if (current(seq)) busy.value = false }
}
async function locked(seq: number, work: () => Promise<void>) {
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
const noStore = (v: unknown) => typeof v === 'string' && v.split(',').some(s => s.trim().toLowerCase() === 'no-store')
// http 拦截器只把正文交给调用方。在转换响应时先核对缓存指令。
function transformResponse(raw: string, headers: Record<string, unknown>) {
  if (!noStore(headers['cache-control'])) throw Error(unknown)
  return JSON.parse(raw)
}
async function load(seq: number) {
  const tag = props.head.eTag
  try {
    const { data } = await http.post<never, QuoteReply<Catalog>>(api() + '/document-templates/query',
      { versionNo: number() }, { headers: { 'If-Match': tag }, transformResponse })
    if (current(seq) && validCatalog(data, root(), number(), tag)) return data
  } catch { /* 查询失败不替换目录。 */ }
  if (current(seq)) message.value = '模板查询失败，请核对权限、版本和模板来源后重试'
}
function apply(c: Catalog) {
  catalog.value = c
  choice.value = ''
  show(c.latest)
  if (!c.templates.length) message.value = '当前没有获准模板，请联系模板管理员'
}
function query() {
  return run(async seq => {
    reset()
    const c = await load(seq)
    if (current(seq) && c && unchanged()) apply(c)
  })
}
function clear(i: Pending) {
  if (!unchanged(i)) return
  localStorage.removeItem(slot())
  pending.value = undefined
  checked.value = false
}
function accept(i: Pending, answer: Answer) {
  if (!accepts(i, answer, owner.value, root(), number())) return false
  if (answer.knowledge === 'EXPIRED') {
    show()
    message.value = reason('QUOTE_PREVIEW_EXPIRED')
  } else {
    show(answer.plan)
    if (!props.historicalVersion) sessionStorage.setItem(slot(), props.head.eTag)
  }
  return true
}
function failure(error: unknown) {
  const r = (error as { response?: { status: number; headers?: Record<string, unknown>
    data?: { code?: string | number; message?: string } } })?.response
  if (!r || !noStore(r.headers?.['cache-control']) || !r.data || !Object.hasOwn(r.data, 'code')) return
  const code = r.status === 404 && r.data.code === 404 && r.data.message === 'RESOURCE_NOT_FOUND' ? r.data.message : r.data.code
  if (typeof code !== 'string' || !code.trim()) return
  return { code, refused: [400, 412, 422].includes(r.status) && Object.hasOwn(reasons, code) ||
    r.status === 409 && ['QUOTE_TEMPLATE_CHANGED', 'QUOTE_PREVIEW_CHANGED', 'QUOTE_EXPIRED', 'QUOTE_PREVIEW_EXPIRED'].includes(code) }
}
function request(i: Pending, check: boolean) {
  if (props.historicalVersion && !check) throw Error(unknown)
  return http.post<never, QuoteReply<Answer>>(api() + '/versions/' + i.versionNo + '/issue-preview' + (check ? '/check' : ''),
    clone(i.input), { headers: { 'If-Match': i.controlTag, 'Idempotency-Key': i.key }, transformResponse })
}
async function send(i: Pending, seq: number, first: boolean) {
  checked.value = false
  let answer: QuoteReply<Answer>
  try { answer = await request(i, false) }
  catch (error) {
    if (!current(seq) || !unchanged(i)) return
    const refusal = failure(error)
    message.value = refusal ? reason(refusal.code) : unknown
    if (first && refusal?.refused) clear(i)
    return
  }
  if (!current(seq) || !unchanged(i)) return
  if (accept(i, answer.data)) clear(i)
  else message.value = unknown
}
function generate() {
  const option = selected.value
  const previous = catalog.value
  if (!option || !previous) return
  return run(seq => locked(seq, async () => {
    if (!unchanged()) return
    const c = await load(seq)
    if (!current(seq) || !unchanged() || !c) return
    if (previous.controlTag !== c.controlTag || !samePrevious(previous.previousPlanId, c.previousPlanId) ||
        !c.templates.some(t => sameTemplate(t, option))) {
      apply(c)
      message.value = '模板或预览已变化，请重新选择'
      return
    }
    const i: Pending = { stamp: owner.value, quoteId: root(), versionNo: number(), controlTag: c.controlTag, key: crypto.randomUUID(),
      status: 'UNKNOWN', sent: true, input: { template: clone(option), previousPlanId: c.previousPlanId ?? null, submitEstimate: false } }
    if (!validPending(i, owner.value, root(), number())) return
    localStorage.setItem(slot(), JSON.stringify(i))
    pending.value = i
    reset()
    await send(i, seq, true)
  }))
}
async function inspect(i: Pending, seq: number, action: 'check' | 'retry' | 'end') {
  if (!unchanged(i)) return
  checked.value = false
  let answer: Answer
  try { answer = (await request(i, true)).data }
  catch (error) {
    if (current(seq) && unchanged(i)) message.value = reason(failure(error)?.code ?? '')
    return
  }
  if (!current(seq) || !unchanged(i)) return
  if (accept(i, answer)) {
    if (action === 'check') {
      message.value ||= '已查回预览，等待页面锁释放后清除编号'
      await locked(seq, async () => { clear(i); if (plan.value) message.value = '' })
    } else clear(i)
    return
  }
  if (!matchesAttempt(i, answer)) {
    message.value = unknown
    return
  }
  conflict.value = answer.knowledge === 'CONFLICT'
  if (action === 'end') {
    clear(i)
    message.value = props.historicalVersion ? '本次预览已结束' : '本次预览已结束，可以重新选择模板'
  } else if (action === 'retry' && !conflict.value) await send(i, seq, false)
  else {
    checked.value = true
    message.value = props.historicalVersion ? '旧版未查到匹配的登记，请再次核对后结束' :
      answer.reason ? reason(answer.reason) : '尚未查到登记，可以按原编号重试或再次核对并结束'
  }
}
function recover() {
  const i = pending.value && clone(pending.value)
  if (i) return run(seq => inspect(i, seq, 'check'))
}
function resume(end: boolean) {
  const i = pending.value && clone(pending.value)
  if (i && checked.value) return run(seq => locked(seq, () => inspect(i, seq, end ? 'end' : 'retry')))
}
</script>

<style scoped>
.document { flex-basis: 100%; display: flex; flex-wrap: wrap; align-items: center; gap: .6rem; }
.document h4, .document p { flex-basis: 100%; margin: 0; }
.document select, .document button { padding: .35rem .55rem; font: inherit; }
.document code { overflow-wrap: anywhere; }
</style>
