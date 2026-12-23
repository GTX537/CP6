<template>
  <section v-if="receipt || pending || settled || notice" class="acceptance" :aria-label="t('来料验收')">
    <header>
      <strong>{{ t('来料验收') }}</strong>
      <button v-if="receipt && (!pending || !sameTarget)" type="button" :disabled="busy" @click="refresh">{{ t('刷新验收状态') }}</button>
    </header>
    <p v-if="notice" role="status">{{ t(notice) }}</p>
    <p v-if="pending && !sameTarget">{{ t('请返回原收货单确认验收请求') }} {{ pending.receiptId }}</p>
    <div v-else-if="pending" class="recovery">
      <span>{{ t('待确认的验收请求') }} {{ pending.requestKey }}</span>
      <button data-test="recover" type="button" :disabled="busy" @click="recover('query')">{{ t('查询原结果') }}</button>
      <button v-if="retryable" data-test="retry" type="button" :disabled="busy" @click="recover('send')">{{ t('按原请求重试') }}</button>
      <button v-if="recovery === 'NOT_REGISTERED'" data-test="end" type="button" :disabled="busy" @click="endRequest">{{ t('结束这次未登记的操作') }}</button>
      <button v-else-if="pending.state === 'ROLLED_BACK'" data-test="reset" type="button" :disabled="busy" @click="endRequest">{{ t('放弃已回滚请求') }}</button>
    </div>
    <div v-if="settled" data-test="original" class="recovery">
      <span>{{ t('原收货单') }} {{ settled.request.receiptId }} · {{ t('原请求') }} {{ settled.request.requestKey }}</span>
      <span v-if="settled.result">{{ t('已提交，验收应用编号') }} {{ settled.result.applicationId }}。{{ t('历史回执不代表当前有效量') }}</span>
      <button v-if="!receipt" data-test="open" type="button" :disabled="busy" @click="emit('open', settled.request.receiptId)">{{ t('查看原收货单当前状态') }}</button>
    </div>
    <template v-if="view">
      <dl>
        <div><dt>{{ t('专业决定') }}</dt><dd>{{ label(view.professional) }}</dd></div>
        <div><dt>{{ t('收货验收') }}</dt><dd>{{ label(view.commercial) }}</dd></div>
        <div><dt>{{ t('库存应用') }}</dt><dd>{{ label(view.stock) }}</dd></div>
        <div><dt>{{ t('当前可用') }}</dt><dd>{{ view.available ?? t('未知') }}</dd></div>
      </dl>
      <p>{{ t('所需范围版本') }} {{ view.requiredScope }} · {{ t('已投影版本') }} {{ view.projectedScope ?? '—' }}
        · {{ t('订单验收') }} {{ label(view.po) }} {{ view.poAccepted ?? '' }}</p>
      <div class="lines">
        <table>
          <thead><tr>
            <th v-for="key in ['收货叶','有效量','专业决定','验收量','拒绝量','保留量','待定量','库存应用']" :key="key">{{ t(key) }}</th>
          </tr></thead>
          <tbody><tr v-for="line in view.lines" :key="line.partId">
            <td>{{ line.partId }}</td><td>{{ line.effective }} {{ line.unit }}</td>
            <td>{{ label(line.professional) }}</td><td>{{ line.accepted ?? '—' }}</td>
            <td>{{ line.rejected ?? '—' }}</td><td>{{ line.hold ?? '—' }}</td>
            <td>{{ line.pending ?? '—' }}</td><td>{{ label(line.stock) }}</td>
          </tr></tbody>
        </table>
      </div>
      <button v-if="!pending && view.targetApplicationId" v-permission="'pur-gr:acceptance.apply'"
        data-test="apply" type="button" :disabled="busy" @click="apply">{{ t('应用当前验收决定') }}</button>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp } from '@/auth/identity'
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import { canonicalGrId, type GrProviderView } from '@/api/pur/goodsReceiptProvider'
import { acceptanceApi, matchesAcceptance, matchesRegistration, rejectedBeforeWrite, validIntent, validView,
  type AcceptanceIntent, type AcceptanceResult, type AcceptanceView } from '@/api/pur/goodsReceiptAcceptance'

