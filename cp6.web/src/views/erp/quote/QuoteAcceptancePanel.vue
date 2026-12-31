<template>
  <p v-if="blocked" role="alert">{{ t(storageError) }}</p>
  <section v-else-if="visible" class="acceptance" :aria-label="t('客户整版接受')">
    <header>
      <h4>{{ t('客户决定与重新谈价') }} · {{ t('版本') }} {{ head.versionNo }}</h4>
      <div class="actions">
        <button type="button" data-accept-current :disabled="busy" @click="refresh">{{ t('核对当前状态') }}</button>
        <button type="button" data-accept-history :disabled="busy" @click="history">{{ t('查看决定历史') }}</button>
      </div>
    </header>
    <p v-if="head.phase !== 'SEALED'">
      {{ t(read || plan ? '当前已签发版本' : '最近封存版本') }} {{ head.versionNo }}{{ t('，后继工作稿不在本次办理范围内。') }}
    </p>
    <p v-if="currentRead?.knowledge === 'KNOWN'" data-accept-known>
      {{ t('当前接受有效') }} · {{ t('事实修订') }} {{ currentRead.fact?.revision }} · {{ currentRead.observedAt }}
    </p>
    <p v-else>{{ t('当前接受状态未确认') }}</p>
    <p v-if="historical" data-accept-record>
      {{ t('历史决定') }} <code>{{ historical.decisionId }}</code> · {{ t('登记时间') }} {{ historical.recordedAt }}
      · {{ t('客户答复时间') }} {{ historical.request.evidence.occurredAt }}
    </p>
    <p v-if="result" data-accept-result>
      {{ t('已登记整版接受') }} · {{ t('版本') }} {{ result.versionNo }} · {{ t('决定编号') }}
      <code>{{ result.decisionId }}</code> · {{ t('登记时间') }} {{ result.recordedAt }}
    </p>
    <p v-if="change" data-action-result>
      {{ t(outcomes[change.action]) }} · {{ t('版本') }} {{ change.versionNo }} · {{ change.recordedAt }}
      <code>{{ change.decisionId }}</code>
    </p>
    <p v-if="stopped" data-stop-history>
      {{ t('历史决定') }} · {{ t(outcomes[stopped.action]) }} · {{ stopped.recordedAt }}
      <code>{{ stopped.decisionId }}</code>
    </p>
    <template v-if="pending">
      <p>{{ t('原操作编号') }} <code>{{ pending.key }}</code> · {{ t('版本') }} {{ pending.version }}</p>
      <div class="actions">
        <button type="button" data-accept-recover :disabled="busy" @click="recover">{{ t('按原编号查回结果') }}</button>
        <button type="button" data-accept-check :disabled="busy" @click="inspect">{{ t('核对原请求') }}</button>
        <button v-if="retryable" type="button" data-accept-retry :disabled="busy" @click="resolve('retry')">
          {{ t('按原编号重试') }}
        </button>
        <button v-if="terminal" type="button" data-accept-end :disabled="busy" @click="resolve('end')">
          {{ t('再次核对并结束原请求') }}
        </button>
      </div>
    </template>
    <template v-else-if="!pendingFix && head.versionNo > 0 && !company && !stopped && !currentChange">
      <p>{{ t('仅登记客户对已签发整版报价的答复，不创建订单，不占用数量。') }}</p>
      <div class="actions">
        <label>{{ t('客户证据编号') }}
          <input v-model.trim="evidenceId" data-evidence-id maxlength="36" :disabled="busy" autocomplete="off">
        </label>
        <button type="button" data-evidence-query :disabled="busy || !id(evidenceId)" @click="lookup">
          {{ t('查询客户证据') }}
        </button>
      </div>
      <template v-if="read">
        <dl>
          <dt>{{ t('客户答复') }}</dt><dd>{{ t(votes[read.evidence.action]) }}</dd>
          <dt>{{ t('签发文件') }}</dt><dd>{{ read.evidence.basis.document.offerKey }} · {{ read.evidence.basis.document.documentId }}</dd>
          <dt>{{ t('客户代表') }}</dt><dd>{{ read.evidence.customerActor }}</dd>
          <dt>{{ t('答复时间') }}</dt><dd>{{ read.evidence.occurredAt }}</dd>
          <dt>{{ t('整版净额') }}</dt><dd>{{ read.evidence.basis.document.net }} {{ read.evidence.basis.document.currency }}</dd>
        </dl>
        <div class="actions">
          <label v-if="read.evidence.action === 'ACCEPT'">{{ t('关系续证编号（有受理来源且原证明已过期时填写）') }}
            <input v-model.trim="renewal" data-renewal-id maxlength="36" :disabled="busy" autocomplete="off">
          </label>
        <QuoteMappingRenewal v-if="read.evidence.action === 'ACCEPT'" :head="head" :body="head.body" :disabled="busy"
          :selected="renewal" stage="ACCEPT" :target="id(read.evidence.reference.id) ?? ''" @select="renewal = $event" />
          <button type="button" data-accept-preview :disabled="busy || (!!renewal && !id(renewal))" @click="preview">
            {{ t('预览') }}{{ t(votes[read.evidence.action]) }}
          </button>
        </div>
      </template>
      <div v-if="plan" class="confirmation">
        <p>{{ t('请核对客户答复与整版文件，部分接受或修改条件需重新协商。') }}</p>
        <p>{{ t('预览有效至') }} {{ plan.expiresAt }}</p>
        <button type="button" data-accept-submit :disabled="busy" @click="submit">
          {{ t('确认登记') }}{{ t(votes[plan.request.evidence.action]) }}
        </button>
      </div>
    </template>
    <template v-if="!pending && !pendingFix && currentChange?.action !== 'NEGOTIATE'">
      <div class="actions">
        <button v-if="!currentResult && !currentChange && !stopped && currentRead?.knowledge !== 'KNOWN'" type="button"
          data-quote-withdraw :disabled="busy" @click="choose('WITHDRAW')">{{ t('公司撤回') }}</button>
        <button v-if="head.phase === 'SEALED'" type="button" data-quote-negotiate :disabled="busy"
          @click="choose('NEGOTIATE')">{{ t('重新谈价') }}</button>
      </div>
      <div v-if="company" class="confirmation">
        <p>{{ t(company === 'NEGOTIATE' ? '将从本版建立同一报价的后继草稿。重新送审后，须先终结旧承诺并核实没有在用来源才能封存。'
          : '公司只能撤回尚未获客户接受的报价。已接受的报价须由客户提供撤销依据。') }}</p>
        <label>{{ t('办理原因') }}<input v-model.trim="reason" maxlength="500" data-action-reason :disabled="busy"></label>
        <div class="actions">
          <button type="button" data-action-submit :disabled="busy || !reason" @click="submitCompany">
            {{ t(company === 'NEGOTIATE' ? '确认建立后继草稿' : '确认公司撤回') }}
          </button>
          <button type="button" :disabled="busy" @click="choose()">{{ t('取消') }}</button>
        </div>
      </div>
    </template>
    <fieldset v-if="!pending" class="confirmation">
      <legend>{{ t('更正接受证据') }}</legend>
      <p>{{ t('只更正证据，保留客户原决定及已办订单。') }}</p>
      <p>{{ t('换证可以更正客户代表和时间，请提供同一客户对原签发文件的整版接受证据。') }}</p>
      <div v-if="pendingFix" class="actions">
        <span>{{ t('原操作编号') }} <code>{{ pendingFix.key }}</code></span>
        <button type="button" data-correction-recover :disabled="busy" @click="recoverFix">{{ t('查回更正结果') }}</button>
        <button type="button" data-correction-check :disabled="busy" @click="checkFix('read')">{{ t('核对更正请求') }}</button>
        <button v-if="retryable" type="button" data-correction-retry :disabled="busy" @click="checkFix('retry')">{{ t('按原编号重试更正') }}</button>
        <button v-if="terminal" type="button" data-correction-end :disabled="busy" @click="checkFix('end')">{{ t('再次核对并结束更正') }}</button>
      </div>
      <template v-else>
        <div class="actions">
          <label>{{ t('原版号') }}<input v-model.number="fixVersion" data-correction-version type="number" min="1" :max="head.versionNo" :disabled="busy"></label>
          <label>{{ t('原接受决定编号') }}<input v-model.trim="fixDecision" data-correction-decision maxlength="36" :disabled="busy"></label>
          <label>{{ t('专业评估编号') }}<input v-model.trim="assessmentId" data-assessment-id maxlength="36" :disabled="busy"></label>
          <button type="button" data-assessment-query :disabled="busy || !canQueryFix" @click="lookupFix">{{ t('查询原评估') }}</button>
        </div>
        <template v-if="assessment">
          <p>{{ t('客户决定') }} · {{ t('整版接受') }} · {{ assessment.assessment.decisionId }}</p>
          <p>{{ t('原事实修订') }} {{ assessment.fact.revision }} · {{ t(assessment.fact.status === 'PROVEN' ? '已证' : '未证') }}
            · {{ t('当前封存版') }} {{ assessment.latestSealed }} · {{ t('独立停止') }} {{ t(assessment.stopped ? '有' : '无') }}</p>
          <p>{{ t(assessment.assessment.finding === 'ACCEPTANCE_UNPROVEN' ? '原证据无法证明接受' : '替换历史佐证') }}
            · {{ assessment.assessment.reason }} <code>{{ assessment.assessment.evidence?.reference.id }}</code></p>
          <p v-if="assessment.disputed">{{ t('存在未解争议，当前效力未确认') }}</p>
        <dl v-if="assessment.assessment.evidence">
          <dt>{{ t('客户代表') }}</dt><dd>{{ assessment.assessment.evidence.customerActor }}</dd>
          <dt>{{ t('答复时间') }}</dt><dd>{{ assessment.assessment.evidence.occurredAt }}</dd>
          <dt>{{ t('收到时间') }}</dt><dd>{{ assessment.assessment.evidence.receivedAt }}</dd>
        </dl>
          <button type="button" data-correction-preview :disabled="busy" @click="previewFix">{{ t('预览全部订单影响') }}</button>
        </template>
        <template v-if="fixPlan">
          <p>{{ t(effects[fixPlan.commercialEffect]) }} · {{ t('可恢复当前接受') }} {{ t(fixPlan.canRestoreCurrent ? '是' : '否') }}
            · {{ t('涉及订单数') }} {{ fixPlan.orders.length }}</p>
          <ul><li v-for="o in fixPlan.orders" :key="o.orderId">
            {{ t('订单') }} {{ o.orderId }} · {{ t('采用回执') }} {{ o.receiptId }} · {{ t('分配') }} {{ o.allocationId }}
            · {{ t(fixPlan.read.assessment.evidence ? '须由订单方重新核实' : '阻断依赖此证据的新操作') }}
          </li></ul>
          <button type="button" data-correction-submit :disabled="busy || !fixPlan.canApply" @click="submitFix">{{ t('确认更正证据') }}</button>
        </template>
      </template>
      <p v-if="fixResult" data-correction-result>{{ t('已更正证据') }} · {{ t('原决定') }} {{ fixResult.fact.decisionId }}
        · {{ t(fixResult.fact.status === 'PROVEN' ? '已证' : '未证') }} · {{ t('事实修订') }} {{ fixResult.fact.revision }}
        · {{ t(effects[fixResult.commercialEffect]) }}</p>
    </fieldset>
    <p v-if="message" role="status">{{ t(message) }}</p>
    <QuoteOrderPanel v-if="ordersEnabled && head.versionNo > 0 && head.evidenceMode === 'REAL'"
      :key="head.eTag" :head="head" />
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT } from '@/auth/identity'
import http from '@/api/http'
import { historyFor, id, same, validReceipt } from './formalQuoteChecks'
import QuoteMappingRenewal from './QuoteMappingRenewal.vue'
import QuoteOrderPanel from './QuoteOrderPanel.vue'
import type { QuoteReceipt, QuoteReply } from './formalQuoteContract'
import { quoteOwner, useQuoteIdentity, validPublic, type PublicDocument } from './quoteDocument'
import { noStore, transformResponse } from './quoteDownload'
import {
  validAssessment, validCorrection, validPendingCorrection, correctionMatches, correctionResult, effects,
  type CorrectionRead, type CorrectionPlan, type PendingCorrection, type CorrectionReceipt, type CorrectionCheck,
  matchesCommand, matchesOutcome, validCommand, validControl, validCurrent, validHistory, validPlan, validRead, validStopHistory,
  type Acceptance, type AcceptanceCheck, type AcceptanceCurrent, type AcceptancePlan, type EvidenceRead, type PendingAcceptance,
  type ActionReceipt, type CompanyAction, type Outcome, type PendingCommand, type PendingCompany, type QuoteControl,
} from './quoteAcceptance'

