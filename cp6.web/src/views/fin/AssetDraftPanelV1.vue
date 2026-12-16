<template>
  <section class="draft">
    <button v-if="!opened" type="button" data-asset="open" @click="open">{{ t('草稿预检') }}</button>
    <template v-else>
      <header>
        <strong>{{ t(category ? '类别草稿预检' : '卡片草稿预检') }}</strong>
        <button type="button" data-asset="close" @click="close">{{ t('关闭') }}</button>
      </header>
      <p>{{ t(category ? '只检查候选规则，不保存草稿。缺少独立复核，不可发布。' : '只检查候选规则，不保存草稿。缺少独立复核，不可激活。') }}</p>
      <form @submit.prevent="check">
        <label>{{ t('财务账套') }}
          <select v-model="book" name="book">
            <option value="">{{ t('请选择账套') }}</option>
            <option v-for="b in books" :key="b.contextToken" :value="b.contextToken">{{ b.scope.legalEntityKey }} / {{ b.scope.ledgerKey }}</option>
          </select>
        </label>
        <label>{{ t(category ? '候选类别' : '资产类别') }}
          <select v-model="draft.categoryId" name="category">
            <option value="">{{ t(category ? '新增类别' : '请选择类别') }}</option>
            <option v-for="c in categories" :key="c.id" :value="c.id">{{ c.code }} · {{ c.name }}</option>
          </select>
        </label>
        <label v-if="category">{{ t('上级类别') }}
          <select v-model="draft.parentId" name="parent">
            <option value="">{{ t('无上级') }}</option>
            <option v-for="c in categories" :key="c.id" :value="c.id">{{ c.code }} · {{ c.name }}</option>
          </select>
        </label>
        <template v-else>
          <label>{{ t('登记类型') }}
            <select v-model="draft.registration" name="registration">
              <option value="NEW_REGISTER">{{ t('新增登记') }}</option>
              <option value="OPENING_IMPORT">{{ t('期初导入') }}</option>
            </select>
          </label>
          <label>{{ t('原值') }}<input v-model="draft.originalValue" inputmode="decimal" name="originalValue"></label>
          <label>{{ t('币种') }}<input v-model="draft.currency" maxlength="3" placeholder="CNY"></label>
          <label>{{ t('取得日期') }}<input v-model="draft.acquired" type="date"></label>
        </template>
        <label>{{ t('折旧方法') }}
          <select v-model="draft.method" name="method">
            <option value="">{{ t('未设置') }}</option>
            <option v-if="!category" value="INHERIT">{{ t('继承类别默认') }}</option>
            <option v-for="m in [1, 2, 3, 4]" :key="m" :value="String(m)">{{ t('asset.method.' + m) }}</option>
          </select>
        </label>
        <label v-if="!category">{{ t('寿命来源') }}
          <select v-model="draft.lifeMode">
            <option value="UNSET">{{ t('未设置') }}</option>
            <option value="INHERIT">{{ t('继承类别默认') }}</option>
            <option value="OVERRIDE">{{ t('明确指定') }}</option>
          </select>
        </label>
        <label v-if="category || draft.lifeMode === 'OVERRIDE'">{{ t('寿命（月）') }}<input v-model="draft.life" type="number" min="1" max="1200"></label>
        <label v-if="!category">{{ t('残值来源') }}
          <select v-model="draft.salvageMode" name="salvageMode">
            <option value="UNSET">{{ t('未设置') }}</option>
            <option value="INHERIT">{{ t('继承类别默认') }}</option>
            <option value="RATE">{{ t('明确指定残值率（可填 0）') }}</option>
            <option value="AMOUNT">{{ t('明确指定残值金额（可填 0）') }}</option>
          </select>
        </label>
        <label v-if="category || ['RATE','AMOUNT'].includes(draft.salvageMode)">
          {{ t(category ? '默认残值率（0 至 1）' : draft.salvageMode === 'RATE' ? '残值率（0 至 1）' : '残值金额') }}
          <input v-model="draft.salvage" inputmode="decimal" name="salvage">
        </label>
        <template v-if="!category && workload">
          <label>{{ t('总工作量') }}<input v-model="draft.total" inputmode="decimal"></label>
          <label>{{ t('工作量单位') }}<input v-model="draft.unit"></label>
        </template>
        <template v-if="!category">
          <label>{{ t('机器 ID') }}<input v-model.trim="draft.machine" placeholder="UUID"></label>
          <label>{{ t('成本中心 ID') }}<input v-model.trim="draft.center" placeholder="UUID"></label>
          <label>{{ t('映射有效日') }}<input v-model="draft.date" type="date"></label>
          <label>{{ t('日历 ID') }}<input v-model.trim="draft.calendar" placeholder="UUID"></label>
          <label>{{ t('起折政策 ID') }}<input v-model.trim="draft.policy" placeholder="UUID"></label>
          <template v-if="draft.registration === 'NEW_REGISTER'">
            <label>{{ t('认可依据') }}
              <select v-model="draft.recognition">
                <option value="">{{ t('未提供') }}</option>
                <option value="RECOGNITION_FACT">{{ t('原认可事实') }}</option>
                <option value="NO_NEW_ACCOUNTING_POLICY">{{ t('无新账务政策') }}</option>
              </select>
            </label>
            <label v-if="draft.recognition">{{ t('依据定位符') }}<input v-model.trim="draft.locator"></label>
          </template>
          <template v-else>
            <label>{{ t('期初基准日') }}<input v-model="draft.asOf" type="date"></label>
            <label>{{ t('累计折旧') }}<input v-model="draft.accumulated" inputmode="decimal"></label>
            <label>{{ t('已履行期数') }}<input v-model="draft.periods" type="number" min="0"></label>
            <label>{{ t('最后履行期') }}<input v-model.trim="draft.lastPeriod"></label>
            <label>{{ t('账簿定位符') }}<input v-model.trim="draft.bookLocator"></label>
            <label>{{ t('复核依据定位符') }}<input v-model.trim="draft.review"></label>
            <label>{{ t('履行依据定位符') }}<input v-model.trim="draft.fulfillment"></label>
            <label v-if="workload">{{ t('累计工作量') }}<input v-model="draft.done" inputmode="decimal"></label>
            <label v-if="workload">{{ t('工作量依据定位符') }}<input v-model.trim="draft.workloadLocator"></label>
          </template>
        </template>
        <footer>
          <span v-if="!category">{{ t('显式零保留为零。仅选择继承时使用类别默认值。') }}</span>
          <button type="submit" data-asset="check" :disabled="busy || !choice || (!category && !draft.categoryId)">
            {{ t(busy ? '正在预检' : '检查草稿') }}
          </button>
        </footer>
      </form>
      <div role="status" aria-live="polite">
        <p v-if="failure">{{ t(failure) }}</p>
        <template v-if="result">
          <p v-if="result.salvageRate != null">{{ t('候选残值率') }} {{ result.salvageRate }}</p>
          <p v-if="result.salvageAmount != null">{{ t('候选残值金额') }} {{ result.salvageAmount }}</p>
          <p v-if="result.observedCenterId">{{ t('当日观察到的成本中心') }} {{ result.observedCenterId }}</p>
          <p v-if="result.history === 'LEGACY_UNPROVEN'">{{ t('历史依据未核证，不能补签。') }}</p>
          <ul><li v-for="issue in result.issues" :key="issue">{{ t(messages[issue] ?? '请核对输入、权限与依据后重新预检') }}</li></ul>
        </template>
      </div>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onDeactivated, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { assetDraftApiV1 } from '@/api/fin/asset'
