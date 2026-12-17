<template>
  <section class="estimate-sources">
    <header>
      <h1>{{ t('估算来源详情') }}</h1>
      <el-button :loading="pending" @click="load">{{ t('刷新') }}</el-button>
    </header>
    <p v-if="error" role="alert">{{ t(error) }}</p>
    <p v-else-if="pending" role="status">{{ t('正在读取估算来源') }}</p>
    <template v-else-if="draft">
      <div>
        <h2>{{ draft.body.title }}</h2>
        <p>{{ t('草稿修订') }} {{ draft.draftRevision }} · {{ t(draft.body.profile === 'PAPER_SHEET' ? '纸材估算' : '通用材料估算') }}</p>
      </div>
      <section v-if="draft.mainSource" class="main-source">
        <h2>{{ t('Main 请求来源') }}</h2>
        <dl>
          <template v-for="[label, value] in mainFields" :key="label">
            <dt>{{ t(label) }}</dt><dd>{{ value }}</dd>
          </template>
        </dl>
      </section>
      <section v-else>
        <h2>{{ t('来源关联') }}</h2>
        <p>{{ t('内部估算，尚未关联 Main 请求') }}</p>
      </section>
      <section>
        <h2>{{ t('草稿来源绑定') }}</h2>
        <p v-if="draft.bindings.length === 0">{{ t('尚无来源绑定') }}</p>
        <div v-else class="table-scroll">
          <table>
            <thead><tr>
              <th scope="col">{{ t('类型') }}</th>
              <th scope="col">{{ t('当前状态') }}</th>
              <th scope="col">{{ t('来源 Owner') }}</th>
              <th scope="col">{{ t('原件与版本') }}</th>
            </tr></thead>
            <tbody>
              <tr v-for="item in draft.bindings" :key="item.reference.bindingId">
                <td>{{ t(kindLabels[item.kind] ?? '来源') }}</td>
                <td>{{ t(bindingStatus(item)) }}</td>
                <td>{{ item.source?.owner ?? '—' }}</td>
                <td v-if="item.source">{{ item.source.id }} · {{ item.source.version }}</td>
                <td v-else>—</td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>
      <EstimateCalculationPanel v-if="calculation" :head="calculation" :can-edit="canEdit" />
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAxiosError } from 'axios'
import http from '@/api/http'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { usePermissionStore } from '@/stores/permission'
import EstimateCalculationPanel from './EstimateCalculationPanel.vue'
import { matchesCalculationHead, normalizeEstimateTag, type CalculationHead } from './estimateCalculationRecovery'

interface SourceReference { owner: string; id: string; version: string }
interface Binding {
  reference: { bindingId: string }
  kind: string
  knowledge: string
  source?: SourceReference
  paperCoverageEvidence?: unknown
}
interface MainSource {
  owner: string
  rootKey: string
  optionKey: string
  sourceHandoff: {
    handoffId: string
    requestVersion: string
    intentId: string
    intentDigest: string
    opportunityId: string
    accountId: string
    requirementVersion: string
    forecastVersion: string
  }
}
interface DraftDetails {
  estimateId: string
  draftRevision: number
  body: { title: string; profile: string }
  mainSource?: MainSource
  bindings: Binding[]
}

const props = defineProps<{ estimateId: unknown; revision?: unknown }>()
const { t } = useI18n()
const permissions = usePermissionStore()
const canRead = computed(() => permissions.loaded && permissions.has('erp-estimate-calc:query'))
const canEdit = computed(() => permissions.loaded && permissions.has('erp-estimate-calc:edit'))
const draft = ref<DraftDetails>()
const calculation = ref<CalculationHead>()
const pending = ref(false)
const error = ref('')
let active: AbortController | undefined

const kindLabels: Record<string, string> = {
  CUSTOMER: '客户', PRODUCT: '产品', MATERIAL: '材料', USAGE: '用量', CURRENCY: '币种', UOM: '单位',
  ENGINEERING: '工程来源', ROUTE_STEP: '工艺步骤', RATE: '费率', RATE_ASSUMPTION: '费率假设',
  FACTOR_ASSUMPTION: '因子假设', PAPER_PRICE: '纸材价格',
}

const mainFields = computed<[string, string][]>(() => {
  const main = draft.value?.mainSource
  if (!main) return []
  const source = main.sourceHandoff
  return [
    ['来源 Owner', main.owner], ['请求根', main.rootKey], ['方案键', main.optionKey], ['交接标识', source.handoffId],
    ['请求版本', source.requestVersion], ['意图标识', source.intentId], ['意图摘要', source.intentDigest],
    ['商机标识', source.opportunityId], ['账户标识', source.accountId],
    ['需求版本', source.requirementVersion], ['预测版本', source.forecastVersion],
  ]
})

