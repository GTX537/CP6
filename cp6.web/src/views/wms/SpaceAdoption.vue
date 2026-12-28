<template>
  <section aria-label="SPACE 整组采用" class="adoption">
    <header>
      <strong>布局发布收件箱</strong>
      <button data-test="inbox" :disabled="busy || !owner" @click="load(1)">读取整组发布</button>
    </header>
    <p v-if="notice" role="alert">{{ notice }}</p>
    <button v-if="(!owner || legacyWarning || storageWarning) && !busy" data-test="reload" @click="reset()">重新核对身份和存储</button>
    <p v-if="legacyWarning" role="alert">{{ legacyWarning }}</p>
    <p v-if="storageWarning" role="alert">{{ storageWarning }}</p>
    <div v-for="[id, entry] in entries" :key="id">
      <button v-if="id !== selected" data-test="switch" :disabled="busy" @click="select(id)">
        查回其他未决操作 {{ entry.saved.command.operationId }}
      </button>
    </div>
    <details v-if="!pending && owner">
      <summary>按已知操作号查回</summary>
      <form @submit.prevent="lookup">
        <label>原操作号 <input v-model.trim="operation" data-test="operation" autocomplete="off" /></label>
        <button data-test="lookup" :disabled="busy || !masterUuid(operation)">查回原件</button>
      </form>
    </details>
    <template v-if="pending">
      <p v-if="verified">已核实原操作结果，原号尚未清除。请稍后重新查回以清档。</p>
      <p v-else-if="recovery === 'REJECTED'">核对时原操作在登记前被拒绝。此前有未明发送，请再次查回或确认结束。</p>
      <p v-else-if="recovery === 'DENIED'">{{ tOr(i18n.global, 'SPACE_ADOPTION_ACTION_DENIED', errors.SPACE_ADOPTION_ACTION_DENIED!) }}</p>
      <p v-else-if="recovery === 'RETRY'">服务端已核实原操作未登记。可按原内容重试或结束这次操作，重试时仍需核实来源和当前条件。</p>
      <p v-else-if="recovery === 'RESOLVE'">当前无法读取原操作。可用原编号和原内容核对登记情况，核对不会提交采用。</p>
      <p v-else>{{ recovery !== 'ROLLED_BACK' ? '结果未确认，请按原键查回。' : '操作已回滚，可以用原键重试。' }}</p>
      <span>{{ actions[pending.command.step.kind] }} · 原操作号 </span>
      <code>{{ pending.command.operationId }}</code>
      <button data-test="recover" :disabled="busy" @click="recover">查回原操作</button>
      <button v-if="recovery === 'RESOLVE'" data-test="resolve" :disabled="busy" @click="resolveRegistration">核对登记情况</button>
      <button v-else-if="canRetry" data-test="retry" :disabled="busy" @click="retry">原键重试</button>
      <button v-if="unregistered" data-test="end" :disabled="busy" @click="endUnregistered">结束这次未登记的操作</button>
      <p v-else-if="!verified">核实前可以办理其他发布。若持续无法核实，请保留原操作号并联系管理员。</p>
    </template>
    <template v-if="ids">
      <p v-if="!ids.length">本页没有已接收的发布。</p>
      <div v-for="id in ids" :key="id" class="entry">
        <code>{{ id }}</code>
        <button data-test="precheck" :disabled="busy" @click="read(id)">{{ entries.has(id.toLowerCase()) ? '查回原操作' : '整组前检' }}</button>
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
      <button v-if="canSubmit && view.next" data-test="next" :disabled="busy" @click="submit(view.next)">{{ actions[view.next.kind] }}</button>
      <button v-if="canSubmit && view.abandon" data-test="abandon" :disabled="busy" @click="abandon(view.abandon)">放弃并永久封闭</button>
      <button :disabled="busy" @click="read(view.plan.canonicalId)">重新核对</button>
    </article>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import http from '@/api/http'
import { identityStamp, AUTH_EVENT } from '@/auth/identity'
import { warehouseOwnerApi } from '@/api/wms/warehouseOwner'
import { checkMasterScope, masterUuid } from '@/types/wms/warehouseOwner'
import i18n from '@/i18n'
import { tOr } from '@/i18n/tOr'
import { frozenDigest, matchesSaved, noStore, registrationMatchesCommand, same, validPending, validView,
  type AdoptionView, type Command, type Registration, type SavedAdoption, type Step } from './spaceAdoption'
