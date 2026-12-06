import http from '../http'
import type {
  ApiResp, GlAccount, JournalEntry, FiscalPeriod, FiscalPeriodAction, FiscalPeriodResult, TrialBalance,
  ApInvoice, Payment, SettlementApply, ApAgingRow, ApReconcileResult,
  BankAccount, TaxCode,
  ArInvoice, Receipt, ArAgingRow, ArReconcileResult, CreditCheckResult, FinCreditMemoRequest,
  BalanceSheet, IncomeStatement, CostSheet,
} from '@/types/fin/fin'

// 财务 API（/api/fin）。http 拦截器已返 body：{ code, message, data }，调用方取 res.data。

/** 会计科目 /api/fin/account */
export const glAccountApi = {
  list(scheme?: string, includeInactive = false) {
    return http.get<any, ApiResp<GlAccount[]>>('/fin/account', { params: { scheme, includeInactive } })
  },
  get(id: string) {
    return http.get<any, ApiResp<GlAccount>>(`/fin/account/${id}`)
  },
  create(data: GlAccount) {
    return http.post<any, ApiResp<{ id: string }>>('/fin/account', data)
  },
  update(id: string, data: GlAccount) {
    return http.put<any, ApiResp<unknown>>(`/fin/account/${id}`, data)
  },
  deactivate(id: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/account/${id}/deactivate`)
  },
  importTemplate(scheme: string) {
    return http.post<any, ApiResp<{ count: number }>>('/fin/account/import', null, { params: { scheme } })
  },
}

/** 记账凭证 /api/fin/journal（凭证不可改不可删，只有状态机动作） */
export const journalApi = {
  list(periodId?: string, status?: number) {
    return http.get<any, ApiResp<JournalEntry[]>>('/fin/journal', { params: { periodId, status } })
  },
  get(id: string) {
    return http.get<any, ApiResp<JournalEntry>>(`/fin/journal/${id}`)
  },
  create(data: JournalEntry) {
    return http.post<any, ApiResp<{ id: string }>>('/fin/journal', data)
  },
  submit(id: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/journal/${id}/submit`)
  },
  post(id: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/journal/${id}/post`)
  },
  reject(id: string, reason: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/journal/${id}/reject`, { reason })
  },
  reverse(id: string, reason: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/journal/${id}/reverse`, { reason })
  },
}

/** 试算平衡表 /api/fin/trial-balance */
export const trialBalanceApi = {
  build(periodId: string) {
    return http.get<any, ApiResp<TrialBalance>>(`/fin/trial-balance/${periodId}`)
  },
}

/** 应付发票 /api/fin/ap/invoice */
export const apInvoiceApi = {
  list(supplierId?: string, status?: number) {
    return http.get<any, ApiResp<ApInvoice[]>>('/fin/ap/invoice', { params: { supplierId, status } })
  },
  get(id: string) {
    return http.get<any, ApiResp<ApInvoice>>(`/fin/ap/invoice/${id}`)
  },
  create(data: ApInvoice) {
    return http.post<any, ApiResp<{ id: string; no: string }>>('/fin/ap/invoice', data)
  },
  post(id: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/ap/invoice/${id}/post`)
  },
  aging(asOf?: string, supplierId?: string) {
    return http.get<any, ApiResp<ApAgingRow[]>>('/fin/ap/invoice/aging', { params: { asOf, supplierId } })
  },
  reconcile() {
    return http.get<any, ApiResp<ApReconcileResult>>('/fin/ap/invoice/reconcile')
  },
}

