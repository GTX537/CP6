<template>
  <div class="order-entry" :class="{ 'is-mobile': isMobile }">
    <!-- ヘッダー：操作種別 + WebOrderNo + ステップバー -->
    <el-card shadow="never" class="header-card">
      <div class="header-row">
        <div class="header-left">
          <el-tag :type="opTagType" :size="isMobile ? 'default' : 'large'" effect="dark">{{ opLabel }}</el-tag>
          <span v-if="store.order.webOrderNo" class="web-order-no">
            {{ t('Web受注NO') }}: {{ store.order.webOrderNo }}
          </span>
          <CpTag v-else-if="store.isNew" tone="info">{{ t('sales.status.autoNumber') }}</CpTag>
          <CpTag v-if="store.order.status === 9" tone="ok">{{ t('sales.status.transferred') }}</CpTag>
          <CpTag v-if="store.order.mcTransferFlg" tone="info">{{ t('mc連携') }}</CpTag>
          <el-button v-if="permissions.has('erp-order:query')" size="small" @click="showSalesDraft = !showSalesDraft">
            {{ draftText('title') }}
          </el-button>
        </div>
        <div class="header-right">
          <el-radio-group v-model="opModel" size="small" :disabled="hasNoOrder">
            <el-radio-button :value="OrderOperationType.New">{{ t('sales.op.register') }}</el-radio-button>
            <el-radio-button :value="OrderOperationType.Edit" :disabled="hasNoOrder">{{ t('sales.op.edit') }}</el-radio-button>
            <el-radio-button :value="OrderOperationType.Delete" :disabled="hasNoOrder">{{ t('sales.op.delete') }}</el-radio-button>
            <el-radio-button :value="OrderOperationType.View" :disabled="hasNoOrder">{{ t('sales.op.view') }}</el-radio-button>
          </el-radio-group>
        </div>
      </div>

      <!-- 桌面端：完整 steps；手机端：紧凑 simple 模式 -->
      <el-steps
        :active="store.currentStep - 1"
        finish-status="success"
        class="step-bar"
        :simple="isMobile"
      >
        <el-step :title="isMobile ? 'Step 1' : t('sales.section.basicInfo') + '・' + t('sales.section.orderDetail')" :description="isMobile ? '' : 'Step 1'" />
        <el-step :title="isMobile ? 'Step 2' : t('sales.section.basicInfo') + '・' + t('sales.section.composition') + '・' + t('sales.section.notes')" :description="isMobile ? '' : 'Step 2'" />
        <el-step :title="isMobile ? 'Step 3' : t('sales.section.process') + '・' + t('sales.section.material')" :description="isMobile ? '' : 'Step 3'" />
      </el-steps>
    </el-card>

    <SalesOrderDraftPanel
      v-if="showSalesDraft && permissions.has('erp-order:query')"
      :can-create="permissions.has('erp-order:add')"
      :can-edit="permissions.has('erp-order:edit')"
      :can-discard="permissions.has('erp-order:del')"
    />

    <!-- 検索：手配NO で既存受注読込 -->
    <el-card shadow="never" class="search-card" v-if="!store.isNew">
      <el-form inline>
        <el-form-item :label="t('Web受注NO')">
          <el-input v-model="searchNo" :placeholder="t('例: WO20260501000001')" clearable style="width: 240px" />
        </el-form-item>
        <el-form-item :label="t('sales.term.haibaiNo') + '1'">
          <el-input v-model="searchHaibaiNo1" clearable style="width: 200px" />
        </el-form-item>
        <el-form-item>
          <el-button type="primary" @click="onLoad" :loading="loading">{{ t('sales.btn.load') }}</el-button>
          <el-button @click="onNewClick">{{ t('sales.btn.new') }}</el-button>
        </el-form-item>
      </el-form>
    </el-card>

    <!-- ステップ内容 -->
    <div class="step-content">
      <Step1HeaderAndDetails v-if="store.currentStep === 1" />
      <Step2BasicInfo v-else-if="store.currentStep === 2" />
      <Step3ProcessInfo v-else />
    </div>

    <!-- 底部 -->
    <el-card shadow="never" class="footer-card">
      <div v-if="store.isNew && canSelectFx">
        <label>订单汇率选择 <input v-model.trim="fxSelection" :disabled="saving || (pendingFx && !pendingFx.retryConfirmed)" /></label>
      </div>
      <p v-if="fxNotice" role="alert">{{ fxNotice }}</p>
      <CreditBookingPanel :number="store.order.webOrderNo" :draft-revision="store.draftRevision" />
      <p v-if="creditPolicyNotice" role="status" class="credit-policy-notice">{{ creditPolicyNotice }}</p>
      <p v-if="creditExposureNotice" role="status" class="credit-exposure-notice">{{ creditExposureNotice }}</p>
      <div v-if="pendingFx" role="status">
        {{ pendingFx.retryConfirmed ? '服务已确认原订单未提交。' : '订单结果待确认。' }}原命令键 {{ pendingFx.command }}
        <button v-if="canRetryFx" :disabled="saving || loading" @click="onSave(pendingFx)">按原键重试</button>
        <button v-if="canReadFx && !pendingFx.retryConfirmed" :disabled="checkingFx || saving" @click="recoverFx">查询原结果</button>
      </div>
      <div class="btn-row">
        <el-button v-if="store.currentStep > 1" @click="onPrev">{{ t('sales.btn.prev') }}</el-button>
        <el-button v-if="store.currentStep < 3" type="primary" @click="onNext">{{ t('sales.btn.next') }}</el-button>
        <el-button v-if="canSave" :key="store.isNew ? 'create' : 'edit'" type="success" :loading="saving" :disabled="fxBlocksSave" @click="onSave()">{{ t('sales.btn.save') }}</el-button>
        <el-button v-if="store.isDelete" v-permission="'erp-order:del'" type="danger" :loading="saving" @click="onDelete">{{ t('sales.btn.delete') }}</el-button>
        <el-button @click="onReset">{{ t('sales.btn.clear') }}</el-button>
      </div>
    </el-card>
    <!-- 手机端底部安全占位（避免内容被 sticky footer 遮挡） -->
    <div v-if="isMobile" class="footer-spacer" />
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onBeforeUnmount, toRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import { useOrderStore } from '@/stores/order'
import { usePermissionStore } from '@/stores/permission'
import { OrderOperationType, type OrderDto } from '@/types/erp/order'
import { orderApi, type OrderFxCommand } from '@/api/erp/order'
import { fxBookKey, fxPublication, type OrderFxUseReceipt } from '@/api/fin/fxPublication'
import { readOrderCreditPolicy, type CreditLimitMode } from '@/api/fin/creditPolicy'
import { readOrderCreditExposure, type ExposureObservation } from '@/api/fin/creditExposure'
import { creditPolicyMessages } from './order/creditPolicyMessages'
import { creditExposureMessages } from './order/creditExposureMessages'
import { salesDraftMessages } from './order/salesDraftMessages'
import CreditBookingPanel from './order/CreditBookingPanel.vue'
import SalesOrderDraftPanel from './order/SalesOrderDraftPanel.vue'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { createRecoveryBackoff } from '@/auth/financeOperationRecovery'
import Step1HeaderAndDetails from './order/Step1HeaderAndDetails.vue'
import Step2BasicInfo from './order/Step2BasicInfo.vue'
import Step3ProcessInfo from './order/Step3ProcessInfo.vue'
import { useBreakpoint } from '@/composables/useBreakpoint'
import { AUTH_EVENT, ORDER_FX_RECOVERY_PREFIX, identityStamp, readCurrentOrderFxRecord, requireIdentity } from '@/auth/identity'
import CpTag from '@/components/base/CpTag.vue'

