<template>
  <main class="baseline-page" :aria-busy="busy">
    <header><div><h1>工程基线</h1><p>选择已应用专业评审的准确候选，核对技术检查后冻结。冻结事实与当前来源资格分别显示。</p></div><button :disabled="busy || recovering" @click="reload">刷新</button></header>
    <p v-if="error" role="alert">{{ error }}</p><p v-if="notice" role="status">{{ notice }}</p><p v-if="!canRead">当前没有工程基线读取权限。</p>
    <p v-if="recoveryMessage" role="status">{{ recoveryMessage }}</p>
    <section v-if="pending"><h2>原操作结果待确认</h2><p>页面会自动按原键查询，也可手动查询或结束未提交操作。</p><button :disabled="busy || recovering" @click="recover(false)">查询原操作</button><button :disabled="busy || recovering || !canClose(pending.action)" @click="recover(true)">结束未提交操作</button></section>
    <section v-if="canRead"><h2>已冻结基线</h2><nav><button v-for="row in rows" :key="row.reference.id" :disabled="busy" @click="open(row.reference.id)">{{ row.original.revision.revisionCode }} · v{{ row.original.command.revision.version }} · {{ row.original.frozenAt }}</button></nav><button :disabled="busy || page === 1" @click="loadList(page - 1)">上一页</button><button :disabled="busy || rows.length < 20" @click="loadList(page + 1)">下一页</button></section>
    <section v-if="canRead && has('freeze') && permissions.has('plm-engineering-iteration:query')"><h2>冻结已评审候选</h2><form @submit.prevent="findIterations(1)"><label>迭代名称<input v-model="search" aria-label="迭代搜索" /></label><button :disabled="busy">查找迭代</button></form>
      <label>实际迭代<select v-model="iterationId" aria-label="实际迭代" :disabled="locked" @change="loadChoices"><option value="">请选择</option><option v-for="it in iterations" :key="it.reference.id" :value="it.reference.id">{{ it.body.name }} · {{ it.body.number }}</option></select></label>
      <button :disabled="busy || iterationPage === 1" @click="findIterations(iterationPage - 1)">上一页迭代</button><button :disabled="busy || iterations.length < 20" @click="findIterations(iterationPage + 1)">下一页迭代</button>
      <label>准确评审候选<select v-model="selected" aria-label="准确评审候选" :disabled="locked"><option value="">请选择</option><option v-for="(item, i) in candidates" :key="i" :value="String(i)">{{ item.candidate.original.definition.title }} · 候选v{{ item.candidate.reference.version }} · {{ item.choice.application.receipt?.application === 'APPLIED' ? '评审已应用' : '尚未应用' }}</option></select></label>
      <div v-if="selection"><p>技术检查：{{ selection.candidate.sourceDrift !== 'UNCHANGED' ? '来源已变化或待核对，请重新检查' : selection.candidate.original.definition.technicalSource.state === 'PASS' ? '已通过，提交时重新核对' : '尚未通过' }}；评审应用：{{ eligible ? '已批准并应用' : '尚不满足冻结前置' }}；冻结：待提交。</p><p>工程候选 v{{ selection.candidate.original.definition.engineeringCandidate.version }}。原始技术摘要与评审包摘要分别固定。</p><details><summary>准确技术与评审依据</summary><pre>{{ selection.candidate.original.definition.technicalSource.manifest?.originalJson }}</pre><p>技术 {{ selection.candidate.original.definition.technicalSource.manifest?.digest }}</p><p>评审 {{ selection.choice.submission.package.digest }}</p></details></div>
      <label>冻结原因<textarea v-model="reason" aria-label="冻结原因" :disabled="locked" /></label><button :disabled="locked || !eligible || !reason.trim()" @click="freeze">冻结准确候选</button>
    </section>
    <section v-if="current"><h2>{{ current.original.revision.revisionCode }} · 已冻结原件</h2><p>冻结：已固定；来源资格：{{ current.sourceStatus === 'CURRENT' ? '当前有效' : '已有变化，请核对' }}；发布：{{ current.release === 'REQUESTED' ? '已提出用途委托' : '未申请' }}；用途验证：未申请。</p><p>冻结不授予生产、库存或发布资格。</p><details v-if="current.changes.length"><summary>来源变化依据</summary><ul><li v-for="change in current.changes" :key="change">{{ change }}</li></ul></details>
      <p>输出关系：{{ current.outputBinding ? '已固定准确关系与绑定原件' : current.original.outputApplicability === 'NOT_APPLICABLE_BY_APPROVED_POLICY' ? '本候选按已批准分类政策不适用' : '历史原件缺少多输出绑定' }}。</p>
      <details><summary>完整冻结原件</summary><pre>{{ current.originalJson }}</pre></details><details v-if="current.outputBindingOriginal"><summary>输出绑定原件</summary><pre>{{ current.outputBindingOriginal }}</pre></details>
      <button :disabled="busy" @click="whereUsed">读取引用情况</button><ul><li v-for="use in uses" :key="use.owner">{{ use.owner }}：{{ use.status === 'UNKNOWN' ? '覆盖范围未知' : '已读取原生后继引用' }}（{{ use.references.length }}）</li></ul>
      <label>同修订历史基线<select v-model="compareId" aria-label="比较基线" :disabled="busy"><option value="">请选择</option><option v-for="row in comparable" :key="row.reference.id" :value="row.reference.id">v{{ row.original.command.revision.version }} · {{ row.original.frozenAt }}</option></select></label><button :disabled="busy || !compareId" @click="compare">比较准确原件</button><pre v-if="diff">{{ diff }}</pre>
      <section v-if="mayRead(['space-site:query'])"><h3>用途发布委托</h3>
        <button :disabled="busy" @click="loadReleases(1)">查询委托记录</button>
        <ul><li v-for="row in releases" :key="row.dispatch.command.operationId">
          {{ purposeLabel(row.dispatch.command.purpose) }} · {{ row.dispatch.command.targetRefs.map(site => site.id).join('、') }}
          · {{ row.link ? 'REL 发布关联 ' + row.link.release.id : '已登记，等待 REL 回执' }}
          <button v-if="has('release-request') && !row.link" :disabled="locked" @click="reconcile(row)">核对发布回执</button>
        </li></ul>
        <nav v-if="releasePage > 1 || releases.length === 20"><button :disabled="busy || releasePage === 1" @click="loadReleases(releasePage - 1)">上一页委托</button><button :disabled="busy || releases.length < 20" @click="loadReleases(releasePage + 1)">下一页委托</button></nav>
        <form v-if="has('release-request') && mayRead(siteActions)" @submit.prevent="delegate">
          <label>申请用途<select v-model="purpose" :disabled="locked"><option value="">请选择</option><option v-for="(label, value) in purposes" :key="value" :value="value">{{ label }}</option></select></label>
          <label>场所代码<input v-model="siteSearch" :disabled="locked" /></label><button type="button" :disabled="locked" @click="findSites">查找目标场所</button>
          <label>目标场所<select v-model="siteIds" multiple :disabled="locked"><option v-for="site in sites" :key="site.reference.id" :value="site.reference.id">{{ site.code }} · {{ site.name }}</option></select></label>
          <button :disabled="locked || !canDelegate()">提交用途委托</button>
        </form>
      </section>
      <div v-if="canSucceed(current)"><label>后继设计原因<textarea v-model="successorReason" aria-label="后继设计原因" :disabled="locked" /></label><button :disabled="locked || !successorReason.trim()" @click="successor">开始后继设计</button><p>后继工作版本保留父基线，重新取得技术检查和专业评审资格。</p></div>
    </section>
    <ReleaseUseAuthorizationView v-if="permissions.loaded && permissions.has('plm-release-use:query')" :intents="releases" :occurrences="current?.original.check?.command?.operations?.map(o => o.occurrenceId) ?? []" />
    <ReleaseReservationView v-if="permissions.loaded && permissions.has('plm-release-use:query') && permissions.has('mes-work-order:query')" :purpose-names="purposes" />
    <TechnicalReleaseDeliveryView v-if="scope && canRead && permissions.has('plm-release-use:query') && permissions.has('mes-work-order:query')" :scope="scope" :intents="releases" />
  </main>
