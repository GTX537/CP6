<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { identityStamp } from '@/auth/identity'
import { designExcelCadMatchApi as api, type ImportPreview, type MatchPage, type ImportReview } from '@/api/space/designExcelCadMatch'
import { matchesLookup, normalizedId, reviewable, reviewError, samePreview, type PendingReview } from './importReview'

const props = defineProps<{ page: MatchPage, proof: ImportPreview, readOnly: boolean }>()
const emit = defineEmits<{ open: [job: string], refresh: [] }>()
const decision = ref<ImportReview['decision']>('Correct')
const selected = ref('')
const reason = ref('')
const x = ref<number>()
const y = ref<number>()
const busy = ref(false)
const notice = ref('')
const pending = ref<PendingReview>()
const unregistered = ref(false)
const retryable = ref(false)
const registered = ref('')
const row = computed(() => props.page.rows?.find(r => r.excelRowId === selected.value))
const coordinates = computed(() => props.proof.coordinates)
const editable = computed(() => !props.readOnly && reviewable(props.page) && !pending.value && !registered.value)
const successor = computed(() => registered.value || props.proof.successorJobId)
const units: Record<string, string> = { Millimeter: '毫米', Centimeter: '厘米', Meter: '米', Inch: '英寸', Foot: '英尺' }
const actions = { Correct: '校正', Accept: '接受', Reject: '拒绝' }
const storageError = '无法保存或读取本机审核记录，请恢复浏览器存储后刷新原作业。'
const lockError = '本窗口无法取得浏览器锁，请在支持锁的浏览器中打开，或等待另一窗口完成。'
const queryError = '审核结果尚未核实，请保留原编号并重新查询。'
let generation = 0
let stamp = ''
let slot = ''
let live = true

watch(row, value => {
  x.value = value?.values?.xMillimeters
  y.value = value?.values?.yMillimeters
  reason.value = ''
})
function current(n: number) {
  return live && generation === n && stamp === identityStamp()
}
function restore() {
  const n = ++generation
  unregistered.value = false
  busy.value = false
  notice.value = ''
  pending.value = undefined
  registered.value = ''
  selected.value = ''
  try {
    stamp = identityStamp()
    slot = JSON.stringify(['space-import-review/1', stamp, normalizedId(props.page.modelVersionId), normalizedId(props.page.jobId)])
    const saved = localStorage.getItem(slot)
    if (!saved) return
    const record = JSON.parse(saved) as PendingReview
    if (record.stamp !== stamp || !samePreview(props.page, record)) throw new Error()
    pending.value = record
    void lookup(record, n)
  } catch { notice.value = storageError }
}
function changed(event: StorageEvent) {
  if (event.key === slot) restore()
}
onMounted(() => { window.addEventListener('storage', changed); restore() })
watch(() => props.page, restore)
onBeforeUnmount(() => { live = false; window.removeEventListener('storage', changed) })

async function locked(action: () => Promise<void>) {
  if (!navigator.locks) { notice.value = lockError; return }
  const n = generation
  try {
    await navigator.locks.request(slot, { ifAvailable: true }, async lock => {
      if (!current(n)) return
      if (!lock) { notice.value = lockError; return }
      await action()
    })
  } catch { if (current(n)) notice.value = storageError }
}
async function check(record: PendingReview, n: number) {
  const data = await api.lookup(record.version, record.body.review.parentJobId, record.key)
  if (!current(n) || !samePreview(props.page, record) || !matchesLookup(record, data)) throw new Error()
  return data
}
async function lookup(record: PendingReview, n: number, held = false) {
  try {
    const data = await check(record, n)
    if (data.state !== 'REGISTERED') {
      unregistered.value = true
      retryable.value = data.state === 'UNREGISTERED'
      notice.value = data.state === 'REJECTED'
        ? '未登记。来源已变化或已有后续预览，请核实后结束本次审核。'
        : '尚未查到受理记录。可按原编号重试，或再次核实后结束。'
      return
    }
    registered.value = data.jobId!
    notice.value = '已核实审核记录，可查看后续预览。'
    const clear = async () => {
      if (!current(n) || localStorage.getItem(slot) !== JSON.stringify(record)) return
      localStorage.removeItem(slot)
      pending.value = undefined
    }
    if (held) await clear()
    else await locked(clear)
  } catch {
    if (current(n)) {
      retryable.value = false
      notice.value = queryError
    }
  }
}

