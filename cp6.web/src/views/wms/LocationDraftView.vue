<template>
  <main class="location-drafts">
    <h1>库位草稿</h1><p>保存仓库内的库位身份和父子关系。新建草稿的容量与预占数量尚未核定，启用前不能用于库存或作业。</p>
    <p v-if="error" role="alert">{{ error }}</p><p v-if="notice" role="status">{{ notice }}</p>
    <button :disabled="busy" @click="reload(true)">重新载入</button>
    <section v-if="pending && !retryable"><p>有一笔创建结果待确认。</p><button :disabled="busy" @click="recover(false)">查询原操作</button><button :disabled="busy || !canClose" @click="recover(true)">关闭未提交原操作</button></section>
    <form v-if="context" @submit.prevent="save" @input="edited" @change="edited">
      <fieldset :disabled="busy || (!!pending && !retryable) || !canAdd"><legend>新建库位草稿</legend>
        <p>层级策略版本 {{ context.policy.reference.version }} · 仓库结构版本 {{ context.hierarchyRevision }}</p>
        <label>归属部门<select v-model="department" aria-label="归属部门" :required="!context.creation.allowsUnbound"><option v-if="context.creation.allowsUnbound" value="">不绑定部门</option><option v-else disabled value="">请选择</option><option v-for="d in context.creation.departments" :key="d.id" :value="d.id">{{ d.code }} · {{ d.name }}</option></select></label>
        <label>库位编码<input v-model="code" aria-label="库位编码" maxlength="30" required /></label>
        <label>库位名称<input v-model="name" aria-label="库位名称" maxlength="100" /></label>
        <label>层级<select v-model="level" aria-label="层级" required><option disabled value="">请选择</option><option v-for="n in 5" :key="n" :value="String(n)">{{ n }}</option></select></label>
        <label>父节点<select v-model="parent" aria-label="父节点" required><option disabled value="unset">请选择</option><option v-if="rootAllowed" value="root">仓库直属根节点</option><option v-for="r in parents" :key="r.id" :value="r.id">{{ r.code }} · 第 {{ r.level }} 级草稿</option></select></label>
        <p>父节点只列出当前页有权读取且符合策略的草稿。可翻页选择；当前列表不证明整个仓库没有其他节点。</p>
        <p>条码将在扫描来源核验完成后开放。保存不会启用库位。</p><button>保存草稿</button>
      </fieldset>
    </form>
    <h2>已保存草稿</h2><p v-if="!rows.length">当前页没有可读取的库位草稿。</p>
    <table v-else><thead><tr><th>编码</th><th>名称</th><th>层级</th><th>状态</th><th>业务版本</th></tr></thead><tbody><tr v-for="r in rows" :key="r.id"><td>{{ r.code }} · <RouterLink :to="`/wms/location/${r.id}/controls`">本域封锁</RouterLink> · <RouterLink v-if="permissions.has('wms-location-rule:query')" :to="`/wms/location/${r.id}/rules`">规则候选</RouterLink></td><td>{{ r.canReadName ? r.name ?? '未设置' : '无读取权限' }}</td><td>{{ r.level }}</td><td>{{ r.initializationState === 'READY_TYPED' ? '容量依据已核定 · 待独立启用' : '初始化隔离 · 草稿未启用' }}</td><td>{{ r.businessRevision }}</td></tr></tbody></table>
    <button :disabled="busy || page === 1" @click="move(-1)">上一页</button><span>第 {{ page }} 页</span><button :disabled="busy || rows.length < 50" @click="move(1)">下一页</button>
    <p><RouterLink :to="`/wms/warehouse/${warehouse}/hierarchy`">库位层级策略</RouterLink> · <RouterLink to="/wms/warehouse-drafts">仓库草稿</RouterLink></p>
  </main>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { locationDraftApi as api, type LocationDraftContext, type LocationDraftScope, type LocationDraftView } from '@/api/wms/locationDraft'