const props = defineProps<{ head: QuoteReceipt }>()
const ordersEnabled = import.meta.env.VITE_CP6_QTN_ORDERS === 'true'
const emit = defineEmits<{ negotiated: [] }>()
const { t } = useI18n()
const { identityStamp, blocked } = useQuoteIdentity()
const login = identityStamp()
const owner = computed(() => quoteOwner(props.head))
const root = () => id(props.head.quoteId) ?? ''
const slot = () => 'cp6.quote.acceptance.v1/' + owner.value + '/' + root()
const base = () => '/main/v1/quotations/' + root()
const version = (n = props.head.versionNo) => base() + '/versions/' + n
const submitPath = (i: PendingCommand) => version(i.version) + (!('action' in i) ? '/customer-decisions'
  : i.action === 'WITHDRAW' ? '/control' : '/negotiations')
const config = (i: PendingCommand) => ({ headers: { 'If-Match': i.tag, 'Idempotency-Key': i.key }, transformResponse })
const clone = <T,>(v: T): T => JSON.parse(JSON.stringify(v))
const visible = ref(false)
const busy = ref(false)
const evidenceId = ref('')
const renewal = ref('')
const read = ref<EvidenceRead>()
const plan = ref<AcceptancePlan>()
const pending = ref<PendingCommand>()
const company = ref<CompanyAction>()
const reason = ref('')
const change = ref<ActionReceipt>()
const currentChange = computed(() => change.value?.versionNo === props.head.versionNo ? change.value : undefined)
const stopped = ref<ActionReceipt>()
const votes = { ACCEPT: '整版接受', REJECT: '客户拒绝', REVOKE_ACCEPTANCE: '客户撤销' }
const outcomes = { REJECT: '已登记客户拒绝', REVOKE_ACCEPTANCE: '已登记客户撤销', WITHDRAW: '公司已撤回', NEGOTIATE: '已建立后继草稿' }
const result = ref<Acceptance>()
const currentResult = computed(() => result.value?.versionNo === props.head.versionNo ? result.value : undefined)
const historical = ref<Acceptance>()
const currentRead = ref<AcceptanceCurrent>()
const message = ref('')
const retryable = ref(false)
const terminal = ref(false)
const storageError = '本机存档不可用，请恢复浏览器存储并刷新后核对原编号'
const lockError = '无法取得页面锁，请在支持页面锁的安全浏览器中稍后再试'
const verifyError = '核对失败，请保留原编号并稍后查回'
const uncertain = '接受结果未确认，请按原编号查回'
const reasons: Record<string, string> = {
  ASSESSMENT_UNAVAILABLE: '专业评估来源暂不可用，请稍后核对',
  ASSESSMENT_UNPROVEN: '无法核实专业评估，请核对评估原件和客户证据',
  CORRECTION_EVIDENCE_TIME_INVALID: '请核对原答复。答复须在签发时或之后、报价到期前，且不晚于原决定登记时间。收到时间不得早于答复，请更正证据后重新评估',
  ACCEPTANCE_EVIDENCE_MISMATCH: '请核对原客户、签发版本、正式文件和整版接受内容，再重新评估',
  CORRECTION_PLAN_STALE: '报价、证据或订单影响已改变，请重新查询评估',
  CORRECTION_PLAN_EXPIRED: '更正预览已过期，请重新查询评估',
  PRECONDITION_BODY_MISMATCH: '控制和证据版本不匹配，请重新核对评估',
  QUOTE_NOT_REJECTABLE: '只能登记客户对已签发且未接受报价的拒绝，请核对版本',
  QUOTE_NOT_ACCEPTED: '本版没有可撤销的客户接受，请核对答复和决定历史',
  CUSTOMER_REVOCATION_REQUIRED: '客户已接受，公司不能撤回。请凭客户的真实撤销答复办理',
  QUOTE_NOT_WITHDRAWABLE: '本版不能由公司撤回，请核对决定历史',
  QUOTE_STOPPED: '本版已停止，请核对决定历史',
  DRAFT_ALREADY_IN_PROGRESS: '已有后继工作稿，请重新读取报价后继续编辑',
  QUOTE_ADOPTIONS_UNPROVEN: '无法确认完整的订单来源清单，请联系经办人核实后重试',
  QUOTE_EXPIRED: '报价已过期，不能再登记接受',
  QUOTE_NOT_ISSUED: '请先核对该版报价的正式签发情况',
  QUOTE_REISSUE_REQUIRED: '无法证明原签发内容，请重新签发',
  QUOTE_ALREADY_ACCEPTED: '已登记过接受，请核对当前状态',
  QUOTE_STALE: '报价版本已改变，请重新读取',
  QUOTE_SOURCE_STALE: '报价来源已变化，请重新核对',
  ACCEPTANCE_PLAN_CHANGED: '接受预览已变化，请重新核对证据',
  ACCEPTANCE_PLAN_EXPIRED: '接受预览已过期，请再次核对后结束原请求',
  ACCEPTANCE_PLAN_SUPERSEDED: '报价已有后继版本或决定，请再次核对后结束原请求',
  CUSTOMER_EVIDENCE_UNAVAILABLE: '客户证据来源暂不可用，请稍后再查',
  CUSTOMER_EVIDENCE_CHANGED: '客户证据已变化，请重新查询',
  ACCEPTANCE_EVIDENCE_REQUIRED: '请提供有权代表客户的真实答复',
  EVIDENCE_DOCUMENT_MISMATCH: '客户证据与正式文件不一致，请核对签发版本',
  PARTIAL_ACCEPTANCE_REQUIRES_NEW_VERSION: '部分接受或改变条件需协商新版',
  OWNER_PARTICIPANT_UNPROVEN: '请核对当前客户关系，原证明已过期时请明确选择续证',
  QUOTE_RATE_CHANGED: '原汇率版本已不适用，请重新核对报价',
  BP_FROZEN: '客户已冻结，暂不能登记接受',
  COMMAND_KEY_REUSED: '编号已用于其他请求，请核对原件',
  TECHNICAL_RETRY: '本次未提交，请核对后按原编号重试',
  RESOURCE_NOT_FOUND: '请核对报价、客户证据和当前权限',
}
let sequence = 0
let alive = true
const active = (seq: number) => alive && visible.value && !!login && login === identityStamp() && seq === sequence
const fixSlot = () => 'cp6.quote.correction.v1/' + owner.value + '/' + root()
const fixPath = () => base() + '/acceptance-fact-corrections'
const fixVersion = ref(props.head.versionNo)
const fixDecision = ref('')
const assessmentId = ref('')
const assessment = ref<CorrectionRead>()
const fixPlan = ref<CorrectionPlan>()
const fixResult = ref<CorrectionReceipt>()
const pendingFix = ref<PendingCorrection>()
const canQueryFix = computed(() => Number.isSafeInteger(fixVersion.value) && fixVersion.value > 0 &&
  fixVersion.value <= props.head.versionNo && !!id(fixDecision.value) && !!id(assessmentId.value))
