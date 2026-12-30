<script setup lang="ts">
import { computed, watch } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { deliveryReason, usePublicationDelivery, type DeliveryScope } from './usePublicationDelivery'
import { messages } from './deliveryMessages'

const props = defineProps<DeliveryScope>()
const emit = defineEmits<{ restricted: [message: 'signIn' | 'restricted'] }>()
const { t, te } = useI18n({ useScope: 'local', messages, fallbackLocale: 'zh-CN' })
const { read, write, basis, progress, current, pending, history, busy, warning, storageError, restricted,
  visible, forCurrent, hasPending, missing, allowed, draft, manual, canRegister, canResume, reload, send, end,
  manualLookup, registerOriginal } = usePublicationDelivery(props)
const confirmEnd = () => window.confirm(t('endConfirm'))
const wms = computed(() => current.value?.wmsResult)
watch([busy, restricted], () => {
  if (!busy.value && restricted.value && props.original) emit('restricted', warning.value === 'signIn' ? 'signIn' : 'restricted')
})
const label = (name?: string | null) => t(name && te(name, 'zh-CN') ? name : 'UNKNOWN')
const advice = computed(() => {
  if (current.value?.wmsAdoption === 'PARTIAL_LEGACY') return 'partial'
  if (wms.value?.state === 'APPLIED') return 'applied'
  if (wms.value?.state === 'SEALED_NO_EFFECT') return 'closed'
  if (wms.value?.precheckStatus === 'STALE') return 'predecessor'
  return ({ HOLD_OWNER_GATE: 'wait', QUEUED: 'queue', PAUSED: 'paused', STOPPED: 'stopped',
    UNKNOWN: 'verifyWarehouse', RECEIVED: 'received' } as Record<string, string>)[current.value?.transportState ?? ''] ?? 'verify'
})
</script>

