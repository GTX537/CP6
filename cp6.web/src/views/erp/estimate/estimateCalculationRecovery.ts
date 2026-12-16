export interface CalculationHead {
  estimateId: string
  draftRevision: number
  etag: string
  inputDigest: string
  model: { schemaVersion: string; formulaVersion: string; formulaDigest: string; profile: string; profileRevision: string }
  incompleteReasons: string[]
  engineeringReadiness: string
  calculationReadiness: string
  quoteReadiness: string
}

export interface CalculationIntent {
  identityStamp: string
  commandKey: string
  estimateId: string
  etag: string
  body: {
    expectedDraftRevision: number
    expectedInputDigest: string
    formulaVersion: string
    expectedFormulaDigest: string
    reason: string
  }
}

interface RunReference { runId: string; runNo: number; inputDigest: string; resultDigest: string }

export interface CalculationReceipt {
  commandKey: string
  estimateId: string
  draftRevision: number
  etag: string
  formulaDigest: string
  state: 'COMMITTED'
  reference: RunReference
}

interface CalculationLine {
  lineId: string
  label: string
  usageOrigin: string
  usageQuantity: string
  measureUnit: string
  rateAmount: string
  cost: string
  zeroReason?: string
  usageReason?: string
}

interface CalculationTier {
  slot: number
  quantity: string
  totalCost: string
  unitCost: string
  proposedPrice: string | null
  proposedAmount: string | null
  area: string | null
  markupPercent: string | null
  grossMarginPercent: string | null
  lines: CalculationLine[]
}

export interface CalculationRun {
  reference: RunReference
  estimateId: string
  draftRevision: number
  formulaDigest: string
  result: {
    currency: string
    outputUnit: string
    basisQuality: string
    costScope: string
    engineeringReadiness: string
    quoteReadiness: string
    exclusions: { id: string; kind: string; label: string; reason: string }[]
    assumptions: { binding: { bindingId: string }; kind: string; value: string; reason: string; zeroReason: string | null }[]
    tiers: CalculationTier[]
  }
}

function object(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
}

function text(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0
}

function positiveInteger(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value > 0
}

export function calculationUuid(value: unknown) {
  return typeof value === 'string' && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value)
    && value !== '00000000-0000-0000-0000-000000000000' ? value.toLowerCase() : undefined
}

// Main 默认把 ETag 写成 eTag。只适配同一字段的两种拼写，冲突时拒绝整个对象。
export function normalizeEstimateTag(value: unknown): unknown {
  if (!object(value) || !Object.hasOwn(value, 'eTag')) return value
  if (!text(value.eTag) || (Object.hasOwn(value,'etag') && value.etag !== value.eTag)) return undefined
  const { eTag, ...other } = value
  return { ...other, etag: eTag }
}

function sha(value: unknown) {
  return typeof value === 'string' && /^[0-9a-f]{64}$/.test(value)
}

function owns(value: Record<string, unknown>, names: string[]) {
  return names.every(name => Object.hasOwn(value, name))
}

function reference(value: unknown): value is RunReference {
  return object(value) && owns(value, ['runId', 'runNo', 'inputDigest', 'resultDigest']) &&
    !!calculationUuid(value.runId) && positiveInteger(value.runNo) && sha(value.inputDigest) && sha(value.resultDigest)
}

export function matchesCalculationHead(value: unknown, id: string, revision: number): value is CalculationHead {
  return object(value) && owns(value, ['estimateId', 'draftRevision', 'etag', 'inputDigest', 'model', 'incompleteReasons']) &&
    !!calculationUuid(id) && calculationUuid(value.estimateId) === calculationUuid(id) &&
    positiveInteger(value.draftRevision) && value.draftRevision === revision &&
    value.etag === `"EST-DRAFT:${calculationUuid(id)}:${revision}"` && sha(value.inputDigest) &&
    object(value.model) && owns(value.model, ['schemaVersion', 'formulaVersion', 'formulaDigest', 'profile', 'profileRevision']) &&
    value.model.schemaVersion === 'EST-GENERAL/2' && value.model.formulaVersion === 'EST-CALC-2' &&
    sha(value.model.formulaDigest) && text(value.model.profile) && value.model.profileRevision === '1' &&
    [value.engineeringReadiness, value.calculationReadiness, value.quoteReadiness].every(text) &&
    Array.isArray(value.incompleteReasons) && value.incompleteReasons.every(text)
}