const { t } = useI18n()
const creditMessages = Object.fromEntries(Object.entries(creditPolicyMessages).map(([locale, messages]) => [
  locale, { ...messages, creditExposure: creditExposureMessages[locale as keyof typeof creditExposureMessages] },
]))
const { t: creditText } = useI18n({ useScope: 'local', messages: creditMessages })
const { t: draftText } = useI18n({ useScope: 'local', messages: salesDraftMessages, fallbackLocale: 'zh-CN' })
const showSalesDraft = ref(false)
const store = useOrderStore()
store.ensureCurrentIdentity()
const { isMobile } = useBreakpoint()

const searchNo = ref('')
const searchHaibaiNo1 = ref('')
const loading = ref(false)
const saving = ref(false)
const fxSelection = toRef(store, 'fxSelection'), checkingFx = ref(false)
const fxNoticeCode = ref('')
const fxBackoff = createRecoveryBackoff()
let generation = 0, pageIdentity = identityStamp()
function identityChanged() {
  if (pageIdentity === identityStamp()) return
  sessionStorage.removeItem(fxStorageKey(pageIdentity))
  pageIdentity = identityStamp(); generation++
  fxBackoff.stop(); fxSelection.value = ''; pendingFx.value = readPendingFx(); checkingFx.value = false
  fxNoticeCode.value = ''
  store.reset(); searchNo.value = ''; searchHaibaiNo1.value = ''; loading.value = false
}
window.addEventListener(AUTH_EVENT, identityChanged)
window.addEventListener('storage', identityChanged)
onBeforeUnmount(() => {
  generation++
  fxBackoff.stop()
  window.removeEventListener(AUTH_EVENT, identityChanged)
  window.removeEventListener('storage', identityChanged)
  window.removeEventListener(fxRecoveryChanged, synchronizeFxRecovery)
})

