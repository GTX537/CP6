import http from '@/api/http'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const amount = /^-?(?:0|[1-9][0-9]*)(?:\.[0-9]{0,7}[1-9])?$/

export type ExposureObservation = {
  sourceAsOf: string
  arBooked: string
  unbilled: string
  reserved: string
  total: string
  currency: string
} | 'UNKNOWN' | 'REDACTED'

function record(value: unknown): value is Record<string, unknown> {
  return !!value && typeof value === 'object' && !Array.isArray(value)
}

function field(value: unknown, name: string): unknown {
  return record(value) && Object.hasOwn(value, name) ? value[name] : undefined
}

function canonicalId(value: unknown) {
  return typeof value === 'string' && uuid.test(value) && value !== '00000000-0000-0000-0000-000000000000'
    ? value.toLowerCase() : undefined
}

function money(cell: unknown) {
  if (field(cell, 'visibility') !== 'VISIBLE') return
  const value = field(cell, 'value')
  const decimal = field(value, 'amount')
  const currency = field(value, 'currency')
  if (typeof decimal !== 'string' || !amount.test(decimal) || decimal === '-0'
    || decimal.replace(/[-.]/g, '').length > 38
    || typeof currency !== 'string' || !/^[A-Z]{3}$/.test(currency)) return
  return { decimal, currency }
}

export function exposureObservation(response: unknown, expectedPartner: unknown): ExposureObservation {
  const partner = canonicalId(expectedPartner)
  if (!partner || canonicalId(field(response, 'partnerId')) !== partner) return 'UNKNOWN'
  const exposure = field(response, 'exposure')
  const cells = ['arBookedExposure', 'orderUnbilledExposure', 'activeReservedDelta', 'totalExposure']
    .map(name => field(exposure, name))
  if (cells.every(cell => field(cell, 'visibility') === 'REDACTED' && field(cell, 'value') === null)) return 'REDACTED'
  if (field(exposure, 'completeness') !== 'COMPLETE') return 'UNKNOWN'
  const [ar, unbilled, reserved, total] = cells.map(money)
  const sourceAsOf = field(exposure, 'sourceAsOf')
  if (!ar || !unbilled || !reserved || !total || typeof sourceAsOf !== 'string'
    || !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$/.test(sourceAsOf)
    || !Number.isFinite(Date.parse(sourceAsOf))
    || ar.currency !== total.currency || unbilled.currency !== total.currency || reserved.currency !== total.currency) return 'UNKNOWN'
  return { sourceAsOf, arBooked: ar.decimal, unbilled: unbilled.decimal, reserved: reserved.decimal, total: total.decimal, currency: total.currency }
}

export async function readOrderCreditExposure(context: string, legal: string, customer: string, signal: AbortSignal, action = 'ORDER_CREATE') {
  const config = { signal, handleErrorLocally: true }
  const partners = await http.post<unknown, { items?: unknown[] }>('/main/v1/bp/query', {
    filter: { legalEntityKey: legal, bpCd: customer, name: null, rolesAny: [], registrations: [], lifecycles: [],
      holds: [], baseCds: [], salesStaffCd: null, businessStaffCd: null, classFilters: [], createdFrom: null, createdTo: null },
    sort: 'BP_CD', direction: 'ASC', page: 1, pageSize: 25,
  }, config)
  if (signal.aborted || !Array.isArray(partners?.items)) return 'UNKNOWN'
  const matches = partners.items.map(item => field(item, 'bp'))
    .filter(bp => field(bp, 'bpCd') === customer && field(bp, 'legalEntityKey') === legal)
  const id = matches.length === 1 ? canonicalId(field(matches[0], 'bpId')) : undefined
  if (!id) return 'UNKNOWN'
  const request = { ...config, params: { action }, headers: { 'X-Finance-Context': context } }
  const response = await http.get<unknown, unknown>(`/fin/credit/v1/partners/${id}/credit-context`, request)
  return exposureObservation(response, id)
}
