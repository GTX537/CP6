<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { sendIterationCommand } from '@/auth/iterationCommandRecovery'
import { deviation, type DevProposal, type DevScope, type DevSession, type DevState } from '@/api/plm/engineeringDeviation'
import DeviationClaimView from './DeviationClaimView.vue'

const permissions = usePermissionStore()
const has = (key: string) => permissions.loaded && permissions.has('plm-engineering-deviation:' + key)
const disciplines: Record<string,string> = { ENGINEERING: '工程', QUALITY: '质量', CUSTOMER: '客户' }
const verdicts: Record<string,string> = { SUPPORTED: '有据支持', OPPOSED: '反对', UNKNOWN: '待核', NON_WAIVABLE: '不可豁免' }
const actions = {
  PROPOSE: ['propose', '提交申请或后继'], ENGINEERING: ['engineering', '记录工程意见'], QUALITY: ['quality', '记录质量意见'],
  CUSTOMER: ['customer', '记录客户确认'], OPENING: ['meter', '签认原计量起点'], ACCEPT: ['decide', '接受限定偏离'],
  REJECT: ['decide', '拒绝本申请'], STOP: ['stop', '停止新用']
} as const
type Action = keyof typeof actions
const scopeFields: Record<keyof DevScope, string> = { sourceId: '原工程修订 UUID', sourceVersion: '原工作版本', sourceDigest: '工作原件 SHA-256', position: '原差异位置', baselineVersion: '基线版本', site: '站点', configuration: '配置', objectScope: '对象或批次范围', purpose: '用途' }
function blankScope(): DevScope { return { sourceId: '', sourceVersion: '', sourceDigest: '', position: '', baselineVersion: '', site: '', configuration: '', objectScope: '', purpose: '' } }
function blankProposal(): DevProposal {
  return { application: '', kind: 'DEVIATION', scope: blankScope(), difference: '', nonconformance: null, occurredAt: null,
    discoveredAt: null, from: null, until: null, meter: null, total: null, conditions: '', requiresCustomer: false }
}
function blankMeter() { return { profile: 'AFFECTED_UNIT', event: '', unit: '', precision: 0, deduplicationScope: '', mode: 'INCREMENTAL', observationOwnerId: '' } }
const session = ref<DevSession>(), rows = ref<string[]>([]), current = ref<DevState>(), page = ref(1)
const proposal = ref(blankProposal()), meter = ref(blankMeter()), measure = ref(false), action = ref<Action>('PROPOSE')
const reservationProfiles: Record<string, string> = { AFFECTED_UNIT: 'REL-UNIT-START-v1',
  DEVIATING_MATERIAL_INPUT: 'REL-QUANTITY-ENTRY-v1', DEVIATION_OPERATION_COUNT: 'REL-OPERATION-OCCURRENCE-v1' }
