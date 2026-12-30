import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createHash } from 'node:crypto'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { usePermissionStore } from '@/stores/permission'
import Panel from '../SpacePublicationFreeze.vue'
import { matchesResult, positiveRevision, type PendingSeal } from '../publicationContract'

const { post, get, user } = vi.hoisted(() => ({ post: vi.fn(), get: vi.fn(), user: { stamp: 'first' } }))
vi.mock('@/api/http', () => ({ default: { post, get } }))
vi.mock('@/auth/identity', async importOriginal => ({
  ...await importOriginal<typeof import('@/auth/identity')>(), identityStamp: () => user.stamp, AUTH_EVENT: 'auth-change',
}))

const root = '/space/publications/v1/'
const id = (n: number) => 'aaaaaaaa-aaaa-4aaa-8aaa-' + String(n).padStart(12, '0')
const digest = (n: number) => String(n).repeat(64)
const versionId = id(3), publicationId = id(8), publicationRef = 'space:' + publicationId
const target = { warehouseId: id(4), targetId: id(5), digest: digest(1), version: '9223372036854775807',
  precheckId: id(6), cutDigest: digest(2) }
const input = { siteId: id(1), modelId: id(2), versionId, expectedContentRevision: 6,
  expectedPublishedVersionId: id(7), targetDefinitionRef: target, manifestKind: 'FULL_SNAPSHOT' }
const version = { id: versionId, siteId: id(1), modelId: id(2), contentRevision: 6, name: 'A', status: 'Ready', purpose: 'Production' }
const props = { siteId: id(1), model: { id: id(2), siteId: id(1), currentPublishedVersionId: id(7) }, versions: [version] }
const row = { logicalId: id(10), objectType: 'Location', action: 'UpdateMaster', sequenceNo: 1,
  floorLogicalId: id(20), beforeHash: digest(5), afterHash: digest(6), beforeCode: 'A01',
  masterChanged: true, geometryChanged: false, provenanceChanged: false, wmsChanged: true, impactCode: 'WMS_UPDATE_LOCATION',
  afterCode: 'A01', legacyPublishVersion: '4', sourceLocationVersion: '9007199254740993', versionsDiffer: true,
  sourceState: 'CURRENT', blocking: false, problems: [] as string[] }
const decision = { owner: 'SPACE-PUB-01', id: id(13), version: '2', digest: digest(9) }
// 原件使用 Web 字段名，规范摘要按服务端记录的属性顺序和首字母大写形式计算。
const sha = (s: string) => createHash('sha256').update(s).digest('hex')
const canonical = (value: unknown) => sha(JSON.stringify(value).replace(/"([a-z])(\w*)":/g,
  (_, first: string, tail: string) => '"' + first.toUpperCase() + tail + '":'))
const definition = { owner: 'Main.Wms.SpaceTargetDefinition.v1', id: target.targetId, version: target.version, digest: target.digest }
const members = [row.logicalId], dependencies = ['B:' + row.logicalId, 'DESIGN:' + row.floorLogicalId,
  'L:' + id(21), 'MODEL:' + input.modelId, 'S:' + row.logicalId, 'SITE:' + input.siteId, 'WAREHOUSE:' + target.warehouseId]
const items = [{ sourceId: row.logicalId, action: 'UPSERT', revision: row.sourceLocationVersion, code: row.afterCode, path: '[]', attributes: '{}' }]
const publication = { schemaVersion: '1', tenantId: id(30), system: 'CP6.Space', namespace: 'space-location-publication',
  site: { owner: 'Main.Space.PhysicalSiteIdentity.v1', id: input.siteId, version: '1', digest: digest(1) },
  sourceId: publicationId, publicationRef, publicationVersion: '1', sourceRevision: '1', layout: versionId, baseLayout: id(7),
  baseReceipt: id(31), definition, approval: decision, partition: null, members, dependencies, kind: input.manifestKind,
  items, planHash: digest(1), producerRequestDigest: digest(2), producerIntentDigest: digest(3) }
const manifestDigest = canonical(items), memberManifestDigest = canonical({ definition, members, dependencies, partition: null })
const raw = JSON.stringify({ publication, contentDigest: canonical(publication), manifestDigest, memberManifestDigest })
const targets = [{ targetId: target.targetId, raw: btoa(raw), rawSha: sha(raw), deliveryId: id(14) }]
const preview = { input, previewId: 'preview-ticket', previewDigest: digest(3), modelRevision: 'AQAAAAAAAAA=',
  versionRevision: 'AgAAAAAAAAA=', ruleSetVersion: '1', adapterId: 'CP6', capabilityHash: digest(5),
  nativePlanHash: publication.planHash, minimumEnvelopeBytes: 1024, sourceApproval: 'REQUIRED', wmsAdoption: 'UNKNOWN', runtime: 'UNKNOWN',
  writeGateRevision: '4', status: 'Ready', purpose: 'Production', validationRunId: id(11), contentHash: digest(4),
  validationStatus: 'Passed', manifestDigest, memberManifestDigest, targetState: 'CURRENT',
  totalItems: 1, filteredItems: 1, totalIssues: 0, blockingCount: 0, productionEligible: true, designEligible: true,
  issues: [], items: [row], nextCursor: null, targetMembers: 1, boundLocations: 1, manifestOperations: 1,
  sourceFrontier: { revision: 0, publicationId: null }, canPublish: false, requiresSourceApproval: true }
