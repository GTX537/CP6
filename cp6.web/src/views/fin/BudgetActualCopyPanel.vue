<template>
  <details v-permission="'fin-budget:copy'">
    <summary>{{ t('按上年实际复制') }}</summary>
    <form class="options" @submit.prevent="capture">
      <span>{{ t('来源财年') }} {{ root.fiscalYear - 1 }}</span>
      <label>{{ t('已批准的实际复制政策引用') }}
        <textarea v-model.trim="policyText" required rows="2" />
      </label>
      <label>{{ t('指定历史 Cut 引用（可选）') }}
        <textarea v-model.trim="cutText" rows="2" />
      </label>
      <button type="submit" :disabled="locked || busy">{{ t('读取已提交快照') }}</button>
    </form>
    <p v-if="message" role="status">{{ message }}</p>
    <form v-if="snapshot && target" @submit.prevent="previewMapping">
      <p>{{ t('实际合计') }} {{ snapshot.total }} {{ snapshot.calendar.currency }} · {{ t('原 Cut') }} {{ snapshot.evidence.cut.version }}</p>
      <fieldset>
        <legend>{{ t('期间一对一映射') }}</legend>
        <div class="options">
          <label v-for="period in snapshot.calendar.periods" :key="period.id">
            {{ period.number }} · {{ period.start }}
            <select v-model="periods[period.id]" required>
              <option value="" disabled>{{ t('选择目标期间') }}</option>
              <option v-for="choice in target.periods" :key="choice.id" :value="choice.id">{{ choice.number }} · {{ choice.start }}</option>
            </select>
          </label>
        </div>
      </fieldset>
      <fieldset>
        <legend>{{ t('预算桶映射') }}</legend>
        <div v-for="bucket in snapshot.evidence.buckets" :key="bucket.id" class="options">
          <span>{{ bucket.source.account.id }}</span>
          <label>{{ t('科目') }}
            <select v-model="accounts[bucket.id]" required>
              <option value="" disabled>{{ t('选择准确科目') }}</option>
              <option v-for="choice in choices.accounts" :key="choice.reference.id" :value="choice.reference.id">{{ choice.code }} · {{ choice.name }}</option>
            </select>
          </label>
          <label v-if="bucket.centerKind === 'EXACT'">{{ t('成本中心') }}
            <select v-model="centers[bucket.id]" required>
              <option value="" disabled>{{ t('选择准确成本中心') }}</option>
              <option v-for="choice in choices.centers" :key="choice.reference.id" :value="choice.reference.id">{{ choice.code }} · {{ choice.name }}</option>
            </select>
          </label>
          <span v-else>{{ t('全部中心') }}</span>
          <label v-if="bucket.costObjectKind === 'EXACT'">
            <input v-model="objects[bucket.id]" type="checkbox" required>
            {{ t('沿用原成本对象的准确版本') }} {{ bucket.source.costObject?.id }}
          </label>
        </div>
      </fieldset>
      <button type="submit" :disabled="locked || busy">{{ t('预览复制映射') }}</button>
    </form>
    <div v-if="mapping">
      <p>{{ t('目标合计') }} {{ mapping.totalBefore }} → {{ mapping.totalAfter }} {{ root.currency }} · {{ t('预算行') }} {{ mapping.lines.length }}</p>
      <button v-permission="'fin-budget:add'" type="button" :disabled="locked || busy || !name.trim()" @click="attach">
        {{ t('按映射新建草稿') }}
      </button>
    </div>
  </details>
</template>

