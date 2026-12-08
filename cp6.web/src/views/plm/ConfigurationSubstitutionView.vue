<template>
  <section class="substitution" aria-label="配置替代规则" :aria-busy="busy">
    <header>
      <h2>配置替代规则</h2>
      <p>配置原版 {{ configuration.version }} · {{ configuration.id }}</p>
    </header>
    <nav aria-label="替代规则操作">
      <button type="button" :aria-pressed="mode === 'PUBLICATION'" @click="switchMode('PUBLICATION')">替代目录</button>
      <button type="button" :aria-pressed="mode === 'RESOLUTION'" @click="switchMode('RESOLUTION')">活动解析</button>
    </nav>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="notice" role="status">{{ notice }}</p>
    <div v-if="editor.state.pending" class="controls">
      <p>原操作 {{ editor.state.pending.operationId }}</p>
      <button type="button" :disabled="busy" @click="recover(false)">查询原操作</button>
      <button type="button" :disabled="busy" @click="recover(true)">结束未提交操作</button>
      <button v-if="editor.state.pending.replayable" type="button" :disabled="busy" @click="replay">按原键重试</button>
    </div>

    <div v-if="mode === 'PUBLICATION'">
      <form class="controls" @submit.prevent="readCatalogue(historyVersion || undefined)">
        <label>目录版本<input v-model="historyVersion" pattern="[1-9][0-9]*" placeholder="当前" /></label>
        <button :disabled="busy">读取目录</button>
      </form>
      <article v-if="catalogue">
        <h3>目录版本 {{ catalogue.reference.version }}</h3>
        <p>{{ catalogue.reason }}</p>
        <ul>
          <li v-for="rule in catalogue.rules" :key="rule.id">
            <strong>{{ rule.required.material.item.id }}</strong>
            <span> · 发生位置 {{ rule.required.occurrenceId }} · {{ rule.scope.activity }}</span>
            <button type="button" :disabled="busy || !!resolutionEditor.state.pending" @click="prepareResolution(rule)">解析此需求</button>
          </li>
        </ul>
        <details><summary>规则版本原件</summary><pre>{{ JSON.stringify(catalogue, null, 2) }}</pre></details>
        <button v-if="canApprove" type="button" :disabled="locked" @click="copyRules">载入规则到编辑区</button>
      </article>
      <form v-if="canApprove" @submit.prevent="submit">
        <fieldset :disabled="locked">
          <label>审批说明<input v-model="reason" required maxlength="2000" /></label>
          <label>完整替代规则集合
            <textarea :value="editor.state.draft" rows="12" spellcheck="false" required
              @input="replaceDraft" />
          </label>
          <p class="hint">按 JSON 数组提交全部适用规则。首次批准时确认当前目录为空。后续批准须载入当前目录版本。</p>
          <label v-if="!catalogue" class="check"><input v-model="confirmNew" type="checkbox" />确认首次发布</label>
          <button :disabled="(!catalogue && !confirmNew) || !editor.state.draft">批准目录版本</button>
        </fieldset>
      </form>
    </div>

    <div v-else>
      <form @submit.prevent="submit">
        <fieldset :disabled="locked">
          <label>活动输入
            <textarea :value="editor.state.draft" rows="13" spellcheck="false" required @input="replaceDraft" />
          </label>
          <p class="hint">提供准确 BOM 及发生位置、场所、客户、选项、时间与需求数量。供给单位与数量逐项填写。</p>
          <button :disabled="!editor.state.draft">解析适用性</button>
        </fieldset>
      </form>
    </div>

    <article v-if="editor.state.result">
      <h3>{{ editor.state.result.kind === 'PUBLICATION' ? '目录发布结果' : '活动解析结果' }}</h3>
      <p>原操作 {{ editor.state.result.operationId }}</p>
      <p v-if="editor.state.result.catalogue">目录版本 {{ editor.state.result.catalogue.version }}</p>
      <template v-if="resolution">
        <p><strong>{{ resolution.status }}</strong> · {{ explain(resolution.reason) }}</p>
        <p v-if="resolution.selectedRuleId">选用规则 {{ resolution.selectedRuleId }}</p>
        <ul>
          <li v-for="candidate in resolution.candidates" :key="candidate.ruleId">
            <p>规则 {{ candidate.ruleId }} · {{ explain(candidate.reason) }}</p>
            <button v-if="canChoose && resolution.reason === 'CHOICE_REQUIRED' && candidate.reason === 'APPLICABLE' && resolution.catalogue"
              type="button" :disabled="locked" @click="choose(candidate.ruleId)">明确选用此规则</button>
            <table v-if="candidate.consumption.length">
              <thead><tr><th>供给身份</th><th>每需求单位</th><th>每单位损耗</th><th>总用量</th><th>原计量换算</th></tr></thead>
              <tbody><tr v-for="member in candidate.consumption" :key="member.material.item.id">
                <td>{{ member.material.item.id }} · v{{ member.material.item.version }}</td>
                <td>{{ member.perUnitNumerator }}/{{ member.perUnitDenominator }}</td>
                <td>{{ member.lossPerUnitNumerator }}/{{ member.lossPerUnitDenominator }}</td>
                <td>{{ member.quantity }}</td>
                <td>{{ member.targetQuantity }} · {{ member.targetUnit.id }}</td>
              </tr></tbody>
            </table>
          </li>
        </ul>
        <p>后续需核对工程放行、质量、商务和实际执行条件。</p>
        <details><summary>准确依赖原件</summary><pre>{{ JSON.stringify(resolution.dependencies, null, 2) }}</pre></details>
      </template>
    </article>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { substitutionApi, type SubstitutionCatalogue, type SubstitutionOperationKind, type SubstitutionQuery, type SubstitutionRule } from '@/api/plm/configurationSubstitution'
