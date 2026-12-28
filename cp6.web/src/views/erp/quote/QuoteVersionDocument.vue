<template>
  <section v-if="visible" :aria-label="t('正式报价文件')">
    <label>{{ t('正式文件版号') }}
      <input v-model.number="version" type="number" min="1" :max="maxVersion" data-file-version />
    </label>
    <button type="button" data-file-query :disabled="busy || !valid" @click="query">{{ t('查询正式文件') }}</button>
    <template v-if="document">
      {{ t('已签发') }} · {{ new Date(document.issuedAt).toLocaleString() }} · {{ document.byteLength }} {{ t('字节') }}
      <button type="button" data-download :disabled="busy" @click="download">{{ t('下载正式报价单') }}</button>
    </template>
    <p v-if="message" role="status">{{ t(message) }}</p>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AUTH_EVENT } from '@/auth/identity'
import http from '@/api/http'
import type { QuoteReply } from './formalQuoteContract'
import { id } from './formalQuoteChecks'
import { useQuoteIdentity, validPublic, type PublicDocument } from './quoteDocument'
import { downloadQuote, transformResponse } from './quoteDownload'

const props = defineProps<{ quoteId: string; maxVersion: number }>()
const { t } = useI18n()
const { identityStamp } = useQuoteIdentity()
const stamp = identityStamp()
const root = computed(() => id(props.quoteId) ?? '')
const visible = ref(!!stamp)
const version = ref(props.maxVersion)
const valid = computed(() => !!root.value && Number.isSafeInteger(props.maxVersion) &&
  Number.isSafeInteger(version.value) && version.value > 0 && version.value <= props.maxVersion)
const document = ref<PublicDocument>()
const busy = ref(false)
const message = ref('')
let generation = 0
function reset() {
  generation++
  document.value = undefined
  busy.value = false
  message.value = ''
  visible.value = !!stamp && stamp === identityStamp()
}
function storageChanged() { if (stamp !== identityStamp()) reset() }
watch(version, reset, { flush: 'sync' })
watch([root, () => props.maxVersion], () => { version.value = props.maxVersion; reset() }, { flush: 'sync' })
onMounted(() => { window.addEventListener(AUTH_EVENT, reset); window.addEventListener('storage', storageChanged) })
onBeforeUnmount(() => {
  generation++
  window.removeEventListener(AUTH_EVENT, reset)
  window.removeEventListener('storage', storageChanged)
})

async function run(work: (current: () => boolean) => Promise<void>) {
  if (busy.value || !valid.value || !visible.value || identityStamp() !== stamp) return
  const seq = ++generation
  const current = () => generation === seq && identityStamp() === stamp
  busy.value = true
  message.value = ''
  try { await work(current) }
  catch (error) {
    if (!current()) return
    document.value = undefined
    const response = (error as { response?: { status: number; data?: { code?: string } } })?.response
    message.value = response?.data?.code === 'DOCUMENT_NOT_REGISTERED' ? '当前版本没有已登记的正式文件'
      : response?.status === 404 ? '未找到可读取的正式文件，请核对版号和权限' : '正式文件暂不可用，请稍后重新查询'
  } finally { if (current()) busy.value = false }
}
function query() {
  return run(async current => {
    document.value = undefined
    const address = '/main/v1/quotations/' + root.value + '/versions/' + version.value + '/document'
    const { data } = await http.get<never, QuoteReply<PublicDocument>>(address, { transformResponse })
    if (!current()) return
    if (!validPublic(data, root.value, version.value)) throw Error()
    document.value = data
  })
}
function download() {
  const item = document.value
  if (item) return run(current => downloadQuote(root.value, version.value, item, current))
}
</script>