<script setup lang="ts">
import { onUnmounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import {
  budgetDraftApi as api, type BudgetActualSnapshot, type BudgetCalendar, type BudgetDimension,
  type BudgetMapping, type BudgetMasterChoices, type BudgetRoot, type BudgetSource,
} from '@/api/fin/budgetDraft'
import { budgetMessage } from './budgetDraftMessages'
import { glUuid } from './glJournalDraft'

const props = defineProps<{ ledger: string; root: BudgetRoot; locked: boolean; name: string }>()
const emit = defineEmits<{ attach: [mappingId: string]; replaced: [] }>()
const { t } = useI18n()
const policyText = ref('')
const cutText = ref('')
const snapshot = ref<BudgetActualSnapshot>()
const target = ref<BudgetCalendar>()
const choices = ref<BudgetMasterChoices>({ accounts: [], centers: [] })
const mapping = ref<BudgetMapping>()
const periods = reactive<Record<string, string>>({})
const accounts = reactive<Record<string, string>>({})
const centers = reactive<Record<string, string>>({})
const objects = reactive<Record<string, boolean>>({})
const busy = ref(false)
const message = ref('')
let request = 0

async function run<T>(perform: () => Promise<T>, apply: (result: T) => void) {
  const id = ++request
  const stamp = identityStamp()
  const ledger = props.ledger
  const root = props.root.id
  const active = () => request === id && stamp === identityStamp() && ledger === props.ledger
    && root === props.root.id && authenticationCanRead()
  message.value = ''
  busy.value = true
  try {
    const result = await perform()
    if (active()) apply(result)
  } catch (error) {
    if (active()) message.value = t(budgetMessage((error as { response?: { data?: { message?: string } } })
      .response?.data?.message ?? 'BUDGET_QUERY_UNAVAILABLE'))
  } finally {
    if (request === id) busy.value = false
  }
}

function sourceReference(text: string): BudgetSource | undefined {
  try {
    const candidate = JSON.parse(text) as BudgetSource
    if (candidate && ['owner', 'id', 'version', 'digest', 'purpose'].every(key => Object.hasOwn(candidate, key))
      && glUuid(candidate.id) && /^[0-9a-f]{64}$/.test(candidate.digest) && candidate.owner && candidate.version && candidate.purpose)
      return candidate
  } catch { /* 等待填写完整的上游原件引用。 */ }
}

async function capture() {
  const policy = sourceReference(policyText.value)
  if (!policy) {
    message.value = t('请输入完整的原政策引用')
    return
  }
  const exactCut = cutText.value ? sourceReference(cutText.value) : undefined
  if (cutText.value && !exactCut) {
    message.value = t('请输入完整的历史 Cut 引用')
    return
  }
  snapshot.value = undefined
  mapping.value = undefined
  const year = props.root.fiscalYear - 1
  await run(async () => {
    const [source, calendar, master] = await Promise.all([
      api.calendar(props.ledger, year), api.calendar(props.ledger, props.root.fiscalYear), api.masters(props.ledger),
    ])
    const actual = await api.actual(props.ledger, { calendarId: source.calendarId, fiscalYear: year, policy, exactCut })
    return { actual, calendar, master }
  }, ({ actual, calendar, master }) => {
    for (const item of actual.calendar.periods) periods[item.id] = ''
    for (const bucket of actual.evidence.buckets) {
      accounts[bucket.id] = ''
      centers[bucket.id] = ''
      objects[bucket.id] = false
    }
    snapshot.value = actual
    target.value = calendar
    choices.value = master
  })
}

async function previewMapping() {
  const original = snapshot.value
  if (!original || props.locked) return
  const selected = original.calendar.periods.map(period => ({ sourcePeriodId: period.id, targetPeriodId: periods[period.id] ?? '' }))
  const dimensions: Parameters<typeof api.mapping>[2]['dimensions'] = []
  for (const bucket of original.evidence.buckets) {
    const account = choices.value.accounts.find(item => item.reference.id === accounts[bucket.id])?.reference
    const center = choices.value.centers.find(item => item.reference.id === centers[bucket.id])?.reference
    const object = objects[bucket.id] ? bucket.source.costObject : null
    if (!account || (bucket.centerKind === 'EXACT' && !center) || (bucket.costObjectKind === 'EXACT' && !object)) return
    dimensions.push({ sourceBucketId: bucket.id, account,
      center: (center ? { kind: 'EXACT', reference: center } : { kind: 'ALL' }) as BudgetDimension,
      costObject: (object ? { kind: 'EXACT', reference: object } : { kind: 'ALL' }) as BudgetDimension })
  }
  await run(() => api.mapping(props.ledger, props.root.id, { snapshotId: original.id, periods: selected, dimensions }),
    result => {
      if (glUuid(result.id) && glUuid(result.snapshotId) === glUuid(original.id) && glUuid(result.rootId) === glUuid(props.root.id))
        mapping.value = result
    })
}

function attach() { if (mapping.value && !props.locked && props.name.trim()) emit('attach', mapping.value.id) }
function changed() {
  request++
  busy.value = false
  mapping.value = undefined
  emit('replaced')
}
watch([periods, accounts, centers, objects], changed, { deep: true, flush: 'sync' })
watch([policyText, cutText], () => { changed(); snapshot.value = undefined }, { flush: 'sync' })
onUnmounted(() => { request++ })
</script>

<style scoped>
details, form { margin-block: .75rem; }
fieldset { margin-block: .5rem; padding: .5rem; border: 1px solid var(--el-border-color-light); }
.options { display: flex; flex-wrap: wrap; align-items: end; gap: .6rem; margin-block: .4rem; }
.options label { display: grid; gap: .25rem; }
</style>
