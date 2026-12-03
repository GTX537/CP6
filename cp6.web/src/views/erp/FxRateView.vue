<template>
  <main class="fx-page">
    <header>
      <h2>{{ restorePage ? '汇率恢复批准' : '汇率版本' }}</h2>
      <router-link v-if="readable" :to="restorePage ? '/fin/fx/rates' : '/fin/fx/restore'">{{
        restorePage ? '汇率版本' : '恢复申请与决定'
      }}</router-link>
      <button :disabled="busy" @click="reload">刷新</button>
    </header>
    <p v-if="message" role="status">{{ message }}</p>
    <template v-if="readable && options">
      <label
        >法人及账套
        <select v-model="bookKey" :disabled="busy || !!pending" @change="openBook">
          <option value="">请选择</option>
          <option v-for="b in options.choices" :key="keyOf(b)" :value="keyOf(b)">
            {{ b.scope.legalEntityKey }} / {{ b.scope.ledgerKey }}
          </option>
        </select></label
      >
      <p v-if="!options.choices.length">当前没有可用账套。</p>
      <section v-if="pending && can('history')" aria-label="原操作">
        <p>
          正在核对原操作 <code>{{ pending.key }}</code>
        </p>
        <button :disabled="busy" @click="lookup">查询原结果</button>
        <button v-if="unobserved && retry && canWrite(retry.route)" :disabled="busy" @click="retryOriginal">
          用原键重试
        </button>
      </section>
      <template v-if="book">
        <p>本位币 {{ book.baseCurrency }} · 业务日 {{ book.businessDate }}</p>
        <p v-if="!book.policies.length">当前账套缺少已证实的汇率政策。</p>
        <details v-if="can('history')">
          <summary>按原命令查询</summary>
          <label
            >原操作
            <select v-model="originalRoute">
              <option v-for="(name, r) in routeNames" :key="r" :value="r">{{ name }}</option>
            </select></label
          >
          <label>原命令键 <input v-model.trim="originalKey" maxlength="36" /></label>
          <button :disabled="busy || !originalKey" @click="manualLookup">查询回执</button>
          <output v-if="originalResult">{{ label(originalResult.errorCode || originalResult.kind) }}</output>
        </details>
        <details v-if="canReadOrderUse">
          <summary>查询订单汇率使用原件</summary>
          <label>订单原命令键 <input v-model.trim="orderUseKey" maxlength="36" /></label>
          <button :disabled="busy || !orderUseKey" @click="lookupOrderUse">查询订单回执</button>
          <output v-if="orderUse">
            订单 {{ orderUse.receipt.result.businessKey }} · 已冻结汇率 {{ orderUse.receipt.rate }} · 仅引用
          </output>
        </details>
        <p v-if="!book.policies.length">本账套尚无可核实的汇率政策。</p>
        <label
          >汇率系列
          <select v-model="rootId" :disabled="busy || !!pending" @change="loadRoot">
            <option value="">请选择</option>
            <option v-for="r in roots" :key="r.id" :value="r.id">
              {{ r.code }} · {{ r.quoteCurrency }} / {{ r.baseCurrency }} · {{ r.sourceProviderKey }}
            </option>
          </select></label
        >
        <template v-if="!restorePage">
          <section v-if="flow">
            <h3>{{ flow.detail.root.code }} · {{ label(flow.detail.control.state) }}</h3>
            <p>
              版本 {{ flow.detail.version.sequence }} · {{ label(flow.detail.proposal.state) }} · 1
              {{ flow.detail.root.quoteCurrency }} = {{ flow.detail.version.content.rate }}
              {{ flow.detail.root.baseCurrency }}
            </p>
            <p>
              来源 {{ flow.detail.version.content.sourceObservationRef }} · 来源值日
              {{ flow.detail.version.content.rateDate }}
            </p>
            <p>
              用途 {{ flow.detail.version.content.allowedUses.map(label).join('、') }} · 有效期
              {{ flow.detail.version.content.validFrom }} 至
              {{ flow.detail.version.content.toExclusive || '无期限' }}
            </p>
            <ul aria-label="已发布时间线">
              <li v-for="s in flow.detail.timeline?.segments" :key="s.from">
                {{ s.from }} 至 {{ s.toExclusive || '无期限' }} · {{ s.versionId }}
              </li>
            </ul>
            <div class="buttons">
              <button
                v-if="canWrite('submit') && flow.detail.proposal.state === 'DRAFT'"
                :disabled="locked"
                @click="act('submit')"
              >
                送审
              </button>
              <template v-if="canWrite('review') && flow.detail.proposal.state === 'SUBMITTED'">
                <button :disabled="locked || !basisId" @click="act('review', 'APPROVE')">批准内容</button
                ><button :disabled="locked || !basisId" @click="act('review', 'REJECT')">驳回内容</button>
              </template>
              <button
                v-if="canWrite('release') && flow.detail.proposal.state === 'APPROVED'"
                :disabled="locked"
                @click="previewRelease"
              >
                预览发布
              </button>
              <button
                v-if="canWrite('suspend') && flow.detail.control.state === 'ENABLED'"
                :disabled="locked"
                @click="act('suspend')"
              >
                暂停
              </button>
              <button
                v-if="canWrite('retire') && flow.detail.control.state !== 'RETIRED'"
                :disabled="locked"
                @click="act('retire')"
              >
                退休
              </button>
              <button v-if="can('history')" :disabled="busy" @click="loadVersions">查看历史版本</button>
            </div>
            <ul v-if="can('history')" aria-label="历史版本">
              <li v-for="v in versions" :key="v.id">
                版本 {{ v.sequence }} · {{ v.content.rateDate }} · {{ v.content.rate }}
              </li>
            </ul>
          </section>
          <section v-if="preview && can('release')">
            <h3>发布后的完整时间线</h3>
            <ul>
              <li v-for="s in preview.detail.after" :key="s.from">
                {{ s.from }} 至 {{ s.toExclusive || '无期限' }} · {{ s.versionId }}
              </li>
            </ul>
            <button :disabled="locked || !canWrite('release')" @click="act('release')">确认发布</button>
          </section>
          <fieldset v-if="can('draft')" :disabled="locked || (!!rootId && !flow)">
            <legend>{{ rootId ? '制作后继版本' : '新建汇率系列' }}</legend>
            <label
              >政策
              <select v-model="policyId" @change="resetDraft">
                <option value="">请选择</option>
                <option v-for="p in book.policies" :key="p.id" :value="p.id">
                  {{ p.rateType }} · {{ p.baseCurrency }} · {{ p.id }}
                </option>
              </select></label
            >
            <template v-if="!rootId">
              <label>系列编码 <input v-model.trim="code" maxlength="80" /></label>
              <label
                >报价币
                <select v-model="quote">
                  <option v-for="c in policy?.currencies.filter((c) => c !== book?.baseCurrency)" :key="c">
                    {{ c }}
                  </option>
                </select></label
              >
              <label
                >提供方
                <select v-model="provider">
                  <option v-for="p in policy?.providers" :key="p">{{ p }}</option>
                </select></label
              >
            </template>
            <label
              >来源观察
              <select v-model="draft.sourceObservationRef" @change="pickSource">
                <option value="">请选择准确来源</option>
                <option v-for="s in sourceChoices" :key="s.reference" :value="s.reference">
                  {{ s.reference }} · {{ s.rateDate }}
                </option>
              </select></label
            >
            <label>来源值日 <input v-model="draft.rateDate" type="date" readonly /></label
            ><label>生效日 <input v-model="draft.validFrom" type="date" /></label>
            <label>截止日（不含） <input v-model="draft.toExclusive" type="date" /></label
            ><label
              >汇率（1 报价币折合本位币） <input v-model="draft.rate" inputmode="decimal" readonly
            /></label>
            <label>观察时间 <input v-model="draft.observedAt" readonly /></label>
            <label v-for="use in policy?.purposes" :key="use"
              ><input v-model="draft.allowedUses" type="checkbox" :value="use" />{{ label(use) }}</label
            >
            <label v-if="!flow?.detail.timeline"
              ><input v-model="draft.activateIntent" type="checkbox" />申请首次启用</label
            >
            <button :disabled="!draftReady || !canWrite(rootId ? 'revise' : 'create')" @click="saveDraft">
              保存草稿
            </button>
          </fieldset>
          <fieldset v-if="can('resolve')" :disabled="busy">
            <legend>按用途查询汇率</legend>
            <label
              >政策
              <select v-model="resolvePolicy">
                <option value="">请选择</option>
                <option v-for="p in book.policies" :key="p.id" :value="p.id">
                  {{ p.rateType }} · {{ p.id }}
                </option>
              </select></label
            >
            <label
              >报价币
              <select v-model="resolveQuote">
                <option v-for="c in resolutionPolicy?.currencies" :key="c">{{ c }}</option>
              </select></label
            >
            <label
              >用途
              <select v-model="resolveUse">
                <option v-for="use in resolutionPolicy?.purposes" :key="use" :value="use">
                  {{ label(use) }}
                </option>
              </select></label
            >
            <label>业务日 <input v-model="resolveDate" type="date" /></label
            ><button :disabled="!resolveUse || !resolveQuote || !resolveDate" @click="resolveRate">
              查询
            </button>
            <button v-if="resolveUse === 'TRANSACTION_FREEZE' && permissions.has('erp-order:add')"
              :disabled="!resolveQuote || !resolveDate" @click="prepareOrderSelection">生成订单汇率选择</button>
            <output v-if="resolution"
              >1 {{ resolution.quoteCurrency }} = {{ resolution.rateValue }}
              {{ resolution.baseCurrency }}</output
            >
            <label v-if="orderSelection">订单汇率选择 <input readonly :value="orderSelection" /></label>
          </fieldset>
        </template>
        <section v-else>
          <div v-if="flow?.detail.subject && can('restore-request')">
            <h3>待恢复的当前及未来版本</h3>
            <ul>
              <li v-for="s in flow.detail.subject.restoredSegments" :key="s.from">
                {{ s.from }} 至 {{ s.toExclusive || '无期限' }} · {{ s.versionId }}
              </li>
            </ul>
            <button
              v-if="canWrite('restore-request')"
              :disabled="locked || !basisId"
              @click="act('restore-request')"
            >
              提交恢复申请
            </button>
          </div>
          <template v-if="can('restore-review') || can('restore-execute')">
            <h3>恢复申请</h3>
            <ul>
              <li v-for="r in requests" :key="r.id">
                {{ r.id }} · {{ label(r.state) }}
                <button v-if="can('restore-review')" :disabled="busy" @click="loadRequest(r, false)">
                  查看复核主体
                </button>
                <button
                  v-if="r.state === 'APPROVED' && can('restore-execute')"
                  :disabled="busy"
                  @click="loadRequest(r, true)"
                >
                  查看执行主体
                </button>
              </li>
            </ul>
          </template>
          <div v-if="review && can(executing ? 'restore-execute' : 'restore-review')">
            <h3>申请 {{ review.detail.id }}</h3>
            <p>制作者 {{ review.detail.subject.makers.join('、') }}</p>
            <p>专业依据 {{ review.detail.subject.basisIds.join('、') }}</p>
            <ul>
              <li v-for="s in review.detail.subject.restoredSegments" :key="s.from">
                {{ s.from }} 至 {{ s.toExclusive || '无期限' }} · 版本 {{ s.versionId }} · 发布
                {{ s.releaseId }}
              </li>
            </ul>
            <template
              v-if="!executing && review.detail.state === 'PENDING_REVIEW' && canWrite('restore-review')"
            >
              <button :disabled="locked || !basisId" @click="act('restore-review', 'APPROVE')">
                批准恢复
              </button>
              <button :disabled="locked || !basisId" @click="act('restore-review', 'REJECT')">
                驳回恢复
              </button>
            </template>
            <button
              v-if="executing && canWrite('restore-execute')"
              :disabled="locked"
              @click="act('restore-execute')"
            >
              执行已批准恢复
            </button>
          </div>
        </section>
        <label v-if="policy && (can('review') || can('restore-request') || can('restore-review'))"
          >专业依据
          <select v-model="basisId">
            <option value="">请选择</option>
            <option v-for="b in book.bases[policy.id]" :key="b.id" :value="b.id">{{ b.label }}</option>
          </select>
        </label>
        <label>操作原因 <input v-model.trim="reason" maxlength="500" @input="preview = undefined" /></label>
      </template>
    </template>
  </main>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { createRecoveryBackoff } from '@/auth/financeOperationRecovery'
