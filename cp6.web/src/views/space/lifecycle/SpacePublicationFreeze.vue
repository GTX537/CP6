<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { issueLabels, messages } from './publicationMessages'
import { usePublicationFreeze, type Scope } from './usePublicationFreeze'
import SpacePublicationDelivery from './SpacePublicationDelivery.vue'

const props = defineProps<Scope>()
const { t, te } = useI18n({ useScope: 'local', messages, fallbackLocale: 'zh-CN' })
const { canRead, canReserve, canWrite, eligible, draft, decision, versions, preview, context, identity, pending,
  result, original, originalRef, busy, message, storageError, load, reset, reserve, readReservation, seal, lookup, readOriginal } = usePublicationFreeze(props)
const targetFields = ['warehouseId', 'targetId', 'version', 'digest', 'precheckId', 'cutDigest'] as const
const decisionFields = ['decisionId', 'decisionVersion', 'decisionDigest'] as const
const issue = (code: string) => t(Object.hasOwn(issueLabels, code) ? issueLabels[code]! : 'other')
const label = (code: string) => t(te(code) ? code : 'review')
const missing = computed(() => preview.value?.issues.some(i => i.code === 'SOURCE_BINDING_MISSING'))
const globalIssues = computed(() => [...new Set(preview.value?.issues.map(i => issue(i.code)))])
</script>

<template>
  <section v-if="canRead" data-freeze class="freeze" :aria-busy="!!busy">
    <h3>{{ t('title') }}</h3>
    <p>{{ t('intro') }}</p>
    <div v-if="pending" class="notice">
      <strong>{{ t('pending') }}</strong> · {{ pending.operationKey }}
      <p>{{ t('versionId') }} · {{ pending.body.versionId }}</p>
      <button type="button" data-lookup :disabled="!!busy" @click="lookup">{{ t('lookup') }}</button>
    </div>
    <div role="status">
      <p v-if="storageError" class="warning">{{ t('storage') }}</p>
      <p v-if="message" class="warning">{{ t(message) }}</p>
    </div>
    <div v-if="result || identity" class="receipt">
      <template v-if="result">
        <strong>{{ t('sealed') }}</strong>
        <p>{{ t('effect') }}</p>
        <div>{{ t('versionId') }} · {{ result.versionId }}</div>
        <div>{{ t('binding') }} · {{ result.bindingId }}</div>
      </template>
      <div>{{ t('publication') }} · {{ result?.publicationRef ?? identity?.publicationRef }}</div>
      <span v-if="identity?.abandoned">{{ t('abandoned') }}</span>
      <button v-else-if="!pending" type="button" data-original :disabled="!!busy || !originalRef" @click="readOriginal">{{ t('original') }}</button>
      <template v-if="original">
        <p v-if="original.currentEffect === 'SUPERSEDED'">{{ t('superseded') }}</p>
        <div>{{ t('manifest') }} · {{ original.result.manifestDigest }}</div>
        <div>{{ t('members') }} · {{ original.result.memberManifestDigest }}</div>
        <p v-for="target in original.targets" :key="target.targetId">
          <a :href="'data:application/json;base64,' + target.raw" :download="target.targetId + '.json'">{{ t('file') }}</a>
          · {{ target.targetId }} · SHA-256 {{ target.rawSha }}
        </p>
      </template>
    </div>
    <SpacePublicationDelivery :site-id="siteId" :model-id="model?.id" :original="original"
      @restricted="reset(); message = 'restricted'" />
    <p v-if="!siteId && !pending && !result">{{ t('site') }}</p>
    <details v-if="siteId">
      <summary>{{ t('preview') }}</summary>
      <p>{{ t('refs') }}</p>
      <div class="fields">
        <label>{{ t('select') }}
          <select v-model="draft.versionId" name="versionId">
            <option value="">{{ t('select') }}</option>
            <option v-for="v in versions" :key="v.id" :value="v.id">{{ v.versionNo }} · {{ v.name }} · {{ label(v.status!) }} · {{ label(v.purpose || '') }}</option>
          </select>
        </label>
        <label>{{ t('manifestKind') }}
          <select v-model="draft.manifestKind" name="manifestKind">
            <option value="FULL_SNAPSHOT">{{ t('full') }}</option>
            <option value="DELTA">{{ t('delta') }}</option>
          </select>
        </label>
        <label v-for="name in targetFields" :key="name">{{ t(name) }}
          <input v-model="draft[name]" :name="name" autocomplete="off" spellcheck="false">
        </label>
      </div>
      <div class="actions">
        <label><input v-model="draft.blockingOnly" type="checkbox" name="blockingOnly"> {{ t('blockingOnly') }}</label>
        <button type="button" data-preview class="primary" :disabled="!!busy || !!pending || !draft.versionId" @click="load()">{{ t('preview') }}</button>
        <button type="button" data-reservation :disabled="!!busy || !!pending || !draft.versionId" @click="readReservation">{{ t('reservation') }}</button>
        <button type="button" data-reset @click="reset">{{ t('reset') }}</button>
      </div>
      <template v-if="preview">
        <dl>
          <div><dt>{{ t('total') }}</dt><dd>{{ preview.totalItems }}</dd></div>
          <div><dt>{{ t('issues') }}</dt><dd>{{ preview.totalIssues }}</dd></div>
          <div><dt>{{ t('blocked') }}</dt><dd :class="{ warning: preview.blockingCount }">{{ preview.blockingCount }}</dd></div>
          <div><dt>{{ t('bound') }}</dt><dd>{{ preview.boundLocations ?? '—' }} / {{ preview.targetMembers ?? '—' }}</dd></div>
          <div><dt>{{ t('operations') }}</dt><dd>{{ preview.manifestOperations ?? '—' }}</dd></div>
          <div><dt>{{ t('target') }}</dt><dd>{{ t(preview.targetState === 'CURRENT' ? 'CURRENT' : preview.targetState === 'STALE' ? 'outdated' : 'UNKNOWN') }}</dd></div>
        </dl>
        <ul v-if="globalIssues.length"><li v-for="item in globalIssues" :key="item">{{ item }}</li></ul>
        <p v-if="missing" class="warning">{{ t('imported') }}</p>
        <div class="scroll">
          <table>
            <thead><tr><th v-for="name in ['object','change','action','legacy','revision','source','problem']" :key="name">{{ t(name) }}</th></tr></thead>
            <tbody>
              <tr v-for="row in preview.items" :key="row.sequenceNo">
                <td>{{ label(row.objectType) }}<small>{{ row.logicalId }}</small></td>
                <td>{{ row.beforeCode || '—' }} → {{ row.afterCode || '—' }}</td>
                <td>{{ label(row.action) }}</td>
                <td>{{ row.legacyPublishVersion ?? '—' }}</td>
                <td>{{ row.sourceLocationVersion ?? '—' }}<small v-if="row.versionsDiffer">{{ t('different') }}</small></td>
                <td>{{ row.objectType === 'Location' ? t(row.sourceState === 'CURRENT' ? 'CURRENT' : row.sourceState === 'STALE' ? 'STALE' : 'UNKNOWN') : '—' }}</td>
                <td :class="{ warning: row.blocking }">{{ row.problems.map(issue).join(' · ') || (row.blocking ? t('review') : '—') }}</td>
              </tr>
            </tbody>
          </table>
        </div>
        <div class="actions">
          <span>{{ preview.items.length }} / {{ preview.filteredItems }}</span>
          <button v-if="preview.nextCursor" type="button" data-more :disabled="!!busy || !!pending" @click="load(true)">{{ t('more') }}</button>
          <button v-if="canReserve && preview.productionEligible && !context" type="button" data-reserve :disabled="!!busy || !!pending" @click="reserve">{{ t('reserve') }}</button>
        </div>
      </template>
      <template v-if="canWrite && context?.approvalBinding">
        <p v-if="!result && !pending">{{ t('required') }}</p>
        <div class="fields">
          <label v-for="name in decisionFields" :key="name">{{ t(name) }}
            <input v-model="decision[name]" :name="name" autocomplete="off" spellcheck="false">
          </label>
          <label>{{ t('reason') }}<input v-model="decision.reason" name="reason" maxlength="1000" autocomplete="off"></label>
        </div>
        <button v-if="eligible" type="button" data-seal class="primary" :disabled="!!busy" @click="seal">{{ t('seal') }}</button>
      </template>
    </details>
  </section>