import type { EngineeringReference } from '@/api/plm/engineeringProducts'
import { configurationResponse } from '@/auth/configurationOperationRecovery'
import { createSubstitutionEditor, sameSubstitutionId, type SubstitutionIntent } from '@/stores/configurationSubstitution'

const props = defineProps<{ configuration: EngineeringReference; canApprove: boolean; canChoose: boolean }>()
const mode = ref<SubstitutionOperationKind>('PUBLICATION')
const publicationEditor = createSubstitutionEditor(props.configuration, 'PUBLICATION')
const resolutionEditor = createSubstitutionEditor(props.configuration, 'RESOLUTION')
const editor = computed(() => mode.value === 'PUBLICATION' ? publicationEditor : resolutionEditor)
const catalogue = ref<SubstitutionCatalogue | null>(null)
const historyVersion = ref('')
const reason = ref('')
const confirmNew = ref(false)
const busy = ref(false)
const error = ref('')
const notice = ref('')
const locked = computed(() => busy.value || !!editor.value.state.pending && !editor.value.state.pending.replayable)
const resolution = computed(() => editor.value.state.result?.resolution)
let epoch = 0
let resolvedRequest: SubstitutionQuery | null = null

const { t, te } = useI18n({
  useScope: 'local',
  messages: { 'zh-CN': {
    CFG_SUBSTITUTION_INPUT_INVALID: '请核对准确来源、完整成员、时点和用量。',
    CFG_SUBSTITUTION_HEAD_CHANGED: '当前目录版本已变化，请重新读取目录。',
    CFG_CONFIGURATION_CHANGED: '工程选项规则版本已变化。',
    CFG_COMPATIBILITY_UNPROVEN: '缺少覆盖该活动和范围的专业兼容依据。',
    CFG_MANDATORY_WINDOW_CONFLICT: '强制规则的有效窗口重叠，请核对规则范围。',
    ORIGINAL_OPERATION_INPUT_CONFLICT: '该原操作键对应另一份输入，请查询原操作。',
    ORIGINAL_OPERATION_CLOSED: '原操作已结束，可以重新填写。',
    OPERATIONS_OUTCOME_UNKNOWN: '提交结果尚无法确认，请查询原操作。',
    TECHNICAL_RETRY: '本次事务已回滚，可以按原键重试。',
    RESOURCE_NOT_FOUND: '无法读取该对象或原操作，请核对选择和当前权限。',
    CFG_SUBSTITUTION_RECEIPT_INVALID: '回执字段与原操作不一致，恢复记录已保留。',
    CFG_SUBSTITUTION_RECOVERY_PENDING: '请先查询原操作，或按确认可重试的原键重试。',
    CHOICE_REQUIRED: '多个供给组合完整且适用，请明确选择规则。',
    APPLICABLE: '适用', EXPLICIT_CHOICE: '采用明确选择的规则', UNIQUE_RULE: '当前范围内有唯一适用规则',
    MANDATORY_RULE: '采用有效的强制规则', MANDATORY_RULE_CONFLICT: '多条强制规则冲突',
    APPLICABILITY_UNPROVEN: '存在尚待核对的规则、供给组合或计量依据',
    CURRENT_SOURCE_UNPROVEN: '当前来源或配置资格尚未获证',
    CATALOGUE_COVERAGE_UNPROVEN: '当前配置规则缺少完整替代目录',
    REQUIRED_OCCURRENCE_MISMATCH: '需求身份、发生位置或场所不符合原 BOM',
    NO_APPLICABLE_RULE: '当前范围内没有可用的完整替代组合',
    COMBINATION_INCOMPLETE: '组合成员或供给数量不足',
    MANDATORY_RULE_UNAVAILABLE: '强制规则当前无法满足',
    PROHIBITED: '范围内明文禁止', CHOICE_STALE: '选择引用的目录版本已变化',
    CHOICE_NOT_APPLICABLE: '选择不在当前适用集合内', QUANTITY_UNPROVEN: '用量缺少可精确表示的依据',
    UNPROVEN: '适用依据尚未获证', FALLBACK: '操作未完成，请核对输入及当前权限。'
  }, en: {
    CFG_SUBSTITUTION_HEAD_CHANGED: 'The catalogue has changed. Read its current version again.',
    OPERATIONS_OUTCOME_UNKNOWN: 'The outcome is unknown. Look up the original operation.',
    TECHNICAL_RETRY: 'The transaction rolled back. Retry the original operation.',
    CHOICE_REQUIRED: 'Choose one applicable rule.', FALLBACK: 'Check the input and current permissions.'
  }, ja: {
    CFG_SUBSTITUTION_HEAD_CHANGED: 'カタログが更新されました。現在の版を読み直してください。',
    OPERATIONS_OUTCOME_UNKNOWN: '結果を確認できません。元の操作を照会してください。',
    TECHNICAL_RETRY: '処理はロールバックされました。元の操作を再試行できます。',
    CHOICE_REQUIRED: '適用可能な規則を選択してください。', FALLBACK: '入力と現在の権限を確認してください。'
  } }
})
function explain(code: string) {
  if (te(code)) return t(code)
  return te(code, 'zh-CN') ? t(code, {}, { locale: 'zh-CN' }) : t('FALLBACK')
}