import { definitiveRejection } from '@/auth/definitiveRejection'
import {
  fxPublication as api,
  fxBookKey as keyOf,
  commandPath,
  type Options,
  type Series,
  type Workflow,
  type Observation,
  type Draft,
  type Version,
  type RequestRow,
  type Review,
  type CommandRoute,
  type Receipt,
  type OrderFxUseReceipt,
  type Resolution,
  type Segment
} from '@/api/fin/fxPublication'

const props = defineProps<{ restorePage?: boolean }>()
const permissions = usePermissionStore()
const local = (a: string) => permissions.has('erp-fx-rate:' + a)
const readable = computed(() => permissions.loaded && local('read') && local('source-read'))
const options = ref<Options>(),
  bookKey = ref(''),
  roots = ref<Series[]>([]),
  rootId = ref('')
const flow = ref<Observation<Workflow>>(),
  preview = ref<Observation<{ after: Segment[] }>>(),
  versions = ref<Version[]>([])
const requests = ref<RequestRow[]>([]),
  review = ref<Observation<Review>>(),
  executing = ref(false)
const code = ref(''),
  quote = ref(''),
  provider = ref(''),
  policyId = ref(''),
  basisId = ref(''),
  reason = ref('')
const emptyDraft = (): Draft => ({
  rate: '',
  rateDate: '',
  validFrom: '',
  toExclusive: null,
  sourceObservationRef: '',
  observedAt: '',
  allowedUses: [],
  activateIntent: false
})
const draft = ref<Draft>(emptyDraft()),
  message = ref(''),
  busy = ref(false)
