<template>
  <dl>
    <dt>有效区间</dt><dd>{{ content.from }} 至 {{ content.toExclusive ?? '无期限' }}（止日不含）</dd>
    <template v-if="'policyId' in content">
      <dt>税率比例</dt><dd>{{ content.rate }}</dd>
      <dt>方向及抵扣</dt><dd>{{ content.direction === 'INPUT' ? '进项' : '销项' }} · {{ content.recoverable ? '可抵扣' : '不可抵扣' }}</dd>
      <dt>法域与分类</dt><dd>{{ content.jurisdictionKey }} · {{ content.taxCategoryKey }}</dd>
      <dt>允许用途</dt><dd>{{ content.allowedUses.join('、') }}</dd>
      <dt>专业政策</dt><dd>{{ content.policyId }}</dd>
    </template>
    <template v-else-if="'supplierBpId' in content">
      <dt>供应商</dt><dd>{{ content.supplierBpId }}</dd><dt>受益人</dt><dd>{{ content.beneficiaryBpId }}</dd>
      <dt>付款用途</dt><dd>供应商付款 · {{ content.currency }} · {{ content.country }}</dd>
      <dt>银行账户</dt><dd>{{ content.maskedAccount }} · {{ content.identifierType }}</dd>
      <dt>版本核验</dt><dd>{{ content.verified == null ? '受限' : content.verified ? '已附核验原件' : '待核验' }}</dd>
    </template>
    <template v-else>
      <dt>中心类型</dt><dd>{{ centerTypes[content.centerType] }}</dd>
      <dt>上级中心</dt><dd>{{ content.parentRootId ?? '无上级' }}</dd>
      <template v-if="content.source">
        <dt>来源身份</dt><dd>{{ content.source.owner }} · {{ content.source.id }}</dd>
        <dt>版本及摘要</dt><dd>{{ content.source.version }} · {{ content.source.digest }}</dd>
        <dt>来源用途</dt><dd>{{ content.source.purpose }}</dd>
        <template v-if="content.occurrenceId"><dt>工序发生项</dt><dd>{{ content.occurrenceId }}</dd></template>
      </template>
      <template v-else><dt>来源身份</dt><dd>待确认</dd></template>
    </template>
  </dl>
</template>
<script setup lang="ts">
import type { Body } from '@/api/fin/professionalMaster'
defineProps<{content: Body}>()
const centerTypes = { DEPARTMENT:'部门', PROCESS:'工序', MACHINE:'设备' }
</script>
<style scoped>
dl { display:grid; grid-template-columns:auto minmax(0,1fr); column-gap:1rem; row-gap:.3rem; width:100% }
dd { margin:0; overflow-wrap:anywhere }
</style>
