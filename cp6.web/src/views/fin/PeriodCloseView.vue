<template>
  <div class="period-close">
    <div class="page-header">
      <h2>{{ t('会计期间 / 月结') }}</h2>
      <span class="subtitle">{{ t('结账=锁期；反结账危险（限高权限）') }}</span>
    </div>

    <el-card shadow="never">
      <div class="table-toolbar">
        <el-button size="small" @click="reload">{{ t('刷新') }}</el-button>
        <el-tag size="small" type="info">{{ t('共 {n} 条', { n: rows.length }) }}</el-tag>
        <span class="hint">{{ t('会计期间须按批准日历预建') }}</span>
        <template v-if="pending">
          <el-button size="small" :loading="busy" @click="recover">{{ t('查询原结果') }}</el-button>
          <el-button v-if="canRetry" v-permission="`fin-period:${pending.action}`" size="small" :disabled="busy" @click="run(pending)">{{ t('按原键重试') }}</el-button>
        </template>
      </div>

      <el-table :data="rows" border stripe size="small" max-height="620" v-loading="loading">
        <el-table-column :label="t('财年/期次')" width="140">
          <template #default="{ row }">FY{{ row.fiscalYear }} · P{{ row.periodNo }}</template>
        </el-table-column>
        <el-table-column :label="t('会计期间')" width="120">
          <template #default="{ row }">{{ row.year }}-{{ String(row.month).padStart(2, '0') }}</template>
        </el-table-column>
        <el-table-column :label="t('起止日期')" width="220">
          <template #default="{ row }">{{ fmtDate(row.periodStart) }} ~ {{ fmtDate(row.periodEnd) }}</template>
        </el-table-column>
        <el-table-column :label="t('状态')" width="100" align="center">
          <template #default="{ row }">
            <el-tag :type="statusType(row.status)" size="small">{{ t(PERIOD_STATUS_LABEL[row.status] || '状态未知') }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column prop="closedBy" :label="t('结账人')" width="120" show-overflow-tooltip />
        <el-table-column :label="t('结账时间')" width="170">
          <template #default="{ row }">{{ row.closedAt ? fmtDateTime(row.closedAt) : '' }}</template>
        </el-table-column>
        <el-table-column :label="t('操作')" width="200" fixed="right">
          <template #default="{ row }">
            <el-button v-if="row.status === 0" v-permission="'fin-period:close'" link type="primary" size="small" @click="preCheck(row)">{{ t('结账预检') }}</el-button>
            <el-button v-if="row.status === 0" v-permission="'fin-period:close'" :disabled="!!pending || busy" link type="success" size="small" @click="confirm(row, 'close')">{{ t('结账') }}</el-button>
            <el-button v-if="row.status === 1" v-permission="'fin-period:reopen'" :disabled="!!pending || busy" link type="warning" size="small" @click="confirm(row, 'reopen')">{{ t('反结账') }}</el-button>
          </template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'
import { isAxiosError } from 'axios'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import { periodApi } from '@/api/fin/fin'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { PERIOD_STATUS_LABEL, type FiscalPeriod, type FiscalPeriodAction } from '@/types/fin/fin'
import { clearPeriodCommand, isCurrentPeriodCommand, matchesPeriodResult, readPeriodCommand, savePeriodCommand, type PeriodCommand } from './periodCloseRecovery'

const { t } = useI18n()

const rows = ref<FiscalPeriod[]>([])
const loading = ref(false)
const busy = ref(false)
const pending = ref(readPeriodCommand())
const canRetry = ref(false)
let listRequest = 0
let checkRequest = 0
let commandRequest = 0

async function reload() {
  const request = ++listRequest
  ++checkRequest
  const stamp = identityStamp()
  loading.value = true
  try {
    const res = await periodApi.list(undefined, true)
    if (request === listRequest && stamp === identityStamp()) rows.value = res?.data || []
  } catch (error) {
    if (request === listRequest && stamp === identityStamp()) {
      rows.value = []
      showError(error)
    }
  } finally {
    if (request === listRequest) loading.value = false
  }
}

async function preCheck(row: FiscalPeriod) {
  const request = ++checkRequest
  const stamp = identityStamp()
  try {
    await periodApi.preCloseCheck(row.id)
    if (request === checkRequest && stamp === identityStamp()) ElMessage.success(t('预检通过，可以结账'))
  } catch (error) {
    if (request === checkRequest && stamp === identityStamp()) showError(error)
  }
}

async function confirm(row: FiscalPeriod, action: FiscalPeriodAction) {
  if (pending.value || busy.value) return
  const stamp = identityStamp()
  const ym = `${row.year}-${String(row.month).padStart(2, '0')}`
  try {
    if (action === 'close') await ElMessageBox.confirm(t('确认结账 {ym}？结账后该期间不能再记账。', { ym }), t('结账'), { type: 'warning' })
    else await ElMessageBox.confirm(t('反结账是危险动作（已报税月份重开=改历史）。确认反结账 {ym}？', { ym }), t('反结账'),
      { type: 'warning', confirmButtonClass: 'el-button--danger' })
  } catch { return }
  if (stamp !== identityStamp() || readPeriodCommand() || !rows.value.some(current => current.id === row.id && current.status === row.status)) return

  try { pending.value = savePeriodCommand(row.id, action) }
  catch { ElMessage.error(t('无法保存原操作，请检查浏览器存储')); return }
  await run(pending.value)
}

async function run(command: PeriodCommand, readOnly = false) {
  if (busy.value || !isCurrentPeriodCommand(command)) return
  const request = ++commandRequest
  ++checkRequest
  busy.value = true
  canRetry.value = false
  const current = () => request === commandRequest && isCurrentPeriodCommand(command)
  try {
    const response = readOnly ? await periodApi.original(command.periodId, command.commandId)
      : await periodApi.operate(command.periodId, command.action, command.commandId)
    if (!current()) return
    if (!matchesPeriodResult(command, response?.data)) {
      ElMessage.warning(t('会计期间操作结果待确认，请查询原结果'))
      return
    }
    clearPeriodCommand(command)
    pending.value = undefined
    ElMessage.success(t(command.action === 'close' ? '已结账' : '已反结账'))
    await reload()
  } catch (error) {
    if (!current()) return
    const status = isAxiosError(error) ? error.response?.status : undefined
    const reason = isAxiosError(error) ? error.response?.data?.message : undefined
    if (!readOnly && status === 400) {
      clearPeriodCommand(command)
      pending.value = undefined
      ElMessage.error(t(typeof reason === 'string' ? reason : '请求失败'))
    } else if (!readOnly && reason === 'TECHNICAL_RETRY') {
      canRetry.value = true
      ElMessage.warning(t('本次会计期间操作已回滚，可按原键重试'))
    } else {
      if (readOnly && status === 404) canRetry.value = true
      ElMessage.warning(t('会计期间操作结果待确认，请查询原结果'))
    }
  } finally {
    if (request === commandRequest) busy.value = false
  }
}

async function recover() {
  if (pending.value) await run(pending.value, true)
}

function statusType(status: number) {
  if (status === 0) return 'success'
  if (status === 3) return 'warning'
  return 'info'
}

function showError(error: unknown) {
  const code = isAxiosError(error) ? error.response?.data?.message : undefined
  ElMessage.error(t(typeof code === 'string' ? code : '请求失败'))
}

function identityChanged() {
  ++commandRequest
  busy.value = false
  canRetry.value = false
  pending.value = readPeriodCommand()
  rows.value = []
  void reload()
}

function fmtDate(v?: string): string { return v ? v.slice(0, 10) : '' }
function fmtDateTime(v?: string): string { return v ? v.replace('T', ' ').slice(0, 19) : '' }

onMounted(() => { window.addEventListener(AUTH_EVENT, identityChanged); void reload() })
onUnmounted(() => { window.removeEventListener(AUTH_EVENT, identityChanged); ++listRequest; ++checkRequest; ++commandRequest })
</script>

<style scoped>
.period-close { padding: 16px; }
.page-header { margin-bottom: 12px; }
.page-header h2 { margin: 0; color: #303133; font-size: 20px; font-weight: 650; }
.subtitle { color: #909399; font-size: 12px; }
.table-toolbar { margin-bottom: 8px; display: flex; gap: 8px; align-items: center; }
.hint { color: #909399; font-size: 12px; }
</style>
