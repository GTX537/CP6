<template>
  <section v-if="can('view')" class="work">
    <header>
      <h2>现场作业</h2>
      <label><input v-model="openOnly" type="checkbox" :disabled="busy" @change="load(1)"> 本人及未派的开放任务</label>
      <button :disabled="busy" @click="load(page)">刷新</button>
    </header>
    <p>领取和扫码请使用已登记的原生设备。现场指令不扣减库存，网关回执不证明已出纸。</p>
    <p v-if="message" role="status">{{ message }}</p>
    <aside v-if="pending">
      <code>{{ pending.body.operationId }}</code>
      <template v-if="pending.state === 'RETRY'">
        <span v-if="pending.reason === 'FILE_CONTENT_NOT_AVAILABLE'" role="status">
          {{ t('文件内容暂不可用，操作已回滚。限制解除后可按原意图重试。') }}
        </span>
        <button data-work-retry :disabled="busy" @click="submit(pending.body)">按原意图重试</button>
        <button :disabled="busy" @click="clearDraft">放弃已回滚的草稿</button>
      </template>
      <button v-else data-work-recover :disabled="busy" @click="recover">按原键查询</button>
    </aside>
    <output v-if="receipt">
      原操作 {{ receipt.operationId }} · {{ receipt.outcome }} · 任务 {{ receipt.task.id }}
      <span v-if="receipt.copy"> · 副本 {{ receipt.copy.copyId }} · {{ receipt.copy.status }}</span>
    </output>
    <fieldset :disabled="busy || !!pending">
      <details v-if="can('add')">
        <summary>新建作业指令</summary>
        <form @submit.prevent="create">
          <label>类型<select v-model="draft.kind"><option>MOVE</option><option v-if="can('label-print')">LABEL</option></select></label>
          <label>仓库<input v-model="draft.warehouseCd" required></label>
          <label>起点<input v-model="draft.from" required></label>
          <label>终点<input v-model="draft.to" required></label>
          <template v-if="draft.kind === 'MOVE'">
            <label>品目<input v-model="draft.product" required></label>
            <label>指令数量<input v-model="draft.quantity" inputmode="decimal" required></label>
            <label>单位<input v-model="draft.uom" required></label>
          </template>
          <template v-else>
            <label>标签创建原键<input v-model="draft.labelOperationId" required></label>
            <label>用途<input v-model="draft.purpose" required></label>
          </template>
          <button>登记</button>
        </form>
      </details>
      <div class="scroll">
        <table>
          <thead><tr><th>任务 / 来源行</th><th>仓库 / 路线</th><th>状态 / 代次</th><th>来源同步 / 打印</th><th>作业管理</th></tr></thead>
          <tbody>
            <tr v-for="row in rows" :key="row.id">
              <td>{{ row.source.kind }} · {{ row.assignedTo || '未分派' }}<br><code>{{ row.id }}</code><br><code>{{ row.source.sourceLine }}</code></td>
              <td>{{ row.source.warehouseCd }} · {{ row.source.from }} → {{ row.source.to }}<br>{{ row.source.product }} {{ row.source.quantity }} {{ row.source.uom }}</td>
              <td>{{ row.status }} · {{ row.executionVersion }}</td>
              <td>{{ row.sourceSyncStatus }}<div v-if="row.print">{{ row.print.jobNo }}<br>网关 {{ row.print.gateway }}<br>实物 {{ row.print.physical }}</div></td>
              <td>
                <form v-if="can('assign') && row.status === 'PENDING'" @submit.prevent="act(row, 'assign')">
                  <input v-model="values[row.id]" data-work-assignee aria-label="执行人账号" placeholder="执行人账号" required>
                  <button data-work-assign type="button" @click="act(row, 'assign')">分派</button>
                </form>
                <form v-if="can('pause') && row.status === 'IN_PROGRESS'" @submit.prevent="act(row, 'pause')">
                  <input v-model="values[row.id]" aria-label="暂停原因" placeholder="暂停原因" required><button>暂停</button>
                </form>
                <button v-if="can('assign') && editable(row)" @click="openCopy(row)">任务资料</button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <footer>
        <button :disabled="page === 1" @click="load(page - 1)">上一页</button>第 {{ page }} 页
        <button :disabled="rows.length < 50" @click="load(page + 1)">下一页</button>
      </footer>
      <form v-if="selected" @submit.prevent="copy">
        <strong>任务 {{ selected.id }}</strong>
        <select v-model="mode" aria-label="副本操作"><option value="adopt-copy">采用</option><option value="replace-copy">替换并封止原副本</option><option value="seal-copy">封止</option></select>
        <label v-if="mode !== 'adopt-copy'">原副本 ID<input v-model="previous" required></label>
        <label v-if="mode !== 'seal-copy'">新文件 ID<input v-model="fileId" required></label>
        <button>核对并提交</button><button type="button" @click="openCopy()">关闭</button>
      </form>
    </fieldset>
  </section>
</template>