import type { AssetCardDraftV1, AssetCategoryDraftV1, AssetDraftResultV1, AssetDraftBookV1 } from '@/types/fin/asset'

const props = defineProps<{ category: boolean }>()
const { t } = useI18n()
const messages: Record<string, string> = {
  PARENT_CYCLE: '父链成环，请更换上级类别', PARENT_UNAVAILABLE: '上级类别或成本中心不可用',
  METHOD_INVALID: '请选择有效的折旧方法或明确继承', LIFE_INVALID: '寿命须为 1 至 1200 月，或明确继承',
  SALVAGE_INVALID: '请选择残值来源，核对残值率或金额', CATEGORY_INACTIVE: '类别已停用',
  ORIGINAL_VALUE_INVALID: '原值须大于零，最多 20 位整数和 8 位小数', CURRENCY_REQUIRED: '请填写三位大写币种',
  ACQUISITION_DATE_REQUIRED: '缺少取得日期', CALENDAR_REQUIRED: '缺少日历依据', START_POLICY_REQUIRED: '缺少起折政策',
  WORKLOAD_INVALID: '工作量法需要正数总量和单位，其他方法不填工作量', DIMENSION_INVALID: '请核对机器、成本中心和映射有效日',
  CENTER_SOURCE_UNPROVEN: '找不到唯一有效的机器与成本中心对应关系', CENTER_NOT_AVAILABLE: '成本中心不可用',
  MACHINE_INTERVAL_CONFLICT: '同一机器对应多个有效成本中心，请先修正映射',
  RECOGNITION_REQUIRED: '缺少认可事实或无新账务政策', OPENING_INCOMPLETE: '请补齐期初日期、累计、期数、账簿和复核履行依据',
  LAST_PERIOD_REQUIRED: '缺少最后履行期', OPENING_EXCEEDS_BASIS: '累计折旧超过原值减残值',
  OPENING_WORKLOAD_REQUIRED: '请核对累计工作量及其依据', EVIDENCE_CONFLICT: '请按登记类型提供对应依据',
  SHARED_PARTICIPANTS_UNPROVEN: '共享参加者和独立复核尚未核证，预检不产生批准或凭证。',
  HEAD_STALE: '版本已变化，请核实后重新预检', HEAD_REQUIRED: '缺少对照版本，请重新预检',
  TEMPORARY: '暂时无法检查，请重新预检', IDENTITY_IMMUTABLE: '卡片身份不可覆盖',
  FINANCIAL_REVISION_REQUIRED: '财务变更需要独立修订', EXPENSE_OVERRIDE_INVALID: '费用科目需明确指定覆盖方式',
  METADATA_INVALID: '请核对保管人、位置和备注长度', REGISTRATION_INVALID: '请选择登记类型',
}
const empty = () => ({
  categoryId: '', parentId: '', registration: 'NEW_REGISTER' as 'NEW_REGISTER' | 'OPENING_IMPORT',
  method: '', lifeMode: 'UNSET' as 'UNSET' | 'INHERIT' | 'OVERRIDE', life: '' as number | '',
  salvageMode: 'UNSET' as NonNullable<AssetCardDraftV1['salvageMode']>, salvage: '', originalValue: '', currency: '',
  acquired: '', total: '', unit: '', machine: '', center: '', date: '', calendar: '', policy: '',
  recognition: '' as '' | 'RECOGNITION_FACT' | 'NO_NEW_ACCOUNTING_POLICY', locator: '',
  asOf: '', accumulated: '', periods: '' as number | '', lastPeriod: '', bookLocator: '', review: '',
  fulfillment: '', done: '', workloadLocator: '',
})
const draft = ref(empty())
const book = ref('')
const books = ref<AssetDraftBookV1[]>([])
const categories = ref<{ id: string; code: string; name: string; defaultMethod: number }[]>([])
const choice = computed(() => books.value.find(b => b.contextToken === book.value))
const workload = computed(() => draft.value.method === '4' || (draft.value.method === 'INHERIT'
  && categories.value.find(c => c.id === draft.value.categoryId)?.defaultMethod === 4))
