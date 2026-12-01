<template>
  <form autocomplete="off" @submit.prevent="save">
    <label>编码<input v-model="code" :disabled="!!detail" required maxlength="20" /></label>
    <label>名称<input v-model="name" required maxlength="100" /></label>
    <label>供应商<select v-model="supplier" :disabled="!!detail" required><option value="">请选择</option>
      <option v-for="p in parties.filter(p => p.supplier)" :key="p.id" :value="p.id">{{ p.name }}</option>
    </select></label>
    <label>实际受益人<select v-model="beneficiary" required><option value="">请选择</option>
      <option v-for="p in parties.filter(p => p.payee)" :key="p.id" :value="p.id">{{ p.name }}</option>
    </select></label>
    <label>付款币种<select v-model="currency" required><option value="">请选择</option>
      <option v-for="v in currencies" :key="v">{{ v }}</option></select></label>
    <label>国家代码<input v-model="country" pattern="[A-Z]{2}" maxlength="2" required /></label>
    <label>银行标识类型<select v-model="identifier" required><option value="">请选择</option>
      <option>LOCAL</option><option>IBAN</option><option>BIC</option></select></label>
    <label>生效日<input v-model="from" type="date" :min="day" required /></label>
    <label>截止日（不含）<input v-model="until" type="date" /></label>
    <label>账户秘密<select v-model="mode"><option v-if="detail" value="KEEP">保留原账户</option>
      <option v-if="canReplace" value="REPLACE">录入新账户</option></select></label>
    <template v-if="mode === 'REPLACE' && canReplace">
      <label>账号<input v-model="account" type="password" autocomplete="new-password" required maxlength="128" /></label>
      <label>户名<input v-model="holder" required maxlength="128" /></label>
      <label>银行路由标识<input v-model="routing" :required="identifier === 'BIC'" maxlength="64" /></label>
    </template>
    <p v-if="mode === 'KEEP' && bank?.verified == null">核验原件受限，保存时保留原核验。</p>
    <label v-else-if="mode === 'KEEP'">核验原件<select v-model="proof">
      <option value="">待核验</option><option v-for="id in detail?.verificationChoices" :key="id">{{ id }}</option>
    </select></label>
    <label v-if="!detail?.timeline"><input v-model="activate" type="checkbox" />首次发布时启用</label>
    <label>操作原因<input v-model.trim="reason" required maxlength="256" /></label>
    <p v-if="error" role="alert">{{ error }}</p>
    <button :disabled="!canWrite || !ready">保存草稿</button>
    <button type="button" @click="emit('cancel')">取消</button>
  </form>
</template>
<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { professionalMaster, type Bank, type BankParty, type Detail } from '@/api/fin/professionalMaster'

const props=defineProps<{context:string;day:string;detail?:Detail;canWrite:boolean;canReplace:boolean}>()
const emit=defineEmits<{save:[code:string,body:Bank,activate:boolean,reason:string];cancel:[]}>()
const initial=props.detail?.version.content
const bank=initial && 'supplierBpId' in initial ? initial : undefined
const name=ref(bank?.name ?? ''), code=ref(props.detail?.code ?? '')
const supplier=ref(bank?.supplierBpId ?? ''), beneficiary=ref(bank?.beneficiaryBpId ?? '')
const from=ref(bank?.from ?? props.day), until=ref(bank?.toExclusive ?? '')
const currency=ref(bank?.currency ?? ''), country=ref(bank?.country ?? ''), identifier=ref(bank?.identifierType ?? '')
const mode=ref<'KEEP'|'REPLACE'>(bank ? 'KEEP' : 'REPLACE')
const account=ref(''), holder=ref(''), routing=ref(''), reason=ref(''), proof=ref(bank?.verificationId ?? '')
const activate=ref(!props.detail?.timeline && !!props.detail?.proposal.activate)
const parties=ref<BankParty[]>([]), currencies=ref<string[]>([]), error=ref(''), ready=ref(false)
let generation=0
watch(() => props.context, async context => {
  const current=++generation
  ready.value=false; parties.value=[]; currencies.value=[]
  try {
    const result=await professionalMaster('bank',context).partners()
    if (current !== generation) return
    parties.value=result.partners; currencies.value=result.currencies; ready.value=true
  } catch { if (current===generation) error.value='无法取得当前账套的受款人选项。' }
}, { immediate:true })
function clearSecret() { account.value=holder.value=routing.value='' }
watch(mode,clearSecret)
onBeforeUnmount(() => { generation++; clearSecret() })
function save() {
  if (!props.canWrite || !ready.value || !code.value || !name.value || !reason.value || !from.value ||
      !parties.value.some(p=>p.id===supplier.value && p.supplier) || !parties.value.some(p=>p.id===beneficiary.value && p.payee) ||
      !currencies.value.includes(currency.value) || (until.value && until.value<=from.value) ||
      (mode.value==='REPLACE' && (!props.canReplace || !account.value || !holder.value))) return
  const replace=mode.value==='REPLACE'
  emit('save',code.value,{name:name.value,supplierBpId:supplier.value,beneficiaryBpId:beneficiary.value,purpose:'SUPPLIER_PAYMENT',
    currency:currency.value,country:country.value,identifierType:identifier.value,from:from.value,toExclusive:until.value||null,
    verificationId:replace ? null : proof.value||null,secret:{mode:mode.value,accountNumber:replace?account.value:null,
      holderName:replace?holder.value:null,routing:replace?routing.value||null:null}},activate.value,reason.value)
}
</script>