const first = { ...preview, totalItems: 51, filteredItems: 51, nextCursor: 'page2',
  items: Array.from({ length: 50 }, (_, i) => ({ ...row, objectType: 'Floor', logicalId: id(20 + i),
    floorLogicalId: id(20 + i), sequenceNo: i + 1, beforeCode: 'F' + i, afterCode: 'F' + i,
    wmsChanged: false, impactCode: 'RUNTIME_ONLY', sourceState: null, legacyPublishVersion: null,
    sourceLocationVersion: null, versionsDiffer: null })) }
const identity = { versionId, publicationId, publicationRef, publicationVersion: '1', reservationRef: id(9),
  reservationVersion: '1', abandoned: false }
const targetKey = 'source-version:' + versionId
const reservation = { identity, contextRef: digest(7), previewDigest: preview.previewDigest, targetKey,
  contextVersion: '1', requiresSourceApproval: true, canPublish: false,
  expectedContentRevision: 6, expectedPublishedVersionId: id(7), expectedModelRevision: preview.modelRevision,
  expectedWriteGateRevision: '4', operationKind: 'SOURCE_FREEZE',
  approvalBinding: { identity, siteId: id(1), modelId: id(2), contextRef: digest(7), previewDigest: digest(3),
    tenantId: publication.tenantId, sourceIntentDigest: digest(5), frontier: preview.sourceFrontier,
    targets: [{ targetId: id(5), definitionVersion: target.version, definitionDigest: target.digest, cutDigest: target.cutDigest,
      layout: publication.baseLayout, receiptId: publication.baseReceipt, receiptVersion: '1', receiptDigest: digest(6) }] } }
const result = { publicationId, publicationRef, publicationVersion: '1', bindingId: id(12), versionId,
  contentRevision: 6, contentHash: digest(4), freezeRevision: 5, sourceRevision: 1, previousCurrent: id(7),
  expectedModelRevision: preview.modelRevision, sealedModelRevision: 'AwAAAAAAAAA=', validationRunId: id(11),
  manifestDigest, memberManifestDigest, intentDigest: digest(8), state: 'FROZEN',
  transport: 'AWAITING_DELIVERY_AUTHORIZATION', wmsAdoption: 'UNKNOWN', runtime: 'UNKNOWN', promotion: 'WAITING_OWNER_FACTS' }
const original = { result, currentEffect: 'FROZEN', targets, currentFrontier: { revision: 1, publicationId },
  approval: { issuer: 'test', decision, audience: 'SOURCE_FREEZE', binding: reservation.approvalBinding,
    commitProof: 'test-proof', committedXact: '101', validFrom: '2026-12-01T00:00:00Z', expiresAt: '2027-01-01T00:00:00Z', revoked: false } }
const keys = ['space:model:read', 'space:source:publish', 'space:model:publish']
const failure = (status: number, code: string) => ({ response: { status,
  data: status === 404 ? { code: 404, message: 'RESOURCE_NOT_FOUND' } : { status, code } } })
const saved = (): PendingSeal => JSON.parse(sessionStorage.getItem('cp6-space-freeze-v1') || 'null')
function render(locale = 'zh-CN', permissions = keys, selected = props) {
  const pinia = createPinia()
  usePermissionStore(pinia).applyCurrent(permissions)
  const wrapper = mount(Panel, { props: selected, global: { plugins: [pinia, createI18n({ legacy: false, locale })] } })
  wrappers.push(wrapper)
  return wrapper
}
type View = ReturnType<typeof render>
const wrappers: { unmount(): void }[] = []
async function click(w: View, action: string) {
  await w.get('[data-' + action + ']').trigger('click')
  await flushPromises()
}
async function fill(w: View) {
  await w.get('[name=versionId]').setValue(versionId)
  for (const [name, value] of Object.entries(target))
    await w.get('[name=' + name + ']').setValue(name === 'targetId' ? value.toUpperCase() : value)
}
async function ready(w: View) {
  await fill(w)
  post.mockResolvedValueOnce(preview).mockResolvedValueOnce(reservation)
  await click(w, 'preview')
  expect(post).toHaveBeenCalledWith(root + 'previews', input, expect.anything())
  await click(w, 'reserve')
  await w.get('[name=decisionId]').setValue(decision.id.toUpperCase())
  await w.get('[name=decisionVersion]').setValue(decision.version)
  await w.get('[name=decisionDigest]').setValue(decision.digest)
  await w.get('[name=reason]').setValue('核对完毕')
}
function defer() {
  let resolve!: (r: unknown) => void, reject!: (e: unknown) => void
  const promise = new Promise((yes, no) => { resolve = yes; reject = no })
  return { promise, resolve, reject }
}
beforeEach(() => {
  post.mockReset(); get.mockReset(); user.stamp = 'first'
  let n = 50
  vi.stubGlobal('crypto', { randomUUID: () => id(++n) })
})
afterEach(() => {
  for (const w of wrappers.splice(0)) w.unmount()
  sessionStorage.clear()
  vi.unstubAllGlobals()
})