const result = ref<AssetDraftResultV1>()
const opened = ref(false)
const busy = ref(false)
const failure = ref('')
let sequence = 0
let head: string | undefined
const uuid = (value: string) => value.toLowerCase()

function invalidate() {
  sequence++
  busy.value = false
  head = undefined
  failure.value = ''
  result.value = undefined
}
watch(draft, invalidate, { deep: true, flush: 'sync' })
watch(book, () => { draft.value = empty() }, { flush: 'sync' })
watch(() => draft.value.salvageMode, () => { draft.value.salvage = '' }, { flush: 'sync' })
function close() {
  invalidate()
  opened.value = false
  books.value = []
  categories.value = []
  book.value = ''
  draft.value = empty()
}
function ticket() {
  const id = ++sequence
  const stamp = identityStamp()
  const selected = book.value
  const category = draft.value.categoryId
  return () => opened.value && sequence === id && identityStamp() === stamp
    && selected === book.value && category === draft.value.categoryId
}
async function open() {
  close()
  opened.value = true
  const current = ticket()
  try {
    const [options, rows] = await Promise.all([assetDraftApiV1.books(), assetDraftApiV1.categories()])
    if (!current()) return
    books.value = options.choices.map(b => ({ ...b, contextToken: uuid(b.contextToken) }))
    categories.value = rows.data.flatMap(c => c.id ? [{ ...c, id: uuid(c.id) }] : [])
    if (!books.value.length) failure.value = '没有可读账套，请核对财务权限'
  } catch { if (current()) failure.value = '无法读取账套或类别，请核对权限后重新打开' }
}
function candidate(scope: AssetDraftBookV1['scope']): AssetCategoryDraftV1 | AssetCardDraftV1 {
  const d = draft.value
  const method = d.method && d.method !== 'INHERIT' ? Number(d.method) : undefined
  const lifeMonths = d.life === '' ? undefined : d.life
  if (props.category) return { scope, id: d.categoryId || undefined, parentId: d.parentId || undefined, method, lifeMonths, salvageRate: d.salvage }
  return {
    scope, categoryId: d.categoryId, registration: d.registration, originalValue: d.originalValue,
    currency: d.currency, acquisitionDate: d.acquired || undefined, method,
    methodMode: method ? 'OVERRIDE' : d.method === 'INHERIT' ? 'INHERIT' : 'UNSET',
    lifeMode: d.lifeMode, lifeMonths: d.lifeMode === 'OVERRIDE' ? lifeMonths : undefined,
    salvageMode: d.salvageMode, salvageRate: d.salvageMode === 'RATE' ? d.salvage : undefined,
    salvageAmount: d.salvageMode === 'AMOUNT' ? d.salvage : undefined,
    totalWorkload: workload.value ? d.total : undefined, workloadUnit: workload.value ? d.unit : undefined,
    machineId: uuid(d.machine) || undefined, costCenterId: uuid(d.center) || undefined, effectiveDate: d.date || undefined,
    calendarId: uuid(d.calendar) || undefined, startPolicyId: uuid(d.policy) || undefined,
    recognition: d.registration === 'NEW_REGISTER' && d.recognition ? { kind: d.recognition, locator: d.locator } : undefined,
    opening: d.registration === 'OPENING_IMPORT' ? {
      asOf: d.asOf || undefined, accumulated: d.accumulated, fulfilledPeriods: d.periods === '' ? undefined : d.periods,
      lastPeriod: d.lastPeriod, bookLocator: d.bookLocator, reviewLocator: d.review, fulfillmentLocator: d.fulfillment,
      accumulatedWorkload: workload.value ? d.done : undefined, workloadLocator: workload.value ? d.workloadLocator : undefined,
    } : undefined,
  }
}
async function check() {
  if (busy.value || !choice.value) return
  const current = ticket()
  const { contextToken, scope } = choice.value
  const input = candidate(scope)
  const send = () => assetDraftApiV1.check(props.category ? 'category' : 'card', contextToken, { ...input, expectedHead: head })
  busy.value = true
  failure.value = ''
  result.value = undefined
  try {
    let response = await send()
    if (!current()) return
    // 仅首次缺观察头时读取一次。旧头必须由用户重新发起。
    if (response.code === 428 && !head && typeof response.currentHead === 'string' && response.currentHead.trim()) {
      head = response.currentHead
      response = await send()
      if (!current()) return
    }
    if (response.code === 412 || response.code === 428) head = undefined
    if (response.isExecutionPermit !== false || response.canPublish !== false || response.canActivate !== false
      || !Array.isArray(response.issues) || !response.issues.length) throw new Error()
    result.value = response
  } catch (error) {
    if (!current()) return
    const status = (error as { response?: { status?: number } })?.response?.status
    failure.value = status === 404 ? '对象不存在或不可见，请核对当前账套和权限'
      : status === 400 ? '输入格式无效，请检查日期和 ID' : '预检请求失败，请重新预检'
  } finally { if (current()) busy.value = false }
}
const events = [AUTH_EVENT, 'cp6-workspace-authority-changed']
onMounted(() => events.forEach(event => window.addEventListener(event, close)))
onDeactivated(close)
onBeforeUnmount(() => {
  events.forEach(event => window.removeEventListener(event, close))
  close()
})
</script>

<style scoped>
.draft { margin-bottom: 12px; color: var(--el-text-color-primary); font-size: 14px; }
.draft:has(form) { padding: 16px; border: 1px solid var(--el-border-color); border-radius: 6px; }
header, footer { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 10px; }
form { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 266px), 1fr)); gap: 12px 18px; }
label { display: grid; gap: 6px; min-width: 0; }
button, input, select { color: inherit; border: 1px solid var(--el-border-color); border-radius: 4px; background: var(--el-bg-color); font: inherit; padding: 7px 10px; min-width: 0; }
input[inputmode=decimal] { font-variant-numeric: tabular-nums; }
button { cursor: pointer; color: var(--el-color-primary); }
button[type=submit] { color: white; background: var(--el-color-primary); }
button:disabled { cursor: default; opacity: .55; }
footer { grid-column: 1 / -1; color: var(--el-text-color-regular); }
[role=status] { line-height: 1.7; }
ul { padding-left: 18px; margin-bottom: 0; }
</style>
