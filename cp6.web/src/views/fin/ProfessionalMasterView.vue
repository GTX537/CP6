<template>
  <main>
    <header><h2>{{ names[kind] }}</h2><router-link to="/fin/account">会计科目</router-link></header>
    <nav aria-label="资料类型"><router-link v-for="k in kinds.filter(k => k !== 'bank' || permission.has('fin-account:bank-view'))" :key="k" :to="paths[k]">{{ names[k] }}</router-link></nav>
    <p v-if="!can('view') || (kind === 'bank' && !bankRead())">当前没有此类资料的读取权限。</p>
    <template v-else>
      <label>法人及账套<select v-model="context" :disabled="busy" @change="openBook"><option value="">请选择账套</option>
        <option v-for="b in choices" :key="b.contextToken" :value="b.contextToken">{{ b.scope.legalEntityKey }} / {{ b.scope.ledgerKey }}</option>
      </select></label><button :disabled="busy" @click="refresh">刷新</button>
      <template v-if="snapshot">
        <button v-if="writable('create')" :disabled="locked" @click="begin('create')">新建{{ names[kind] }}</button>
        <p v-if="pending" role="status">原操作待确认，已锁定写入。</p>
        <table><caption>{{ names[kind] }}版本</caption><thead><tr><th>编码</th><th>名称</th><th v-if="kind === 'bank'">账号</th><th>控制状态</th><th>提案状态</th><th>操作</th></tr></thead>
          <tbody><tr v-for="r in snapshot.rows" :key="r.id"><td>{{ r.code }}</td><td>{{ r.name }}</td><td v-if="kind === 'bank'">****</td>
            <td>{{ stateName(r.controlState) }}</td><td>{{ stateName(r.proposalState) }}</td><td><button v-if="snapshot.canReadDetails" :disabled="busy" @click="select(r.id)">查看</button></td></tr></tbody>
        </table>
        <section v-if="kind !== 'bank' && snapshot.canReadHistory && can('history')">
          <button :disabled="busy" @click="loadLegacy">查看已登记的旧资料</button>
          <p v-if="legacy?.length === 0">本账套没有已登记的旧资料。</p>
          <dl v-for="row in legacy" :key="row.id">
            <dt>{{ row.code }} · {{ row.name }} · {{ row.isActive ? '原记录启用' : '原记录停用' }}</dt>
            <dd>原身份 {{ row.id }} · 专业资格待证</dd>
            <dd v-if="kind === 'tax'">原方向 {{ row.direction }} · 原比例 {{ row.rate }} · {{ row.recoverable ? '可抵扣' : '不可抵扣' }}</dd>
            <dd v-else>原类型 {{ row.type }} · 原父身份 {{ row.parentId ?? '无' }} · 原设备标识 {{ row.linkMachineId ?? '无' }}</dd>
            <dd>创建 {{ row.creator }} {{ row.createDate }} · 修改 {{ row.modifier }} {{ row.modifyDate }}</dd>
          </dl>
        </section>
        <section v-if="detail">
          <h3>{{ detail.code }} · {{ detail.version.content.name }}</h3>
          <p>提案版本 {{ detail.version.number }} · {{ stateName(detail.proposal.state) }} · {{ detail.proposal.activate ? '首次发布启用' : '保持当前控制状态' }}</p>
          <professional-master-content :content="detail.version.content" />
          <p v-if="detail.decision">复核人 {{ detail.decision.reviewer }} · {{ detail.decision.reason }}</p>
          <details v-if="detail.timeline"><summary>已发布时间线</summary>
            <ul><li v-for="s in detail.timeline.segments" :key="s.from">{{ s.from }} 至 {{ s.toExclusive ?? '无期限' }} · {{ s.versionId }}</li></ul>
          </details>
          <button v-for="action in detail.allowedActions.filter(writable)" :key="action" :disabled="locked" @click="begin(action)">{{ actionName[action] }}</button>
          <button v-if="detail.canReadHistory && can('history')" :disabled="busy" @click="listHistory">历史提案</button>
          <label v-if="revisions.length">选择历史修订<select :value="''" :disabled="busy" @change="readHistory"><option value="">请选择</option>
            <option v-for="(r,i) in revisions" :key="r.proposalId + ':' + r.revision" :value="i">{{ r.proposalId }} · r{{ r.revision }} · {{ stateName(r.state) }}</option>
          </select></label>
          <div v-if="history"><p>历史提案 r{{ history.proposal.revision }} · {{ history.version.content.name }} · {{ stateName(history.proposal.state) }}</p>
            <professional-master-content :content="history.version.content" />
            <p v-if="history.decision">当次复核人 {{ history.decision.reviewer }} · {{ history.decision.reason }}</p>
          </div>
        </section>
        <bank-draft-editor v-if="editing && kind === 'bank'" :key="editing" :context="context" :day="snapshot.businessDate"
          :detail="editing === 'create' ? undefined : detail" :can-write="writable(editing) && !locked"
          :can-replace="!!snapshot.canReplace && can('secret-write')" @save="saveDraft" @cancel="editing = undefined" />
        <professional-draft-editor v-else-if="editing" :key="editing" :kind="kind" :context="context" :day="snapshot.businessDate"
          :detail="editing === 'create' ? undefined : detail" :can-write="writable(editing) && !pending" :busy="busy" @save="saveDraft" @cancel="editing = undefined" />
        <form v-if="action && detail" @submit.prevent="confirm">
          <h3>{{ actionName[action] }}</h3>
          <ul v-if="plan"><li v-for="s in plan.segments" :key="s.from">{{ s.from }} 至 {{ s.toExclusive ?? '无期限' }} · {{ s.versionId }}</li></ul>
          <template v-if="action === 'verify'">
            <label>核验文件标识<input v-model.trim="fileId" required /></label>
            <label>文件状态版本<input v-model.number="fileRevision" type="number" min="1" required /></label>
            <label>文件 SHA-256<input v-model.trim="fileDigest" pattern="[a-f0-9]{64}" required /></label>
          </template>
          <label v-if="action === 'revoke-verification'">原核验<select v-model="revokeId" required>
            <option value="">请选择</option><option v-for="id in detail.verificationChoices" :key="id">{{ id }}</option>
          </select></label>
          <label>操作原因<input v-model.trim="reason" required maxlength="256" /></label>
          <button :disabled="locked || !reason || !writable(action) || (action === 'publish' && !plan?.canApply)">确认{{ actionName[action] }}</button>
          <button type="button" @click="action = undefined">取消</button>
        </form>
        <bank-disclosure v-if="kind === 'bank' && snapshot.canReadDetails" :context="context" :detail="detail"
          :can-reveal="!!snapshot.canReveal && can('reveal')" :can-export="!!snapshot.canExport && can('export')" />
        <form v-if="kind !== 'bank' && snapshot.canReadDetails && (detail || kind === 'center')" @submit.prevent="observe">
          <h3>消费资格查询</h3><label>业务日期<input v-model="date" type="date" required /></label>
          <label v-if="kind === 'center'">设备身份（可按设备推导）<input v-model.trim="machineId" /></label>
          <label>用途<select v-model="purpose" required><option value="">请选择</option><option v-for="p in purposes" :key="p">{{ p }}</option></select></label>
          <template v-if="kind === 'tax'">
            <label>法域<input v-model.trim="jurisdiction" required /></label><label>分类<input v-model.trim="category" required /></label><label>币种<input v-model.trim="currency" required maxlength="3" /></label>
          </template>
          <button :disabled="busy || (!detail && !machineId)">核对所选版本</button>
          <p v-if="observation" role="status">时点核验通过 · {{ observation.versionId }} <span v-if="observation.rate">· 税率比例 {{ observation.rate }}</span></p>
        </form>
        <form v-if="snapshot.canReadHistory && can('history')" @submit.prevent="recover">
          <label>原操作键<input v-model.trim="lookup" :disabled="busy" required maxlength="36" /></label>
          <button :disabled="busy">查询原回执</button>
          <button v-if="unobserved && pendingCommand && lookup === pendingCommand.operationRef" type="button" :disabled="busy || !writable(pendingCommand.kind)" @click="send(pendingCommand,true)">按原请求重试</button>
        </form>
        <form v-if="kind === 'tax' && snapshot.canReadHistory && invoiceSides.length" @submit.prevent="readInvoice">
          <h3>发票冻结原件</h3>
          <label>发票类型<select v-model="invoiceSide" required>
            <option value="">请选择</option><option v-for="side in invoiceSides" :key="side" :value="side">{{ side === 'ap' ? '应付' : '应收' }}</option>
          </select></label>
          <label>发票原操作键<input v-model.trim="invoiceKey" required maxlength="36" /></label>
          <button :disabled="busy || !invoiceSide || !invoiceKey">读取冻结税额</button>
          <template v-if="frozenInvoice">
            <p>{{ frozenInvoice.invoiceNo }} · {{ frozenInvoice.invoiceDate }} · 价税合计 {{ frozenInvoice.currency }} {{ frozenInvoice.grossAmount }}</p>
            <ul><li v-for="line in frozenInvoice.lines" :key="line.line">行 {{ line.line }} · 税版本 {{ line.versionId }} · 原比例 {{ line.rate }} · 原税额 {{ line.actualTax }} · {{ line.calculationPolicy }}</li></ul>
            <button v-if="frozenInvoice.masterUseReceipts?.length" type="button" :disabled="busy" @click="readInvoiceUses">查看资料采用回执</button>
            <ul v-if="invoiceUses" aria-label="历史采用回执">
              <li v-for="batch in invoiceUses.batches" :key="batch.receiptId">
                {{ batch.businessDate }} · 回执 {{ batch.receiptId }}
                <ul><li v-for="item in batch.items" :key="item.itemKey">{{ item.itemKey }} · 原版本 {{ item.versionRef.version }} · 控制修订 {{ item.controlRevision }}</li></ul>
              </li>
            </ul>
          </template>
          <p v-if="invoiceError" role="alert">{{ invoiceError }}</p>
        </form>
        <p v-if="receipt">原回执 {{ receipt.operationRef }} · {{ stateName(receipt.kind) }} · r{{ receipt.scopeRevision }}</p>
      </template>
    </template>
    <p v-if="error" role="alert">{{ error }}</p>
  </main>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import i18n from '@/i18n'