function switchMode(next: SubstitutionOperationKind) {
  if (mode.value === next) return
  epoch++
  mode.value = next
  busy.value = false
  error.value = ''
  notice.value = ''
}
function setDraft(value: string) {
  if (!editor.value.replaceDraft(value)) return
  error.value = ''
  notice.value = ''
  if (mode.value === 'RESOLUTION') resolvedRequest = null
}
function replaceDraft(event: Event) {
  setDraft((event.target as HTMLTextAreaElement).value)
}
function copyRules() {
  if (!catalogue.value) return
  setDraft(JSON.stringify(catalogue.value.rules, null, 2))
}
function prepareResolution(rule: SubstitutionRule) {
  switchMode('RESOLUTION')
  setDraft(JSON.stringify({
    required: rule.required, site: rule.scope.site, customer: rule.scope.customer, options: rule.scope.options,
    activity: rule.scope.activity, at: '', requiredQuantity: '',
    available: rule.provided.map(material => ({ material, quantity: '' }))
  }, null, 2))
}
function failureCode(failure: unknown) {
  const visible = failure as { response?: { data?: { message?: string } }; message?: string }
  return visible.response?.data?.message ?? visible.message ?? ''
}
function failureStatus(failure: unknown) { return (failure as { response?: { status?: number } }).response?.status }