<script setup lang="ts">
import { onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import http from '@/api/http'
import { fileContentApi } from '@/api/pub/fileContent'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { matchesFile, matchesWorkReceipt, workId, type WorkTask, type WorkCommand, type WorkReceipt } from './mobileWork'

const root = '/v2/wms/tasks/work-tasks', storage = 'cp6.mobile.work.v3'
const { t } = useI18n()
const permission = usePermissionStore()
const can = (action: string) => permission.loaded && permission.has('wms-mobile:' + action)
const editable = (row: WorkTask) => ['PENDING', 'CLAIMED', 'IN_PROGRESS', 'PAUSED'].includes(row.status)
const rows = ref<WorkTask[]>([]), page = ref(1), openOnly = ref(true)
const receipt = ref<WorkReceipt>(), message = ref(''), busy = ref(false)
const values = ref<Record<string, string>>({})
const selected = ref<WorkTask>(), previous = ref(''), fileId = ref('')
const mode = ref<'adopt-copy' | 'replace-copy' | 'seal-copy'>('adopt-copy')
const blank = () => ({ kind: 'MOVE' as 'MOVE' | 'LABEL', warehouseCd: '', from: '', to: '', product: '', quantity: '', uom: '', purpose: '', labelOperationId: '' })
const draft = reactive(blank())
type Recovery = { stamp: string; state: 'UNKNOWN' | 'RETRY'; body: WorkCommand; reason?: 'FILE_CONTENT_NOT_AVAILABLE' }
const pending = ref<Recovery>()
let stamp = identityStamp(), sequence = 0, alive = true
const current = (ticket: number) => alive && ticket === sequence && identityStamp() === stamp && can('view')
const command = (action: WorkCommand['action']): WorkCommand => ({ action, operationId: crypto.randomUUID(), contract: 'S1-WMS-MOBILE-3' })
const target = (row: WorkTask) => ({ taskId: row.id, expectedTag: row.tag, executionId: row.executionId, executionVersion: row.executionVersion })

function openCopy(row?: WorkTask) {
  selected.value = row
  previous.value = fileId.value = ''
  mode.value = 'adopt-copy'
}
function clearDraft() {
  sessionStorage.removeItem(storage)
  pending.value = undefined
  values.value = {}
  openCopy()
  Object.assign(draft, blank())
}
function reset() {
  sequence++
  busy.value = false
  rows.value = []
  receipt.value = undefined
  message.value = ''
  if (stamp !== identityStamp()) { stamp = identityStamp(); clearDraft() }
}
function changed() { if (stamp !== identityStamp()) reset() }
watch(() => can('view'), allowed => { if (!allowed) reset() })
async function load(next: number) {
  if (!can('view') || busy.value) return
  const ticket = ++sequence
  rows.value = []
  openCopy()
  values.value = {}
  try {
    const result = await http.get<unknown, WorkTask[]>(root, { params: { page: next, openOnly: openOnly.value } })
    if (!current(ticket)) return
    if (!Array.isArray(result)) throw new Error()
    rows.value = result
    page.value = next
  } catch {
    if (current(ticket)) { receipt.value = undefined; message.value = t('无法读取当前范围的作业，请刷新。') }
  }
}
function persist(body: WorkCommand, state: Recovery['state'], reason?: Recovery['reason']) {
  const next = { stamp, state, body, reason }
  sessionStorage.setItem(storage, JSON.stringify(next))
  pending.value = next
}
async function exchange(body: WorkCommand, query: boolean) {
  if (busy.value || stamp !== identityStamp() || !can('view')) return
  const ticket = ++sequence
  busy.value = true
  message.value = ''
  receipt.value = undefined
  try {
    if (!query) persist(body, 'UNKNOWN')
    const result = query ? await http.get<unknown, WorkReceipt>(root + '/operations/' + body.operationId)
      : await http.post<unknown, WorkReceipt>(root + (body.taskId ? '/' + body.taskId : ''), body)
    if (!current(ticket)) return
    if (!matchesWorkReceipt(body, result)) { message.value = t('回执与原意图不符，请按原键查询。'); return }
    clearDraft()
    receipt.value = result
    busy.value = false
    await load(page.value)
  } catch (error: any) {
    if (!current(ticket)) return
    const status = error?.response?.status, code = error?.response?.data?.message
    if (!query && status === 409 && code === 'FILE_CONTENT_NOT_AVAILABLE'
        && (body.action === 'adopt-copy' || body.action === 'replace-copy')) {
      persist(body, 'RETRY', code)
    } else if (!query && ((status === 503 && code === 'TECHNICAL_RETRY') || (status === 409 && ['WORK_PAUSED', 'LOCATION_OPERATION_BLOCKED'].includes(code)))) {
      persist(body, 'RETRY')
      message.value = t('操作已回滚。限制解除后可按原意图重试。')
    } else if (!query && (status === 400 || status === 409 && ['WORK_STALE', 'WORK_CLOSED', 'WORK_SOURCE_ALREADY_BOUND', 'WORK_FILE_CHANGED', 'WORK_COPY_CHANGED', 'WORK_COPY_ID_USED', 'WORK_NOT_PENDING'].includes(code))) {
      clearDraft()
      message.value = t('操作未写入。请刷新并核对任务版本、来源及输入。')
    } else if (!query && status === 409 && code === 'WORK_QUERY_ORIGINAL_ONLY') {
      // 此次管理命令明确未写入。未决的是原作业，不能拿管理命令的键去查打印。
      clearDraft()
      message.value = t('操作未写入。请先核查原打印作业或原完成命令，确认结果前请勿重发。')
    } else if (!query && status === 409 && code === 'WORK_OPERATION_CONFLICT') {
      message.value = t('该键已有不同的命令，请核对原回执。')
    } else {
      message.value = t('结果未确认。只可查询原键，请勿重新提交。')
    }
  } finally { if (current(ticket)) busy.value = false }
}
function submit(body: WorkCommand) {
  if (pending.value && (pending.value.state !== 'RETRY' || pending.value.body !== body)) return
  if (!can(body.action === 'create' ? 'add' : body.copy ? 'assign' : body.action)) return
  return exchange(body, false)
}
function recover() { if (pending.value) return exchange(pending.value.body, true) }
function create() {
  const { kind, warehouseCd, from, to, product, quantity, uom, labelOperationId, purpose } = draft
  return submit({ ...command('create'), source: { kind, warehouseCd, from, to, scopeVersion: '1', sourceLine: crypto.randomUUID(),
    ...(kind === 'MOVE' ? { product, quantity, uom } : { labelOperationId, purpose }) } })
}
function act(row: WorkTask, action: 'assign' | 'pause') {
  const value = values.value[row.id]?.trim()
  if (!value) return
  return submit({ ...command(action), ...target(row), ...(action === 'assign' ? { assignedTo: value } : { reason: value }) })
}
async function copy() {
  const row = selected.value, action = mode.value, prior = workId(previous.value), id = workId(fileId.value)
  if (!row || busy.value || pending.value || !can('assign')) return
  if ((action !== 'adopt-copy' && !prior) || (action !== 'seal-copy' && !id)) { message.value = t('请填写有效的标识。'); return }
  const ticket = ++sequence
  busy.value = true
  try {
    const existing = action === 'seal-copy' ? await http.get<unknown, WorkReceipt['copy']>(root + '/' + row.id + '/copies/' + prior) : undefined
    const content = existing ? existing.content : (await fileContentApi.read(id!)).data.contentRef
    if (!current(ticket) || row !== selected.value || action !== mode.value) return
    if (!matchesFile(content, content) || (existing ? workId(existing.taskId) !== row.id || workId(existing.copyId) !== prior : workId(content.id) !== id)) throw new Error()
    busy.value = false
    await submit({ ...command(action), ...target(row), copy: { content, copyId: action === 'seal-copy' ? prior! : crypto.randomUUID(),
      replaces: action === 'replace-copy' ? prior : undefined } })
  } catch { if (current(ticket)) message.value = t('无法核实文件或任务副本，请检查原件和权限。') }
  finally { if (current(ticket)) busy.value = false }
}
onMounted(() => {
  window.addEventListener(AUTH_EVENT, changed)
  window.addEventListener('storage', changed)
  const raw = sessionStorage.getItem(storage)
  if (raw) {
    try {
      const record: Recovery = JSON.parse(raw)
      if (record.stamp !== stamp) clearDraft()
      else if (workId(record.body.operationId) && record.body.contract === 'S1-WMS-MOBILE-3') pending.value = record
      else throw new Error()
    } catch { busy.value = true; message.value = t('恢复记录损坏，请联系管理员核查原键。'); return }
  }
  if (pending.value?.state === 'UNKNOWN') void recover()
  else void load(1)
})
onBeforeUnmount(() => {
  alive = false
  sequence++
  window.removeEventListener(AUTH_EVENT, changed)
  window.removeEventListener('storage', changed)
})
</script>

<style scoped>
.work { padding: 18px; margin-bottom: 16px; background: var(--el-bg-color); border: 1px solid var(--el-border-color); border-radius: 6px; }
header, footer, form, aside { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
h2 { margin: 0 auto 0 0; font-size: 18px; }
p, output { font-size: 14px; color: var(--el-text-color-secondary); }
p[role=status], aside { color: var(--el-color-warning-dark-2); }
fieldset { padding: 0; border: 0; min-width: 0; }
.scroll { overflow: auto; margin: 12px 0; }
table { border-collapse: collapse; text-align: left; width: 100%; font-size: 14px; }
th, td { padding: 10px; border-bottom: 1px solid var(--el-border-color-lighter); line-height: 1.6; }
th { background: var(--el-fill-color-light); }
summary, button { cursor: pointer; color: var(--el-color-primary); }
input, select, button { padding: 6px; border: 1px solid var(--el-border-color); border-radius: 4px; background: var(--el-bg-color); color: inherit; }
button:disabled { opacity: .55; cursor: default; }
form { margin: 6px 0; }
footer { justify-content: flex-end; font-size: 13px; }
</style>
