<template>
  <section class="formal" :aria-label="t('正式报价')">
    <div class="tools">
      <label>{{ t('报价标识') }}
        <input data-root :value="root" :disabled="!!pending" @input="reset(input($event))" />
      </label>
      <button type="button" data-load :disabled="!root || locked" @click="load()">{{ t('读取当前版') }}</button>
      <button type="button" data-summary :disabled="!root || locked" @click="readSummary">{{ t('查看摘要') }}</button>
      <button type="button" data-reset :disabled="locked" @click="reset()">{{ t('清空并重新录入') }}</button>
      <strong v-if="head" data-phase>{{ t(phases[head.phase] ?? '待核对') }} · {{ t('修订') }} {{ head.revision }}</strong>
      <strong v-if="head?.evidenceMode === 'DEMO'" class="demo">{{ t('模拟数据，不能作为生产凭据') }}</strong>
    </div>
    <p v-if="message" role="status">{{ t(message) }}</p>
    <div v-if="pending" class="tools">
      <code>{{ pending.command.operationId }}</code>
      <button v-if="pending.status === 'UNKNOWN'" type="button" data-recover :disabled="busy" @click="send(pending, true)">
        {{ t('查询原操作') }}
      </button>
      <button v-else type="button" data-retry :disabled="busy" @click="send(pending)">{{ t('同键重试') }}</button>
    </div>
    <div v-if="summary" data-summary-result>
      <strong>{{ summary.title }} · {{ t(phases[summary.phase] ?? '待核对') }} · {{ t('修订') }} {{ summary.revision }}</strong>
      <span v-if="summary.evidenceMode === 'DEMO'" class="demo">{{ t('模拟数据') }}</span>
      <p v-if="summary.redactedFields.length">{{ t('单价及汇总金额已按权限隐藏') }}</p>
      <p v-else-if="summary.gross">{{ t('含税') }} {{ summary.gross }} {{ summary.currency }}</p>
    </div>
    <fieldset v-else :disabled="locked || !editable">
      <legend>{{ t('报价内容') }}</legend>
      <p v-if="editable">{{ t('最多 200 行。送审快照含价格和来源原件，不能超过 256 KiB。大批量报价请在录入前与报价负责人核对原件大小。') }}</p>
      <div class="grid">
        <label>{{ t('报价标题') }}<input v-model="draft.title" data-title maxlength="200" /></label>
        <label>{{ t('法人') }}<input v-model="draft.legalEntityKey" :disabled="!!head" /></label>
        <label>{{ t('据点') }}<input v-model="draft.baseCd" :disabled="!!head" /></label>
        <label>{{ t('业务员') }}<input v-model="draft.staffCd" /></label>
        <label>{{ t('直接报价原因') }}<input v-model="draft.manualOriginReason" /></label>
        <label>{{ t('交付日') }}<input v-model="draft.requiredDate" type="date" /></label>
        <label>{{ t('有效期至（UTC）') }}<input v-model="draft.validUntilUtc" placeholder="YYYY-MM-DDTHH:mm:ssZ" /></label>
        <label>{{ t('币种') }}<input v-model="draft.currency" maxlength="8" /></label>
        <label>{{ t('方式') }}
          <select v-model="draft.mode">
            <option value="STANDARD_FORMAL">{{ t('正式') }}</option>
            <option value="CONDITIONAL_FORMAL">{{ t('附条件正式') }}</option>
          </select>
        </label>
      </div>
      <div v-for="line in draft.lines" :key="line.lineId" class="line">
        <label><input v-model="draft.engineeringLineId" type="radio" :value="line.lineId" />{{ t('工程引用行') }}</label>
        <label>{{ t('项目') }}<input v-model="line.itemName1" /></label>
        <label>{{ t('数量') }}<input v-model="line.quantity" inputmode="decimal" /></label>
        <label>{{ t('单位') }}<input v-model="line.unit" /></label>
        <label>{{ t('单价') }}<input v-model="line.unitPrice" inputmode="decimal" :readonly="line.priceSource === 'OWNER_PRICE'" /></label>
        <label>{{ t('行条款') }}<input v-model="line.lineTerms" /></label>
        <label v-if="line.priceSource === 'MANUAL_PROPOSED'">{{ t('人工价依据') }}<input v-model="line.priceReason" /></label>
        <label v-if="line.unitPrice === '0'">{{ t('零价理由') }}<input v-model="line.zeroPriceReason" /></label>
        <label><input v-model="line.printTotal" type="checkbox" />{{ t('打印小计') }}</label>
        <button type="button" @click="remove(line.lineId)">{{ t('移除') }}</button>
      </div>
      <button type="button" :disabled="draft.lines.length >= 200" @click="add">{{ t('添加报价行') }}</button>
      <template v-if="head">
        <p>{{ t('按准确版本选择客户、产品、价格和估算；保存前由服务端核对。') }}</p>
        <div class="tools">
          <button type="button" @click="lookup">{{ t('查询可用来源') }}</button>
          <button v-for="(candidate, index) in candidates" :key="index" type="button" @click="choose(candidate)">
            {{ candidate.label }}
          </button>
          <button type="button" @click="select">{{ t('核对当前选择') }}</button>
        </div>
        <div v-if="selected">
          {{ selected.sources.customerDisplay }} · {{ t('净额') }} {{ selected.totals.net }} ·
          {{ t('税额') }} {{ selected.totals.tax }} · {{ t('含税') }} {{ selected.totals.gross }} {{ draft.currency }}
          <span data-tax> · {{ taxLabel(selected.sources) }}</span>
          <p>{{ t('工程主体摘要') }} <code>{{ selected.subject.bodyDigest }}</code></p>
        </div>
      </template>
    </fieldset>
    <div v-if="!summary" class="tools">
      <button v-if="!head" type="button" data-create :disabled="locked || !!pending || !!root" @click="write('CREATE')">
        {{ t('新建草稿') }}
      </button>
      <template v-else-if="editable">
        <button type="button" :disabled="locked || !!pending" @click="write('SAVE')">{{ t('保存草稿') }}</button>
        <template v-if="head.phase === 'DRAFT'">
          <label>{{ t('工程政策引用') }}<input v-model="engineering.policy" :disabled="locked" placeholder="JSON" /></label>
          <label>{{ t('工程裁定引用') }}<input v-model="engineering.finding" :disabled="locked" placeholder="JSON" /></label>
          <button type="button" :disabled="locked || dirty" @click="write('SUBMIT')">{{ t('送审已保存草稿') }}</button>
        </template>
      </template>
      <template v-else-if="head.phase === 'REVIEW' || head.phase === 'WITHDRAW_PENDING'">
        <span>{{ t('送审标识') }} {{ head.submissionId }}</span>
        <label>{{ t('决定标识') }}<input v-model="decisionId" :disabled="locked" /></label>
        <button type="button" :disabled="locked || !decisionId" @click="write('RECEIVE')">{{ t('接收审批决定') }}</button>
        <button v-if="head.phase === 'REVIEW'" type="button" :disabled="locked" @click="write('WITHDRAW')">{{ t('申请撤回') }}</button>
      </template>
      <button v-else-if="head.phase === 'DECIDED'" type="button" :disabled="locked" @click="write('APPLY')">
        {{ t('业务应用决定') }} · {{ head.decision }}
      </button>
      <button v-else-if="head.phase === 'APPROVED'" type="button" :disabled="locked" @click="write('SEAL')">
        {{ t('封存不可变版本，不签发') }}
      </button>
      <template v-else-if="head.phase === 'SEALED'">
        <button type="button" :disabled="locked" @click="write('REVISE')">{{ t('新建后继草稿') }}</button>
        <button type="button" :disabled="locked" @click="write('COPY')">{{ t('复制为新报价') }}</button>
      </template>
      <button v-if="head && (head.phase === 'APPROVED' || head.phase === 'DECIDED' && head.decision === 'APPROVED')"
        type="button" :disabled="locked" @click="write('REVISE')">{{ t('放弃本稿批准，重新选源送审') }}</button>
    </div>
    <QuoteIssuePanel v-if="head?.evidenceMode === 'REAL' && !summary && !pending && !busy &&
      ['DRAFT', 'REJECTED', 'WITHDRAWN', 'APPROVED', 'SEALED'].includes(head.phase)"
      :key="head.quoteId" :head="head" :draft="draft" @applied="openOffer" />
    <QuoteVersionDocument v-else-if="fileSource?.evidenceMode === 'REAL' && fileSource.versionNo > 0 && !busy"
      :key="fileSource.quoteId" :quote-id="fileSource.quoteId" :max-version="fileSource.versionNo" />
    <QuoteAcceptancePanel v-if="head?.evidenceMode === 'REAL' && head.versionNo > 0 && !summary && !pending && !busy &&
      ['REVIEW', 'WITHDRAW_PENDING', 'DECIDED'].includes(head.phase)" :head="head" />
    <template v-if="head?.versionNo">
      <p v-if="head.totals">
        {{ t('版本') }} {{ head.versionNo }} · {{ t('净额') }} {{ head.totals.net }} ·
        {{ t('税额') }} {{ head.totals.tax }} · {{ t('含税') }} {{ head.totals.gross }} {{ head.body.currency }}
        <span v-if="head.sources" data-tax> · {{ taxLabel(head.sources) }}</span>
      </p>
      <p v-for="item in head.disclosures" :key="item.lineId">{{ t('估算披露摘要') }} {{ item.disclosure.digest }}</p>
      <p v-for="condition in head.conditions" :key="condition.conditionId">{{ condition.text }}</p>
      <div class="tools">
        <label>{{ t('历史版号') }}<input v-model.number="version" type="number" min="1" :max="head.versionNo" /></label>
        <button type="button" :disabled="locked || !version" @click="load(version)">{{ t('对比版本') }}</button>
      </div>
      <template v-if="previous">
        <p>{{ t('原版摘要') }} {{ previous.versionDigest }}</p>
        <p v-if="dirty">{{ t('当前正文有未保存的修改，来源和金额取自已保存版本') }}</p>
        <table>
          <thead><tr><th>{{ t('变更项') }}</th><th>{{ t('原版本') }}</th><th>{{ t('当前内容') }}</th></tr></thead>
          <tbody><tr v-for="row in differences" :key="row.path">
            <td>{{ row.path }}</td><td>{{ row.before }}</td><td>{{ row.after }}</td>
          </tr></tbody>
        </table>
        <p v-if="!differences.length">{{ t('内容相同') }}</p>
      </template>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import QuoteIssuePanel from './QuoteIssuePanel.vue'
