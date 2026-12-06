<template>
  <section class="policy-page">
    <h2>{{ t('品目计划策略') }}</h2>
    <el-alert v-if="message" :type="messageType" :title="t(message)" :closable="false" show-icon />

    <el-card v-if="pending" shadow="never" class="policy-recovery">
      <p>{{ t(pending.retry ? '上次操作已回滚，可以按原键重试或修改草稿。' : '操作结果未确认，请按原键查询。') }}</p>
      <code>{{ pending.intent.body.operationId }}</code>
      <div class="policy-actions">
        <el-button :disabled="working" @click="recover">{{ t('查询原结果') }}</el-button>
        <template v-if="pending.retry">
          <el-button :disabled="working" @click="retry">{{ t('按原键重试') }}</el-button>
          <el-button :disabled="working" @click="editAfterRollback">{{ t('修改草稿') }}</el-button>
        </template>
      </div>
    </el-card>
    <el-card v-if="lastReceipt" shadow="never">
      <p>{{ t('原结果') }} <code>{{ lastReceipt.operationId }}</code> · {{ t('版本标识') }} <code>{{ lastReceipt.versionId }}</code></p>
    </el-card>

    <el-card shadow="never">
      <h3>{{ t('策略范围') }}</h3>
      <el-form label-position="top" :disabled="!!pending || working">
        <div class="policy-fields">
          <el-form-item :label="t('物料编码')">
            <el-input v-model="search" maxlength="100" clearable @input="clearProduct" @keyup.enter="lookup">
              <template #append><el-button @click="lookup">{{ t('查询') }}</el-button></template>
            </el-input>
          </el-form-item>
          <el-form-item :label="t('经营产品版本')">
            <el-select :model-value="productKey" @change="selectProduct">
              <el-option v-for="item in products" :key="item.id" :value="item.id"
                :label="`${item.productCd} · ${item.productVersion}`" />
            </el-select>
          </el-form-item>
          <el-form-item :label="t('Site、技术修订及单位')">
            <el-select :model-value="basisKey" @change="selectBasis">
              <el-option v-for="item in choices" :key="item.scope.mapping.id" :value="item.scope.mapping.id"
                :label="`${item.siteCode} · ${item.scope.purpose} · ${item.scope.revision.version} · ${item.unitCode} ${item.scope.unit.version}`" />
            </el-select>
          </el-form-item>
          <el-form-item :label="t('活动')" required>
            <el-input v-model="activity" maxlength="80" @input="invalidateScope" />
          </el-form-item>
          <el-form-item :label="t('来源范围')" required>
            <el-input v-model="source" maxlength="128" @input="invalidateScope" />
          </el-form-item>
        </div>
        <div class="policy-actions">
          <el-button :disabled="!scope" @click="loadHistory()">{{ t('加载策略版本') }}</el-button>
        </div>
      </el-form>
    </el-card>

    <el-card v-if="scope && history" shadow="never">
      <h3>{{ t('策略版本') }}</h3>
      <el-table :data="history.versions" row-key="id" size="small">
        <el-table-column prop="id" :label="t('版本标识')" min-width="260" />
        <el-table-column :label="t('状态')" width="100">
          <template #default="{ row }">{{ t(row.state === 'DRAFT' ? '草稿' : '冻结版') }}</template>
        </el-table-column>
        <el-table-column prop="content.from" :label="t('生效起点')" min-width="175" />
        <el-table-column prop="content.until" :label="t('区间终点')" min-width="175" />
        <el-table-column prop="content.safetyStock" :label="t('安全库存')" width="110" />
        <el-table-column prop="content.leadDays" :label="t('提前期')" width="110" />
        <el-table-column :label="t('操作')" width="155">
          <template #default="{ row }">
            <el-button v-permission="'plan-item-policy:add'" link :disabled="!!pending || working || !sameScope(row.content.scope)"
              @click="copyDraft(row)">{{ t('复制到草稿') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
      <el-button v-if="history.next !== null" :disabled="!!pending || working" @click="loadHistory(true)">{{ t('加载更早版本') }}</el-button>

      <h3>{{ t('解析预览') }}</h3>
      <div class="policy-actions">
        <input v-model="asOf" type="datetime-local" :aria-label="t('解析时点')" :disabled="!!pending || working" @input="invalidatePreview" />
        <el-button :disabled="!asOf || !!pending || working" @click="preview">{{ t('解析策略') }}</el-button>
        <el-button v-permission="'plan-mrp:run'" :disabled="resolution?.status !== 'MATCH' || !!pending || working"
          @click="capture">{{ t('保存本次解析') }}</el-button>
      </div>
      <p v-if="resolution?.version">
        {{ t('命中冻结版') }} <code>{{ resolution.version.id }}</code>
        · {{ t('控制版本') }} <code>{{ resolution.control }}</code>
        · {{ t('命中区间') }} {{ resolution.effectiveFrom }} – {{ resolution.effectiveUntil ?? t('无结束时点') }}
      </p>
    </el-card>

    <el-card v-if="scope && history" v-permission="'plan-item-policy:add'" shadow="never">
      <h3>{{ t('保存草稿') }}</h3>
      <el-form label-position="top" :disabled="!!pending || working">
        <div class="policy-fields">
          <el-form-item :label="t('生效起点')" required><input v-model="from" type="datetime-local" /></el-form-item>
          <el-form-item :label="t('区间终点')"><input v-model="until" type="datetime-local" /></el-form-item>
          <el-form-item :label="t('自制采购')">
            <el-select v-model="draft.makeOrBuy" clearable>
              <el-option :value="1" :label="t('自制')" />
              <el-option :value="2" :label="t('采购')" />
            </el-select>
          </el-form-item>
          <el-form-item :label="t('提前期')"><el-input v-model="draft.leadDays" inputmode="decimal" /></el-form-item>
          <el-form-item :label="t('安全库存')"><el-input v-model="draft.safetyStock" inputmode="decimal" /></el-form-item>
          <el-form-item :label="t('批量规则')">
            <el-select v-model="draft.lotRule" clearable>
              <el-option v-for="(label, index) in lotRules" :key="label" :value="index + 1" :label="t(label)" />
            </el-select>
          </el-form-item>
          <el-form-item :label="t('最小起订量')"><el-input v-model="draft.moqQty" inputmode="decimal" /></el-form-item>
          <el-form-item :label="t('订货倍数')"><el-input v-model="draft.multipleQty" inputmode="decimal" /></el-form-item>
        </div>
        <el-button type="primary" :disabled="!from" @click="save">{{ t('保存草稿') }}</el-button>
        <el-button @click="clearDraft">{{ t('清空草稿') }}</el-button>
      </el-form>
    </el-card>

    <el-card v-if="activeDraft" v-permission="'plan-item-policy:freeze'" shadow="never">
      <h3>{{ t('冻结已保存草稿') }}</h3>
      <p><code>{{ activeDraft.id }}</code> · {{ activeDraft.content.from }} · {{ activeDraft.content.until }}</p>
      <el-select v-model="replaces" clearable :placeholder="t('如有重叠，选择被替代冻结版')" :disabled="!!pending || working">
        <el-option v-for="row in frozenVersions" :key="row.id" :value="row.id" :label="`${row.content.from} · ${row.id}`" />
      </el-select>
      <el-button type="primary" :disabled="!!pending || working" @click="freeze">{{ t('冻结') }}</el-button>
    </el-card>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { productUnitApi, type ProductUnitChoice } from '@/api/erp/uomProfiles'
import { itemPolicyOwner, type History, type PolicyBasis, type PolicyDraftValues, type PolicyIntent, type PolicyPoint,
  type PolicyReceipt, type PolicyScope, type Resolution, type Version } from '@/api/plan/itemPolicyOwner'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { matchesPolicyReceipt, policyRecovery, type PolicyAttempt } from '@/auth/itemPolicyRecovery'

const { t } = useI18n()
const pending = policyRecovery.original
const search = ref('')
const products = ref<ProductUnitChoice[]>([])
const productKey = ref('')
const choices = ref<PolicyBasis[]>([])
const basisKey = ref('')
const activity = ref('')
const source = ref('')
const history = ref<History>()
const resolution = ref<Resolution>()
const lastReceipt = ref<PolicyReceipt>()
const working = ref(false)
const message = ref('')
const messageType = ref<'success' | 'warning' | 'error'>('warning')
const replaces = ref<string>()
const asOf = ref('')
const from = ref('')
const until = ref('')
const lotRules = ['按需', '最小量', '订货倍数', '整卷取整']
const emptyDraft = (): PolicyDraftValues => ({ makeOrBuy: null, lotRule: null, leadDays: null, safetyStock: null, moqQty: null, multipleQty: null })
const draft = ref(emptyDraft())
const basis = computed(() => choices.value.find(item => item.scope.mapping.id === basisKey.value))
const scope = computed<PolicyScope | undefined>(() => basis.value && activity.value.trim() && source.value.trim()
  ? { ...basis.value.scope, activity: activity.value.trim(), source: source.value.trim() } : undefined)
const activeDraft = computed(() => history.value?.versions.find(row => row.id === history.value?.control && row.state === 'DRAFT'))
const frozenVersions = computed(() => history.value?.versions.filter(row => row.state === 'FROZEN') ?? [])
let generation = 0
let pageIdentity = ''

const explanations: Record<string, string> = {
  PLAN_POLICY_MISSING: '该范围和时点没有已生效的冻结策略。',
  PLAN_POLICY_UNIT_UNKNOWN: '单位原件缺失或已失效，请重新核对单位绑定。',
  PLAN_POLICY_UNIT_PRECISION: '数量超出当前单位的精度，请调整数量。',
  PLAN_POLICY_SOURCE_CHANGED: '产品、Site 或技术修订已变更，请重新选择准确版本。',
  PLAN_POLICY_CONFLICT: '有效区间重叠，请检查被替代版本和区间。',
  PLAN_POLICY_CONTROL_CHANGED: '控制版本已变更，请重新加载策略版本。',
  PLAN_POLICY_MODE_REQUIRED: '请选择自制或采购。',
  PLAN_POLICY_LEAD_REQUIRED: '请填写提前期。',
  PLAN_POLICY_SAFETY_STOCK_REQUIRED: '请填写安全库存。',
  PLAN_POLICY_LOT_REQUIRED: '请填写有效的批量规则和对应数量。',
  PLAN_POLICY_INVALID: '请检查范围、时间和数量格式。',
  PLAN_POLICY_NOT_FOUND: '没有可读取的记录。',
  PLAN_POLICY_ACTION_FORBIDDEN: '当前没有执行此操作的权限。',
  PLAN_POLICY_KEY_CONFLICT: '原键与提交内容不一致，请查询原结果。',
  PLAN_POLICY_KEY_CLOSED: '原键已关闭，请核对当前策略版本。',
  PLAN_POLICY_SOURCES_UNAVAILABLE: '当前无法读取策略来源。',
  PLAN_POLICY_STORE_UNAVAILABLE: '计划策略服务暂不可用。',
  TECHNICAL_RETRY: '本次操作已回滚，可按原键重试。',
}

function errorCode(error: unknown) {
  const value = error as { response?: { data?: { message?: string } } }
  return value?.response?.data?.message ?? ''
}
function show(text: string, type: typeof messageType.value = 'warning') {
  message.value = text
  messageType.value = type
}
function showReason(code: string) { show(explanations[code] ?? '请求失败', 'error') }
function invalidatePreview() { generation++; resolution.value = undefined; working.value = false; message.value = '' }
function clearDraft() {
  draft.value = emptyDraft()
  from.value = ''
  until.value = ''
  replaces.value = undefined
}
function invalidateScope() {
  invalidatePreview()
  history.value = undefined
  lastReceipt.value = undefined
  clearDraft()
}
function clearProduct() {
  invalidateScope()
  products.value = []
  productKey.value = ''
  choices.value = []
  basisKey.value = ''
}
function selectBasis(id: string) {
  invalidateScope()
  basisKey.value = id
}
function sameScope(input: PolicyScope) {
  const active = scope.value
  if (!active || input.purpose !== active.purpose || input.activity !== active.activity || input.source !== active.source
    || input.unitBindingVersion !== active.unitBindingVersion || input.unitBindingDigest !== active.unitBindingDigest) return false
  return (['product', 'site', 'mapping', 'revision', 'configuration', 'unit'] as const).every(name => {
    const { owner, id, version, digest } = input[name]
    const ref = active[name]
    return owner === ref.owner && id.toLowerCase() === ref.id.toLowerCase() && version === ref.version && digest === ref.digest
  })
}

async function observe<T>(send: () => Promise<T>, apply: (value: T) => void) {
  const request = ++generation
  const stamp = identityStamp()
  working.value = true
  message.value = ''
  try {
    const result = await send()
    if (request === generation && stamp === identityStamp()) apply(result)
  } catch (error) {
    if (request === generation && stamp === identityStamp()) showReason(errorCode(error))
  } finally {
    if (request === generation && stamp === identityStamp()) working.value = false
  }
}

async function lookup() {
  clearProduct()
  if (!search.value.trim()) return
  await observe(() => productUnitApi.lookup(search.value.trim()), response => { products.value = response.data })
}
async function selectProduct(id: string) {
  invalidateScope()
  productKey.value = id
  choices.value = []
  basisKey.value = ''
  const product = products.value.find(item => item.id === id)
  if (!product) return
  await observe(() => itemPolicyOwner.choices(product.id, product.productVersion), response => {
    choices.value = response.data
    if (!choices.value.length) show('该产品没有可采用的 Site、技术修订和单位组合。')
  })
}

async function loadHistory(more = false) {
  const current = scope.value
  if (!current) return
  const prior = more ? history.value : undefined
  await observe(() => itemPolicyOwner.history(current, prior?.next ?? undefined), response => {
    history.value = prior ? { ...response.data, versions: [...prior.versions, ...response.data.versions] } : response.data
  })
}
function point(): PolicyPoint | undefined {
  return scope.value && asOf.value ? { scope: scope.value, at: new Date(asOf.value).toISOString() } : undefined
}
async function preview() {
  resolution.value = undefined
  const input = point()
  if (!input) return
  await observe(() => itemPolicyOwner.preview(input), response => {
    resolution.value = response.data
    if (response.data.reason) showReason(response.data.reason)
  })
}

function copyDraft(row: Version) {
  if (!sameScope(row.content.scope)) return
  clearDraft()
  const { makeOrBuy, lotRule, leadDays, safetyStock, moqQty, multipleQty } = row.content
  draft.value = { makeOrBuy, lotRule, leadDays, safetyStock, moqQty, multipleQty }
  const localTime = (value: string) => {
    const date = new Date(value)
    return new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 23)
  }
  from.value = localTime(row.content.from)
  until.value = row.content.until ? localTime(row.content.until) : ''
}
function exact(value: string | null) { return value?.trim() || null }

function save() {
  if (!scope.value || !history.value || !from.value) return
  const { makeOrBuy, lotRule, leadDays, safetyStock, moqQty, multipleQty } = draft.value
  start({ kind: 'DRAFT', body: {
    operationId: crypto.randomUUID(), expectedControl: history.value.control,
    draft: { scope: scope.value, from: new Date(from.value).toISOString(), until: until.value ? new Date(until.value).toISOString() : null,
      makeOrBuy: makeOrBuy || null, lotRule: lotRule || null, leadDays: exact(leadDays), safetyStock: exact(safetyStock),
      moqQty: exact(moqQty), multipleQty: exact(multipleQty) },
  } })
}
function freeze() {
  const row = activeDraft.value
  if (!row) return
  start({ kind: 'FROZEN', body: {
    operationId: crypto.randomUUID(), draftId: row.id, expectedControl: row.id, replaces: replaces.value || null,
  } })
}
function capture() {
  const input = point()
  const observed = resolution.value
  if (input && observed?.status === 'MATCH' && observed.version?.id && observed.control)
    start({ kind: 'RUN', body: { operationId: crypto.randomUUID(), point: input,
      expectedVersion: observed.version.id, expectedControl: observed.control } })
}

function start(intent: PolicyIntent) {
  if (working.value) return
  const attempt = policyRecovery.begin(intent)
  if (attempt) void decide(attempt, false)
}

async function decide(attempt: PolicyAttempt, reading: boolean) {
  const request = ++generation
  const current = () => request === generation && policyRecovery.isCurrent(attempt)
  working.value = true
  message.value = ''
  try {
    const response = await (reading ? itemPolicyOwner.original(attempt.intent.body.operationId) : itemPolicyOwner.write(attempt.intent))
    if (!current()) return
    if (!matchesPolicyReceipt(attempt.intent, response.data)) {
      show('返回的原结果与操作不符，请按原键查询。', 'error')
      return
    }
    lastReceipt.value = response.data
    policyRecovery.clear(attempt)
    if (attempt.intent.kind !== 'RUN') {
      clearDraft()
      resolution.value = undefined
      if (scope.value) {
        void loadHistory()
        return
      }
    }
    show('已保存原结果。', 'success')
  } catch (error) {
    if (!current()) return
    const code = errorCode(error)
    if (reading) show('当前无法读取原结果，已保留原键。')
    else if (code === 'TECHNICAL_RETRY') {
      policyRecovery.rolledBack(attempt)
      showReason(code)
    } else if (definitiveRejection(error) && code !== 'PLAN_POLICY_KEY_CONFLICT') {
      policyRecovery.clear(attempt)
      showReason(code)
    } else show('操作结果未确认，请按原键查询。')
  } finally {
    if (request === generation && attempt.stamp === identityStamp()) working.value = false
  }
}

function recover() {
  const attempt = pending.value
  if (attempt && !working.value) void decide(attempt, true)
}
function retry() {
  if (!pending.value || working.value) return
  const attempt = policyRecovery.retry(pending.value)
  if (attempt) void decide(attempt, false)
}
function editAfterRollback() {
  const attempt = pending.value
  if (attempt?.retry && !working.value) policyRecovery.clear(attempt)
}
function identityChanged() {
  const stamp = identityStamp()
  if (pageIdentity === stamp) return
  pageIdentity = stamp
  clearProduct()
  search.value = ''
  activity.value = ''
  source.value = ''
  asOf.value = ''
  policyRecovery.sync()
}
onMounted(() => {
  identityChanged()
  window.addEventListener(AUTH_EVENT, identityChanged)
  window.addEventListener('storage', identityChanged)
  if (pending.value && !pending.value.retry) recover()
})
onBeforeUnmount(() => {
  generation++
  window.removeEventListener(AUTH_EVENT, identityChanged)
  window.removeEventListener('storage', identityChanged)
})
</script>

<style scoped>
.policy-page { padding: 16px; display: grid; gap: 16px; }
.policy-page h2, .policy-page h3 { margin: 0 0 12px; }
.policy-fields { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 0 16px; }
.policy-actions { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-block: 12px; }
.policy-actions :deep(.el-button + .el-button) { margin-left: 0; }
.policy-recovery code, .policy-page p code { overflow-wrap: anywhere; }
input[type='datetime-local'] { min-height: 32px; font: inherit; }
</style>