/** 付款 /api/fin/ap/payment */
export const paymentApi = {
  list(supplierId?: string, status?: number) {
    return http.get<any, ApiResp<Payment[]>>('/fin/ap/payment', { params: { supplierId, status } })
  },
  get(id: string) {
    return http.get<any, ApiResp<Payment>>(`/fin/ap/payment/${id}`)
  },
  pay(data: Payment) {
    return http.post<any, ApiResp<{ id: string; no: string }>>('/fin/ap/payment', data)
  },
  reverse(id: string, reason: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/ap/payment/${id}/reverse`, { reason })
  },
  settle(id: string, applies: SettlementApply[]) {
    return http.post<any, ApiResp<unknown>>(`/fin/ap/payment/${id}/settle`, { applies })
  },
}

/** 应付主数据（银行账户/税码）/api/fin/ap/master */
export const apMasterApi = {
  bankAccounts(includeInactive = false) {
    return http.get<any, ApiResp<BankAccount[]>>('/fin/ap/master/bank-account', { params: { includeInactive } })
  },
  createBankAccount(data: BankAccount) {
    return http.post<any, ApiResp<{ id: string }>>('/fin/ap/master/bank-account', data)
  },
  taxCodes(includeInactive = false) {
    return http.get<any, ApiResp<TaxCode[]>>('/fin/ap/master/tax-code', { params: { includeInactive } })
  },
  createTaxCode(data: TaxCode) {
    return http.post<any, ApiResp<{ id: string }>>('/fin/ap/master/tax-code', data)
  },
}

/** 应收发票 /api/fin/ar/invoice */
export const arInvoiceApi = {
  list(customerId?: string, status?: number) {
    return http.get<any, ApiResp<ArInvoice[]>>('/fin/ar/invoice', { params: { customerId, status } })
  },
  get(id: string) {
    return http.get<any, ApiResp<ArInvoice>>(`/fin/ar/invoice/${id}`)
  },
  create(data: ArInvoice) {
    return http.post<any, ApiResp<{ id: string; no: string }>>('/fin/ar/invoice', data)
  },
  post(id: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/ar/invoice/${id}/post`)
  },
  creditMemo(data: FinCreditMemoRequest) {
    return http.post<any, ApiResp<{ id: string; no: string }>>('/fin/ar/invoice/credit-memo', data)
  },
  reverse(id: string, reason: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/ar/invoice/${id}/reverse`, { reason })
  },
  aging(asOf?: string, customerId?: string) {
    return http.get<any, ApiResp<ArAgingRow[]>>('/fin/ar/invoice/aging', { params: { asOf, customerId } })
  },
  reconcile() {
    return http.get<any, ApiResp<ArReconcileResult>>('/fin/ar/invoice/reconcile')
  },
}

/** 收款 /api/fin/ar/receipt */
export const receiptApi = {
  list(customerId?: string, status?: number) {
    return http.get<any, ApiResp<Receipt[]>>('/fin/ar/receipt', { params: { customerId, status } })
  },
  get(id: string) {
    return http.get<any, ApiResp<Receipt>>(`/fin/ar/receipt/${id}`)
  },
  receive(data: Receipt) {
    return http.post<any, ApiResp<{ id: string; no: string }>>('/fin/ar/receipt', data)
  },
  reverse(id: string, reason: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/ar/receipt/${id}/reverse`, { reason })
  },
  settle(id: string, applies: SettlementApply[]) {
    return http.post<any, ApiResp<unknown>>(`/fin/ar/receipt/${id}/settle`, { applies })
  },
}

/** 信用控制 /api/fin/ar/credit */
export const creditApi = {
  check(customerId: string, orderAmount: number) {
    return http.get<any, ApiResp<CreditCheckResult>>('/fin/ar/credit/check', { params: { customerId, orderAmount } })
  },
}

/** 财务报表 /api/fin/report（资产负债表/损益表，从科目余额算） */
export const reportApi = {
  balanceSheet(periodId: string) {
    return http.get<any, ApiResp<BalanceSheet>>(`/fin/report/balance-sheet/${periodId}`)
  },
  incomeStatement(periodId: string) {
    return http.get<any, ApiResp<IncomeStatement>>(`/fin/report/income-statement/${periodId}`)
  },
}

/** 成本核算 /api/fin/cost（料吃MES真实消耗×BOM单价 + 完工结转WIP→FG） */
export const costApi = {
  list(status?: number) {
    return http.get<any, ApiResp<CostSheet[]>>('/fin/cost', { params: { status } })
  },
  get(workOrderNo: string) {
    return http.get<any, ApiResp<CostSheet>>(`/fin/cost/${workOrderNo}`)
  },
  collect(workOrderNo: string, laborStd: number, overheadStd: number) {
    return http.post<any, ApiResp<unknown>>(`/fin/cost/${workOrderNo}/collect`, { laborStd, overheadStd })
  },
  settle(workOrderNo: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/cost/${workOrderNo}/settle`)
  },
}

/** 会计期间 / 月结 /api/fin/period */
const periodLocalErrors = { handleErrorLocally: true, headers: {} }
export const periodApi = {
  list(year?: number, handleErrorLocally = false) {
    const config = { params: { year }, handleErrorLocally }
    return http.get<any, ApiResp<FiscalPeriod[]>>('/fin/period', config)
  },
  preCloseCheck(id: string) {
    return http.get<any, ApiResp<unknown>>(`/fin/period/${id}/pre-close-check`, periodLocalErrors)
  },
  close(id: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/period/${id}/close`)
  },
  reopen(id: string) {
    return http.post<any, ApiResp<unknown>>(`/fin/period/${id}/reopen`)
  },
  operate(id: string, action: FiscalPeriodAction, commandId: string) {
    const config = { ...periodLocalErrors, headers: { 'Idempotency-Key': commandId } }
    return http.post<any, ApiResp<FiscalPeriodResult>>(`/fin/period/${id}/${action}`, undefined, config)
  },
  original(id: string, commandId: string) {
    return http.get<any, ApiResp<FiscalPeriodResult>>(`/fin/period/${id}/operations/${commandId}`, periodLocalErrors)
  },
}
