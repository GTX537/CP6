<template>
  <template v-if="allowed">
    <form autocomplete="off" @submit.prevent="read">
      <label>{{ t('工单根 ID') }}<input v-model="input.rootId" name="rootId" placeholder="UUID" spellcheck="false" /></label>
      <label>{{ t('任务号') }}<input v-model="input.taskId" name="taskId" placeholder="UUID" spellcheck="false" /></label>
      <label>{{ t('任务版本') }}<input v-model="input.revision" name="revision" inputmode="numeric" :placeholder="t('指定版号')" /></label>
      <button type="submit" :disabled="busy">{{ busy ? t('查询中') : t('查询任务') }}</button>
    </form>
    <p v-if="error" role="alert">{{ error }}</p>
    <section v-if="task" aria-live="polite">
      <h3>
        {{ task.source.key.kind === 'EXEC' ? t('工序检验') : t('终检') }}
        <span>{{ t(taskStates[task.state]) }}</span>
      </h3>
      <dl>
        <div><dt>{{ t('任务号') }}</dt><dd>{{ task.id }}</dd></div>
        <div><dt>{{ t('任务版本') }}</dt><dd>{{ task.revision }}</dd></div>
        <div><dt>{{ t('检验周期') }}</dt><dd>{{ task.cycle }}</dd></div>
        <div><dt>{{ task.source.key.kind === 'EXEC' ? t('执行代次 ID') : t('产出号') }}</dt><dd>{{ task.source.key.sourceId }}</dd></div>
        <div><dt>{{ t('来源版本') }}</dt><dd>{{ task.source.key.revision }}</dd></div>
        <div v-if="task.source.key.kind === 'OUTPUT'"><dt>{{ t('质量来源号') }}</dt><dd>{{ task.source.head.id }}</dd></div>
        <div><dt>{{ t('计划实例') }}</dt><dd>{{ task.plan.id }}</dd></div>
        <div><dt>{{ t('检验计划') }}</dt><dd>{{ task.plan.planRef.id }} <span>{{ t('版本') }} {{ task.plan.planRef.version }}</span></dd></div>
        <div><dt>{{ t('检验策略') }}</dt><dd>{{ task.plan.policyRef.id }} <span>{{ t('版本') }} {{ task.plan.policyRef.version }}</span></dd></div>
        <div><dt>{{ t('总体数量') }}</dt><dd>{{ task.population.populationQuantity }}
          {{ task.population.unitKind === 'DISCRETE' ? t('（离散）') : t('（连续）') }}</dd></div>
        <div><dt>{{ t('单位 ID') }}</dt><dd>{{ task.plan.population.unitRef.id }} <span>{{ t('版本') }} {{ task.plan.population.unitRef.version }}</span></dd></div>
        <div><dt>{{ t('总体范围') }}</dt><dd>{{ task.population.ranges.map(rangeText).join('、') }}</dd></div>
        <div><dt>{{ t('成员集') }}</dt><dd>{{ task.population.memberSet.id }} <span>{{ t('版本') }} {{ task.population.memberSet.version }}</span></dd></div>
        <div v-if="task.population.lot"><dt>{{ t('批次引用') }}</dt><dd>{{ task.population.lot.id }} <span>{{ t('版本') }} {{ task.population.lot.version }}</span></dd></div>
      </dl>
      <div class="positions" tabindex="0" role="region" :aria-label="t('应测位置')">
        <table>
          <caption>{{ t('应测位置') }}（{{ task.slots.length }}）</caption>
          <thead><tr>
            <th scope="col">{{ t('要求') }}</th><th scope="col">{{ t('成员') }}</th><th scope="col">{{ t('范围') }}</th>
            <th scope="col">{{ t('测点') }}</th><th scope="col">{{ t('轮次') }}</th><th scope="col">{{ t('槽位 ID') }}</th>
          </tr></thead>
          <tbody>
            <tr v-for="slot in task.slots" :key="slot.id">
              <td>{{ slot.requirementId }} · {{ characteristics.get(slot.requirementId) }}</td>
              <td>{{ slot.memberId }}</td><td>{{ rangeText(slot.range) }}</td><td>{{ slot.pointId }}</td>
              <td>{{ slot.episode === '1' ? t('初测') : t('复测') }} · {{ slot.episode }}</td>
              <td><details><summary>{{ t('查看编号') }}</summary>{{ slot.id }}</details></td>
            </tr>
          </tbody>
        </table>
      </div>
      <p>{{ t('这里显示任务进度和应测位置。报工良品不代表检验合格，检验失败不会自动创建缺陷或扣减库存。') }}</p>
    </section>
  </template>
  <p v-else role="alert">{{ hidden }}</p>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onDeactivated, onMounted, reactive, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ipqcTarget, readIpqcTask, taskStates, type IpqcTask } from '@/api/mes/ipqcTask'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import type { QapRange } from '@/contracts/quality/ipqc.g'

