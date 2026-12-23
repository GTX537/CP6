<template>
  <section class="kit-planning" aria-labelledby="kit-heading">
    <h2 id="kit-heading">配方版本与组拆计划</h2>
    <p>预览、冻结和批准均不扣库存、不预占许可。拆套必须有已提交的完整组成和仍在库的原套件，不能从旧订单推算。</p>
    <p v-if="conflicting" role="alert">{{ copy.rejected }}</p>
    <p v-else-if="error" role="alert">{{ error }}</p>
    <p v-if="notice" role="status">{{ notice }}</p>
    <div v-if="pending" class="recovery">
      <template v-if="conflicting">
        <details>
          <summary>{{ copy.compare }}</summary>
          <h3>{{ copy.attempted }}</h3><pre>{{ JSON.stringify(pending.command, null, 2) }}</pre>
          <h3>{{ copy.original }}</h3><pre>{{ JSON.stringify(conflicting, null, 2) }}</pre>
        </details>
        <button :disabled="busy || !canRead" @click="restart">{{ copy.restart }}</button>
      </template>
      <template v-else-if="pending.state === 'UNKNOWN'">
        <strong>提交结果待核实</strong>
        <button :disabled="busy || !canRead" @click="recover">查原键</button>
      </template>
      <template v-else>
        <strong>本次已回滚</strong>
        <button :disabled="busy || !can(pending.command.action)" @click="submit(pending.command)">同键重试</button>
        <button :disabled="busy" @click="discardRetry">放弃本次重试</button>
      </template>
      <span>{{ commandName(pending.command) }} · {{ pending.command.operationId }}</span>
    </div>
    <fieldset :disabled="locked">
      <legend>查询与新建</legend>
      <label>套件编码 <input v-model.trim="filter" maxlength="100" @input="resetList" /></label>
      <button @click="load(1)">查询计划</button>
      <button v-if="can('DEFINE')" data-test="new" @click="openForm('DEFINE')">新建配方</button>
      <button v-if="page > 1" @click="load(page - 1)">上一页</button>
      <button v-if="rows.length === 50" @click="load(page + 1)">下一页</button>
    </fieldset>
    <table v-if="rows.length">
      <thead><tr><th>套件 / 单号</th><th>类型</th><th>版本</th><th>状态</th><th>操作</th></tr></thead>
      <tbody><tr v-for="row in rows" :key="row.reference.id">
        <td>{{ row.sku }} · {{ row.name }}<small v-if="row.kind === 'ORDER'">{{ row.reference.id }}</small></td>
        <td>{{ row.kind === 'DEFINITION' ? '配方' : row.direction === 'ASSEMBLE' ? '组套' : '拆套' }}</td>
        <td>{{ row.reference.version }}</td><td>{{ labels[row.state] }}</td>
        <td><button :disabled="locked" @click="open(row)">查看</button>
          <button v-if="row.kind === 'DEFINITION' && row.state === 'ACTIVE' && can('CREATE')" :disabled="locked" @click="openForm('CREATE', row)">新建组套</button>
          <button v-for="op in row.actions.filter(can)" :key="op" :disabled="locked" @click="openForm(op, row)">{{ names[op] }}</button>
        </td>
      </tr></tbody>
    </table>
    <p v-else-if="loaded && !busy">本页没有可见计划。</p>
    <article v-if="record">
      <h3>{{ record.snapshot.definition.sku }} · {{ record.snapshot.definition.name }}　版本 {{ record.reference.version }}</h3>
      <button v-if="Number(record.reference.version) > 1 && !mode" :disabled="locked" @click="previous">查看上一版</button>
      <button v-if="record.composition && target && !mode && can('CREATE') && sameRef(record.reference, target.reference)"
        :disabled="locked" @click="openForm('CREATE', target)">按原组成新建拆套</button>
      <p>冻结基线 {{ record.snapshot.recipe.baseline.id }} · 版本 {{ record.snapshot.recipe.baseline.version }} · 生产用途</p>
      <p>每 {{ record.snapshot.recipe.output.quantity }} {{ record.snapshot.recipe.output.unit.profile.code }} 需要</p>
      <ul><li v-for="line in record.snapshot.recipe.inputs" :key="line.occurrenceId">
        {{ line.item.name }}　{{ line.quantity }} {{ line.unit.profile.code }} · 规格 {{ line.item.specification.id }} / {{ line.item.specification.version }}
      </li></ul>
      <p v-if="record.snapshot.order">订单原量 {{ record.snapshot.order.quantity }} {{ record.snapshot.plan?.conversion.profile.code }}，配方版本 {{ record.snapshot.order.definition.version }}</p>
    </article>

    <fieldset v-if="mode" :disabled="locked">
      <legend>{{ formName }}</legend>
      <template v-if="options && (mode === 'DEFINE' || mode === 'REVISE')">
        <label>套件编码 <input v-model.trim="sku" data-test="sku" :readonly="mode === 'REVISE'" maxlength="100" /></label>
        <label>名称 <input v-model.trim="name" data-test="name" maxlength="100" /></label>
        <label>成套产品和工程基线
          <select v-model="productId" data-test="product" @change="components = []">
            <option value="">请选择已批准产品</option>
            <option v-for="p in options.products.filter(p => p.baseline)" :key="p.reference.id" :value="p.reference.id">
              {{ p.label }} · {{ p.baseline?.id }} / {{ p.baseline?.version }}
            </option>
          </select>
        </label>
        <label>组件库存身份（可多选）
          <select v-model="components" data-test="components" multiple>
            <option v-for="p in options.products.filter(p => p.reference.id !== productId)" :key="p.reference.id" :value="p.reference.id">{{ p.label }} · {{ p.reference.version }}</option>
          </select>
        </label>
        <label v-if="options.substitutions?.length">已核准的替代解析
          <select v-model="resolutionIds" multiple>
            <option v-for="s in options.substitutions" :key="s.operationId" :value="s.operationId">{{ s.occurrenceId }} · {{ s.operationId }}</option>
          </select>
        </label>
        <p>所需数量、规格、单位和工序从冻结工程原件读取。缺少准确审批依据时无法保存。</p>
      </template>
      <template v-if="options && (mode === 'CREATE' || mode === 'EDIT')">
        <p v-if="record?.composition">按原组成 {{ record.composition.id }} 拆套，限原成套批次的在库份额。</p>
        <label>原始数量 <input v-model.trim="quantity" inputmode="decimal" maxlength="22" /></label>
        <label>单位 <select v-model="unitId"><option value="">选择单位</option>
          <option v-for="u in options.units" :key="u.reference.id" :value="u.reference.id">{{ u.profile.code }} · {{ u.profile.numerator }}/{{ u.profile.denominator }}</option>
        </select></label>
        <label>输出仓位 <select v-model="destination"><option value="">选择位置</option>
          <option v-for="p in options.locations.filter(p => sameId(p.siteId, record?.snapshot.recipe.site.id))" :key="p.id" :value="p.id">{{ p.warehouse }} / {{ p.location }}</option>
        </select></label>
        <label>来源库存（可多选）<select v-model="poolIds" multiple>
          <option v-for="p in options.pools" :key="p.id" :value="p.id">{{ p.product }} · {{ p.warehouse }} / {{ p.location }} · {{ p.lot }}</option>
        </select></label>
        <button :disabled="!poolIds.length" @click="selectStock">读取可用份额</button>
        <p v-if="cut && !ranges.length">没有符合本配方和当前用途的可用份额。</p>
        <div v-for="(p, index) in ranges" :key="index" class="range">
          <label><input v-model="p.use" type="checkbox" />{{ p.rootId }} · [{{ p.start }}, {{ p.end }})</label>
          <label>起点 <input v-model.trim="p.from" :disabled="!p.use" inputmode="decimal" /></label>
          <label>终点 <input v-model.trim="p.to" :disabled="!p.use" inputmode="decimal" /></label>
        </div>
        <button :disabled="!cut || !reason" @click="preview">预览组成</button>
      </template>
      <label v-if="options && ['DEFINE','CREATE'].includes(mode)">所属部门
        <select v-model="department"><option v-if="options.allowsUnbound" value="">不绑定</option>
          <option v-for="d in options.departments" :key="d.id" :value="d.id">{{ d.name }}</option>
        </select>
      </label>
      <label>操作原因 <input v-model.trim="reason" data-test="reason" maxlength="500" /></label>
      <button v-if="options && more" @click="nextOptions">加载更多候选</button>
      <button data-test="confirm" :disabled="!can(mode) || !reason || (['CREATE','EDIT'].includes(mode) && !previewPlan)" @click="send">确认{{ formName }}</button>
      <button data-test="close" @click="resetForm">关闭草稿</button>
    </fieldset>
    <article v-if="plan">
      <h3>组成计划 · {{ plan.kitBaseQuantity }} {{ record?.snapshot.recipe.output.item.base.profile.code }}</h3>
      <p>物理指令 {{ plan.instruction.id }} · 尚未发出，执行时须重新检查用途和容量。</p>
      <ul><li v-for="input in plan.inputs" :key="input.pick.rootId + input.pick.from">
        投入 {{ itemName(input.pick.occurrenceId) }} {{ input.quantity }} · {{ input.place.warehouse }} / {{ input.place.location }} · Root {{ input.pick.rootId }} [{{ input.pick.from }}, {{ input.pick.to }})
      </li>
      <li v-for="o in plan.outputs" :key="o.occurrenceId">产出 {{ o.item.name }} {{ o.baseQuantity }} {{ o.item.base.profile.code }} · {{ o.place.warehouse }} / {{ o.place.location }} · 计划批号 {{ o.lot }}</li></ul>
    </article>
  </section>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import i18n from '@/i18n'
