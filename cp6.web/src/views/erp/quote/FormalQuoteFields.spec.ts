import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import samples from './formalQuoteWire.json'
import { matchesQuote } from './formalQuote'
import { original, read } from './formalQuoteSamples'
import { validCandidates, validReceipt, validSelection, validSummary } from './formalQuoteChecks'

vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => 'A', AUTH_EVENT: 'cp6-auth-changed' }))

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(samples.clock))
})
afterEach(() => vi.useRealTimers())

type Path = string[]
function leaves(value: unknown, path: Path = []): Path[] {
  if (!value || typeof value !== 'object' || !Object.keys(value).length) return [path]
  return Object.entries(value).flatMap(([field, child]) => leaves(child, [...path, field]))
}
function change(value: object, path: Path, replace: (value: unknown) => unknown) {
  const parent = path.slice(0, -1).reduce((node, name) => Reflect.get(node, name), value)
  const field = path.at(-1)!
  const next = replace(Reflect.get(parent, field))
  if (next === undefined) Reflect.deleteProperty(parent, field)
  else Reflect.set(parent, field, next)
}
function different(value: unknown) {
  if (typeof value === 'boolean') return !value
  if (typeof value === 'number') return value + 1
  if (typeof value === 'string') {
    if (/^[0-9a-f-]{36}$/.test(value)) return crypto.randomUUID()
    if (/^[0-9a-f]{64}$/.test(value)) return value.replace(/^./, c => c === 'a' ? 'b' : 'a')
    if (/^\d+$/.test(value)) return String(BigInt(value) + 1n)
    if (value === 'DEMO') return 'REAL'
    if (value === 'APPROVED') return 'REJECTED'
    return value + 'X'
  }
  return '不应有值'
}

// 首次签发的摘要、标签后缀、说明内容和新编号没有独立原件，破坏格式。
// 候选的可选商业字段、首次取得的来源与历史旧档只有内部约束，逐项破坏类型或范围。
function formatOnly(name: string, path: string) {
  if (/^(intentDigest|eTag|versionDigest|outcome)$/.test(path)) return true
  if (/^disclosures\.0\.(evidence|relation|detail)\.digest$|^disclosures\.0\.disclosure\.(?!digest)/.test(path)) return true
  if (name === 'submit' && path === 'submissionId' || name === 'receive' && path === 'decision') return true
  if (name === 'copy' && /^body\.(engineeringLineId|lines\.0\.lineId)$/.test(path)) return true
  // 首次取得的工程条件没有第二份原文，另测政策限定的数量、种类及保留标识。
  if (name === 'condition' && /^conditions\.0\.(conditionId|text)$/.test(path)) return true
  if (['create', 'legacy'].includes(name) && /^(evidenceMode|legacy\.|legacyFields\.)/.test(path)) return true
  if (name === 'summary') return !/^(quoteId|net|gross|tax)$/.test(path)
  if (name === 'candidates') return /^items\.0\.(label|body\.(currency|customer|lines\.0\.(product|unit|price|estimate|zeroPriceReason)))/.test(path)
  if (name === 'selection' || name === 'fx') return /^(context|expiresAt|subject\.(tenantId|environmentId|bodyDigest))$/.test(path)
    || path.startsWith('sources.') && !/^sources\.(customer\.|customerKey$|currencyCode$|taxKind$|taxRate$|lines\.0\.(lineId|product|unit\.unitKey|price\.(reference|bpId|product|currency|unit)))/.test(path)
  return false
}
function invalid(value: unknown) {
  if (typeof value === 'number') return NaN
  if (typeof value === 'string') return {}
  return {}
}

const names = Object.keys(samples).filter(name => name !== 'clock')
const root = samples.create.quoteId
function accepted(name: string, value: any) {
  if (name === 'selection' || name === 'fx') return validSelection(value, read('save'), read('save').body)
  if (name === 'candidates') return validCandidates(value, read('save'), read('save').body)
  if (name === 'summary') return validSummary(value, root)
  return matchesQuote(original(name), value)
}
it.each(names)('原样接受 %s，逐叶变异一处即拒绝', name => {
  const sample = Reflect.get(samples, name)
  expect(accepted(name, sample)).toBe(true)
  const missed: string[] = []
  for (const path of leaves(sample)) {
    const value = structuredClone(sample)
    const field = path.join('.')
    change(value, path, formatOnly(name, field) ? invalid : different)
    if (accepted(name, value)) missed.push(field)
  }
  expect(missed).toEqual([])
})

it.each(['owner', 'id', 'version', 'digest'])('来源引用 %s 缺失、空值、错归属，单侧双侧都拒绝', field => {
  for (const wrong of [undefined, null, '', field === 'owner' ? 'Other.Owner' : {}]) {
    const intent = original('seal')
    const receipt = structuredClone(samples.seal)
    const path = ['sources', 'base', field]
    change(receipt, path, () => wrong)
    expect(matchesQuote(intent, receipt as any)).toBe(false)
    change(Reflect.get(intent, 'basis'), path, () => wrong)
    expect(matchesQuote(intent, receipt as any)).toBe(false)
  }
})

it('封存依据独立核实，双缺、错根强标签和同改原件子项不能冒充一致', () => {
  for (const field of ['quoteId', 'phase', 'versionNo', 'eTag', 'evidenceMode', 'body', 'sources',
    'submissionId', 'decisionId', 'decision', 'applicationId']) {
    const intent = original('seal')
    const receipt = read('seal')
    receipt.request = structuredClone(samples.seal.request)
    Reflect.deleteProperty(Reflect.get(intent, 'basis'), field)
    expect(matchesQuote(intent, receipt), field).toBe(false)
    Reflect.deleteProperty(receipt, field)
    expect(matchesQuote(intent, receipt), field).toBe(false)
  }
  const intent = original('seal')
  const other = samples.copy.quoteId
  intent.command.ifMatch = intent.command.ifMatch.replace(root, other)
  const receipt = { ...structuredClone(samples.seal), request: structuredClone(intent.command) }
  expect(matchesQuote(intent, receipt as any)).toBe(false)
})