import { exclusive, migrateLegacy, readEntries, stored, storageMessage, StorageFailure, type Entry } from './spaceAdoptionRecovery'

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
const config = { handleErrorLocally: true, transformResponse: [noStore] }
const root = () => '/wms/warehouse/' + props.warehouseId + '/space-adoptions-v1'
const ids = ref<string[] | null>(null), page = ref(1), busy = ref(false), notice = ref(''), operation = ref('')
const view = shallowRef<AdoptionView | null>(null)
const owner = ref(''), storageWarning = ref('')
const legacyId = ref(''), legacyWarning = ref('')
const entries = shallowRef(new Map<string, Entry>())
const selected = ref('')
const pending = computed(() => entries.value.get(selected.value)?.saved)
const verified = computed(() => !!view.value?.command && !!pending.value
  && same(view.value.command, pending.value.command))
const canSubmit = computed(() => {
  const id = view.value?.plan.canonicalId.toLowerCase()
  return !!id && !entries.value.has(id) && legacyId.value !== id
})
const recovery = ref<'LOOKUP' | 'RESOLVE' | 'RETRY' | 'DENIED' | 'REJECTED' | 'ROLLED_BACK'>('LOOKUP')
const unregistered = computed(() => ['RETRY', 'DENIED', 'REJECTED'].includes(recovery.value))
const canRetry = computed(() => recovery.value === 'RETRY' || recovery.value === 'ROLLED_BACK')
const queryMessage = '查询失败，请检查网络与当前权限后重新读取或查回原操作。'
let proof: Registration | undefined
let sequence = 0, identity = ''
let release: (() => void) | undefined
type Active = () => boolean

function invalidate() {
  sequence++
  release?.()
  release = undefined
  busy.value = false
  proof = undefined
  recovery.value = 'LOOKUP'
}
function clearPanel() {
  invalidate()
  view.value = null
  ids.value = null
  page.value = 1
  operation.value = ''
  selected.value = ''
  entries.value = new Map()
  owner.value = ''
  notice.value = storageWarning.value = legacyId.value = legacyWarning.value = ''
}
function stamp() {
  try { return identityStamp() } catch {
    clearPanel()
    notice.value = storageMessage
    return ''
  }
}
function offline() {
  invalidate()
  notice.value = '连接中断，请联网后重新查回原操作。'
}
function online() {
  if (navigator.onLine) return true
  offline()
  return false
}
function identityChanged() {
  if (stamp() !== identity) void reset()
}
function storageChanged(event: StorageEvent) {
  if (stamp() !== identity || !event.key) return void reset()
  if (owner.value && event.key.startsWith(owner.value)) sync(event.key.slice(owner.value.length))
}
function sync(preferred = selected.value) {
  invalidate()
  view.value = null
  notice.value = ''
  try {
    const result = readEntries(owner.value)
    entries.value = result.entries
    storageWarning.value = result.damaged ? storageMessage : ''
    selected.value = entries.value.has(preferred) ? preferred : entries.value.keys().next().value ?? ''
    if (pending.value) void recover()
  } catch {
    clearPanel()
    notice.value = storageMessage
  }
}
async function reset() {
  clearPanel()
  identity = stamp()
  if (!identity || !masterUuid(props.warehouseId)) return
  const seq = sequence
  const active = () => seq === sequence && identity === stamp()
  busy.value = true
  try {
    const response = await warehouseOwnerApi.scope('locations')
    if (!active()) return
    if (response.code !== 0) throw new Error()
    const { tenantId, actorId } = checkMasterScope(response.data)
    const prefix = ['cp6.wms.adoption.v2', tenantId, actorId, props.warehouseId, ''].join(':').toLowerCase()
    let warning: string | undefined, blocked = ''
    try { warning = await migrateLegacy(prefix, props.warehouseId, identity, active, id => { blocked = id }) }
    catch { warning = storageMessage }
    if (!active()) return
    owner.value = prefix
    if (warning) {
      legacyId.value = blocked
      legacyWarning.value = '旧标签页原号尚未迁入，请保留本页并重新核对。' + warning
    }
    sync()
  } catch {
    if (active()) { busy.value = false; notice.value = queryMessage }
  }
}
watch(operation, () => {
  invalidate()
  view.value = null
  notice.value = ''
}, { flush: 'sync' })
watch(() => props.warehouseId, reset, { immediate: true, flush: 'sync' })
window.addEventListener(AUTH_EVENT, identityChanged)
window.addEventListener('storage', storageChanged)
window.addEventListener('offline', offline)
onBeforeUnmount(() => {
  invalidate()
  window.removeEventListener(AUTH_EVENT, identityChanged)
  window.removeEventListener('storage', storageChanged)
  window.removeEventListener('offline', offline)
})