async function submit(retry = false) {
  const n = generation
  const old = pending.value
  if (busy.value || props.readOnly || (retry ? !old || !unregistered.value || !retryable.value : !editable.value)) return
  const selectedRow = row.value
  if (!retry && (!selectedRow?.excelRowId || !selectedRow.matchEvidenceSha256 || !selectedRow.values ||
      !reason.value.trim() || (decision.value === 'Correct' &&
        (!Number.isInteger(x.value) || !Number.isInteger(y.value))))) {
    notice.value = '请选择原行，填写理由和完整的整数毫米坐标。'
    return
  }
  busy.value = true
  await locked(async () => {
    const page = props.page
    const correction = decision.value === 'Correct' ? { xMillimeters: x.value, yMillimeters: y.value } : {}
    const record: PendingReview = old ?? {
      stamp, key: crypto.randomUUID(), version: page.modelVersionId!, before: selectedRow!.values!,
      body: { excelSourceId: page.excelSourceId, preflightJobId: page.preflightJobId, cadSourceId: page.cadSourceId,
        cadParseJobId: page.cadParseJobId, floorLogicalId: page.floorLogicalId,
        expectedContentRevision: page.expectedContentRevision,
        review: { parentJobId: page.jobId!, artifactPayloadSha256: page.artifactPayloadSha256!,
          excelRowId: selectedRow!.excelRowId!, matchEvidenceSha256: selectedRow!.matchEvidenceSha256!,
          decision: decision.value, reason: reason.value.trim(), ...correction } },
    }
    const saved = old ? JSON.stringify(old) : null
    if (localStorage.getItem(slot) !== saved) { restore(); return }
    try {
      const fresh = await api.get(record.version, record.body.review.parentJobId, { limit: 1 })
      if (!current(n)) return
      if (!samePreview(fresh, record) || !reviewable(fresh) || props.readOnly) {
        notice.value = '预览已变化，请刷新原作业。'
        if (old) await lookup(old, n, true)
        return
      }
      if (old && (await check(old, n)).state !== 'UNREGISTERED') { await lookup(old, n, true); return }
    } catch { if (current(n)) notice.value = '无法核对当前预览，本次未发送。请刷新后再试。'; return }
    if (!current(n) || localStorage.getItem(slot) !== saved) return
    localStorage.setItem(slot, JSON.stringify(record))
    pending.value = record
    unregistered.value = false
    let rejection = ''
    try {
      await api.start(record.version, record.body, record.key)
    } catch (error) {
      rejection = reviewError(error)
    }
    // 确认受理只认原编号查回。迟到的成功与拒绝都不更新新一页。
    if (current(n)) await lookup(record, n, true)
    if (current(n) && rejection && !registered.value) notice.value = rejection + notice.value
  })
  if (current(n)) busy.value = false
}

async function endReview() {
  const record = pending.value
  const n = generation
  if (!record || !unregistered.value || !window.confirm('重新核实未登记后，结束本次审核？')) return
  await locked(async () => {
    try {
      if ((await check(record, n)).state === 'REGISTERED') { await lookup(record, n, true); return }
      if (!current(n) || localStorage.getItem(slot) !== JSON.stringify(record)) return
      localStorage.removeItem(slot)
      restore()
      emit('refresh')
    } catch { if (current(n)) notice.value = queryError }
  })
}

async function download(file: string, name: string) {
  const n = generation
  try {
    const blob = await api.download(props.page.modelVersionId!, props.page.jobId!, file)
    if (!current(n) || !(blob instanceof Blob)) return
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = name
    link.click()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
  } catch { if (current(n)) emit('refresh') }
}
</script>

