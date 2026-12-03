<template>
  <section v-if="readable" aria-label="有来源的采购申请">
    <button v-if="writable && !open && !pending" type="button" @click="beginDraft">新建采购申请</button>
    <button v-if="pending" type="button" :disabled="busy" @click="refresh">查询原申请</button>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="choices?.dependencies.some(d => d.owner === 'PLAN-PO' && d.availability !== 'AVAILABLE')">计划来源等待同一事务的计划参与者接入。</p>
    <p v-if="draft">申请单 <a :href="'?sourcePrId=' + encodeURIComponent(draft.prId)">{{ draft.prNo }}</a> · {{ draft.documentState === 'DRAFT' ? '草稿' : draft.documentState }} ·
      {{ draft.revision.value.lines.reduce((count, line) => count + line.sourceShares.length, 0) }} 份来源</p>
    <form v-if="open && writable && choices" @submit.prevent="save">
      <fieldset :disabled="busy || !!pending">
        <legend>人工需求来源</legend>
        <label>法人 <select v-model="legal" @change="changeSite"><option value="">请选择</option><option v-for="o in choices.legalEntities" :key="o.key" :value="o.key">{{ o.label }}</option></select></label>
        <label>基地 <select v-model="site" @change="changeSite"><option value="">请选择</option><option v-for="o in choices.sites" :key="o.key" :value="o.key">{{ o.label }}</option></select></label>
        <label>申请日期 <input v-model="day" type="date" required /></label>
        <span v-if="requester">申请人 {{ requester.id }}</span>
        <span v-if="department">申请部门 {{ department.id }}</span>
        <div v-for="(line, i) in lines" :key="line.key" class="source-line">
          <label>物料及用途 <select v-model="line.option" required><option value="">请选择</option><option v-for="o in items" :key="o.optionKey" :value="o.optionKey">{{ o.label }} · {{ o.fieldProjection.value.technicalBasis.purpose }} · {{ o.fieldProjection.value.uomCode }}</option><option v-for="o in unavailable" :key="o.optionKey" disabled>{{ o.label }} · {{ o.reason }}</option></select></label>
          <label>数量 <input v-model="line.quantity" inputmode="decimal" required /></label>
          <label>交期约束 <select v-model="line.constraint"><option value="NONE">无</option><option value="REQUESTED">期望</option><option value="HARD">硬约束</option></select></label>
          <label v-if="line.constraint !== 'NONE'">要求日期 <input v-model="line.date" type="date" required /></label>
          <button type="button" v-if="lines.length > 1" @click="lines.splice(i,1)">删除此行</button>
        </div>
        <button type="button" @click="lines.push(newLine())">添加明细</button>
        <label>备注 <input v-model="remarks" maxlength="500" /></label>
        <button type="submit" :disabled="!ready">保存草稿</button>
        <button type="button" @click="open = false">取消</button>
      </fieldset>
    </form>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { prSources, type PrChoices, type PrDraft, type PrOption, type PrOriginal, type SourceRef } from '@/api/pur/prSources'
import { usePermissionStore } from '@/stores/permission'
import { definitiveRejection } from '@/auth/definitiveRejection'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'

const perm = usePermissionStore()
type Pick = PrOption & { fieldProjection: Extract<PrOption['fieldProjection'],{kind:'VALUE'}>; uomRef: SourceRef; technicalRef: SourceRef; estimateRef: SourceRef }
const choices = ref<PrChoices | null>(null), draft = ref<PrDraft | null>(null), items = ref<Pick[]>([])
const unavailable = ref<{optionKey: string; label: string; reason: string}[]>([])
const readable = computed(() => perm.loaded && perm.has('pur-pr:query'))
const writable = computed(() => readable.value && perm.has('pur-pr:add') && !!choices.value?.capabilities.includes('pur-pr.draft')
  && ['request','source','result'].every(f => choices.value?.readFields.includes(f))
  && ['request','source'].every(f => choices.value?.writeFields.includes(f)))
const open = ref(false), busy = ref(false), message = ref(''), pending = ref('')
const submission = ref('')
const legal = ref(''), site = ref(''), day = ref(''), remarks = ref('')
const requester = ref<SourceRef | null>(null), department = ref<SourceRef | null>(null)
function newLine() { return { key: crypto.randomUUID(), option: '', quantity: '', constraint: 'NONE', date: '' } }
const lines = ref([newLine()])
const ready = computed(() => writable.value && legal.value && site.value && day.value && lines.value.every(l => l.option &&
  /^(0|[1-9]\d{0,12})(\.\d{1,8})?$/.test(l.quantity) && /[1-9]/.test(l.quantity) && (l.constraint === 'NONE' || l.date)))