it('同一份冻结源按 UUID 值比，扩展字段不同、微秒不同不得忽略', () => {
  const r = structuredClone(samples.seal)
  r.body.lines[0]!.lineId = r.body.lines[0]!.lineId.toUpperCase()
  expect(accepted('seal', r)).toBe(true)
  Reflect.set(r.sources.policy, 'extra', 1)
  expect(accepted('seal', r)).toBe(false)
  const altered = structuredClone(samples.seal)
  altered.body.validUntilUtc = altered.body.validUntilUtc.replace(/(\.\d{3})\d+/, '$19999')
  expect(accepted('seal', altered)).toBe(false)
})

it('高精度多行逐列守恒，行号不能重复，免税不得有税额，不反算舍入', () => {
  const r = read('seal')
  const other = crypto.randomUUID()
  const first = r.body.lines[0]
  r.body.lines.push({ ...first, lineId: other, displaySequence: 2 })
  r.sources.lines.push({ ...r.sources.lines[0], lineId: other })
  Object.assign(r.sources, { minorDigits: 4, taxKind: 'ONE_RATE_EXCLUSIVE', taxRate: '10' })
  r.totals = { net: '99999999999999.0001', tax: '0.0002', gross: '99999999999999.0003', lines: [
    { lineId: other, net: '0.0001', tax: '0', gross: '0.0001' },
    { lineId: first.lineId, net: '99999999999999', tax: '0.0002', gross: '99999999999999.0002' },
  ] }
  expect(validReceipt(r, root)).toBe(true)
  for (const wrong of [{ gross: '99999999999999.0004' }, { net: '99999999999999', tax: '0.0003' }])
    expect(validReceipt({ ...r, totals: { ...r.totals, ...wrong } }, root)).toBe(false)
  r.totals.lines[0].lineId = first.lineId
  expect(validReceipt(r, root)).toBe(false)
  r.totals.lines[0].lineId = other
  Object.assign(r.sources, { taxKind: 'EXEMPT', taxRate: '0' })
  expect(validReceipt(r, root)).toBe(false)
})

it('草稿空金额、裁剪和截断分开处理', () => {
  const draft = { ...samples.summary, phase: 'DRAFT', net: null, tax: null, gross: null }
  expect(validSummary(draft as any, root)).toBe(true)
  expect(validSummary({ ...draft, net: '1' } as any, root)).toBe(false)
  expect(validSummary({ ...draft, phase: 'SEALED' } as any, root)).toBe(false)
  expect(validSummary({ ...draft, phase: 'SEALED', gross: '123', redactedFields: ['tax'] } as any, root)).toBe(true)
})

it('披露缺行、重复、另一行或无估算时多一项均拒收', () => {
  const estimate = read('estimate')
  for (const disclosures of [undefined, null, [], [...estimate.disclosures, ...estimate.disclosures]]) {
    expect(validReceipt({ ...estimate, disclosures }, estimate.quoteId)).toBe(false)
  }
  expect(validReceipt({ ...read('seal'), disclosures: estimate.disclosures }, root)).toBe(false)
})

it('同一冻结税源不能换税种和税率，另版合法税源可重新选择', () => {
  const head = read('save')
  const selection = structuredClone(samples.selection)
  Object.assign(selection.sources, { taxKind: 'ONE_RATE_EXCLUSIVE', taxRate: '10' })
  expect(validSelection(selection, head, head.body)).toBe(false)
  selection.sources.tax.version = '2'
  expect(validSelection(selection, head, head.body)).toBe(true)
})

it('同修订摘要与已读封存金额矛盾时拒绝，裁剪后不要求原金额', () => {
  const head = read('seal')
  const summary = { ...samples.summary, net: '4', tax: '1', gross: '5' }
  expect(validSummary(summary as any, root, head)).toBe(false)
  expect(validSummary({ ...summary, redactedFields: ['gross'] } as any, root, head)).toBe(true)
})

it('送审工程政策必须属于原稿指定产品，双侧错指也不能通过', () => {
  const intent = original('submit')
  const value = structuredClone(samples.submit)
  intent.command.engineering.policy.id = value.request.engineering.policy.id = root
  expect(matchesQuote(intent, value as any)).toBe(false)
})

it('附条件封存必须只有一条有效的后续条件，普通正式稿允许无条件', () => {
  const r = read('condition')
  const [condition] = r.conditions
  for (const conditions of [undefined, null, [], [condition, condition], [null],
    ...[{ conditionId: 'load_test' }, { conditionId: 'A'.repeat(129) }, { conditionId: '甲\n乙' },
      { text: ' ' }, { text: '文'.repeat(2049) }, { text: '无效\u0000字符' }, { text: '\ud800' },
      { owner: 'OTHER' }, { kind: 'QUOTE' }, { requiredBefore: 'QUOTE' }]
      .map(change => [{ ...condition, ...change }])]) {
    expect(validReceipt({ ...r, conditions }, r.quoteId)).toBe(false)
  }
  r.conditions[0].text = '核对图纸\r\n\t补充尺寸'
  expect(validReceipt(r, r.quoteId)).toBe(true)
  const standard = read('seal')
  for (const conditions of [undefined, null, []]) expect(validReceipt({ ...standard, conditions }, root)).toBe(true)
  expect(validReceipt({ ...standard, conditions: r.conditions }, root)).toBe(false)
})