async function run(action: (check: () => void) => Promise<void>) {
  if (busy.value) return
  const current = ++epoch
  const checkEditor = editor.value.request()
  const check = () => {
    checkEditor()
    if (current !== epoch) throw new Error('CFG_SUBSTITUTION_OBSOLETE_RESPONSE')
  }
  error.value = ''
  notice.value = ''
  busy.value = true
  try { await action(check) }
  catch (failure) {
    try { check(); error.value = explain(failureCode(failure)) } catch { /* 忽略先前请求的结果。 */ }
  } finally { if (current === epoch) busy.value = false }
}
async function readCatalogue(version?: string) {
  await run(async check => {
    catalogue.value = null
    const result = configurationResponse(await substitutionApi.read(props.configuration.id, version))
    check()
    if (!sameSubstitutionId(result.reference.id, props.configuration.id) || version && result.reference.version !== version)
      throw new Error('CFG_SUBSTITUTION_RECEIPT_INVALID')
    catalogue.value = result
    if (version) confirmNew.value = false
  })
}
async function send(intent: SubstitutionIntent, check: () => void) {
  const active = editor.value
  let response
  try {
    response = configurationResponse(await substitutionApi.submit(intent.kind, intent.body))
  } catch (failure) {
    check()
    const status = failureStatus(failure)
    const code = failureCode(failure)
    if (code === 'TECHNICAL_RETRY') active.rollbackConfirmed(intent, true)
    else if (status !== undefined && status >= 400 && status < 500 && code !== 'ORIGINAL_OPERATION_INPUT_CONFLICT')
      active.rollbackConfirmed(intent, false)
    throw failure
  }
  check()
  active.accept(intent, response)
  if (intent.kind === 'RESOLUTION') resolvedRequest = JSON.parse(intent.body) as SubstitutionQuery
  else { catalogue.value = null; confirmNew.value = false }
}
async function submit() {
  await run(async check => {
    const draft = JSON.parse(editor.value.state.draft)
    if (mode.value === 'PUBLICATION') {
      if (!props.canApprove || !Array.isArray(draft) || !reason.value.trim() || (!catalogue.value && !confirmNew.value))
        throw new Error('CFG_SUBSTITUTION_INPUT_INVALID')
      await send(editor.value.begin({ rules: draft, reason: reason.value, expectedTag: catalogue.value?.tag ?? 'ABSENT' }), check)
    } else {
      if (!draft || typeof draft !== 'object' || Array.isArray(draft)) throw new Error('CFG_SUBSTITUTION_INPUT_INVALID')
      await send(editor.value.begin(draft), check)
    }
  })
}
async function choose(ruleId: string) {
  const original = resolvedRequest
  const version = resolution.value?.catalogue
  if (!props.canChoose || !original || !version) return
  await run(async check => {
    await send(editor.value.begin({ ...original, choice: { catalogue: version, ruleId } }), check)
  })
}
async function replay() {
  const intent = editor.value.state.pending
  if (!intent?.replayable) return
  await run(check => send(intent, check))
}
async function recover(close: boolean) {
  const pending = editor.value.state.pending
  if (!pending) return
  await run(async check => {
    const result = configurationResponse(close ? await substitutionApi.close(pending.configuration, pending.operationId)
      : await substitutionApi.recover(pending.configuration.id, pending.operationId))
    check()
    if (!sameSubstitutionId(pending.operationId, result.operationId))
      throw new Error('CFG_SUBSTITUTION_RECEIPT_INVALID')
    if (result.state === 'CLOSED') {
      editor.value.acceptClosed(pending, result)
      notice.value = '原操作已结束，可以提交新的操作。'
      return
    }
    if (result.state !== 'COMMITTED') throw new Error('CFG_SUBSTITUTION_RECEIPT_INVALID')
    editor.value.accept(pending, result.result)
    if (pending.kind === 'RESOLUTION') resolvedRequest = JSON.parse(pending.body) as SubstitutionQuery
    notice.value = '已读回原操作结果。'
  })
}
watch(reason, () => {
  if (mode.value === 'PUBLICATION' && publicationEditor.state.pending?.replayable) setDraft(publicationEditor.state.draft)
})
onBeforeUnmount(() => { epoch++; publicationEditor.dispose(); resolutionEditor.dispose() })
</script>

<style scoped>
.substitution { border: 1px solid var(--el-border-color, #d4dce2); border-radius: .5rem; padding: 1rem; display: grid; gap: .9rem; }
header h2, article h3 { margin: 0; }
header p, .hint { color: var(--el-text-color-secondary, #52616b); margin: .35rem 0; }
nav, .controls { display: flex; flex-wrap: wrap; gap: .6rem; align-items: end; }
fieldset { display: grid; gap: .7rem; padding: .8rem 0; border: 0; }
label { display: grid; gap: .3rem; }
.check { display: flex; align-items: center; }
input, textarea, button { font: inherit; }
textarea, pre { font-family: ui-monospace, monospace; box-sizing: border-box; max-width: 100%; }
textarea { width: 100%; padding: .5rem; resize: vertical; }
pre { overflow: auto; max-height: 24rem; background: var(--el-fill-color-light, #f2f5f7); padding: .8rem; }
button { width: fit-content; }
table { width: 100%; border-collapse: collapse; }
th, td { border-bottom: 1px solid var(--el-border-color, #d4dce2); text-align: left; padding: .4rem; overflow-wrap: anywhere; }
</style>
