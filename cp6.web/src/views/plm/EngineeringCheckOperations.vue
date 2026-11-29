<template>
  <fieldset v-if="steps.length" :disabled="disabled">
    <legend>工序技术来源</legend>
    <div v-for="entry in steps" :key="entry.key">
      <label>{{ entry.step.name }} · {{ entry.step.occurrenceId }}
        <select v-model="documents[entry.key]" :aria-label="entry.step.name + '的作业文档'">
          <option value="">尚未绑定作业文档</option>
          <option v-for="doc in choices" :key="doc.occurrenceId" :value="doc.occurrenceId">{{ doc.path }} · v{{ doc.sourceRef!.version }}</option>
        </select>
      </label>
      <template v-if="documents[entry.key]">
      <div v-for="tool in entry.step.tools" :key="tool.id">
        <p>工具规格 {{ tool.id }} · v{{ tool.version }}。仅检查技术定义时可留空实物关联。</p>
        <label v-if="canReadAssociation">实物关联提案编号
          <input v-model.trim="proposals[key(entry.key, tool)]" @input="forget(entry.key, tool)" />
        </label>
        <button v-if="canReadAssociation" type="button" :disabled="!proposals[key(entry.key, tool)]"
          @click="bind(entry.key, tool)">核对当前双 Role 回执</button>
        <p v-if="bindings[key(entry.key, tool)]">已选关联 {{ bindings[key(entry.key, tool)]?.id }} · 投影版本 {{ bindings[key(entry.key, tool)]?.version }}</p>
      </div>
      </template>
    </div>
    <p v-if="error" role="alert">{{ error }}</p>
  </fieldset>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, reactive, ref } from 'vue'
import type { EngineeringReference } from '@/api/plm/engineeringProducts'
import type { RoutingStep } from '@/api/plm/engineeringRouting'
import type { CheckOperationInput, CheckView } from '@/api/plm/engineeringSourceCheck'
import { toolAssociationApi } from '@/api/wms/toolAssociations'
import { usePermissionStore } from '@/stores/permission'

const props = defineProps<{ view: CheckView; disabled: boolean }>()
const permission = usePermissionStore()
const canReadAssociation = computed(() => permission.loaded && ['plm-tool-specification', 'wms-plate-mold', 'plm-engineering-product', 'erp-plate-mold']
  .every(owner => permission.has(owner + ':query')))
const documents = reactive<Record<string, string>>({})
const proposals = reactive<Record<string, string>>({})
const bindings = reactive<Record<string, EngineeringReference>>({})
const error = ref('')
let live = true
onBeforeUnmount(() => { live = false })
const choices = computed(() => props.view.original.input.components.filter(c => c.kind === 'DOCUMENT' && c.applicability === 'APPLIES' && c.sourceRef))
const steps = computed(() => props.view.original.input.components.flatMap(component => {
  if (component.kind !== 'ROUTING' || component.applicability !== 'APPLIES' || !component.sourceRef) return []
  const pin = props.view.original.sources.find(p => p.path === 'components/' + component.occurrenceId && p.reference.digest === component.sourceRef!.digest)
  if (!pin) return []
  const route = JSON.parse(pin.originalJson) as { body: { operations: RoutingStep[] } }
  return route.body.operations.map(step => ({ routing: pin.reference, step, key: component.occurrenceId + '/' + step.occurrenceId }))
}))
const key = (step: string, tool: EngineeringReference) => step + '/' + tool.id
const same = (a: EngineeringReference, b: EngineeringReference) =>
  a.owner === b.owner && a.id === b.id && a.version === b.version && a.digest === b.digest
for (const entry of steps.value) {
  const prior = props.view.original.command.operations?.find(input => same(input.routing, entry.routing) && input.occurrenceId === entry.step.occurrenceId)
  if (!prior) continue
  const document = choices.value.find(item => same(item.sourceRef!, prior.document))
  if (document) documents[entry.key] = document.occurrenceId
  for (const link of prior.associations) proposals[key(entry.key, link.tool)] = link.association.id
}
function forget(step: string, tool: EngineeringReference) { delete bindings[key(step, tool)] }

async function bind(step: string, tool: EngineeringReference) {
  const id = key(step, tool), proposal = proposals[id]
  forget(step, tool)
  error.value = ''
  if (!canReadAssociation.value || !proposal) return
  try {
    const response = await toolAssociationApi.read(proposal)
    if (!live || props.disabled || proposals[id] !== proposal || !canReadAssociation.value) return
    const v = response.data, a = v?.application
    if (response.code !== 0 || !a || v.subject.tenantId !== props.view.original.tenantId || v.subject.proposalId !== proposal
      || !same(v.subject.technical, tool) || !v.isCurrent || !v.inEffectiveInterval || v.currentKnowledge !== 'KNOWN'
      || v.state !== 'CONFIRMED' || !v.notExecutionPermit || !a.roundApplied || a.proposalId !== proposal
      || a.roundId !== v.roundId || a.projectionRevision !== v.revision || !/^[a-f0-9]{64}$/.test(a.projectionDigest)
      || a.controlRevision !== v.controlRevision || a.generation !== v.generation
      || !v.engineering || !v.physical || !same(a.engineering, v.engineering) || !same(a.physical, v.physical))
      throw new Error()
    bindings[id] = { owner: 'Main.Plm.ToolInstanceAssociation.v1', id: proposal, version: v.revision, digest: a.projectionDigest }
  } catch {
    if (live && proposals[id] === proposal) error.value = '无法核对该规格在当前轮次的双 Role 回执。'
  }
}
function inputs(): CheckOperationInput[] {
  return steps.value.flatMap(({ key: stepKey, routing, step }) => {
    const document = choices.value.find(c => c.occurrenceId === documents[stepKey])?.sourceRef
    if (!document) return []
    const associations = step.tools.flatMap(tool => {
      const id = key(stepKey, tool)
      if (!proposals[id]) return []
      if (!canReadAssociation.value || bindings[id]?.id !== proposals[id]) throw new Error('请先核对本次选择的工具关联。')
      return [{ tool, association: bindings[id] }]
    })
    return [{ routing, occurrenceId: step.occurrenceId, document, associations }]
  })
}
defineExpose({ inputs })
</script>