<template>
  <section class="import" aria-label="来源与人工审核">
    <div v-if="proof.providerStatus !== 'QUALIFIED'" class="warning">
      CAD 提供方能力或许可未核实，仅供审阅，不能确认写入。
    </div>
    <div>工作簿共 {{ proof.memberCount }} 行 · 原始问题 {{ proof.findingCount ?? '未知' }} 项
      · 设计修订 {{ page.expectedContentRevision }} · 提供方 {{ proof.providerKey || '未知' }} {{ proof.providerVersion }}</div>
    <details v-for="source in [proof.excel, proof.cad]" :key="source.fileId">
      <summary>{{ source.originalName }} · {{ source.parserVersion }} · 映射版本 {{ source.mappingProfileVersion }}</summary>
      <p>文件 {{ source.fileId }} · SHA-256 {{ source.sha256 }}</p>
      <p>作业 {{ source.jobId }} · 执行记录 {{ source.attemptId }}</p>
      <p>映射 {{ source.mappingProfileId }} · {{ source.mappingDefinitionSha256 }}</p>
      <el-button @click="download(source.fileId, source.originalName)">下载原文件</el-button>
    </details>
    <div>
      <span v-if="coordinates.detectedUnit === 'Unknown'">原图未声明单位 · </span>
      <span v-else>原图单位 {{ units[coordinates.detectedUnit] || '未知' }} · </span>
      人工确认单位 {{ units[coordinates.confirmedUnit] || '未知' }} · 每单位 {{ coordinates.confirmedScaleToMillimeters ?? '未知' }} 毫米
      · 轴向 {{ coordinates.targetFloor?.coordinateSystem || '未知' }} · 旋转 {{ coordinates.rotationZDegrees ?? '未知' }}°</div>
    <details>
      <summary>查看坐标变换及完整制品</summary>
      <p v-if="coordinates.sourceBounds">原图边界（原始坐标）
        ({{ coordinates.sourceBounds.minX }}, {{ coordinates.sourceBounds.minY }}) 至
        ({{ coordinates.sourceBounds.maxX }}, {{ coordinates.sourceBounds.maxY }})</p>
      <p>原图原点 {{ coordinates.sourceOriginInSourceUnits }} · 楼层原点（毫米） {{ coordinates.floorOriginMillimeters }}</p>
      <p>变换矩阵 {{ coordinates.sourceToFloorTransform }} · {{ coordinates.transformSha256 }}</p>
      <el-button @click="download(proof.cadArtifactFileId, 'cad-preview.json')">下载原图候选</el-button>
      <el-button @click="download(proof.artifactFileId, 'match-preview.json')">下载完整预览</el-button>
    </details>
    <details v-if="proof.reviews?.length" open>
      <summary>审核历史（{{ proof.reviews.length }}）</summary>
      <p v-for="review in proof.reviews" :key="review.parentJobId">
        {{ review.excelRowId }} · {{ actions[review.decision] }} · {{ review.actorId }} · {{ review.reviewedAtUtc }}
        <br>（{{ review.before.xMillimeters }}, {{ review.before.yMillimeters }}）→
        （{{ review.after.xMillimeters }}, {{ review.after.yMillimeters }}）毫米 · {{ review.reason }}
      </p>
    </details>
    <el-button v-if="successor" data-test="open-successor" @click="emit('open', successor)">查看后续预览</el-button>
    <fieldset v-if="editable" :disabled="busy">
      <legend>人工审核 · 仅重新预览</legend>
      <select v-model="selected" aria-label="审核原行">
        <option value="">选择本页原行</option>
        <option v-for="r in page.rows" :key="r.excelRowId" :value="r.excelRowId">
          {{ r.sourceSheet }} 第 {{ r.rowNumber }} 行 · {{ r.values?.rackCode }}
        </option>
      </select>
      <select v-model="decision" aria-label="审核选择">
        <option v-for="(label, code) in actions" :key="code" :value="code">{{ label }}</option>
      </select>
      <template v-if="decision === 'Correct'">
        <label>X（毫米）<input v-model.number="x" type="number" step="1" aria-label="校正 X"></label>
        <label>Y（毫米）<input v-model.number="y" type="number" step="1" aria-label="校正 Y"></label>
      </template>
      <input v-model="reason" maxlength="500" placeholder="填写理由" aria-label="审核理由">
      <el-button :disabled="busy" data-test="review" @click="submit()">保留原件并重新预览</el-button>
    </fieldset>
    <div v-if="pending">
      审核编号 {{ pending.key }}
      <el-button @click="lookup(pending, generation)">查回审核记录</el-button>
      <el-button v-if="unregistered && retryable && !successor" :disabled="busy || readOnly" @click="submit(true)">原编号重试</el-button>
      <el-button v-if="unregistered" :disabled="busy" @click="endReview">核实后结束</el-button>
    </div>
    <div v-if="notice" role="status">{{ notice }}</div>
  </section>
</template>

<style scoped>
.import { display: grid; gap: 8px; overflow-wrap: anywhere; line-height: 1.6; }
.warning { color: var(--el-color-warning-dark-2); font-weight: 600; }
summary { cursor: pointer; }
fieldset { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; min-width: 0; border: 1px solid var(--el-border-color); }
select, input { max-width: 100%; min-height: 38px; padding: 6px; border: 1px solid var(--el-border-color); border-radius: 4px; }
input[type=number] { width: 108px; }
</style>