const routeNames: Record<CommandRoute, string> = {
  create: '首建',
  revise: '修订',
  submit: '送审',
  review: '内容复核',
  release: '发布',
  suspend: '暂停',
  retire: '退休',
  'restore-request': '恢复申请',
  'restore-review': '恢复复核',
  'restore-execute': '执行恢复'
}
const originalRoute = ref<CommandRoute>('create'),
  originalKey = ref(''),
  originalResult = ref<Receipt>()
const orderUseKey = ref(''), orderUse = ref<OrderFxUseReceipt>()
const resolvePolicy = ref(''),
  resolveQuote = ref(''),
  resolveUse = ref(''),
  resolveDate = ref(''),
  resolution = ref<Resolution>()
const orderSelection = ref('')
watch([bookKey, resolvePolicy, resolveQuote, resolveUse, resolveDate], () => (orderSelection.value = ''))
const book = computed(() => options.value?.choices.find((b) => keyOf(b) === bookKey.value))
const policy = computed(() => book.value?.policies.find((p) => p.id === policyId.value))
const resolutionPolicy = computed(() => book.value?.policies.find((p) => p.id === resolvePolicy.value))
const sourceChoices = computed(() =>
  (book.value?.sources?.[policyId.value] || []).filter(
    (s) =>
      s.provider === (flow.value?.detail.root.sourceProviderKey || provider.value) &&
      s.quoteCurrency === (flow.value?.detail.root.quoteCurrency || quote.value)
  )
)
function pickSource() {
  const s = sourceChoices.value.find((x) => x.reference === draft.value.sourceObservationRef)
  draft.value.rate = s?.rate || ''
  draft.value.rateDate = s?.rateDate || ''
  draft.value.observedAt = s?.observedAt || ''
}
const can = (a: string) => readable.value && local(a) && options.value?.actions.includes(a) === true
const canReadOrderUse = computed(() => can('history') && permissions.has('erp-order:query'))
watch([bookKey, orderUseKey, canReadOrderUse], () => (orderUse.value = undefined))
const labels: Record<string, string> = {
  ENABLED: '启用',
  SUSPENDED: '暂停',
  RETIRED: '退休',
  DRAFT: '草稿',
  SUBMITTED: '已送审',
  APPROVED: '已批准',
  REJECTED: '已驳回',
  RELEASED: '已发布',
  PENDING_REVIEW: '待复核',
  APPLIED: '已执行',
  STALE: '主体已变化',
  QUOTE_ESTIMATE: '报价估算',
  TRANSACTION_FREEZE: '交易冻结',
  PERIOD_REVALUATION: '期末重估',
  REPORT_DISCLOSURE: '报表披露',
  MISSING_RATE: '没有适用汇率',
  AMBIGUOUS_RATE: '同级候选汇率有歧义',
  STALE_RATE: '汇率已过期',
  RATE_SUSPENDED: '汇率已停用',
  INVALID_CURRENCY: '请选择政策允许的币种',
  UNSUPPORTED_RATE_PATH: '当前政策仅支持直接方向汇率',
  PURPOSE_UNSUPPORTED: '当前政策未登记该用途',
  POLICY_UNPROVEN: '未取得有效的专业汇率政策',
  SOURCE_UNPROVEN: '汇率来源未获证实',
  BASIS_REQUIRED: '请选择专业依据',
  BASIS_UNPROVEN: '专业依据已失效',
  INVALID_RATE: '汇率必须为正数，最多保留十二位小数',
  INVALID_SOURCE_OR_INTERVAL: '请核对来源观察和有效区间',
  APPROVAL_STALE: '批准所依据的资料已变化，请重新复核',
  FX_CONTEXT_STALE: '观察已失效，请刷新',
  FX_SCOPE_STALE: '账套或成员资格已变化，请刷新',
  FX_QUALIFICATION_REQUIRED: '当前缺少该操作所需的专业资格',
  FX_FIELD_READ_ONLY: '当前字段只读',
  FX_FIELDS_WITHHELD: '当前无权读取完整资料',
  OPERATION_INPUT_CONFLICT: '该原命令键已绑定其他内容',
  ROOT_RETIRED: '该系列已退休',
  RESTORE_APPROVAL_REQUIRED: '请核对独立恢复批准',
  RESTORE_SUBJECT_STALE: '恢复主体已变化，请重新申请并复核',
  TECHNICAL_RETRY: '事务已中止，请核对原命令',
  INDEPENDENT_REVIEW_REQUIRED: '须由独立复核人决定',
  HEAD_CHANGED: '资料已变化，请刷新',
  FX_FORBIDDEN: '当前没有此操作权限'
}
const label = (k: string) => labels[k] ?? k
const storageKey = () => 'cp6-fx-original-v1:' + identityStamp()
type Pending = {
  identity: string
  scope: string
  key: string
  route: CommandRoute
  target?: string
  seriesId?: string
}
type Retry = { route: CommandRoute; target?: string; body: Record<string, unknown> }
const pending = ref<Pending>(),
  retry = ref<Retry>(),
  unobserved = ref(false),
  backoff = createRecoveryBackoff()