</template>

<style scoped>
.freeze { min-width:0; margin:16px 0; padding:20px; border:1px solid var(--cp-line); border-radius:14px; background:var(--cp-surface, white); overflow-wrap:anywhere; line-height:1.55; }
h3, dd { margin:0; }
summary, a { cursor:pointer; color:var(--cp-brand-deep); font-weight:700; }
.fields { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(100%,260px),1fr)); gap:12px; }
.fields label { display:grid; gap:4px; min-width:0; font-size:13px; }
.fields input, select, button { min-width:0; border:1px solid var(--cp-line); border-radius:7px; padding:8px 10px; font:inherit; background:white; color:inherit; }
button { cursor:pointer; margin:8px 0; }
button:disabled { opacity:.55; cursor:default; }
.primary { background:var(--cp-brand-deep); color:white; }
.actions, dl { display:flex; align-items:center; gap:8px 16px; flex-wrap:wrap; }
.notice, .receipt, dl { margin:12px 0; padding:14px; background:var(--cp-brand-bg); border-radius:10px; }
dd { font-weight:700; font-size:18px; }
.warning, .notice { color:var(--el-color-danger-dark-2,#a63223); }
.scroll { max-height:400px; overflow:auto; }
table { width:100%; border-collapse:collapse; font-size:13px; }
td, th { text-align:left; min-width:90px; border-bottom:1px solid var(--cp-line); padding:8px; }
th { position:sticky; top:0; background:var(--cp-brand-bg); }
small { display:block; min-width:140px; }
</style>