import { createLocationDraft, recoverLocationDraft, locationDraftIntent, requireLocationDraftIntent, locationDraftKey, retryableLocationDraft, replaceLocationDraft, locationId, StaleLocationDraftResponse } from '@/auth/locationDraftRecovery'
import i18n from '@/i18n'
import { tOr } from '@/i18n/tOr'
import { transferResponse as value } from '@/auth/transferEnvironmentRecovery'
import { AUTH_EVENT, clearOtherLocationDraftIdentities, identityStamp, requireIdentity } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { usePermissionStore } from '@/stores/permission'
const route = useRoute(), warehouse = computed(() => locationId(String(route.params.id || '')) || String(route.params.id || ''))
const permissions = usePermissionStore(), canAdd = computed(() => permissions.has('wms-location:add')), canClose = computed(() => permissions.has('wms-location:abandon'))
const scope = ref<LocationDraftScope | null>(null), context = ref<LocationDraftContext | null>(null), rows = ref<LocationDraftView[]>([])
const retryable = ref(false), pending = ref<string | null>(null), busy = ref(false), page = ref(1), error = ref(''), notice = ref('')
const department = ref(''), code = ref(''), name = ref(''), level = ref(''), parent = ref('unset')
const rootAllowed = computed(() => context.value?.policy.original.rootLevels.includes(Number(level.value)) ?? false)
const parents = computed(() => rows.value.filter(r => context.value?.policy.original.edges.some(e => e.parentLevel === r.level && e.childLevel === Number(level.value))))
watch(level, () => { parent.value = 'unset' }, { flush: 'sync' })
let live = true, generation = 0, recoveryKey = ''
function draft() {
  return { locationCode: code.value, locationName: name.value || null, departmentId: department.value || null,
    parentLocationId: parent.value === 'root' || parent.value === 'unset' ? null : parent.value, locationLevel: Number(level.value) }
}
async function edited() {
  if (!scope.value || !retryable.value) return
  await replaceLocationDraft(scope.value, draft())
  syncPending()
}
function syncPending() {
  if (!scope.value) { recoveryKey = ''; pending.value = null; retryable.value = false; return }
  const current = locationDraftIntent(scope.value)
  recoveryKey = current.key
  pending.value = current.id
  retryable.value = !!retryableLocationDraft(scope.value)
}
function fields() { department.value = ''; code.value = ''; name.value = ''; level.value = ''; parent.value = 'unset' }
function rejection(e: any) {
  const errors: Record<string, string> = {
    TECHNICAL_RETRY: '事务已回滚，可以按原键重试。修改草稿后将作为新操作提交。',
    OPERATIONS_OUTCOME_UNKNOWN: '提交结果仍待确认，请查询原操作。',
    INITIALIZATION_FENCE_UNSUPPORTED: '库位隔离能力尚未齐备，请核验旧入口后重新提交。',
    HIERARCHY_POLICY_CHANGED: '仓库层级已变化，请重新载入并核对父节点。',
    HIERARCHY_EDGE_FORBIDDEN: '父子层级不符合当前策略，请重新选择父节点。',
    HIERARCHY_ROOT_FORBIDDEN: '该层级不能作为根节点，请重新选择。',
    DUPLICATE_CODE: '库位编码已占用，请修改编码。',
    LOCATION_CODE_HAS_LEGACY_REFERENCES: '旧业务已引用这个库位编码，请核对旧库位后重新选择编码。',
    LOCATION_ID_HAS_LEGACY_REFERENCES: '旧目录已占用分配的库位身份，请核对原映射。',
    HIERARCHY_CURRENT_TREE_INCOMPATIBLE: '当前库位树与层级策略不一致，请核对仓库结构。',
    CREATION_AUTHORITY_CHANGED: '创建范围已变化，请重新载入。',
    ORIGINAL_OPERATION_INPUT_CONFLICT: '原键已绑定另一份正文，请核对原操作。',
    LOCATION_ORIGINAL_NOT_FOUND: '当前没有可披露的原操作。',
    ORIGINAL_OPERATION_CLOSED: '原操作已关闭。请核对资料后重新保存。'
  }
  const code = e?.response?.data?.message
  if (typeof code === 'string') return tOr(i18n.global, code, errors[code] ?? '请求未完成，请核对当前范围和库位资料。')
  return e?.message || '操作未完成，请核对权限和来源。'
}
function clear() { retryable.value = false; scope.value = null; context.value = null; rows.value = []; pending.value = null; fields() }
async function run(action: (check: () => void) => Promise<void>) {
  if (busy.value) return; const epoch = generation, stamp = identityStamp(), wh = warehouse.value; busy.value = true; error.value = ''; notice.value = ''
  const check = () => { requireIdentity(stamp); if (!live || epoch !== generation || wh !== warehouse.value || !authenticationCanRead()) throw new Error('当前身份或仓库已变化。') }
  try { check(); await action(check) }
  catch (e: any) { if (!(e instanceof StaleLocationDraftResponse) && live && epoch === generation && wh === warehouse.value && stamp === identityStamp()) { if ([401, 403, 404].includes(e?.response?.status)) clear(); error.value = rejection(e) } }
  finally { if (live && epoch === generation && wh === warehouse.value && stamp === identityStamp()) { busy.value = false; if (scope.value) { try { syncPending() } catch (e: any) { error.value = e.message; pending.value = 'invalid' } } } }
}
async function whileViewing<T>(request: Promise<T>, s: LocationDraftScope, check: () => void) {
  const original = locationDraftIntent(s), currentPage = page.value
  try { return await request }
  finally {
    check()
    if (page.value !== currentPage || !scope.value || locationDraftKey(scope.value) !== locationDraftKey(s))
      throw new StaleLocationDraftResponse()
    requireLocationDraftIntent(s, original)
  }
}
async function readPage(s: LocationDraftScope, check: () => void) {
  const list = value(await whileViewing(api.list(s.warehouseId, page.value), s, check))
  if (!Array.isArray(list) || list.some(row => !locationId(row.id) || locationId(row.warehouseId) !== warehouse.value))
    throw new Error('库位列表与当前仓库不一致。')
  rows.value = list
}
async function load(check: () => void, manualReload = false) {
  const s = value(await api.scope(warehouse.value))
  check()
  locationDraftKey(s)
  if (locationId(s.warehouseId) !== warehouse.value) throw new Error('返回仓库不一致。')
  // 范围预检拒绝会清空页面范围。手动重载取得可读范围后，先作废已回滚的键再恢复表单。
  if (manualReload) { await replaceLocationDraft(s); check() }
  scope.value = s
  syncPending()
  await readPage(s, check); context.value = null
  if (canAdd.value && (!pending.value || retryable.value)) { const c = value(await whileViewing(api.context(s.warehouseId), s, check)); check(); if (locationDraftKey(c.scope) !== locationDraftKey(s) || locationId(c.creation.tenantId) !== locationId(s.tenantId) || locationId(c.creation.actorId) !== locationId(s.actorId)) throw new Error('当前身份已变化。'); context.value = c
    const previous = retryableLocationDraft(s)
    if (previous) {
      department.value = previous.departmentId ?? ''; code.value = previous.locationCode; name.value = previous.locationName ?? ''
      level.value = String(previous.locationLevel); parent.value = previous.parentLocationId ?? 'root'
    }
  }
}
async function reload(manual = false) {
  await run(async check => {
    if (manual && scope.value) { await replaceLocationDraft(scope.value); check() }
    clear()
    if (!permissions.loaded) await permissions.loadMyActions()
    check()
    await load(check, manual)
    if (scope.value && pending.value && !retryable.value) {
      const r = await recoverLocationDraft(scope.value, false, check)
      check()
      if (r.state !== 'UNKNOWN') { syncPending(); await load(check) }
    }
  })
}
async function save() { await run(async check => {
  if (!context.value || !canAdd.value || !code.value.trim() || !level.value || parent.value === 'unset' || (parent.value === 'root' ? !rootAllowed.value : !parents.value.some(x => locationId(x.id) === locationId(parent.value)))) throw new Error('请选择编码、层级及符合策略的父节点。')
  await createLocationDraft(context.value, draft(), check)
  check(); fields(); page.value = 1; await load(check); notice.value = '库位草稿已保存，尚未启用。'
}) }
async function recover(close: boolean) { await run(async check => {
  if (!scope.value || close && !canClose.value) throw new Error('当前操作权限不足。')
  const r = await recoverLocationDraft(scope.value, close, check); check(); if (r.state !== 'UNKNOWN') { fields(); await load(check) }
  notice.value = r.state === 'COMMITTED' ? '已找回原库位草稿。' : r.state === 'CLOSED' ? '未提交原操作已关闭。' : '结果仍未知，请继续查询。'
}) }
async function move(delta: number) { await run(async check => {
  if (!scope.value) return
  await replaceLocationDraft(scope.value); check(); syncPending(); page.value += delta; parent.value = 'unset'; rows.value = []
  await readPage(scope.value, check)
}) }
function reset() {
  const epoch = ++generation, replacing = scope.value && replaceLocationDraft(scope.value)
  busy.value = false; page.value = 1; clearOtherLocationDraftIdentities(); clear(); error.value = ''; notice.value = ''
  void Promise.resolve(replacing).then(() => { if (live && epoch === generation && authenticationCanRead()) void reload() })
}
watch(warehouse, reset, { flush: 'sync' })
function keyChanged(event: StorageEvent) {
  if (scope.value && (event.key === null || event.key === recoveryKey)) {
    generation++; busy.value = false; clear(); void reload()
  }
}
onMounted(() => { clearOtherLocationDraftIdentities(); window.addEventListener(AUTH_EVENT, reset); window.addEventListener('storage', keyChanged); void reload() })
onBeforeUnmount(() => { live = false; generation++; clear(); window.removeEventListener(AUTH_EVENT, reset); window.removeEventListener('storage', keyChanged) })
</script>
<style scoped>
.location-drafts{max-width:900px;padding:24px;margin:auto}.location-drafts label{display:flex;flex-direction:column;gap:5px;margin:12px 0}.location-drafts input,.location-drafts select{padding:8px}.location-drafts fieldset,.location-drafts section{padding:16px;border:1px solid #bbc8d2;border-radius:8px;margin:16px 0}.location-drafts button{margin:6px;padding:8px 14px}.location-drafts table{width:100%;border-collapse:collapse}.location-drafts th,.location-drafts td{text-align:left;padding:8px;border-bottom:1px solid #ccd5dc}[role=alert]{color:#a32626}
</style>