const props = defineProps<{ receipt?: GrProviderView }>()
const emit = defineEmits<{ open: [receiptId: string] }>()
const { t } = useI18n()
const storage = 'cp6_gr_acceptance_v1'
const pending = shallowRef<AcceptanceIntent>()
// 本次未写入只允许同号重试。未登记是只读核对时的快照，换单、重新打开或再次发送即失效。
const recovery = ref<'QUERY' | 'RETRY' | 'NOT_REGISTERED'>('QUERY')
const retryable = computed(() => pending.value?.state === 'ROLLED_BACK' || recovery.value !== 'QUERY')
// 已有结论的原请求。仅作历史说明，当前数量与状态一律另读。
const settled = shallowRef<{ request: AcceptanceIntent; result?: AcceptanceResult }>()
const sameTarget = computed(() => !props.receipt || !pending.value ||
  canonicalGrId(props.receipt.id) === canonicalGrId(pending.value.receiptId))
const view = shallowRef<AcceptanceView>()
const notice = ref('')
const states: Record<string, string> = {
  PENDING: '待处理', MIXED: '各叶状态不同', READY: '待应用', DECIDED: '已决定', WITHDRAWN: '已撤回',
  APPLIED: '已应用', REASSESS: '待重新评定', EMPTY_SCOPE: '全部作废', GAP: '等待补齐前序决定',
  CONFLICT: '原件冲突', PRECISION_BLOCKED: '数量无法精确转换', SUPERSEDED: '已被替代',
  APPLIED_WITH_NONCURRENT_SUBJECTS: '已应用，含非现存量',
}
const label = (state: string) => t(states[state] ?? '未知')
const intent = useOperationsIntent(() => {
  if (pending.value && pending.value.stamp !== identityStamp()) discard(pending.value)
  recovery.value = 'QUERY'
  view.value = undefined
  settled.value = undefined
  notice.value = ''
})
const { busy } = intent
function discard(request: AcceptanceIntent) {
  if (sessionStorage.getItem(storage) === JSON.stringify(request)) sessionStorage.removeItem(storage)
  if (pending.value === request) pending.value = undefined
}
function persist(request: AcceptanceIntent) {
  sessionStorage.setItem(storage, JSON.stringify(request))
  pending.value = request
}
function online() {
  if (navigator.onLine) return true
  notice.value = '当前离线，已保留原请求，请联网后重新核对'
  return false
}
function endRequest() {
  const original = pending.value
  if (!original || !sameTarget.value || busy.value || original.stamp !== identityStamp() || !online()) return
  if (recovery.value === 'NOT_REGISTERED') {
    if (!window.confirm(t('结束只会清除本页保存的原编号，迟到的原请求仍可能生效。确认重新核对登记并结束？'))) return
    if (pending.value !== original || recovery.value !== 'NOT_REGISTERED') return
  } else if (original.state !== 'ROLLED_BACK') return
  void recover('end', original)
}
async function refresh() {
  const original = props.receipt
  if (!original || (pending.value && sameTarget.value) || busy.value) return
  const request = intent.begin()
  if (!request) return
  view.value = undefined
  notice.value = ''
  try {
    const result = await acceptanceApi.read(canonicalGrId(original.id))
    if (!intent.current(request) || original !== props.receipt) return
    if (validView(result, original)) view.value = result
    else notice.value = '验收范围与原件不符，请重新查询收货单'
  } catch {
    if (intent.current(request)) notice.value = '无法读取验收状态，请核对原件与权限'
  } finally { intent.finish(request) }
}
function apply() {
  const current = view.value
  if (!current?.targetApplicationId || !props.receipt || !validView(current, props.receipt) ||
      busy.value || pending.value || sessionStorage.getItem(storage)) return
  const request: AcceptanceIntent = { stamp: identityStamp(), receiptId: canonicalGrId(current.receiptId),
    requestKey: crypto.randomUUID(), tag: current.tag, body: { heads: current.heads },
    applicationId: canonicalGrId(current.targetApplicationId), state: 'UNKNOWN' }
  settled.value = undefined
  void recover('send', request)
}
const reasons: Record<string, string> = {
  GR_ACCEPTANCE_STALE: '验收版本已变化，请重新查询收货单', GR_ORIGINAL_NOT_FOUND: '找不到当前可读的原件',
  GR_CONFLICT: '专业原件冲突，请核对来源', GR_GAP: '等待补齐前序决定',
  GR_REASSESS: '待重新评定', IQC_CURRENT_BLOCKED: '检验决定已失效，请重新评定',
  GR_ACCEPTANCE_CONFLICT: '请求或验收原件冲突，请核实后刷新',
}
function finishUnwritten(original: AcceptanceIntent, reason: string) {
  discard(original)
  if (!props.receipt) settled.value = { request: original }
  notice.value = reason
}
type Failure = { response?: { status?: number; data?: { message?: string } } }
// 返回原因表示需要再核对整号。当前一次被拒或回滚，不能排除前一次稍后才登记。
function writeFailure(original: AcceptanceIntent, retry: boolean, failure: unknown) {
  const { status, data } = (failure as Failure)?.response ?? {}
  const code = data?.message
  if (rejectedBeforeWrite(status, data)) {
    recovery.value = 'RETRY'
    notice.value = '权限范围暂时无法确认，本次请求在写入前已拒绝，恢复后可以按原请求重试'
  } else if (status === 503 && code === 'TECHNICAL_RETRY') {
    if (retry) recovery.value = 'RETRY'
    else persist({ ...original, state: 'ROLLED_BACK' })
    notice.value = retry ? '本次事务已回滚，先前结果待确认，请查询原结果或按原请求重试' : '事务已回滚，可以按原请求重试'
  } else if ([400, 404, 409, 412, 422].includes(status ?? 0) && typeof code === 'string' && code.trim()) {
    const reason = reasons[code] ?? '验收未写入，请核对原件后刷新'
    if (!retry) finishUnwritten(original, reason)
    else if (status === 404) notice.value = '找不到当前可读的原件，已保留原编号，请在权限恢复后查询原结果'
    else return reason
  } else notice.value = '验收结果待确认，请保留原请求键'
}
function mismatch(original: AcceptanceIntent) {
  persist({ ...original, state: 'UNKNOWN' })
  notice.value = '回执与验收请求不符，请按原键查询'
}
async function recover(action: 'send' | 'query' | 'end', source = pending.value) {
  if (!source || !sameTarget.value || busy.value || !validIntent(source) || source.stamp !== identityStamp()) return
  const send = action === 'send'
  if (source.sent) {
    if (pending.value !== source || sessionStorage.getItem(storage) !== JSON.stringify(source) || (send && !retryable.value)) return
  } else if (!send || pending.value || sessionStorage.getItem(storage)) return
  const request = intent.begin()
  if (!request) return
  const original: AcceptanceIntent = send ? { ...source, sent: true, state: 'UNKNOWN' } : source
  const current = () => intent.current(request) && pending.value === original &&
    sessionStorage.getItem(storage) === JSON.stringify(original)
  notice.value = ''
  view.value = undefined
  recovery.value = 'QUERY'
  try {
    if (send) persist(original)
    let result: unknown
    let reason: string | undefined
    let check = action === 'end'
    if (!check) {
      try { result = await (send ? acceptanceApi.apply(original) : acceptanceApi.query(original)) }
      catch (failure) {
        if (!current()) return
        if (send) {
          reason = writeFailure(original, !!source.sent, failure)
          if (!reason) return
        } else if ((failure as Failure)?.response?.status !== 404) throw failure
        check = true
      }
    }
    if (check) {
      if (!current() || !online()) return
      const reply = await acceptanceApi.resolve(original)
      if (!current() || !online()) return
      if (!matchesRegistration(reply, original)) return mismatch(original)
      if (action === 'end') {
        // 确认仅授权结束未登记的操作。若登记情况已变化，保留原号供本人重新查回。
        if (reply.registration !== 'NOT_REGISTERED') {
          notice.value = '登记情况已变化，已保留原编号，请查询原结果'
          return
        }
        finishUnwritten(original, '原请求没有登记，已结束本次操作，请重新取数')
      } else if (reply.registration === 'NOT_REGISTERED') {
        if (reason) return finishUnwritten(original, reason)
        recovery.value = 'NOT_REGISTERED'
        notice.value = '服务端确认原请求没有登记，可以按原请求重试或结束本次操作'
        return
      } else result = reply.result
    }
    if (action !== 'end') {
      if (!current()) return
      if (!matchesAcceptance(result, original)) return mismatch(original)
      discard(original)
      settled.value = { request: original, result }
    }
  } catch (failure) {
    if (!current()) return
    const response = (failure as Failure)?.response
    if (original.state === 'ROLLED_BACK') notice.value = '原请求未写入，可以按原请求重试'
    else if (response?.status === 503 && response.data?.message === 'OWNER_SCOPE_MAPPING_UNAVAILABLE')
      notice.value = '权限范围暂时无法确认，请保留原请求键，恢复后再查询原结果'
    else notice.value = '验收结果待确认，请保留原请求键'
    return
  } finally { intent.finish(request) }
  if (intent.current(request) && !pending.value) {
    await refresh()
    if (intent.current(request) && !notice.value && action !== 'end') notice.value = '已取得验收原结果'
  }
}
watch(() => props.receipt, (receipt, previous) => {
  intent.invalidate()
  view.value = undefined
  recovery.value = 'QUERY'
  pending.value = undefined
  // 从历史回执打开同一张收货单时保留说明，换单或离开后清掉。
  if (previous || receipt && canonicalGrId(receipt.id) !== canonicalGrId(settled.value?.request.receiptId)) settled.value = undefined
  notice.value = ''
  const raw = sessionStorage.getItem(storage)
  if (raw) {
    try {
      const saved: unknown = JSON.parse(raw)
      if (!validIntent(saved)) { notice.value = '验收请求记录损坏，请核实原请求'; return }
      if (saved.stamp === identityStamp()) {
        // 旧版回滚记录也可能来自未明发送后的重试，不能直接放弃。
        if (saved.sent) pending.value = saved
        else persist({ ...saved, sent: true, state: 'UNKNOWN' })
        if (sameTarget.value) void recover('query')
        else void refresh()
        return
      }
      discard(saved)
    } catch { notice.value = '验收请求记录损坏，请核实原请求'; return }
  }
  void refresh()
}, { immediate: true, flush: 'sync' })
</script>

<style scoped>
.acceptance { margin: 16px 0; color: var(--el-text-color-primary); }
header, .recovery { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 8px; }
dl { display: grid; grid-template-columns: repeat(auto-fit, minmax(132px, 1fr)); gap: 10px; }
dl > div { border-left: 3px solid var(--el-color-primary); background: var(--el-fill-color-light); padding: 10px 14px; }
dt { color: var(--el-text-color-secondary); font-size: 13px; }
dd { margin: 6px 0 0; font-size: 16px; font-weight: 600; }
button { padding: 7px 12px; border: 1px solid var(--el-border-color); border-radius: 4px; cursor: pointer; color: var(--el-color-primary); background: var(--el-bg-color); }
button:disabled { opacity: .6; cursor: wait; }
button[data-test="apply"] { background: var(--el-color-primary); color: white; margin-top: 12px; }
.lines { overflow: auto; }
table { width: 100%; border-collapse: collapse; font-variant-numeric: tabular-nums; }
th, td { padding: 9px; border-bottom: 1px solid var(--el-border-color); text-align: left; white-space: nowrap; }
td:first-child { max-width: 15em; white-space: normal; overflow-wrap: anywhere; }
</style>
