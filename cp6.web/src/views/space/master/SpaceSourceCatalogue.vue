<template>
  <el-drawer v-if="selected" :model-value="true" title="位置来源与 WMS 映射" size="min(640px, 100%)" @close="close">
    <div class="source-catalogue" aria-live="polite">
      <p v-if="busy">正在读取站点位置…</p>
      <p v-if="error" role="alert">{{ error }}</p>
      <template v-if="data">
        <h3>{{ data.siteCode }}</h3>
        <p>旧仓库编码 <code>{{ data.legacyWarehouseCode }}</code>
          （{{ data.warehouseOrigin === 'SITE_CODE_FALLBACK' ? '旧规则回退到站点编码' : '站点原字段 WarehouseCd' }}）</p>
        <p>法人范围未证。这里可查看设计和历史映射，不能据此发布或变更库存。</p>
        <p v-if="!data.items.length">该站点暂未查到有明确楼层归属的位置。</p>
        <article v-for="item in data.items" :key="item.sourceLocationId">
          <div class="summary">
            <strong>{{ item.floorCode }} · {{ item.locationCode || '未编码' }}</strong>
            <el-tag :type="item.mappingState === 'RECORDED' ? 'info' : 'warning'">{{ states[item.mappingState] }}</el-tag>
          </div>
          <p v-if="item.locationCode && [...item.locationCode].length > 30" class="notice">
            源编码超过 30 个字符，正式作业码需 WMS 批准。
          </p>
          <p>源位置修订 {{ item.sourceLocationRevision ?? '未证' }} · 旧发布号 {{ item.publishVersion }}
            · {{ ['草稿', '已发布，编码受保护', '已停用'][item.status] ?? '状态未证' }}</p>
          <dl>
            <dt>源 S</dt><dd>{{ item.sourceLocationId }}</dd>
            <dt>原生版本</dt><dd>{{ item.nativeVersion ?? '未登记' }}</dd>
            <template v-if="item.invalidNative != null"><dt>非法原值</dt><dd><code>{{ JSON.stringify(item.invalidNative) }}</code></dd></template>
            <dt>并发标记</dt><dd>{{ item.nativeEtag }}</dd>
            <template v-if="item.nativeLocator"><dt>原件定位</dt><dd>{{ item.nativeLocator }}</dd></template>
            <template v-if="item.mapping">
              <dt>正式仓库</dt><dd>{{ item.mapping.warehouseId }}</dd>
              <dt>目标</dt><dd>{{ item.mapping.targetId }}</dd>
              <dt>旧锚 B</dt><dd>{{ item.mapping.binId }}</dd>
              <dt>作业锚 L</dt><dd>{{ item.mapping.operationalLocationId }}（{{ item.mapping.mode === 'CREATE' ? '计划创建' : '复用' }}）</dd>
              <dt>WMS 决定</dt><dd>{{ item.mapping.decision.id }} · 版本 {{ item.mapping.decision.version }}</dd>
              <dt>决定摘要</dt><dd>{{ item.mapping.decision.digest }}</dd>
            </template>
          </dl>
          <el-button v-if="item.mapping" size="small" :disabled="busy" @click="verify(item)">复核此修订</el-button>
          <span v-if="checked === item.sourceLocationId && item.mappingState === 'RECORDED'"> 当前决定与原件一致</span>
        </article>
        <nav v-if="data.page > 1 || data.hasMore">
          <el-button :disabled="busy || data.page === 1" @click="open(selected, data.page - 1)">上一页</el-button>
          <span>第 {{ data.page }} 页</span>
          <el-button :disabled="busy || !data.hasMore" @click="open(selected, data.page + 1)">下一页</el-button>
        </nav>
      </template>
    </div>
  </el-drawer>
</template>

<script setup lang="ts">
import { ref } from 'vue'
import { siteApi } from '@/api/space/site'
import { useOperationsIntent } from '@/composables/useOperationsIntent'
import { masterUuid } from '@/types/wms/warehouseOwner'
import { sameApproval, validDirectory, type Directory, type Source } from '@/types/space/sourceIdentity'

const states = { MAPPING_UNPROVEN: '映射未证', RECORDED: '已登记原件', STALE: '原件已过期' }
const selected = ref('')
const data = ref<Directory>()
const checked = ref('')
const busy = ref(false)
const error = ref('')
let sequence = 0
const intent = useOperationsIntent(close)

function close() {
  sequence++
  selected.value = ''
  data.value = undefined
  busy.value = false
  checked.value = ''
  error.value = ''
}

function begin(site: string) {
  const stamp = intent.capture()
  const number = ++sequence
  checked.value = ''
  busy.value = true
  error.value = ''
  return () => number === sequence && intent.current(stamp) && selected.value === site
}

async function open(id: string, page = 1) {
  close()
  if (!masterUuid(id)) return
  const site = selected.value = id.toLowerCase()
  const current = begin(site)
  try {
    const response = await siteApi.sources(site, page)
    if (!current()) return
    if (response.code !== 0 || !validDirectory(response.data, site, page)) throw new Error('SPACE_SOURCE_INVALID')
    data.value = response.data
  } catch {
    if (current()) error.value = '无法读取位置映射，请检查站点和查看权限。'
  } finally {
    if (current()) busy.value = false
  }
}

async function verify(item: Source) {
  const site = selected.value
  const current = begin(site)
  try {
    if (!item.sourceLocationRevision) throw new Error('SPACE_SOURCE_INVALID')
    const response = await siteApi.revision(site, item.sourceLocationId, item.sourceLocationRevision)
    if (!current()) return
    const row = response.data
    if (response.code !== 0 || !sameApproval(item, row, site) || !data.value)
      throw new Error('SPACE_SOURCE_MISMATCH')
    data.value = { ...data.value, items: data.value.items.map(value => value === item ? row : value) }
    checked.value = row.sourceLocationId
  } catch {
    if (current()) {
      data.value = undefined
      error.value = '无法读取原修订，映射或权限可能已变更。请重新打开目录。'
    }
  } finally {
    if (current()) busy.value = false
  }
}

defineExpose({ open, close })
</script>

<style scoped>
.source-catalogue { color: var(--el-text-color-regular); overflow-wrap: anywhere; line-height: 1.6; }
h3, strong { color: var(--el-text-color-primary); }
h3, p { margin: 0 0 8px; }
article { border-top: 1px solid var(--el-border-color); padding: 18px 0; }
.summary, nav { display: flex; align-items: center; justify-content: space-between; gap: 12px; margin-bottom: 8px; }
.summary :deep(.el-tag) { flex-shrink: 0; }
dl { display: grid; grid-template-columns: 6em minmax(0, 1fr); gap: 4px; font-size: 13px; }
dt { color: var(--el-text-color-secondary); }
dd { margin: 0; font-family: var(--cp-font-mono, monospace); }
.notice, [role=alert] { color: var(--el-color-warning-dark-2); }
</style>
