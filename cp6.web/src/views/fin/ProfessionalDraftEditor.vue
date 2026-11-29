<template>
  <form @submit.prevent="save">
    <label>编码<input v-model.trim="code" required :maxlength="kind === 'tax' ? 20 : 30" :disabled="!!detail" /></label>
    <label>名称<input v-model.trim="name" maxlength="100" required /></label>
    <label>起日<input v-model="from" type="date" :min="day" required /></label>
    <label>止日（不含）<input v-model="until" type="date" :min="from" /></label>
    <template v-if="kind === 'tax'">
      <label>专业税务政策<select v-model="policyId" required>
        <option value="">请选择政策</option>
        <option v-for="p in policies" :key="p.id" :value="p.id">{{ p.jurisdictionKey }} · {{ p.taxCategoryKey }} · {{ p.direction === 'INPUT' ? '进项' : '销项' }} · {{ p.rate }}</option>
      </select></label>
      <p v-if="policy">税率比例 {{ policy.rate }}（{{ percent(policy.rate) }}%），{{ policy.recoverable ? '可抵扣' : '不可抵扣' }}</p>
      <fieldset v-if="policy"><legend>允许用途</legend>
        <label v-for="use in policy.allowedUses" :key="use"><input v-model="uses" type="checkbox" :value="use" />{{ useNames[use] }}</label>
      </fieldset>
    </template>
    <template v-else>
      <label>中心类型<select v-model="centerType" required><option value="">请选择类型</option>
        <option value="DEPARTMENT">部门</option><option value="PROCESS">工序</option><option value="MACHINE">设备</option>
      </select></label>
      <label>上级中心<select v-model="parent"><option value="">无上级</option>
        <option v-for="p in parents.filter(p => p.id !== detail?.rootId)" :key="p.id" :value="p.id">{{ p.code }} · {{ p.name }}</option>
      </select></label>
      <label>来源版本<select v-model="sourceKey"><option value="">来源待确认</option>
        <option v-for="s in sources" :key="key(s)" :value="key(s)">{{ s.name }} · v{{ s.source.version }}</option>
      </select></label>
    </template>
    <label v-if="!detail?.timeline"><input v-model="activate" type="checkbox" />首次发布时启用</label>
    <label>操作原因<input v-model.trim="reason" maxlength="256" required /></label>
    <p v-if="error" role="alert">{{ error }}</p>
    <button :disabled="busy || loading || !canWrite || !name || !reason || (kind === 'tax' && (!policy || !uses.length))">保存草稿</button>
    <button type="button" @click="$emit('cancel')">取消</button>
  </form>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { professionalMaster, type Body, type CenterType, type Detail, type MasterKind, type SourceChoice, type TaxPolicy } from '@/api/fin/professionalMaster'
import type { GlSnapshot } from '@/api/fin/glAccountWorkflow'
import { usePermissionStore } from '@/stores/permission'

const props = defineProps<{ kind: MasterKind; context: string; day: string; detail?: Detail; busy: boolean; canWrite: boolean }>()
const emit = defineEmits<{ cancel: []; save: [code: string, body: Body, activate: boolean, reason: string] }>()
const initial = props.detail?.version.content
const code = ref(props.detail?.code ?? ''), name = ref(initial?.name ?? ''), from = ref(initial?.from ?? props.day)
const until = ref(initial?.toExclusive ?? ''), activate = ref(!props.detail?.timeline && !!props.detail?.proposal.activate)
const centerType = ref<CenterType | ''>(initial && 'centerType' in initial ? initial.centerType : '')
const parent = ref(initial && 'parentRootId' in initial ? initial.parentRootId ?? '' : '')
const policyId = ref(initial && 'policyId' in initial ? initial.policyId : '')
const uses = ref(initial && 'allowedUses' in initial ? [...initial.allowedUses] : [])
const permissions = usePermissionStore()
const sourceKey = ref(initial && 'source' in initial && initial.source ? key({ source: initial.source, occurrenceId: initial.occurrenceId }) : '')
const reason = ref(''), error = ref(''), loading = ref(false)
const sources = ref<SourceChoice[]>([]), policies = ref<TaxPolicy[]>([]), parents = ref<GlSnapshot['parentChoices']>([])
const policy = computed(() => policies.value.find(p => p.id === policyId.value))
const useNames: Record<string,string> = { AP_INPUT:'应付进项',AR_OUTPUT:'应收销项',PURCHASE_QUOTE:'采购报价',SALES_QUOTE:'销售报价' }
const sourceAction = { DEPARTMENT:'pub-dept:query', MACHINE:'mes-machine:query', PROCESS:'plm-engineering-routing:query' }
function key(s: Pick<SourceChoice,'source'|'occurrenceId'>) { return JSON.stringify([s.source.owner,s.source.id,s.source.version,s.source.digest,s.occurrenceId]) }
function percent(rate: string) { const [i,f] = rate.split('.'); return (BigInt(i!) * 100n + BigInt(f!.slice(0,2))).toString() + (f!.slice(2).replace(/0+$/,'') ? '.' + f!.slice(2).replace(/0+$/,'') : '') }
let generation = 0
watch([from, centerType], async () => {
  const g = ++generation
  sources.value = []; policies.value = []; parents.value = []; error.value = ''
  if (!from.value) { loading.value = false; return }
  loading.value = true
  try {
    const api = professionalMaster(props.kind, props.context)
    if (props.kind === 'tax') {
      const list = await api.policies(from.value)
      if (g === generation) policies.value = list
    } else {
      const list = await api.parents(from.value)
      if (g !== generation) return
      parents.value = list
      if (centerType.value && permissions.has(sourceAction[centerType.value])) {
        const choices = await api.sources(from.value,centerType.value)
        if (g === generation) sources.value = choices
      }
    }
  } catch { if (g === generation) error.value = '当前日期的专业选项不可用。' }
  finally { if (g === generation) loading.value = false }
}, { immediate:true })
watch(policyId, () => { uses.value = [] })
onBeforeUnmount(() => { generation++ })
function save() {
  if (!props.canWrite || props.busy || loading.value || !reason.value || !name.value || !code.value || !from.value || (until.value && until.value <= from.value)) return
  const common = { name:name.value, from:from.value, toExclusive:until.value || null }
  if (props.kind === 'tax') {
    const p = policy.value
    if (!p || !uses.value.length || !uses.value.every(use => p.allowedUses.includes(use))) return
    emit('save',code.value,{...common,policyId:p.id,rate:p.rate,direction:p.direction,recoverable:p.recoverable,
      jurisdictionKey:p.jurisdictionKey,taxCategoryKey:p.taxCategoryKey,allowedUses:[...uses.value]},activate.value,reason.value)
  } else if (centerType.value) {
    const match = sources.value.find(s => key(s) === sourceKey.value)
    if (sourceKey.value && !match) { error.value = '请重新确认当前来源版本。'; return }
    emit('save',code.value,{...common,centerType:centerType.value,parentRootId:parent.value || null,source:match?.source ?? null,
      occurrenceId:match?.occurrenceId ?? null},activate.value,reason.value)
  }
}
</script>
