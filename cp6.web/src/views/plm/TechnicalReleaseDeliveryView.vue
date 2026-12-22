<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import i18n from '@/i18n'
import { usePermissionStore } from '@/stores/permission'
import type { BaselineScope, ReleaseView } from '@/api/plm/engineeringBaselines'
import { workOrderReleaseApi } from '@/api/mes/workOrderRelease'
import { releaseUse } from '@/api/plm/releaseUse'
import { technicalRelease as api } from '@/api/plm/technicalRelease'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { engineeringAuthorityEvent, useEngineeringSourcePermissions } from '@/auth/engineeringSourcePermissions'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { sameWorkOrderId as same, digestValue } from '@/auth/workOrderIntakeRecovery'
import { matchesAttempt, matchesIssue, matchesOverview, originalWorkOrder, sameRef, type Attempt, type Issue,
  type Overview, type Target, type TargetRow } from '@/auth/technicalRelease'

type PendingSend = { stamp: string; state: 'UNKNOWN'; kind: 'send'; rootId: string; body: Attempt }
type Pending = { stamp: string; state: 'UNKNOWN'; kind: 'issue'; body: Issue } | PendingSend
const props = defineProps<{ scope: BaselineScope; intents: ReleaseView[] }>()
const permissions = usePermissionStore()
const has = (a: string) => permissions.loaded && permissions.has(a)
const readable = () => has('plm-release-use:query') && has('mes-work-order:query') && has('plm-engineering-baseline:query')
const canIssue = () => readable() && has('plm-release-use:technical.issue')
const canSend = () => readable() && has('plm-release-use:technical.send') && has('mes-work-order:technical.receive')
const selection = ref(''), root = ref(''), snapshot = ref(''), requirements = ref('ROUTING_DOCUMENTS')
const reason = ref(''), releaseId = ref(''), version = ref(1), status = ref(''), busy = ref(false)
const pending = ref<Pending>(), retry = ref<Pending>(), overview = ref<Overview>()
const resumable = ref(false)
const draft = ref<{ command: ReleaseView['dispatch']['command']; targets: Target[] }>()
const successor = ref<{ id: string; version: number }>()
const locked = computed(() => busy.value || !!pending.value)
const channel = () => ['cp6-technical-delivery-v1', props.scope.environmentId, props.scope.tenantId,
  props.scope.actorId, props.scope.evidenceMode].join(':')
const labels: Record<string,string> = { UNKNOWN:'未知', RECEIVED:'已收件', ACCEPTED:'已接受', REJECTED:'已拒绝',
  NEEDS_DATA:'待补资料', READY:'已就绪', BLOCKED:'受阻' }
