<template>
  <section v-if="receipt || pending || settled || notice" class="acceptance" :aria-label="t('来料验收')">
    <header>
      <strong>{{ t('来料验收') }}</strong>
      <button v-if="(!owner && notice) || (receipt && (!pending || !sameTarget))" type="button" :disabled="busy" @click="owner ? refresh() : load()">{{ t('刷新验收状态') }}</button>
    </header>
    <p v-if="notice" role="status">{{ t(notice) }}</p>
    <p v-if="pending && !sameTarget">{{ t('请返回原收货单确认验收请求') }} {{ pending.receiptId }}</p>
    <div v-else-if="pending && settled?.request !== pending" class="recovery">
      <span>{{ t('待确认的验收请求') }} {{ pending.requestKey }}</span>
      <button data-test="recover" type="button" :disabled="busy" @click="recover('query')">{{ t('查询原结果') }}</button>
      <button v-if="retryable" data-test="retry" type="button" :disabled="busy" @click="recover('send')">{{ t('按原请求重试') }}</button>
      <button v-if="recovery === 'NOT_REGISTERED'" data-test="end" type="button" :disabled="busy" @click="endRequest">{{ t('结束这次未登记的操作') }}</button>
      <button v-else-if="pending.state === 'ROLLED_BACK'" data-test="reset" type="button" :disabled="busy" @click="endRequest">{{ t('放弃已回滚请求') }}</button>
    </div>
    <div v-if="settled" data-test="original" class="recovery">
      <span>{{ t('原收货单') }} {{ settled.request.receiptId }} · {{ t('原请求') }} {{ settled.request.requestKey }}</span>
      <span v-if="settled.result">{{ t('已提交，验收应用编号') }} {{ settled.result.applicationId }}。{{ t('历史回执不代表当前有效量') }}</span>
      <button v-if="settled.recheck && pending === settled.request" data-test="recover" type="button" :disabled="busy" @click="recover('query')">{{ t('查询原结果') }}</button>
      <button v-if="!receipt" data-test="open" type="button" :disabled="busy" @click="emit('open', settled.request.receiptId)">{{ t('查看原收货单当前状态') }}</button>
    </div>
    <template v-if="view">
      <dl>
        <div><dt>{{ t('专业决定') }}</dt><dd>{{ label(view.professional) }}</dd></div>
        <div><dt>{{ t('收货验收') }}</dt><dd>{{ label(view.commercial) }}</dd></div>
        <div><dt>{{ t('库存应用') }}</dt><dd>{{ stockLabel(view.stock) }}</dd></div>
        <div><dt>{{ t('当前可用') }}</dt><dd>{{ view.available ?? t('未知') }} {{ view.available ? view.lines[0]?.unit : '' }}</dd></div>
      </dl>
      <p v-if="view.available == null" class="explanation">{{ t(availabilityReason(view)) }}</p>
      <p v-for="line in blockedConversions" :key="line.partId" data-test="conversion-error" class="explanation">
        {{ t('收货批次') }} {{ line.partId }} · {{ t('单位换算除不尽，请撤回后按能除尽的边界重新判定，或作废该批') }}
      </p>
      <p v-if="view.commercial === 'PENDING'">{{ t(view.professional === 'DECIDED' ? '等待采购收到完整检验决定' : '等待各批次完成检验') }}</p>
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
            <td>{{ line.pending ?? '—' }}</td><td>{{ stockLabel(line.stock) }}</td>
          </tr></tbody>
        </table>
      </div>
      <button v-if="!pending && view.targetApplicationId" v-permission="'pur-gr:acceptance.apply'"
        data-test="apply" type="button" :disabled="busy" @click="apply">{{ t('应用当前验收决定') }}</button>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { identityStamp } from '@/auth/identity'
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import { canonicalGrId, grProviderApi, type GrProviderView } from '@/api/pur/goodsReceiptProvider'
import { acceptanceApi, matchesAcceptance, matchesRegistration, rejectedBeforeWrite, validIntent, validView,
  type AcceptanceIntent, type AcceptanceResult, type AcceptanceView } from '@/api/pur/goodsReceiptAcceptance'