const hasNoOrder = computed(() => !store.order.webOrderNo)
const permissions = usePermissionStore()
// Vue must own this conditional node: a directive that removes it cannot restore it when New changes to Edit.
const canSave = computed(() => store.canEdit && (!permissions.loaded || permissions.has(store.isNew ? 'erp-order:add' : 'erp-order:edit')))
const fxReadable = computed(() => permissions.loaded && permissions.has('erp-fx-rate:read') && permissions.has('erp-fx-rate:source-read'))
const canSelectFx = computed(() => fxReadable.value && permissions.has('erp-fx-rate:resolve') && permissions.has('erp-order:add'))
const canReadFx = computed(() => fxReadable.value && permissions.has('erp-fx-rate:history') && permissions.has('erp-order:query'))
const fxStorageKey = (stamp: string) => ORDER_FX_RECOVERY_PREFIX + stamp
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const fxRecoveryChanged = 'cp6-order-fx-recovery-changed'
type PendingOrderFx = OrderFxCommand & { body?: string; retryConfirmed?: true }
type FxRecoveryChange = { stamp: string; command: string; committed?: Pick<OrderDto, 'webOrderNo' | 'rowVersion'> }

function readPendingFx(): PendingOrderFx | undefined {
  const p = readCurrentOrderFxRecord(pageIdentity) as PendingOrderFx | undefined
  let pending: PendingOrderFx | undefined
  try {
    if (!p || typeof p.scope !== 'string' || ![p.context, p.selection, p.command, p.effect].every(v => typeof v === 'string' && uuid.test(v))) return
    const { context, selection, scope, command, effect } = p
    pending = { context, selection, scope, command, effect }
    const dto = typeof p.body === 'string' ? JSON.parse(p.body) as OrderDto | null : null
    if (dto && typeof dto.customerCd === 'string' && typeof dto.orderType === 'string' && Array.isArray(dto.details)) {
      pending.body = p.body
      if (p.retryConfirmed === true) pending.retryConfirmed = true
    }
  } catch { /* 正文缺失或损坏时仍可用有效的旧版定位器查询。 */ }
  return pending
}
const pendingFx = ref<PendingOrderFx | undefined>(readPendingFx())
function synchronizeFxRecovery(event: Event) {
  const change = (event as CustomEvent<FxRecoveryChange>).detail
  if (change?.stamp !== pageIdentity || pageIdentity !== identityStamp()) return
  const previous = pendingFx.value, stored = readPendingFx()
  if (stored) {
    if (stored.command === change.command && (stored.command !== previous?.command || stored.retryConfirmed !== previous?.retryConfirmed))
      pendingFx.value = stored
    return
  }
  if (!previous || previous.command !== change.command) return
  const sameDraft = matchesFxDraft(previous)
  fxBackoff.stop()
  pendingFx.value = undefined
  if (!sameDraft) return
  store.fxDraftCommand = undefined
  fxSelection.value = ''
  if (change.committed) {
    if (change.committed.webOrderNo) {
      store.order.webOrderNo = change.committed.webOrderNo
      store.order.rowVersion = change.committed.rowVersion
      store.setOperationType(OrderOperationType.View)
    } else store.reset()
  }
}
window.addEventListener(fxRecoveryChanged, synchronizeFxRecovery)

