<template>
  <section class="supply">
    <div class="toolbar">
      <h3>{{ t('供给快照') }}</h3>
      <select v-model="mode" :aria-label="t('查询方式')" @change="clear">
        <option value="cut">{{ t('固定切点') }}</option>
        <option value="operation">{{ t('原操作键') }}</option>
      </select>
      <input v-model.trim="key" data-testid="supply-key" :aria-label="t('供给查询标识')"
        :placeholder="t('输入完整标识 UUID')" @input="invalidate" @keyup.enter="query(1)" />
      <button type="button" data-testid="supply-query" :disabled="busy || !uuid(key)" @click="query(1)">
        {{ busy ? t('查询中') : t('查看原结果') }}
      </button>
    </div>
    <p v-if="message" role="status">{{ message }}</p>
    <template v-if="page">
      <div class="summary">
        <strong>{{ page.itemCd }} · {{ page.state }} · {{ page.current }}</strong>
        <span>{{ t('截至地平线的候选量') }} {{ page.total ?? t('未知') }}</span>
        <span>{{ t('真实来源') }} {{ page.adoption }}</span>
        <span>{{ t('关联只读，不授予预留或发布许可') }}</span>
      </div>
      <p v-if="page.reasons.length" role="alert">{{ t('缺少或冲突的证据') }} · {{ page.reasons.join(' / ') }}</p>
      <div class="sources">
        <span v-for="source in page.watermarks" :key="source.owner">
          {{ source.owner }} · {{ t('水位') }} {{ source.watermark }} · {{ source.pages }}/{{ source.expected }} {{ t('页') }}
        </span>
      </div>
      <details>
        <summary>{{ t('适用范围与原始摘要') }}</summary>
        <p>{{ page.window.scope.purpose }} · {{ page.window.scope.activity }} · {{ page.window.at }} — {{ page.window.until }}</p>
        <p>Site {{ page.window.scope.site.id }} · {{ t('单位') }} {{ page.window.scope.unit.id }}</p>
        <p>{{ t('策略版本') }} {{ page.window.policyVersion }} · {{ t('切点') }} {{ page.cutId }}</p>
        <p>{{ t('切点摘要') }} {{ page.cutDigest }}<br />{{ t('页摘要') }} {{ page.pageDigest }}</p>
        <p v-for="input in page.sourcePages" :key="input.digest">
          {{ input.owner }} · {{ input.watermark }} · {{ input.ordinal }}/{{ input.count }} · {{ input.queryId }} · {{ input.digest }}
        </p>
      </details>
      <div v-if="page.rows.length" class="scroll">
        <table>
          <thead><tr><th>{{ t('来源与版本') }}</th><th>{{ t('原量') }}</th><th>{{ t('剩余') }}</th>
            <th>{{ t('候选量') }}</th><th>{{ t('资格') }}</th><th>{{ t('可用时点') }}</th><th>{{ t('需求关联') }}</th></tr></thead>
          <tbody><tr v-for="{ fact, remaining, eligible, receivedAt, replaces } in page.rows"
            :key="JSON.stringify(fact.native)">
            <td><details><summary>{{ fact.native.owner }} · {{ fact.stage }} · v{{ fact.native.version }}</summary>
              <p>{{ t('对象') }} {{ fact.native.objectId }}<br />{{ t('行') }} {{ fact.native.lineId }}<br />
                {{ t('谱系') }} {{ fact.lineage }}<br />{{ t('转移凭证') }} {{ fact.transferProof ?? '—' }}</p>
              <p>{{ t('发生') }} {{ fact.occurredAt }}<br />{{ t('记录') }} {{ fact.recordedAt }}<br />
                {{ t('接收') }} {{ receivedAt }}</p>
              <p v-for="prior in replaces" :key="prior.native.lineId">
                {{ t('替代前驱') }} {{ prior.stage }} · {{ prior.native.lineId }} · v{{ prior.native.version }}
              </p>
            </details></td>
            <td>{{ fact.quantity }}</td><td>{{ remaining }}</td><td>{{ eligible }}</td>
            <td>{{ fact.eligibility }}</td><td>{{ fact.availableAt }}</td>
            <td>{{ fact.pegging ? fact.pegging.demandId + ' · ' + fact.pegging.quantity : '—' }}</td>
          </tr></tbody>
        </table>
      </div>
      <div class="pager">
        <button type="button" :disabled="busy || page.ordinal <= 1" @click="query(page.ordinal - 1)">{{ t('上一页') }}</button>
        <span>{{ page.ordinal }} / {{ page.pageCount }}</span>
        <button type="button" data-testid="supply-next" :disabled="busy || page.ordinal >= page.pageCount"
          @click="query(page.ordinal + 1)">{{ t('下一页') }}</button>
      </div>
    </template>
  </section>
</template>

<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { mrpApi, type SupplyPage, type SupplyReceipt } from '@/api/plan/plan'

