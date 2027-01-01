<template>
  <div data-quote-schedules class="schedules">
    <p>{{ t('报价原行、数量、单价和税额已锁定。每单最多 200 条交期，合计不能超过原行数量。') }}</p>
    <div class="fields">
      <label>{{ t('收货文件编号') }}<input v-model.trim="ship.number" data-ship-id maxlength="36"></label>
      <label>{{ t('版本') }}<input v-model.trim="ship.version" data-ship-version maxlength="20"></label>
      <label>{{ t('原件摘要') }}<input v-model.trim="ship.digest" data-ship-digest maxlength="64"></label>
      <button type="button" data-set-ship :disabled="!file(ship)" @click="update({ shipTo: file(ship) })">{{ t('采用收货资料') }}</button>
    </div>
    <p v-if="body.shipTo">{{ t('已选收货文件') }} {{ body.shipTo.evidenceId }} · {{ body.shipTo.evidenceVersion }}</p>
    <div class="fields">
      <label>{{ t('原报价行') }}
        <select v-model="selected" data-schedule-line>
          <option v-for="line in view.quoteLines" :key="line.orderLineId" :value="line.orderLineId">
            {{ line.allocation.lineId }} · {{ line.allocation.requestedQuantity }} {{ line.unit.unitKey }}
          </option>
        </select>
      </label>
      <button type="button" data-find-unit :disabled="fetching || !source" @click="search">{{ t('查询对应销售单位') }}</button>
      <label>{{ t('销售单位') }}
        <select v-model="choice" data-schedule-unit>
          <option value="">{{ t('请选择当前版') }}</option>
          <option v-for="u in candidates" :key="u.reference.id" :value="u.reference.id">
            {{ u.profile.name }} · {{ u.profile.code }} · {{ t('版本') }} {{ u.reference.version }}
          </option>
        </select>
      </label>
    </div>
    <p v-if="message" role="status">{{ t(message) }}</p>
    <p v-if="picked?.profile.packMultiple">{{ t('包装倍数') }} {{ picked.profile.packMultiple }} · {{ t('请按整包装填写交期数量。') }}</p>
    <div class="fields">
      <label>{{ t('交期数量') }}<input v-model="amount" data-schedule-qty maxlength="25" inputmode="decimal"></label>
      <label>{{ t('要求收货日') }}<input v-model="day" data-schedule-day type="date"></label>
      <label>{{ t('节点') }}<input v-model="node" data-schedule-node></label>
      <label>{{ t('时区') }}<input v-model="zone" data-schedule-zone></label>
    </div>
    <div class="fields">
      <label>{{ t('日历文件编号') }}<input v-model.trim="calendar.number" data-calendar-id maxlength="36"></label>
      <label>{{ t('版本') }}<input v-model.trim="calendar.version" data-calendar-version maxlength="20"></label>
      <label>{{ t('原件摘要') }}<input v-model.trim="calendar.digest" data-calendar-digest maxlength="64"></label>
      <button type="button" data-add-schedule :disabled="!ready" @click="add">{{ t('加入交期') }}</button>
    </div>
    <p v-if="precision">{{ t('交期数量超出报价或销售单位的精度。请调整数量，不能四舍五入。') }}</p>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, reactive, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { SalesDraftBody, SalesDraftEvidence, SalesDraftView } from '@/api/erp/salesOrderDraft'
