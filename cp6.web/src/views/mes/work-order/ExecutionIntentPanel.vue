<template>
  <section v-if="canRead" aria-label="工程执行意图">
    <h3>工程执行意图</h3>
    <p v-if="message" role="status">{{ message }}</p>
    <form @submit.prevent="lookup">
      <label>原执行键 <input v-model="searchKey" :disabled="busy || !!savedKey || intakePending" maxlength="128" /></label>
      <button :disabled="busy || !scope || !searchKey.trim()">查询原意图</button>
    </form>
    <dl v-if="visible">
      <dt>当前状态</dt><dd>{{ labels[visible.state] }}</dd>
      <template v-if="visible.original">
        <dt>原执行键</dt><dd>{{ visible.original.identity.executionRequestKey }}</dd>
        <dt>预留根身份</dt><dd>{{ visible.original.identity.reservedRoot }}</dd>
        <dt>请求范围</dt><dd>[{{ visible.original.request.scopeFrom }}, {{ visible.original.request.scopeTo }}) {{ visible.original.request.unit }}</dd>
        <dt>基线</dt><dd>{{ visible.original.request.baseline.id }} · {{ visible.original.request.baseline.version }}</dd>
      </template>
      <template v-if="visible.creationReceipt"><dt>工单号</dt><dd>{{ visible.creationReceipt.workOrderNo }}</dd></template>
    </dl>
    <ExecutionIntakePanel
      v-if="scope && visible?.original && ['ENGINEERING','TRIAL'].includes(visible.original.request.purpose)
        && ['PENDING','CREATED','CLOSED','CREATION_OUTCOME_UNKNOWN'].includes(visible.state)"
      :intent="visible.original.identity" :dispatch-id="visible.original.request.dispatchId"
      :channel="channel(scope)" :tenant-id="scope.tenantId" :actor-id="scope.actorId"
      :disabled="busy || !canWrite || visible.state !== 'PENDING'" :created="visible.state === 'CREATED'"
      :closed="visible.state === 'CLOSED'"
      @pending="intakePending = $event" @committed="lookup"
    />
    <button v-if="visible?.state === 'PENDING' && canWrite" :disabled="busy || intakePending" @click="closeIntent">永久关闭此意图</button>
    <button v-if="visible && ['PENDING','CLOSED','CREATED'].includes(visible.state)" :disabled="busy || intakePending" @click="other">处理其他请求</button>
    <fieldset v-if="canWrite && !savedKey && !visible" :disabled="busy || !scope">
      <legend>登记准备请求</legend>
      <form @submit.prevent="loadSources(1)">
        <label>冻结基线 ID <input v-model.trim="baselineId" @input="resetSources" /></label>
        <button :disabled="!baselineId">读取用途委托</button>
      </form>
      <template v-if="sources.length || sourcePage > 1">
        <button :disabled="sourcePage === 1" @click="loadSources(sourcePage - 1)">上一页</button>
        <button :disabled="!moreSources" @click="loadSources(sourcePage + 1)">下一页</button>
      </template>
      <form v-if="sources.length" @submit.prevent="register">
        <label>用途委托 <select v-model="dispatchId" @change="siteId = ''">
          <option value="">请选择</option>
          <option v-for="r in sources" :key="r.dispatch.command.operationId" :value="r.dispatch.command.operationId">{{ r.dispatch.command.purpose }} · {{ r.dispatch.command.operationId }}</option>
        </select></label>
        <label>现场 <select v-model="siteId"><option value="">请选择</option>
          <option v-for="s in selected?.dispatch.command.targetRefs" :key="s.id" :value="s.id">{{ s.id }} · {{ s.version }}</option>
        </select></label>
        <label>范围起点（含） <input v-model.trim="from" inputmode="decimal" /></label>
        <label>范围终点（不含） <input v-model.trim="to" inputmode="decimal" /></label>
        <label>请求单位 <input v-model.trim="unit" maxlength="32" /></label>
        <button :disabled="!writable()">登记执行意图</button>
      </form>
    </fieldset>
  </section>
</template>

