<template>
  <section class="gr-provider">
    <form class="lookup" @submit.prevent="lookup">
      <label>{{ t('查询类别') }}
        <select v-model="lookupKind">
          <option value="receipt">{{ t('收货单') }}</option>
          <option value="arrival">{{ t('到货原件') }}</option>
          <option value="command">{{ t('原请求') }}</option>
        </select>
      </label>
      <label>{{ t('原件标识') }}<input v-model.trim="lookupId" required /></label>
      <el-button native-type="submit" :disabled="busy">{{ t('查询') }}</el-button>
    </form>

    <el-alert v-if="notice" :title="notice" :type="pending ? 'warning' : 'info'" :closable="false" />
    <div v-if="pending" class="recovery">
      <span>{{ t('原请求') }} {{ pending.key }}</span>
      <el-button :disabled="busy" @click="recover(false)">{{ t('查询原请求') }}</el-button>
      <el-button v-if="retryable" :disabled="busy" @click="recover(true)">{{ t('按原请求重试') }}</el-button>
      <el-button v-if="retryable" :disabled="busy" @click="editAfterRollback">{{ t('修改已回滚请求') }}</el-button>
    </div>

    <form v-permission="'pur-gr:add'" @submit.prevent="submit">
      <fieldset :disabled="busy || !!pending">
        <div class="lookup">
          <label>{{ t('操作') }}
            <select v-model="kind">
              <option value="ARRIVAL">{{ t('登记到货') }}</option>
              <option value="RECEIPT">{{ t('登记收货范围') }}</option>
              <option value="GRANT">{{ t('签发收货授权') }}</option>
              <option value="VOID">{{ t('应用范围更正') }}</option>
            </select>
          </label>
          <label>{{ t(targetLabel) }}<input v-model.trim="target" required /></label>
          <label v-if="kind === 'RECEIPT'">{{ t('采购订单修订') }}<input v-model.trim="poRevision" required /></label>
        </div>

        <div v-if="kind === 'RECEIPT'" class="part-list">
          <div v-for="(part, index) in parts" :key="index" class="part">
            <label>{{ t('原到货行') }}<input v-model.trim="part.arrivalLine" required /></label>
            <label>{{ t('采购订单行标识') }}<input v-model.trim="part.poLineId" required /></label>
            <label>{{ t('分交期标识') }}<input v-model.trim="part.scheduleId" required /></label>
            <label>{{ t('来源份额标识') }}<input v-model.trim="part.portionId" required /></label>
            <label>{{ t('起点（含）') }}<input v-model.trim="part.range.from" inputmode="decimal" required /></label>
            <label>{{ t('终点（不含）') }}<input v-model.trim="part.range.to" inputmode="decimal" required /></label>
            <el-button :disabled="parts.length === 1" @click="parts.splice(index, 1)">{{ t('删除行') }}</el-button>
          </div>
          <el-button :disabled="parts.length >= 200" @click="parts.push(emptyPart())">{{ t('添加行') }}</el-button>
        </div>
        <div v-else class="lookup">
          <label>{{ t('签发方') }}<input v-model.trim="source.owner" required /></label>
          <label>{{ t('专业原件标识') }}<input v-model.trim="source.id" required /></label>
          <label>{{ t('原件版本') }}<input v-model.trim="source.version" required /></label>
          <label>{{ t('原件摘要') }}<input v-model.trim="source.digest" required /></label>
        </div>
        <el-button type="primary" native-type="submit" :disabled="kind === 'VOID' && !canVoid">{{ t('提交') }}</el-button>
      </fieldset>
    </form>

    <dl v-if="receipt">
      <dt>{{ t('收货单') }}</dt><dd>{{ receipt.id }}</dd>
      <dt>{{ t('商业状态') }}</dt><dd>{{ t(stateLabel[receipt.commercial] || receipt.commercial) }}</dd>
      <dt>{{ t('实际收货') }}</dt><dd>{{ t(stateLabel[receipt.physical] || receipt.physical) }}</dd>
      <dt>{{ t('质量状态') }}</dt><dd>{{ t(stateLabel[receipt.quality] || receipt.quality) }}</dd>
      <dt>{{ t('范围版本') }}</dt><dd>{{ receipt.scopeVersion }}</dd>
    </dl>
    <el-table v-if="receipt" :data="receipt.scope" size="small">
      <el-table-column prop="partId" :label="t('收货叶')" />
      <el-table-column :label="t('有效范围')">
        <template #default="{ row }">{{ intervals(row.effective) }}</template>
      </el-table-column>
      <el-table-column :label="t('排除范围')">
        <template #default="{ row }">{{ intervals(row.excluded) }}</template>
      </el-table-column>
      <el-table-column :label="t('商业有效量')">
        <template #default="{ row }">{{ amount(row.partId, false) }}</template>
      </el-table-column>
      <el-table-column :label="t('原实收量')">
        <template #default="{ row }">{{ amount(row.partId, true) }}</template>
      </el-table-column>
    </el-table>
    <GoodsReceiptAcceptance :receipt="receipt" @open="openReceipt" />
    <el-table v-if="arrival" :data="arrival.lines" size="small">
      <el-table-column prop="id" :label="t('原到货行')" />
      <el-table-column prop="item" :label="t('物料')" />
      <el-table-column prop="quantity" :label="t('原到货数量')" />
    </el-table>
    <p v-if="lastCommand">{{ t('已提交原件') }} {{ lastCommand.resourceId }}</p>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, reactive, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp } from '@/auth/identity'
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import GoodsReceiptAcceptance from './GoodsReceiptAcceptance.vue'
import {
  canonicalGrId, grProviderApi, matchGrProviderCommand,
  type GrProviderCommand, type GrProviderKind, type GrProviderPart, type GrProviderPending, type GrProviderRange, type GrProviderView,
} from '@/api/pur/goodsReceiptProvider'