let epoch = 0, alive = true
function invalidate() { retry.value = undefined; epoch++; busy.value = false }
function clearDraft() {
  invalidate(); draft.value = undefined; successor.value = undefined
  reason.value = root.value = snapshot.value = selection.value = ''; requirements.value = 'ROUTING_DOCUMENTS'
}
function clear() {
  clearDraft(); releaseId.value = ''; version.value = 1; overview.value = pending.value = undefined; status.value = ''; resumable.value = false
}
const mayRead = useEngineeringSourcePermissions(clear)
watch([reason, root, snapshot, selection, requirements, draft, successor], invalidate, { deep: true, flush: 'sync' })
watch([releaseId, version], () => { invalidate(); overview.value = undefined }, { flush: 'sync' })
watch(() => props.intents, clearDraft, { flush: 'sync' })
function load() {
  const raw = localStorage.getItem(channel())
  if (!raw) return undefined
  const record = JSON.parse(raw) as Pending
  if (record.stamp !== identityStamp()) { localStorage.removeItem(channel()); return undefined }
  if (record.state !== 'UNKNOWN' || !['issue','send'].includes(record.kind) ||
    !same(record.body?.releaseId,record.body?.releaseId) || !same(record.body?.operationId,record.body?.operationId))
    throw new Error('原操作记录损坏，请保留原件。')
  return record
}
function removeRecord(record: Pending) {
  if (localStorage.getItem(channel()) === JSON.stringify(record)) localStorage.removeItem(channel())
  pending.value = load(); resumable.value = false
}
function errorText(error: unknown) {
  const code = (error as { response?: { data?: { message?: string } } })?.response?.data?.message ?? ''
  const reasons: Record<string,string> = {
    TECHNICAL_WINDOW_CLOSED:'不在有效窗口内，请核对当前许可。', REL_SUSPENDED:'许可已暂停，请核对当前决定。',
    TECHNICAL_TARGET_MISMATCH:'工单范围、用途或许可不一致，请重新读取原件。',
    TECHNICAL_REVISION_CHANGED:'发布版本已变化，请先查询新版本。', TECHNICAL_RELEASE_SUPERSEDED:'已有后继版本，请查询后继。',
    TECHNICAL_USE_REDELIVERY:'内容未变，请在原版本上补发。', TECHNICAL_RETRY:'本次已回滚，可用原键重试。',
    ORIGINAL_OPERATION_INPUT_CONFLICT:'原键对应另一份正文，请核对原操作。', RESOURCE_NOT_FOUND:'请核对对象及当前读取权限。',
  }
  return i18n.global.t('plm.technicalDelivery.' + (Object.hasOwn(reasons,code) ? code : 'unavailable'),
    reasons[code] ?? '暂时无法核实，请检查权限和原件。')
}
async function run(work: (active: () => boolean) => Promise<void>) {
  if (busy.value || !readable()) return
  const request = ++epoch, stamp = identityStamp(), identity = channel()
  const active = () => alive && request === epoch && stamp === identityStamp() && identity === channel() && readable()
  busy.value = true; status.value = ''
  try { await work(active) }
  catch (error) { if (active()) status.value = pending.value ? '原操作结果未明，请核对原操作。' : errorText(error) }
  finally { if (alive && request === epoch) busy.value = false }
}
async function add() {
  if (locked.value || !canIssue()) return
  const intent = props.intents.find(i => same(i.dispatch.command.operationId,selection.value))
  const r = root.value.toLowerCase(), sid = snapshot.value.toLowerCase()
  if (!intent || !same(r,r) || !same(sid,sid) || !mayRead(intent.readActions)) { status.value = '请选择委托并填写有效的工单和快照标识。'; return }
  const command = intent.dispatch.command
  await run(async active => {
    const view = await releaseUse.read(command.operationId)
    if (!active() || !canIssue()) return
    const p = view.snapshot, auth = view.authorization
    if (!mayRead(view.readActions) || !p || !auth || p.state !== 'SIGNED' || !same(p.dispatchId,command.operationId) ||
        !sameRef(auth,auth,'Main.Plm.UseAuthorization.v1') || !same(p.authorizationId,auth.id) || String(p.version) !== auth.version ||
        !sameRef(p.scope.baseline,command.baseline,'Main.Plm.EngineeringBaseline.v1') || p.scope.dispatchDigest !== intent.dispatchDigest ||
        p.scope.manifestDigest !== command.technicalManifestDigest || p.scope.purpose !== command.purpose ||
        !command.targetRefs.some(x => sameRef(x,p.scope.site,'Main.Space.PhysicalSiteIdentity.v1')) ||
        !(Date.parse(p.scope.from) < Date.parse(p.scope.until)) || Date.parse(p.scope.until) <= Date.now()) {
      status.value = '委托缺少相符的已签署许可，请核对站点、用途和有效期。'; return
    }
    const existing = draft.value
    if (existing && (!sameRef(existing.command.baseline,command.baseline,'Main.Plm.EngineeringBaseline.v1') ||
        existing.command.purpose !== command.purpose || existing.targets.some(x => same(x.rootId,r)))) {
      status.value = '只能添加相同基线和用途下的不同工单。'; return
    }
    const wo = await workOrderReleaseApi.context(r,sid)
    if (!active() || !canIssue()) return
    if (!same(r,wo.rootId) || !same(sid,wo.snapshotId) || !digestValue(wo.snapshotDigest) || wo.purpose !== command.purpose)
      throw new Error('工单原件不相符。')
    draft.value = { command, targets: [...(existing?.targets ?? []), { rootId:r, snapshotId:sid, snapshotDigest:wo.snapshotDigest,
      dispatchId:command.operationId, site:p.scope.site, authorization:auth, requirements:requirements.value, from:p.scope.from, until:p.scope.until }] }
    root.value = snapshot.value = ''
  })
}
async function read() {
  const id = releaseId.value.toLowerCase(), v = version.value
  if (locked.value || !same(id,id) || !Number.isSafeInteger(v) || v < 1) return
  overview.value = undefined
  await run(async active => {
    const result = await api.read(id,v)
    if (!active()) return
    if (!matchesOverview(id,v,result,props.scope)) throw new Error('返回的发布版与目标原件不一致。')
    overview.value = result
  })
}
function startSuccessor() {
  if (!overview.value || locked.value || !canIssue()) return
  const r = overview.value.release
  clearDraft()
  successor.value = { id:r.releaseId, version:r.revision }
}
async function recheckSource(record: PendingSend, active: () => boolean) {
  resumable.value = false
  status.value = '原操作结果未明，请核对原操作。'
  const c = record.body
  // 原版查询失败不能作为投递已回滚的依据。只用完整原版补齐旧记录，不从收件反推工单。
  const original = await api.read(c.releaseId,c.revision).catch(() => undefined)
  if (!active() || !original || localStorage.getItem(channel()) !== JSON.stringify(record)) return
  const rootId = originalWorkOrder(c,original,props.scope)
  if (!rootId) return
  if (!Object.hasOwn(record,'rootId')) {
    const restored = { ...record, rootId }
    localStorage.setItem(channel(),JSON.stringify(restored))
    pending.value = restored
  } else if (!same(record.rootId,rootId)) return
  status.value = '已核实原版工单，原操作结果未明，请再次核对原操作。'
}
async function complete(record: Pending, recover: boolean, active: () => boolean) {
  const c = record.body
  let v: number
  if (record.kind === 'issue') {
    const result = recover ? await api.original(c.releaseId,c.operationId) : await api.issue(record.body)
    if (!active()) return
    if (!matchesIssue(record.body,result,props.scope)) throw new Error('原发布版不匹配。')
    v = result.revision
  } else {
    if (!Object.hasOwn(record,'rootId') || !same(record.rootId,record.rootId)) return recheckSource(record,active)
    resumable.value = false
    const result = recover ? await api.attempt(record.body) : await api.send(record.body)
    if (!active()) return
    if (!matchesAttempt(record.body,result,props.scope,record)) return recheckSource(record,active)
    v = record.body.revision
    if (!result.receipt) {
      resumable.value = true
      status.value = '投递尝试已登记，收件仍未知。可继续原尝试或核对原操作。'
      return
    }
  }
  removeRecord(record)
  if (record.kind === 'issue') clearDraft()
  retry.value = undefined; releaseId.value = c.releaseId; version.value = v
  status.value = record.kind === 'issue' ? '发布版已签发，请查询逐目标交付。' : '已取回工单收件原结果，请刷新查看当前状态。'
  if (record.kind === 'send') { busy.value = false; await read() }
}
function recover() {
  return run(async active => {
    resumable.value = false
    pending.value = load()
    if (pending.value) await complete(pending.value,true,active)
  })
}
function resume() {
  const record = pending.value
  if (!resumable.value || record?.kind !== 'send' || !canSend()) return
  return run(async active => {
    if (localStorage.getItem(channel()) !== JSON.stringify(record)) { pending.value = load(); resumable.value = false; return }
    await complete(record,false,active)
  })
}
async function write(record: Pending) {
  const allowed = () => record.kind === 'issue' ? canIssue() : canSend()
  if (!allowed() || locked.value) return
  await run(async active => {
    await navigator.locks.request(channel(), { mode:'exclusive', ifAvailable:true }, async lock => {
      if (!lock || !active() || !allowed()) throw new Error('其他页面正在操作。')
      pending.value = load()
      if (pending.value) return
      const s = await releaseUse.session()
      if (!active() || !allowed()) return
      if (!s.fieldsWritable || !same(s.actorId,props.scope.actorId) || !same(s.tenantId,props.scope.tenantId) ||
        !same(s.environmentId,props.scope.environmentId) || s.evidenceMode !== props.scope.evidenceMode) {
        status.value = '当前身份或字段权限不允许提交。'; return
      }
      localStorage.setItem(channel(),JSON.stringify(record)); pending.value = record
      try { await complete(record,false,active) }
      catch (error) {
        if (!active()) return
        const code = (error as { response?: { data?: { message?: string } } })?.response?.data?.message
        if (code === 'TECHNICAL_RETRY' || definitiveRejection(error)) {
          removeRecord(record); retry.value = code === 'ORIGINAL_OPERATION_INPUT_CONFLICT' ? undefined : record
          status.value = errorText(error)
        } else throw error
      }
    })
  })
}
function issue() {
  const d = draft.value
  if (!d?.targets.length || !reason.value.trim() || !canIssue()) return
  if (retry.value?.kind === 'issue') return write(retry.value)
  const body = { operationId:crypto.randomUUID(), releaseId:successor.value?.id ?? crypto.randomUUID(),
    expectedRevision:successor.value?.version ?? 0, baseline:d.command.baseline, manifestDigest:d.command.technicalManifestDigest,
    purpose:d.command.purpose, reason:reason.value.trim(), targets:d.targets }
  return write({ stamp:identityStamp(), kind:'issue', state:'UNKNOWN', body:JSON.parse(JSON.stringify(body)) as Issue })
}
function send(row: TargetRow) {
  if (!overview.value?.targets.includes(row) || !canSend()) return
  const n = row.notice
  if (retry.value?.kind === 'send' && same(retry.value.body.deliveryId,n.deliveryId)) return write(retry.value)
  return write({ stamp:identityStamp(), kind:'send', state:'UNKNOWN', rootId:n.scope.rootId, body:{ operationId:crypto.randomUUID(),
    releaseId:n.releaseId, revision:n.revision, targetId:n.targetId, scopeVersion:n.scopeVersion,
    deliveryId:n.deliveryId, payloadDigest:row.payloadDigest } })
}
function reset() { clear(); if (readable()) void recover() }
watch(() => props.scope,reset)
onMounted(() => {
  window.addEventListener(AUTH_EVENT,reset); window.addEventListener(engineeringAuthorityEvent,reset)
  if (localStorage.getItem(channel())) void recover()
})
onBeforeUnmount(() => {
  alive = false; epoch++
  window.removeEventListener(AUTH_EVENT,reset); window.removeEventListener(engineeringAuthorityEvent,reset)
})
</script>

