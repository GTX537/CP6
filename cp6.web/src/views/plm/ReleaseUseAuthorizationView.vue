<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { releaseUse, type UseMeter, type UsePending, type UseScope, type UseSession, type UseSnapshot } from '@/api/plm/releaseUse'
import type { ReleaseView } from '@/api/plm/engineeringBaselines'
import type { EngineeringReference } from '@/api/plm/engineeringProducts'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { engineeringAuthorityEvent, useEngineeringSourcePermissions } from '@/auth/engineeringSourcePermissions'
import { sendIterationCommand } from '@/auth/iterationCommandRecovery'
import { createRecoveryBackoff } from '@/auth/financeOperationRecovery'

const props = defineProps<{ intents: ReleaseView[]; occurrences: string[] }>()
const permissions = usePermissionStore()
const has = (action: string) => permissions.loaded && permissions.has('plm-release-use:' + action)
const mayRead = useEngineeringSourcePermissions(changed)
const grants = { APPLY: 'apply', POLICY: 'policy', SIGN: 'decide', REJECT: 'decide', SUSPEND: 'control', REVOKE: 'control', EXPIRE: 'control' } as const
type Action = keyof typeof grants
const labels: Record<Action,string> = { APPLY: '提交用途申请', POLICY: '确认本用途政策', SIGN: '独立签发', REJECT: '拒绝本次申请', SUSPEND: '暂停新用', REVOKE: '撤销许可', EXPIRE: '登记到期' }
const stateNames: Record<string,string> = { APPLIED: '待评审', ASSESSED: '已评审，待签发', RequiredFenced: '缺少必需专业依据', SIGNED: '已签发', REJECTED: '已拒绝', SUSPENDED: '已暂停', REVOKED: '已撤销', EXPIRED: '已到期' }
const session = ref<UseSession>()
const selection = ref(''), site = ref(''), detail = ref<UseSnapshot | null>(), readActions = ref<string[]>([])
const choices = computed(() => props.intents.filter(x => session.value
  && x.dispatch.environmentId === session.value.environmentId && x.dispatch.tenantId === session.value.tenantId
  && x.dispatch.evidenceMode === session.value.evidenceMode && mayRead(x.readActions)))
const intent = computed(() => choices.value.find(x => x.dispatch.command.operationId === selection.value))
const pending = ref<UsePending>(), notice = ref(''), busy = ref(false), historical = ref(false), version = ref<number>()
const requestedAmounts = ref<string[]>([]), authorization = ref<EngineeringReference | null>(null)
const objective = ref(''), destination = ref(''), stop = ref(''), from = ref(''), until = ref(''), reason = ref('')
const blankMeter = (): UseMeter => ({ occurrenceId: '', profile: 'REL-UNIT-START-v1', unit: '', boundary: '', objectScope: '', maximum: '' })
const meter = ref(blankMeter()), additional = ref<UseMeter[]>([])
const observations = ref<{ limit: UseMeter; method: string; record: string }[]>([])
const conditions = { DESIGN_CONFIRMATION:'设计确认', PRODUCTION_READINESS:'生产准备', VER_PLAN:'验证计划', QA:'质量', CUSTOMER:'客户', DEV:'偏离', TOOL_QUALIFICATION:'现场工具资格' }
const reviewForm = () => Object.keys(conditions).map(condition => ({ condition, choice:'', basis:'' }))
const suitability = ref(reviewForm())

