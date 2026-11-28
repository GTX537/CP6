<template>
  <article>
    <p>{{ areaLabels[change.area] || change.area }} · {{ itemLabel(change) }} · {{ changeLabel[change.change] || change.change }} <span v-if="change.requirementId">· {{ change.requirementId }}</span></p>
    <div class="comparison">
      <div><strong>原版</strong><pre>{{ content(change.before) }}</pre></div>
      <div><strong>后继版</strong><pre>{{ content(change.after) }}</pre></div>
    </div>
  </article>
</template>
<script setup lang="ts">
import type { SuccessorDifference } from '@/api/plm/requirementImpact'
defineProps<{ change: SuccessorDifference['changes'][number] }>()
const changeLabel: Record<string, string> = { ADDED: '新增', REMOVED: '移除', CHANGED: '变更' }
const areaLabels: Record<string, string> = {
  SET: '集合范围', MEMBERSHIP: '准确成员', REQUIREMENT: '需求定义',
  CRITERION: '验收判据', SOURCE_REVIEW: '工程来源重评', SOURCE_CLAUSE: '来源条款及适用条件'
}
const fieldLabels: Record<string, string> = {
  name: '名称', scope: '适用范围', completenessBasis: '完整性依据', conflicts: '冲突裁决',
  member: '成员处置', interpretation: '解释', necessity: '必要性', applicableObject: '适用对象',
  questions: '澄清问题', clarifications: '澄清记录', decomposition: '分解评审', relations: '关系',
  source: '准确来源', id: '编号', version: '版本', owner: '来源方', digest: '摘要', schema: '合同',
  previousRequirement: '原需求版', previousSource: '原来源版', incomingSource: '后继来源版',
  changedClauseIds: '变化的来源条款', changedSourceFields: '变化的来源字段', fields: '受影响字段',
  criterionIds: '受影响判据', relationIds: '受影响关系', clauseIds: '来源条款', sourceClauseIds: '判据来源条款',
  originalText: '原文', locator: '原文位置', terms: '适用条件', customers: '客户', products: '产品',
  configurations: '配置', mode: '范围方式', namespace: '标识体系', keys: '对象标识',
  from: '起始时间', until: '截止时间', fromUnbounded: '起始无限制', untilUnbounded: '截止无限制',
  waivability: '可放宽性', basis: '依据', kind: '类型', object: '对象', conditions: '条件',
  methodRequirement: '方法要求', lower: '下限', upper: '上限', lowerInclusive: '包含下限',
  upperInclusive: '包含上限', proposedUnit: '单位', unitBasis: '单位依据', precision: '精度',
  qualitativeBasis: '定性依据', requirement: '准确需求', evaluationControl: '评审控制', approval: '批准',
  disposition: '处置', evaluation: '判定依据', unit: '单位版本', lowerUnbounded: '无下限', upperUnbounded: '无上限'
}
function itemLabel(change: SuccessorDifference['changes'][number]) {
  if (change.area === 'CRITERION' || change.area === 'SOURCE_CLAUSE' || change.area === 'SOURCE_REVIEW') return change.item
  return fieldLabels[change.item] ?? change.item
}
function content(raw: string | null): string {
  if (raw === null) return '无此项'
  const format = (value: unknown): string => {
    if (value === null) return '未指定'
    if (typeof value === 'boolean') return value ? '是' : '否'
    if (Array.isArray(value)) return value.length ? value.map(format).join('\n') : '无'
    if (typeof value === 'object') return Object.entries(value).map(([key, item]) => `${fieldLabels[key] ?? key}：${format(item)}`).join('\n')
    return String(value)
  }
  return format(JSON.parse(raw))
}
</script>
<style scoped>
.comparison { display: grid; grid-template-columns: 1fr 1fr; gap: 16px }
.comparison > div { min-width: 0 }
pre { white-space: pre-wrap; overflow-wrap: anywhere }
@media (max-width: 640px) { .comparison { grid-template-columns: 1fr } }
</style>
