<template>
  <section class="controlled">
    <header>
      <strong>{{ t(category ? '类别版本与发布' : '卡片登记与激活') }}</strong>
      <button data-controlled="open" @click="opened ? close() : open()">{{ t(opened ? '收起' : '打开受控登记') }}</button>
    </header>
    <template v-if="opened">
      <p>{{ t('旧台账仅作原链查询，历史资格未核证。审批通过后须独立应用决定。') }}</p>
      <div class="toolbar">
        <label>{{ t('财务账套') }}
          <select v-model="context" data-controlled="book" @change="changeBook">
            <option value="">{{ t('请选择') }}</option>
            <option v-for="b in books" :key="b.contextToken" :value="b.contextToken">{{ b.scope.legalEntityKey }} / {{ b.scope.ledgerKey }}</option>
          </select>
        </label>
        <button :disabled="!book || busy" @click="load(1)">{{ t('刷新清单') }}</button>
        <button data-controlled="new" v-permission="resource + ':add'" :disabled="!book || locked || busy" @click="create">{{ t('新建受控草稿') }}</button>
      </div>
      <aside v-if="pending">
        <b>{{ t(pending.outcome === 'UNKNOWN' ? '结果未知，请按原键查询' : '事务已回滚，可同键重试或重新编辑') }}</b>
        <p>{{ pending.command.scope.ledgerKey }} · {{ pending.action }} · {{ pending.command.commandId }}</p>
        <button data-controlled="recover" :disabled="busy" @click="recover">{{ t('查询原命令') }}</button>
        <button v-if="!locked" :disabled="busy" @click="send(pending)">{{ t('同键同正文重试') }}</button>
      </aside>
      <p v-else>{{ t('发出前保存原命令。未收到明确结果时请保留本页签。') }}</p>
      <p v-if="message" role="status">{{ t(message) }}</p>
      <details v-if="receipt">
        <summary>{{ t('原命令回执') }} · {{ stateLabel(receipt.state) }} · {{ receipt.commandId }}</summary>
        <p>{{ t('这是原操作结果，当前可执行状态请刷新清单。') }}</p>
        <pre>{{ receipt }}</pre>
      </details>
      <template v-if="book && !locked">
        <h4 v-if="historyId">{{ t('历史版本，只读') }}</h4>
        <div v-if="rows.length" class="scroll">
          <table>
            <thead><tr><th>{{ t('编号 / 名称') }}</th><th>{{ t('版本') }}</th><th>{{ t('资产状态') }}</th>
              <th>{{ t('审批决定') }}</th><th>{{ t('应用回执') }}</th><th>{{ t('操作') }}</th></tr></thead>
            <tbody><tr v-for="r in rows" :key="r.rv">
              <td>{{ r.draft.code }} · {{ r.draft.name }}</td><td>{{ r.revision }}</td><td>{{ stateLabel(r.state) }}</td>
              <td>{{ stateLabel(r.decision) }}</td><td>{{ stateLabel(r.application) }}</td>
              <td><button :disabled="busy" @click="select(r)">{{ t('查看') }}</button>
                <button v-if="!historyId" :disabled="busy" @click="load(1,r.id)">{{ t('历史') }}</button></td>
            </tr></tbody>
          </table>
        </div>
        <div v-if="page > 1 || hasMore" class="toolbar">
          <button :disabled="busy || page <= 1" @click="load(page-1,historyId)">{{ t('上一页') }}</button>
          <span>{{ page }}</span>
          <button :disabled="busy || !hasMore" @click="load(page+1,historyId)">{{ t('下一页') }}</button>
        </div>
        <template v-if="selected">
          <h4>{{ selected.draft.name }} · {{ selected.id }} · {{ t('版本') }} {{ selected.revision }}</h4>
          <p v-if="!category && !historyId && selected.state === 'STALE'">{{ t('旧申请已失效。请在原卡片保存修订，再由另一名专业人员预览并重新送审。') }}</p>
          <p v-if="selected.basis && !category">{{ t('原值') }} {{ selected.basis.original }} · {{ t('残值') }} {{ selected.basis.residual }}
            · {{ t('累计') }} {{ selected.basis.accumulated }} · {{ t('净值') }} {{ selected.basis.net }}</p>
          <details><summary>{{ t('查看原件、引用与决定') }}</summary><pre>{{ selected }}</pre></details>
        </template>
        <template v-if="editing">
          <p>{{ t('登记标识') }} {{ target }}</p>
          <div class="grid" @input="changed" @change="changed">
            <label v-for="field in fields" :key="field.key">{{ t(field.label) }}
              <select v-if="field.options" v-model="form[field.key]" :data-field="field.key" :disabled="busy">
                <option value="">{{ t('请选择') }}</option>
                <option v-for="opt in field.options" :key="opt[0]" :value="opt[0]">{{ t(opt[1]) }}</option>
              </select>
              <input v-else v-model="form[field.key]" :data-field="field.key" :type="field.date ? 'date' : 'text'"
                :disabled="busy || !!selected && ['code','categoryId'].includes(field.key)" />
            </label>
          </div>
        </template>
        <template v-if="!historyId && target">
          <label>{{ t('操作原因') }}<input v-model="reason" data-field="reason" maxlength="500" :disabled="busy" @input="changed" /></label>
          <div class="toolbar">
            <button v-if="editing" data-controlled="save" v-permission="resource + (editing === 'create' ? ':add' : ':edit')" :disabled="busy || !reason.trim()" @click="issue(editing)">{{ t('保存修订') }}</button>
            <template v-else-if="selected">
              <button v-if="!['SUBMITTED','RETIRED'].includes(selected.state)" v-permission="resource + ':edit'" :disabled="busy" @click="edit('revise')">
                {{ t(!category && selected.state === 'STALE' ? '修订失效卡片并重新送审' :
                  ['IN_USE','FULLY_DEPRECIATED'].includes(selected.state) ? '提交后续财务提案' : '新财务修订') }}
              </button>
              <button v-if="!category && canMaintain(selected.state)" v-permission="resource + ':edit'" :disabled="busy" @click="edit('metadata')">{{ t('仅维护位置、保管人和备注') }}</button>
              <button v-if="selected.state === 'DRAFT'" :disabled="busy" @click="inspect">{{ t(category ? '发布预览' : '激活预览') }}</button>
              <button v-if="preview" :disabled="busy || !reason.trim()" v-permission="resource + ':submit'" @click="issue('review')">{{ t('专业复核并送 OA 独立审批') }}</button>
              <button v-if="selected.state === 'SUBMITTED' && !selected.decision" :disabled="busy || !reason.trim()" v-permission="resource + ':review-withdraw'" @click="issue('withdraw')">{{ t('撤回送审') }}</button>
              <button v-if="selected.state === 'SUBMITTED' && selected.decisionId" :disabled="busy || !reason.trim()"
                v-permission="resource + (category ? ':publish' : ':activate')" @click="issue(category ? 'publish' : 'activate')">{{ t(selected.decision === 'APPROVED' ? (category ? '应用批准并发布' : '应用批准并激活') : '应用决定') }}</button>
              <button v-if="category && selected.state === 'PUBLISHED'" :disabled="busy || !reason.trim()" v-permission="resource + ':retire'" @click="issue('retire')">{{ t('退役') }}</button>
            </template>
            <button :disabled="busy" @click="reset">{{ t('取消选择') }}</button>
          </div>
          <aside v-if="preview">
            <b>{{ t('待复核依据，预览不代表授权') }}</b>
            <p v-if="!category">{{ t('原值') }} {{ preview.basis.original }} · {{ t('残值') }} {{ preview.basis.residual }}
              · {{ t('累计') }} {{ preview.basis.accumulated }} · {{ t('净值') }} {{ preview.basis.net }}
              · {{ t('批准起折期') }} {{ preview.basis.startPeriod }}</p>
            <details><summary>{{ t('展开完整政策、版本和原始依据') }}</summary><pre>{{ preview.basis }}</pre></details>
          </aside>
        </template>
      </template>
    </template>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onDeactivated, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { assetDraftApiV1 } from '@/api/fin/asset'