import QuoteAcceptancePanel from './QuoteAcceptancePanel.vue'
import QuoteVersionDocument from './QuoteVersionDocument.vue'
import { useI18n } from 'vue-i18n'
import { useFormalQuote, quoteDiff, type LegacyQuote, type QuoteReceipt } from './formalQuote'
import type { Sources } from './formalQuoteContract'

const props = defineProps<{ legacy: LegacyQuote }>()
const { t } = useI18n()
const { root, draft, head, previous, selected, pending, busy, locked, message, decisionId, engineering,
  reset, load, select, send, write, candidates, lookup, choose, summary, readSummary } = useFormalQuote(() => props.legacy)
const version = ref(1)
const fileSource = computed(() => summary.value ?? head.value)
function openOffer(id: string, offerKey: string) {
  reset(id)
  void load(undefined, offerKey)
}
function taxLabel(source: Sources) {
  return t(source.taxKind === 'EXEMPT' ? '免税' : '单一税率外税') + ' · ' + t('税率') + ' ' + source.taxRate + '%'
}
const editable = computed(() => !head.value || ['DRAFT', 'REJECTED', 'WITHDRAWN'].includes(head.value.phase))
const dirty = computed(() => JSON.stringify(draft.value) !== JSON.stringify(head.value?.body))
function snapshot(value: QuoteReceipt, body = value.body) {
  const { sources, totals, disclosures, conditions, legacy, legacyFields, decision, decisionId, submissionId,
    applicationId, copiedFrom, copiedVersion } = value
  return { body, sources, totals, disclosures, conditions, legacy, legacyFields, decision, decisionId, submissionId,
    applicationId, copiedFrom, copiedVersion }
}
const differences = computed(() => previous.value && head.value
  ? quoteDiff(snapshot(previous.value), snapshot(head.value, draft.value)) : [])