<script setup lang="ts">
import { computed, defineAsyncComponent, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { BaselineScope, ReleaseView } from '@/api/plm/engineeringBaselines'
import { loadExecutionIntentClient, type ExecutionView } from '@/api/mes/executionIntents'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { engineeringAuthorityEvent, useEngineeringSourcePermissions } from '@/auth/engineeringSourcePermissions'
import { createRecoveryBackoff } from '@/auth/financeOperationRecovery'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'

const ExecutionIntakePanel = defineAsyncComponent(() => import('./ExecutionIntakePanel.vue'))
const permissions = usePermissionStore()
const canRead = computed(() => permissions.loaded && permissions.has('mes-work-order:query'))
const canWrite = computed(() => canRead.value && permissions.has('mes-work-order:add')
  && permissions.has('plm-engineering-baseline:query') && permissions.has('space-site:query'))
const scope = ref<BaselineScope>(), result = ref<ExecutionView>(), message = ref(''), busy = ref(false)
const intakePending = ref(false)
const savedKey = ref(''), searchKey = ref(''), baselineId = ref(''), sourcePage = ref(1), moreSources = ref(false)
const sourceRows = ref<ReleaseView[]>([]), dispatchId = ref(''), siteId = ref(''), from = ref('0'), to = ref(''), unit = ref('')
const mayRead = useEngineeringSourcePermissions(changed)
const sources = computed(() => sourceRows.value.filter(row => mayRead(row.readActions)))
const selected = computed(() => sources.value.find(row => row.dispatch.command.operationId === dispatchId.value))
const visible = computed(() => result.value && mayRead(result.value.readActions) ? result.value : null)
const labels = { PENDING: '已登记，等待准入', NOT_OBSERVED: '尚未查到，请继续查询原键', CLOSED: '已永久关闭',
  CREATED: '工单已创建', CREATION_OUTCOME_UNKNOWN: '创建结果待核实，请保留原键' }
const backoff = createRecoveryBackoff()
let client: Awaited<ReturnType<typeof loadExecutionIntentClient>>
let generation = 0, mounted = false
function channel(s: BaselineScope) { return 'cp6_mes_execution_v1/' + client.storageKey(s) + '/' + s.evidenceMode }
function resetSources() { sourceRows.value = []; dispatchId.value = siteId.value = ''; sourcePage.value = 1; moreSources.value = false }
function changed() {
  generation++; backoff.stop(); scope.value = undefined; result.value = undefined; busy.value = false
  intakePending.value = false
  savedKey.value = searchKey.value = baselineId.value = message.value = to.value = unit.value = ''; from.value = '0'; resetSources()
  if (mounted && canRead.value && authenticationCanRead()) void initialize()
}
function guard() {
  const epoch = generation, stamp = identityStamp()
  return () => {
    if (!mounted || epoch !== generation || stamp !== identityStamp() || !authenticationCanRead() || !canRead.value)
      throw new Error('当前权限已变化。')
  }
}
function restore(s: BaselineScope) {
  const key = localStorage.getItem(channel(s)) ?? ''
  if (key.length > 128) throw new Error('原执行键记录异常。')
  savedKey.value = key
  if (key) searchKey.value = key
}
function schedule() { backoff.schedule(() => { if (mounted && canRead.value) void (scope.value ? lookup() : initialize()) }) }
async function initialize() {
  const check = guard(), epoch = generation
  try {
    client ??= await loadExecutionIntentClient()
    check()
    const s = client.response(await client.scope()); check(); restore(s); scope.value = s
    if (savedKey.value) await lookup()
  } catch { if (epoch === generation) { message.value = '读取身份范围失败，将重查原键。'; schedule() } }
}
function accept(value: ExecutionView, key: string) {
  if (!mayRead(value.readActions) || !(value.state in labels)
    || (value.state === 'NOT_OBSERVED' ? !!value.original : value.original?.identity.executionRequestKey !== key)
    || value.original && (value.original.request.executionRequestKey !== key || value.original.actorId !== scope.value?.actorId))
    throw new Error('原键或读取权限已变化。')
  result.value = value; message.value = ''
  if (value.state === 'NOT_OBSERVED' || value.state === 'CREATION_OUTCOME_UNKNOWN') schedule()
  else backoff.stop()
}
async function run(work: (check: () => void) => Promise<void>, retry = false) {
  if (busy.value) { if (retry) schedule(); return }
  const epoch = generation, check = guard()
  busy.value = true; message.value = ''
  try { check(); await work(check) }
  catch (error) {
    if (epoch === generation) {
      result.value = undefined
      message.value = definitiveRejection(error) ? '请求已被拒绝，请核对范围与权限。' : '结果待核实，请按原键查询。'
      if (savedKey.value && !definitiveRejection(error)) schedule()
    }
  } finally { if (epoch === generation) busy.value = false }
}
async function lookup() {
  const s = scope.value, key = savedKey.value || searchKey.value.trim()
  if (!s || !key) return
  await run(async check => {
    const value = client.response(await client.read(key)); check()
    if (key !== (savedKey.value || searchKey.value.trim())) return
    accept(value, key)
  }, true)
}
async function loadSources(page: number) {
  const id = baselineId.value, s = scope.value
  if (!s || !canWrite.value || !id) return
  resetSources()
  await run(async check => {
    const rows = client.response(await client.releases(id, page)); check()
    if (baselineId.value !== id) return
    sourceRows.value = rows.filter(r => mayRead(r.readActions) && r.dispatch.tenantId === s.tenantId
      && r.dispatch.environmentId === s.environmentId && r.dispatch.evidenceMode === s.evidenceMode && r.dispatch.command.baseline.id === id)
    sourcePage.value = page; moreSources.value = rows.length === 20
    if (!sourceRows.value.length) message.value = '当前页没有可读的用途委托。'
  })
}
function writable() {
  const coordinate = /^(0|[1-9]\d{0,12})(\.\d{1,8})?$/
  const exact = (v: string) => { const [whole = '', part = ''] = v.split('.'); return whole.padStart(13, '0') + part.padEnd(8, '0') }
  return canWrite.value && permissions.has('mes-work-order:add') && !!selected.value && mayRead(selected.value.readActions)
    && selected.value.dispatch.command.targetRefs.some(s => s.id === siteId.value)
    && coordinate.test(from.value) && coordinate.test(to.value) && exact(from.value) < exact(to.value) && !!unit.value
}
async function sendWithSavedKey(s: BaselineScope, key: string, check: () => void, send: () => Promise<ExecutionView>) {
  const storageKey = channel(s)
  localStorage.setItem(storageKey, key)
  restore(s)
  try {
    const value = await send()
    check()
    if (localStorage.getItem(storageKey) === key) accept(value, key)
  } catch (error) {
    check()
    if (definitiveRejection(error) && localStorage.getItem(storageKey) === key) {
      localStorage.removeItem(storageKey)
      searchKey.value = ''
    }
    restore(s)
    throw error
  }
}
async function register() {
  const s = scope.value
  if (!s || !writable() || savedKey.value) return
  await run(async check => {
    await navigator.locks.request(channel(s), { mode: 'exclusive' }, async () => {
      check(); restore(s)
      if (savedKey.value) { schedule(); return }
      const fresh = client.response(await client.scope()); check()
      if (channel(fresh) !== channel(s) || !writable()) throw new Error('当前对象不可写。')
      const row = selected.value!, c = row.dispatch.command, site = c.targetRefs.find(x => x.id === siteId.value)!
      const key = crypto.randomUUID()
      const body = { executionRequestKey: key, expectedScope: fresh, dispatchId: c.operationId, dispatchDigest: row.dispatchDigest,
        baseline: c.baseline, technicalManifestDigest: c.technicalManifestDigest, site, purpose: c.purpose,
        scopeFrom: from.value, scopeTo: to.value, unit: unit.value }
      const preview = client.response(await client.check(body)); check()
      if (preview.executionRequestKey !== key || !/^[a-f0-9]{64}$/.test(preview.requestDigest) || !writable()
        || selected.value !== row || siteId.value !== site.id || from.value !== body.scopeFrom || to.value !== body.scopeTo || unit.value !== body.unit)
        throw new Error('请求范围或写权已变化。')
      await sendWithSavedKey(s, key, check, async () => {
        const value = client.response(await client.register(body))
        if (value.original?.identity.requestDigest !== preview.requestDigest) throw new Error('回执的请求摘要不一致。')
        return value
      })
    })
  })
}
async function closeIntent() {
  const original = visible.value?.original, s = scope.value
  if (!s || !canWrite.value || visible.value?.state !== 'PENDING' || !original || intakePending.value) return
  await run(async check => {
    await navigator.locks.request(channel(s), { mode: 'exclusive' }, async () => {
      check(); restore(s)
      const key = original.identity.executionRequestKey
      if (!canWrite.value || visible.value?.original !== original || intakePending.value || savedKey.value && savedKey.value !== key) return
      await sendWithSavedKey(s, key, check, async () => client.response(await client.close(original.identity)))
    })
  })
}
async function other() {
  const s = scope.value, identity = visible.value?.original?.identity
  if (!s || !identity || intakePending.value || !['PENDING', 'CREATED', 'CLOSED'].includes(visible.value!.state)) return
  await run(async check => {
    await navigator.locks.request(channel(s), { mode: 'exclusive' }, () => {
      check()
      if (intakePending.value) return
      if (localStorage.getItem(channel(s)) === identity.executionRequestKey) localStorage.removeItem(channel(s))
      savedKey.value = searchKey.value = ''; result.value = undefined; restore(s)
      if (savedKey.value) schedule()
    })
  })
}
function storageChanged(e: StorageEvent) { if (scope.value && e.key === channel(scope.value)) changed() }
watch(canRead, changed)
onMounted(() => {
  mounted = true; window.addEventListener(AUTH_EVENT, changed); window.addEventListener(engineeringAuthorityEvent, changed)
  window.addEventListener('storage', storageChanged); changed()
})
onBeforeUnmount(() => {
  mounted = false; generation++; backoff.stop(); window.removeEventListener(AUTH_EVENT, changed)
  window.removeEventListener(engineeringAuthorityEvent, changed); window.removeEventListener('storage', storageChanged)
})
</script>