const verdict = ref('SUPPORTED'), evidence = ref(''), evidenceVersion = ref(''), used = ref(''), held = ref(''), reason = ref('')
const selected = ref(''), history = ref<number>(), historical = ref(false), compare = ref(blankScope()), applicability = ref('')
const status = ref(''), pending = ref(false), busy = ref(false)
let epoch = 0, selection = 0, assessment = 0
const canRead = computed(() => has('query') && permissions.has('plm-engineering-revision:query'))
const policy = computed(() => current.value?.pending ?? current.value?.accepted?.policy ?? current.value?.rejected?.policy)
function eligible(a: Action) {
  if (!session.value?.fieldsWritable || !canRead.value || !has(actions[a][0]) || historical.value) return false
  const state = current.value, draft = state?.pending, actor = session.value.actorId
  if (selected.value && !state) return false
  if (a === 'PROPOSE') return !draft
  if (a === 'STOP') return !!state?.accepted && !state.stopped
  if (!draft) return false
  if (a === 'OPENING') return !state?.exposure && draft.proposal.meter?.observationOwnerId === actor
  if (draft.applicant === actor) return false
  if (a === 'ACCEPT') {
    const p = draft.proposal, required = p.requiresCustomer ? ['ENGINEERING','QUALITY','CUSTOMER'] : ['ENGINEERING','QUALITY']
    return !!state?.exposure && !!p.meter && p.total !== null && !!p.from && !!p.until && Date.now() < Date.parse(p.until)
      && draft.assessments.every(v => v.opinion.verdict === 'SUPPORTED')
      && required.every(kind => draft.assessments.some(v => v.discipline === kind))
  }
  return a === 'REJECT' || !draft.assessments.some(v => v.discipline === a || v.actorId === actor)
}
const writable = computed(() => eligible(action.value) && !pending.value && !!reason.value.trim())
function key(s: DevSession) { return ['cp6_deviation_v1', s.environmentId, s.tenantId, s.actorId].join(':') }
function check(e: number, stamp: string) {
  if (epoch !== e || stamp !== identityStamp() || !canRead.value) throw new Error('权限或登录身份已变化，请重新读取。')
}
function message(e: unknown) {
  const code = (e as { response?: {data?: {message?: string}} })?.response?.data?.message
  return code ? '操作未完成（' + code + '）' : e instanceof Error ? e.message : '请求未完成，请查询原操作。'
}
function clearForm() {
  proposal.value = blankProposal(); meter.value = blankMeter(); measure.value = false; reason.value = ''; verdict.value = 'SUPPORTED'
  evidence.value = ''; evidenceVersion.value = ''; held.value = ''; used.value = ''; applicability.value = ''; compare.value = blankScope()
}
async function load(id: string, version?: number) {
  const e = epoch, stamp = identityStamp(), n = ++selection
  selected.value = id; current.value = undefined; historical.value = version !== undefined; clearForm()
  if (!id || !canRead.value) return
  try {
    const value = await deviation.read(id, version); check(e, stamp)
    if (n !== selection) return
    current.value = value
    if (policy.value) {
      proposal.value = JSON.parse(JSON.stringify(policy.value.proposal))
      for (const field of ['from','until','occurredAt','discoveredAt'] as const) {
        const value = proposal.value[field]
        if (value) {
          proposal.value[field] = localTime(value)
        }
      }
      compare.value = { ...proposal.value.scope }
      if (proposal.value.meter) { meter.value = { ...proposal.value.meter }; measure.value = true }
    }
  } catch (error) { if (e === epoch && n === selection) status.value = message(error) }
}
async function recover(close = false) {
  const s = session.value
  if (!s || !canRead.value) return
  const e = epoch, stamp = identityStamp(), k = key(s), raw = localStorage.getItem(k)
  pending.value = raw !== null
  if (!raw) return
  if (busy.value) return
  if (!navigator.locks?.request) throw new Error('浏览器无法协调原操作，请保留原键。')
  await navigator.locks.request(k, { ifAvailable: true }, async lock => {
    check(e, stamp)
    if (!lock || localStorage.getItem(k) !== raw) return
    const original = JSON.parse(raw)
    const originalAction = actions[original.action as Action]
    if (close && (!s.fieldsWritable || !originalAction || !has(originalAction[0]))) throw new Error('当前没有封闭该原操作的权限。')
    const result = await deviation.operation(original.operationId, close ? { scopeId: original.scopeId, sourceId: original.sourceId, action: original.action } : undefined)
    check(e, stamp)
    if (localStorage.getItem(k) !== raw) return
    if (result.state === 'UNKNOWN') { status.value = '原操作结果待确认。'; return }
    if (result.state !== 'CLOSED' && (result.state !== 'COMMITTED' || result.result?.operationId !== original.operationId
      || result.result?.scopeId !== original.scopeId || result.result?.event !== original.action || result.result?.version !== original.version))
      throw new Error('回执与原操作不一致，请保留原键。')
    localStorage.removeItem(k); pending.value = false
    status.value = result.state === 'CLOSED' ? '原键已封闭。' : '已确认原操作。'
    if (result.result) await load(result.result.scopeId)
  })
}
async function list() {
  const e = epoch, stamp = identityStamp(), requested = page.value
  try { const ids = await deviation.list(requested); check(e, stamp); if (page.value === requested) rows.value = ids }
  catch (error) { if (e === epoch) status.value = message(error) }
}
async function refresh() {
  const e = ++epoch, stamp = identityStamp()
  ++selection; session.value = undefined; current.value = undefined; selected.value = ''; rows.value = []; status.value = ''
  historical.value = false; pending.value = false; busy.value = false; history.value = undefined; page.value = 1; clearForm()
  if (!canRead.value) return
  try {
    const s = await deviation.session(); check(e, stamp); session.value = s
    await recover(); check(e, stamp); await list()
  } catch (error) { if (e === epoch) status.value = message(error) }
}
function localTime(value: string) {
  const time = new Date(value)
  return new Date(time.getTime() - time.getTimezoneOffset() * 60000).toISOString().slice(0, 23)
}
function instant(field: 'from' | 'until' | 'occurredAt' | 'discoveredAt') {
  const value = proposal.value[field], original = policy.value?.proposal[field]
  if (original && value === localTime(original)) return original
  return value ? new Date(value).toISOString() : null
}
async function submit() {
  const s = session.value, a = action.value, original = current.value, e = epoch, stamp = identityStamp()
  if (!s || busy.value || !writable.value) return
  busy.value = true
  const k = key(s), id = selected.value || crypto.randomUUID(), op = crypto.randomUUID()
  try {
    if (!navigator.locks?.request) throw new Error('浏览器无法协调多个页面的写入。')
    await navigator.locks.request(k, { ifAvailable: true }, async lock => {
      const guard = () => {
        check(e, stamp)
        if (!lock || !writable.value || original !== current.value || action.value !== a || localStorage.getItem(k)) throw new Error('当前不可写，请查询原操作或刷新版本。')
      }
      guard()
      const p = proposal.value
      const body = { operationId: op, scopeId: id, expectedVersion: original?.version ?? 0, action: a, reason: reason.value,
        proposal: a === 'PROPOSE' ? { ...p, meter: measure.value ? meter.value : null, total: p.total || null,
          claimBasis: measure.value && p.kind === 'DEVIATION' && p.claimBasis
            ? { ...p.claimBasis, profile: reservationProfiles[meter.value.profile] } : undefined,
          nonconformance: p.kind === 'CONCESSION' ? p.nonconformance : null,
          from: instant('from'), until: instant('until'), occurredAt: p.kind === 'CONCESSION' ? instant('occurredAt') : null,
          discoveredAt: p.kind === 'CONCESSION' ? instant('discoveredAt') : null } : null,
        opinion: ['CUSTOMER','QUALITY','ENGINEERING'].includes(a) ? { verdict: verdict.value, evidence: evidence.value, evidenceVersion: evidenceVersion.value } : null,
        opening: a === 'OPENING' ? { used: used.value, held: held.value, evidence: evidence.value, evidenceVersion: evidenceVersion.value } : null }
      const originalKey = { operationId: op, scopeId: id, sourceId: a === 'PROPOSE' ? proposal.value.scope.sourceId : policy.value!.proposal.scope.sourceId, version: body.expectedVersion + 1, action: a }
      const receipt = await sendIterationCommand(k, originalKey, guard, () => deviation.command(body))
      check(e, stamp)
      if (receipt.operationId !== op || receipt.scopeId !== id || receipt.event !== a || receipt.version !== body.expectedVersion + 1) throw new Error('回执与原操作不一致。')
      if (JSON.parse(localStorage.getItem(k) ?? 'null')?.operationId === op) localStorage.removeItem(k)
      status.value = '已保存版本 ' + receipt.version; await load(id); await list()
    })
  } catch (error) { if (e === epoch) status.value = message(error) }
  finally { if (e === epoch) { pending.value = !!localStorage.getItem(k); busy.value = false } }
}
async function assess() {
  const e = epoch, n = selection, request = ++assessment, stamp = identityStamp()
  applicability.value = ''
  try {
    const r = await deviation.assess(selected.value, { ...compare.value })
    check(e, stamp)
    if (n !== selection || request !== assessment) return
    applicability.value = r.devScopeMatches
      ? '匹配生效政策 ' + r.effectivePolicyNumber + '，余额 ' + r.effectiveBalance + '，仍需独立 REL 用途许可。'
      : '当前 DEV 范围或效力不满足。' + (r.effectiveBalance == null ? '' : '该政策扣除全部未结占额后的余额为 ' + r.effectiveBalance + '。')
  } catch (error) { if (e === epoch && n === selection && request === assessment) status.value = message(error) }
}
watch(compare, () => { ++assessment; applicability.value = '' }, { deep: true, flush: 'sync' })
function lookup(close: boolean) { const e = epoch; void recover(close).catch(error => { if (e === epoch) status.value = message(error) }) }
const events = [AUTH_EVENT, 'cp6-workspace-authority-changed']
function storage(e: StorageEvent) { if (e.key?.startsWith('cp6_deviation_v1:') || e.key?.startsWith('cp6_auth') || !e.key) void refresh() }
watch(() => [permissions.loaded, permissions.actionKeys], refresh, { flush: 'sync' })
onMounted(() => { for (const ev of events) window.addEventListener(ev, refresh); window.addEventListener('storage', storage); void refresh() })
onBeforeUnmount(() => { ++epoch; for (const ev of events) window.removeEventListener(ev, refresh); window.removeEventListener('storage', storage) })
</script>