const required = computed(() => session.value?.requiredConditions[intent.value?.dispatch.command.purpose ?? ''] ?? [])
const backoff = createRecoveryBackoff()
let generation = 0, reads = 0, alive = true
const key = (s: UseSession) => ['cp6_release_use_v1',s.environmentId,s.evidenceMode,s.tenantId,s.actorId].join(':')
function guard() {
  const stamp = identityStamp(), g = generation
  return () => { if (!alive || !has('query') || stamp !== identityStamp() || generation !== g) throw new Error('读取资格已变化。') }
}
function clearForm() {
  detail.value = undefined; readActions.value = []; historical.value = false; version.value = undefined; requestedAmounts.value = []; authorization.value = null
  site.value = objective.value = destination.value = stop.value = from.value = until.value = reason.value = ''; observations.value = []
  meter.value = blankMeter(); additional.value = []; suitability.value = reviewForm(); reads++
}
function reset() {
  generation++; backoff.stop(); selection.value = ''; session.value = undefined; pending.value = undefined
  clearForm(); notice.value = ''; busy.value = false
}
function loadPending(s: UseSession) {
  const raw = localStorage.getItem(key(s))
  if (raw === null) return undefined
  const p = JSON.parse(raw) as UsePending
  if (!p.operationId || !p.dispatchId || !Object.hasOwn(grants,p.action)) throw new Error('原操作记录无法解析。')
  return p
}
function clearMatching(s: UseSession,p: UsePending) {
  if (localStorage.getItem(key(s)) === JSON.stringify(p)) localStorage.removeItem(key(s))
  pending.value = loadPending(s)
}
async function recover(close = false) {
  const s = session.value
  if (!s) return
  const p = loadPending(s)
  pending.value = p
  if (!p) { backoff.stop(); return }
  const check = guard()
  if (close && (!s.fieldsWritable || !has(grants[p.action as Action]) || p.action === 'POLICY' && !has('meter'))) return
  const o = close ? await releaseUse.close(p) : await releaseUse.operation(p.operationId)
  check()
  if (!mayRead(o.readActions)) throw new Error('原操作的读取资格已变化。')
  if (o.state === 'COMMITTED' && o.result?.operationId === p.operationId && o.result.dispatchId === p.dispatchId || o.state === 'CLOSED') {
    clearMatching(s,p); backoff.stop(); notice.value = o.state === 'CLOSED' ? '原操作已关闭。' : '已取回原操作结果。'
    if (selection.value === p.dispatchId) await read()
  } else { notice.value = '正在核对原操作。'; backoff.schedule(() => void start()) }
}
async function start() {
  if (!alive || !has('query')) return
  const check = guard()
  try {
    const s = await releaseUse.session(); check(); session.value = s
    await recover()
  } catch { try { check(); notice.value = '许可服务暂不可读，稍后再查原操作。'; backoff.schedule(() => void start()) } catch { /* 旧身份已失效。 */ } }
}
function changed() { reset(); void start() }
async function read(targetVersion?: number) {
  const row = intent.value, sequence = ++reads, check = guard()
  detail.value = undefined; readActions.value = []; authorization.value = null
  historical.value = targetVersion !== undefined
  if (!row) return
  try {
    const v = await releaseUse.read(row.dispatch.command.operationId,targetVersion); check()
    if (sequence !== reads || intent.value !== row) return
    if (!mayRead(v.readActions) || v.snapshot && (v.snapshot.dispatchId !== row.dispatch.command.operationId || v.snapshot.scope.dispatchDigest !== row.dispatchDigest))
      throw new Error('用途申请与所选委托不一致。')
    if (v.snapshot?.authorizationId && (v.authorization?.id !== v.snapshot.authorizationId
      || v.authorization.owner !== 'Main.Plm.UseAuthorization.v1' || v.authorization.version !== String(v.snapshot.version)))
      throw new Error('签发原件与所选许可版本不一致。')
    readActions.value = v.readActions; detail.value = v.snapshot; authorization.value = v.authorization
    const limits = v.snapshot ? [v.snapshot.scope.meter,...(v.snapshot.scope.additionalMeters ?? [])] : []
    requestedAmounts.value = limits.map(limit => limit.maximum)
    observations.value = limits.map(limit => ({ limit, method:'', record:'' }))
  } catch { if (sequence === reads) notice.value = '无法读取该版用途申请。' }
}
function permitted(action: Action) {
  const d = detail.value, s = session.value
  if (!s?.fieldsWritable || !has(grants[action]) || !intent.value || historical.value || !mayRead(readActions.value) || d === undefined) return false
  if (action === 'APPLY') return d === null
  if (!d) return false
  const independent = d.applicant !== s.actorId && d.engineeringRequester !== s.actorId
  if (action === 'POLICY') return independent && has('meter') && d.state === 'APPLIED'
  if (action === 'SIGN') return independent && d.policyActor !== s.actorId && d.state === 'ASSESSED' && Date.parse(d.scope.until) > Date.now()
  if (action === 'REJECT') return independent && ['APPLIED','ASSESSED','RequiredFenced'].includes(d.state)
  if (action === 'SUSPEND') return d.state === 'SIGNED'
  return ['SIGNED','SUSPENDED'].includes(d.state) && (action !== 'EXPIRE' || Date.parse(d.scope.until) <= Date.now())
}
function application(): UseScope | undefined {
  const r = intent.value, target = r?.dispatch.command.targetRefs.find(x => x.id === site.value)
  const limits = [meter.value,...additional.value]
  if (!r || !target || ![objective.value,destination.value,stop.value].every(s => s.trim())
    || !(Date.parse(from.value) < Date.parse(until.value)) || !limits.every(m => props.occurrences.includes(m.occurrenceId)
      && [m.unit,m.boundary,m.objectScope].every(s => s.trim()) && m.maximum.length <= 28
      && /^(?:0\.[0-9]*[1-9]|[1-9][0-9]*(?:\.[0-9]*[1-9])?)$/.test(m.maximum)
      && (m.profile === 'REL-QUANTITY-ENTRY-v1' || !m.maximum.includes('.')))
    || new Set(limits.map(m => JSON.stringify([m.profile,m.occurrenceId,m.objectScope,m.boundary,m.unit]))).size !== limits.length) return
  const c = r.dispatch.command
  return { dispatchId:c.operationId, dispatchDigest:r.dispatchDigest, baseline:c.baseline, manifestDigest:c.technicalManifestDigest,
    site:target,purpose:c.purpose,activity:'MANUFACTURE',objective:objective.value,destination:destination.value,stopCondition:stop.value,
    meter:{ ...meter.value },additionalMeters:additional.value.map(m => ({...m})),from:new Date(from.value).toISOString(),until:new Date(until.value).toISOString() }
}
function writable(action: Action) {
  return permitted(action) && !!reason.value.trim() && (action !== 'APPLY' || !!application())
    && (action !== 'POLICY' || !!required.value.length && !!observations.value.length && observations.value.every(o => !!o.method.trim() && !!o.record.trim())
      && suitability.value.every(r => (required.value.includes(r.condition) || !!r.choice) && !!r.basis.trim()))
}
async function submit(action: Action) {
  const s = session.value, row = intent.value, check = guard()
  if (!s || !row || busy.value || pending.value || !writable(action)) return
  const p = { operationId:crypto.randomUUID(),dispatchId:row.dispatch.command.operationId,action }
  const body = { ...p,expectedVersion:detail.value?.version ?? 0, reason:reason.value,
    application:action === 'APPLY' ? application() : null,
    policy:action === 'POLICY' ? {
      required:[...new Set([...required.value,...suitability.value.filter(r => r.choice === 'required').map(r => r.condition)])],
      observations:observations.value.map(o => ({limit:{...o.limit},method:o.method,record:o.record})),
      applicability:suitability.value.map(r => ({condition:r.condition,required:required.value.includes(r.condition) || r.choice === 'required',basis:r.basis}))
    } : null }
  busy.value = true
  try {
    await navigator.locks.request(key(s), async () => {
      const fresh = await releaseUse.session(); check()
      if (!fresh.fieldsWritable || key(fresh) !== key(s)) throw new Error('当前许可字段不可写。')
      const observed = await releaseUse.read(p.dispatchId); check()
      if (!mayRead(observed.readActions) || (observed.snapshot?.version ?? 0) !== body.expectedVersion
        || observed.snapshot?.state !== detail.value?.state) throw new Error('许可版本已变化，请读取当前版。')
      const verify = () => { check(); if (selection.value !== p.dispatchId || !writable(action) || loadPending(s)) throw new Error('当前操作条件已变化。') }
      await sendIterationCommand(key(s),p,verify,async () => {
        const r = await releaseUse.command(body); check()
        if (r.operationId !== p.operationId || r.dispatchId !== p.dispatchId || r.version !== body.expectedVersion + 1)
          throw new Error('原回执不一致。')
        clearMatching(s,p); return r
      })
    })
    check(); notice.value = '办理结果已登记。'; await read()
  } catch (error) {
    try {
      check()
      const code = (error as { response?: { data?: { message?: string } } })?.response?.data?.message
      notice.value = code ? '未能办理（' + code + '）。' : error instanceof Error ? error.message : '未取得办理结果，请核对原操作。'
    } catch { return }
  }
  finally { if (session.value === s) { busy.value = false; await start() } }
}
async function checkUse() {
  const d = detail.value, check = guard(), selectionVersion = reads
  if (!d?.authorizationId || historical.value || !mayRead(readActions.value)) return
  try {
    const limits = [d.scope.meter,...(d.scope.additionalMeters ?? [])].map((m,i) => ({...m,maximum:requestedAmounts.value[i] ?? ''}))
    const v = await releaseUse.check(d,{...d.scope,meter:limits[0]!,additionalMeters:limits.slice(1)}); check()
    if (selectionVersion === reads && mayRead(v.readActions)) notice.value = v.allowed ? '所选许可当前可用于该范围。' : '当前新用受阻（' + v.reason + '）。'
  } catch { if (selectionVersion === reads) notice.value = '当前资格无法确认。' }
}
watch(intent, () => { clearForm(); if (intent.value) void read() })
watch(() => has('query'), changed)
onMounted(() => { window.addEventListener(AUTH_EVENT,changed); window.addEventListener(engineeringAuthorityEvent,changed); void start() })
onBeforeUnmount(() => { alive=false; reset(); window.removeEventListener(AUTH_EVENT,changed); window.removeEventListener(engineeringAuthorityEvent,changed) })
</script>

