<template>
  <fieldset class="iqc-reference">
    <legend>{{ label }}</legend>
    <label>{{ t('wms.iqc.ref.owner', '签发方') }}<el-input v-model="reference.owner" /></label>
    <label>{{ t('wms.iqc.ref.id', '原件编号') }}<el-input v-model="reference.id" /></label>
    <label>{{ t('wms.iqc.ref.version', '版本') }}<el-input v-model="reference.version" /></label>
    <label>{{ t('wms.iqc.ref.digest', '摘要') }}<el-input v-model="reference.digest" /></label>
  </fieldset>
</template>

<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { IqcRef } from '@/api/wms/iqcPurchase'

defineProps<{ label: string }>()
const reference = defineModel<IqcRef>({ required: true })
const { t } = useI18n()
</script>

<style scoped>
.iqc-reference { display: grid; gap: .5rem; grid-template-columns: repeat(auto-fit, minmax(9rem, 1fr)); margin: 0; padding: .75rem; border: 1px solid var(--el-border-color); border-radius: 4px; }
.iqc-reference label { display: grid; gap: .25rem; }
</style>