import { tOr } from '@/i18n/tOr'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { createRecoveryBackoff, matchesFinanceReceipt } from '@/auth/financeOperationRecovery'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { usePermissionStore } from '@/stores/permission'
import { actionKey, actionName, professionalMaster, type Body, type Command, type Detail, type FrozenInvoice, type Historical, type InvoiceSide, type InvoiceUseHistory, type Legacy, type MasterKind, type MasterAction, type BankFlags, type Sealed, type Observation, type Original } from '@/api/fin/professionalMaster'
import type { GlChoice, GlHistoryRevision, GlPublishPreview, GlSnapshot } from '@/api/fin/glAccountWorkflow'
import BankDraftEditor from './SupplierBankDraftEditor.vue'
import BankDisclosure from './SupplierBankDisclosure.vue'
import ProfessionalDraftEditor from './ProfessionalDraftEditor.vue'
import ProfessionalMasterContent from './ProfessionalMasterContent.vue'

const permission = usePermissionStore()
const kinds = ['tax','center','bank'] as const, names = { tax:'税码', center:'成本中心', bank:'供应商受益银行' }
const paths = { tax: '/fin/master/tax-codes', center: '/fin/master/cost-centers', bank:'/fin/master/supplier-banks' }
const props = defineProps<{initialKind?: MasterKind}>()
const kind = ref<MasterKind>(props.initialKind ?? 'tax'), context = ref(''), choices = ref<GlChoice[]>([]), snapshot = ref<GlSnapshot & BankFlags>()
const api = computed(() => professionalMaster(kind.value,context.value))
const detail = ref<Detail>(), revisions = ref<GlHistoryRevision[]>([]), history = ref<Historical>(), receipt = ref<Original>()
const editing = ref<'create'|'revise'|'successor'>(), action = ref<MasterAction>(), plan = ref<GlPublishPreview>(), reason = ref('')
const date = ref(''), purpose = ref(''), currency = ref(''), jurisdiction = ref(''), category = ref(''), observation = ref<Observation>()
const purposes = computed(() => kind.value === 'tax' ? ['AP_INPUT','AR_OUTPUT','PURCHASE_QUOTE','SALES_QUOTE'] : ['BUDGET_DIMENSION','EXPENSE_DIMENSION','COST_ATTRIBUTION'])
const invoiceSide = ref<InvoiceSide | ''>(''), invoiceKey = ref(''), frozenInvoice = ref<FrozenInvoice>()
const invoiceUses = ref<InvoiceUseHistory>(), invoiceError = ref('')
const invoiceLoading = ref(false)
let invoiceRevision = 0
const invoiceSides = computed(() => (['ap','ar'] as const).filter(side =>
  can('history') && permission.has('fin-' + side + '-invoice:tax-history')))