let generation = 0, retries = 0, timer: ReturnType<typeof setTimeout> | undefined, live = true
const storageKey = () => 'cp6-pur-pr-original:' + identityStamp()
function clearMatch(storage: string, id: string) {
  if (localStorage.getItem(storage) === id) localStorage.removeItem(storage)
  if (storage === storageKey()) pending.value = localStorage.getItem(storage) || ''
}
function valid(n: number) { return live && generation === n && readable.value }
function beginDraft() {
  if (!writable.value || pending.value) return
  submission.value = ''; open.value = true
}
function reset() {
  generation++
  clearTimeout(timer)
  open.value = false; busy.value = false; choices.value = null; draft.value = null; items.value = []; unavailable.value = []
  legal.value = site.value = day.value = remarks.value = message.value = pending.value = submission.value = ''
  lines.value = [newLine()]; requester.value = department.value = null
}
async function show(result: PrOriginal, n: number, storage: string, id: string) {
  if (result.outcome !== 'SUCCEEDED' || !result.resource) { message.value = '原命令尚未确认，仍按原键查询。'; return }
  const row = await prSources.draft(result.resource.id)
  if (!valid(n)) return
  draft.value = row; open.value = false; message.value = ''
  clearMatch(storage, id)
}
async function refresh() {
  clearTimeout(timer)
  const n = ++generation, storage = storageKey()
  if (!perm.loaded) await perm.loadMyActions()
  if (!valid(n)) {
    if (live && generation === n && !perm.loaded)
      timer = setTimeout(refresh,Math.min(30000,1000 * 2 ** Math.min(retries++,5)))
    return
  }
  busy.value = true; pending.value = localStorage.getItem(storage) || ''
  try {
    if (pending.value) {
      const key = pending.value
      draft.value = null
      const reply = await prSources.original(key)
      if (!valid(n)) return
      await show(reply.result, n, storage, key)
    } else {
      const linked = new URLSearchParams(location.search).get('sourcePrId')
      if (linked) {
        const result = await prSources.draft(linked)
        if (!valid(n)) return
        draft.value = result
      }
    }
    if (!valid(n)) return
    const result = await prSources.choices()
    if (!valid(n)) return
    choices.value = result; day.value = result.businessDate || ''; retries = 0
  } catch (error) {
    if (valid(n)) {
      choices.value = null; message.value = '当前无法读取采购来源，正在等待重查。'
      timer = setTimeout(refresh, Math.min(30000, 1000 * 2 ** Math.min(retries++, 5)))
    }
  } finally { if (valid(n)) busy.value = false }
}

async function changeSite() {
  const n = ++generation
  items.value = []; unavailable.value = []; lines.value = [newLine()]; requester.value = department.value = null
  if (!writable.value || !site.value || !legal.value) return
  busy.value = true
  async function lookup(kind: string) {
    const rows: PrOption[] = [], cursors = new Set<string>()
    let cursor: string | null = null
    do {
      const page = await prSources.lookup(kind,legal.value,site.value,cursor)
      if (!valid(n)) return []
      rows.push(...page.items); cursor = page.nextCursor
      if (cursor && cursors.has(cursor)) throw new Error('来源分页已变更。')
      if (cursor) cursors.add(cursor)
    } while (cursor)
    return rows
  }
  try {
    const [options, units, technical, estimates, people, departments] = await Promise.all(
      [lookup('ITEM'),lookup('UOM'),lookup('TECHNICAL_BASIS'),lookup('ESTIMATE_BASIS'),lookup('REQUESTER'),lookup('DEPARTMENT')])
    if (!valid(n)) return
    const eligible = (r: PrOption) => r.availability === 'AVAILABLE' && r.fieldProjection.kind === 'VALUE'
    const byOption = (rows: PrOption[]) => new Map(rows.filter(eligible).map(r => [r.optionKey,r.ownerRef]))
    const uoms = byOption(units), bases = byOption(technical), prices = byOption(estimates)
    items.value = options.flatMap(o => {
      const uomRef = uoms.get(o.optionKey), technicalRef = bases.get(o.optionKey), estimateRef = prices.get(o.optionKey)
      return o.availability === 'AVAILABLE' && o.fieldProjection.kind === 'VALUE' && uomRef && technicalRef && estimateRef
        ? [{ ...o,fieldProjection:o.fieldProjection,uomRef,technicalRef,estimateRef }] : []
    })
    const usable = new Set(items.value.map(o => o.optionKey))
    unavailable.value = options.filter(o => !usable.has(o.optionKey)).map(o => ({ optionKey:o.optionKey,label:o.label,
      reason:o.fieldProjection.kind === 'REDACTED' ? '披露受限' : o.availability === 'STALE' ? '已过期' : '当前不可用' }))
    requester.value = people.find(eligible)?.ownerRef || null; department.value = departments.find(eligible)?.ownerRef || null
    message.value = ''
  } catch {
    if (valid(n)) {
      message.value = '来源选项读取失败，正在等待重查。'
      clearTimeout(timer); timer = setTimeout(changeSite, Math.min(30000, 1000 * 2 ** Math.min(retries++, 5)))
    }
  } finally { if (valid(n)) busy.value = false }
}

