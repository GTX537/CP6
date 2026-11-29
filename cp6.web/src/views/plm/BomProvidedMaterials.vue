<template>
  <fieldset><legend>该位置的替代套件</legend>
    <ul><li v-for="member in line.provided" :key="member.item.id">
      {{ member.item.id }} · v{{ member.item.version }}，用量 {{ member.quantity }}，{{ member.installationEvidence }}
      <button type="button" @click="remove(member.item.id)">移除此成员</button>
    </li></ul>
    <label>替代材料<select v-model="itemId"><option value="">请选择经营材料版本</option>
      <option v-for="item in items.filter(i => i.reference.owner === 'Main.Erp.ProductIdentity.v1')" :key="refKey(item.reference)" :value="refKey(item.reference)">{{ item.code }} · v{{ item.reference.version }}</option>
    </select></label>
    <label>成员用量单位<select v-model="unitId"><option value="">请选择单位版本</option>
      <option v-for="unit in units" :key="refKey(unit.reference)" :value="refKey(unit.reference)">{{ unit.profile.code }} · v{{ unit.reference.version }}</option>
    </select></label>
    <label>成员用量<input v-model="quantity" inputmode="decimal" /></label>
    <label>成员损耗<input v-model="loss" inputmode="decimal" /></label>
    <label>成员损耗依据<input v-model="lossBasis" /></label>
    <label>安装与兼容依据<input v-model="evidence" /></label>
    <button type="button" :disabled="!material || !profile || !quantity || !evidence || (!!loss && !lossBasis)" @click="add">加入替代套件</button>
  </fieldset>
</template>
<script setup lang="ts">
import { computed, ref } from 'vue'
import type { UomVersion } from '@/api/erp/uomProfiles'
import type { BomItemChoice, BomOccurrence } from '@/api/plm/engineeringBom'
const props = defineProps<{ line: BomOccurrence; items: BomItemChoice[]; units: UomVersion[] }>()
const itemId = ref(''), unitId = ref(''), quantity = ref(''), evidence = ref(''), loss = ref(''), lossBasis = ref('')
function refKey(value: { owner: string; id: string; version: string; digest: string }) {
  return [value.owner, value.id, value.version, value.digest].join('/')
}
const material = computed(() => props.items.find(i => refKey(i.reference) === itemId.value && i.reference.owner === 'Main.Erp.ProductIdentity.v1'))
const profile = computed(() => props.units.find(u => refKey(u.reference) === unitId.value))
function add() {
  if (!material.value || !profile.value) return
  const item = material.value.reference
  if (props.line.provided?.some(member => member.item.id === item.id) || props.line.itemRef?.id === item.id) return
  props.line.provided = [...(props.line.provided ?? []), { item, unit: profile.value.reference,
    quantity: quantity.value, loss: loss.value || null, lossBasis: lossBasis.value, installationEvidence: evidence.value }]
  itemId.value = unitId.value = quantity.value = evidence.value = loss.value = lossBasis.value = ''
}
function remove(id: string) {
  props.line.provided = props.line.provided?.filter(member => member.item.id !== id)
  if (!props.line.provided?.length) delete props.line.provided
}
</script>