const { t } = useI18n()
const storage = 'cp6_gr_provider_original_v1'
const kind = ref<GrProviderKind>('ARRIVAL')
const lookupKind = ref<'receipt' | 'arrival' | 'command'>('receipt')
const lookupId = ref('')
const target = ref('')
const poRevision = ref('')
const source = reactive({ owner: '', id: '', version: '', digest: '' })
const emptyPart = (): GrProviderPart => ({ arrivalLine: '', poLineId: '', scheduleId: '', portionId: '', range: { from: '', to: '' } })
const parts = ref([emptyPart()])
const receipt = shallowRef<GrProviderView>()
const arrival = shallowRef<Awaited<ReturnType<typeof grProviderApi.arrival>>>()
const lastCommand = shallowRef<GrProviderCommand>()
const pending = shallowRef<GrProviderPending>()
const notice = ref('')
const retryable = computed(() => pending.value?.rollbackConfirmed === true)
const targetLabel = computed(() => kind.value === 'ARRIVAL' ? '采购订单标识' : kind.value === 'RECEIPT' ? '到货标识' : '收货标识')
const canVoid = computed(() => receipt.value && canonicalGrId(receipt.value.id) === canonicalGrId(target.value) &&
  typeof receipt.value.scopeTag === 'string' && /^"GR1:[0-9a-f-]{36}:\d+:[0-9a-f]{64}"$/.test(receipt.value.scopeTag))

const stateLabel: Record<string, string> = {
  REGISTERED: '已登记', AUTHORIZED: '已授权', VOID_SUCCESSOR: '已有范围更正',
  NOT_RECEIVED: '尚无实收原件', RECEIVED: '已实收',
  UNKNOWN: '未知', PENDING: '待检', EXPLICIT_SKIP: '有据免检', SCOPE_CONFLICT: '待重新评定',
}
const intervals = (ranges: GrProviderRange[]) => ranges.map(r => `[${r.from}, ${r.to})`).join(' ∪ ')
const amounts = computed(() => new Map(receipt.value?.amounts.map(a => [canonicalGrId(a.partId), a])))
function amount(partId: string, physical: boolean) {
  const axis = amounts.value.get(canonicalGrId(partId))
  if (!axis) return '—'
  const quantity = physical ? axis.originalPhysicalQuantity : axis.effectiveQuantity
  return quantity === null ? '—' : `${quantity} ${axis.coordinateUnit.id}`
}

function discard(original: GrProviderPending) {
  const raw = sessionStorage.getItem(storage)
  if (raw === JSON.stringify(original)) sessionStorage.removeItem(storage)
  if (pending.value === original) pending.value = undefined
}