function unchanged(id: string, active: Active) {
  if (!active()) return false
  if (stored(() => localStorage.getItem(owner.value + id)) === (entries.value.get(id)?.raw ?? null)) return true
  sync(id)
  notice.value = '其他窗口已更新原操作，请核对最新结果。'
  return false
}
function save(id: string, value?: SavedAdoption) {
  const next = new Map(entries.value)
  const key = owner.value + id
  if (value) {
    const raw = JSON.stringify(value)
    stored(() => localStorage.setItem(key, raw))
    next.set(id, { raw, saved: value })
    selected.value = id
  } else {
    stored(() => localStorage.removeItem(key))
    next.delete(id)
    selected.value = ''
  }
  entries.value = next
  recovery.value = 'LOOKUP'
}
async function locked(id: string, active: Active, action: () => Promise<void>) {
  const message = await exclusive(owner.value + id, active, async () => {
    if (!unchanged(id, active)) return
    // 换人、断网、切仓和卸载后即使旧网络请求不返回，也要让出浏览器锁。
    const cancelled = new Promise<void>(resolve => { release = resolve })
    await Promise.race([action(), cancelled])
  })
  if (message && active()) notice.value = message
}
async function run(action: (active: Active) => Promise<void>, resolving = false) {
  if (busy.value || !owner.value || identity !== stamp() || !online()) return
  const seq = ++sequence
  const active = () => seq === sequence && identity === stamp() && online()
  busy.value = true
  notice.value = ''
  view.value = null
  if (!resolving && recovery.value !== 'RESOLVE') recovery.value = 'LOOKUP'
  proof = undefined
  try { await action(active) }
  catch (error) {
    if (active()) notice.value = error instanceof StorageFailure ? storageMessage : queryMessage
  } finally {
    if (seq === sequence) { busy.value = false; release = undefined }
  }
}

function load(n: number) {
  ids.value = null
  return run(async active => {
    const response = await http.get<unknown, Response<Inbox>>(root(), { ...config, params: { page: n } })
    if (!active()) return
    const v = response.data
    if (response.code !== 0 || v.page !== n || !masterUuid(v.warehouseId) || v.warehouseId.toLowerCase() !== props.warehouseId.toLowerCase()
      || !Array.isArray(v.ids) || v.ids.length > 50 || !v.ids.every(masterUuid)
      || new Set(v.ids.map(x => x.toLowerCase())).size !== v.ids.length) throw new Error()
    ids.value = v.ids; page.value = n
  })
}
async function precheck(id: string) {
  const response = await http.get<unknown, Response<AdoptionView>>(root() + '/' + id + '/precheck', config)
  if (response.code !== 0 || !validView(response.data, props.warehouseId, id) || response.data.command != null) throw new Error()
  return response.data
}
function select(id: string) {
  if (busy.value) return
  selected.value = id
  return recover()
}
function read(id: string) {
  const canonical = id.toLowerCase()
  if (entries.value.has(canonical)) return select(canonical)
  return run(async active => {
    const latest = await precheck(id)
    if (unchanged(canonical, active)) view.value = latest
  })
}
function lookup() {
  const id = operation.value.toLowerCase()
  if (pending.value || !masterUuid(id)) return
  return run(async active => {
    const response = await http.get<unknown, Response<AdoptionView>>(root() + '/operations/' + id, config)
    if (!active()) return
    const v = response.data
    if (response.code !== 0 || !validView(v, props.warehouseId, v?.plan?.canonicalId)
      || v.command?.operationId.toLowerCase() !== id) throw new Error()
    view.value = v
  })
}
function postOriginal<T>(c: Command, action: 'commands' | 'resolve') {
  return http.post<unknown, Response<T>>(root() + '/' + c.canonicalId + '/' + action, c,
    { ...config, headers: { 'Idempotency-Key': c.operationId, 'If-Match': c.etag } })
}

function submit(step: Step) {
  const original = view.value
  if (!original || !canSubmit.value) return
  const id = original.plan.canonicalId.toLowerCase()
  return run(active => locked(id, active, async () => {
    const latest = await precheck(id)
    if (!unchanged(id, active)) return
    // 另一页可能已办完并清档。查回视图中的 command 只标识历史操作，不属于当前前检。
    if (!same({ ...original, command: null }, latest)) {
      view.value = latest
      notice.value = '目标已变化，未发送请求。请核对最新前检后重新选择操作。'
      return
    }
    const command = { operationId: crypto.randomUUID(), canonicalId: original.plan.canonicalId,
      semanticDigest: original.plan.semanticDigest, step, etag: original.etag }
    if (!validPending({ original, command, state: 'UNKNOWN', stamp: identity }, props.warehouseId)) throw new Error()
    const frozen = await frozenDigest(original, command)
    if (unchanged(id, active)) await send(id, command, frozen, false, active)
  }))
}
function abandon(step: Step) {
  const seq = sequence
  if (window.confirm('永久封闭后，当前发布及全部别名都不能再次采用。确认放弃？') && sequence === seq) return submit(step)
}
function retry() {
  const p = pending.value, id = selected.value
  if (!p || !canRetry.value) return
  return run(active => locked(id, active, () => send(id, p.command, p.frozen, p.state === 'UNKNOWN', active)))
}

