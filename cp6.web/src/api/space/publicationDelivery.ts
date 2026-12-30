import http from '@/api/http'
import type { Locator } from './publication'
import type { AdoptionView, Step } from '@/views/wms/spaceAdoption'

export interface RegisterRequest {
  targetId: string
  expectedPublicationDigest: string
  contextRef: string
  reason: string
  adapterRef: string
}
export interface ResumeRequest {
  attemptId: string
  expectedAttemptRevision: string
  step: 'QUERY_ORIGINAL'
  contextRef: string
  reason: string
}

type Observation = Omit<AdoptionView, 'command' | 'etag' | 'next' | 'abandon'> & {
  precheckStatus: string
  commandDisclosure: string | null
  next: Step['kind'] | null
  abandon: 'ABANDON' | null
}

interface Decision extends Locator {
  publicationId: string
  targetId: string
  deliveryId: string
  rawSha: string
  requestDigest: string
  intentDigest: string
  attemptId: string
  attemptRevision: string
  expectedAttemptRevision: string
  transportState: string
  wmsAdoption: string
  originalResultAvailable: boolean
  errorCode: string | null
}
export interface Delivery extends Decision {
  operationKind: 'SOURCE_DELIVER'
  consumerLocator: { warehouseId: string, operationId: string, precheckId: string, alias: string }
  storageLocator: string
  raw: string
  byteLength: number
  contentDigest: string
  semanticDigest: string
  semanticVersion: string
  wmsResult: Observation | null
  allowedSteps: string[]
}
export interface ResumeDecision extends Decision {
  operationKind: 'SOURCE_DELIVERY_RESUME'
  step: 'QUERY_ORIGINAL'
}
export interface Progress {
  publicationId: string
  targetId: string
  deliveryId: string
  rawSha: string
  checkedAt: string
  current: Delivery | null
  firstRegistration?: Pick<RegisterRequest, 'contextRef' | 'adapterRef'>
  canRegister: boolean
  allowedSteps: string[]
}

export function deliveryResponse(raw: unknown, headers: Record<string, unknown>, status?: number) {
  // 认证中间件可在控制器设置 no-store 之前拒绝请求。丢弃正文，保留 401 给身份处理和页面提示。
  if (status === 401) return undefined
  if (!/(^|,)\s*no-store\s*(,|$)/i.test(String(headers?.['cache-control']))) throw new Error('CACHE_POLICY_UNKNOWN')
  // 原交付合同用 JSON 整数。解析前转成原十进制文本，跳过完整字符串，避免改写说明中的同名片段。
  if (typeof raw !== 'string') throw new Error('DELIVERY_INVALID')
  const integer = /("(?:attemptRevision|expectedAttemptRevision)"\s*:\s*)([1-9]\d*)(?=\s*[,}])|"[^"\\]*(?:\\.[^"\\]*)*"/g
  return JSON.parse(raw.replace(integer, (part, name, digits) => name ? name + '"' + digits + '"' : part))
}
const root = '/space/publications/v1/'
const options = { handleErrorLocally: true, timeout: 60000, transformResponse: [deliveryResponse] }
const write = (operationKey: string) => ({ ...options, headers: { 'Idempotency-Key': operationKey } })
export const deliveryApi = {
  progress: (id: string) => http.get<unknown, Progress>(root + 'deliveries/' + id, { ...options, params: { view: 'progress' } }),
  lookup: ({ operationKind, targetKey, operationKey }: Locator) =>
    http.get<unknown, Delivery | ResumeDecision>(root + 'operations/lookup', { ...options, params: { operationKind, targetKey, operationKey } }),
  register: (id: string, body: RegisterRequest, key: string) =>
    http.post<unknown, Delivery>(root + 'publications/' + id + '/deliveries', body, write(key)),
  resume: (id: string, body: ResumeRequest, key: string) =>
    http.post<unknown, ResumeDecision>(root + 'deliveries/' + id + '/resume', body, write(key)),
}