const selectedFx = computed(() => {
  let parsed: unknown
  try { parsed = JSON.parse(fxSelection.value) } catch { return }
  if (!Array.isArray(parsed) || parsed.length !== 3) return
  const [context, selection, scope] = parsed
  if (typeof context === 'string' && typeof selection === 'string' && typeof scope === 'string' &&
    uuid.test(context) && uuid.test(selection)) return { context, selection, scope }
})

const creditPolicy = ref<{ missing: CreditLimitMode; zero: CreditLimitMode } | 'unavailable'>()
const creditPolicyContext = computed(() =>
  store.isNew && canSelectFx.value && permissions.has('fin-cost:query') ? selectedFx.value?.context.toLowerCase() : undefined,
)
const creditMissingModes = new Set(['BLOCK', 'MANUAL_REVIEW', 'EXPLICIT_UNLIMITED'])
const creditZeroModes = new Set([...creditMissingModes, 'ZERO_LIMIT'])
watch(creditPolicyContext, async (context, _, onCleanup) => {
  creditPolicy.value = undefined
  if (!context) return
  const stamp = identityStamp()
  const request = new AbortController()
  onCleanup(() => request.abort())
  const current = () => !request.signal.aborted && stamp === identityStamp() && context === creditPolicyContext.value
  try {
    const response = await readOrderCreditPolicy(context, request.signal)
    if (!current()) return
    creditPolicy.value = response?.status === 'ACTIVE' && response.protectedAction === 'ORDER_CREATE'
      && response.modesVisible === true && Object.hasOwn(response, 'missingLimitMode') && Object.hasOwn(response, 'zeroLimitMode')
      && response.missingLimitMode && response.zeroLimitMode
      && creditMissingModes.has(response.missingLimitMode) && creditZeroModes.has(response.zeroLimitMode)
      ? { missing: response.missingLimitMode, zero: response.zeroLimitMode } : 'unavailable'
  } catch {
    if (current()) creditPolicy.value = 'unavailable'
  }
}, { immediate: true, flush: 'sync' })
const creditPolicyNotice = computed(() => {
  if (!creditPolicyContext.value || !creditPolicy.value) return ''
  if (creditPolicy.value === 'unavailable') return creditText('creditPolicyUnavailable')
  return creditText('creditPolicyModes', {
    missing: creditText(creditPolicy.value.missing),
    zero: creditText(creditPolicy.value.zero),
  })
})

const creditExposure = ref<ExposureObservation>()
const creditExposureInput = computed(() => {
  const context = creditPolicyContext.value
  const customer = store.order.customerCd?.trim()
  if (!context || !customer || !permissions.has('fin-cost:credit-exposure-read')) return
  try {
    const book: unknown = JSON.parse(selectedFx.value?.scope ?? '')
    if (Array.isArray(book) && book.length === 5 && typeof book[2] === 'string' && book[2]) {
      return { context, legal: book[2], customer }
    }
  } catch { /* 等待有效账套。 */ }
})
watch(creditExposureInput, async (input, _, onCleanup) => {
  creditExposure.value = undefined
  if (!input) return
  const stamp = identityStamp()
  const request = new AbortController()
  onCleanup(() => request.abort())
  const current = () => !request.signal.aborted && stamp === identityStamp() && input === creditExposureInput.value
  try {
    const result = await readOrderCreditExposure(input.context, input.legal, input.customer, request.signal)
    if (current()) creditExposure.value = result
  } catch {
    if (current()) creditExposure.value = 'UNKNOWN'
  }
}, { immediate: true, flush: 'sync' })
const creditExposureNotice = computed(() => {
  const value = creditExposure.value
  if (!value) return ''
  if (value === 'UNKNOWN' || value === 'REDACTED') {
    return creditText(value === 'UNKNOWN' ? 'creditExposure.unknown' : 'creditExposure.redacted')
  }
  return creditText('creditExposure.amounts', value)
})

function matchesFxDraft(p: PendingOrderFx) {
  const selected = selectedFx.value
  return store.isNew && store.fxDraftCommand === p.command && !!selected && p.context === selected.context && p.selection === selected.selection &&
    p.scope === selected.scope && p.body === JSON.stringify(store.buildDto())
}
const retryMatchesDraft = computed(() => !!pendingFx.value?.retryConfirmed && matchesFxDraft(pendingFx.value))
const canRetryFx = computed(() => canSave.value && canSelectFx.value && retryMatchesDraft.value)
const fxBlocksSave = computed(() => store.isNew && !!pendingFx.value && (!pendingFx.value.retryConfirmed || retryMatchesDraft.value))