const props = defineProps<{ receipt?: GrProviderView }>()
const emit = defineEmits<{ open: [receiptId: string] }>()
const { t } = useI18n()
const legacy = 'cp6_gr_acceptance_v1'
const owner = ref('')
let stamp = ''
let snapshot: string | null = null
const slot = (id: string) => owner.value + canonicalGrId(id)
const pending = shallowRef<AcceptanceIntent>()
// 本次未写入只允许同号重试。未登记是只读核对时的快照，换单、重新打开或再次发送即失效。
const recovery = ref<'QUERY' | 'RETRY' | 'NOT_REGISTERED'>('QUERY')
const retryable = computed(() => pending.value?.state === 'ROLLED_BACK' || recovery.value !== 'QUERY')
// 已有结论的原请求。仅作历史说明，当前数量与状态一律另读。
const settled = shallowRef<{ request: AcceptanceIntent; result?: AcceptanceResult; recheck?: boolean }>()
const sameTarget = computed(() => !props.receipt || !pending.value ||
  canonicalGrId(props.receipt.id) === canonicalGrId(pending.value.receiptId))
const view = shallowRef<AcceptanceView>()
const blockedConversions = computed(() => view.value?.lines.filter(line =>
  line.conversionError === 'UNIT_NOT_EXACT' || line.stock === 'UNIT_NOT_EXACT') ?? [])