const legacy = ref<Legacy[]>(), machineId = ref('')
const fileId=ref(''), fileRevision=ref(1), fileDigest=ref(''), revokeId=ref('')
type SealedPending = Sealed & Pick<Command,'kind'|'rootId'>
type Pending = Command | SealedPending | { operationRef: string }
const pending = ref<Pending>()
const pendingCommand = computed(() => pending.value && 'kind' in pending.value ? pending.value : undefined)
const recovery = createRecoveryBackoff()
const working = ref(false), lookup = ref(''), error = ref(''), unobserved = ref(false)
const busy = computed(() => working.value || invoiceLoading.value)
const locked = computed(() => busy.value || !!pending.value)
const can = (act: string) => permission.loaded && permission.has('fin-account:' + kind.value + '-' + act)
const bankRead = () => permission.has('erp-business-partner:profile-query')
function writable(k: MasterAction) { return can('view') && can(actionKey[k]) &&
  (kind.value !== 'bank' || bankRead() && (!['verify','revoke-verification','approve','approve-restore'].includes(k) || can('reveal')) &&
    (k !== 'verify' || permission.has('file-content:query')) && (k !== 'create' || can('secret-write'))) && (k === 'create' ? !!snapshot.value?.canCreate : !!detail.value?.allowedActions.includes(k)) }