const phases: Record<string, string> = {
  DRAFT: '草稿', REVIEW: '评审中', DECIDED: '已有决定，待业务应用', WITHDRAW_PENDING: '撤回待确认',
  APPROVED: '批准待封存', REJECTED: '已驳回', WITHDRAWN: '已撤回', SEALED: '已封存',
}
function input(event: Event) { return (event.target as HTMLInputElement).value }
function add() {
  const lineId = crypto.randomUUID()
  draft.value.lines.push({ lineId, displaySequence: draft.value.lines.length + 1, itemName1: '',
    quantity: null, unit: null, unitPrice: null, printTotal: true })
  draft.value.engineeringLineId ??= lineId
}
function remove(lineId: string) {
  draft.value.lines = draft.value.lines.filter(line => line.lineId !== lineId)
    .map((line, index) => ({ ...line, displaySequence: index + 1 }))
  if (draft.value.engineeringLineId === lineId) draft.value.engineeringLineId = null
}
</script>

<style scoped>
.formal { display: grid; gap: 14px; padding: 14px 0; overflow-wrap: anywhere; }
.tools, .line { display: flex; align-items: end; flex-wrap: wrap; gap: 10px; }
.grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(160px, 1fr)); gap: 10px; }
.formal label { display: grid; gap: 4px; font-size: 13px; }
.formal input:not([type=checkbox], [type=radio]), .formal select, .formal button {
  border: 1px solid var(--el-border-color); border-radius: 5px; color: inherit; background: var(--el-bg-color);
  min-height: 34px; padding: 5px 10px; min-width: 0;
}
.formal button:not(:disabled) { cursor: pointer; color: var(--el-color-primary); }
.formal button:disabled { opacity: .55; }
.formal fieldset { min-width: 0; border: 1px solid var(--el-border-color); border-radius: 6px; padding: 12px; }
.line { padding: 12px 0; border-bottom: 1px solid var(--el-border-color-lighter); margin-bottom: 10px; }
.line input { max-width: 145px; }
.formal table { border-collapse: collapse; text-align: left; table-layout: fixed; width: 100%; }
.formal td, .formal th { padding: 7px; border-bottom: 1px solid var(--el-border-color); }
.demo, [role=status] { color: var(--el-color-warning-dark-2); }
</style>