function reason(code: string) {
  return Object.hasOwn(errors, code) ? tOr(i18n.global, code, errors[code]) : '请按原操作号查回。'
}
async function send(id: string, command: Command, frozen: string, retriedUnknown: boolean, active: Active) {
  const p: SavedAdoption = { command, frozen, state: 'UNKNOWN', sent: true, retriedUnknown, revision: crypto.randomUUID() }
  save(id, p)
  let response: Response<AdoptionView>
  try { response = await postOriginal<AdoptionView>(command, 'commands') }
  catch (error: any) {
    if (!unchanged(id, active)) return
    const status = error?.response?.status, code = error?.response?.data?.message
    if ([401, 403, 404].includes(status)) ids.value = null
    const rollback = status === 503 && ['TECHNICAL_RETRY', 'SPACE_ADOPTION_SOURCE_UNAVAILABLE'].includes(code)
    if (rollback && !retriedUnknown) {
      save(id, { ...p, state: 'ROLLED_BACK' })
      recovery.value = 'ROLLED_BACK'
    }
    notice.value = rollback && retriedUnknown ? '本次未执行，此前结果仍未确认，请查回原操作。'
      : typeof code === 'string' ? reason(code) : '发送结果未确认，请检查网络后查回原操作。'
    return
  }
  await accept(id, p, response, active, true)
}

async function accept(id: string, p: SavedAdoption, response: Response<AdoptionView>, active: Active, holding = false) {
  if (!active()) return
  if (response.code !== 0 || !await matchesSaved(p, props.warehouseId, response.data)) throw new Error()
  if (!unchanged(id, active)) return
  // 已核实的结果可以先展示，清档才需要锁。锁忙时仍保留查回入口。
  view.value = response.data
  recovery.value = 'LOOKUP'
  if (holding) save(id)
  else await locked(id, active, async () => save(id))
}
function recover() {
  const p = pending.value, id = selected.value
  if (!p || busy.value) return
  recovery.value = 'LOOKUP'
  return run(async active => {
    if (!unchanged(id, active)) return
    try {
      const response = await http.get<unknown, Response<AdoptionView>>(root() + '/operations/' + p.command.operationId, config)
      await accept(id, p, response, active)
    } catch (error: any) {
      if (error instanceof StorageFailure) throw error
      if (!unchanged(id, active)) return
      const status = error?.response?.status
      if ([401, 403, 404].includes(status)) ids.value = null
      if (status !== 404) throw error
      recovery.value = 'RESOLVE'
    }
  })
}
async function registrationOf(p: SavedAdoption) {
  const response = await postOriginal<Registration>(p.command, 'resolve')
  if (response.code !== 0 || !registrationMatchesCommand(p.command, props.warehouseId, response.data)) throw new Error()
  return response.data
}
function resolveRegistration() {
  const p = pending.value, id = selected.value
  if (!p || recovery.value !== 'RESOLVE') return
  return run(async active => {
    if (!unchanged(id, active)) return
    const reply = await registrationOf(p)
    if (!unchanged(id, active)) return
    if (reply.registration === 'REGISTERED') {
      return accept(id, p, { code: 0, data: reply.result! }, active)
    }
    if (reply.registration === 'NOT_REGISTERED') {
      proof = reply
      recovery.value = reply.reason ? 'DENIED' : 'RETRY'
      return
    }
    notice.value = '原操作在登记前被拒绝。' + reason(reply.reason!)
    if (p.retriedUnknown) {
      proof = reply
      recovery.value = 'REJECTED'
      return
    }
    await locked(id, active, () => clearAfterCheck(id, p, reply, active))
  }, true)
}

async function clearAfterCheck(id: string, p: SavedAdoption, expected: Registration, active: Active) {
  recovery.value = 'LOOKUP'
  const latest = await registrationOf(p)
  if (!unchanged(id, active)) return
  if (!same(expected, latest)) {
    notice.value = '登记情况已变化，已保留原操作。请重新查回。'
    return
  }
  save(id)
}
async function endUnregistered() {
  const p = pending.value, id = selected.value, expected = proof, seq = sequence
  if (!p || !expected || !unregistered.value || busy.value || !online() || identity !== stamp()) return
  if (!window.confirm('结束只会清除本机保存的原操作号。迟到的原请求仍可能生效，之后以服务端当前状态为准。确认结束？')
    || seq !== sequence || !online()) return
  await run(active => locked(id, active, () => clearAfterCheck(id, p, expected, active)))
  if (sequence === seq + 1 && !entries.value.has(id)) return read(id)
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