const locked = computed(() => busy.value || !!pending.value || !reason.value)
let epoch = 0,
  alive = true
function saved(): Pending | undefined {
  const s = sessionStorage.getItem(storageKey())
  return s ? JSON.parse(s) : undefined
}
function match(p: Pending) {
  const v = saved()
  return v?.key === p.key && v.identity === p.identity && v.scope === p.scope && v.route === p.route
}
function clear(p: Pending) {
  if (match(p)) {
    sessionStorage.removeItem(storageKey())
    pending.value = undefined
    retry.value = undefined
    unobserved.value = false
    backoff.stop()
  }
}
function canWrite(r: CommandRoute) {
  if (!authenticationCanRead() || !can('history') || !can(r === 'create' || r === 'revise' ? 'draft' : r))
    return false
  let fields: string[] = []
  if (r === 'create' || r === 'revise')
    fields = [
      'Rate',
      'Interval',
      'Uses',
      'Source',
      ...(r === 'create' ? ['Identity'] : []),
      ...(draft.value.activateIntent ? ['Control'] : [])
    ]
  if (
    ['suspend', 'retire', 'restore-execute'].includes(r) ||
    (r === 'release' && flow.value?.detail.version.content.activateIntent)
  )
    fields = ['Control']
  return fields.every((f) => options.value?.fields[f] === 1)
}
const draftReady = computed(() => {
  const d = draft.value,
    p = policy.value
  const s = sourceChoices.value.find((row) => row.reference === d.sourceObservationRef)
  return (
    !!p &&
    !!s &&
    s.rate === d.rate &&
    s.rateDate === d.rateDate &&
    s.observedAt === d.observedAt &&
    !!d.validFrom &&
    (!d.toExclusive || d.validFrom < d.toExclusive) &&
    d.allowedUses.length > 0 &&
    d.allowedUses.every((use) => p.purposes.includes(use)) &&
    (!d.activateIntent || !flow.value?.detail.timeline) &&
    (!!rootId.value || (!!code.value && !!quote.value && !!provider.value))
  )
})
function resetDraft() {
  draft.value = emptyDraft()
  code.value = quote.value = provider.value = basisId.value = ''
}
function clearViews() {
  flow.value = undefined
  review.value = undefined
  preview.value = undefined
  versions.value = []
  resolution.value = undefined
  orderSelection.value = ''
  policyId.value = ''
  resetDraft()
}
function errorText(e: unknown) {
  const code = (e as { response?: { data?: { message?: string } } })?.response?.data?.message
  return code ? labels[code] || `操作未完成（${code}）` : '操作未完成，请刷新后核对。'
}
let identity = identityStamp()
const current = (e: number) => alive && e === epoch && readable.value && identity === identityStamp()
async function job(run: (e: number) => Promise<void>) {
  if (busy.value || !readable.value) return
  const e = epoch
  busy.value = true
  message.value = ''
  try {
    await run(e)
  } catch (err) {
    if (current(e)) message.value = errorText(err)
  } finally {
    if (current(e)) busy.value = false
  }
}
function schedule() {
  if (pending.value && readable.value) backoff.schedule(() => void reload())
}
function reset() {
  epoch++
  identity = identityStamp()
  busy.value = false
  backoff.stop()
  roots.value = []
  requests.value = []
  options.value = undefined
  bookKey.value = rootId.value = ''
  pending.value = undefined
  retry.value = undefined
  unobserved.value = false
  clearViews()
  message.value = ''
  reason.value = ''
  resolveQuote.value = resolveUse.value = resolvePolicy.value = resolveDate.value = ''
  originalKey.value = ''
  originalResult.value = undefined
  orderUseKey.value = ''
  orderUse.value = undefined
}
async function recover(e: number) {
  const p = pending.value,
    b = book.value
  if (!p || !b || !can('history') || p.scope !== keyOf(b) || !match(p)) return
  let result: Receipt
  try {
    result = await api.read<Receipt>(b.contextToken, '/commands/' + p.key + '?originalRouteKey=' + p.route)
  } catch (error) {
    if (current(e) && definitiveRejection(error) && match(p)) {
      clear(p)
      message.value = '原回执当前不可读取。'
      return
    }
    throw error
  }
  if (!current(e) || !can('history') || !match(p) || result.commandId !== p.key) return
  if (result.kind === 'NOT_OBSERVED' || result.kind === 'OUTCOME_UNKNOWN') {
    unobserved.value = result.kind === 'NOT_OBSERVED'
    message.value = '尚未查到原结果，保留原操作键。'
    schedule()
    return
  }
  if (!terminal(p, result)) {
    schedule()
    return
  }
  clear(p)
  message.value = '原操作结果：' + label(result.errorCode || result.kind)
}
const terminalStates: Record<CommandRoute, string[]> = {
  create: ['DRAFT'],
  revise: ['DRAFT'],
  submit: ['SUBMITTED'],
  review: ['APPROVED', 'REJECTED'],
  release: ['RELEASED'],
  suspend: ['SUSPENDED'],
  retire: ['RETIRED'],
  'restore-request': ['PENDING_REVIEW'],
  'restore-review': ['APPROVED', 'REJECTED'],
  'restore-execute': ['ENABLED']
}
function terminal(p: Pending, r: Receipt) {
  if (r.commandId !== p.key || (r.originalRouteKey && r.originalRouteKey !== p.route)) return false
  if (r.kind === 'REJECTED' && r.errorCode) return true
  return (
    terminalStates[p.route]?.includes(r.kind) && !!r.seriesId && (!p.seriesId || r.seriesId === p.seriesId)
  )
}
async function lists(e: number) {
  const b = book.value
  if (!b) return
  async function pages<T>(path: string) {
    const rows: T[] = []
    let next: string | undefined
    do {
      const page = await api.read<{ rows: T[]; nextCursor?: string }>(
        b!.contextToken,
        path + (next ? '?cursor=' + encodeURIComponent(next) : '')
      )
      if (!current(e)) return []
      rows.push(...page.rows)
      next = page.nextCursor
    } while (next)
    return rows
  }
  const list = await pages<Series>('/rates')
  if (!current(e)) return
  roots.value = list
  if (props.restorePage && (can('restore-review') || can('restore-execute'))) {
    const data = await pages<RequestRow>('/restore-requests')
    if (current(e) && (can('restore-review') || can('restore-execute'))) requests.value = data
  }
}
async function reload() {
  if (!readable.value || busy.value) return
  const lastBook = bookKey.value
  epoch++
  options.value = undefined
  roots.value = []
  requests.value = []
  rootId.value = ''
  clearViews()
  await job(async (e) => {
    const p = saved()
    pending.value = p?.identity === identityStamp() ? p : undefined
    try {
      const next = await api.options()
      if (!current(e)) return
      options.value = next
      bookKey.value =
        pending.value?.scope || lastBook || (next.choices.length === 1 ? keyOf(next.choices[0]!) : '')
      if (!book.value && pending.value) {
        schedule()
        return
      }
      await recover(e)
      if (current(e)) await lists(e)
    } catch (err) {
      schedule()
      throw err
    }
  })
}
function openBook() {
  epoch++
  rootId.value = ''
  roots.value = []
  requests.value = []
  originalKey.value = ''
  originalResult.value = undefined
  clearViews()
  void job(lists)
}
async function root(e: number) {
  const b = book.value,
    id = rootId.value
  if (!b || !id || (props.restorePage && !can('restore-request'))) return
  const result = await api.read<Observation<Workflow>>(
    b.contextToken,
    '/rates/' + id + '/workflow-context?purpose=' + (props.restorePage ? 'RESTORE' : 'CONTENT')
  )
  if (current(e) && rootId.value === id) {
    flow.value = result
    policyId.value = result.policyId
  }
}
function loadRoot() {
  epoch++
  clearViews()
  void job(root)
}
function loadVersions() {
  void job(async (e) => {
    if (!can('history') || !book.value || !rootId.value) return
    const data = await api.read<Version[]>(book.value.contextToken, '/rates/' + rootId.value + '/versions')
    if (current(e) && can('history')) versions.value = data
  })
}
function loadRequest(r: RequestRow, execute: boolean) {
  review.value = undefined
  flow.value = undefined
  basisId.value = ''
  void job(async (e) => {
    if (!book.value || !can(execute ? 'restore-execute' : 'restore-review')) return
    const data = await api.read<Observation<Review>>(
      book.value.contextToken,
      '/restore-requests/' + r.id + '/review-context?execute=' + execute
    )
    if (current(e) && can(execute ? 'restore-execute' : 'restore-review')) {
      review.value = data
      executing.value = execute
      policyId.value = data.policyId
      rootId.value = r.seriesId
    }
  })
}
function resolveRate() {
  resolution.value = undefined
  void job(async (e) => {
    const b = book.value,
      p = resolutionPolicy.value
    if (!b || !p || !can('resolve')) return
    const data = await api.post<Resolution>(b.contextToken, '/resolutions', {
      baseCurrency: b.baseCurrency,
      quoteCurrency: resolveQuote.value,
      purpose: resolveUse.value,
      businessDate: resolveDate.value,
      policyId: p.id,
      rateType: p.rateType,
      path: 'DIRECT'
    })
    if (current(e) && can('resolve')) resolution.value = data
  })
}
function prepareOrderSelection() {
  orderSelection.value = ''
  void job(async (e) => {
    const b = book.value, p = resolutionPolicy.value
    const quoteCurrency = resolveQuote.value, businessDate = resolveDate.value
    if (!b || !p || !can('resolve') || !permissions.has('erp-order:add') || resolveUse.value !== 'TRANSACTION_FREEZE') return
    const value = await api.post<Resolution>(b.contextToken, '/use-selections', {
      baseCurrency: b.baseCurrency, quoteCurrency, businessDate, policyId: p.id,
      rateType: p.rateType, purpose: 'TRANSACTION_FREEZE', path: 'DIRECT'
    })
    if (current(e) && can('resolve') && permissions.has('erp-order:add') && book.value === b &&
      resolutionPolicy.value === p && resolveQuote.value === quoteCurrency && resolveDate.value === businessDate &&
      resolveUse.value === 'TRANSACTION_FREEZE' && value.resolutionId) {
      resolution.value = value
      orderSelection.value = JSON.stringify([b.contextToken, value.resolutionId, keyOf(b)])
    }
  })
}
const envelope = (o: Observation<unknown>, extra: object) => ({
  commandId: crypto.randomUUID(),
  observationId: o.observationId,
  expectedHeads: o.expectedHeads,
  reason: reason.value,
  ...extra
})
async function send(e: number, p: Pending, data: Retry) {
  const b = book.value
  if (!current(e) || !b || !canWrite(p.route) || !match(p) || (!reason.value && !unobserved.value)) return
  try {
    const result = await api.post<Receipt>(b.contextToken, commandPath(data.route, data.target), data.body)
    if (!current(e) || !match(p)) return
    if (!terminal(p, result)) {
      message.value = '结果待确认，正在按原键查询。'
      schedule()
      return
    }
    clear(p)
    clearViews()
    message.value = label(result.errorCode || result.kind)
    await lists(e)
    if (current(e) && !props.restorePage) {
      rootId.value = result.seriesId || ''
      await root(e)
    }
  } catch (err) {
    if (current(e) && match(p)) {
      if (definitiveRejection(err)) {
        clear(p)
        preview.value = undefined
      } else schedule()
    }
    throw err
  }
}
function readyToRegister(r: CommandRoute, o: Observation<unknown>) {
  if (!canWrite(r) || !reason.value || o.kind !== 'READY' || !(Date.parse(o.expiresAt) > Date.now()))
    return false
  if (r === 'create') return !rootId.value && !o.seriesId && draftReady.value && o.policyId === policyId.value
  if (!rootId.value || rootId.value !== o.seriesId) return false
  const f = flow.value?.detail,
    q = review.value?.detail
  const basis = book.value?.bases[o.policyId]?.some((b) => b.id === basisId.value)
  if (r === 'restore-review') return !executing.value && q?.state === 'PENDING_REVIEW' && basis
  if (r === 'restore-execute') return executing.value && q?.state === 'APPROVED' && !!q.decisionId
  if (!f || f.control.state === 'RETIRED') return false
  switch (r) {
    case 'revise':
      return draftReady.value && o.policyId === policyId.value
    case 'submit':
      return f.proposal.state === 'DRAFT'
    case 'review':
      return f.proposal.state === 'SUBMITTED' && basis
    case 'release':
      return (
        f.proposal.state === 'APPROVED' &&
        !!f.proposal.decisionId &&
        preview.value?.observationId === o.observationId
      )
    case 'restore-request':
      return f.control.state === 'SUSPENDED' && !!f.subject?.restoredSegments.length && basis
    case 'suspend':
      return f.control.state === 'ENABLED'
    case 'retire':
      return true
  }
}
async function register(
  e: number,
  r: CommandRoute,
  id: string | undefined,
  o: Observation<unknown>,
  extra: object
) {
  if (!current(e) || !book.value || pending.value || saved()?.identity === identityStamp()) return
  if (!readyToRegister(r, o)) {
    message.value = '当前操作条件已变化，请刷新并重新核对。'
    return
  }
  const body = envelope(o, extra),
    p = {
      identity: identityStamp(),
      scope: keyOf(book.value),
      key: body.commandId,
      route: r,
      target: id,
      seriesId: o.seriesId || undefined
    }
  const cmd = { route: r, target: id, body }
  sessionStorage.setItem(storageKey(), JSON.stringify(p))
  pending.value = p
  retry.value = cmd
  await send(e, p, cmd)
}
function lookup() {
  void job(async (e) => {
    try {
      await recover(e)
    } catch (err) {
      schedule()
      throw err
    }
  })
}
function manualLookup() {
  originalResult.value = undefined
  void job(async (e) => {
    if (!book.value || !can('history')) return
    const key = originalKey.value,
      route = originalRoute.value
    const value = await api.read<Receipt>(
      book.value.contextToken,
      '/commands/' + encodeURIComponent(key) + '?originalRouteKey=' + route
    )
    if (
      current(e) &&
      can('history') &&
      key === originalKey.value &&
      route === originalRoute.value &&
      value.commandId === key
    )
      originalResult.value = value
  })
}
function lookupOrderUse() {
  orderUse.value = undefined
  void job(async (e) => {
    const b = book.value, key = orderUseKey.value
    if (!b || !canReadOrderUse.value) return
    const value = await api.read<OrderFxUseReceipt>(b.contextToken, '/order-uses/' + encodeURIComponent(key))
    if (current(e) && canReadOrderUse.value && book.value === b && orderUseKey.value === key && value.commandId === key) {
      orderUse.value = value
    }
  })
}
function retryOriginal() {
  void job(async (e) => {
    if (unobserved.value && pending.value && retry.value) await send(e, pending.value, retry.value)
  })
}
function saveDraft() {
  void job(async (e) => {
    const b = book.value,
      p = policy.value
    if (!b || !p || !draftReady.value) return
    const content = {
      ...draft.value,
      toExclusive: draft.value.toExclusive || null,
      allowedUses: [...draft.value.allowedUses]
    }
    if (rootId.value && flow.value) {
      const id = rootId.value
      const obs =
        flow.value.policyId === p.id
          ? flow.value
          : await api.read<Observation<Workflow>>(
              b.contextToken,
              '/rates/' + id + '/workflow-context?purpose=REVISION&policyId=' + encodeURIComponent(p.id)
            )
      await register(e, 'revise', id, obs, { draft: content })
      return
    }
    if (!canWrite('create')) return
    const identity = {
      baseCurrency: b.baseCurrency,
      quoteCurrency: quote.value,
      rateType: p.rateType,
      sourceProviderKey: provider.value,
      code: code.value,
      quoteConvention: 'BASE_PER_ONE_QUOTE'
    }
    const obs = await api.post<Observation<unknown>>(b.contextToken, '/rate-creation-contexts', {
      seriesIdentity: identity,
      policyId: p.id
    })
    if (!current(e) || !canWrite('create')) return
    if (obs.kind !== 'READY') {
      message.value = '该汇率系列已经存在，请从列表选择。'
      return
    }
    await register(e, 'create', undefined, obs, { seriesIdentity: identity, draft: content })
  })
}
function previewRelease() {
  preview.value = undefined
  void job(async (e) => {
    const o = flow.value
    if (!o || !book.value || !canWrite('release') || !reason.value) return
    const result = await api.post<Observation<{ after: Segment[] }>>(
      book.value.contextToken,
      '/rates/' + rootId.value + '/release-preview',
      envelope(o, { decisionId: o.detail.proposal.decisionId })
    )
    if (current(e) && canWrite('release')) preview.value = result
  })
}
function act(r: CommandRoute, decision?: string) {
  void job(async (e) => {
    const f = flow.value,
      req = review.value,
      basisIds = [basisId.value]
    if (r === 'restore-review' && req && !executing.value) {
      await register(e, r, req.detail.id, req, { decision, basisIds })
      return
    }
    if (r === 'restore-execute' && req && executing.value) {
      await register(e, r, req.detail.subject.seriesId, req, {
        action: 'RESTORE',
        decisionId: req.detail.decisionId
      })
      return
    }
    if (!f) return
    const id = rootId.value,
      p = f.detail.proposal
    if (r === 'release' && preview.value)
      await register(e, r, id, preview.value, { decisionId: p.decisionId })
    if (r === 'review' || r === 'submit')
      await register(e, r, p.id, f, r === 'review' ? { decision, basisIds } : {})
    if (r === 'suspend' || r === 'retire') await register(e, r, id, f, { action: r.toUpperCase() })
    if (r === 'restore-request') await register(e, r, id, f, { basisIds })
  })
}
function authorityChanged() {
  reset()
  if (readable.value) void reload()
}
function storageChanged(event: StorageEvent) {
  if (event.storageArea !== sessionStorage) authorityChanged()
}
watch(() => [...permissions.actionKeys].sort().join('|'), authorityChanged, { flush: 'sync' })
watch(() => props.restorePage, authorityChanged)
watch([resolvePolicy, resolveQuote, resolveDate, resolveUse], () => {
  resolution.value = undefined
})
watch([originalKey, originalRoute], () => {
  originalResult.value = undefined
})
onMounted(() => {
  window.addEventListener('cp6-workspace-authority-changed', authorityChanged)
  window.addEventListener(AUTH_EVENT, authorityChanged)
  window.addEventListener('storage', storageChanged)
  void reload()
})
onBeforeUnmount(() => {
  alive = false
  epoch++
  backoff.stop()
  window.removeEventListener('cp6-workspace-authority-changed', authorityChanged)
  window.removeEventListener(AUTH_EVENT, authorityChanged)
  window.removeEventListener('storage', storageChanged)
})
</script>

<style scoped>
.fx-page {
  max-width: 72rem;
  margin: auto;
  padding: 1.5rem;
}
header,
.buttons {
  display: flex;
  align-items: center;
  gap: 1rem;
  flex-wrap: wrap;
}
header h2 {
  margin-right: auto;
}
section,
fieldset {
  margin: 1rem 0;
  padding: 1rem;
  border: 1px solid var(--el-border-color);
  border-radius: 6px;
}
label {
  display: inline-flex;
  align-items: center;
  gap: 0.5rem;
  margin: 0.45rem 0.75rem 0.45rem 0;
}
select,
input,
button {
  font: inherit;
  padding: 0.35rem;
}
button {
  cursor: pointer;
}
button:disabled {
  cursor: default;
}
code,
li {
  overflow-wrap: anywhere;
}
</style>
