import type { StockCutIntent, StockCutPage } from '@/api/wms/stockSourceCuts'

const uuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i
const digest = /^[0-9a-f]{64}$/
export function stockCutId(value: unknown) {
  return typeof value === 'string' && uuid.test(value) && value !== '00000000-0000-0000-0000-000000000000'
    ? value.toLowerCase() : null
}

export function matchesStockCutPage(page: StockCutPage | null, intent: StockCutIntent, index: number,
  cursor: string | null, contentDigest?: string): page is StockCutPage {
  if (!page?.manifest || !intent || !Object.hasOwn(intent, 'poolIds') || !Object.hasOwn(intent, 'cutId') ||
    !Array.isArray(intent.poolIds) || intent.poolIds.length !== 1) return false
  const manifest = page.manifest
  const pool = stockCutId(intent.poolIds[0])
  const cut = stockCutId(intent.cutId)
  return pool !== null && cut !== null &&
    Object.hasOwn(intent, 'requestedUse') && intent.requestedUse === null &&
    ['cutId', 'anchorPoolId', 'poolIds', 'contentDigest', 'factCount', 'requestedUse', 'evaluation',
      'effectiveAt', 'coverage', 'schema', 'digestDomain'].every(field => Object.hasOwn(manifest, field)) &&
    stockCutId(manifest.cutId) === cut && stockCutId(manifest.anchorPoolId) === pool &&
    Array.isArray(manifest.poolIds) && manifest.poolIds.length === 1 && stockCutId(manifest.poolIds[0]) === pool &&
    manifest.requestedUse === null && manifest.evaluation === 'CURRENT' && manifest.effectiveAt === null &&
    manifest.schema === 'WMS-STOCK-QUERY-1' && manifest.digestDomain === 'STK-SOURCE-CUT/1' &&
    (manifest.coverage === 'COMPLETE' || manifest.coverage === 'UNKNOWN') &&
    Number.isSafeInteger(manifest.factCount) && manifest.factCount >= 0 &&
    typeof manifest.contentDigest === 'string' && digest.test(manifest.contentDigest) &&
    (contentDigest === undefined || manifest.contentDigest === contentDigest) &&
    ['index', 'cursor', 'nextCursor', 'digest', 'facts'].every(field => Object.hasOwn(page, field)) &&
    Number.isSafeInteger(page.index) && page.index === index && index >= 0 &&
    (cursor === null ? page.cursor === null : stockCutId(cursor) !== null && stockCutId(page.cursor) === stockCutId(cursor)) &&
    (page.nextCursor === null || stockCutId(page.nextCursor) !== null) &&
    typeof page.digest === 'string' && digest.test(page.digest) &&
    Array.isArray(page.facts) && page.facts.every(fact =>
      fact && Object.hasOwn(fact, 'poolId') && stockCutId(fact.poolId) === pool &&
      Object.hasOwn(fact, 'kind') && typeof fact.kind === 'string' && fact.kind.length > 0)
}