const fixConfig = (i: PendingCorrection) => ({ headers: { 'Idempotency-Key': i.key, 'If-Match': i.input.read.controlTag,
  'X-Acceptance-Fact-If-Match': i.input.read.factTag }, transformResponse })
function loadFix() {
  const raw = localStorage.getItem(fixSlot())
  if (raw == null) return
  const i = JSON.parse(raw) as PendingCorrection
  if (!validPendingCorrection(i, props.head)) throw Error(storageError)
  return i
}
function sameFix(i?: PendingCorrection) {
  const stored = loadFix()
  if (!i && !stored || i && stored && validPendingCorrection(i, props.head) && same(i, stored)) return true
  sync()
  return false
}
function lookupFix() {
  if (!canQueryFix.value) return
  const query = { versionNo: fixVersion.value, decisionId: id(fixDecision.value)!, assessmentId: id(assessmentId.value)! }
  assessment.value = fixPlan.value = fixResult.value = undefined
  return run(async seq => {
    const r = (await http.post<never, QuoteReply<CorrectionRead>>(fixPath() + '/query', query, { transformResponse })).data
    if (!active(seq)) return
    if (!validAssessment(r, props.head, query.versionNo, query.decisionId, query.assessmentId)) { message.value = verifyError; return }
    assessment.value = r
  })
}
function previewFix() {
  const original = assessment.value
  if (!original) return
  fixPlan.value = undefined
  return run(async seq => {
    const key = crypto.randomUUID()
    const p = (await http.post<never, QuoteReply<CorrectionPlan>>(fixPath() + '/preview',
      { readId: original.readId, correctionKey: key }, { transformResponse })).data
    if (!active(seq) || assessment.value !== original) return
    if (!validCorrection(p, props.head, original, key)) { message.value = verifyError; return }
    fixPlan.value = p
  })
}
function clearFix(i: PendingCorrection) {
  if (!sameFix(i)) return
  localStorage.removeItem(fixSlot())
  pendingFix.value = assessment.value = fixPlan.value = undefined
  retryable.value = terminal.value = false
}
function showFix(i: PendingCorrection, r: CorrectionReceipt) {
  if (!correctionResult(i, r, props.head)) { message.value = verifyError; return false }
  fixResult.value = r
  currentRead.value = plan.value = read.value = undefined
  return true
}
async function sendFix(i: PendingCorrection, seq: number, first: boolean) {
  retryable.value = terminal.value = false
  let reply: QuoteReply<CorrectionReceipt>
  try { reply = await http.post<never, QuoteReply<CorrectionReceipt>>(fixPath(), i.input, fixConfig(i)) }
  catch (error) {
    if (!active(seq) || !sameFix(i)) return
    const f = failure(error)
    explain(error, '更正结果未确认，请保留原编号并查回')
    if (first && f && [400, 409, 412, 422, 428].includes(f.status) && f.code !== 'COMMAND_KEY_REUSED' &&
        f.data.noEffectProven === true && Object.hasOwn(f.data, 'commandKey') && id(f.data.commandKey) === i.key) {
      clearFix(i)
      if (!Object.hasOwn(reasons, f.code)) message.value = '未登记更正，请重新核对原评估'
    }
    return
  }
  if (active(seq) && sameFix(i) && showFix(i, reply.data)) clearFix(i)
}
async function verifyFix(i: PendingCorrection) {
  const r = (await http.post<never, QuoteReply<CorrectionCheck>>(fixPath() + '/check', i.input, fixConfig(i))).data
  return correctionMatches(i, r, props.head) ? r : undefined
}
function submitFix() {
  const p = fixPlan.value
  if (!p || pendingFix.value || !assessment.value || !validCorrection(p, props.head, assessment.value, p.correctionKey)) return
  const i: PendingCorrection = { stamp: owner.value, key: p.correctionKey, root: root(), input: clone(p), sent: true }
  return run(seq => locked(seq, async () => {
    if (!sameFix() || !unchanged()) return
    const r = await verifyFix(i)
    if (!active(seq) || !sameFix() || !unchanged() || fixPlan.value !== p) return
    if (r?.knowledge === 'REGISTERED' && r.result) { if (showFix(i, r.result)) fixPlan.value = undefined; return }
    if (r?.knowledge !== 'NOT_OBSERVED' || r.result != null || r.reason != null) {
      fixPlan.value = undefined
      message.value = reasons[r?.reason ?? ''] ?? '当前条件已变化，请重新查询评估'
      return
    }
    localStorage.setItem(fixSlot(), JSON.stringify(i))
    pendingFix.value = i
    await sendFix(i, seq, true)
  }))
}
function recoverFix() {
  const i = pendingFix.value
  if (!i) return
  return run(async seq => {
    const r = (await http.get<never, QuoteReply<CorrectionReceipt>>('/main/v1/quotations/commands/' + i.key, { transformResponse })).data
    if (active(seq) && sameFix(i) && showFix(i, r)) await locked(seq, async () => clearFix(i))
  })
}
function checkFix(mode: 'read' | 'retry' | 'end') {
  const i = pendingFix.value
  if (!i) return
  const verify = async (seq: number) => {
    retryable.value = terminal.value = false
    const r = await verifyFix(i)
    if (!active(seq) || !sameFix(i)) return
    if (r?.knowledge === 'REGISTERED' && r.result && !r.reason && showFix(i, r.result)) {
      if (mode === 'read') await locked(seq, async () => clearFix(i))
      else clearFix(i)
      return
    }
    if (r?.knowledge === 'NOT_OBSERVED' && r.result == null && r.reason == null) {
      if (mode === 'retry') await sendFix(i, seq, false)
      else { retryable.value = true; message.value = '尚未查到更正，可以按原编号重试' }
      return
    }
    if (r?.knowledge === 'REJECTED' && !r.result && (r.reason === 'CORRECTION_PLAN_EXPIRED' || r.reason === 'CORRECTION_PLAN_STALE')) {
      if (mode === 'end') { clearFix(i); message.value = '已核实未登记，请重新查询评估'; return }
      terminal.value = true
    }
    message.value = reasons[r?.reason ?? ''] ?? verifyError
  }
  return run(seq => mode === 'read' ? verify(seq) : locked(seq, () => verify(seq)))
}
function invalidate() {
  sequence++
  busy.value = retryable.value = terminal.value = false
  message.value = ''
  plan.value = undefined
}
function conceal() {
  assessment.value = fixPlan.value = fixResult.value = undefined
  historical.value = result.value = currentRead.value = read.value = plan.value = undefined
  stopped.value = change.value = company.value = undefined
  reason.value = ''
  retryable.value = terminal.value = false
}
function load() {
  const value = localStorage.getItem(slot())
  if (value == null) return
  const i = JSON.parse(value) as PendingCommand
  if (!validCommand(i, props.head)) throw Error(storageError)
  return i
}
function sync() {
  invalidate()
  conceal()
  evidenceId.value = renewal.value = ''
  pending.value = pendingFix.value = undefined
  fixVersion.value = props.head.versionNo
  fixDecision.value = assessmentId.value = ''
  visible.value = !!owner.value && !!root() && !!login && login === identityStamp()
  if (visible.value) {
    try { pending.value = load(); pendingFix.value = loadFix() } catch { blocked.value = true; visible.value = false }
  }
}
function unchanged(i?: PendingCommand) {
  const saved = load()
  if (!saved && !i || saved && i && validCommand(i, props.head) && same(i, saved)) return true
  sync()
  return false
}
function storageChanged(event: StorageEvent) {
  if (!event.key || event.key === slot() || event.key === fixSlot() || login !== identityStamp()) sync()
}
watch([fixDecision, assessmentId, fixVersion], () => {
  invalidate()
  assessment.value = fixPlan.value = fixResult.value = undefined
}, { flush: 'sync' })
watch(evidenceId, () => { invalidate(); read.value = undefined; renewal.value = '' }, { flush: 'sync' })
watch(reason, invalidate, { flush: 'sync' })
watch(renewal, invalidate, { flush: 'sync' })
watch([root, owner, () => props.head.versionNo, () => props.head.eTag, () => props.head.phase], sync, { flush: 'sync' })
onMounted(() => { sync(); window.addEventListener(AUTH_EVENT, sync); window.addEventListener('storage', storageChanged) })
onBeforeUnmount(() => {
  alive = false
  sequence++
  window.removeEventListener(AUTH_EVENT, sync)
  window.removeEventListener('storage', storageChanged)
})
function failure(error: unknown) {
  const r = (error as { response?: { status: number; headers?: Record<string, unknown>
    data?: { code?: string | number; message?: string; commandKey?: string; noEffectProven?: boolean } } })?.response
  if (!r?.data || !noStore(r.headers?.['cache-control']) || !Object.hasOwn(r.data, 'code')) return
  const code = r.status === 404 && r.data.code === 404 && r.data.message === 'RESOURCE_NOT_FOUND' ? r.data.message : r.data.code
  if (typeof code === 'string' && code.trim()) return { code, status: r.status, data: r.data }
}
function explain(error: unknown, fallback: string) {
  const f = failure(error)
  const status = (error as { response?: { status?: number } })?.response?.status
  if (status === 404 || status === 403 || status === 401) conceal()
  message.value = f && Object.hasOwn(reasons, f.code) ? reasons[f.code]! : fallback
}
async function run(work: (seq: number) => Promise<void>) {
  if (busy.value || !active(sequence)) return
  const seq = ++sequence
  busy.value = true
  message.value = ''
  try { await work(seq) }
  catch (error) {
    if (!active(seq)) return
    if (error instanceof DOMException || error instanceof SyntaxError || error instanceof Error && error.message === storageError) {
      blocked.value = true
      conceal()
    } else explain(error, pending.value || pendingFix.value ? verifyError : '查询失败，请稍后重新核对')
  } finally { if (active(seq)) busy.value = false }
}
async function locked(seq: number, work: () => Promise<void>) {
  if (!navigator.locks) { message.value = lockError; return }
  let entered = false
  try {
    await navigator.locks.request(slot(), async () => {
      if (!active(seq)) return
      entered = true
      await work()
    })
  } catch (error) {
    if (entered) throw error
    if (active(seq)) message.value = lockError
  }
}
async function fetchEvidence(seq: number) {
  const selected = id(evidenceId.value)
  if (!selected) return
  const n = props.head.versionNo
  let seal = props.head
  if (seal.phase !== 'SEALED') {
    // 工作稿沿用上一封存版号，客户、币种和合计必须取该版原件。
    const { data } = await http.get<never, QuoteReply<QuoteReceipt>>(
      '/quotations/formal/' + root() + '?version=' + n, { transformResponse })
    if (!active(seq) || !unchanged()) return
    if (!validReceipt(data, root()) || data.request != null || quoteOwner(data) !== owner.value ||
        !historyFor(seal, data, n) || data.revision >= seal.revision) throw Error()
    seal = data
  }
  const doc = (await http.get<never, QuoteReply<PublicDocument>>(version() + '/document', { transformResponse })).data
  if (!active(seq) || !unchanged()) return
  if (!validPublic(doc, root(), n)) throw Error()
  const v = (await http.post<never, QuoteReply<EvidenceRead>>(base() + '/customer-evidence/query',
    { versionNo: n, evidenceId: selected }, { transformResponse })).data
  if (!active(seq) || !unchanged()) return
  if (!validRead(v, seal, doc, selected)) throw Error()
  return v
}
function lookup() {
  return run(async seq => {
    read.value = plan.value = undefined
    const v = await fetchEvidence(seq)
    if (active(seq) && v) read.value = v
  })
}
function preview() {
  const v = read.value
  if (!v || pending.value || renewal.value && !id(renewal.value)) return
  return run(async seq => {
    plan.value = undefined
    const p = (await http.post<never, QuoteReply<AcceptancePlan>>(version() + '/customer-decision-preview',
      { read: v, mappingRenewalId: id(renewal.value) }, { headers: { 'If-Match': v.controlTag }, transformResponse })).data
    if (!active(seq) || !unchanged()) return
    if (validPlan(p, props.head, v, renewal.value)) plan.value = p
    else message.value = '预览与已选证据不符，请重新核对'
  })
}
function clear(i: PendingCommand) {
  if (!unchanged(i)) return
  localStorage.removeItem(slot())
  pending.value = undefined
  retryable.value = terminal.value = false
  if (change.value?.action === 'NEGOTIATE' && id(change.value.commandKey) === id(i.key)) emit('negotiated')
}
function receive(i: PendingCommand, r: Outcome) {
  if (!matchesOutcome(i, r, props.head)) { message.value = verifyError; return false }
  if ('action' in r) change.value = r
  else result.value = r
  read.value = plan.value = currentRead.value = undefined
  retryable.value = terminal.value = false
  return true
}
async function send(i: PendingCommand, seq: number, first: boolean) {
  retryable.value = terminal.value = false
  let reply: QuoteReply<Outcome>
  try { reply = await http.post<never, QuoteReply<Outcome>>(submitPath(i), i.input, config(i)) }
  catch (error) {
    if (!active(seq) || !unchanged(i)) return
    const f = failure(error)
    explain(error, 'action' in i || i.input.evidence.action !== 'ACCEPT' ? verifyError : uncertain)
    if (first && f && [400, 409, 412, 422].includes(f.status) && f.code !== 'COMMAND_KEY_REUSED' &&
        f.data.noEffectProven === true && Object.hasOwn(f.data, 'commandKey') && id(f.data.commandKey) === id(i.key)) {
      clear(i)
      read.value = plan.value = undefined
      if (!Object.hasOwn(reasons, f.code)) message.value = '本次未登记，请重新核对客户证据'
    }
    return
  }
  if (active(seq) && unchanged(i) && receive(i, reply.data)) clear(i)
}
function submit() {
  const p = plan.value
  const v = read.value
  if (!p || !v || pending.value || !validPlan(p, props.head, v, renewal.value)) return
  return run(seq => locked(seq, async () => {
    if (!unchanged()) return
    const fresh = await fetchEvidence(seq)
    if (!active(seq) || !unchanged()) return
    // 每次查证的票据和期限独立签发。其余原文必须仍与已经预览的目标一致。
    if (!fresh || p !== plan.value || !same(fresh.evidence, v.evidence) || fresh.controlTag !== p.controlTag) {
      read.value = plan.value = undefined
      message.value = '客户证据或报价已变化，请重新查询'
      return
    }
    const i: PendingAcceptance = { root: root(), version: p.versionNo, key: crypto.randomUUID(), tag: p.controlTag,
      input: clone(p.request), sent: true, status: 'UNKNOWN', stamp: owner.value }
    if (!validCommand(i, props.head)) throw Error()
    localStorage.setItem(slot(), JSON.stringify(i))
    pending.value = i
    read.value = plan.value = undefined
    await send(i, seq, true)
  }))
}
function choose(action?: CompanyAction) {
  if (busy.value || pending.value) return
  invalidate()
  company.value = action
  reason.value = evidenceId.value = ''
  read.value = undefined
}
function submitCompany() {
  const action = company.value
  const why = reason.value
  if (!action || !why || pending.value) return
  return run(seq => locked(seq, async () => {
    if (!unchanged()) return
    const n = props.head.versionNo
    const url = '/quotations/formal/' + root()
    const fresh = (await http.get<never, QuoteReply<QuoteReceipt>>(url, { transformResponse })).data
    if (!active(seq) || !unchanged()) return
    if (!validReceipt(fresh, root()) || fresh.request != null || quoteOwner(fresh) !== owner.value ||
        fresh.eTag !== props.head.eTag || fresh.versionNo !== n || fresh.phase !== props.head.phase ||
        // 身份已经由 quoteOwner 按值核对。本人办理时 impersonatorId 的合同值为 SELF。
        !same({ ...fresh, recoveryScope: null }, { ...props.head, recoveryScope: null, request: null })) {
      message.value = reasons.QUOTE_STALE!
      return
    }
    let tag = fresh.eTag
    if (action === 'WITHDRAW') {
      let seal = fresh
      if (fresh.phase !== 'SEALED') {
        seal = (await http.get<never, QuoteReply<QuoteReceipt>>(url + '?version=' + n, { transformResponse })).data
        if (!active(seq) || !unchanged()) return
        if (!validReceipt(seal, root()) || seal.request != null || quoteOwner(seal) !== owner.value ||
            !historyFor(fresh, seal, n) || seal.revision >= fresh.revision) throw Error()
      }
      const v = (await http.post<never, QuoteReply<QuoteControl>>(base() + '/history/query?includeControl=true',
        { versionNo: n }, { transformResponse })).data
      if (!active(seq) || !unchanged()) return
      if (!validControl(v, seal)) throw Error()
      if (!['DRAFT', 'ISSUED'].includes(v.status)) {
        message.value = v.status === 'ACCEPTED' ? reasons.CUSTOMER_REVOCATION_REQUIRED! : reasons.QUOTE_NOT_WITHDRAWABLE!
        return
      }
      tag = v.eTag
    } else if (fresh.phase !== 'SEALED') return
    const i: PendingCompany = { root: root(), version: n, tag, key: crypto.randomUUID(), stamp: owner.value,
      sent: true, status: 'UNKNOWN', action, input: { reason: why } }
    if (!validCommand(i, props.head)) throw Error()
    localStorage.setItem(slot(), JSON.stringify(i))
    pending.value = i
    company.value = undefined
    await send(i, seq, true)
  }))
}
async function check(i: PendingCommand, seq: number, mode: 'read' | 'retry' | 'end') {
  const v = (await http.post<never, QuoteReply<AcceptanceCheck>>(submitPath(i) + '/check', i.input, config(i))).data
  if (!active(seq) || !unchanged(i)) return
  retryable.value = terminal.value = false
  if (v && Object.hasOwn(v, 'knowledge') && v.knowledge === 'REGISTERED' &&
      Object.hasOwn(v, 'result') && v.result && v.reason == null && v.attempt == null && receive(i, v.result)) {
    if (mode === 'read') await locked(seq, async () => clear(i))
    else clear(i)
    return
  }
  if (!v?.attempt || !Object.hasOwn(v, 'attempt') || !Object.hasOwn(v, 'knowledge') || v.result != null ||
      !matchesCommand(i, v.attempt, props.head)) { message.value = verifyError; return }
  if (v.knowledge === 'NOT_OBSERVED' && v.reason == null) {
    // 停止操作可以针对历史版，接受和重新谈价仍须是当前版。
    const action = 'action' in i ? i.action : i.input.evidence.action
    const historicalStop = i.version < props.head.versionNo &&
      (action === 'WITHDRAW' || action === 'REJECT' || action === 'REVOKE_ACCEPTANCE')
    retryable.value = i.version === props.head.versionNo || historicalStop
    if (!retryable.value) { message.value = reasons.QUOTE_STALE!; return }
    if (mode === 'retry') {
      await send(i, seq, false)
      return
    }
    message.value = '尚未查到登记，可按原编号和原内容重试'
    return
  }
  if (!Object.hasOwn(v, 'reason') || !v.reason ||
      !(v.knowledge === 'CONFLICT' && v.reason === 'COMMAND_KEY_REUSED' ||
        v.knowledge === 'REJECTED' && v.reason !== 'COMMAND_KEY_REUSED')) { message.value = verifyError; return }
  terminal.value = ['ACCEPTANCE_PLAN_EXPIRED', 'ACCEPTANCE_PLAN_SUPERSEDED', 'COMMAND_KEY_REUSED',
    'DRAFT_ALREADY_IN_PROGRESS', 'CUSTOMER_REVOCATION_REQUIRED', 'QUOTE_NOT_WITHDRAWABLE'].includes(v.reason)
  if (mode === 'end' && terminal.value) {
    clear(i)
    message.value = '已再次确认原请求不能生效，本次核对已结束'
    return
  }
  message.value = Object.hasOwn(reasons, v.reason) ? reasons[v.reason]! : verifyError
}
function recover() {
  const i = pending.value
  if (!i) return
  return run(async seq => {
    retryable.value = terminal.value = false
    let r: Outcome
    try { r = (await http.get<never, QuoteReply<Outcome>>('/main/v1/quotations/commands/' + i.key, { transformResponse })).data }
    catch (error) {
      if (!active(seq) || !unchanged(i)) return
      if (failure(error)?.code !== 'RESOURCE_NOT_FOUND') { explain(error, verifyError); return }
      conceal()
      await check(i, seq, 'read')
      return
    }
    if (active(seq) && unchanged(i) && receive(i, r)) await locked(seq, async () => clear(i))
  })
}
function inspect() {
  const i = pending.value
  if (!i) return
  return run(async seq => {
    retryable.value = terminal.value = false
    if (unchanged(i)) await check(i, seq, 'read')
  })
}
function resolve(mode: 'retry' | 'end') {
  const i = pending.value
  if (!i || !(mode === 'retry' ? retryable.value : terminal.value)) return
  return run(seq => locked(seq, async () => {
    if (unchanged(i)) await check(i, seq, mode)
  }))
}
function history() {
  return run(async seq => {
    historical.value = stopped.value = undefined
    const n = props.head.versionNo
    const items = (await http.post<never, QuoteReply<Outcome[]>>(base() + '/history/query?includeDecisions=true',
      { versionNo: n }, { transformResponse })).data
    if (!active(seq) || !unchanged(pending.value)) return
    if (!Array.isArray(items) || items.length > 2 || items.some(x => !x || typeof x !== 'object')) throw Error()
    if (!items.length) { message.value = '本版尚无客户决定或公司撤回记录'; return }
    const accepted = items[0] && !('action' in items[0]) ? items[0] : undefined
    const last = items.at(-1)
    const stop = last && 'action' in last ? last : undefined
    const doc = stop?.action === 'WITHDRAW' ? undefined :
      (await http.get<never, QuoteReply<PublicDocument>>(version(n) + '/document', { transformResponse })).data
    if (!active(seq) || !unchanged(pending.value)) return
    if (items.length !== Number(!!accepted) + Number(!!stop) ||
        accepted && (!doc || !validHistory(accepted, props.head, doc)) ||
        stop && (!validStopHistory(stop, props.head, doc) || (stop.action === 'REVOKE_ACCEPTANCE') !== !!accepted) ||
        currentResult.value && !same(currentResult.value, accepted) ||
        currentChange.value && currentChange.value.action !== 'NEGOTIATE' && !same(currentChange.value, stop) ||
        currentRead.value?.knowledge === 'KNOWN' && (currentRead.value.fact?.revision === 1
          ? !same(currentRead.value.fact, accepted?.fact) : id(currentRead.value.fact?.decisionId) !== id(accepted?.decisionId))) {
      message.value = '历史原件未确认，请重新核对'
      return
    }
    historical.value = accepted
    stopped.value = stop
    if (stop) currentRead.value = read.value = plan.value = undefined
  })
}
function refresh() {
  return run(async seq => {
    currentRead.value = undefined
    const v = (await http.post<never, QuoteReply<AcceptanceCurrent>>(base() + '/readiness/query',
      { versionNo: props.head.versionNo }, { transformResponse })).data
    if (!active(seq) || !unchanged(pending.value)) return
    if (!validCurrent(v, props.head, currentResult.value ?? historical.value)) { message.value = '状态未确认，请重新核对'; return }
    if (v.knowledge === 'KNOWN') read.value = plan.value = undefined
    currentRead.value = v
  })
}
</script>

<style scoped>
.acceptance { display: grid; gap: .75rem; padding: 1rem 0; border-top: 1px solid var(--el-border-color); }
header, .actions { display: flex; flex-wrap: wrap; align-items: end; gap: .65rem; }
header { align-items: center; justify-content: space-between; }
h4, p, dl, dd { margin: 0; }
dl { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: .4rem 1rem; }
dt { color: var(--el-text-color-secondary); }
dd, code { overflow-wrap: anywhere; }
label { display: grid; gap: .25rem; max-width: 100%; }
input, button { padding: .4rem .6rem; font: inherit; }
input { width: min(26rem, 100%); box-sizing: border-box; min-width: 0; }
button:not(:disabled) { cursor: pointer; }
.confirmation { display: grid; justify-items: start; gap: .45rem; padding: .85rem; background: var(--el-fill-color-light); }
</style>