<template>
  <section v-if="read && (basis || storageError || pending.length)" data-delivery class="delivery" :aria-busy="busy">
    <header>
      <h4>{{ t('title') }}</h4>
      <button type="button" data-delivery-refresh :disabled="busy" @click="reload()">{{ t('refresh') }}</button>
    </header>
    <div aria-live="polite">
      <p v-if="storageError" class="warning">{{ t('storage') }}</p>
      <p v-if="warning" class="warning">{{ t(warning) }}</p>
      <p v-if="busy">{{ t('loading') }}</p>
    </div>
    <div v-for="p in pending" :key="p.operationKind + p.operationKey" class="notice">
      <strong>{{ t(p.operationKind === 'SOURCE_DELIVER' ? 'registerKind' : 'resumeKind') }}</strong>
      <code v-if="visible && forCurrent(p)">{{ p.operationKey }}</code>
      <p v-if="visible && forCurrent(p)">{{ t(missing.includes(p) ? 'notFound' : p.status === 'ROLLED_BACK' ? 'undo' : 'lookupOnly') }}</p>
      <button type="button" data-delivery-lookup :disabled="busy" @click="reload(p)">{{ t('lookup') }}</button>
      <template v-if="visible && forCurrent(p) && (p.status === 'ROLLED_BACK' || missing.includes(p))">
        <button v-if="write && allowed(p)" type="button" data-delivery-retry :disabled="busy || storageError"
          @click="send(p.operationKind === 'SOURCE_DELIVERY_RESUME', p)">{{ t('retry') }}</button>
        <button v-if="p.status === 'ROLLED_BACK'" type="button" data-delivery-edit :disabled="busy || storageError" @click="end(p)">{{ t('edit') }}</button>
        <button v-else type="button" data-delivery-end :disabled="busy || storageError" @click="end(p, confirmEnd)">{{ t('end') }}</button>
      </template>
    </div>
    <template v-if="basis && visible">
      <dl>
        <div><dt>{{ t('site') }}</dt><dd>{{ basis.siteId }}</dd></div>
        <div><dt>{{ t('model') }}</dt><dd>{{ basis.modelId }}</dd></div>
        <div><dt>{{ t('design') }}</dt><dd>{{ basis.versionId }}</dd></div>
        <div><dt>{{ t('publication') }}</dt><dd>{{ basis.publicationId }}</dd></div>
        <div><dt>{{ t('target') }}</dt><dd>{{ basis.targetId }}</dd></div>
        <div><dt>{{ t('title') }}</dt><dd>{{ basis.deliveryId }}</dd></div>
        <div><dt>{{ t('digest') }}</dt><dd>{{ basis.rawSha }}</dd></div>
        <div><dt>{{ t('sourceDigest') }}</dt><dd>{{ basis.publicationDigest }}</dd></div>
      </dl>
      <div v-for="r in history" :key="r.operationKind" data-delivery-original class="notice">
        <strong>{{ t('original') }} · {{ t(r.operationKind === 'SOURCE_DELIVER' ? 'registerKind' : 'resumeKind') }}</strong>
        <code>{{ r.operationKey }}</code>
        <p>{{ label(r.transportState) }} · {{ label(r.wmsAdoption) }} · {{ t('attempt') }} {{ r.attemptId }} · {{ t('revision') }} {{ r.attemptRevision }}</p>
        <p v-if="r.errorCode">{{ t(deliveryReason(r.errorCode)) }}</p>
      </div>
      <template v-if="progress">
        <header><strong>{{ t('current') }}</strong><small>{{ t('checked') }} · {{ new Date(progress.checkedAt).toLocaleString('zh-CN') }}</small></header>
        <p v-if="!current && !hasPending">{{ t('empty') }}</p>
        <template v-if="current">
          <p>{{ t('attempt') }} {{ current.attemptId }} · {{ t('revision') }} {{ current.attemptRevision }}</p>
          <p>{{ t('number') }} {{ current.operationKey }}
            <button type="button" :disabled="busy" data-delivery-decision @click="registerOriginal">{{ t('lookup') }}</button>
          </p>
          <p v-if="current.errorCode" class="warning">{{ t(current.wmsResult ? 'missing' : deliveryReason(current.errorCode)) }}</p>
          <dl class="axes">
            <div><dt>{{ t('transport') }}</dt><dd>{{ label(current.transportState) }}</dd></div>
            <div><dt>{{ t('wms') }}</dt><dd>{{ label(current.wmsAdoption) }}</dd></div>
            <div><dt>{{ t('confirm') }}</dt><dd>{{ label(wms?.postCommit ?? 'NONE') }}</dd></div>
            <div><dt>{{ t('runtime') }}</dt><dd>{{ t(wms?.state === 'APPLIED' ? 'pendingRuntime' : 'UNPROVEN') }}</dd></div>
          </dl>
          <p>{{ t(advice) }}</p>
          <dl>
            <div><dt>{{ t('warehouseId') }}</dt><dd>{{ current.consumerLocator.warehouseId }}</dd></div>
            <div><dt>{{ t('consumer') }}</dt><dd>{{ current.consumerLocator.operationId }}</dd></div>
            <div><dt>{{ t('semantic') }}</dt><dd>{{ current.semanticDigest }}</dd></div>
            <template v-if="wms">
              <div><dt>{{ t('canonical') }}</dt><dd>{{ wms.plan.canonicalId }}</dd></div>
              <div><dt>{{ t('precheck') }}</dt><dd>{{ label(wms.precheckStatus) }}</dd></div>
              <div v-if="wms.receipt"><dt>{{ t('execution') }}</dt><dd>{{ wms.receipt.executionId }}</dd></div>
              <div v-if="wms.receipt"><dt>{{ t('writes') }}</dt><dd>{{ wms.receipt.writeSetDigest }}</dd></div>
              <div v-if="wms.receipt || wms.closure"><dt>{{ t('receipt') }}</dt><dd>{{ (wms.receipt?.reference ?? wms.closure)?.id }}</dd></div>
            </template>
          </dl>
          <template v-if="wms">
            <p v-if="wms.commandDisclosure">{{ t('personal') }}</p>
            <p v-if="wms.commandDisclosure === '非本人，不披露'">{{ t('hidden') }}</p>
            <details v-if="wms.check === 'PARTIAL_LEGACY' || wms.receipt">
              <summary>{{ t('evidence') }} · {{ wms.plan.members.length }}</summary>
              <p v-for="m in wms.plan.members" :key="m.sourceId">{{ t('member') }} {{ m.sourceId }} · {{ m.code }} · {{ m.change }}</p>
            </details>
            <template v-if="current.originalResultAvailable && (wms.next || wms.abandon)">
              <p>{{ t('next') }} · <span v-if="wms.next">{{ label(wms.next) }}</span> <span v-if="wms.abandon">{{ label(wms.abandon) }}</span></p>
              <RouterLink to="/wms/location">{{ t('warehouse') }}</RouterLink>
              <p>{{ t('hint') }}</p>
            </template>
          </template>
        </template>
      </template>
      <p v-if="!write">{{ t('readOnly') }}</p>
      <div v-if="canRegister && progress?.firstRegistration" class="notice">
        <strong>{{ t('firstRegistration') }}</strong>
        <dl>
          <div><dt>{{ t('context') }}</dt><dd>{{ progress.firstRegistration.contextRef }}</dd></div>
          <div><dt>{{ t('adapter') }}</dt><dd>{{ progress.firstRegistration.adapterRef }}</dd></div>
        </dl>
      </div>
      <form v-if="canRegister || canResume" @submit.prevent="send(!!canResume)">
        <label>{{ t('context') }}<input v-model="draft.contextRef" data-delivery-contextRef autocomplete="off" maxlength="160" required></label>
        <label v-if="canRegister">{{ t('adapter') }}<input v-model="draft.adapterRef" data-delivery-adapterRef autocomplete="off" maxlength="160" required></label>
        <label>{{ t('reason') }}<input v-model="draft.reason" data-delivery-reason autocomplete="off" maxlength="1000" required></label>
        <button v-if="canRegister" type="submit" data-delivery-register>{{ t('register') }}</button>
        <button v-if="canResume" type="submit" data-delivery-resume>{{ t('resume') }}</button>
      </form>
    </template>
    <details v-if="basis && visible">
      <summary>{{ t('manual') }}</summary>
      <form @submit.prevent="manualLookup">
        <select v-model="manual.resume" :disabled="busy" :aria-label="t('manual')">
          <option :value="false">{{ t('registerKind') }}</option><option :value="true">{{ t('resumeKind') }}</option>
        </select>
        <label>{{ t('number') }}<input v-model="manual.operationKey" :disabled="busy" maxlength="160" autocomplete="off" required></label>
        <button type="submit" :disabled="busy">{{ t('lookup') }}</button>
      </form>
    </details>
  </section>