function notifyFxRecovery(command: string, committed?: FxRecoveryChange['committed']) {
  // 同一窗口内的会话存储写入不会触发 storage 事件，重新挂载的订单页需要收到原请求的最终状态。
  window.dispatchEvent(new CustomEvent<FxRecoveryChange>(fxRecoveryChanged, { detail: { stamp: pageIdentity, command, committed } }))
}
function savePendingFx(p: PendingOrderFx) {
  requireIdentity(pageIdentity)
  sessionStorage.setItem(fxStorageKey(pageIdentity), JSON.stringify({ ...p, stamp: pageIdentity }))
  pendingFx.value = p
  notifyFxRecovery(p.command)
}
function clearFx(p: OrderFxCommand, committed?: FxRecoveryChange['committed']) {
  if (readPendingFx()?.command !== p.command) return false
  sessionStorage.removeItem(fxStorageKey(pageIdentity))
  notifyFxRecovery(p.command, committed)
  return true
}
async function recoverFx() {
  const p = pendingFx.value, stamp = pageIdentity, id = generation
  if (!p || p.retryConfirmed || !canReadFx.value || checkingFx.value) return
  checkingFx.value = true
  try {
    const options = await fxPublication.options()
    const book = options.choices.find(b => fxBookKey(b) === p.scope)
    if (id !== generation || stamp !== identityStamp() || !canReadFx.value || pendingFx.value?.command !== p.command || pendingFx.value.retryConfirmed ||
      !book || !['read', 'source-read', 'history'].every(action => options.actions.includes(action))) return
    const value = await fxPublication.read<OrderFxUseReceipt>(book.contextToken, '/order-uses/' + p.command)
    if (id !== generation || stamp !== identityStamp() || !canReadFx.value || pendingFx.value?.command !== p.command ||
      pendingFx.value.retryConfirmed || value.kind !== 'USED' || value.commandId !== p.command) return
    clearFx(p, { webOrderNo: value.receipt.result.businessKey })
    ElMessage.success('已查到原订单 ' + value.receipt.result.businessKey)
  } catch {
    // 原件缺失和不可读共用 404，仍需等待原件，不能据此重发。
    if (id === generation && stamp === identityStamp() && canReadFx.value && pendingFx.value?.command === p.command && !pendingFx.value.retryConfirmed)
      fxBackoff.schedule(() => void recoverFx())
  }
  finally { if (id === generation && stamp === identityStamp()) checkingFx.value = false }
}
watch([canSelectFx, pendingFx], ([allowed, p]) => {
  if (!allowed) { fxSelection.value = ''; return }
  if (!p?.body || !store.isNew || fxSelection.value) return
  if (store.fxDraftCommand === p.command) {
    if (JSON.stringify(store.buildDto()) !== p.body) return
  } else {
    const current = store.buildDto()
    if (!p.retryConfirmed || store.draftRevision !== 0 || store.fxDraftCommand || store.isDirty || current.customerCd || current.orderType || current.details.length) return
    store.loadFromDto(JSON.parse(p.body) as OrderDto)
    store.fxDraftCommand = p.command
  }
  fxSelection.value = JSON.stringify([p.context, p.selection, p.scope])
}, { immediate: true })
watch([canReadFx, pendingFx], ([canRead, pending], previous) => {
  if (!canRead || !pending || pending.retryConfirmed) { fxBackoff.stop(); return }
  if ((!previous?.[0] || previous[1]?.command !== pending.command) && !saving.value) void recoverFx()
}, { immediate: true })

const opModel = computed({
  get: () => store.operationType,
  set: v => store.setOperationType(v),
})