async function save() {
  if (!ready.value || busy.value || pending.value) return
  const n = generation, storage = storageKey()
  busy.value = true; message.value = ''; draft.value = null
  const head = { legalEntityKey: legal.value, siteKey: site.value, requestDate: day.value, requesterRef: requester.value, departmentRef: department.value }
  let id = ''
  try {
    const selected = lines.value.map(l => ({ ...l, pick: items.value.find(o => o.optionKey === l.option)! }))
    const resolution = await prSources.resolve({ ...head, lines: selected.map(l => ({ clientLineKey: l.key, itemOptionRef: l.pick.ownerRef,
      uomOptionRef: l.pick.uomRef, technicalOptionRef: l.pick.technicalRef, estimateOptionRef: l.pick.estimateRef,
      purpose: l.pick.fieldProjection.value.technicalBasis.purpose })) })
    if (!valid(n) || !writable.value || resolution.issues.length) return
    const register = () => {
      if (!valid(n) || !writable.value) return
      pending.value = localStorage.getItem(storage) || ''
      if (pending.value) return
      if (!submission.value) submission.value = crypto.randomUUID()
      id = crypto.randomUUID(); localStorage.setItem(storage,id); pending.value = id
    }
    await navigator.locks.request(storage, register)
    if (!id) return
    if (!valid(n) || !writable.value) { clearMatch(storage,id); return }
    const result = await prSources.create({ ...head, schema: 'pur.pr/1.0', commandId: id, manualSubmissionKey: submission.value, remarks: remarks.value || null,
      lines: selected.map(l => { const v = l.pick.fieldProjection.value; return { clientLineKey: l.key, itemKey: v.itemKey,
        quantity: l.quantity, uomCode: v.uomCode, requiredDateConstraint: l.constraint, requiredDate: l.constraint === 'NONE' ? null : l.date,
        purpose: v.technicalBasis.purpose, technicalBasis: v.technicalBasis, estimate: v.estimate, suggestedSupplierRef: v.supplierRef } }) })
      .catch(error => { if (definitiveRejection(error)) clearMatch(storage,id); throw error })
    if (valid(n)) await show(result,n,storage,id)
  } catch {
    if (valid(n)) message.value = pending.value ? '提交结果待确认，请查询原申请。' : '采购来源或填写内容未通过核对。'
  } finally { if (valid(n)) busy.value = false }
}
function changed() { reset(); void refresh() }
function storageChanged(e: StorageEvent) { if (e.key === storageKey()) changed() }
watch(() => [readable.value, perm.has('pur-pr:add')], () => { if (live) changed() }, { flush: 'sync' })
onMounted(() => {
  window.addEventListener(AUTH_EVENT,changed); window.addEventListener('cp6-workspace-authority-changed',changed)
  window.addEventListener('storage',storageChanged); void refresh()
})
onBeforeUnmount(() => {
  live = false; clearTimeout(timer); generation++
  window.removeEventListener(AUTH_EVENT,changed); window.removeEventListener('cp6-workspace-authority-changed',changed)
  window.removeEventListener('storage',storageChanged)
})
</script>

<style scoped>
section { margin: 0 0 1rem; }
fieldset { display: flex; flex-wrap: wrap; align-items: end; gap: .75rem; padding: 1rem; }
label { display: grid; gap: .25rem; }
.source-line { flex-basis: 100%; display: flex; flex-wrap: wrap; gap: .75rem; }
</style>