<template>
  <section v-if="readable()" class="technical-delivery" :aria-busy="busy">
    <h2>工单技术发布</h2>
    <p>发布后逐项投递。收件、接受与技术准备由工单责任人分别确认。</p>
    <p v-if="status" role="status">{{ status }}</p>
    <div v-if="pending">
      <p>原操作 {{ pending.body.operationId }} · {{ pending.kind === 'issue' ? '签发' : '投递' }}</p>
      <button data-test="recover" :disabled="busy" @click="recover">核对原操作</button>
      <button v-if="resumable && canSend()" data-test="resume" :disabled="busy" @click="resume">按原键继续投递</button>
    </div>
    <fieldset v-if="canIssue()" :disabled="locked">
      <legend>{{ successor ? '从第 ' + successor.version + ' 版建立后继，须重新列出全部目标' : '新发布版' }}</legend>
      <label>技术交付委托<select v-model="selection" aria-label="技术交付委托">
        <option value="">请先查询委托记录</option>
        <option v-for="i in intents" :key="i.dispatch.command.operationId" :value="i.dispatch.command.operationId">
          {{ i.dispatch.command.purpose }} · {{ i.dispatch.command.operationId }}
        </option>
      </select></label>
      <label>工单根标识<input v-model.trim="root" aria-label="工单根标识"></label>
      <label>制造快照标识<input v-model.trim="snapshot" aria-label="制造快照标识"></label>
      <label>准备条件<select v-model="requirements"><option value="ROUTING_DOCUMENTS">工艺与文件</option>
        <option value="ROUTING_DOCUMENTS_MATERIALS">工艺、文件与材料明细</option></select></label>
      <button data-test="add" @click="add">核对并添加目标</button>
      <ol><li v-for="(item,i) in draft?.targets" :key="item.rootId">
        工单 {{ item.rootId }} · 站点 {{ item.site.id }} · 许可 {{ item.authorization.id }} 第 {{ item.authorization.version }} 版
        <p>{{ item.from }} 至 {{ item.until }} · {{ item.requirements === 'ROUTING_DOCUMENTS' ? '工艺与文件' : '工艺、文件与材料明细' }}</p>
        <button data-test="remove" @click="draft?.targets.splice(i,1)">移除目标</button>
      </li></ol>
      <label>发布依据<input v-model="reason" aria-label="发布依据" maxlength="500"></label>
      <button data-test="issue" :disabled="!draft?.targets.length || !reason.trim()" @click="issue">签发完整目标集合</button>
      <button data-test="clear" @click="clearDraft">清空草稿</button>
    </fieldset>
    <div class="lookup">
      <label>发布标识<input v-model.trim="releaseId" aria-label="发布标识" :disabled="!!pending"></label>
      <label>发布版本<input v-model.number="version" aria-label="发布版本" type="number" min="1" :disabled="!!pending"></label>
      <button data-test="read" :disabled="locked" @click="read">查询交付原件</button>
    </div>
    <template v-if="overview">
      <h3>第 {{ overview.release.revision }} 版 · 必需目标 {{ overview.required }} 项</h3>
      <p>{{ overview.release.reason }} · 历史待处置 {{ overview.release.outstanding.length }} 项</p>
      <button v-if="canIssue()" :disabled="locked" data-test="successor" @click="startSuccessor">建立后继草稿</button>
      <article v-for="row in overview.targets" :key="row.notice.deliveryId">
        <strong>目标 {{ row.notice.targetId }} · 范围第 {{ row.notice.scopeVersion }} 版</strong>
        <p>工单 {{ row.notice.scope.rootId }} · 交付 {{ row.notice.deliveryId }}</p>
        <p>尝试 {{ row.attempts.length }} 次 · {{ row.original ? '已收件' : '收件未知' }} · 业务答复{{ labels[row.original?.response ?? 'UNKNOWN'] }} · 准备{{ labels[row.original?.readiness ?? 'UNKNOWN'] }} · 实际采用未知</p>
        <p v-if="row.original?.blocker">当前阻塞依据 {{ row.original.blocker }}</p>
        <ul><li v-for="item in row.original?.history" :key="item.operationId">第 {{ item.version }} 版 · {{ labels[item.state] }} · {{ item.reason }} · {{ item.recordedAt }}</li></ul>
        <button v-if="canSend()" data-test="send" :disabled="locked" @click="send(row)">{{ row.attempts.length ? '补发原件' : '投递原件' }}</button>
      </article>
    </template>
  </section>
</template>

<style scoped>
.technical-delivery { overflow-wrap:anywhere }
fieldset, .lookup { display:flex; flex-wrap:wrap; gap:12px; align-items:end; padding:14px; margin:14px 0; border:1px solid var(--el-border-color) }
label { display:grid; gap:5px; min-width:0 }
input, select { max-width:100%; min-width:0; padding:7px }
ol { flex-basis:100%; margin:0 }
article { padding:14px 0; border-top:1px solid var(--el-border-color) }
</style>