const opLabel = computed(() => {
  switch (store.operationType) {
    case OrderOperationType.New: return t('sales.op.register')
    case OrderOperationType.Edit: return t('sales.op.edit')
    case OrderOperationType.Delete: return t('sales.op.delete')
    case OrderOperationType.View: return t('sales.op.view')
    default: return ''
  }
})
const opTagType = computed<'primary' | 'warning' | 'danger' | 'info' | 'success'>(() => {
  switch (store.operationType) {
    case OrderOperationType.New: return 'primary'
    case OrderOperationType.Edit: return 'warning'
    case OrderOperationType.Delete: return 'danger'
    case OrderOperationType.View: return 'info'
    default: return 'info'
  }
})

async function onLoad() {
  if (!searchNo.value && !searchHaibaiNo1.value) {
    ElMessage.warning(t('Web受注NO または 手配NO1 を入力してください')); return
  }
  const id = ++generation, stamp = identityStamp()
  const number = searchNo.value, haibai = searchHaibaiNo1.value
  if (store.isDirty) {
    try { await ElMessageBox.confirm(t('sales.msg.unsavedChanges'), t('sales.msg.confirmTitle'), { type: 'warning' }) }
    catch { return }
    if (id !== generation || stamp !== identityStamp()) return
  }
  store.reset(); loading.value = true
  try {
    const res = number ? await orderApi.getByWebOrderNo(number) : await orderApi.lookupByHaibaiNo(haibai)
    requireIdentity(stamp)
    if (id !== generation) return
    if (res.code === 0 && res.data) {
      store.loadFromDto(res.data); store.setOperationType(OrderOperationType.Edit)
      ElMessage.success(t('sales.msg.loadSuccess'))
    }
  } catch { /* Previous protected data was cleared before reading. */ }
  finally { if (id === generation) loading.value = false }
}

function onNewClick() {
  generation++; loading.value = false
  fxSelection.value = ''
  fxNoticeCode.value = ''
  store.reset()
  store.setOperationType(OrderOperationType.New)
}

function onPrev() {
  if (store.currentStep > 1) store.setStep((store.currentStep - 1) as 1 | 2 | 3)
}

async function onNext() {
  // Step 1 → Step 2 / Step 2 → Step 3 共通：明細選択行が必要
  if (store.currentStep === 1) {
    if (store.order.details.length === 0) {
      ElMessage.warning(t('部材一覧に少なくとも 1 行追加してください'))
      return
    }
    if (store.currentDetailIndex < 0) {
      // 最初の行を選択
      store.currentDetailIndex = 0
    }
  }
  if (store.currentStep < 3) {
    store.setStep((store.currentStep + 1) as 1 | 2 | 3)
  }
}

function validateAll(): boolean {
  const o = store.order
  if (!o.customerCd?.trim()) { ElMessage.error(t('sales.err.E10022') + ': ' + t('sales.term.customerCd')); return false }
  if (!o.orderType?.trim()) { ElMessage.error(t('sales.err.E10022') + ': ' + t('sales.term.orderType')); return false }
  if (o.details.length === 0) { ElMessage.error(t('sales.err.E10009')); return false }
  for (const d of o.details) {
    if (!d.productCd?.trim()) { ElMessage.error(t('sales.err.E10022') + `: ${d.webOrderDetailNo} - ` + t('sales.term.productCd')); return false }
  }
  return true
}

const fxRejectionMessages = new Map([
  ['FX_USE_INTENT_REQUIRED', '请选择订单汇率后再保存。'],
  ['FX_EFFECT_CONFLICT', '该订单效果已绑定汇率，请核对原订单。'],
  ['OPERATION_INPUT_CONFLICT', '原命令键已绑定不同内容，请核对原订单。'],
  ['RATE_SELECTION_STALE', '所选订单汇率已失效，请重新选择汇率。'],
  ['USE_PURPOSE_DENIED', '所选汇率不适用于订单登记，请按订单用途重新选择。'],
  ['FX_SCOPE_STALE', '订单汇率账套已失效，请重新获取订单汇率选择。'],
  ['CURRENCY_SCOPE_MISMATCH', '所选汇率的币种或业务日期与订单不符，请重新选择。'],
  ['FX_USE_SCOPE_REQUIRED', '请选择订单部门并填写订单日期，再保存订单。'],
  ['ADOPTION_UNPROVEN', '无法确认订单部门和账套的汇率登记，请核对原提交或联系管理员。'],
  ['FX_HISTORY_UNPROVEN', '暂时无法核对订单汇率原件，请稍后查询。'],
])
function fxRejectionText(code: string) {
  const translated = t(code)
  return translated === code ? fxRejectionMessages.get(code) ?? code : translated
}
const fxNotice = computed(() => fxNoticeCode.value ? fxRejectionText(fxNoticeCode.value) : '')