describe('完整预览与来源', () => {
  it.each([
    ['zh-CN', '来源已过时', '不能作为当前绑定', '不能据此封存'],
    ['en', 'Outdated source', 'cannot serve as the current binding', 'cannot be used to seal'],
  ])('仅凭行状态也要标明历史修订的使用限制 %s', async (locale, stale, binding, seal) => {
    const w = render(locale)
    await fill(w)
    post.mockResolvedValueOnce({ ...preview, designEligible: false, boundLocations: 0,
      items: [{ ...row, sourceState: 'STALE', blocking: true, problems: ['SOURCE_BINDING_MISSING'] }],
      issues: [{ code: 'SOURCE_BINDING_MISSING', severity: 'Blocking', logicalId: row.logicalId }],
      blockingCount: 1, totalIssues: 1 })
    await click(w, 'preview')
    const state = w.get('tbody td:nth-child(6)').text()
    for (const text of [stale, binding, seal]) expect(state).toContain(text)
    expect(w.find('[data-seal]').exists()).toBe(false)
  })
  it.each([
    ['zh-CN', '若 Excel/CAD 只改了库位属性', '即使导入成功且验证为 Ready', '缺少匹配的新来源修订就不能封存', '请联系设计负责人核实来源修订后重新预览'],
    ['en', 'If Excel/CAD changed only location attributes', 'even after a successful import and Ready validation', 'cannot seal without a matching new source revision', 'Ask the designer to verify the source revision, then preview again'],
  ])('来源绑定缺失时说明属性导入的限制和下一步，不推断导入经历 %s', async (locale, ...tips) => {
    const w = render(locale)
    await fill(w)
    post.mockResolvedValueOnce({ ...preview, designEligible: false, boundLocations: 0,
      items: [{ ...row, sourceState: 'UNKNOWN', sourceLocationVersion: null, versionsDiffer: null,
        blocking: true, problems: ['SOURCE_BINDING_MISSING'] }],
      issues: [{ code: 'SOURCE_BINDING_MISSING', severity: 'Blocking', logicalId: row.logicalId }],
      blockingCount: 1, totalIssues: 1 })
    await click(w, 'preview')
    for (const text of tips) expect(w.get('p.warning').text()).toContain(text)
    expect(w.find('[data-seal]').exists()).toBe(false)
  })
  it('按服务端逐项区分历史、未知与缺失，不能把旧编号当作有效来源', async () => {
    const w = render()
    await fill(w)
    const items = [{ ...row, sourceState: 'STALE', blocking: true, problems: ['SOURCE_STALE', 'SOURCE_BINDING_MISSING'] },
      { ...row, sequenceNo: 2, logicalId: id(15), beforeCode: 'A02', afterCode: 'A02', sourceLocationVersion: null, versionsDiffer: null,
        sourceState: 'UNKNOWN', blocking: true, problems: ['SOURCE_UNKNOWN', 'SOURCE_BINDING_MISSING'] }]
    const issues = items.flatMap(x => x.problems.map(code => ({ code, severity: 'Blocking', logicalId: x.logicalId })))
    post.mockResolvedValueOnce({ ...preview, items, issues, totalItems: 2, filteredItems: 2, targetMembers: 2, boundLocations: 0,
      manifestDigest: null, memberManifestDigest: null, manifestOperations: null, minimumEnvelopeBytes: null,
      designEligible: false, blockingCount: 4, totalIssues: 4 })
    await click(w, 'preview')
    for (const text of ['9007199254740993', '来源已过时', '来源无法核实', '缺少与当前内容匹配的来源修订', 'Excel/CAD'])
      expect(w.text()).toContain(text)
    expect(w.text()).not.toMatch(/SOURCE_|STALE|UNKNOWN/)
    expect(w.find('[data-seal]').exists()).toBe(false)
  })
  it.each([['zh-CN', '情景版不能封存', '草稿', '请重新验证设计内容'],
    ['en', 'Scenarios cannot be sealed', 'Draft', 'Validate the design again']])
  ('仅诊断草稿和情景版，筛选不能隐藏全量阻断 %s', async (locale, scenario, draft, validate) => {
    const w = render(locale, keys, { ...props, versions: [{ ...version, status: 'Draft', purpose: 'PlanningScenario' }] })
    expect(w.get('[name=versionId]').text()).toContain(locale === 'en' ? 'Scenario' : '情景版')
    await fill(w)
    await w.get('[name=blockingOnly]').setValue(true)
    const issues = ['SCENARIO_NOT_ELIGIBLE', 'DESIGN_NOT_READY', 'VALIDATION_NOT_CURRENT', 'SOURCE_PLAN_UNPROVEN'].map(code => ({ code, severity: 'Blocking', logicalId: null }))
    post.mockResolvedValueOnce({ ...preview, status: 'Draft', purpose: 'PlanningScenario', designEligible: false, productionEligible: false,
      validationStatus: 'UNKNOWN', validationRunId: null, nativePlanHash: null, manifestDigest: null,
      memberManifestDigest: null, manifestOperations: null, minimumEnvelopeBytes: null,
      filteredItems: 0, items: [], totalIssues: issues.length, blockingCount: issues.length, issues })
    await click(w, 'preview')
    for (const label of [scenario, draft, validate]) expect(w.text()).toContain(label)
    expect(w.text()).not.toMatch(/SCENARIO_NOT_ELIGIBLE|DESIGN_NOT_READY|VALIDATION_NOT_CURRENT|SOURCE_PLAN_UNPROVEN/)
    expect(w.get('.warning').text()).toContain(String(issues.length))
    expect(w.find('[data-reserve]').exists()).toBe(false)
  })
  it('翻页只接收同一预览，游标失效后重新预览', async () => {
    const w = render()
    await fill(w)
    post.mockResolvedValueOnce(first)
    await click(w, 'preview')
    get.mockResolvedValueOnce({ ...first, nextCursor: null, items: [{ ...row, sequenceNo: 51 }] })
    await click(w, 'more')
    expect(get).toHaveBeenCalledWith(root + 'previews/preview-ticket/items', expect.objectContaining({ params: expect.objectContaining({ cursor: 'page2', limit: 50 }) }))
    expect(w.text()).toContain('A01')
    post.mockResolvedValueOnce(reservation)
    await click(w, 'reserve')
    expect(w.find('[data-seal]').exists()).toBe(true)
    post.mockResolvedValueOnce(first)
    await click(w, 'preview')
    get.mockRejectedValueOnce(failure(412, 'SPACE_PREVIEW_STALE'))
    await click(w, 'more')
    expect(w.text()).toContain('重新预览')
    expect(w.find('[data-reserve]').exists()).toBe(false)
  })
  it.each(['重复旧序号', '来源前驱变化'])('续页%s时作废预览和已预留的封存上下文', async mode => {
    const w = render()
    await fill(w)
    post.mockResolvedValueOnce(first).mockResolvedValueOnce(reservation)
    await click(w, 'preview'); await click(w, 'reserve')
    expect(w.find('[data-seal]').exists()).toBe(true)
    get.mockResolvedValueOnce({ ...first, nextCursor: null, ...(mode === '重复旧序号'
      ? { items: [first.items[0]] }
      : { items: [{ ...row, sequenceNo: 51 }], sourceFrontier: { revision: 1, publicationId: id(42) } }) })
    await click(w, 'more')
    expect(w.find('[data-seal]').exists()).toBe(false)
    expect(w.text()).not.toContain(publicationRef)
    expect(w.text()).toContain('返回内容与请求不符')
  })
  it.each(['单侧缺失', '双侧缺失', '前驱变化'])('预留与预览的来源前驱%s时禁止封存', async mode => {
    const w = render()
    await fill(w)
    const p = structuredClone(preview), c = structuredClone(reservation)
    if (mode === '前驱变化') Object.assign(c.approvalBinding.frontier, { revision: 1, publicationId: id(42) })
    else {
      Reflect.deleteProperty(c.approvalBinding.frontier, 'publicationId')
      if (mode === '双侧缺失') Reflect.deleteProperty(p.sourceFrontier, 'publicationId')
    }
    post.mockResolvedValueOnce(p).mockResolvedValueOnce(c)
    await click(w, 'preview'); await click(w, 'reserve')
    expect(w.find('[data-seal]').exists()).toBe(false)
    expect(w.text()).toContain('返回内容与请求不符')
  })
  it('模型无读权无入口，只读无预留，撤销发布权不能发送', async () => {
    const denied = render('zh-CN', [])
    expect(denied.find('[data-freeze]').exists()).toBe(false)
    const w = render('zh-CN', keys.slice(0, 1))
    await fill(w)
    post.mockResolvedValueOnce(preview)
    await click(w, 'preview')
    expect(w.find('[data-reserve]').exists()).toBe(false)
    usePermissionStore().applyCurrent([])
    await flushPromises()
    expect(w.text()).not.toContain('A01')
  })
  it('预留丢回包按版本读号，不能仅凭编号封存', async () => {
    const w = render()
    await fill(w)
    post.mockResolvedValueOnce(preview).mockRejectedValueOnce(new Error())
    await click(w, 'preview'); await click(w, 'reserve')
    get.mockResolvedValueOnce(identity)
    await click(w, 'reservation')
    expect(get).toHaveBeenCalledWith(root + 'versions/' + versionId + '/reservation', expect.anything())
    expect(w.text()).toContain(publicationRef)
    expect(w.find('[data-seal]').exists()).toBe(false)
  })
  it('正整数字符串不转浮点数，越界和非规范形式不发送', async () => {
    expect(positiveRevision(target.version)).toBe(true)
    for (const value of ['9223372036854775808', '01', '0', '-1', ' 1', 1, null]) expect(positiveRevision(value)).toBe(false)
    const w = render()
    await fill(w)
    await w.get('[name=version]').setValue('01')
    await click(w, 'preview')
    expect(post).not.toHaveBeenCalled()
  })
})

