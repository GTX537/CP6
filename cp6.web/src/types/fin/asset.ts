// A3 固定资产前端类型（spec §10）

export interface AssetCategory {
  id?: string
  code: string
  name: string
  parentId?: string | null
  level: number
  defaultMethod: number
  defaultUsefulLifeMonths: number
  defaultSalvageRate: number
  assetAccountId: string
  accumDeprecAccountId: string
  deprecExpenseAccountId: string
  isActive: boolean
}

export interface AssetCard {
  id?: string
  assetNo?: string
  name: string
  specModel?: string
  categoryId: string
  originalValue: number
  salvageRate: number
  salvageValue: number
  method: number
  usefulLifeMonths: number
  totalWorkload?: number | null
  workloadUnit?: string
  acquisitionDate: string
  depreciationStartPeriod?: string
  accumulatedDepreciation: number
  depreciatedPeriods: number
  netBookValue?: number
  deprecExpenseAccountId?: string | null
  costCenterId?: string | null
  machineId?: string | null
  deptId?: string | null
  status: number
  location?: string
  custodian?: string
  isOpeningImport: boolean
  remarks?: string
}

export interface DepreciationEntryDto {
  assetCardId: string
  assetNo: string
  assetName: string
  method: number
  depreciationAmount: number
  openingAccumulated: number
  closingAccumulated: number
  deprecExpenseAccountId: string
  accumDeprecAccountId: string
  costCenterId?: string | null
  workloadThisPeriod?: number | null
}

export interface DepreciationScheduleRow {
  periodIndex: number
  yearMonth: string
  amount: number
  accumulated: number
  netValue: number
}

export interface DepreciationRun {
  id: string
  no: string
  fiscalPeriodId: string
  periodYearMonth: string
  status: number
  runMode: number
  totalAmount: number
  assetCount: number
  runAt: string
  runBy: string
}

export interface AssetDisposal {
  id?: string
  no?: string
  assetCardId: string
  disposalType: number
  disposalDate: string
  fiscalPeriodId: string
  originalValue?: number
  accumulatedDepreciation?: number
  netBookValue?: number
  proceeds: number
  taxAmount: number
  disposalExpense: number
  netGainLoss?: number
  clearingAccountId?: string
  gainLossAccountId?: string
  receiptBankAccountId?: string | null
  status?: number
  reason?: string
}

// V1 只读预检。金额、残值率和工作量全程保留输入文本。
export type AssetDraftBookV1 = Pick<import('@/api/fin/glAccountWorkflow').GlChoice, 'contextToken' | 'scope'>
interface AssetDraftBaseV1 {
  scope: AssetDraftBookV1['scope']
  expectedHead?: string
  id?: string
  method?: number
  lifeMonths?: number
  salvageRate?: string
}
export interface AssetCategoryDraftV1 extends AssetDraftBaseV1 {
  parentId?: string
}
type AssetFieldMode = 'UNSET' | 'INHERIT' | 'OVERRIDE'
export interface AssetCardDraftV1 extends AssetDraftBaseV1 {
  categoryId: string
  assetNo?: string
  changeKind?: 'METADATA' | 'FINANCIAL'
  location?: string
  custodian?: string
  remarks?: string
  registration?: 'NEW_REGISTER' | 'OPENING_IMPORT'
  acquisitionDate?: string
  originalValue?: string
  currency?: string
  methodMode?: AssetFieldMode
  lifeMode?: AssetFieldMode
  salvageMode?: 'UNSET' | 'INHERIT' | 'RATE' | 'AMOUNT'
  salvageAmount?: string
  totalWorkload?: string
  workloadUnit?: string
  expenseAccountId?: string
  expenseMode?: 'INHERIT' | 'OVERRIDE'
  machineId?: string
  costCenterId?: string
  effectiveDate?: string
  calendarId?: string
  startPolicyId?: string
  recognition?: { kind: 'RECOGNITION_FACT' | 'NO_NEW_ACCOUNTING_POLICY'; locator: string }
  opening?: {
    asOf?: string
    accumulated?: string
    fulfilledPeriods?: number
    lastPeriod?: string
    bookLocator?: string
    reviewLocator?: string
    fulfillmentLocator?: string
    accumulatedWorkload?: string
    workloadLocator?: string
    legacyVoucherNo?: string
  }
}
export interface AssetDraftResultV1 {
  code: 409 | 412 | 422 | 428 | 503
  issues: string[]
  isExecutionPermit: false
  canPublish: false
  canActivate: false
  currentHead?: string | null
  method?: number | null
  lifeMonths?: number | null
  salvageRate?: string | null
  salvageAmount?: string | null
  history?: 'LEGACY_UNPROVEN' | null
  observedCenterId?: string | null
}