</template>
<script setup lang="ts">
import { computed, ref, onMounted, onBeforeUnmount, watch } from 'vue'
import ReleaseUseAuthorizationView from './ReleaseUseAuthorizationView.vue'
import ReleaseReservationView from './ReleaseReservationView.vue'
import TechnicalReleaseDeliveryView from './TechnicalReleaseDeliveryView.vue'
import { baselineApi, type BaselineScope, type BaselineView, type FreezeChoice, type FreezeCommand, type FreezeResult, type BaselineUsage, type ReleaseView } from '@/api/plm/engineeringBaselines'
import type { EngineeringReference, SourceChoice } from '@/api/plm/engineeringProducts'
import { engineeringIterationApi, type EngineeringIterationSnapshot } from '@/api/plm/engineeringIteration'
import { baselineResponse as result, BaselineRejection, baselineStorageKey, pendingBaseline, saveBaseline, resolveBaseline, type PendingBaseline } from '@/auth/baselineRecovery'
import { createRecoveryBackoff } from '@/auth/financeOperationRecovery'
import { AUTH_EVENT, identityStamp, requireIdentity } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { engineeringAuthorityEvent, iterationRowWritable, useEngineeringSourcePermissions } from '@/auth/engineeringSourcePermissions'
import { usePermissionStore } from '@/stores/permission'
const permissions = usePermissionStore(), has = (action: string) => permissions.has(`plm-engineering-baseline:${action}`), canRead = computed(() => permissions.loaded && has('query'))
const scope = ref<BaselineScope | null>(null), pending = ref<PendingBaseline | null>(null), busy = ref(false), error = ref(''), notice = ref('')
const recovering = ref(false), recoveryBlocked = ref(false), recoveryMessage = ref('')
const recoveryBackoff = createRecoveryBackoff()
const rows = ref<BaselineView[]>([]), current = ref<BaselineView | null>(null), page = ref(1), iterations = ref<EngineeringIterationSnapshot[]>([]), iterationPage = ref(1), search = ref(''), iterationId = ref(''), choices = ref<FreezeChoice[]>([]), selected = ref(''), reason = ref(''), successorReason = ref(''), uses = ref<BaselineUsage[]>([]), compareId = ref(''), diff = ref('')
const purposes: Record<string, string> = { ENGINEERING: '工程', TRIAL: '试制', PILOT: '试产', PRODUCTION: '量产' }
const siteActions = ['space-site:query', 'plm-engineering-iteration:query']
const releases = ref<ReleaseView[]>([]), releasePage = ref(1), sites = ref<SourceChoice[]>([]), siteIds = ref<string[]>([]), siteSearch = ref(''), purpose = ref('')
const purposeLabel = (value: string) => purposes[value] ?? value
const canClose = (action: PendingBaseline['action']) => has(action === 'FREEZE' ? 'cancel' : action === 'SUCCESSOR' ? 'successor' : 'release-request')
const mayRead = useEngineeringSourcePermissions(clear)
const candidates = computed(() => choices.value.flatMap(choice => choice.candidates.map(candidate => ({ choice, candidate }))))
const selection = computed(() => selected.value === '' ? null : candidates.value[Number(selected.value)])
const selectedIteration = computed(() => iterations.value.find(row => row.reference.id === iterationId.value))
const eligible = computed(() => { const v = selection.value; return !!v && !!selectedIteration.value && iterationRowWritable(selectedIteration.value) && mayRead(selectedIteration.value.requiredReadActions) && v.candidate.isCurrent && mayRead(v.choice.readActions) && v.candidate.sourceDrift === 'UNCHANGED' && v.choice.application.businessStage === 'REVIEW_APPROVED' && v.choice.application.decision === 'APPROVED' && v.choice.application.receipt?.application === 'APPLIED' && v.choice.application.receipt.outcomeCode === 'ITERATION_APPROVED' && v.candidate.original.definition.technicalSource.state === 'PASS' })
const locked = computed(() => busy.value || recovering.value || recoveryBlocked.value || !!pending.value || !scope.value), comparable = computed(() => rows.value.filter(x => x.reference.id !== current.value?.reference.id && x.original.command.revision.id === current.value?.original.command.revision.id))
let live = true, epoch = 0
function clearReleases() { releases.value = []; releasePage.value = 1; sites.value = []; siteIds.value = []; siteSearch.value = purpose.value = '' }
function canSucceed(row: BaselineView) { return row.canStartSuccessor && mayRead(row.readActions) && has('successor') && permissions.has('plm-engineering-revision:edit') }
function sameRef(left: EngineeringReference, right: EngineeringReference) { return left.owner === right.owner && left.id === right.id && left.version === right.version && left.digest === right.digest }
function clearPrivate() { clearReleases(); rows.value = []; current.value = null; iterations.value = []; choices.value = []; selected.value = iterationId.value = reason.value = successorReason.value = compareId.value = diff.value = ''; uses.value = [] }
function verify(v: BaselineView) { if (!mayRead(v.readActions) || !scope.value || v.original.environmentId !== scope.value.environmentId || v.original.tenantId !== scope.value.tenantId || v.original.evidenceMode !== scope.value.evidenceMode) throw new Error('原件身份范围不一致。') }
function pageGuard() {
  const stamp = identityStamp(), generation = epoch
  return () => { requireIdentity(stamp); if (!live || generation !== epoch || !authenticationCanRead() || !canRead.value) throw new Error('当前身份或权限已变化。') }
}
function restorePending() {
  try {
    const saved = scope.value ? pendingBaseline(scope.value) : null
    if (!saved || JSON.stringify(saved) !== JSON.stringify(pending.value)) recoveryBackoff.stop()
    pending.value = saved
    recoveryBlocked.value = false
  } catch {
    pending.value = null
    recoveryBlocked.value = true
    recoveryBackoff.stop()
    recoveryMessage.value = '原操作记录异常，请保留记录。'
  }
}
function scheduleRecovery() {
  const s = scope.value, p = pending.value
  if (!s || !p || recovering.value) return
  const check = pageGuard()
  recoveryBackoff.schedule(() => {
    try { check() } catch { return }
    if (scope.value !== s) return
    restorePending()
    if (pending.value) void recover(false, false)
  })
}
async function run(body: (check: () => void) => Promise<void>) {
  if (busy.value) return
  const generation = epoch, check = pageGuard()
  busy.value = true; error.value = notice.value = ''
  try { check(); await body(check); check() } catch (e: any) { try { check(); if ([401, 403].includes(e?.response?.status)) clearPrivate(); error.value = e?.response?.status ? '当前来源、评审或权限不满足要求。请查询原操作并重新核对。' : e?.message || '结果未确认。' } catch { /* obsolete identity */ } }
  finally { try { check(); restorePending(); scheduleRecovery() } catch { /* 旧身份的原键留在原范围。 */ } if (live && epoch === generation) busy.value = false }
}
async function list(p: number, check: () => void) { const v = result(await baselineApi.list(p)); check(); v.forEach(verify); rows.value = v; page.value = p }
async function reload() {
  await run(async check => {
    clearPrivate()
    scope.value = null
    recoveryMessage.value = ''
    recoveryBackoff.stop()
    const s = result(await baselineApi.scope())
    check()
    scope.value = s
    restorePending()
    if (pending.value) void recover(false, false)
    await list(1, check)
  })
}
async function loadList(p: number) { await run(check => list(p, check)) }
async function open(id: string) { await run(async check => { clearReleases(); current.value = null; uses.value = []; diff.value = compareId.value = ''; const v = result(await baselineApi.read(id)); check(); verify(v); current.value = v }) }
async function findIterations(p: number) { await run(async check => { const v = result(await engineeringIterationApi.list('ITERATION', undefined, search.value, p)); check(); iterations.value = v.filter(row => row.tenantId === scope.value?.tenantId && mayRead(row.requiredReadActions)); iterationPage.value = p }) }
async function loadChoices() { choices.value = []; selected.value = ''; const id = iterationId.value; if (id) await run(async check => { const v = result(await baselineApi.choices(id)); check(); if (id === iterationId.value) choices.value = v.filter(choice => mayRead(choice.readActions)) }) }
async function freeze() {
  const s = scope.value, item = selection.value; if (!s || !item || locked.value || !eligible.value || !reason.value.trim() || !has('freeze')) return
  const d = item.candidate.original.definition, source = d.technicalSource
  if (!source.input.configuration || !source.manifest) return
  const command: Omit<FreezeCommand, 'operationId'> = { iterationId: item.choice.iterationId, sourceCandidate: item.candidate.reference, reviewSubmissionId: item.choice.submission.submissionId, reviewRoundId: item.choice.submission.roundId, applicationReceiptId: item.choice.application.receipt!.receiptId, revision: d.engineeringRevision, engineeringCandidate: d.engineeringCandidate, expectedEtag: source.command.expectedEtag, configuration: source.input.configuration.reference, sourceCheck: d.sourceCheck, technicalManifestDigest: source.manifest.digest, reviewPackageDigest: item.choice.submission.package.digest, reason: reason.value }
  await run(async check => {
    const latest = result(await baselineApi.choices(command.iterationId))
    check()
    choices.value = latest.filter(choice => choice.iterationId === command.iterationId && mayRead(choice.readActions))
    const index = candidates.value.findIndex(({ candidate, choice }) => {
      const r = candidate.reference, expected = command.sourceCandidate
      return r.owner === expected.owner && r.id === expected.id && r.version === expected.version && r.digest === expected.digest
        && choice.submission.submissionId === command.reviewSubmissionId && choice.submission.roundId === command.reviewRoundId
        && choice.submission.package.digest === command.reviewPackageDigest && choice.application.receipt?.receiptId === command.applicationReceiptId
    })
    selected.value = index < 0 ? '' : String(index)
    if (!eligible.value || !has('freeze')) { notice.value = '冻结预览已更新，请重新核对当前来源与评审。'; return }
    const receipt = await saveBaseline(s, 'FREEZE', item.candidate.reference.id, check, id => baselineApi.freeze({ ...command, operationId: id }), () => eligible.value && has('freeze') && selection.value?.candidate.reference.id === command.sourceCandidate.id); check()
    const accepted = receipt.result as FreezeResult, detail = result(await baselineApi.read(accepted.baseline.id)); check(); verify(detail)
    if (detail.reference.id !== accepted.baseline.id || detail.reference.owner !== accepted.baseline.owner || detail.reference.version !== accepted.baseline.version || detail.reference.digest !== accepted.baseline.digest) throw new Error('读回原件与冻结回执不一致。')
    current.value = detail; choices.value = []; selected.value = ''; await list(1, check); notice.value = '工程基线已固定，准确原件已读回。'
  })
}
async function successor() {
  const s = scope.value, parent = current.value, reason = successorReason.value
  if (!s || !parent || locked.value || !canSucceed(parent) || !reason.trim()) return
  await run(async check => {
    const fresh = result(await baselineApi.read(parent.reference.id)); check(); verify(fresh)
    if (!sameRef(parent.reference, fresh.reference)) throw new Error('父基线原件已变化。')
    current.value = fresh
    await saveBaseline(s, 'SUCCESSOR', parent.reference.id, check, id => baselineApi.successor(id, fresh, reason),
      () => !!current.value && sameRef(current.value.reference, fresh.reference) && canSucceed(current.value))
    check(); current.value = null; clearReleases(); notice.value = '后继工作版本已建立，请在工程修订中继续设计并重新检查、评审。'
  })
}
function canDelegate() { return !!current.value && mayRead(current.value.readActions) && has('release-request') && mayRead(siteActions) && !!purposes[purpose.value] && siteIds.value.length > 0 && siteIds.value.every(id => sites.value.some(site => site.reference.id === id && site.enabled)) }
async function findSites() { await run(async check => { sites.value = []; siteIds.value = []; const rows = result(await engineeringIterationApi.sites(siteSearch.value)); check(); if (mayRead(siteActions)) sites.value = rows.filter(row => row.enabled) }) }
function verifyRelease(row: ReleaseView, parent: BaselineView) {
  const s = scope.value
  if (!s || !mayRead(row.readActions) || row.dispatch.environmentId !== s.environmentId || row.dispatch.tenantId !== s.tenantId || row.dispatch.evidenceMode !== s.evidenceMode || !sameRef(row.dispatch.command.baseline, parent.reference)) throw new Error('委托原件的读取权限或基线范围已变化。')
}
async function releaseRows(parent: BaselineView, p: number, check: () => void) {
  releases.value = []
  const rows = result(await baselineApi.releases(parent.reference.id, p)); check()
  rows.forEach(row => verifyRelease(row, parent)); releases.value = rows; releasePage.value = p
}
async function loadReleases(p: number) { const parent = current.value; if (parent) await run(check => releaseRows(parent, p, check)) }
async function delegate() {
  const s = scope.value, parent = current.value
  if (!s || !parent || locked.value || !canDelegate()) return
  const command = { baseline: parent.reference, technicalManifestDigest: parent.original.manifest.digest, purpose: purpose.value, targetRefs: sites.value.filter(site => siteIds.value.includes(site.reference.id)).map(site => site.reference) }
  await run(async check => {
    await saveBaseline(s, 'RELEASE', parent.reference.id, check, operationId => baselineApi.requestRelease({ ...command, operationId }), canDelegate)
    check(); const fresh = result(await baselineApi.read(parent.reference.id)); check(); verify(fresh); current.value = fresh
    await releaseRows(fresh, 1, check); notice.value = '用途委托已登记，可按原请求核对 REL 回执。'
  })
}
async function reconcile(row: ReleaseView) {
  const parent = current.value
  if (!parent || !has('release-request') || locked.value) return
  await run(async check => {
    const outcome = result(await baselineApi.releaseReceipt(row.dispatch.command.operationId)); check(); verifyRelease(outcome, parent)
    if (outcome.dispatchDigest !== row.dispatchDigest) throw new Error('回执与原委托不一致。')
    await releaseRows(parent, releasePage.value, check); notice.value = outcome.link ? '已核对 REL 的发布关联。' : 'REL 尚未返回该委托的业务回执。'
  })
}
async function recover(close: boolean, manual = true) {
  const s = scope.value, original = pending.value
  if (!s || !original || recovering.value || close && !canClose(original.action)) return
  if (manual) recoveryBackoff.stop()
  const generation = epoch, checkPage = pageGuard()
  const check = () => {
    checkPage()
    if (scope.value !== s || close && !canClose(original.action)) throw new Error('当前范围或操作权限已变化。')
  }
  recovering.value = true
  try {
    const v = await resolveBaseline(s, original, close, check, verify)
    check()
    recoveryMessage.value = v.state === 'UNKNOWN' ? '结果仍未知，将继续按原键查询。' : v.state === 'COMMITTED' ? '原操作已提交，请打开原件。' : '未提交操作已结束。'
    if (manual && v.state !== 'UNKNOWN') { clearPrivate(); await loadList(1) }
  } catch (e: any) {
    try {
      check()
      if ([401, 403].includes(e?.response?.status)) clearPrivate()
      if (e instanceof BaselineRejection) recoveryMessage.value = e.message
      else if (pendingBaseline(s)) recoveryMessage.value = e?.response ? '原操作仍待确认，将按保留的原键查询。' : e?.message || '结果仍未知，将继续按原键查询。'
    } catch { /* 丢弃已失效范围的响应。 */ }
  } finally {
    if (live && epoch === generation) {
      recovering.value = false
      try { checkPage(); restorePending(); scheduleRecovery() } catch { /* 旧身份不能继续查询。 */ }
    }
  }
}
async function whereUsed() { const id = current.value?.reference.id; if (id) await run(async check => { const v = result(await baselineApi.usage(id)); check(); uses.value = v.filter(row => mayRead(row.readActions)) }) }
async function compare() {
  const after = current.value?.reference.id, before = compareId.value
  diff.value = ''
  if (after && before) await run(async check => {
    const v = result(await baselineApi.diff(before, after))
    check()
    if (v.before.id === before && v.after.id === after && mayRead(v.readActions)) diff.value = JSON.stringify(v.changes, null, 2)
  })
}
function clear() { epoch++; recoveryBackoff.stop(); busy.value = recovering.value = recoveryBlocked.value = false; search.value = ''; clearPrivate(); scope.value = null; pending.value = null; error.value = notice.value = recoveryMessage.value = '' }
function changed() { clear(); if (authenticationCanRead()) void reload() }
function storage(e: StorageEvent) {
  if (scope.value && (e.key === null || e.key === baselineStorageKey(scope.value))) {
    restorePending()
    if (pending.value) void recover(false, false)
  }
}
watch(canRead, v => { if (!v) clear() })
onMounted(async () => { window.addEventListener(AUTH_EVENT, changed); window.addEventListener(engineeringAuthorityEvent, changed); window.addEventListener('storage', storage); if (!permissions.loaded) await permissions.loadMyActions(); if (live) void reload() })
onBeforeUnmount(() => { live = false; clear(); window.removeEventListener(AUTH_EVENT, changed); window.removeEventListener(engineeringAuthorityEvent, changed); window.removeEventListener('storage', storage) })
</script>
<style scoped>
.baseline-page{display:grid;gap:18px;padding:24px;color:var(--el-text-color-primary)}header,nav{display:flex;gap:12px;align-items:center;flex-wrap:wrap}header{justify-content:space-between}section{padding:18px;border:1px solid var(--el-border-color);border-radius:8px;background:var(--el-bg-color)}label{display:grid;gap:6px;margin:8px 0}button,input,select,textarea{font:inherit;padding:8px;max-width:100%;border:1px solid var(--el-border-color);border-radius:4px;background:var(--el-bg-color);color:inherit;box-sizing:border-box}button{cursor:pointer;margin:4px}button:disabled{opacity:.5;cursor:default}p,pre,li{white-space:pre-wrap;overflow-wrap:anywhere}[role=alert]{color:var(--el-color-danger)}:focus-visible{outline:2px solid var(--el-color-primary);outline-offset:2px}@media(max-width:600px){.baseline-page{padding:12px}section{padding:12px}}
</style>