describe('封存回执与恢复', () => {
  it('预留阶段禁读原件并保留批准说明，按版查号后仍能读已有原件', async () => {
    const w = render()
    await ready(w)
    expect(w.get('[data-original]').attributes('disabled')).toBeDefined()
    await click(w, 'original')
    expect(get).not.toHaveBeenCalled()
    expect((w.get('[name=reason]').element as HTMLInputElement).value).toBe('核对完毕')
    get.mockResolvedValueOnce(identity).mockResolvedValueOnce(original)
    await click(w, 'reservation')
    await click(w, 'original')
    expect(w.text()).toContain(sha(raw))
  })
  describe.each(['SOURCE_APPROVAL_UNAVAILABLE', 'TECHNICAL_RETRY'])('%s', code => {
    it('查无先于明确回滚，保留新说明和批准输入，主动再封存换键', async () => {
      const w = render()
      await ready(w)
      const seal = defer(), lookup = defer()
      post.mockReturnValueOnce(seal.promise)
      get.mockReturnValueOnce(lookup.promise)
      await click(w, 'seal')
      const record = saved()
      await w.get('[name=reason]').setValue('新说明')
      await w.get('[name=decisionVersion]').setValue('9')
      await click(w, 'lookup')
      lookup.reject(failure(404, 'RESOURCE_NOT_FOUND'))
      await flushPromises()
      expect(saved()).toEqual(record)
      expect(w.text()).toContain('访问受限或找不到记录')
      expect(w.find('[data-seal]').exists()).toBe(false)
      expect(w.text()).not.toContain('A01')
      expect(w.text()).not.toContain(publicationRef)
      expect((w.get('[name=reason]').element as HTMLInputElement).value).toBe('新说明')
      expect((w.get('[name=decisionVersion]').element as HTMLInputElement).value).toBe('9')
      seal.reject(failure(503, code))
      await flushPromises()
      expect(saved()).toBeNull()
      expect(w.find('[data-lookup]').exists()).toBe(false)
      expect(get).toHaveBeenCalledTimes(1)
      expect(post).toHaveBeenCalledTimes(3)
      post.mockResolvedValueOnce(result)
      await click(w, 'seal')
      expect(post.mock.calls[3]![1]).toEqual({ ...record.body, reason: '新说明',
        sourceDecisionRef: { ...record.body.sourceDecisionRef, version: '9' } })
      const newKey = post.mock.calls[3]![2].headers['Idempotency-Key']
      expect(newKey).toBeTruthy()
      expect(newKey).not.toBe(record.operationKey)
    })
    it.each(['改说明', '切版', '清空'])('迟到回滚只结束原件，%s 后刷新不再查回', async edit => {
      const other = { ...version, id: id(42), name: 'B' }
      const w = render('zh-CN', keys, { ...props, versions: [version, other] })
      await ready(w)
      const late = defer()
      post.mockReturnValueOnce(late.promise)
      await click(w, 'seal')
      const record = saved()
      expect(record).toBeTruthy()
      if (edit === '改说明') await w.get('[name=reason]').setValue('新说明')
      else if (edit === '切版') await w.get('[name=versionId]').setValue(other.id)
      else await click(w, 'reset')
      expect(saved()).toEqual(record)
      late.reject(failure(503, code))
      await flushPromises()
      expect(saved()).toBeNull()
      expect(w.find('[data-lookup]').exists()).toBe(false)
      expect(w.get('[role=status]').text()).toBe('')
      expect(post).toHaveBeenCalledTimes(3)
      if (edit === '改说明') {
        expect((w.get('[name=reason]').element as HTMLInputElement).value).toBe('新说明')
        expect(w.get('[data-preview]').attributes('disabled')).toBeUndefined()
        post.mockRejectedValueOnce(failure(503, code))
        await click(w, 'seal')
        expect(post.mock.calls[3]![1].reason).toBe('新说明')
        expect(post.mock.calls[3]![2].headers['Idempotency-Key']).toBeTruthy()
        expect(post.mock.calls[3]![2].headers['Idempotency-Key']).not.toBe(record.operationKey)
      } else {
        expect((w.get('[name=versionId]').element as HTMLSelectElement).value).toBe(edit === '切版' ? other.id : '')
        expect(w.find('[name=reason]').exists()).toBe(false)
        if (edit === '清空') await fill(w)
        expect(w.get('[data-reservation]').attributes('disabled')).toBeUndefined()
        expect(w.get('[data-preview]').attributes('disabled')).toBeUndefined()
      }
      wrappers.pop()?.unmount()
      render()
      await flushPromises()
      expect(get).not.toHaveBeenCalled()
    })
    it('未改稿时手动同键同体重试', async () => {
      const w = render()
      await ready(w)
      post.mockRejectedValueOnce(failure(503, code)).mockResolvedValueOnce(result)
      await click(w, 'seal')
      expect(post).toHaveBeenCalledTimes(3)
      await click(w, 'seal')
      expect(post.mock.calls[3]).toEqual(post.mock.calls[2])
      expect(w.text()).toContain(result.bindingId)
    })
  })
  it.each([[503, 'SPACE_PUBLICATION_UNKNOWN'], [409, 'REQUEST_CONTENT_CONFLICT'], [404, 'RESOURCE_NOT_FOUND']] as const)
  ('改稿后迟到的 %s %s 保留原件，查无也不重发', async (status, code) => {
    const w = render()
    await ready(w)
    const late = defer()
    post.mockReturnValueOnce(late.promise)
    await click(w, 'seal')
    const record = saved()
    await w.get('[name=reason]').setValue('新说明')
    late.reject(failure(status, code))
    await flushPromises()
    expect(saved()).toEqual(record)
    get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await click(w, 'lookup')
    expect(get).toHaveBeenCalledTimes(1)
    expect(saved()).toEqual(record)
    expect(post).toHaveBeenCalledTimes(3)
  })
  it('回滚先于在途查回到达，解除等待且不让旧查无清空新稿', async () => {
    const w = render()
    await ready(w)
    const seal = defer(), lookup = defer()
    post.mockReturnValueOnce(seal.promise)
    get.mockReturnValueOnce(lookup.promise)
    await click(w, 'seal')
    await w.get('[name=reason]').setValue('新说明')
    await click(w, 'lookup')
    expect(get).toHaveBeenCalledTimes(1)
    seal.reject(failure(503, 'TECHNICAL_RETRY'))
    await flushPromises()
    expect(w.get('[data-preview]').attributes('disabled')).toBeUndefined()
    lookup.reject(failure(404, 'RESOURCE_NOT_FOUND'))
    await flushPromises()
    expect((w.get('[name=reason]').element as HTMLInputElement).value).toBe('新说明')
    expect(saved()).toBeNull()
    expect(post).toHaveBeenCalledTimes(3)
  })
  it('查无后撤读仍清空草稿，迟到的回滚不能结清已失权的原件', async () => {
    const w = render()
    await ready(w)
    const seal = defer()
    post.mockReturnValueOnce(seal.promise)
    await click(w, 'seal')
    const record = saved()
    await w.get('[name=reason]').setValue('新说明')
    get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await click(w, 'lookup')
    expect(w.find('[name=reason]').exists()).toBe(true)
    usePermissionStore().applyCurrent([])
    seal.reject(failure(503, 'TECHNICAL_RETRY'))
    await flushPromises()
    expect(w.find('[data-freeze]').exists()).toBe(false)
    expect(saved()).toEqual(record)
    get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    usePermissionStore().applyCurrent(keys)
    await flushPromises()
    expect(w.find('[name=reason]').exists()).toBe(false)
    expect(post).toHaveBeenCalledTimes(3)
  })
  it.each([401, 403])('查回明确受限 %s 清除预览和批准输入，原件仍未决', async status => {
    const w = render()
    await ready(w)
    post.mockRejectedValueOnce(failure(503, 'SPACE_PUBLICATION_UNKNOWN'))
    await click(w, 'seal')
    const record = saved()
    await w.get('[name=reason]').setValue('新说明')
    get.mockRejectedValueOnce(failure(status, 'DENIED'))
    await click(w, 'lookup')
    expect(w.text()).toContain('访问受限或找不到记录')
    expect(w.text()).not.toContain('A01')
    expect(w.find('[name=reason]').exists()).toBe(false)
    expect(saved()).toEqual(record)
    expect(post).toHaveBeenCalledTimes(3)
  })
  it('卸载后旧面板的回滚不清除新面板已接管的原件', async () => {
    const w = render()
    await ready(w)
    const late = defer()
    post.mockReturnValueOnce(late.promise)
    await click(w, 'seal')
    const record = saved()
    wrappers.pop()?.unmount()
    get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    const next = render()
    await flushPromises()
    late.reject(failure(503, 'TECHNICAL_RETRY'))
    await flushPromises()
    expect(saved()).toEqual(record)
    expect(next.find('[data-lookup]').exists()).toBe(true)
    expect(post).toHaveBeenCalledTimes(3)
  })
  it.each(['换人', '替换记录'])('%s 后迟到回滚不能清除替换后的记录', async change => {
    const w = render()
    await ready(w)
    const late = defer()
    post.mockReturnValueOnce(late.promise)
    await click(w, 'seal')
    await w.get('[name=reason]').setValue('新说明')
    const replacement = { ...saved(), operationKey: id(73) }
    if (change === '换人') replacement.identityStamp = user.stamp = 'second'
    sessionStorage.setItem('cp6-space-freeze-v1', JSON.stringify(replacement))
    late.reject(failure(503, 'TECHNICAL_RETRY'))
    await flushPromises()
    expect(saved()).toEqual(replacement)
    expect(post).toHaveBeenCalledTimes(3)
  })
  it('发前持久化原请求，刷新查回原编号并读取目标清单', async () => {
    const w = render()
    await ready(w)
    let sent: PendingSeal | undefined
    post.mockImplementationOnce(() => { sent = saved(); return Promise.reject(new Error()) })
    await click(w, 'seal')
    const record = saved()
    expect(sent).toEqual(record)
    expect(record).toMatchObject({ identityStamp: 'first', operationKind: 'SOURCE_FREEZE', targetKey,
      body: { versionId, expectedContentRevision: 6, sourceDecisionRef: decision, reason: '核对完毕', previewId: preview.previewId,
        previewDigest: preview.previewDigest, contextRef: reservation.contextRef, expectedWriteGateRevision: '4' } })
    expect(post).toHaveBeenLastCalledWith(root + 'publications', record.body, expect.objectContaining({ headers: { 'Idempotency-Key': record.operationKey } }))
    expect(w.text()).toContain('结果未知')
    wrappers.pop()?.unmount()
    get.mockResolvedValueOnce({ ...result, versionId: versionId.toUpperCase() })
    const reloaded = render('zh-CN', [keys[0]!])
    await flushPromises()
    expect(get).toHaveBeenCalledWith(root + 'operations/lookup', expect.objectContaining({ params: {
      operationKind: 'SOURCE_FREEZE', targetKey, operationKey: record.operationKey } }))
    expect(post).toHaveBeenCalledTimes(3)
    expect(saved()).toBeNull()
    expect(reloaded.text()).toContain('已封存，待授权')
    expect(reloaded.text()).toContain(result.bindingId)
    expect(reloaded.text()).not.toMatch(/已发布|已上线|已采用/)
    get.mockResolvedValueOnce(original)
    await click(reloaded, 'original')
    expect(reloaded.text()).toContain(sha(raw))
    expect(reloaded.get('a[download]').attributes('href')).toBe('data:application/json;base64,' + btoa(raw))
  })
  it.each([['zh-CN', '批准来源未配置，不能封存'], ['en', 'Approval source is not configured']])('无批准来源不自动重发 %s', async (locale, message) => {
    const w = render(locale)
    await ready(w)
    post.mockRejectedValueOnce(failure(503, 'SOURCE_APPROVAL_UNAVAILABLE'))
    await click(w, 'seal')
    expect(w.text()).toContain(message)
    expect(w.text()).not.toMatch(/SOURCE_APPROVAL|已封存|Sealed,/)
    expect(post).toHaveBeenCalledTimes(3)
    expect(get).not.toHaveBeenCalled()
    expect(saved()).toBeNull()
    post.mockRejectedValueOnce(failure(503, 'TECHNICAL_RETRY'))
    await click(w, 'seal')
    expect(post.mock.calls[3]).toEqual(post.mock.calls[2])
    await w.get('[name=reason]').setValue('补充说明')
    post.mockResolvedValueOnce(result)
    await click(w, 'seal')
    expect(post.mock.calls[4]![2].headers).not.toEqual(post.mock.calls[3]![2].headers)
    expect(w.text()).toContain(locale === 'en' ? 'Sealed, awaiting authorization' : '已封存，待授权')
  })
  it.each([[409, 'SOURCE_INTENT_CONFLICT', '冲突'], [422, 'SOURCE_APPROVAL_INVALID', '批准无效'],
    [413, 'SPACE_ADOPTION_TOO_LARGE', '超出'], [404, 'RESOURCE_NOT_FOUND', '受限'], [403, 'SPACE_EXTERNAL_SUBJECT_DENIED', '受限']] as const)
  ('明确拒绝按错误码本地化 %s %s', async (status, code, message) => {
    const w = render()
    await ready(w)
    post.mockRejectedValueOnce(failure(status, code))
    await click(w, 'seal')
    expect(w.text()).toContain(message)
    expect(w.text()).not.toContain(code)
    expect(w.find('[data-lookup]').exists()).toBe(false)
    expect(w.text()).not.toContain('已封存')
  })
  it.each([[503, 'SPACE_PUBLICATION_UNKNOWN'], [401, 'UNAUTHORIZED']] as const)('未知后查无、受限和回执不符均保留原键，只查询不重发 %s', async (status, code) => {
    const w = render()
    await ready(w)
    post.mockRejectedValueOnce(failure(status, code))
    await click(w, 'seal')
    const record = saved()
    expect(record).toBeTruthy()
    expect(w.find('[data-seal]').exists()).toBe(false)
    expect(w.get('[data-preview]').attributes('disabled')).toBeDefined()
    expect(w.get('[data-reservation]').attributes('disabled')).toBeDefined()
    get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND')).mockResolvedValueOnce({ ...result, publicationId: id(21) })
    for (let i = 0; i < 2; i++) {
      await click(w, 'lookup')
      expect(saved()).toEqual(record)
      expect(w.find('[data-seal]').exists()).toBe(false)
      expect(w.text()).not.toContain('已封存')
    }
    expect(post).toHaveBeenCalledTimes(3)
  })
  it('换身份立即清除原请求，旧回包不能显示或跨身份恢复', async () => {
    const w = render()
    await ready(w)
    const blocked = defer()
    post.mockReturnValueOnce(blocked.promise)
    await click(w, 'seal')
    expect(saved()).toBeTruthy()
    user.stamp = 'second'
    window.dispatchEvent(new Event('auth-change'))
    blocked.resolve(result)
    await flushPromises()
    expect(saved()).toBeNull()
    expect(w.text()).not.toContain(publicationRef)
    render()
    await flushPromises()
    expect(get).not.toHaveBeenCalled()
  })
  it('离页换人也清除本标签的请求，未挂载时不依赖面板监听', async () => {
    const auth = await vi.importActual<typeof import('@/auth/identity')>('@/auth/identity')
    const old = auth.identityStamp()
    sessionStorage.setItem(auth.SPACE_FREEZE_RECOVERY_KEY, JSON.stringify({ identityStamp: old }))
    const delivery = auth.SPACE_DELIVERY_PREFIX + 'delivery:SOURCE_DELIVER'
    const resume = auth.SPACE_DELIVERY_PREFIX + 'delivery:SOURCE_DELIVERY_RESUME'
    for (const name of [delivery, resume]) sessionStorage.setItem(name, JSON.stringify({ identityStamp: old }))
    auth.clearTabIdentity()
    expect(saved()).toBeTruthy()
    for (const name of [delivery, resume]) expect(sessionStorage.getItem(name)).toBeTruthy()
    localStorage.setItem(auth.AUTH_EPOCH, 'new-session')
    auth.clearTabIdentity()
    expect(saved()).toBeNull()
    for (const name of [delivery, resume]) expect(sessionStorage.getItem(name)).toBeNull()
    localStorage.removeItem(auth.AUTH_EPOCH)
  })
  it('未决查回迟到时不覆盖新说明，主动查回也保留改稿', async () => {
    const w = render()
    await ready(w)
    post.mockRejectedValueOnce(failure(409, 'REQUEST_CONTENT_CONFLICT'))
    await click(w, 'seal')
    expect(w.text()).toContain('编号与请求冲突')
    const late = defer()
    get.mockReturnValueOnce(late.promise).mockResolvedValueOnce(result)
    await click(w, 'lookup')
    await w.get('[name=reason]').setValue('新说明')
    late.resolve(result)
    await flushPromises()
    expect(w.text()).not.toContain('已封存')
    expect(saved()).toBeTruthy()
    await click(w, 'lookup')
    expect((w.get('[name=reason]').element as HTMLInputElement).value).toBe('新说明')
    expect(saved()).toBeNull()
    expect(w.find('[data-seal]').exists()).toBe(false)
  })
  it('错目标预留、错绑定原件和换版本后迟到的原件都不能应用', async () => {
    const w = render()
    await fill(w)
    post.mockResolvedValueOnce(preview).mockResolvedValueOnce({ ...reservation, targetKey: 'source-version:' + id(22) })
    await click(w, 'preview'); await click(w, 'reserve')
    expect(w.find('[name=reason]').exists()).toBe(false)
    await ready(w)
    post.mockResolvedValueOnce(result)
    await click(w, 'seal')
    const late = defer()
    get.mockResolvedValueOnce({ ...original, result: { ...result, bindingId: id(32) } })
      .mockReturnValueOnce(late.promise)
    await click(w, 'original')
    expect(w.find('a[download]').exists()).toBe(false)
    await click(w, 'original')
    await w.get('[name=versionId]').setValue('')
    late.resolve(original)
    await flushPromises()
    expect(w.find('a[download]').exists()).toBe(false)
    expect(w.text()).not.toContain(result.bindingId)
  })
  it.each(['异常', '静默丢失'])('请求无法落盘时不发送 %s', async mode => {
    const w = render()
    await ready(w)
    const disk = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      if (mode === '异常') throw new Error()
    })
    try { await click(w, 'seal') } finally { disk.mockRestore() }
    expect(post).toHaveBeenCalledTimes(2)
    expect(w.text()).toContain('保存')
  })
  it.each(['reason', 'decisionId', 'digest', 'versionId', 'blockingOnly', 'manifestKind', 'reset', 'scope', 'site'])('改稿或切换 %s 后丢弃迟到回执并保留未决原件', async field => {
    const w = render()
    await ready(w)
    const blocked = defer()
    post.mockReturnValueOnce(blocked.promise)
    await click(w, 'seal')
    const pending = saved()
    if (field === 'scope') await w.setProps({ versions: [{ ...version, contentRevision: 7 }] })
    else if (field === 'site') await w.setProps({ siteId: id(41), model: undefined, versions: [] })
    else if (field === 'reset') await click(w, 'reset')
    else await w.get('[name=' + field + ']').setValue(({ versionId: '', blockingOnly: true, manifestKind: 'DELTA' } as Record<string, string | boolean>)[field] ?? '修改')
    blocked.resolve(result)
    await flushPromises()
    expect(saved()).toEqual(pending)
    expect(w.text()).not.toContain('已封存')
    expect(w.find('[data-lookup]').exists()).toBe(true)
  })
  it('旧预览失败不能覆盖新预览，撤权后不应用在途回应', async () => {
    const w = render()
    await fill(w)
    const before = defer(), after = defer()
    post.mockReturnValueOnce(before.promise).mockResolvedValueOnce(preview).mockReturnValueOnce(after.promise)
    await click(w, 'preview')
    await w.get('[name=version]').setValue('2')
    await w.get('[name=version]').setValue(target.version)
    await click(w, 'preview')
    before.reject(failure(404, 'RESOURCE_NOT_FOUND'))
    await flushPromises()
    expect(w.text()).toContain('A01')
    expect(w.text()).not.toContain('受限')
    await click(w, 'reserve')
    usePermissionStore().applyCurrent([keys[0]!])
    after.resolve(reservation)
    await flushPromises()
    expect(w.text()).not.toContain(publicationRef)
  })
  it('单侧、双侧缺字段、继承值、非有限数及跨对象回执一律拒绝', async () => {
    const w = render()
    await ready(w)
    post.mockRejectedValueOnce(new Error())
    await click(w, 'seal')
    const pending = saved()
    expect(matchesResult(pending, result)).toBe(true)
    for (const field of ['publicationId', 'manifestDigest', 'memberManifestDigest', 'validationRunId', 'contentHash', 'expectedModelRevision']) {
      const bad = { ...result } as Record<string, unknown>
      delete bad[field]
      const broken = structuredClone(pending)
      Reflect.deleteProperty(broken.expected, field)
      expect(matchesResult(pending, bad)).toBe(false)
      expect(matchesResult(broken, result)).toBe(false)
      expect(matchesResult(broken, bad)).toBe(false)
      expect(matchesResult(pending, Object.assign(Object.create({ [field]: result[field as keyof typeof result] }), bad))).toBe(false)
    }
    for (const change of [{ bindingId: null }, { versionId: id(25) }, { contentRevision: NaN }, { sourceRevision: Infinity },
      { transport: '' }, { previousCurrent: null }, { intentDigest: undefined }, { freezeRevision: 2 }, { wmsAdoption: 'APPLIED' }])
      expect(matchesResult(pending, { ...result, ...change })).toBe(false)
  })
})

