<template>
  <section aria-label="SPACE 整组采用" class="adoption">
    <header>
      <strong>布局发布收件箱</strong>
      <button data-test="inbox" :disabled="busy || damaged" @click="load(1)">读取整组发布</button>
    </header>
    <p v-if="notice" role="alert">{{ notice }}</p>
    <details v-if="!pending && !damaged">
      <summary>按已知操作号查回</summary>
      <form @submit.prevent="lookup">
        <label>原操作号 <input v-model.trim="operation" data-test="operation" autocomplete="off" /></label>
        <button data-test="lookup" :disabled="busy || !masterUuid(operation)">查回原件</button>
      </form>
    </details>
    <template v-if="pending">
      <p v-if="recovery === 'DENIED'">{{ tOr(i18n.global, 'SPACE_ADOPTION_ACTION_DENIED', errors.SPACE_ADOPTION_ACTION_DENIED!) }}</p>
      <p v-else-if="recovery === 'RETRY'">服务端已核实原操作未登记，可以按原内容重试或结束这次操作。</p>
      <p v-else-if="recovery === 'RESOLVE'">当前无法读取原操作。可用原编号和原内容核对登记情况，核对不会提交采用。</p>
      <p v-else>{{ pending.state === 'UNKNOWN' ? '结果未确认，请按原键查回。' : '操作已回滚，可以用原键重试。' }}</p>
      <span>{{ actions[pending.command.step.kind] }} · 原操作号 </span>
      <code>{{ pending.command.operationId }}</code>
      <button data-test="recover" :disabled="busy" @click="recover">查回原操作</button>
      <button v-if="recovery === 'RESOLVE'" data-test="resolve" :disabled="busy" @click="resolveRegistration">核对登记情况</button>
      <button v-else-if="canRetry" data-test="retry" :disabled="busy" @click="send(pending)">原键重试</button>
      <button v-if="unregistered" data-test="end" :disabled="busy" @click="endUnregistered">结束这次未登记的操作</button>
      <p v-else>核实前可以查看其他发布，暂不能提交新操作。若持续无法核实，请保留原操作号并联系管理员。</p>
    </template>
    <template v-if="ids">
      <p v-if="!ids.length">本页没有已接收的发布。</p>
      <div v-for="id in ids" :key="id" class="entry">
        <code>{{ id }}</code>
        <button data-test="precheck" :disabled="busy || pending?.command.canonicalId.toLowerCase() === id.toLowerCase()" @click="read(id)">整组前检</button>
      </div>
      <button v-if="page > 1" :disabled="busy" @click="load(page - 1)">上一页</button>
      <button v-if="ids.length === 50" :disabled="busy" @click="load(page + 1)">下一页</button>
    </template>
    <article v-if="view">
      <h4>{{ view.plan.publicationRef }} · {{ view.plan.publicationVersion }}</h4>
      <p>运输已接收 · {{ states[view.state] }} · {{ post[view.postCommit] }}</p>
      <p>运行状态未证，当前结果不授予作业资格。</p>
      <p>布局 {{ view.plan.layout }} · 基准 {{ view.plan.baseLayout }} · {{ view.plan.kind === 'DELTA' ? '增量' : '完整快照' }}</p>
      <p>前检：{{ checks[view.check] }} · 共 {{ view.plan.members.length }} 个成员</p>
      <details>
        <summary>发布、前检与原件定位</summary>
        <p>目标 {{ view.plan.definition.id }} · 定义版本 {{ view.plan.definition.version }}</p>
        <p>站点 {{ view.plan.site.id }} · 前检 {{ view.plan.precheckId }}</p>
        <p>消费原键 {{ view.plan.consumerOperationId }} · 整组编号 {{ view.plan.canonicalId }}</p>
        <p>语义摘要 {{ view.plan.semanticDigest }}</p>
      </details>
      <div class="grid">
        <table>
          <thead><tr><th>源库位与版本</th><th>作业库位</th><th>父库位</th><th>目录变更</th></tr></thead>
          <tbody>
            <tr v-for="line in view.plan.members" :key="line.sourceId">
              <td>{{ line.code }} · {{ line.revision }}<small>{{ line.sourceId }}</small></td>
              <td>{{ line.mode === 'CREATE' ? '新建隔离草稿 ' + line.plannedCode + ' · 第 ' + line.level + ' 级' : '保留原库位和控制' }}
                <small>{{ line.locationId }}</small></td>
              <td>{{ line.parentId ?? (line.mode === 'CREATE' ? '仓库根' : '保持原状') }}</td>
              <td>{{ changes[line.change] }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <p v-if="view.receipt">采用回执 {{ view.receipt.reference.id }} · 写集摘要 {{ view.receipt.writeSetDigest }}</p>
      <p v-if="view.closure">封闭回执 {{ view.closure.id }}</p>
      <p v-if="view.command">原操作 {{ view.command.operationId }}</p>
      <button v-if="!pending && view.next" data-test="next" :disabled="busy" @click="submit(view.next)">{{ actions[view.next.kind] }}</button>
      <button v-if="!pending && view.abandon" data-test="abandon" :disabled="busy" @click="abandon(view.abandon)">放弃并永久封闭</button>
      <button :disabled="busy" @click="read(view.plan.canonicalId)">重新核对</button>
    </article>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import http from '@/api/http'
import { identityStamp, AUTH_EVENT } from '@/auth/identity'
import { masterUuid } from '@/types/wms/warehouseOwner'
import i18n from '@/i18n'
import { tOr } from '@/i18n/tOr'
import { matches, matchesRegistration, noStore, validPending, validView, type AdoptionView, type Pending, type Registration, type Step } from './spaceAdoption'

const props = defineProps<{ warehouseId: string }>()
const states = { OPEN: '尚未采用', PREPARING: '保护准备中', READY: '等待原步骤继续', APPLIED: '已采用', SEALED_NO_EFFECT: '已永久封闭，未采用' }
const post = { NONE: '暂无收尾任务', CONFIRM_PENDING: '待确认', CONFIRMED: '已确认', RELEASE_PENDING: '待释放保护', RELEASED: '保护已释放' }
const checks = { READY: '完整', STALE: '原前驱已变化，不能继续采用', PARTIAL_LEGACY: '旧目录已部分写入，须先对账', MISSING_FROM_SNAPSHOT: '快照缺项，待来源核实', INCOMPLETE_TARGET: '整组范围不完整' }
const changes = { INSERT: '新建隔离目录', UPDATE: '更新目录', CHECK: '保持原状', LEGACY: '旧目录待核', MISSING: '快照缺项' }
const actions = { ADOPT: '确认整组采用', CONTINUE_BUSINESS: '继续原采用', LOOKUP_PROTECTION: '查回原保护', CONFIRM_COMMITTED: '补发原确认', RELEASE_SEALED: '释放原保护', ABANDON: '放弃并永久封闭' }
const errors: Record<string, string> = {
  RECOVERY_VERSION_STALE: '原步骤已变化，请重新核对后选择允许的步骤。',
  ALREADY_APPLIED: '发布已采用，无法放弃，请重新核对。',
  SPACE_ADOPTION_LOOKUP_REQUIRED: '原操作已登记，后续步骤需要按原号查回。',
  STALE_PREDECESSOR: '原前驱已变化，请重新核对目录。',
  SPACE_TARGET_STALE: '目标定义或成员依据已变化，请重新核对。',
  SPACE_ADOPTION_CONFLICT: '提交内容与原件冲突，请核实原发布。',
  SPACE_ADOPTION_OVERLAP: '共享范围已有未完成的操作或尚未获准分区。请先处理已有操作，或选择其他发布。',
  SPACE_ADOPTION_ACTION_DENIED: '服务端已核实原操作未登记。当前没有权限执行这一步。可在权限恢复后重新查回并核对，或结束本次操作，办理其他有权执行的步骤。',
  SPACE_TARGET_NOT_FOUND: '当前无法读取这份原件。',
  TECHNICAL_RETRY: '本次请求已确认回滚，请用原键重试。',
  SPACE_ADOPTION_SOURCE_UNAVAILABLE: '尚未配置发布来源，本次未执行。来源就绪后可用原键重试。',
  SPACE_ADOPTION_UNPROVEN: '无法核实来源或保护，请先查回原操作。'
}
type Response<T> = { code: number; data: T }
type Inbox = { warehouseId: string; page: number; ids: string[] }
const ids = ref<string[] | null>(null), page = ref(1), busy = ref(false), notice = ref(''), damaged = ref(false)
const operation = ref('')
const pending = shallowRef<Pending | null>(null), view = shallowRef<AdoptionView | null>(null)
// 未登记的核对结果仅供当前页面使用。刷新后仍先走原键查询。
const recovery = ref<'LOOKUP' | 'RESOLVE' | 'RETRY' | 'DENIED'>('LOOKUP')
const unregistered = computed(() => recovery.value === 'RETRY' || recovery.value === 'DENIED')
const canRetry = computed(() => recovery.value === 'RETRY'
  || recovery.value === 'LOOKUP' && pending.value?.state === 'ROLLED_BACK')
const config = { handleErrorLocally: true, transformResponse: [noStore] }
const root = () => '/wms/warehouse/' + props.warehouseId + '/space-adoptions-v1'
const storage = () => 'cp6.wms.adoption.v1.' + props.warehouseId.toLowerCase()
let sequence = 0, identity = identityStamp()

function reset() {
  sequence++; busy.value = false; notice.value = ''; view.value = null; pending.value = null
  recovery.value = 'LOOKUP'
  ids.value = null; page.value = 1; damaged.value = false; operation.value = ''
  identity = identityStamp()
  try {
    const value = sessionStorage.getItem(storage())
    if (!value) return
    const prior = JSON.parse(value) as Pending
    if (prior.stamp !== identity) { sessionStorage.removeItem(storage()); return }
    if (!validPending(prior, props.warehouseId)) throw new Error()
    pending.value = prior
  } catch { damaged.value = true; notice.value = '无法核实本页保存的原操作，请保留现场并联系管理员。' }
}
function identityChanged() { if (identityStamp() !== identity) reset() }
function offline() {
  if (!pending.value) return
  // 断网前发出的请求即使在重新联网后才返回，也不能恢复旧结论或清号。
  sequence++
  busy.value = false
  recovery.value = 'LOOKUP'
  notice.value = '连接中断，已保留原操作。请联网后重新查回。'
}
function checkOnline() {
  if (navigator.onLine) return true
  offline()
  return false
}
watch(operation, () => {
  sequence++; busy.value = false; view.value = null; notice.value = ''
}, { flush: 'sync' })
watch(() => props.warehouseId, reset, { immediate: true, flush: 'sync' })
window.addEventListener(AUTH_EVENT, identityChanged)
window.addEventListener('storage', identityChanged)
window.addEventListener('offline', offline)
onBeforeUnmount(() => {
  sequence++
  window.removeEventListener(AUTH_EVENT, identityChanged)
  window.removeEventListener('storage', identityChanged)
  window.removeEventListener('offline', offline)
})

function persist(value: Pending | null) {
  if (value) sessionStorage.setItem(storage(), JSON.stringify(value))
  else sessionStorage.removeItem(storage())
  pending.value = value
  recovery.value = 'LOOKUP'
}

async function run<T>(request: () => Promise<T>, accept: (result: T) => void, intent?: Pending | 'lookup') {
  if (busy.value || damaged.value || !masterUuid(props.warehouseId) || identityStamp() !== identity) return
  if (pending.value && !checkOnline()) return
  const stamp = identity, warehouse = props.warehouseId, seq = ++sequence
  const current = () => sequence === seq && stamp === identityStamp() && warehouse === props.warehouseId
  busy.value = true; notice.value = ''
  try {
    // 其他读取、重新查回和重送都会使上次核对的未登记证明失效。
    if (unregistered.value) recovery.value = 'LOOKUP'
    if (intent) {
      view.value = null
      if (intent === 'lookup') recovery.value = 'LOOKUP'
      else persist({ ...intent, state: 'UNKNOWN' })
    }
    const result = await request()
    if (current() && (!pending.value || checkOnline())) accept(result)
  } catch (error: any) {
    if (!current() || pending.value && !checkOnline()) return
    const status = error?.response?.status
    const code = error?.response?.data?.message
    const known = typeof code === 'string' && Object.hasOwn(errors, code)
    const rollback = status === 503 && ['TECHNICAL_RETRY', 'SPACE_ADOPTION_SOURCE_UNAVAILABLE'].includes(code)
    if (intent === 'lookup' && status === 404) recovery.value = 'RESOLVE'
    if (intent && intent !== 'lookup' && pending.value && rollback) persist({ ...intent, state: 'ROLLED_BACK' })
    if (status === 401 || status === 403 || status === 404) ids.value = null
    view.value = null
    notice.value = rollback && (!intent || intent === 'lookup') ? '本次读取未完成，请稍后重试。'
      : known ? tOr(i18n.global, code, errors[code])
      : pending.value ? '结果尚未核实，已保留原操作。' : '无法完成操作，请核对当前仓库、权限和前检结果。'
  } finally { if (current()) busy.value = false }
}

function load(n: number) {
  view.value = null; ids.value = null
  return run(() => http.get<unknown, Response<Inbox>>(root(), { ...config, params: { page: n } }), response => {
    const v = response.data
    if (response.code !== 0 || v.page !== n || !masterUuid(v.warehouseId) || v.warehouseId.toLowerCase() !== props.warehouseId.toLowerCase()
      || !Array.isArray(v.ids) || v.ids.length > 50 || !v.ids.every(masterUuid)
      || new Set(v.ids.map(x => x.toLowerCase())).size !== v.ids.length) throw new Error()
    ids.value = v.ids; page.value = n
  })
}
function read(id: string) {
  if (pending.value?.command.canonicalId.toLowerCase() === id.toLowerCase()) return
  view.value = null
  return run(() => http.get<unknown, Response<AdoptionView>>(root() + '/' + id + '/precheck', config), response => {
    if (response.code !== 0 || !validView(response.data, props.warehouseId, id) || response.data.command != null) throw new Error()
    view.value = response.data
  })
}
function accept(p: Pending, response: Response<AdoptionView>) {
  if (response.code !== 0 || !matches(p, response.data)) throw new Error()
  persist(null)
  view.value = response.data
}
function submit(step: Step) {
  const v = view.value
  if (!v || pending.value || busy.value) return
  const command = { operationId: crypto.randomUUID(), canonicalId: v.plan.canonicalId, semanticDigest: v.plan.semanticDigest, step, etag: v.etag }
  return send({ command, original: v, stamp: identityStamp(), state: 'UNKNOWN' })
}
function abandon(step: Step) {
  if (window.confirm('永久封闭后，当前发布及全部别名都不能再次采用。确认放弃？')) return submit(step)
}
function postOriginal<T>(p: Pending, action: 'commands' | 'resolve') {
  const c = p.command
  return http.post<unknown, Response<T>>(root() + '/' + c.canonicalId + '/' + action, c,
    { ...config, headers: { 'Idempotency-Key': c.operationId, 'If-Match': c.etag } })
}
function send(p: Pending) {
  if (!validPending(p, props.warehouseId) || p.stamp !== identityStamp()) return
  if (pending.value && (pending.value !== p || !canRetry.value)) return
  return run(() => postOriginal<AdoptionView>(p, 'commands'), response => accept(p, response), p)
}
function recover() {
  const p = pending.value
  if (!p || p.stamp !== identityStamp()) return
  return run(() => http.get<unknown, Response<AdoptionView>>(root() + '/operations/' + p.command.operationId, config),
    response => accept(p, response), 'lookup')
}
async function registrationOf(p: Pending) {
  const response = await postOriginal<Registration>(p, 'resolve')
  if (response.code !== 0 || !matchesRegistration(p, response.data)) throw new Error()
  return response.data
}
function resolveRegistration() {
  const p = pending.value
  if (!p || recovery.value !== 'RESOLVE' || p.stamp !== identityStamp() || !validPending(p, props.warehouseId)) return
  view.value = null
  return run(() => registrationOf(p), reply => {
    if (reply.registration === 'NOT_REGISTERED') {
      recovery.value = reply.reason === 'SPACE_ADOPTION_ACTION_DENIED' ? 'DENIED' : 'RETRY'
      return
    }
    persist(null)
    if (reply.registration === 'REGISTERED') view.value = reply.result!
    else notice.value = '原操作在登记前被拒绝。' + tOr(i18n.global, reply.reason!, errors[reply.reason!])
  })
}
async function endUnregistered() {
  const p = pending.value
  if (!p) return
  const proof = sequence
  const canEnd = () => sequence === proof && pending.value === p && unregistered.value && !busy.value
    && p.stamp === identityStamp() && validPending(p, props.warehouseId) && checkOnline()
  if (!canEnd()) return
  const confirmed = window.confirm('结束只会清除本页保存的原操作号。迟到的原请求仍可能生效，之后以服务端当前状态为准。确认结束？')
  if (!canEnd() || !confirmed) return

  // 浏览器可能仍报告在线。确认只授权结束未登记的操作，不能替代查回已变化的结果。
  let clearedAt: number | undefined
  await run(() => registrationOf(p), reply => {
    if (reply.registration !== 'NOT_REGISTERED') {
      notice.value = '登记情况已变化，已保留原操作。请重新查回。'
      return
    }
    try { persist(null) } catch {
      notice.value = '无法清除本页保存的原操作，请保留原操作号并联系管理员。'
      return
    }
    clearedAt = sequence
  })
  if (clearedAt === sequence) return read(p.command.canonicalId)
}
function lookup() {
  const id = operation.value.toLowerCase()
  if (pending.value || !masterUuid(id)) return
  view.value = null
  return run(() => http.get<unknown, Response<AdoptionView>>(root() + '/operations/' + id, config), response => {
    const v = response.data
    if (response.code !== 0 || !validView(v, props.warehouseId, v?.plan?.canonicalId)
      || v.command?.operationId.toLowerCase() !== id) throw new Error()
    view.value = v
  })
}
</script>

<style scoped>
.adoption { margin: 1rem 0; padding: 1rem; border: 1px solid var(--el-border-color); border-radius: 6px; overflow-wrap: anywhere; }
header, .entry { display: flex; gap: .8rem; align-items: center; flex-wrap: wrap; margin-bottom: .5rem; }
input { width: min(23rem, 85%); padding: .45rem; border: 1px solid var(--el-border-color); color: inherit; background: inherit; }
button { padding: .45rem .8rem; border: 1px solid var(--el-color-primary); border-radius: 4px; background: var(--el-bg-color); color: var(--el-color-primary); cursor: pointer; margin: .25rem; }
button:disabled { opacity: .55; cursor: wait; }
button[data-test="next"] { background: var(--el-color-primary); color: white; }
.grid { overflow: auto; margin-block: .8rem; }
table { border-collapse: collapse; width: 100%; }
td, th { padding: .5rem; min-width: 9rem; text-align: left; border-bottom: 1px solid var(--el-border-color); }
small { display: block; color: var(--el-text-color-secondary); }
[role="alert"] { color: var(--el-color-danger); }
</style>