import { kitPlanning as api, type KitAction, type KitCommand, type KitOptions, type KitPick, type KitPlan,
  type KitRecord, type KitStock, type KitSummary, type KitSelection } from '@/api/wms/kitPlanning'
import { actionGrant, clearRecord, matches, pendingRecord, persist, sameBody, sameId, sameRef, sameWire, validCommand,
  validRef, type Pending } from './kitPlanRecovery'
import { assemblySource, matchesMaterials, matchesPreview, validStock, validTargets } from './kitPlanResponses'
import { kitPlanMessages } from './kitPlanMessages'
import { stockCutId } from './stockSourceCutPage'

const names: Record<KitAction, string> = { DEFINE: '新建配方', REVISE: '新建版本', ACTIVATE: '发布配方', RETIRE: '停用配方',
  CREATE: '新建组套订单', EDIT: '修改草稿', APPROVE: '批准计划', PREPARE: '冻结计划', CANCEL: '取消计划' }
const labels: Record<string, string> = { ACTIVE: '已发布', RETIRED: '已停用', DRAFT: '草稿', PREPARED: '已冻结', APPROVED: '已批准', CANCELLED: '已取消' }
const permission = usePermissionStore()
const copy = computed(() => kitPlanMessages[i18n.global.locale?.value as keyof typeof kitPlanMessages] ?? kitPlanMessages['zh-CN'])
const canRead = computed(() => permission.loaded && permission.has('wms-kitting:query'))
const can = (action: KitAction) => canRead.value && permission.has('wms-kitting:' + actionGrant[action])
const rows = ref<KitSummary[]>([]), record = ref<KitRecord>(), options = ref<KitOptions>(), mode = ref<KitAction>()
const source = ref<ReturnType<typeof assemblySource>>()
const formName = computed(() => mode.value === 'CREATE' && source.value ? copy.value.disassemble : mode.value && names[mode.value])
function commandName(c: KitCommand) {
  return c.action === 'CREATE' && c.order?.direction === 'DISASSEMBLE' ? copy.value.disassemble : names[c.action]
}
const pending = ref<Pending | null>(null), error = ref(''), notice = ref(''), busy = ref(false), blocked = ref(false)
const page = ref(1), filter = ref(''), loaded = ref(false), target = ref<KitSummary>()
const more = ref(false), optionPage = ref(1)
const locked = computed(() => busy.value || !canRead.value || blocked.value || !!pending.value)
const sku = ref(''), name = ref(''), productId = ref(''), components = ref<string[]>([]), department = ref(''), reason = ref('')
const resolutionIds = ref<string[]>([])
const quantity = ref(''), unitId = ref(''), destination = ref(''), poolIds = ref<string[]>([])
const ranges = ref<(KitPick & { use: boolean; start: string; end: string })[]>([])
const conflicting = ref<KitCommand>()
const cut = ref<KitStock>(), previewPlan = ref<{ command: KitCommand; plan: KitPlan }>()
const plan = computed(() => previewPlan.value?.plan ?? (mode.value === 'EDIT' || mode.value === 'CREATE' ? undefined : record.value?.snapshot.plan))
function itemName(id: string) {
  const recipe = record.value?.snapshot.recipe
  const item = recipe && [recipe.output, ...recipe.inputs].find(x => sameId(x.occurrenceId, id))?.item
  return item ? item.name + '（' + item.base.profile.code + '）' : '来源待核实'
}
let sequence = 0, stockRequest = 0, alive = true, stamp = identityStamp(), objectId = '', requestId = ''
function resetForm() {
  sequence++; busy.value = false; requestId = ''; objectId = ''
  mode.value = undefined; target.value = undefined; record.value = undefined; options.value = undefined; source.value = undefined
  sku.value = name.value = productId.value = department.value = reason.value = ''
  more.value = false; optionPage.value = 1
  components.value = []; resolutionIds.value = []; quantity.value = unitId.value = destination.value = ''; poolIds.value = []
  cut.value = undefined; ranges.value = []; previewPlan.value = undefined; conflicting.value = undefined
}
function resetList() { resetForm(); rows.value = []; loaded.value = false }
watch([productId, components, resolutionIds, sku, name, department, ranges, reason], () => { requestId = ''; previewPlan.value = undefined }, { deep: true, flush: 'sync' })
watch([quantity, unitId, destination, poolIds], () => {
  stockRequest++; requestId = ''; cut.value = undefined; ranges.value = []; previewPlan.value = undefined
}, { deep: true, flush: 'sync' })
function restore() {
  try { pending.value = pendingRecord() }
  catch { blocked.value = true; error.value = '无法核实上次提交，请保留本页记录并联系管理员。' }
}
function identity() {
  if (stamp === identityStamp()) return
  stamp = identityStamp(); resetList(); pending.value = null; blocked.value = false; notice.value = error.value = ''; restore()
}
watch(() => [canRead.value, permission.has('wms-stock:query'), ...Object.keys(names).map(k => can(k as KitAction))],
  () => { resetList(); notice.value = ''; error.value = '权限已变化，请重新查询。' }, { flush: 'sync' })
