<template>
  <section aria-label="供应商付款用途">
    <template v-if="input">
      <button :disabled="busy" @click="read(false)">核对当前付款用途</button>
      <button v-if="canReveal" :disabled="busy" @click="read(true)">揭示当前账户</button>
      <button v-if="pendingQuery" :disabled="busy" @click="read(false,true)">继续上次查询</button>
      <p v-if="observed" role="status">已保存观察时点的付款用途，版本 {{ observed }}。</p>
      <dl v-if="secret && canReveal"><dt>账号</dt><dd>{{ secret.accountNumber }}</dd>
        <dt>户名</dt><dd>{{ secret.holderName }}</dd><dt v-if="secret.routing">路由</dt><dd>{{ secret.routing }}</dd></dl>
      <button v-if="secret" @click="clear">隐藏账户</button>
    </template>
    <button v-if="canExport" :disabled="busy" @click="download">导出遮罩清单</button>
    <p v-if="error" role="alert">{{ error }}</p>
  </section>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { professionalMaster, type BankSecret, type BankUse, type Detail } from '@/api/fin/professionalMaster'
const props=defineProps<{context:string;detail?:Detail;canReveal:boolean;canExport:boolean}>()
const input=computed<BankUse|undefined>(() => {
  const current=props.detail?.currentEffective?.version, bank=current?.content
  if (!current || !bank || !('supplierBpId' in bank) || !props.detail || props.detail.controlState !== 'ENABLED') return
  return {rootId:props.detail.rootId,versionId:current.id,supplierBpId:bank.supplierBpId,beneficiaryBpId:bank.beneficiaryBpId,
    purpose:bank.purpose,currency:bank.currency}
})
const secret=ref<BankSecret>(), observed=ref(''), pendingQuery=ref(''), error=ref(''), busy=ref(false)
let generation=0, timer:number|undefined
function clear() {
  generation++; window.clearTimeout(timer); secret.value=undefined; observed.value=error.value=''; busy.value=false
}
watch(() => [props.context,props.detail,props.canReveal,props.canExport],async () => {
  clear(); pendingQuery.value=''
  const g=generation, root=props.detail?.rootId
  if (!root || !input.value) return
  try {
    const previous=await professionalMaster('bank',props.context).lastQuery(root)
    if (generation!==g || previous.versionId!==input.value?.versionId) return
    if (previous.kind==='OBSERVED_AS_OF') observed.value=previous.versionId ?? ''
    else if (previous.kind==='UNKNOWN' && previous.canResume) pendingQuery.value=previous.queryId ?? ''
  } catch { if (generation===g) error.value='暂时无法读取上次用途查询。' }
},{immediate:true,flush:'sync'})
onBeforeUnmount(clear)
async function read(reveal:boolean,resume=false) {
  if (busy.value || !input.value || reveal && !props.canReveal) return
  clear(); const g=generation; busy.value=true
  try {
    const api=professionalMaster('bank',props.context)
    if (reveal) {
      const result=await api.reveal(input.value)
      if (g!==generation || !props.canReveal) return
      secret.value=result; timer=window.setTimeout(clear,600000)
    } else {
      const id=resume ? pendingQuery.value : (await api.beginQuery(crypto.randomUUID(),input.value)).queryId
      if (g!==generation) return
      pendingQuery.value=id
      const result=await api.resumeQuery(id)
      if (g!==generation) return
      if (result.kind==='OBSERVED_AS_OF') { observed.value=result.versionId ?? ''; pendingQuery.value='' }
      else { pendingQuery.value=result.canResume ? id : ''; error.value='当前用途尚未证实。' }
    }
  } catch { if (g===generation) error.value='当前账户或付款用途无法核实。' }
  finally { if (g===generation) busy.value=false }
}
async function download() {
  if (!props.canExport || busy.value) return
  clear(); const g=generation; busy.value=true
  try {
    const api=professionalMaster('bank',props.context), manifest=await api.startExport()
    const pieces:string[]=[]
    for (let page=0;page<Math.max(1,Math.ceil(manifest.total/manifest.pageSize));page++) {
      if (g!==generation || !props.canExport) return
      const {csv}=await api.exportPage(manifest.ticket,page)
      pieces.push(page===0 ? csv : csv.slice(csv.indexOf('\n')+1))
    }
    if (g!==generation || !props.canExport) return
    const url=URL.createObjectURL(new Blob(pieces,{type:'text/csv;charset=utf-8'}))
    try { const link=document.createElement('a'); link.href=url; link.download='供应商银行.csv'; link.click() }
    finally { window.setTimeout(()=>URL.revokeObjectURL(url),0) }
  } catch { if (g===generation) error.value='导出权限或清单已变化，请重新导出。' }
  finally { if (g===generation) busy.value=false }
}
</script>