function savePending(original: GrProviderPending) {
  sessionStorage.setItem(storage, JSON.stringify(original))
  pending.value = original
}

const intent = useOperationsIntent(() => {
  if (pending.value && pending.value.stamp !== identityStamp()) discard(pending.value)
  notice.value = ''
  receipt.value = undefined
  arrival.value = undefined
  lastCommand.value = undefined
  target.value = ''
  lookupId.value = ''
  poRevision.value = ''
  Object.assign(source, { owner: '', id: '', version: '', digest: '' })
  parts.value = [emptyPart()]
})
const { busy } = intent

function editAfterRollback() {
  const original = pending.value
  if (!original || !retryable.value || busy.value || original.stamp !== identityStamp()) return
  const body = original.body
  intent.invalidate()
  kind.value = original.kind
  if ('arrivalId' in body) {
    target.value = body.arrivalId
    poRevision.value = body.poRevisionId
    parts.value = body.lines.map(part => ({ ...part, range: { ...part.range } }))
  } else if ('poId' in body) {
    target.value = body.poId
    Object.assign(source, body.evidence)
  } else {
    target.value = original.target ?? ''
    Object.assign(source, 'correction' in body ? body.correction : body.stockAndQualityEvidence)
  }
  discard(original)
  notice.value = ''
}

watch([lookupKind, lookupId], () => {
  intent.invalidate()
  lastCommand.value = undefined
  receipt.value = undefined
  arrival.value = undefined
}, { flush: 'sync' })

const quantity = /^(0|[1-9][0-9]{0,12})(\.[0-9]{1,8})?$/
function draft(): GrProviderPending | undefined {
  const id = canonicalGrId(target.value)
  if (!id) return
  const common = { stamp: identityStamp(), key: crypto.randomUUID(), kind: kind.value }
  if (kind.value === 'RECEIPT') {
    const poRevisionId = canonicalGrId(poRevision.value)
    const lines = parts.value.map(p => ({ ...p, poLineId: canonicalGrId(p.poLineId), scheduleId: canonicalGrId(p.scheduleId),
      portionId: canonicalGrId(p.portionId), range: { ...p.range } }))
    if (!poRevisionId || lines.some(p => !p.arrivalLine || !p.poLineId || !p.scheduleId || !p.portionId ||
      !quantity.test(p.range.from) || !quantity.test(p.range.to))) return
    return { ...common, body: { arrivalId: id, poRevisionId, lines } }
  }
  const evidence = { ...source }
  if (!evidence.owner || !evidence.id || !/^[1-9][0-9]*$/.test(evidence.version) || !/^[a-f0-9]{64}$/.test(evidence.digest)) return
  if (kind.value === 'ARRIVAL') return { ...common, body: { poId: id, evidence } }
  if (kind.value === 'GRANT') return { ...common, target: id, body: { stockAndQualityEvidence: evidence } }
  if (!canVoid.value || !receipt.value) return
  return { ...common, target: id, body: { correction: evidence }, tag: receipt.value.scopeTag }
}

async function submit() {
  if (pending.value || busy.value) return
  const original = draft()
  if (!original) { notice.value = t('请补全准确原件标识与数量范围'); return }
  const scopeRead = intent.begin()
  if (!scopeRead) return
  try {
    const scope = await grProviderApi.scope()
    if (!intent.current(scopeRead) || !canonicalGrId(scope.actorId) || !canonicalGrId(scope.tenantId)) return
    savePending(original)
  } catch (failure) {
    if (intent.current(scopeRead)) notice.value = errorMessage(failure)
  } finally { intent.finish(scopeRead) }
  if (pending.value === original) await recover(true, true)
}

function errorDetails(failure: unknown): { status?: number; code?: string } {
  const response = (failure as { response?: { status?: number; data?: { message?: string } } })?.response
  return { status: response?.status, code: response?.data?.message }
}

function errorMessage(failure: unknown): string {
  const { code } = errorDetails(failure)
  const descriptions: Record<string, string> = {
    GR_PO_OVER_RECEIPT: '全部收货行合计超出采购预算',
    GR_ARRIVAL_RANGE_OCCUPIED: '所选到货范围已被原收货占用',
    GR_STOCK_OR_QUALITY_UNPROVEN: '缺少准确库存或质量依据',
    GR_ARRIVAL_UNPROVEN: '无法核实专业到货原件',
    GR_SCOPE_STALE: '范围版本已变化，请重新查询收货',
    GR_ORIGINAL_NOT_FOUND: '找不到当前可读的原件',
    TECHNICAL_RETRY: '事务已回滚，可以按原请求重试',
  }
  return t(descriptions[code ?? ''] || '操作未完成，请核对原件与权限')
}

