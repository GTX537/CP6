<template>
  <section aria-label="SPACE 正式目标目录">
    <el-button :loading="loading" @click="load(1)">读取 SPACE 正式目标目录</el-button>
    <el-alert v-if="error" title="当前无法读取完整目标目录。" type="warning" :closable="false" />
    <template v-if="targets">
      <p v-if="targets.length === 0">本页没有正式目标。</p>
      <details v-for="target in targets" :key="target.targetId">
        <summary>目标 {{ target.targetId }} · 版本 {{ target.definition.version }} · {{ target.memberIds.length }} 个成员</summary>
        <dl>
          <dt>Site</dt><dd>{{ target.siteId }}</dd>
          <dt>定义摘要</dt><dd class="target-digest">{{ target.definition.digest }}</dd>
        </dl>
        <ul>
          <li v-for="member in target.members" :key="member.source">
            <span>源 S {{ member.source }}</span>
            <template v-if="member.mapping">
              <span> · 旧锚 B {{ member.mapping.binId }}</span>
              <span> · 候选作业锚 L {{ member.mapping.operationalLocationId }}</span>
              <span> · {{ member.mapping.mode === 'CREATE' ? '计划初始化' : '计划复用原锚' }}</span>
            </template>
            <span v-else> · 映射待核实</span>
          </li>
        </ul>
      </details>
      <el-button v-if="page > 1" :disabled="loading" @click="load(page - 1)">上一页</el-button>
      <el-button v-if="targets.length === 50" :disabled="loading" @click="load(page + 1)">下一页</el-button>
    </template>
  </section>
</template>

<script setup lang="ts">
import { ref, watch } from 'vue'
import http from '@/api/http'
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import { masterUuid } from '@/types/wms/warehouseOwner'
import type { WmsApi } from '@/types/wms/wms'

type Mapping = {
  sourceLocationId: string
  binId: string
  operationalLocationId: string
  mode: 'CREATE' | 'REUSE_EXISTING'
}
type Definition = {
  warehouseId: string
  targetId: string
  siteId: string
  definition: { owner: string; id: string; version: string; digest: string }
  memberIds: string[]
  mappings: Mapping[]
  sourceContract: 'SPACE.LOCATION'
  admissionGrant: false
}
type TargetRow = Definition & { members: { source: string; mapping: Mapping | null | undefined }[] }

const props = defineProps<{ warehouseId: string }>()
const targets = ref<TargetRow[] | null>(null)
const page = ref(1)
const loading = ref(false)
const error = ref(false)
let sequence = 0
const intent = useOperationsIntent(clear)

function clear() {
  sequence++
  targets.value = null
  page.value = 1
  loading.value = false
  error.value = false
}

watch(() => props.warehouseId, clear, { flush: 'sync' })

function targetRow(target: Definition): TargetRow {
  const bySource = new Map<string, Mapping | null>()
  for (const mapping of target.mappings) {
    const id = mapping.sourceLocationId.toLowerCase()
    bySource.set(id, bySource.has(id) ? null : mapping)
  }
  return { ...target, members: target.memberIds.map(source => ({ source, mapping: bySource.get(source.toLowerCase()) })) }
}

function validRow(row: Definition, warehouse: string): boolean {
  if (!row || !masterUuid(row.warehouseId) || row.warehouseId.toLowerCase() !== warehouse.toLowerCase()
    || !masterUuid(row.targetId) || !masterUuid(row.siteId) || row.sourceContract !== 'SPACE.LOCATION'
    || row.admissionGrant !== false || !row.definition || row.definition.owner !== 'Main.Wms.SpaceTargetDefinition.v1'
    || !masterUuid(row.definition.id) || row.definition.id.toLowerCase() !== row.targetId.toLowerCase()
    || typeof row.definition.version !== 'string' || !/^[1-9]\d*$/.test(row.definition.version)
    || typeof row.definition.digest !== 'string' || !/^[0-9a-f]{64}$/.test(row.definition.digest)
    || !Array.isArray(row.memberIds) || !row.memberIds.length || !row.memberIds.every(masterUuid) || !Array.isArray(row.mappings))
    return false
  const members = new Set(row.memberIds.map(id => id.toLowerCase()))
  return members.size === row.memberIds.length && row.mappings.every(mapping =>
    mapping && masterUuid(mapping.sourceLocationId) && masterUuid(mapping.binId) && masterUuid(mapping.operationalLocationId)
    && members.has(mapping.sourceLocationId.toLowerCase())
    && mapping.sourceLocationId.toLowerCase() === mapping.binId.toLowerCase()
    && (mapping.mode === 'CREATE' || mapping.mode === 'REUSE_EXISTING'))
}

async function load(requestedPage: number) {
  const warehouse = props.warehouseId
  if (!masterUuid(warehouse)) return
  const request = intent.capture()
  const number = ++sequence
  const current = () => intent.current(request) && number === sequence && props.warehouseId === warehouse
  loading.value = true
  error.value = false
  try {
    const response = await http.get<unknown, WmsApi<Definition[]>>(
      `/wms/warehouse/${encodeURIComponent(warehouse)}/space-targets-v1`, { params: { page: requestedPage } },
    )
    if (!current()) return
    const rows = response.data
    if (response.code !== 0 || !Array.isArray(rows) || rows.length > 50 || !rows.every(row => validRow(row, warehouse))
      || new Set(rows.map(row => row.targetId.toLowerCase())).size !== rows.length)
      throw new Error('SPACE_TARGET_RESPONSE_INVALID')
    targets.value = rows.map(targetRow)
    page.value = requestedPage
  } catch {
    if (!current()) return
    targets.value = null
    error.value = true
  } finally {
    if (current()) loading.value = false
  }
}
</script>

<style scoped>
section { margin-block: 0.75rem; }
details { padding-block: 0.3rem; }
.target-digest { overflow-wrap: anywhere; }
</style>