describe('固定交付接线', () => {
  it('交付读取返回 401 时撤下原件，父页保留重新登录提示', async () => {
    const w = render()
    await fill(w)
    get.mockResolvedValueOnce(identity).mockResolvedValueOnce(original).mockRejectedValueOnce(failure(401, 'REAUTH_REQUIRED'))
    await click(w, 'reservation')
    await click(w, 'original')
    await vi.waitFor(() => expect(w.text()).toContain('重新登录'))
    expect(w.find('a[download]').exists()).toBe(false)
    expect(w.text()).not.toMatch(/与请求不符|访问受限或找不到记录/)
  })

  it('从按版取回的封存原件进入交付，只读取该目标进度', async () => {
    const w = render()
    await fill(w)
    get.mockResolvedValueOnce(identity).mockResolvedValueOnce(original).mockResolvedValueOnce({
      publicationId, targetId: target.targetId, deliveryId: id(14), current: null, canRegister: true,
      checkedAt: '2026-12-30T14:50:00Z', allowedSteps: [], rawSha: sha(raw),
    })
    await click(w, 'reservation')
    await click(w, 'original')
    expect(w.get('[data-delivery]').text()).toContain(target.targetId)
    expect(get).toHaveBeenLastCalledWith(root + 'deliveries/' + id(14),
      expect.objectContaining({ params: { view: 'progress' }, transformResponse: expect.any(Array) }))
    expect(post).not.toHaveBeenCalled()
    get.mockRejectedValueOnce(failure(404, 'RESOURCE_NOT_FOUND'))
    await click(w, 'delivery-refresh')
    expect(w.find('a[download]').exists()).toBe(false)
    expect(w.text()).not.toContain(sha(raw))
  })
})