const { t } = useI18n()
const mode = ref('cut')
const key = ref('')
const message = ref('')
const page = ref<SupplyPage>()
const busy = ref(false)
let serial = 0
function uuid(value: unknown) {
  return typeof value === 'string' && /^[a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12}$/i.test(value)
    && !/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(value) ? value.toLowerCase() : ''
}
function invalidate() {
  serial++
  busy.value = false
  page.value = undefined
  message.value = ''
}
function clear() { key.value = ''; invalidate() }
onMounted(() => { window.addEventListener(AUTH_EVENT, clear); window.addEventListener('storage', clear) })
onUnmounted(() => { invalidate(); window.removeEventListener(AUTH_EVENT, clear); window.removeEventListener('storage', clear) })

async function query(ordinal: number) {
  const id = uuid(key.value)
  if (!id || !Number.isSafeInteger(ordinal) || ordinal < 1) return
  const previous = page.value
  const request = ++serial
  const stamp = identityStamp()
  const type = mode.value
  const active = () => request === serial && type === mode.value && stamp === identityStamp() && id === uuid(key.value)
  const invalid = t('原结果与请求不匹配，请核对标识')
  busy.value = true
  message.value = ''
  try {
    let cut = id
    let receipt: SupplyReceipt | undefined
    if (type === 'operation') {
      const { data } = await mrpApi.original(id)
      if (!active()) return
      if (!data || !['operationId', 'id', 'kind', 'state', 'policyVersion', 'digest'].every(k => Object.hasOwn(data, k))
        || !uuid(data.policyVersion) || !/^[a-f\d]{64}$/.test(data.digest)
        || uuid(data.operationId) !== id || !uuid(data.id) || !['PAGE', 'CUT'].includes(data.kind)
        || (data.kind === 'PAGE' ? data.state !== 'RECEIVED' : !['COMPLETE', 'UNKNOWN'].includes(data.state)))
        throw new Error(invalid)
      if (data.kind === 'PAGE') { message.value = t('来源页接收结果') + ' · ' + data.state + ' · ' + data.id; return }
      cut = uuid(data.id)
      receipt = data
    }
    const { data } = await mrpApi.supply(cut, ordinal)
    if (!active()) return
    if (!data || !['cutId', 'ordinal', 'pageCount', 'pageDigest', 'cutDigest', 'view'].every(k => Object.hasOwn(data, k))
      || uuid(data.cutId) !== cut || data.ordinal !== ordinal || !Number.isSafeInteger(data.pageCount)
      || data.pageCount < ordinal || data.view !== 'MRP' || !/^[a-f\d]{64}$/.test(data.pageDigest)
      || !/^[a-f\d]{64}$/.test(data.cutDigest) || previous && previous.cutDigest !== data.cutDigest
      || receipt && (data.cutDigest !== receipt.digest || data.state !== receipt.state
        || !data.window || !Object.hasOwn(data.window, 'policyVersion') || uuid(data.window.policyVersion) !== uuid(receipt.policyVersion))
      || !['COMPLETE', 'UNKNOWN'].includes(data.state) || !['CURRENT', 'STALE'].includes(data.current)
      || (data.state === 'UNKNOWN' ? data.total !== null : typeof data.total !== 'string' || !/^\d+(?:\.\d+)?$/.test(data.total)))
      throw new Error(invalid)
    page.value = data
  } catch (error) {
    if (active()) {
      page.value = undefined
      message.value = error instanceof Error && error.message === invalid ? invalid : t('供给原件不可读或暂时不可用，请按原键查询')
    }
  } finally { if (active()) busy.value = false }
}
</script>

<style scoped>
.supply { background: var(--el-bg-color); border: 1px solid var(--el-border-color-light); padding: 16px 20px; margin-bottom: 12px; border-radius: 4px; font-size: 13px; }
.toolbar, .summary, .sources, .pager { display: flex; flex-wrap: wrap; gap: 10px 16px; align-items: center; }
h3 { margin: 0 auto 0 0; font-size: 15px; }
input, select, button { font: inherit; color: inherit; background: inherit; border: 1px solid var(--el-border-color); border-radius: 4px; padding: 7px 10px; }
input { width: min(320px, 100%); min-width: 0; }
button { color: var(--el-color-primary); cursor: pointer; }
button:disabled { color: var(--el-text-color-disabled); cursor: default; }
.summary, .sources, details, .pager { margin-top: 12px; }
.pager { justify-content: flex-end; }
summary { cursor: pointer; color: var(--el-color-primary); }
p { overflow-wrap: anywhere; }
[role=alert] { color: var(--el-color-danger); }
.scroll { overflow-x: auto; margin-top: 12px; }
table { width: 100%; border-collapse: collapse; white-space: nowrap; text-align: left; }
td, th { border-bottom: 1px solid var(--el-border-color-light); padding: 8px; }
th { background: var(--el-fill-color-light); }
td details { margin: 0; }
</style>