function validIntent(value: unknown): value is CalculationIntent {
  return object(value) && owns(value, ['identityStamp', 'commandKey', 'estimateId', 'etag', 'body']) &&
    text(value.identityStamp) && !!calculationUuid(value.commandKey) && !!calculationUuid(value.estimateId) &&
    text(value.etag) && object(value.body) &&
    owns(value.body, ['expectedDraftRevision', 'expectedInputDigest', 'formulaVersion', 'expectedFormulaDigest', 'reason']) &&
    positiveInteger(value.body.expectedDraftRevision) && sha(value.body.expectedInputDigest) &&
    value.body.formulaVersion === 'EST-CALC-2' && sha(value.body.expectedFormulaDigest) && text(value.body.reason)
}

export function matchesCalculationIntent(value: unknown, head: CalculationHead, stamp: string): value is CalculationIntent {
  return validIntent(value) && matchesCalculationHead(head, head.estimateId, head.draftRevision) &&
    text(stamp) && value.identityStamp === stamp && calculationUuid(value.estimateId) === calculationUuid(head.estimateId) &&
    value.etag === head.etag && value.body.expectedDraftRevision === head.draftRevision &&
    value.body.expectedInputDigest === head.inputDigest && value.body.expectedFormulaDigest === head.model.formulaDigest
}

export function matchesCalculationReceipt(value: unknown, intent: unknown): value is CalculationReceipt {
  return validIntent(intent) && object(value) &&
    owns(value, ['commandKey', 'estimateId', 'draftRevision', 'etag', 'formulaDigest', 'state', 'reference']) &&
    value.state === 'COMMITTED' && reference(value.reference) &&
    !!calculationUuid(value.commandKey) && calculationUuid(value.commandKey) === calculationUuid(intent.commandKey) &&
    !!calculationUuid(value.estimateId) && calculationUuid(value.estimateId) === calculationUuid(intent.estimateId) &&
    positiveInteger(value.draftRevision) && value.draftRevision === intent.body.expectedDraftRevision &&
    text(value.etag) && value.etag === intent.etag && sha(value.formulaDigest) &&
    value.formulaDigest === intent.body.expectedFormulaDigest && value.reference.inputDigest === intent.body.expectedInputDigest
}

export function matchesCalculationRun(value: unknown, receipt: CalculationReceipt): value is CalculationRun {
  return object(value) && owns(value, ['reference', 'estimateId', 'draftRevision', 'formulaDigest', 'result']) &&
    reference(value.reference) && reference(receipt.reference) &&
    calculationUuid(value.reference.runId) === calculationUuid(receipt.reference.runId) &&
    value.reference.runNo === receipt.reference.runNo && value.reference.inputDigest === receipt.reference.inputDigest &&
    value.reference.resultDigest === receipt.reference.resultDigest &&
    !!calculationUuid(value.estimateId) && calculationUuid(value.estimateId) === calculationUuid(receipt.estimateId) &&
    positiveInteger(value.draftRevision) && value.draftRevision === receipt.draftRevision &&
    sha(value.formulaDigest) && value.formulaDigest === receipt.formulaDigest && object(value.result) &&
    text(value.result.currency) && text(value.result.outputUnit) && text(value.result.basisQuality) &&
    text(value.result.costScope) && text(value.result.engineeringReadiness) && text(value.result.quoteReadiness) &&
    Array.isArray(value.result.exclusions) && value.result.exclusions.every(item =>
      object(item) && !!calculationUuid(item.id) && text(item.kind) && text(item.label) && text(item.reason)) &&
    Array.isArray(value.result.assumptions) && value.result.assumptions.every(item =>
      object(item) && object(item.binding) && !!calculationUuid(item.binding.bindingId) &&
      text(item.kind) && text(item.value) && text(item.reason) && (item.zeroReason === null || text(item.zeroReason))) &&
    Array.isArray(value.result.tiers) && value.result.tiers.length > 0 && value.result.tiers.every(tier =>
      object(tier) && positiveInteger(tier.slot) && text(tier.quantity) && text(tier.totalCost) && text(tier.unitCost) &&
      [tier.proposedPrice, tier.proposedAmount, tier.area, tier.markupPercent, tier.grossMarginPercent]
        .every(amount => amount === null || text(amount)) &&
      Array.isArray(tier.lines) && tier.lines.length > 0 && tier.lines.every(line => object(line) &&
        !!calculationUuid(line.lineId) && [line.label, line.usageOrigin, line.usageQuantity, line.measureUnit, line.rateAmount, line.cost].every(text)))
}