function begin() {
  identity()
  error.value = ''; busy.value = true
  const id = ++sequence, at = stamp
  return () => alive && id === sequence && at === identityStamp() && canRead.value
}
const messages: Record<string, string> = {
  KIT_STOCK_CHANGED: '库存或限制已变化，请重新选择份额。', KIT_LINE_QUANTITY_MISMATCH: '所选份额与配方需求不一致，请调整。',
  KIT_REVISION_STALE: '版本已变化，请重新查询。',
  KIT_SOURCE_CHANGED: '工程依据已变化，请重新选择。', KIT_DEFINITION_STALE: '配方已换版，请重新选择。',
  KIT_STOCK_USE_UNPROVEN: '当前用途缺少完整库存证明，不能冻结。', KIT_STOCK_COVERAGE_UNKNOWN: '库存限制尚未核实，请稍后重查。',
  KIT_COMPOSITION_REQUIRED: '无法核实原组成，不能准备拆套。', PROFILE_NOT_SUPPORTED: '暂不支持该物料几何。',
  KIT_RANGE_OVERLAP: '所选份额重叠，请调整。', KIT_MAPPING_UNPROVEN: '库存产品与冻结配方不匹配，请重新选择。',
  RESOURCE_NOT_FOUND: '无法读取该记录，请重新查询。', TECHNICAL_RETRY: '本次已回滚，可用原键重试。',
}
function message(code: string) {
  if (code === 'KIT_RECIPE_NOT_EXACT') return copy.value.notExact
  if (code === 'KIT_COMMAND_CONFLICT') return copy.value.conflict
  return String(i18n.global.t(messages[code] ?? '未能完成操作，请核对当前权限、版本和输入。'))
}
async function read(work: (current: () => boolean) => Promise<void>, unchanged = () => true) {
  if (locked.value) return
  const current = begin()
  try { await work(() => current() && unchanged()) }
  catch (e: any) { if (current() && unchanged()) { error.value = message(e?.response?.data?.message); if (e?.response?.status === 404) resetList() } }
  finally { if (current()) busy.value = false }
}
async function load(number: number) {
  if (locked.value) return
  resetList()
  await read(async current => {
    const list = await api.list(filter.value, number)
    if (!current()) return
    if (!validTargets(list)) throw Error()
    rows.value = list; page.value = number; loaded.value = true
  })
}
async function open(row: KitSummary, version = row.reference.version) {
  if (locked.value) return
  resetForm()
  await read(async current => {
    const result = await api.read(row.reference.id, version)
    if (!current()) return
    if (!validRef(result?.reference) || !sameId(result.reference.id, row.reference.id) || result.reference.version !== version ||
      result.snapshot?.kind !== row.kind || version === row.reference.version && (!sameRef(result.reference, row.reference) ||
        result.snapshot.state !== row.state || row.kind === 'ORDER' && result.snapshot.order?.direction !== row.direction) ||
      result.composition != null && !assemblySource(result)) {
      error.value = copy.value.readAgain
      return
    }
    target.value = row; record.value = result
  })
}
function previous() { if (target.value && record.value) void open(target.value, String(BigInt(record.value.reference.version) - 1n)) }
async function openForm(action: KitAction, row?: KitSummary) {
  if (locked.value || !can(action)) return
  notice.value = ''
  if (row) {
    const reverse = action === 'CREATE' && row.kind === 'ORDER'
    const opened = reverse ? assemblySource(record.value) : undefined
    if (reverse && (!opened || !sameRef(opened.reference, row.reference))) {
      resetForm(); error.value = copy.value.readAgain; return
    }
    await open(row)
    if (!sameRef(record.value?.reference, row.reference)) return
    if (opened) {
      if (!sameWire(opened, assemblySource(record.value))) {
        resetForm(); error.value = copy.value.readAgain; return
      }
      source.value = opened
    }
  } else resetForm()
  objectId = ['DEFINE','CREATE'].includes(action) ? crypto.randomUUID() : row!.reference.id
  if (!['DEFINE','REVISE','CREATE','EDIT'].includes(action)) { mode.value = action; return }
  await read(async current => {
    const d = record.value?.snapshot.definition, o = record.value?.snapshot.order
    // 修改拆套草稿时当前记录是拆套单，须按其已存前驱读取组套原单。
    if (action === 'EDIT' && o?.direction === 'DISASSEMBLE') {
      if (!validRef(o.predecessor, 'Main.Wms.KitComposition.v1')) { error.value = copy.value.readAgain; return }
      const prior = await api.read(o.predecessor.id)
      if (!current()) return
      const checked = assemblySource(prior)
      if (!checked || !sameRef(checked.composition, o.predecessor, 'Main.Wms.KitComposition.v1') ||
        !sameRef(checked.definition, o.definition) || !sameId(checked.occurrenceId, record.value?.snapshot.recipe.output.occurrenceId)) {
        error.value = copy.value.readAgain; return
      }
      source.value = checked
    }
    const result = await api.options()
    if (!current()) return
    options.value = result; mode.value = action; more.value = !!result.hasMore
    if (action === 'REVISE' && d) {
      sku.value = d.sku; name.value = d.name; productId.value = d.product.id; components.value = d.components.map(p => p.id)
      resolutionIds.value = d.substitutions.map(x => x.operationId)
    }
    if (action === 'EDIT' && o) {
      quantity.value = o.quantity; unitId.value = o.unit.id; destination.value = o.destinationId
      poolIds.value = [...new Set(o.picks.map(p => stockCutId(p.poolId)!))]
    }
  })
}
async function nextOptions() {
  await read(async current => {
    const next = await api.options(optionPage.value + 1)
    const opt = options.value
    if (!current() || !opt) return
    opt.products.push(...next.products); opt.units.push(...next.units); opt.pools.push(...next.pools)
    opt.substitutions = [...(opt.substitutions ?? []), ...(next.substitutions ?? [])]
    optionPage.value++; more.value = !!next.hasMore
  })
}
function selection(): KitSelection | undefined {
  const o = record.value!.snapshot.order
  const original = source.value
  const createReverse = mode.value === 'CREATE' && target.value?.kind === 'ORDER'
  const definition = o?.definition ?? record.value!.reference
  if (createReverse || o?.direction === 'DISASSEMBLE') {
    if (!original || !sameRef(original.definition, definition) ||
      (createReverse ? !sameWire(original, assemblySource(record.value)) || !sameRef(original.reference, target.value?.reference)
        : !sameRef(original.composition, o?.predecessor, 'Main.Wms.KitComposition.v1'))) return
    return { orderId: objectId, definition, direction: 'DISASSEMBLE', predecessor: original.composition, poolIds: [...poolIds.value] }
  }
  if (original || o?.predecessor) return
  return { orderId: objectId, definition, direction: 'ASSEMBLE', predecessor: null, poolIds: [...poolIds.value] }
}
async function selectStock() {
  if (locked.value || !record.value || !options.value) return
  cut.value = undefined; ranges.value = []; previewPlan.value = undefined
  const selected = selection()
  if (!selected) { error.value = copy.value.readAgain; return }
  const input: KitSelection = JSON.parse(JSON.stringify(selected))
  const snapshot = record.value.snapshot, opt = options.value, revision = stockRequest
  await read(async current => {
    const result = await api.select(structuredClone(input))
    if (!current()) return
    if (!matchesMaterials(snapshot.definition, snapshot.recipe) ||
      !validStock(result, input, snapshot.recipe, opt, source.value)) { error.value = copy.value.stockMismatch; return }
    const checked = result.ranges.map(p => ({ occurrenceId: p.occurrenceId, poolId: p.poolId, rootId: p.root.rootId,
      from: p.from, to: p.to, use: true, start: p.from, end: p.to }))
    ranges.value = checked
    cut.value = result
  }, () => sameId(input.orderId, objectId) && revision === stockRequest)
}
function command(): KitCommand | undefined {
  const action = mode.value
  if (!action || !can(action)) return
  requestId ||= crypto.randomUUID()
  const create = action === 'DEFINE' || action === 'CREATE'
  const c: KitCommand = { action, objectId, operationId: requestId, expected: create ? null : target.value!.reference,
    reason: reason.value, departmentId: create ? department.value || null : null, definition: null, order: null }
  const opt = options.value
  if (opt && (action === 'REVISE' || action === 'DEFINE')) {
    const product = opt.products.find(p => sameId(p.reference.id, productId.value))
    if (!product?.baseline) return
    c.definition = { sku: sku.value, name: name.value, product: product.reference, baseline: product.baseline,
      components: opt.products.filter(p => components.value.includes(p.reference.id)).map(p => p.reference),
      substitutions: (opt.substitutions ?? []).filter(x => resolutionIds.value.includes(x.operationId)) }
  }
  if (opt && cut.value && (action === 'CREATE' || action === 'EDIT')) {
    const unit = opt.units.find(x => sameId(x.reference.id, unitId.value))
    if (!unit) return
    const selected = selection()
    if (!selected) { error.value = copy.value.readAgain; return }
    const { definition, direction, predecessor } = selected
    c.order = { definition, direction, predecessor, unit: unit.reference, quantity: quantity.value, destinationId: destination.value,
      stockDigest: cut.value.manifest.contentDigest, picks: ranges.value.filter(p => p.use).map(({ use, start, end, ...pick }) => pick) }
  }
  return validCommand(c) ? c : undefined
}
async function preview() {
  if (locked.value) return
  previewPlan.value = undefined
  error.value = ''
  const c = command()
  const stock = cut.value, recipe = record.value?.snapshot.recipe, opt = options.value
  if (!c || !stock || !recipe || !opt) { error.value ||= '请填写数量、仓位、份额和操作原因。'; return }
  const frozen: KitCommand = JSON.parse(JSON.stringify(c))
  await read(async current => {
    const result = await api.preview(structuredClone(frozen))
    if (!current()) return
    if (!matchesPreview(result, frozen, stock, recipe, opt, source.value)) {
      error.value = source.value ? copy.value.stockMismatch : copy.value.readAgain
      return
    }
    previewPlan.value = { command: frozen, plan: result }
  }, () => sameId(requestId, frozen.operationId) && sameId(objectId, frozen.objectId) && mode.value === frozen.action)
}
function discardRetry() {
  if (pending.value?.state !== 'RETRY' || busy.value) return
  clearRecord(pending.value.command); pending.value = null; requestId = ''; previewPlan.value = undefined
}
function restart() {
  if (!canRead.value || busy.value || !pending.value?.conflict || !conflicting.value) return
  clearRecord(pending.value.command); pending.value = null
  notice.value = error.value = ''
  void load(1)
}
async function submit(c: KitCommand, lookup = false) {
  if (!canRead.value || busy.value || blocked.value || conflicting.value || !lookup && (!can(c.action) || pending.value?.state === 'UNKNOWN')) return
  const current = begin()
  try {
    if (!lookup) pending.value = persist(c, 'UNKNOWN')
    const response = lookup ? await api.original(c.operationId) : await api.command(JSON.parse(JSON.stringify(c)))
    if (!current() || !pending.value || !sameBody(pending.value.command, c)) return
    if (lookup && pending.value.conflict) {
      const original = response?.command
      if (validCommand(original) && sameId(original.operationId, c.operationId) && !sameBody(c, original) && matches(original, response)) {
        conflicting.value = original
      } else error.value = '回执不完整或与原请求不符，请仅查原键。'
      return
    }
    if (!matches(c, response)) { error.value = '回执不完整或与原请求不符，请仅查原键。'; return }
    clearRecord(c); pending.value = null
    resetForm()
    notice.value = commandName(c) + '已保存，版本 ' + response.result.reference.version + '，未产生库存数量变化。'
    await load(1)
  } catch (e: any) {
    if (!current()) return
    const status = e?.response?.status, code = e?.response?.data?.message
    if (!pending.value) { blocked.value = true; error.value = '无法保存原请求，已停止提交。'; return }
    if (!sameBody(pending.value.command, c)) return
    if (!lookup && status === 409 && code === 'KIT_COMMAND_CONFLICT') {
      pending.value = persist(c, 'UNKNOWN', true); error.value = message(code); return
    }
    if (!lookup && status === 503 && code === 'TECHNICAL_RETRY') {
      pending.value = persist(c, 'RETRY'); error.value = message(code); return
    }
    if (!lookup && [400, 403, 404, 409, 412, 413, 422].includes(status) && code !== 'KIT_COMMAND_CONFLICT') {
      clearRecord(c); pending.value = null; requestId = ''; previewPlan.value = undefined
      error.value = message(code)
      if (status === 403 || status === 404) resetList()
      return
    }
    error.value = code === 'KIT_COMMAND_CONFLICT' ? message(code) : '暂未核实提交结果，请保留原键继续查询。'
  } finally { if (current()) busy.value = false }
}
function send() {
  if (locked.value) return
  error.value = ''
  const c = command()
  if (!c) { previewPlan.value = undefined; error.value ||= '请补齐产品、基线、组件和操作原因。'; return }
  if (c.order && (!previewPlan.value || !sameBody(c, previewPlan.value.command))) {
    previewPlan.value = undefined; error.value = '订单已变化，请重新预览。'; return
  }
  void submit(JSON.parse(JSON.stringify(c)))
}
function recover() { if (pending.value?.state === 'UNKNOWN') void submit(pending.value.command, true) }
onMounted(() => {
  window.addEventListener(AUTH_EVENT, identity); window.addEventListener('storage', identity)
  restore()
  if (pending.value) recover()
  else void load(1)
})
onBeforeUnmount(() => {
  alive = false; sequence++
  window.removeEventListener(AUTH_EVENT, identity); window.removeEventListener('storage', identity)
})
</script>

