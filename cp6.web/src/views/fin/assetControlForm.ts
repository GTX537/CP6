import { uuid, validWorkload, type Item, type Kind } from './assetControl'

type Choice = [string, string]
type Field = { key: string; label: string; date?: boolean; options?: Choice[] }
type Form = Record<string, string>
const methods: Choice[] = [['1','直线法'], ['2','双倍余额递减法'], ['3','年数总和法'], ['4','工作量法']]
const mode: Choice[] = [['INHERIT','明确继承类别'], ['OVERRIDE','明确指定']]
const meta: Field[] = [{ key: 'location', label: '位置' }, { key: 'custodian', label: '保管人' }, { key: 'remarks', label: '备注' }]
export const labels: Record<string,string> = {
  PROPOSED: '财务提案已保存，尚未生效', DRAFT: '草稿', SUBMITTED: '已送审', PUBLISHED: '已发布', IN_USE: '在用', FULLY_DEPRECIATED: '已折足',
  APPROVED: '已批准', REJECTED: '已驳回', WITHDRAWN: '已撤回', WITHDRAW_PENDING: '撤回待确认', STALE: '依据失效',
  BLOCKED: '依据不一致，暂缓应用', APPLIED: '已应用', NOT_APPLIED: '待应用', RETIRED: '已退役',
}
export const errors: Record<string,string> = {
  ASSET_WRITER_PAUSED: '当前账套未启用或已暂停写入，请核实登记状态',
  PREVIEW_STALE: '预览依据已变化，请刷新并重新复核', HEAD_STALE: '版本已变化，请刷新后重新选择',
  CATEGORY_STALE: '类别已换版，请修订卡片并重新复核', POLICY_UNPROVEN: '请核实政策、币种和有效日期',
  POLICY_EXPIRED: '政策已过期，请重新核实依据', START_POLICY_UNPROVEN: '缺少批准的日历或起折期',
  CALENDAR_UNPROVEN: '缺少日历批准原件', PERIOD_NOT_OPEN: '期间未开放，请核对生效日和起折期',
  APPROVAL_POLICY_REQUIRED: '未找到当前批准政策', ACCOUNT_PURPOSE_INVALID: '请选择三个用途正确的可过账叶科目',
  CENTER_SOURCE_UNPROVEN: '机器与成本中心对应关系未证实', MACHINE_INTERVAL_CONFLICT: '同一机器存在多个有效成本中心',
  RECOGNITION_UNPROVEN: '请核实认可事实或无新账务政策原件', LEGACY_UNPROVEN: '历史依据不完整，不能补签或激活',
  SOURCE_MISMATCH: '来源原件与本次卡片不一致，请逐项核实', PARENT_CYCLE: '上级类别形成循环，请重新选择',
  OPENING_EXCEEDS_BASIS: '累计折旧超过可折额', LAST_PERIOD_MISMATCH: '最后履行期和期初日期不连续',
  SALVAGE_INVALID: '请明确选择残值来源，零须显式填写', MONEY_SCALE_INVALID: '金额小数位超过政策精度',
  OPERATION_INPUT_CONFLICT: '原键已绑定其他正文，请查询原件核实', CONCURRENT_CHANGE: '并发写入已回滚，请刷新核实',
  TECHNICAL_RETRY: '已确认事务回滚，可按原键重试', RESOURCE_NOT_FOUND: '对象不可见，请核实当前权限和职责分离',
}
export function assetFields(kind: Kind, f: Form, metadata: boolean): Field[] {
  if (metadata) return meta
  const fields: Field[] = [{ key: 'code', label: '固定编号' }, { key: 'name', label: '名称' },
    { key: 'effectiveDate', label: '生效日', date: true }]
  if (kind === 'category') return [...fields,
    { key: 'parentId', label: '上级类别 ID（选填）' }, { key: 'method', label: '折旧方法', options: methods },
    { key: 'lifeMonths', label: '使用寿命（月）' }, { key: 'salvageRate', label: '残值率（0 至 1）' },
    { key: 'assetAccount', label: '资产科目 ID' }, { key: 'accumulatedAccount', label: '累计折旧科目 ID' },
    { key: 'expenseAccount', label: '费用科目 ID' }, { key: 'policyId', label: '政策 ID' }]
  fields.push({ key: 'categoryId', label: '已发布类别 ID' }, { key: 'acquisitionDate', label: '取得日', date: true },
    { key: 'originalValue', label: '原值' }, { key: 'currency', label: '币种' },
    { key: 'calendarId', label: '批准日历 ID' }, { key: 'startPolicyId', label: '起折政策 ID' },
    { key: 'machineId', label: '机器 ID（选填）' }, { key: 'costCenterId', label: '成本中心 ID（选填）' },
    { key: 'methodMode', label: '方法来源', options: mode }, { key: 'lifeMode', label: '寿命来源', options: mode },
    { key: 'expenseMode', label: '费用科目来源', options: mode },
    { key: 'salvageMode', label: '残值来源', options: [['INHERIT','明确继承类别'], ['RATE','指定比率'], ['AMOUNT','指定金额']] })
  if (f.methodMode === 'OVERRIDE') fields.push({ key: 'method', label: '折旧方法', options: methods })
  if (f.lifeMode === 'OVERRIDE') fields.push({ key: 'lifeMonths', label: '使用寿命（月）' })
  if (f.expenseMode === 'OVERRIDE') fields.push({ key: 'expenseAccountId', label: '费用科目 ID' })
  if (f.salvageMode === 'RATE') fields.push({ key: 'salvageRate', label: '指定残值率（可填 0）' })
  if (f.salvageMode === 'AMOUNT') fields.push({ key: 'salvageAmount', label: '指定残值金额（可填 0）' })
  fields.push({ key: 'totalWorkload', label: '总工作量（工作量法）' }, { key: 'workloadUnit', label: '工作量单位' },
    { key: 'registration', label: '登记类型', options: [['NEW_REGISTER','新登记'], ['OPENING_IMPORT','期初导入']] })
  if (f.registration === 'NEW_REGISTER') fields.push(
    { key: 'kind', label: '认可基础', options: [['RECOGNITION_FACT','已认可事实'],['NO_NEW_ACCOUNTING_POLICY','无新账务政策']] },
    { key: 'locator', label: '原件定位符' })
  if (f.registration === 'OPENING_IMPORT') fields.push({ key: 'asOf', label: '期初基准日', date: true },
    { key: 'accumulated', label: '期初累计折旧' }, { key: 'fulfilledPeriods', label: '已履行期数' },
    { key: 'lastPeriod', label: '最后履行期 ID' }, { key: 'bookLocator', label: '账簿原件' },
    { key: 'reviewLocator', label: '独立复核原件' }, { key: 'fulfillmentLocator', label: '履行原件' },
    { key: 'accumulatedWorkload', label: '累计工作量' }, { key: 'workloadLocator', label: '工作量原件' })
  return [...fields, ...meta]
}
export function editDraft(draft: Item['draft']): Form {
  const v = draft.card ?? draft.category ?? {}
  return Object.fromEntries(Object.entries({ code: draft.code, name: draft.name, ...v, ...Object(v.opening), ...Object(v.recognition) })
    .filter(([, value]) => typeof value === 'string' || typeof value === 'number').map(([k, v]) => [k, String(v)]))
}
export function prepareDraft(kind: Kind, form: Form) {
  const normalized = { ...form }
  const accounts = kind === 'category' ? ['assetAccount', 'accumulatedAccount', 'expenseAccount'] :
    form.expenseMode === 'OVERRIDE' ? ['expenseAccountId'] : []
  for (const key of accounts) {
    const id = uuid(form[key]?.trim())
    if (!id) return { error: '请填写有效的科目 ID，不能留空或使用全零标识' }
    normalized[key] = id
  }
  if (kind === 'card' && form.methodMode === 'OVERRIDE' && form.method === '4' &&
      !validWorkload(form.totalWorkload?.trim(), form.workloadUnit?.trim()))
    return { error: '总工作量须为正数，整数最多 20 位、小数最多 8 位，请填写不超过 20 个字符的工作量单位' }
  return { draft: buildDraft(kind, normalized) }
}
export function buildDraft(kind: Kind, form: Form) {
  const values: Record<string, unknown> = {}, opening: Record<string, unknown> = {}
  for (const { key } of assetFields(kind, form, false)) {
    const value = form[key]?.trim()
    if (!value || ['code', 'name', 'kind', 'locator'].includes(key)) continue
    const target = ['asOf', 'accumulated', 'fulfilledPeriods', 'lastPeriod', 'bookLocator', 'reviewLocator',
      'fulfillmentLocator', 'accumulatedWorkload', 'workloadLocator'].includes(key) ? opening : values
    target[key] = ['method', 'lifeMonths', 'fulfilledPeriods'].includes(key) ? Number(value) : value
  }
  if (kind === 'card') {
    values.changeKind = 'FINANCIAL'
    if (form.registration === 'OPENING_IMPORT') values.opening = opening
    if (form.registration === 'NEW_REGISTER') values.recognition = { kind: form.kind, locator: form.locator }
  }
  return { code: form.code?.trim(), name: form.name?.trim(), [kind]: values }
}
