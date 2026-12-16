import { masterUuid } from '@/types/wms/warehouseOwner'

type Reference = { owner: string; id: string; version: string; digest: string }
type Mapping = {
  warehouseId: string; targetId: string; sourceLocationId: string; binId: string
  operationalLocationId: string; mode: 'CREATE' | 'REUSE_EXISTING'; decision: Reference
}
export type Source = {
  tenantId: string; site: Reference; sourceLocationId: string; floorId: string; floorCode: string
  locationCode: string | null; status: number; nativeEtag: string; publishVersion: string; itemDigest: string
  nativeLocator?: string | null; nativeVersion?: string | null; invalidNative?: string | null
  sourceLocationRevision: string | null; publicationEligible: false
  mappingState: 'MAPPING_UNPROVEN' | 'RECORDED' | 'STALE'; mapping: Mapping | null
}
export type Directory = {
  siteId: string; siteCode: string; warehouseCd: string | null; warehouseOrigin: 'SITE_CODE_FALLBACK' | 'WAREHOUSE_CD'
  legacyWarehouseCode: string; page: number; hasMore: boolean; items: Source[]
}

function revision(value: unknown): value is string {
  return typeof value === 'string' && /^[1-9][0-9]{0,18}$/.test(value)
    && (value.length < 19 || value <= '9223372036854775807')
}
function digest(value: unknown) {
  return typeof value === 'string' && /^[a-f0-9]{64}$/.test(value)
}
function sameId(a: unknown, b: unknown) {
  return masterUuid(a) && masterUuid(b) && a.toLowerCase() === b.toLowerCase()
}

function present(value: object | null | undefined, fields: string[]) {
  return !!value && fields.every(key => Object.hasOwn(value, key))
}

function validReference(ref: Reference, owner: string): boolean {
  return present(ref, ['owner', 'id', 'version', 'digest']) && ref.owner === owner
    && masterUuid(ref.id) && revision(ref.version) && digest(ref.digest)
}

function sameReference(a: Reference, b: Reference): boolean {
  return a.owner === b.owner && sameId(a.id, b.id) && a.version === b.version && a.digest === b.digest
}

export function validSource(row: Source, site: string): boolean {
  if (!present(row, ['tenantId', 'site', 'sourceLocationId', 'floorId', 'itemDigest', 'publicationEligible', 'mappingState'])
    || !masterUuid(row.tenantId) || !validReference(row.site, 'Main.Space.PhysicalSiteIdentity.v1')
    || !sameId(row.site.id, site) || !digest(row.itemDigest) || !masterUuid(row.sourceLocationId)
    || !masterUuid(row.floorId) || typeof row.floorCode !== 'string' || !Number.isInteger(row.status)
    || typeof row.nativeEtag !== 'string' || typeof row.publishVersion !== 'string'
    || (row.locationCode != null && typeof row.locationCode !== 'string') || row.publicationEligible !== false
    || (row.sourceLocationRevision != null && !revision(row.sourceLocationRevision))) return false
  const m = row.mapping
  if (!m) return row.mappingState === 'MAPPING_UNPROVEN' || row.mappingState === 'STALE'
  return present(row, ['sourceLocationRevision', 'mapping'])
    && present(m, ['warehouseId', 'targetId', 'sourceLocationId', 'binId', 'operationalLocationId', 'mode', 'decision'])
    && validReference(m.decision, 'Main.Wms.SpaceTargetMapping.v1')
    && (row.mappingState === 'RECORDED' || row.mappingState === 'STALE') && revision(row.sourceLocationRevision)
    && sameId(m.sourceLocationId, row.sourceLocationId) && sameId(m.binId, row.sourceLocationId)
    && masterUuid(m.warehouseId) && masterUuid(m.targetId) && masterUuid(m.operationalLocationId)
    && (m.mode === 'CREATE' || m.mode === 'REUSE_EXISTING')
}

export function sameApproval(item: Source, result: Source, site: string): boolean {
  if (!validSource(item, site) || !validSource(result, site) || !item.mapping || !result.mapping) return false
  const a = item.mapping, b = result.mapping
  return sameId(item.tenantId, result.tenantId) && sameId(item.floorId, result.floorId)
    && sameId(item.sourceLocationId, result.sourceLocationId) && item.sourceLocationRevision === result.sourceLocationRevision
    && item.itemDigest === result.itemDigest && sameReference(item.site, result.site)
    && sameId(a.warehouseId, b.warehouseId) && sameId(a.targetId, b.targetId) && sameId(a.operationalLocationId, b.operationalLocationId)
    && a.mode === b.mode && sameReference(a.decision, b.decision)
}

export function validDirectory(data: Directory, site: string, page: number): boolean {
  if (!data || !sameId(data.siteId, site) || data.page !== page || typeof data.hasMore !== 'boolean'
    || typeof data.siteCode !== 'string' || typeof data.legacyWarehouseCode !== 'string'
    || !Array.isArray(data.items) || data.items.length > 20 || !data.items.every(row => validSource(row, site))) return false
  const fallback = !data.warehouseCd
  return data.warehouseOrigin === (fallback ? 'SITE_CODE_FALLBACK' : 'WAREHOUSE_CD')
    && data.legacyWarehouseCode === (fallback ? data.siteCode : data.warehouseCd)
    && new Set(data.items.map(row => row.sourceLocationId.toLowerCase())).size === data.items.length
    && new Set(data.items.map(row => row.tenantId.toLowerCase())).size <= 1
}