const notice = ref('')
const states: Record<string, string> = {
  PENDING: '待处理', MIXED: '各叶状态不同', READY: '待应用', DECIDED: '已决定', WITHDRAWN: '已撤回',
  APPLIED: '已应用', REASSESS: '待重新评定', EMPTY_SCOPE: '全部作废', GAP: '等待补齐前序决定',
  CONFLICT: '原件冲突', PRECISION_BLOCKED: '数量无法精确转换', SUPERSEDED: '已被替代',
  APPLIED_WITH_NONCURRENT_SUBJECTS: '已应用，含非现存量',
  UNIT_NOT_EXACT: '单位换算无法精确到八位小数，不能应用',
}
const label = (state: string) => t(states[state] ?? '未知')
const stockStates: Record<string, string> = {
  PENDING: '等待库存收到检验决定', RECEIVED: '库存已收到，等待应用', GAP: '等待补齐前序决定',
  PENDING_SOURCE: '等待库存来源', APPLIED: '已应用', APPLIED_WITH_NONCURRENT_SUBJECTS: '已应用，含非现存量',
  SUPERSEDED: '已被替代', MIXED: '各叶状态不同', UNIT_NOT_EXACT: '库存已收到，单位换算无法精确到八位小数，不能应用',
  UNKNOWN: '库存应用依据不完整',
}
const stockLabel = (state: string) => t(stockStates[state] ?? '库存状态暂无法识别，请刷新后核对')
function availabilityReason(current: AcceptanceView) {
  if (current.commercial === 'UNIT_NOT_EXACT') return '请核对采购单位、实收单位和检验分区，不能舍入后应用'
  if (current.commercial === 'REASSESS' || current.professional === 'WITHDRAWN') return '范围或决定已变化，等待重新评定'
  if (current.commercial === 'CONFLICT') return '验收原件冲突，请核对来源'
  if (current.professional === 'EMPTY_SCOPE') return '收货范围已全部作废'
  if (current.lines.some(line => line.stock === 'UNKNOWN')) return '请核对库存应用原件及使用记录后刷新'
  if (current.lines.some(line => !Object.hasOwn(stockStates, line.stock))) return '库存状态暂无法识别，请刷新后核对'
  if (current.lines.some(line => !['APPLIED', 'APPLIED_WITH_NONCURRENT_SUBJECTS'].includes(line.stock)))
    return '等待各批次库存质量应用完成'
  return '库存限制或归属依据不完整，无法确认可用量'
}
const intent = useOperationsIntent(() => {
  clearPanel()
  settled.value = undefined
  // 父面板也会同步撤下上个身份的收货单。等它完成更新再核对当前身份。
  const changed = intent.capture()
  queueMicrotask(() => { if (intent.current(changed)) void load(false) })
})
const { busy } = intent
function clearPanel() {
  owner.value = ''
  stamp = ''
  snapshot = null
  pending.value = undefined
  recovery.value = 'QUERY'
  view.value = undefined
  notice.value = ''
}
// 持久记录只含冻结请求和本地版本。身份由服务端确认的租户、操作员分键，登录代次仅用于在途校验。
function encode(request: AcceptanceIntent) {
  const { requestKey, receiptId, tag, applicationId, state } = request
  return JSON.stringify({ requestKey, receiptId, tag, applicationId, state, body: { heads: request.body.heads },
    sent: true, revision: crypto.randomUUID() })
}
function decode(key: string, raw: string): AcceptanceIntent {
  const saved = JSON.parse(raw)
  const request = { ...saved, stamp }
  if (!validIntent(request) || !request.sent || slot(request.receiptId) !== key || !canonicalGrId(saved.revision))
    throw new Error('验收请求记录损坏')
  const { requestKey, receiptId, tag, applicationId, body, state } = request
  return { stamp, requestKey, receiptId, tag, applicationId, body: { heads: body.heads }, state, sent: true }
}
function unchanged(request: AcceptanceIntent) {
  return !!owner.value && stamp === identityStamp() && request.stamp === stamp &&
    localStorage.getItem(slot(request.receiptId)) === snapshot
}
function discard(request: AcceptanceIntent) {
  if (pending.value !== request || !unchanged(request)) return
  localStorage.removeItem(slot(request.receiptId))
  snapshot = null
  pending.value = undefined
}
function persist(request: AcceptanceIntent) {
  const raw = encode(request)
  localStorage.setItem(slot(request.receiptId), raw)
  snapshot = raw
  pending.value = request
}
async function migrate(current: () => boolean) {
  const raw = sessionStorage.getItem(legacy)
  if (!raw) return
  const saved: unknown = JSON.parse(raw)
  if (!validIntent(saved)) throw new Error('验收请求记录损坏')
  if (saved.stamp !== stamp) return
  const key = slot(saved.receiptId)
  await navigator.locks.request(key, { mode: 'exclusive' }, async () => {
    if (!current() || sessionStorage.getItem(legacy) !== raw) return
    const existing = localStorage.getItem(key)
    if (existing === null) {
      // 旧版的回滚可能来自未明发送后的重试，不能直接放弃。
      localStorage.setItem(key, encode(saved.sent ? saved : { ...saved, state: 'UNKNOWN' }))
    } else if (canonicalGrId(decode(key, existing).requestKey) !== canonicalGrId(saved.requestKey)) return
    sessionStorage.removeItem(legacy)
  })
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
    if (!window.confirm(t('结束会清除本机保存的这次原编号，迟到的原请求仍可能生效。确认重新核对登记并结束？'))) return
    if (pending.value !== original || recovery.value !== 'NOT_REGISTERED') return
  } else if (original.state !== 'ROLLED_BACK') return
  void recover('end', original)
}
const handledElsewhere = '已在其他窗口处理，验收状态已更新，请核对当前决定'
async function refresh(message = '') {
  const original = props.receipt
  if (!original || !owner.value || stamp !== identityStamp() || (pending.value && sameTarget.value) || busy.value) return
  const request = intent.begin()
  if (!request) return
  view.value = undefined
  notice.value = message
  try {
    const result = await acceptanceApi.read(canonicalGrId(original.id))
    if (!intent.current(request) || original !== props.receipt) return
    if (validView(result, original)) view.value = result
    else notice.value = '验收范围与原件不符，请重新查询收货单'
  } catch {
    if (intent.current(request)) notice.value = '无法读取验收状态，请核对原件与权限'
  } finally { intent.finish(request) }
}
const lockUnavailable = '浏览器页面锁不可用，无法安全操作，未发送请求。请换用支持页面锁的浏览器或通过安全连接重新打开'
function apply() {
  const current = view.value
  if (!current?.targetApplicationId || !props.receipt || !validView(current, props.receipt) ||
      busy.value || pending.value || !owner.value || stamp !== identityStamp()) return
  // 非安全连接下，页面锁和随机编号接口可能同时不可用。
  if (!navigator.locks?.request) {
    notice.value = lockUnavailable
    return
  }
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
  UNIT_NOT_EXACT: '单位换算无法精确到八位小数，不能应用',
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
  if (!owner.value || stamp !== source.stamp) return
  if (source.sent ? pending.value !== source || (send && !retryable.value) : !send || pending.value) return
  const request = intent.begin()
  if (!request) return
  const before = source
  const original: AcceptanceIntent = send ? { ...source, sent: true, state: 'UNKNOWN' } : source
  const active = () => intent.current(request)
  const current = () => active() && pending.value === original && unchanged(original)
  const key = slot(original.receiptId)
  const expected = snapshot
  async function exclusive(run: () => Promise<void>, accepted?: AcceptanceResult) {
    let entered = false
    try {
      await navigator.locks.request(key, { mode: 'exclusive', ifAvailable: true }, locked)
    } catch (error) {
      // 回调内的存储失败和浏览器拒绝取锁需要分别处理。
      if (entered) throw error
      if (!active()) return
      if (accepted && current()) {
        settled.value = { request: original, result: accepted }
        notice.value = '验收已提交。浏览器页面锁不可用，暂时保留原编号。请换用支持页面锁的浏览器或通过安全连接重新打开'
      } else notice.value = lockUnavailable
    }
    async function locked(lock: Lock | null) {
      entered = true
      if (!active()) return
      // 匹配的历史回执可以展示，清号仍须取得锁后复核存档。
      if (!lock && accepted && sameTarget.value && snapshot === expected && current()) {
        settled.value = { request: original, result: accepted, recheck: true }
        notice.value = '验收已提交，其他窗口正在处理，暂时保留原编号。请稍后再查询原结果以完成核对'
        return
      }
      if (!lock || snapshot !== expected || !unchanged(before)) {
        syncRecord()
        if (!lock) notice.value = '其他窗口正在处理，请稍后查询原结果'
        return
      }
      // 卸载、换单或换人后，迟到响应已无效，不能让无回包的旧请求继续占锁。
      let release!: () => void
      const cancelled = new Promise<void>(done => { release = done })
      const stop = watch(intent.epoch, release, { flush: 'sync' })
      try { await Promise.race([run(), cancelled]) } finally { stop() }
    }
  }
  if (action === 'query' && settled.value?.recheck) settled.value = undefined
  notice.value = ''
  view.value = undefined
  recovery.value = 'QUERY'
  try {
    // 只读查询不等候仍在途的写请求。查回后的清除和所有写操作都在同一把锁内复核本地版本。
    if (action === 'query') await execute()
    else await exclusive(execute)
  } catch {
    if (intent.current(request)) notice.value = '无法安全保存或核对验收请求，请检查浏览器存储后重试'
  } finally { intent.finish(request) }
  if (intent.current(request) && !pending.value && settled.value?.result) {
    await refresh()
    if (intent.current(request) && !notice.value) notice.value = '已取得验收原结果'
  } else if (intent.current(request) && !pending.value && action === 'end') await refresh()

  async function execute() {
    if (send && !before.sent) {
      // 另一窗口可能已完成并清号，空快照本身不能证明旧按钮仍然有效。
      const receipt = props.receipt
      let latest: AcceptanceView | undefined
      try { latest = await acceptanceApi.read(original.receiptId) }
      catch { /* 读取失败与无效视图均须刷新后重新确认。 */ }
      if (!active() || !receipt || receipt !== props.receipt) return
      if (snapshot !== expected || !unchanged(before)) return syncRecord()
      if (!validView(latest, receipt)) {
        notice.value = '无法核对当前验收决定，未发送请求。请核对原件与权限，刷新验收状态后重试'
        return
      }
      if (canonicalGrId(latest.targetApplicationId) !== original.applicationId ||
          latest.tag !== original.tag || latest.heads !== original.body.heads) {
        view.value = latest
        notice.value = handledElsewhere
        return
      }
    }
    if (send) persist(original)
    try {
      let result: unknown
      let reason: string | undefined
      let check = action === 'end'
      if (!check) {
        try { result = await (send ? acceptanceApi.apply(original) : acceptanceApi.query(original)) }
        catch (failure) {
          if (!current()) return
          if (send) {
            reason = writeFailure(original, !!before.sent, failure)
            if (!reason) return
          } else if ((failure as Failure)?.response?.status !== 404) throw failure
          check = true
        }
      }
      if (check) {
        if (!current() || !online()) return
        const reply = await acceptanceApi.resolve(original)
        if (!current() || !online()) return
        if (!matchesRegistration(reply, original)) return rejectMismatch()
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
        if (!matchesAcceptance(result, original)) return rejectMismatch()
        const accepted = result
        const settle = async () => {
          if (!current()) return
          discard(original)
          settled.value = { request: original, result: accepted }
        }
        if (send) await settle()
        else await exclusive(settle, accepted)
      }
    } catch (failure) {
      if (!current()) return
      const response = (failure as Failure)?.response
      if (original.state === 'ROLLED_BACK') notice.value = '原请求未写入，可以按原请求重试'
      else if (response?.status === 503 && response.data?.message === 'OWNER_SCOPE_MAPPING_UNAVAILABLE')
        notice.value = '权限范围暂时无法确认，请保留原请求键，恢复后再查询原结果'
      else notice.value = '验收结果待确认，请保留原请求键'
      return
    }
  }
  async function rejectMismatch() {
    if (send) mismatch(original)
    else if (original.state === 'ROLLED_BACK') await exclusive(async () => mismatch(original))
    else notice.value = '回执与验收请求不符，请按原键查询'
  }
}
function selectRecord() {
  const target = props.receipt && slot(props.receipt.id)
  const key = target && localStorage.getItem(target) !== null ? target :
    Object.keys(localStorage).find(k => k.startsWith(owner.value))
  snapshot = key ? localStorage.getItem(key) : null
  pending.value = key && snapshot !== null ? decode(key, snapshot) : undefined
}
async function load(readReceipt = true) {
  intent.invalidate()
  clearPanel()
  const request = intent.begin()
  if (!request) return
  const current = () => intent.current(request)
  try {
    const scope = await grProviderApi.scope()
    if (!current()) return
    const tenant = canonicalGrId(scope.tenantId), actor = canonicalGrId(scope.actorId)
    if (!tenant || !actor) throw new Error('无法确认验收身份')
    stamp = request.identity
    owner.value = 'cp6_gr_acceptance_v2:' + tenant + ':' + actor + ':'
    await migrate(current)
    if (!current()) return
    selectRecord()
  } catch {
    if (current()) {
      notice.value = owner.value ? '验收请求记录损坏或存储不可用，请核实原请求' : '无法确认当前验收身份，请核对权限后刷新'
      owner.value = ''
    }
    return
  } finally { intent.finish(request) }
  if (pending.value && sameTarget.value) void recover('query')
  else if (readReceipt) void refresh()
}
function syncRecord() {
  if (!owner.value || stamp !== identityStamp()) return
  // 清号通知可能晚于锁内重读。自动刷新时保留刚显示的处理说明。
  const message = notice.value === handledElsewhere ? handledElsewhere : ''
  intent.invalidate()
  view.value = undefined
  settled.value = undefined
  pending.value = undefined
  recovery.value = 'QUERY'
  notice.value = ''
  try {
    selectRecord()
    if (!pending.value || !sameTarget.value) void refresh(message)
  } catch {
    owner.value = ''
    notice.value = '验收请求记录损坏或存储不可用，请核实原请求'
  }
}
function storageChanged(event: StorageEvent) {
  if (!owner.value || (event.key !== null && !event.key.startsWith(owner.value))) return
  if (event.key && props.receipt && event.key !== slot(props.receipt.id) &&
      (!pending.value || event.key !== slot(pending.value.receiptId))) return
  syncRecord()
}
window.addEventListener('storage', storageChanged)
onBeforeUnmount(() => window.removeEventListener('storage', storageChanged))
watch(() => props.receipt, (receipt, previous) => {
  // 从历史回执打开同一张收货单时保留说明，换单或离开后清掉。
  if (previous || receipt && canonicalGrId(receipt.id) !== canonicalGrId(settled.value?.request.receiptId)) settled.value = undefined
  void load()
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