const stateNames: Record<string,string> = { DRAFT:'草稿', SUBMITTED:'已送审', APPROVED:'已批准', RELEASED:'已发布', REJECTED:'已驳回', WITHDRAWN:'已撤回', ENABLED:'启用', SUSPENDED:'暂停', RETIRED:'退休', CLOSED:'已关闭', DRAFT_CREATED:'草稿已创建' }
const stateName = (state: string | null) => state ? stateNames[state] ?? state : '受限'
const storagePrefix = 'cp6-fin-professional/'
function storageSlot(scope: GlChoice['scope'] | undefined) {
  return storagePrefix + JSON.stringify([identityStamp(),kind.value,scope])
}
const slot = computed(() => storageSlot(choices.value.find(c => c.contextToken === context.value)?.scope))
function readPending(name: string): Pending | undefined {
  const raw = sessionStorage.getItem(name)
  if (raw === null) return undefined
  const saved = JSON.parse(raw) as Pending
  if (!saved?.operationRef) throw new Error('原操作记录异常，请保留原件。')
  return saved
}
let generation = 0
function resetDetail() {
  fileId.value=fileDigest.value=revokeId.value=''; fileRevision.value=1
  invoiceKey.value = ''; invoiceSide.value = ''
  detail.value = history.value = receipt.value = plan.value = observation.value = undefined
  action.value = editing.value = undefined
  revisions.value = []; machineId.value = ''; reason.value = purpose.value = currency.value = jurisdiction.value = category.value = ''
}
function clear() {
  recovery.stop()
  generation++; working.value = false; error.value = ''; choices.value = []; context.value = ''; snapshot.value = undefined
  pending.value = undefined; legacy.value = undefined; lookup.value = ''; unobserved.value = false; resetDetail()
}
function viewSession() {
  const g = generation, identity = identityStamp()
  return () => g === generation && identity === identityStamp() && can('view') && (kind.value !== 'bank' || bankRead())
}
function operationError(err: unknown) {
  const reason = (err as {response?: {data?: {message?: string}}} | null)?.response?.data?.message
  return '操作未完成。' + (reason ? tOr(i18n.global,reason,
    reason === 'NOT_FOUND_OR_NOT_VISIBLE' ? '未找到可读取的原件。' : reason) : '请重新查询当前状态。')
}
async function run(work: (live: () => boolean) => Promise<void>) {
  if (busy.value || !can('view') || kind.value === 'bank' && !bankRead()) return
  const live = viewSession()
  working.value = true; error.value = ''; invoiceError.value = ''
  try { await work(live) }
  catch (err) { if (live()) error.value = operationError(err) }
  finally { if (live()) working.value = false }
}
function switchKind(k: MasterKind) { clear(); kind.value = k; void refresh() }
function refresh() {
  const previous = choices.value.find(b => b.contextToken === context.value)?.scope
  clear()
  // 账套 token 需要向服务端重新取得。列表暂不可用时，仅用本主体、本类别的原键维持写锁。
  const prefix = storagePrefix + JSON.stringify([identityStamp(),kind.value]).slice(0,-1) + ','
  const savedSlot = Object.keys(sessionStorage).find(name => name.startsWith(prefix))
  const key = savedSlot && readPending(savedSlot)?.operationRef
  if (key) pending.value = {operationRef:key}
  return loadBooks(previous)
}
function loadBooks(previous: GlChoice['scope'] | undefined): Promise<void> {
  return run(async live => {
    let result: Awaited<ReturnType<typeof api.value.books>>
    try { result = await api.value.books() }
    catch (err) {
      if (live() && pending.value && !definitiveRejection(err))
        recovery.schedule(() => { if (live()) void loadBooks(previous) })
      throw err
    }
    if (!live()) return
    choices.value = result.choices
    const previousBook = result.choices.find(b => JSON.stringify(b.scope) === JSON.stringify(previous))
    const unresolved = result.choices.find(b => sessionStorage.getItem(storageSlot(b.scope)) !== null)
    context.value = previousBook?.contextToken ?? unresolved?.contextToken ??
      (result.choices.length === 1 ? result.choices[0]!.contextToken : '')
    if (context.value) await board(live)
    else pending.value = undefined
  })
}
async function board(live: () => boolean) {
  const name = slot.value
  pending.value = readPending(name)
  let data: GlSnapshot
  try { data = await api.value.roots() }
  catch (err) {
    if (live() && pending.value && !definitiveRejection(err)) schedule(name, pending.value.operationRef)
    throw err
  }
  if (!live()) return
  snapshot.value = data; date.value = data.businessDate
  const saved = readPending(name)
  if (saved && (!data.canReadDetails || !data.canReadHistory || !can('history')))
    sessionStorage.setItem(name, JSON.stringify({operationRef:saved.operationRef}))
  pending.value = readPending(name)
  if (pending.value && data.canReadHistory && can('history')) {
    lookup.value = pending.value.operationRef
    await queryOriginal(live, name, pending.value.operationRef)
    const root = pendingCommand.value?.rootId
    if (live() && root && data.canReadDetails) {
      const head = await api.value.detail(root)
      if (live() && pendingCommand.value?.rootId === root) detail.value = head
    }
  }
}
function openBook() {
  generation++; recovery.stop(); working.value = false
  legacy.value = undefined; resetDetail(); snapshot.value = pending.value = undefined
  unobserved.value = false; lookup.value = ''
  if (context.value) void run(board)
}
function select(root: string) { resetDetail(); return run(async live => { const d = await api.value.detail(root); if (live()) detail.value = d }) }
async function runInvoice(work: (side: InvoiceSide, key: string, live: () => boolean) => Promise<void>) {
  const side = invoiceSide.value, key = invoiceKey.value
  if (busy.value || kind.value !== 'tax' || !can('view') || !snapshot.value?.canReadHistory ||
      !side || !key || !invoiceSides.value.includes(side)) return
  const revision = ++invoiceRevision, session = viewSession(), normalizedKey = key.toLowerCase()
  const live = () => revision === invoiceRevision && session() && side === invoiceSide.value &&
    normalizedKey === invoiceKey.value.toLowerCase() && !!snapshot.value?.canReadHistory && invoiceSides.value.includes(side)
  invoiceLoading.value = true; invoiceError.value = ''; error.value = ''
  try { await work(side,key,live) }
  catch (err) { if (live()) invoiceError.value = operationError(err) }
  finally { if (revision === invoiceRevision) invoiceLoading.value = false }
}
function readInvoice() {
  return runInvoice(async (side,key,live) => {
    const result = await api.value.invoiceOriginal(side,key)
    if (!live()) return
    if ('kind' in result) { invoiceError.value = '未观察到发票原回执。'; return }
    frozenInvoice.value = result
  })
}
function readInvoiceUses() {
  if (!frozenInvoice.value?.masterUseReceipts?.length) return
  return runInvoice(async (side,key,live) => {
    const value = await api.value.invoiceUseHistory(side,key)
    if (live() && value.operationRef.toLowerCase() === key.toLowerCase()) invoiceUses.value = value
  })
}
watch([invoiceKey,invoiceSide],() => {
  invoiceRevision++
  invoiceLoading.value = false; invoiceError.value = ''
  frozenInvoice.value = undefined; invoiceUses.value = undefined
}, {flush:'sync'})
function loadLegacy() {
  if (!snapshot.value?.canReadHistory || !can('history')) return
  return run(async live => {
    const rows = await api.value.legacy()
    if (live() && snapshot.value?.canReadHistory && can('history')) legacy.value = rows
  })
}
function listHistory() { return run(async live => { const r = await api.value.revisions(detail.value!.rootId); if (live() && can('history')) revisions.value = r }) }
function readHistory(e: Event) {
  history.value = undefined
  const index = (e.target as HTMLSelectElement).value
  if (!index || !can('history')) return
  return run(async live => { const h = await api.value.history(detail.value!.rootId,revisions.value[Number(index)]!); if (live() && can('history')) history.value = h })
}
function begin(k: MasterAction) {
  if (locked.value || !writable(k)) return
  editing.value = action.value = undefined; plan.value = undefined; reason.value = ''
  if (k === 'create' || k === 'revise' || k === 'successor') { editing.value = k; return }
  if (k === 'publish') return run(async live => {
    const d = detail.value!
    const result = await api.value.preview(d.rootId,d.heads,d.scopeRevision,d.proposal.activate,d.version.content)
    if (live()) { plan.value = result; action.value = k }
  })
  action.value = k
}
function make(k: MasterAction, why: string): Command {
  const d = k === 'create' ? undefined : detail.value
  return { kind:k, operationRef:crypto.randomUUID(), expectedScopeRevision:d?.scopeRevision ?? snapshot.value!.scopeRevision,
    rootId:d?.rootId ?? null, expectedHeads:d?.heads ?? null, content:null, code:null, activate:null,
    previewId:k === 'publish' ? plan.value!.previewId : null, decisionId:k === 'restore' ? d!.restoreDecision!.id : null,
    timelineSubject:k === 'restore' || k === 'approve-restore' ? d!.timelineReference : null, reason:why }
}
function saveDraft(code: string, body: Body, activate: boolean, why: string) {
  if (!editing.value || locked.value || !writable(editing.value)) return
  const cmd = make(editing.value,why)
  void send({...cmd,code:cmd.kind === 'create' ? code : null, content:body, activate},false)
}
function confirm() {
  const k=action.value
  if (!k || locked.value || !writable(k) || !reason.value) return
  const cmd=make(k,reason.value)
  if (k==='verify') cmd.evidence={fileId:fileId.value,revision:fileRevision.value,digest:fileDigest.value}
  if (k==='revoke-verification') cmd.verificationId=revokeId.value
  void send(cmd,false)
}
function schedule(name: string, key: string) {
  const guard = generation, identity = identityStamp()
  recovery.schedule(() => {
    if (guard !== generation || identity !== identityStamp() || name !== slot.value || !can('view')) return
    if (!stillPending(name, key)) return
    if (busy.value) schedule(name, key)
    else if (!snapshot.value) void run(board)
    else if (snapshot.value.canReadHistory && can('history')) void run(live => queryOriginal(live, name, key))
  })
}
function stillPending(name: string, key: string) {
  if (name !== slot.value) return false
  pending.value = readPending(name)
  if (pending.value?.operationRef === key) return true
  recovery.stop()
  unobserved.value = false
  if (pending.value && snapshot.value?.canReadHistory && can('history')) {
    lookup.value = pending.value.operationRef
    schedule(name, pending.value.operationRef)
  }
  return false
}
function removePending(name: string, key: string) {
  if (!stillPending(name, key)) return false
  sessionStorage.removeItem(name); recovery.stop()
  pending.value = undefined; unobserved.value = false
  return true
}
async function send(cmd: Command | SealedPending, retry: boolean) {
  if (cmd.rootId && detail.value?.rootId !== cmd.rootId) return
  if (!writable(cmd.kind) || busy.value) return
  const name = slot.value, saved = readPending(name)
  if (retry ? !unobserved.value || !saved || !('kind' in saved) || saved.operationRef !== cmd.operationRef
            : !!saved || !!pending.value) return
  return run(async live => {
    if (kind.value === 'bank' && cmd.kind === 'verify' && cmd.rootId) {
      const current = await api.value.detail(cmd.rootId)
      if (!live() || detail.value?.rootId !== cmd.rootId) return
      detail.value = current
      if (!writable(cmd.kind)) {
        action.value = undefined
        error.value = '当前已无独立核验资格或权限，请重新核对。'
        return
      }
    }
    let submitted = cmd
    if (kind.value === 'bank' && !('envelope' in cmd)) {
      const sealed=await api.value.seal(cmd)
      if (!live() || !writable(cmd.kind) || sealed.operationRef!==cmd.operationRef || readPending(name)) return
      submitted={...sealed,kind:cmd.kind,rootId:cmd.rootId}
      editing.value=undefined
    }
    if (!retry) sessionStorage.setItem(name, JSON.stringify(submitted))
    pending.value = submitted; lookup.value = cmd.operationRef; unobserved.value = false
    let result: Original
    try { result = 'envelope' in submitted ? await api.value.sealed(submitted) : await api.value.execute(submitted) }
    catch (err) {
      if (live() && stillPending(name, cmd.operationRef)) {
        if (definitiveRejection(err)) removePending(name, cmd.operationRef)
        else schedule(name, cmd.operationRef)
      }
      throw err
    }
    if (!live() || !stillPending(name, cmd.operationRef)) return
    if (!terminal(cmd.operationRef, cmd.rootId, result)) {
      error.value = '提交结果待确认，将按原键查询。'
      schedule(name, cmd.operationRef)
      return
    }
    removePending(name, cmd.operationRef); resetDetail(); receipt.value = result
    await board(live)
  })
}
async function queryOriginal(live: () => boolean, name: string, key: string) {
  if (!snapshot.value?.canReadHistory || !can('history') || !key) return
  const saved = readPending(name)
  const own = saved?.operationRef === key
  let result: Original
  try { result = await api.value.original(key) }
  catch (err) {
    if (live() && own && stillPending(name,key)) {
      if (definitiveRejection(err)) removePending(name,key)
      else schedule(name,key)
    }
    throw err
  }
  if (!live() || !can('history') || (own && !stillPending(name,key))) return
  const expectedRoot = own && 'kind' in saved ? saved.rootId : null
  if (terminal(key,expectedRoot,result)) {
    if (own) {
      removePending(name,key)
      resetDetail()
      receipt.value = result
      await board(live)
    } else if (lookup.value === key) receipt.value = result
    return
  }
  unobserved.value = own && result?.operationRef === key && result.kind === 'NOT_OBSERVED' && result.mayRetryOriginal === true
  error.value = '尚未确认原回执。'
  if (own) schedule(name,key)
}
function terminal(key:string,root:string|null|undefined,result:Original) {
  return matchesFinanceReceipt(key,root,result) || kind.value==='bank' && result.operationRef===key &&
    ((result.kind==='BANK_VERIFIED' || result.kind==='VERIFICATION_REVOKED') && (!root || result.rootId===root) ||
      result.kind==='REJECTED' && !!result.errorCode && !result.rootId)
}
function recover() {
  return run(live => queryOriginal(live,slot.value,lookup.value))
}
let selectionRevision = 0
function observe() {
  observation.value = undefined
  if (!snapshot.value?.canReadDetails || (!detail.value && !machineId.value)) return
  const revision = selectionRevision
  return run(async live => {
    const result = await api.value.selection({rootId:detail.value?.rootId,date:date.value,purpose:purpose.value,
      ...(kind.value === 'tax' ? {currency:currency.value,jurisdiction:jurisdiction.value,category:category.value}
        : {machineId:machineId.value || undefined})})
    if (live() && revision === selectionRevision) observation.value = result
  })
}
watch([date,purpose,currency,jurisdiction,category,machineId],() => {
  selectionRevision++; observation.value = undefined
}, {flush:'sync'})
watch(lookup, () => { receipt.value = undefined; unobserved.value = false }, {flush:'sync'})
function discardPrivateCommands() {
  // 权限变化后只保留不含业务正文的原键。恢复结果仍由服务端按当前读权限决定。
  for (const name of Object.keys(sessionStorage).filter(key => key.startsWith(storagePrefix))) {
    const previous = JSON.parse(sessionStorage.getItem(name)!) as {operationRef:string}
    sessionStorage.setItem(name,JSON.stringify({operationRef:previous.operationRef}))
  }
}
watch(() => permission.loaded ? [...permission.actionKeys] : [], (now,previous) => {
  if (previous.some(key => !now.includes(key))) discardPrivateCommands()
  void refresh()
}, {flush:'sync'})
watch(() => props.initialKind, value => switchKind(value ?? 'tax'))
const authorityEvent = 'cp6-workspace-authority-changed'
function authorityChanged() { discardPrivateCommands(); void refresh() }
onMounted(() => { for (const event of [AUTH_EVENT,'storage',authorityEvent]) window.addEventListener(event,authorityChanged); void refresh() })
onBeforeUnmount(() => { clear(); for (const event of [AUTH_EVENT,'storage',authorityEvent]) window.removeEventListener(event,authorityChanged) })
</script>
<style scoped>
main { margin: auto; max-width: 76rem; padding: 1.5rem; display: grid; gap: 1rem }
header,nav,section,form { display: flex; flex-wrap: wrap; align-items: center; gap: .8rem }
header { justify-content: space-between }
section, form { padding: 1rem; border: 1px solid var(--el-border-color); border-radius: 5px }
h3, caption { width: 100%; text-align: left }
th,td { padding: .6rem; border-bottom: 1px solid var(--el-border-color); text-align: left }
label, :deep(form label) { display: inline-grid; gap: .3rem }
button, input, select { font: inherit; padding: .35rem .6rem }
</style>