<template>
  <section v-if="has('query')">
    <h2>REL 用途许可</h2>
    <p aria-live="polite">{{ notice }}</p>
    <div v-if="pending">原操作 {{ pending.operationId }}
      <button @click="start">核对原键</button>
      <button v-if="session?.fieldsWritable && has(grants[pending.action as Action]) && (pending.action !== 'POLICY' || has('meter'))" @click="recover(true).catch(() => notice = '关闭结果待核对。')">关闭未提交原键</button>
    </div>
    <label>选择基线的准确委托 <select v-model="selection"><option value="">请选择已查询的委托</option>
      <option v-for="r in choices" :key="r.dispatch.command.operationId" :value="r.dispatch.command.operationId">{{ r.dispatch.command.purpose }} · {{ r.dispatch.command.operationId }}</option>
    </select></label>
    <button v-if="intent && detail === undefined" @click="read()">重新读取当前许可</button>
    <template v-if="intent && mayRead(readActions)">
      <p>工程基线 {{ intent.dispatch.command.baseline.id }} · 用途 {{ intent.dispatch.command.purpose }}</p>
      <p>{{ detail ? stateNames[detail.state] : '待申请' }}</p>
      <div v-if="detail">
        <label>历史版本 <input v-model.number="version" type="number" min="1"></label>
        <button :disabled="!version" @click="read(version)">读取指定版</button><button @click="read()">回到当前版</button>
        <p>许可 {{ detail.authorizationId || '尚未签发' }} · 版本 {{ detail.version }} · 签署人 {{ detail.signer || '待签署' }}</p>
        <p>目标场所 {{ detail.scope.site.id }} · {{ detail.scope.meter.maximum }} {{ detail.scope.meter.unit }} · {{ detail.scope.from }} 至 {{ detail.scope.until }}</p>
        <details><summary>申请、计量与逐条件依据</summary>
          <p v-if="authorization">许可原件 {{ authorization.owner }} · {{ authorization.id }} v{{ authorization.version }} · {{ authorization.digest }}</p>
          <p>活动目标 {{ detail.scope.objective }} · 产物去向 {{ detail.scope.destination }} · 停止条件 {{ detail.scope.stopCondition }}</p>
          <p>冻结基线 v{{ detail.scope.baseline?.version }} · 配置 {{ detail.configuration?.id }} v{{ detail.configuration?.version }}</p>
          <p v-if="detail.technical">工程产品 {{ detail.technical.product.id }} v{{ detail.technical.product.version }} · 分类 {{ detail.technical.category }}</p>
          <p>技术摘要 {{ detail.scope.manifestDigest }} · 评审包摘要 {{ detail.reviewDigest }}</p>
          <p v-if="detail.technical?.outputRelations">输出关系 {{ detail.technical.outputRelations.id }} v{{ detail.technical.outputRelations.version }} · 绑定摘要 {{ detail.technical.outputBindingDigest }}</p>
          <ul><li v-for="m in [detail.scope.meter,...(detail.scope.additionalMeters ?? [])]" :key="JSON.stringify([m.occurrenceId,m.profile,m.objectScope,m.boundary,m.unit])">
            {{ m.profile }} · 工序 {{ m.occurrenceId }} · {{ m.objectScope }} · {{ m.boundary }} · 上限 {{ m.maximum }} {{ m.unit }}
          </li></ul>
          <p>原申请人 {{ detail.applicant }} · 政策签认人 {{ detail.policyActor || '待签认' }} · 政策原键 {{ detail.policyOperation || '待签认' }}</p>
          <p v-if="detail.policy">必需条件 {{ detail.policy.required.join('、') }}</p>
          <ul v-if="detail.policy"><li v-for="o in detail.policy.observations" :key="JSON.stringify(o.limit)">{{ o.limit.objectScope }} · {{ o.limit.profile }} · {{ o.limit.maximum }} {{ o.limit.unit }} · {{ o.method }} · {{ o.record }}</li></ul>
          <ul v-if="detail.policy"><li v-for="r in detail.policy.applicability" :key="r.condition">{{ conditions[r.condition as keyof typeof conditions] }} · {{ r.required ? '必需' : '本次不适用' }} · {{ r.basis }}</li></ul>
          <ul><li v-for="b in detail.basis" :key="b.condition">{{ b.condition }} · {{ b.owner }} · {{ b.id }} v{{ b.version }} · {{ b.evidence }}</li></ul>
          <p>本版办理人 {{ detail.actor }} · {{ detail.recordedAt }} · {{ detail.reason }}</p>
        </details>
        <fieldset v-if="detail.authorizationId && !historical"><legend>核对本次新用</legend>
          <label v-for="(m,i) in [detail.scope.meter,...(detail.scope.additionalMeters ?? [])]" :key="JSON.stringify([m.occurrenceId,m.profile,m.objectScope,m.boundary,m.unit])">
            {{ m.objectScope }} · {{ m.profile }} 拟用量（{{ m.unit }}）<input v-model.trim="requestedAmounts[i]" inputmode="decimal">
          </label><button @click="checkUse">按此准确范围核对当前新用</button>
        </fieldset>
      </div>
      <fieldset v-if="permitted('APPLY')"><legend>首次受控制造申请</legend>
        <label>场所 <select v-model="site"><option value="">请选择</option><option v-for="s in intent.dispatch.command.targetRefs" :key="s.id" :value="s.id">{{ s.id }} · v{{ s.version }}</option></select></label>
        <label>活动目标 <input v-model.trim="objective"></label><label>产物去向 <input v-model.trim="destination"></label>
        <label>停止条件 <input v-model.trim="stop"></label><fieldset v-for="(limit,index) in [meter,...additional]" :key="index"><legend>计量限制 {{ index + 1 }}</legend>
        <label>计量方式 <select v-model="limit.profile">
          <option value="REL-UNIT-START-v1">制造单位首次投产</option><option value="REL-QUANTITY-ENTRY-v1">净数量首次进入</option><option value="REL-OPERATION-OCCURRENCE-v1">操作实际开始</option>
        </select></label>
        <label>冻结工序 <select v-model="limit.occurrenceId"><option value="">请选择准确工序</option><option v-for="id in occurrences" :key="id" :value="id">{{ id }}</option></select></label>
        <label>物件或批次范围 <input v-model.trim="limit.objectScope"></label><label>工序与计量边界 <input v-model.trim="limit.boundary"></label>
        <label>上限 <input v-model.trim="limit.maximum" inputmode="decimal"></label><label>单位 <input v-model.trim="limit.unit"></label>
        <button v-if="index > 0" @click="additional.splice(index-1,1)">移除此限制</button></fieldset>
        <button @click="additional.push(blankMeter())">增加同时适用的计量限制</button>
        <label>开始 <input v-model="from" type="datetime-local"></label><label>截止 <input v-model="until" type="datetime-local"></label>
      </fieldset>
      <fieldset v-if="permitted('POLICY')"><legend>本次用途政策</legend><p>必需条件 {{ required.join('、') }}</p>
        <div v-for="o in observations" :key="JSON.stringify(o.limit)">
          <p>{{ o.limit.objectScope }} · {{ o.limit.profile }} · {{ o.limit.maximum }} {{ o.limit.unit }} · {{ o.limit.boundary }}</p>
          <label>计量观测办法 <input v-model.trim="o.method" maxlength="500"></label><label>原观测能力记录及版本 <input v-model.trim="o.record" maxlength="500"></label>
        </div>
        <div v-for="r in suitability" :key="r.condition">
          <label>{{ conditions[r.condition as keyof typeof conditions] }}
            <span v-if="required.includes(r.condition)">本用途必需</span>
            <select v-else v-model="r.choice"><option value="">请选择</option><option value="required">必需</option><option value="inapplicable">本次不适用</option></select>
          </label><label>判定依据及版本 <input v-model.trim="r.basis" maxlength="500"></label>
        </div>
      </fieldset>
      <template v-if="!historical && Object.keys(grants).some(a => permitted(a as Action))">
        <label>办理依据 <input v-model.trim="reason"></label>
        <template v-for="(label,action) in labels" :key="action"><button v-if="permitted(action)" :disabled="busy || !!pending || !writable(action)" @click="submit(action)">{{ label }}</button></template>
      </template>
    </template>
  </section>
</template>

<style scoped>
section { margin-block: 1.5rem; }
fieldset { margin-block: .8rem; }
label { display: inline-flex; flex-direction: column; gap: .25rem; margin: .4rem; }
details { overflow-wrap: anywhere; }
</style>