const { t } = useI18n()
const hidden = computed(() => t('找不到该版本的检验任务或当前无权查看。'))
const permissions = usePermissionStore()
const allowed = computed(() => permissions.loaded && permissions.has('mes-quality-inspection:query')
  && permissions.has('mes-quality-inspection:ipqc.bind'))
const input = reactive({ rootId: '', taskId: '', revision: '' })
const task = shallowRef<IpqcTask>()
const characteristics = computed(() => new Map(task.value?.requirements.map(r => [r.id, r.characteristic])))
const rangeText = (range: QapRange) => `[${range.from}, ${range.to})`
const busy = ref(false), error = ref('')
let sequence = 0, identity = identityStamp()

function invalidate() {
  sequence++
  task.value = undefined
  busy.value = false
  error.value = ''
}

function reset() {
  invalidate()
  input.rootId = input.taskId = input.revision = ''
  identity = identityStamp()
}

function currentIdentity() {
  if (identity === identityStamp() && authenticationCanRead() && allowed.value) return true
  reset()
  return false
}

async function read() {
  if (!currentIdentity() || busy.value) return
  invalidate()
  const target = ipqcTarget(input)
  if (!target) {
    error.value = t('请填写有效的工单根 ID、任务号和正整数版号。')
    return
  }
  const request = sequence
  const current = () => request === sequence && currentIdentity()
  busy.value = true
  try {
    const result = await readIpqcTask(target)
    if (!current()) return
    if (!result) error.value = t('任务明细不完整或与查询条件不符，请核对后重试。')
    else if (result.source.key.kind === 'OUTPUT' && !permissions.has('mes-production-result:output.read')) error.value = hidden.value
    else task.value = result
  } catch (e) {
    if (!current()) return
    const status = (e as { response?: { status?: number } })?.response?.status
    error.value = status === 403 || status === 404 ? hidden.value : t('暂时无法读取检验任务，请稍后重试。')
  } finally {
    if (current()) busy.value = false
  }
}

// 同一步内改回原目标也要作废前一次请求。权限刷新或收回任何来源读权时一并清屏。
watch(input, invalidate, { flush: 'sync' })
watch(() => [permissions.loaded, ...permissions.actionKeys], reset, { flush: 'sync' })
onMounted(() => {
  window.addEventListener(AUTH_EVENT, reset)
  window.addEventListener('storage', currentIdentity)
})
onDeactivated(reset)
onBeforeUnmount(() => {
  invalidate()
  window.removeEventListener(AUTH_EVENT, reset)
  window.removeEventListener('storage', currentIdentity)
})
</script>

<style scoped>
summary { cursor: pointer; font-weight: 600; }
form, dl { display: grid; gap: 14px; margin: 16px 0 0; }
form { grid-template-columns: 1fr 1fr minmax(110px, .45fr) auto; align-items: end; }
label, dt, p { color: var(--el-text-color-regular); font-size: 14px; }
label { display: grid; gap: 6px; min-width: 0; }
input, button { box-sizing: border-box; min-width: 0; padding: 8px 10px; border: 1px solid var(--el-border-color); border-radius: 4px; font: inherit; }
input { color: inherit; background: var(--el-bg-color); }
button { color: white; background: var(--el-color-primary); border-color: var(--el-color-primary); cursor: pointer; }
button:disabled { opacity: .7; cursor: wait; }
[role=alert] { color: var(--el-color-danger); }
h3 { display: flex; align-items: center; gap: 12px; border-top: 1px solid var(--el-border-color-light); padding-top: 16px; }
h3 span { padding: 3px 8px; color: var(--el-color-primary); background: var(--el-color-primary-light-9); border-radius: 4px; font-size: 14px; }
dl { grid-template-columns: repeat(auto-fit, minmax(min(100%, 360px), 1fr)); }
dd { margin: 4px 0 0; }
dd span { display: inline-block; font-size: 13px; color: var(--el-text-color-regular); }
dd, td { overflow-wrap: anywhere; }
.positions { overflow-x: auto; margin-top: 18px; }
table { border-collapse: collapse; width: 100%; min-width: 710px; text-align: left; font-size: 14px; }
caption { text-align: left; font-weight: 600; padding-bottom: 8px; }
th, td { padding: 10px; border-bottom: 1px solid var(--el-border-color-light); }
th { background: var(--el-fill-color-light); }
td:nth-child(2) { width: 32%; }
td:last-child { width: 15%; color: var(--el-color-primary); }
p { line-height: 1.6; margin-bottom: 0; }
@media (max-width: 900px) { form { grid-template-columns: 1fr; } }
</style>