<template>
  <main>
    <h1>临时工程偏离</h1>
    <p role="status">{{ status }}</p>
    <template v-if="canRead && session">
      <nav>
        <label>限制谱系<select :value="selected" @change="load(($event.target as HTMLSelectElement).value)">
          <option value="">新申请</option><option v-for="id in rows" :key="id">{{ id }}</option>
        </select></label>
        <button :disabled="page === 1" @click="page--; list()">上一页</button><button :disabled="rows.length < 40" @click="page++; list()">下一页</button>
      </nav>
      <p v-if="pending">有待确认原操作。 <button @click="lookup(false)">查询原键</button> <button @click="lookup(true)">封闭未提交原键</button></p>
      <section v-if="current">
        <h2>谱系版本 {{ current.version }}</h2>
        <label>历史版本<input v-model.number="history" type="number" min="1"></label>
        <button :disabled="!history" @click="load(selected, history)">读历史</button> <button @click="load(selected)">读当前</button>
        <p>本版办理　{{ current.lastActor }} · {{ current.recordedAt }} · {{ current.lastReason }}</p>
        <p>已接受政策 {{ current.accepted?.policy.number ?? '无' }} · 待审政策 {{ current.pending?.number ?? '无' }} · 最近拒绝政策 {{ current.rejected?.policy.number ?? '无' }} · {{ current.stopped ? '已停止新用' : '按决定和期限核验' }}</p>
        <p>期初已用 U {{ current.exposure?.opening.used ?? '未知' }} · 期初未结 H {{ current.exposure?.opening.held ?? '未知' }} · 批准时的期初余额 {{ current.balance ?? '未知' }}</p>
        <p v-if="current.accepted">接受决定　{{ current.accepted.decider }} · {{ current.accepted.decidedAt }} · {{ current.accepted.reason }} · 实际生效起点 {{ current.accepted.effectiveFrom }}</p>
        <p v-if="current.rejected">拒绝决定　{{ current.rejected.decider }} · {{ current.rejected.decidedAt }} · {{ current.rejected.reason }}</p>
        <p v-if="current.exposure">原计量依据　{{ current.exposure.opening.evidence }} · {{ current.exposure.opening.evidenceVersion }} · {{ current.exposure.actorId }}</p>
        <details v-for="entry in [current.accepted?.policy, current.pending, current.rejected?.policy].filter(Boolean)" :key="entry!.number">
          <summary>政策 {{ entry!.number }} · {{ entry!.proposal.application }}</summary>
          <p>{{ entry!.proposal.kind === 'CONCESSION' ? '事后让步' : '事前偏离' }} · {{ entry!.proposal.difference }} · {{ entry!.proposal.conditions }}</p>
          <p v-for="(label, k) in scopeFields" :key="k">{{ label }}　{{ entry!.proposal.scope[k] }}</p>
          <p v-if="entry!.proposal.meter">原发生事件 {{ entry!.proposal.meter.event }} · 去重范围 {{ entry!.proposal.meter.deduplicationScope }} · 精度 {{ entry!.proposal.meter.precision }} · 原观察人 {{ entry!.proposal.meter.observationOwnerId }}</p>
          <p v-if="entry!.proposal.claimBasis">最大暴露依据　{{ entry!.proposal.claimBasis.boundary }} · 工序实例 {{ entry!.proposal.claimBasis.occurrenceId }}</p>
          <p>有效期 {{ entry!.proposal.from }} — {{ entry!.proposal.until }} · 上限 {{ entry!.proposal.total }} {{ entry!.proposal.meter?.unit }}</p>
          <p>原不符合 {{ entry!.proposal.nonconformance }} · 发生 {{ entry!.proposal.occurredAt }} · 发现 {{ entry!.proposal.discoveredAt }} · 提交 {{ entry!.submittedAt }}</p>
          <p v-for="v in entry!.assessments" :key="v.discipline">{{ disciplines[v.discipline] }} · {{ verdicts[v.opinion.verdict] }} · {{ v.actorId }} · {{ v.opinion.evidence }} · {{ v.opinion.evidenceVersion }}</p>
        </details>
        <details v-if="!historical"><summary>核对当前用途范围</summary>
          <label v-for="(label, k) in scopeFields" :key="k">{{ label }}<input v-model="compare[k]"></label>
          <button @click="assess">核对 DEV 范围</button> {{ applicability }}
        </details>
      </section>
      <form v-if="!historical" @submit.prevent="submit">
        <h2>办理</h2>
        <label>动作<select v-model="action"><option v-for="(v, k) in actions" :key="k" :value="k" :disabled="!eligible(k)">{{ v[1] }}</option></select></label>
        <fieldset v-if="action === 'PROPOSE'"><legend>偏离申请</legend>
          <label>申请编号<input v-model="proposal.application" required></label>
          <label>性质<select v-model="proposal.kind"><option value="DEVIATION">事前偏离</option><option value="CONCESSION">事后让步</option></select></label>
          <label v-for="(label, k) in scopeFields" :key="k">{{ label }}<input v-model="proposal.scope[k]" required></label>
          <label>技术差异<input v-model="proposal.difference" required></label>
          <template v-if="proposal.kind === 'CONCESSION'"><label>原不符合编号<input v-model="proposal.nonconformance" required></label>
            <label>实际发生时间<input v-model="proposal.occurredAt" type="datetime-local" step="any" required></label><label>发现时间<input v-model="proposal.discoveredAt" type="datetime-local" step="any" required></label></template>
          <label>生效时间<input v-model="proposal.from" type="datetime-local" step="any"></label><label>截止时间<input v-model="proposal.until" type="datetime-local" step="any"></label>
          <label>专业条件<input v-model="proposal.conditions" required></label><label><input v-model="proposal.requiresCustomer" type="checkbox">需客户确认</label>
          <label><input v-model="measure" type="checkbox">已有计量依据</label>
          <template v-if="measure"><label>计量对象<select v-model="meter.profile"><option value="AFFECTED_UNIT">受影响实物</option><option value="DEVIATING_MATERIAL_INPUT">偏离材料投入</option><option value="DEVIATION_OPERATION_COUNT">受限操作次数</option></select></label>
            <label>真实事件<input v-model="meter.event" required></label><label>单位<input v-model="meter.unit" required></label>
            <label>精度<input v-model.number="meter.precision" type="number" min="0" max="9" required></label><label>去重范围<input v-model="meter.deduplicationScope" required></label>
            <label>方式<select v-model="meter.mode"><option value="INCREMENTAL">增量</option><option value="CUMULATIVE">累计</option></select></label>
            <label>原观察人 UUID<input v-model="meter.observationOwnerId" required></label><label>新总上限<input v-model="proposal.total" inputmode="decimal"></label></template>
        </fieldset>
        <fieldset v-if="action === 'PROPOSE' && measure && proposal.kind === 'DEVIATION'">
          <legend>预约与偏离暴露</legend>
          <label><input type="checkbox" :checked="!!proposal.claimBasis" @change="proposal.claimBasis = proposal.claimBasis ? null : { profile: '', occurrenceId: '', boundary: '' }">以指定 REL 预约份额全量为最大暴露</label>
          <template v-if="proposal.claimBasis">
            <p>基线、站点和配置须填写原件的 UUID@版本#摘要。对象或批次、用途及计量边界须与原预约一致。</p>
            <label>原预约工序实例 UUID<input v-model.trim="proposal.claimBasis.occurrenceId" required></label>
            <label>原预约计量边界<input v-model.trim="proposal.claimBasis.boundary" required></label>
          </template>
        </fieldset>
        <fieldset v-if="['QUALITY','ENGINEERING','CUSTOMER','OPENING'].includes(action)"><legend>原依据</legend>
          <template v-if="action === 'OPENING'"><label>已用量<input v-model="used" required></label><label>尚未结清的最大暴露<input v-model="held" required></label></template>
          <label v-else>意见<select v-model="verdict"><option value="SUPPORTED">有据支持</option><option value="OPPOSED">反对</option><option value="UNKNOWN">待核</option><option value="NON_WAIVABLE">不可豁免</option></select></label>
          <label>原证据编号<input v-model="evidence" required></label><label>证据版本<input v-model="evidenceVersion" required></label>
        </fieldset>
        <label>办理理由<input v-model="reason" required></label><button :disabled="busy || !writable">{{ actions[action][1] }}</button>
      </form>
    </template>
    <DeviationClaimView v-if="canRead" />
  </main>
</template>

<style scoped>
main { max-width: 68rem; margin: auto; padding: 1.5rem; }
fieldset, section, nav, details { margin-block: 1rem; padding: 1rem; border: 1px solid #ccd3da; }
label { display: inline-flex; flex-direction: column; gap: .25rem; margin: .4rem .8rem .4rem 0; }
input, select, button { padding: .4rem; }
button { cursor: pointer; }
</style>