import type { UomVersion } from '@/api/erp/uomProfiles'
import { uomApi } from '@/api/erp/uomProfiles'
import { identityStamp } from '@/auth/identity'
import { id } from '../quote/formalQuoteChecks'
import { hash, present, text } from '../quote/quoteOrderChecks'
const props = defineProps<{ view: SalesDraftView; body: SalesDraftBody }>()
const emit = defineEmits<{ change: [body: SalesDraftBody] }>()
const { t } = useI18n()
const update = (patch: Partial<SalesDraftBody>) => emit('change', { ...props.body, ...patch })
const blank = () => reactive({ number: '', version: '', digest: '' })
const ship = blank(), calendar = blank()
function file(f: typeof ship): SalesDraftEvidence | null {
  const owner = 'Main.File.Content.v1'
  return id(f.number) && /^[1-9]\d{0,18}$/.test(f.version) && hash(f.digest)
    ? { owner, contractId: owner, contractVersion: '1', evidenceId: id(f.number)!, evidenceVersion: f.version, contentDigest: f.digest }
    : null
}
const selected = ref(props.view.quoteLines?.[0]?.orderLineId ?? '')
const source = computed(() => props.view.quoteLines?.find(x => x.orderLineId === selected.value))
const amount = ref(''), day = ref(''), zone = ref('UTC'), node = ref('收货')
const choice = ref(''), fetching = ref(false), message = ref('')
const candidates = shallowRef<UomVersion[]>([])
const picked = computed(() => candidates.value.find(x => x.reference.id === choice.value))
let sequence = 0
function invalidate() {
  sequence++
  candidates.value = []
  fetching.value = false
  choice.value = message.value = ''
}
watch(selected, invalidate, { flush: 'sync' })
onBeforeUnmount(invalidate)
async function search() {
  invalidate()
  const row = source.value, stamp = identityStamp(), n = sequence
  if (!row) return
  const active = () => n === sequence && stamp === identityStamp() && row === source.value
  fetching.value = true
  try {
    for (let page = 1; active(); page++) {
      const list = (await uomApi.list(row.unit.unitKey, page, 100)).data
      if (!active()) return
      if (!Array.isArray(list)) throw Error()
      const options = list.filter(u => {
        if (!present(u, 'tenantId', 'reference', 'profile', 'isCurrent') || !id(u.tenantId) || u.isCurrent !== true) return false
        const p = u.profile, r = u.reference
        return present(r, 'owner', 'id', 'version', 'digest') && r.owner === 'Main.Erp.UomProfile.v1' && id(r.id) &&
          /^[1-9]\d*$/.test(r.version) && hash(r.digest) && present(p, 'code', 'name', 'dimensionKey', 'mode',
            'enabled', 'numerator', 'denominator', 'quantityScale') && p.code === row.unit.unitKey &&
          p.dimensionKey === row.unit.dimension && p.mode === 'BASE' && p.enabled === true && p.numerator === '1' &&
          p.denominator === '1' && p.baseRef == null &&
          Number.isInteger(p.quantityScale) && p.quantityScale! >= 0 && p.quantityScale! <= 1024
      })
      if (options.length) { candidates.value = options; return }
      if (list.length < 100) break
    }
    if (active()) message.value = '没有可用的一比一基准单位，请单位档案负责人核对代码、量纲和启用状态'
  } catch {
    if (active()) message.value = '无法读取销售单位，请核对单位档案查看权限后重试'
  } finally { if (active()) fetching.value = false }
}
// 数量按原始十进制文本校验。销售接口按实传小数位数验精度，只去小数末尾的零。
function exact(value: string) {
  return value.includes('.') ? value.replace(/0+$/, '').replace(/\.$/, '') : value
}
const precision = computed(() => {
  const row = source.value, unit = picked.value
  if (!row || !unit) return false
  const scale = Math.min(row.unit.quantityScale, unit.profile.quantityScale!)
  return [amount.value, row.allocation.requestedQuantity].some(value => (exact(value).split('.')[1] ?? '').length > scale)
})
const ready = computed(() => picked.value && !precision.value && file(calendar) && !!day.value && text(node.value) &&
  text(zone.value) && /^(0|[1-9]\d{0,17})(\.\d{1,6})?$/.test(amount.value) && /[1-9]/.test(amount.value) && props.body.schedules.length < 200)
function add() {
  const r = picked.value?.reference, proof = file(calendar)
  if (!ready.value || !r || !proof) return
  update({ schedules: [...props.body.schedules, { scheduleId: null, orderLineId: selected.value,
    quantity: { value: exact(amount.value), uom: { owner: r.owner, contractId: r.owner, contractVersion: '1',
      evidenceId: r.id, evidenceVersion: r.version, contentDigest: r.digest } },
    requiredDate: { kind: 'DATE', date: day.value, instantUtc: null, node: node.value, timeZone: zone.value, calendar: proof },
    promisedDate: null, supplyTarget: null }] })
  amount.value = day.value = ''
}
</script>

<style scoped>
.schedules { display: grid; gap: 10px; min-width: 0; }
.fields { display: flex; gap: 12px; flex-wrap: wrap; align-items: end; }
label { display: grid; gap: 4px; min-width: 0; }
input, button, select { font: inherit; padding: 5px; min-width: 0; max-width: 100%; }
p { margin: 0; }
</style>