<style scoped>
.kit-planning { margin-bottom: 24px; color: var(--el-text-color-primary); }
fieldset, .recovery, .range { display: flex; flex-wrap: wrap; gap: 12px; align-items: end; }
fieldset, article, .recovery { margin: 16px 0; padding: 16px; border: 1px solid var(--el-border-color); border-radius: 6px; }
label, small { display: grid; gap: 4px; }
input, select, button { font: inherit; padding: 6px 10px; color: inherit; background: var(--el-bg-color); border: 1px solid var(--el-border-color); border-radius: 4px; max-width: 100%; }
button { color: var(--el-color-primary); cursor: pointer; margin-right: 6px; }
button:disabled { opacity: .55; cursor: default; }
table { width: 100%; border-collapse: collapse; text-align: left; }
td, th { padding: 10px 8px; border-bottom: 1px solid var(--el-border-color); overflow-wrap: anywhere; }
small, p { color: var(--el-text-color-secondary); }
[role=alert] { color: var(--el-color-danger); }
[role=status] { color: var(--el-color-success); }
.range { width: 100%; }
.range label:first-child { display: flex; align-items: center; overflow-wrap: anywhere; }
.recovery details { width: 100%; }
.recovery pre { white-space: pre-wrap; overflow-wrap: anywhere; }
</style>