</template>

<style scoped>
.delivery { border-block: 1px solid var(--el-border-color); padding-block: 16px; margin-block: 16px; overflow-wrap: anywhere; }
header, form { display: flex; align-items: center; flex-wrap: wrap; gap: 12px; margin-block: 12px; }
header { justify-content: space-between; }
h4, dd { margin: 0; }
dl { display: grid; gap: 12px; grid-template-columns: repeat(auto-fit, minmax(min(260px, 100%), 1fr)); }
dt, small { color: var(--el-text-color-secondary); font-size: 13px; }
dd, code { font-variant-numeric: tabular-nums; }
.axes { grid-template-columns: repeat(auto-fit, minmax(130px, 1fr)); padding: 12px; background: var(--el-fill-color-light); }
.axes dd { font-size: 16px; font-weight: 600; }
.notice { border-inline-start: 3px solid var(--el-color-primary); padding: 8px 12px; margin-block: 10px; }
.warning { color: var(--el-color-danger-dark-2); }
label { display: grid; flex: 1 1 165px; gap: 4px; min-width: 0; }
input, select, button { min-width: 0; padding: 7px 10px; border: 1px solid var(--el-border-color); border-radius: 4px; background: var(--el-bg-color); color: inherit; }
button, summary { cursor: pointer; }
button:disabled { cursor: wait; opacity: .6; }
button[type="submit"] { align-self: end; background: var(--el-color-primary); color: white; }
code { margin-inline-start: 8px; }
</style>