async function onSave(retry?: PendingOrderFx) {
  if (saving.value || loading.value) return
  if (retry ? !canRetryFx.value || retry.command !== pendingFx.value?.command : fxBlocksSave.value) return
  if (!validateAll()) return
  fxNoticeCode.value = ''
  const stamp = identityStamp(), id = generation, revision = store.draftRevision
  const body = retry?.body ?? JSON.stringify(store.buildDto())
  const dto = JSON.parse(body) as OrderDto
  const creating = store.isNew, editing = store.isEdit, number = store.order.webOrderNo
  let fx: OrderFxCommand | undefined
  saving.value = true
  try {
    // Hold the single write slot across credit checks and confirmation too.
    try {
      const total = dto.details.reduce((sum, detail) => sum + (detail.amount ?? 0), 0)
      const credit = await orderApi.creditCheck(dto.customerCd, total)
      if (id !== generation || stamp !== identityStamp() || revision !== store.draftRevision) return
      if (credit.code === 0 && credit.data?.isOver) {
        try {
          await ElMessageBox.confirm(credit.data.message ?? t('与信限度額を超えています。受注継続しますか？'), t('確認'), {
            confirmButtonText: t('はい'), cancelButtonText: t('いいえ'), type: 'warning',
          })
        } catch { return }
      }
    } catch { /* Existing advisory credit check; server write authorization remains mandatory. */ }
    if (id !== generation || stamp !== identityStamp() || revision !== store.draftRevision) return
    if (JSON.stringify(store.buildDto()) !== body) {
      ElMessage.warning(t('内容が変更されたため保存を中止しました。変更内容を確認して保存してください。'))
      return
    }
    if (creating && fxSelection.value) {
      const selection = selectedFx.value
      if (!canSave.value || !canSelectFx.value || !selection || (retry && !canRetryFx.value)) {
        ElMessage.error('请重新获取订单汇率选择。')
        return
      }
      fx = { ...selection, command: retry?.command ?? crypto.randomUUID(), effect: retry?.effect ?? crypto.randomUUID() }
      // 发送期间再次回到待确认状态，刷新页面也不会提前重发。
      store.fxDraftCommand = fx.command
      savePendingFx({ ...fx, body })
    } else if (creating && pendingFx.value?.retryConfirmed) {
      if (retry) return
      clearFx(pendingFx.value)
    }
    const result = creating ? (fx ? await orderApi.create(dto, fx) : await orderApi.create(dto))
      : editing && number ? await orderApi.update(number, dto) : null
    requireIdentity(stamp)
    if (!result || result.code !== 0) return
    if (fx) {
      const pending = pendingFx.value
      const sameDraft = id === generation && pending?.command === fx.command && matchesFxDraft(pending)
      const readable = result.data
      const cleared = clearFx(fx, sameDraft ? undefined : { webOrderNo: readable?.webOrderNo, rowVersion: readable?.rowVersion })
      if (!sameDraft || !cleared) {
        const originalNo = readable?.webOrderNo ?? ('webOrderNo' in result && typeof result.webOrderNo === 'string' ? result.webOrderNo : undefined)
        ElMessage.success(originalNo ? `原订单 ${originalNo} 已保存。` : '原订单已保存。')
        return
      }
    }
    if (id !== generation) return
    if (!result.data) {
      store.reset()
      ElMessage.success(t('保存しました。詳細は現在読み取れません。再送信せず、権限を確認してください。'))
      return
    }
    if (JSON.stringify(store.buildDto()) !== body) {
      // This exact write committed, but later edits must remain an unsaved draft of that order.
      store.order.webOrderNo = result.data.webOrderNo
      store.order.rowVersion = result.data.rowVersion
      if (creating) store.setOperationType(OrderOperationType.Edit)
      store.markDirty()
      ElMessage.warning(t('送信した内容は保存されました。その後の変更は未保存のまま保持しています。'))
      return
    }
    store.loadFromDto(result.data)
    if (creating) store.setOperationType(OrderOperationType.Edit)
    ElMessage.success(t('sales.msg.saveSuccess'))
  } catch (error) {
    if (stamp !== identityStamp()) return
    const response = (error as { response?: { status: number; data?: { message?: string } } } | null)?.response
    const code = response?.data?.message
    if (fx && pendingFx.value?.command === fx.command) {
      if (response?.status === 503 && code === 'TECHNICAL_RETRY' && readPendingFx()?.command === fx.command) {
        savePendingFx({ ...fx, body, retryConfirmed: true })
      } else if (definitiveRejection(error)) clearFx(fx)
    }
    if (id === generation && typeof code === 'string' && code) {
      // 409 由订单页提示，其余汇率拒绝在表单内保留可操作的原因。
      if (response?.status === 409) ElMessage.error(fxRejectionText(code))
      else if (creating && fxRejectionMessages.has(code)) fxNoticeCode.value = code
    }
  } finally {
    saving.value = false
    if (id === generation && fx && pendingFx.value?.command === fx.command && !pendingFx.value.retryConfirmed) void recoverFx()
  }
}

