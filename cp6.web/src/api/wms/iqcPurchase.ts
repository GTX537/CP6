import http from '../http'

export interface IqcRef {
  owner: string
  id: string
  version: string
  digest: string
}

interface IqcUnit {
  id: string
  version: string
  digest?: string
}

interface IqcSource {
  producer: string
  sourceKind: string
  documentId: string
  lineId: string
  executionKey: string
  sourceVersion: string
}

export interface IqcLeaf {
  receiptId: string
  orderId: string
  site: string
  supplier: string
  occurredAt: string
  part: { id: string; item: string; quantity: string; unit: IqcUnit; source: IqcSource }
  scope: { effective: { from: string; to: string }[] }
  amount: { originalPhysicalQuantity: string; coordinateUnit: IqcUnit; physicalRoot: string }
  scopeTag: string
  stockOperation: string
}

export interface IqcSlotEntry {
  slot: { id: string; memberId: string; requirementId: string; point: string; replicate: number; episodeId: string | null }
  sample: { id: string; takenAt: string } | null
  headRevision: number
  head: IqcMeasurement | null
  history: IqcMeasurement[]
  currentReview: { disposition: string } | null
}

interface IqcMeasurement {
  reference: IqcRef
  evaluation: string
  original: { value: string; observedAt: string; method: IqcRef; equipment: IqcRef; scan: IqcRef; unit: IqcUnit | null }
}

interface IqcSnapshot {
  revision: number
  totalSlots: number
  verifiedSlots: number
  digest: string
  state: string
  slotEntries: IqcSlotEntry[]
  episodes: { id: string; baseSlotId: string }[]
}

export interface IqcTask {
  id: string
  receiptId: string
  partId: string
  source: IqcSource
  site: string
  quantity: string
  unit: IqcUnit
  etag: string
  revision: number
  executionState: 'CREATED' | 'ASSIGNED' | 'IN_PROGRESS' | 'AWAITING_REVIEW' | 'CANCELLED'
  assignee: string | null
  program: { requirements: { requirementId: string; method: IqcRef; valueKind: string; unit: IqcUnit | null; observationCodes: string[]; retest: object | null }[] }
  snapshot: IqcSnapshot
  submission: IqcSnapshot | null
}

export const iqcPaths = {
  REGISTER: 'tasks',
  ASSIGN: 'assignments',
  START: 'start',
  CANCEL: 'cancellations',
  SAMPLE: 'sampling',
  MEASURE: 'measurements',
  REVIEW: 'reviews',
  SUBMIT: 'submissions',
  EPISODE: 'episodes',
  RULING: 'rulings',
} as const

export type IqcAction = keyof typeof iqcPaths

const root = '/wms/qc-inspection/purchase/v1'
const config = { handleErrorLocally: true, headers: { Accept: 'application/json' } }

export const iqcPurchase = {
  sites: () => http.get<unknown, string[]>(`${root}/sites`, config),
  discover: (params: { site: string; supplier?: string; item?: string; cursor?: string }) =>
    http.get<unknown, { items: IqcLeaf[]; nextCursor: string | null }>(`${root}/sources`, { ...config, params }),
  candidate: (leaf: IqcLeaf) =>
    http.get<unknown, { source: IqcLeaf; taskId: string | null }>(
      `${root}/sources/${encodeURIComponent(leaf.receiptId)}/${encodeURIComponent(leaf.part.id)}`,
      { ...config, params: { site: leaf.site } },
    ),
  task: (id: string) => http.get<unknown, IqcTask>(`${root}/tasks/${encodeURIComponent(id)}`, config),
  result: (key: string) => http.get<unknown, unknown>(`${root}/operations/${encodeURIComponent(key)}`, config),
  send: (action: IqcAction, task: string | null, key: string, tag: string | null, body: string) =>
    http.post<unknown, unknown>(
      `${root}/${task ? `tasks/${encodeURIComponent(task)}/` : ''}${iqcPaths[action]}`,
      body,
      { ...config, headers: { 'Content-Type': 'application/json', 'Idempotency-Key': key, ...(tag ? { 'If-Match': tag } : {}) } },
    ),
}