function bindingStatus(binding: Binding) {
  if (binding.kind === 'PAPER_PRICE' && !binding.paperCoverageEvidence) return '待重新取得覆盖证明'
  if (binding.knowledge === 'UNKNOWN') return '待重新核实'
  return binding.knowledge === 'ASSUMPTION' ? '显式假设' : '已记录'
}

function uuid(value: unknown) {
  return typeof value === 'string' && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value)
    ? value.toLowerCase() : undefined
}

function hasText(object: object, key: string) {
  if (object === null || typeof object !== 'object') return false
  const value: unknown = Reflect.get(object, key)
  return Object.hasOwn(object, key) && typeof value === 'string' && value.trim().length > 0
}

function matches(data: DraftDetails | undefined, id: string, revision: number | undefined): data is DraftDetails {
  return !!data && Object.hasOwn(data, 'estimateId') && Object.hasOwn(data, 'draftRevision') &&
    uuid(data.estimateId) === id && Number.isSafeInteger(data.draftRevision) && data.draftRevision > 0 &&
    (revision === undefined || revision === data.draftRevision) &&
    !!data.body && hasText(data.body, 'title') && hasText(data.body, 'profile') &&
    Array.isArray(data.bindings) && data.bindings.every(item => !!item?.reference && !!uuid(item.reference.bindingId) &&
      hasText(item, 'kind') && hasText(item, 'knowledge') &&
      (item.source == null || ['owner', 'id', 'version'].every(key => hasText(item.source!, key)))) &&
    (data.mainSource == null || !!data.mainSource.sourceHandoff &&
      ['owner', 'rootKey', 'optionKey'].every(key => hasText(data.mainSource!, key)) &&
      ['handoffId', 'requestVersion', 'intentId', 'intentDigest', 'opportunityId', 'accountId',
        'requirementVersion', 'forecastVersion'].every(key => hasText(data.mainSource!.sourceHandoff, key)))
}

function clear() {
  active?.abort()
  active = undefined
  draft.value = undefined
  calculation.value = undefined
  pending.value = false
  error.value = ''
}

async function load() {
  clear()
  const id = uuid(props.estimateId)
  const revision = typeof props.revision === 'string' && /^[1-9][0-9]*$/.test(props.revision)
    ? Number(props.revision) : undefined
  if (!id || props.revision !== undefined && !Number.isSafeInteger(revision)) {
    error.value = '估算标识或草稿修订号无效'
    return
  }
  if (!authenticationCanRead() || !canRead.value) {
    if (permissions.loaded) error.value = '估算不存在或当前不可读取'
    return
  }
  const request = new AbortController()
  const stamp = identityStamp()
  active = request
  const applies = () => active === request && stamp === identityStamp() && canRead.value && authenticationCanRead()
  pending.value = true
  try {
    const result = await http.get<unknown, { code?: number; data?: DraftDetails; calculation?: unknown }>(`/main/v2/estimates/${id}/edit`, {
      params: revision === undefined ? undefined : { revision },
      signal: request.signal,
    })
    if (!applies()) return
    if (!result || !Object.hasOwn(result, 'code') || result.code !== 0 || !matches(result.data, id, revision)) {
      error.value = '估算来源响应不完整'
      return
    }
    draft.value = result.data
    const head = normalizeEstimateTag(result.calculation)
    if (matchesCalculationHead(head, id, result.data.draftRevision)) calculation.value = head
  } catch (failure) {
    if (applies()) error.value = isAxiosError(failure) && failure.response?.status === 404
      ? '估算不存在或当前不可读取' : '读取估算来源失败，请刷新后重试'
  } finally {
    if (applies()) pending.value = false
  }
}

watch([() => props.estimateId, () => props.revision, canRead], () => { void load() }, { flush: 'sync' })
onMounted(() => {
  window.addEventListener(AUTH_EVENT, load)
  if (!permissions.loaded) void permissions.loadMyActions().catch(() => {
    if (!canRead.value) error.value = '读取估算来源失败，请刷新后重试'
  })
  void load()
})
onBeforeUnmount(() => {
  window.removeEventListener(AUTH_EVENT, load)
  clear()
})
</script>

<style scoped>
.estimate-sources { max-width: 1080px; margin: 0 auto; padding: 24px; display: grid; gap: 16px; }
header { display: flex; align-items: center; flex-wrap: wrap; gap: 12px; justify-content: space-between; }
h1, h2, p { margin: 0; }
.estimate-sources > section { border: 1px solid var(--el-border-color); border-radius: 8px; padding: 16px; }
h2 { margin-bottom: 12px; }
dl { display: grid; grid-template-columns: minmax(110px, max-content) minmax(0, 1fr); gap: 8px 16px; margin: 0; }
dd { margin: 0; overflow-wrap: anywhere; }
.table-scroll { overflow: auto; }
table { border-collapse: collapse; width: 100%; text-align: left; }
th, td { padding: 10px; border-bottom: 1px solid var(--el-border-color-lighter); }
[role='alert'] { color: var(--el-color-danger); }
</style>