async function onDelete() {
  if (saving.value || loading.value || !store.order.webOrderNo) return
  const stamp = identityStamp(), id = generation
  const number = store.order.webOrderNo, version = store.order.rowVersion
  saving.value = true
  try {
    try {
      await ElMessageBox.confirm(t('Web受注NO {no} を削除します（軟削除）。よろしいですか？', { no: number }),
        t('削除確認'), { type: 'warning' })
    } catch { return }
    if (id !== generation || stamp !== identityStamp()) return
    const result = await orderApi.remove(number, version)
    requireIdentity(stamp)
    if (id !== generation) return
    if (result.code === 0) { ElMessage.success(t('sales.msg.deleteSuccess')); store.reset() }
  } catch { /* No replay; the current draft must not be cleared by a failed/old request. */ }
  finally { saving.value = false }
}

async function onReset() {
  if (store.isDirty) {
    try {
      await ElMessageBox.confirm(t('sales.msg.unsavedChanges'), t('sales.msg.confirmTitle'), { type: 'warning' })
    } catch { return }
  }
  generation++; loading.value = false
  fxSelection.value = ''
  fxNoticeCode.value = ''
  store.reset()
  searchNo.value = ''
  searchHaibaiNo1.value = ''
}
</script>

<style scoped>
.order-entry { padding: 16px; }
.header-card, .search-card, .footer-card { margin-bottom: 12px; }
.header-row { display: flex; justify-content: space-between; align-items: center; margin-bottom: 12px; }
.header-left { display: flex; gap: 12px; align-items: center; flex-wrap: wrap; }
.web-order-no { font-weight: 600; font-size: 14px; }
.step-bar { margin-top: 8px; }
.step-content { min-height: 400px; }
.btn-row { display: flex; gap: 8px; justify-content: flex-end; flex-wrap: wrap; }

/* 手机端 */
.order-entry.is-mobile {
  padding: 12px;
  padding-bottom: 100px; /* sticky footer 占位 */
}
.order-entry.is-mobile .header-row {
  flex-direction: column;
  align-items: stretch;
  gap: 10px;
}
.order-entry.is-mobile .header-left {
  font-size: 13px;
}
.order-entry.is-mobile .web-order-no {
  font-size: 13px;
}
.order-entry.is-mobile .header-right :deep(.el-radio-group) {
  display: flex;
  width: 100%;
}
.order-entry.is-mobile .header-right :deep(.el-radio-button) {
  flex: 1;
}
.order-entry.is-mobile .header-right :deep(.el-radio-button__inner) {
  width: 100%;
  padding: 8px 4px;
  font-size: 12px;
}
.order-entry.is-mobile .footer-card {
  position: fixed;
  bottom: 0;
  left: 0;
  right: 0;
  margin: 0;
  border-radius: 0;
  z-index: 50;
  padding-bottom: env(safe-area-inset-bottom, 0);
  box-shadow: var(--cp-shadow-up);
}
.order-entry.is-mobile .footer-card :deep(.el-card__body) {
  padding: 10px 12px;
}
.order-entry.is-mobile .btn-row {
  justify-content: stretch;
  gap: 6px;
}
.order-entry.is-mobile .btn-row :deep(.el-button) {
  flex: 1;
  margin-left: 0 !important;
}
.footer-spacer { height: 20px; }
</style>