async function recover(retry: boolean, first = false) {
  let original = pending.value
  if (!original || original.stamp !== identityStamp() || (retry && !first && !retryable.value)) return
  intent.invalidate()
  const request = intent.begin()
  if (!request) return
  try {
    if (retry && original.rollbackConfirmed) {
      const sending = { ...original, rollbackConfirmed: false }
      savePending(sending)
      original = sending
    }
    const result = await (retry ? grProviderApi.submit(original) : grProviderApi.command(original.key))
    if (!intent.current(request) || pending.value !== original) return
    if (!matchGrProviderCommand(result, original)) {
      if (original.rollbackConfirmed) savePending({ ...original, rollbackConfirmed: false })
      notice.value = t('回执与原请求不符，请按原键查询')
      return
    }
    discard(original)
    lastCommand.value = result
    if (original.kind === 'VOID') receipt.value = undefined
    notice.value = t('已取得原请求结果')
  } catch (failure) {
    if (!intent.current(request) || pending.value !== original) return
    const { status, code } = errorDetails(failure)
    if (retry && status === 503 && code === 'TECHNICAL_RETRY') {
      savePending({ ...original, rollbackConfirmed: true })
      notice.value = errorMessage(failure)
    } else if (retry && status && status >= 400 && status < 500 && status !== 401 && code !== 'GR_ORIGINAL_PENDING') {
      discard(original)
      notice.value = errorMessage(failure)
    } else if (!retry && original.rollbackConfirmed) {
      notice.value = t('事务已回滚，可以按原请求重试')
    } else {
      notice.value = t('结果仍待确认，请保留原请求键')
    }
  } finally { intent.finish(request) }
}

function openReceipt(id: string) {
  if (busy.value) return
  lookupKind.value = 'receipt'
  lookupId.value = id
  void lookup()
}

async function lookup() {
  const id = canonicalGrId(lookupId.value)
  if (!id || busy.value) return
  const kind = lookupKind.value
  const request = intent.begin()
  if (!request) return
  try {
    if (kind === 'receipt') {
      const result = await grProviderApi.receipt(id)
      if (intent.current(request) && canonicalGrId(result.id) === id) receipt.value = result
    } else if (kind === 'arrival') {
      const result = await grProviderApi.arrival(id)
      if (intent.current(request) && canonicalGrId(result.id) === id) arrival.value = result
    } else {
      const result = await grProviderApi.command(id)
      if (intent.current(request) && canonicalGrId(result.requestKey) === id && canonicalGrId(result.resourceId))
        lastCommand.value = result
    }
  } catch (failure) {
    if (intent.current(request)) notice.value = errorMessage(failure)
  } finally { intent.finish(request) }
}

onMounted(() => {
  const raw = sessionStorage.getItem(storage)
  if (!raw) return
  try {
    const original = JSON.parse(raw) as GrProviderPending
    if (original.stamp === identityStamp() && canonicalGrId(original.key)) {
      pending.value = original
      void recover(false)
      return
    }
  } catch { /* 损坏的存档不能恢复为有效原键。 */ }
  if (sessionStorage.getItem(storage) === raw) sessionStorage.removeItem(storage)
})
</script>

<style scoped>
.gr-provider { display: grid; gap: 1rem; }
.lookup, .part { display: flex; flex-wrap: wrap; align-items: end; gap: .75rem; }
label { display: grid; flex: 1 1 9rem; gap: .25rem; }
input, select { min-width: 0; width: 100%; padding: .4rem; }
fieldset { display: grid; gap: .75rem; border: 1px solid var(--el-border-color); padding: .75rem; }
.part-list { display: grid; gap: .5rem; }
.recovery { display: flex; align-items: center; gap: .5rem; flex-wrap: wrap; overflow-wrap: anywhere; }
dl { display: grid; grid-template-columns: auto 1fr; gap: .25rem .75rem; margin: 0; }
dd { margin: 0; overflow-wrap: anywhere; }
</style>
