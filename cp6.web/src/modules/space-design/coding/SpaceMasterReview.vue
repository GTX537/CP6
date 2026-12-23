<script setup lang="ts">
import { computed, onBeforeUnmount, ref, shallowRef } from 'vue'
import type { MasterProposal } from './masterCommand'

const proposal = shallowRef<MasterProposal>()
const filter = ref('')
const page = ref(0)
const pageSize = 50
let finish: ((value: boolean) => void) | undefined
const names: Record<string, string> = {
  SpaceLocationRevision: '库位', SpaceRackRevision: '货架', SpaceRackLevelRevision: '层格',
  SpaceZoneRevision: '分区', SpaceAisleRevision: '巷道', SpaceElementRevision: '图元',
  'wms-bound': '仓库绑定', 'mapping-reference': '映射引用', 'source-reference': '来源引用',
  'published-reference': '已发布', 'imported-code': '导入编码', 'manual-code': '手工编码', 'adopted-code': '采纳编码',
  'duplicate-code': '编码重复', 'invalid-code': '编码超过 100 字符', 'protected-location': '受保护位置不可覆盖',
}
function describe(raw: string | null | undefined) {
  if (!raw) return '新增'
  const row = JSON.parse(raw)
  const code = row.LocationCode || row.RackCode || row.ZoneCode || row.AisleCode || row.Name
  const coordinates = row.X == null ? '' : `坐标 (${row.X}, ${row.Y}, ${row.Z}) · 旋转 ${row.RotationZ}°`
  const cell = row.ColumnNo ? `列 ${row.ColumnNo} · 层 ${row.LevelNo} · 深 ${row.DepthNo}` : ''
  return [code, coordinates, cell, row.LifecycleState === 2 ? '申请移除' : ''].filter(Boolean).join(' · ') || '查看属性'
}
const rows = computed(() => (proposal.value?.changes ?? []).map(change => ({
  ...change, title: names[change.kind] ?? change.kind, from: describe(change.before), to: describe(change.after),
  reason: [change.published && change.reference !== 'published-reference' ? '已发布' : '',
    change.reference ? names[change.reference] ?? '受保护' : ''].filter(Boolean).join(' · '),
})))
const matches = computed(() => rows.value.filter(row =>
  [row.title, row.logicalId, row.from, row.to, row.reason, row.conflict ? '冲突' : ''].join(' ').toLowerCase()
    .includes(filter.value.trim().toLowerCase())))
const visible = computed(() => matches.value.slice(page.value * pageSize, (page.value + 1) * pageSize))
const conflicts = computed(() => rows.value.filter(x => x.conflict).length)
const references = computed(() => rows.value.filter(x => x.reference).length)
function close(value = false) {
  finish?.(value && conflicts.value === 0)
  finish = undefined
  proposal.value = undefined
}
function review(input: MasterProposal) {
  close()
  filter.value = ''
  page.value = 0
  proposal.value = input
  return new Promise<boolean>(resolve => { finish = resolve })
}
onBeforeUnmount(() => close())
defineExpose({ review, close })
</script>

<template>
  <el-dialog :model-value="!!proposal" title="复核草稿变更" width="min(960px, 94vw)" append-to-body
    :close-on-click-modal="false" @close="close()">
    <template v-if="proposal">
      <p>楼层版本 {{ proposal.baseFloorRevision }} · 内容版本 {{ proposal.baseContentRevision }} · 共 {{ rows.length }} 项。仅保存设计，库存和正式库位不变。</p>
      <p :role="conflicts ? 'alert' : 'status'">
        冲突 {{ conflicts }}（隐藏 {{ conflicts - visible.filter(x => x.conflict).length }}）
        引用 {{ references }}（隐藏 {{ references - visible.filter(x => x.reference).length }}）
        已发布库位 {{ proposal.publishedLocationCount ?? 0 }}（隐藏 {{ (proposal.publishedLocationCount ?? 0) - visible.filter(x => x.published).length }}）
        <span v-if="proposal.publishedLocationCount">申请移除只标记当前草稿，实际停用将在发布时检查。</span>
        <strong v-if="conflicts">有未解决的冲突，整批无法写入。</strong>
      </p>
      <input v-model="filter" type="search" placeholder="按对象、编码、引用或冲突筛选" aria-label="筛选变更" @input="page = 0" />
      <div class="review-list">
        <details v-for="row in visible" :key="row.kind + row.logicalId">
          <summary><b>{{ row.title }}</b> {{ row.from }} → {{ row.to }} <em>{{ row.reason }}</em>
            <strong v-if="row.conflict">{{ names[row.conflict] ?? '存在冲突' }}</strong></summary>
          <small>{{ row.logicalId }}</small>
          <div class="compare"><pre>{{ row.before ? JSON.stringify(JSON.parse(row.before), null, 2) : '新增' }}</pre>
            <pre>{{ JSON.stringify(JSON.parse(row.after), null, 2) }}</pre></div>
        </details>
      </div>
      <nav v-if="matches.length > pageSize">
        <el-button :disabled="!page" @click="page--">上一页</el-button>
        {{ page + 1 }} / {{ Math.ceil(matches.length / pageSize) }}
        <el-button :disabled="(page + 1) * pageSize >= matches.length" @click="page++">下一页</el-button>
      </nav>
    </template>
    <template #footer>
      <el-button @click="close()">返回编辑</el-button>
      <el-button type="primary" :disabled="!!conflicts" @click="close(true)">确认写入全部变更</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
.review-list{max-height:48vh;overflow:auto;margin:12px 0}
details{border-top:1px solid var(--el-border-color);padding:12px 0}
summary{cursor:pointer;line-height:1.8}strong{color:var(--el-color-danger)}em{color:var(--el-color-warning)}
.compare{display:grid;grid-template-columns:1fr 1fr;gap:12px}pre{white-space:pre-wrap;overflow-wrap:anywhere;min-width:0;background:var(--el-fill-color-light);padding:10px}
input{width:100%;padding:10px;border:1px solid var(--el-border-color);border-radius:6px;color:inherit;background:transparent}
nav{display:flex;align-items:center;justify-content:space-between}
</style>