import type { AssetDraftBookV1 } from '@/types/fin/asset'
import { accepts, assetControl, canMaintain, discard, readIntent, remember, sameScope, uuid,
  type Action, type Intent, type Item, type Kind, type Receipt } from './assetControl'
import { assetFields, prepareDraft, editDraft, labels, errors } from './assetControlForm'

const props = defineProps<{ category: boolean }>()
const kind: Kind = props.category ? 'category' : 'card'
const resource = 'fin-asset-' + kind
const { t } = useI18n()
const opened = ref(false), busy = ref(false)
const books = ref<AssetDraftBookV1[]>([]), context = ref('')
const book = computed(() => books.value.find(b => b.contextToken === context.value))
const rows = ref<Item[]>([]), page = ref(1), hasMore = ref(false), historyId = ref<string>()
const target = ref(''), head = ref(''), reason = ref(''), message = ref('')
const form = ref<Record<string, string>>({}), editing = ref<'create' | 'revise' | 'metadata'>()
const fields = computed(() => assetFields(kind, form.value, editing.value === 'metadata'))
const selected = ref<Item>(), pending = ref<Intent>(), receipt = ref<Receipt>()
const preview = ref<Awaited<ReturnType<typeof assetControl.preview>>>()
const locked = computed(() => pending.value?.outcome === 'UNKNOWN')
let sequence = 0
function stateLabel(code?: string) { return code ? t(labels[code] ?? code) : '—' }
function changed() {
  if (pending.value?.outcome === 'ROLLED_BACK') { discard(kind); pending.value = undefined }
}
function reset() {
  ++sequence
  changed()
  busy.value = false
  selected.value = undefined
  preview.value = undefined
  editing.value = undefined
  form.value = {}
  reason.value = target.value = head.value = ''
}
function clearList() {
  reset()
  rows.value = []
  historyId.value = undefined
  hasMore.value = false
  page.value = 1
}
function close() {
  clearList()
  receipt.value = undefined
  opened.value = false
  books.value = []
  context.value = message.value = ''
  pending.value = undefined
}
function authChanged() { close(); readIntent(kind) }
function start() {
  const serial = ++sequence, stamp = identityStamp(), selectedBook = context.value, id = target.value
  busy.value = true
  message.value = ''
  return () => opened.value && serial === sequence && stamp === identityStamp() && selectedBook === context.value && id === target.value
}
async function open() {
  opened.value = true
  pending.value = readIntent(kind)
  const current = start()
  try {
    const response = await assetDraftApiV1.books()
    if (!current()) return
    books.value = response.choices
    if (pending.value) context.value = books.value.find(b => sameScope(b.scope, pending.value?.command.scope))?.contextToken ?? ''
    busy.value = false
  } catch { if (current()) { message.value = '无法读取账套，请核实当前权限'; busy.value = false } }
}
async function changeBook() {
  clearList()
  receipt.value = undefined
  message.value = ''
  if (book.value && !locked.value) await load(1)
}
async function load(n: number, id?: string) {
  if (!book.value) return
  clearList()
  const current = start()
  try {
    const data = await assetControl.list(kind, context.value, n, id)
    if (!current() || !sameScope(data.scope, book.value?.scope) || !Array.isArray(data.items) ||
      data.items.some(r => !uuid(r.id) || !r.rv || id && uuid(r.id) !== uuid(id))) return
    rows.value = data.items
    historyId.value = id
    page.value = n
    hasMore.value = data.hasMore
  } catch { if (current()) message.value = '清单不可用，请核对账套和权限' }
  finally { if (current()) busy.value = false }
}
function select(item: Item) {
  reset()
  selected.value = item
  target.value = item.id
  head.value = item.rv
}
function edit(mode: 'revise' | 'metadata') {
  changed()
  preview.value = undefined
  form.value = editDraft(selected.value!.draft)
  editing.value = mode
}
async function create() {
  reset()
  const current = start()
  try {
    const data = await assetControl.create(kind, context.value)
    if (!current() || !sameScope(data.scope, book.value?.scope) || !uuid(data.id) || !data.expectedHead) return
    busy.value = false
    target.value = data.id
    head.value = data.expectedHead
    editing.value = 'create'
  } catch { if (current()) message.value = '无法建立草稿上下文，请核对权限' }
  finally { if (current()) busy.value = false }
}
async function inspect() {
  preview.value = undefined
  const current = start()
  try {
    const data = await assetControl.preview(kind, context.value, target.value)
    if (current() && uuid(data.id) === uuid(target.value) && head.value === data.rv && data.preview &&
        sameScope(data.basis.scope, book.value?.scope) && uuid(data.basis.rootId) === uuid(target.value)) preview.value = data
  } catch (error) { if (current()) message.value = failure(error).message }
  finally { if (current()) busy.value = false }
}
function issue(action: Action) {
  if (!book.value || busy.value || locked.value || !head.value || !uuid(target.value) || !reason.value.trim()) return
  const row = selected.value
  const prepared = action === 'create' || action === 'revise' ? prepareDraft(kind, form.value) : undefined
  if (prepared?.error) { message.value = prepared.error; return }
  if (action === 'metadata' && !canMaintain(row?.state)) return
  const metadata = action === 'metadata' ? { location: form.value.location ?? null, custodian: form.value.custodian ?? null, remarks: form.value.remarks ?? null } : undefined
  const deciding = action === 'publish' || action === 'activate'
  const command = { id: target.value, commandId: crypto.randomUUID(), scope: book.value.scope, expectedHead: head.value,
    reason: reason.value, draft: prepared?.draft, metadata, preview: action === 'review' ? preview.value?.preview : undefined,
    submissionId: deciding || action === 'withdraw' ? row?.submissionId : undefined, decisionId: deciding ? row?.decisionId : undefined }
  const entry: Intent = { kind, action, command, stamp: identityStamp(), context: context.value, outcome: 'UNKNOWN',
    metadataState: action === 'metadata' ? row?.state : undefined,
    basis: deciding ? row?.basis : preview.value?.basis }
  void send(JSON.parse(JSON.stringify(entry)) as Intent)
}
function failure(error: unknown) {
  const body = (error as { response?: { data?: { message?: string; rolledBack?: boolean } } })?.response?.data
  return { code: body?.message, rolledBack: body?.rolledBack === true, message: errors[body?.message ?? ''] ?? '暂时无法验证结果，请保留原键并核对权限或依据' }
}
function confirm(entry: Intent, value: unknown) {
  if (!accepts(entry, value)) { message.value = '回执与原命令不一致，请保留原键核实'; return }
  discard(kind, entry)
  pending.value = undefined
  receipt.value = value
  clearList()
  if (entry.action === 'activate' && value.state === 'STALE')
    message.value = '旧申请已失效，卡片未激活。请刷新清单，查看原卡片并修订后重新送审'
  else if (entry.kind === 'card' && entry.action === 'revise' && value.state === 'DRAFT')
    message.value = '已保存修订。请刷新清单，由另一名专业人员查看卡片，执行激活预览并重新送审'
  else message.value = '已查到原命令结果，请刷新清单核实当前状态'
}
async function send(entry: Intent) {
  if (busy.value || locked.value || entry.stamp !== identityStamp() || !sameScope(entry.command.scope, book.value?.scope)) return
  const current = start()
  const saved: Intent = { ...entry, context: context.value, outcome: 'UNKNOWN' }
  try { remember(saved); pending.value = saved }
  catch { busy.value = false; message.value = '无法保存恢复记录，未发送请求'; return }
  try {
    const result = await assetControl.write(saved)
    if (current()) confirm(saved, result)
  } catch (e) {
    if (!current()) return
    const err = failure(e)
    message.value = err.message
    if (err.rolledBack) {
      pending.value = { ...saved, outcome: 'ROLLED_BACK' }
      remember(pending.value)
      if (err.code?.includes('STALE')) { preview.value = undefined; head.value = ''; selected.value = undefined }
    }
  } finally { if (current()) busy.value = false }
}
async function recover() {
  const entry = pending.value
  if (!entry || busy.value || !sameScope(book.value?.scope, entry.command.scope)) { message.value = '请选择原命令账套'; return }
  const current = start()
  try {
    const value = await assetControl.original(entry, context.value)
    if (current()) confirm(entry, value)
  } catch { if (current()) message.value = '原结果仍未核实，保留原键，请稍后再查' }
  finally { if (current()) busy.value = false }
}
onMounted(() => window.addEventListener(AUTH_EVENT, authChanged))
onBeforeUnmount(() => { close(); window.removeEventListener(AUTH_EVENT, authChanged) })
onDeactivated(close)
</script>

<style scoped>
.controlled { margin: 14px 0; padding: 16px; background: var(--el-bg-color); border: 1px solid var(--el-border-color); border-radius: 6px; }
header, .toolbar { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
header { justify-content: space-between; }
.grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 230px), 1fr)); gap: 12px; margin: 16px 0; }
label { display: flex; flex-direction: column; gap: 5px; font-size: 13px; }
input, select, button { padding: 8px 10px; border-radius: 4px; border: 1px solid var(--el-border-color); color: inherit; background: var(--el-bg-color); }
button:not(:disabled) { color: var(--el-color-primary); cursor: pointer; }
button:disabled { opacity: .5; }
[role=status], aside { padding: 12px; background: var(--el-fill-color-light); overflow-wrap: anywhere; }
.scroll, pre { overflow: auto; max-height: 340px; }
table { border-collapse: collapse; width: 100%; text-align: left; }
th, td { padding: 9px; border-bottom: 1px solid var(--el-border-color); }
.toolbar, details, aside { margin: 12px 0; }
</style>
