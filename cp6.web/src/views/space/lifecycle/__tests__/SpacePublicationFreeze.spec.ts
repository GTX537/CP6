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
  afterCode: 'A01', legacyPublishVersion: '4', sourceLocationVersion: '9007199254740993', versionsDiffer: true,
  sourceState: 'CURRENT', blocking: false, problems: [] as string[] }
const decision = { owner: 'SPACE-PUB-01', id: id(13), version: '2', digest: digest(9) }
// 原件使用 Web 字段名，规范摘要按服务端记录的属性顺序和首字母大写形式计算。
const sha = (s: string) => createHash('sha256').update(s).digest('hex')
const canonical = (value: unknown) => sha(JSON.stringify(value).replace(/"([a-z])(\w*)":/g,
  (_, first: string, tail: string) => '"' + first.toUpperCase() + tail + '":'))
const definition = { owner: 'Main.Wms.SpaceTargetDefinition.v1', id: target.targetId, version: target.version, digest: target.digest }
const members = [row.logicalId], dependencies = [id(20)]
const items = [{ sourceId: row.logicalId, action: 'UPSERT', revision: row.sourceLocationVersion, code: row.afterCode, path: '[]', attributes: '{}' }]
const publication = { schemaVersion: '1', tenantId: id(30), system: 'CP6.Space', namespace: 'space-location-publication',
  site: { owner: 'Main.Space.PhysicalSiteIdentity.v1', id: input.siteId, version: '1', digest: digest(1) },
  sourceId: publicationId, publicationRef, publicationVersion: '1', sourceRevision: '1', layout: versionId, baseLayout: id(7),
  baseReceipt: id(31), definition, approval: decision, partition: null, members, dependencies, kind: input.manifestKind,
  items, planHash: digest(1), producerRequestDigest: digest(2), producerIntentDigest: digest(3) }
const manifestDigest = canonical(items), memberManifestDigest = canonical({ definition, members, dependencies, partition: null })
const raw = JSON.stringify({ publication, contentDigest: canonical(publication), manifestDigest, memberManifestDigest })
const targets = [{ targetId: target.targetId, raw: btoa(raw), rawSha: sha(raw), deliveryId: id(14) }]
const preview = { input, previewId: 'preview-ticket', previewDigest: digest(3), modelRevision: 'revision',
  writeGateRevision: '4', status: 'Ready', purpose: 'Production', validationRunId: id(11), contentHash: digest(4),
  validationStatus: 'Passed', manifestDigest, memberManifestDigest, targetState: 'CURRENT',
  totalItems: 1, filteredItems: 1, totalIssues: 0, blockingCount: 0, productionEligible: true, designEligible: true,
  issues: [], items: [row], nextCursor: null, targetMembers: 1, boundLocations: 1, manifestOperations: 1,
  sourceFrontier: { revision: 0, publicationId: null }, canPublish: false, requiresSourceApproval: true }
const identity = { versionId, publicationId, publicationRef, publicationVersion: '1', reservationRef: id(9),
  reservationVersion: '1', abandoned: false }
const targetKey = 'source-version:' + versionId
const reservation = { identity, contextRef: digest(7), previewDigest: preview.previewDigest, targetKey,
  expectedContentRevision: 6, expectedPublishedVersionId: id(7), expectedModelRevision: 'revision',
  expectedWriteGateRevision: '4', operationKind: 'SOURCE_FREEZE',
  approvalBinding: { identity, siteId: id(1), modelId: id(2), contextRef: digest(7), previewDigest: digest(3),
    targets: [{ targetId: id(5), definitionVersion: target.version, definitionDigest: target.digest, cutDigest: target.cutDigest }] } }
const result = { publicationId, publicationRef, publicationVersion: '1', bindingId: id(12), versionId,
  contentRevision: 6, contentHash: digest(4), freezeRevision: 5, sourceRevision: 1, previousCurrent: id(7),
  expectedModelRevision: 'revision', sealedModelRevision: 'revision-2', validationRunId: id(11),
  manifestDigest, memberManifestDigest, intentDigest: digest(8), state: 'FROZEN',
  transport: 'AWAITING_DELIVERY_AUTHORIZATION', wmsAdoption: 'UNKNOWN', runtime: 'UNKNOWN', promotion: 'WAITING_OWNER_FACTS' }
const keys = ['space:model:read', 'space:source:publish', 'space:model:publish']
const failure = (status: number, code: string) => ({ response: { status, data: { code } } })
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
  it('按服务端逐项区分历史、未知与缺失，不能把旧编号当作有效来源', async () => {
    const w = render()
    await fill(w)
    const items = [{ ...row, sourceState: 'STALE', blocking: true, problems: ['SOURCE_STALE', 'SOURCE_BINDING_MISSING'] },
      { ...row, sequenceNo: 2, logicalId: id(15), afterCode: 'A02', sourceLocationVersion: null, versionsDiffer: null,
        sourceState: 'UNKNOWN', blocking: true, problems: ['SOURCE_UNKNOWN', 'SOURCE_BINDING_MISSING'] }]
    const issues = items.flatMap(x => x.problems.map(code => ({ code, severity: 'Blocking', logicalId: x.logicalId })))
    post.mockResolvedValueOnce({ ...preview, items, issues, totalItems: 2, filteredItems: 2, targetMembers: 2, boundLocations: 0,
      manifestDigest: null, memberManifestDigest: null, manifestOperations: null, designEligible: false, blockingCount: 4, totalIssues: 4 })
    await click(w, 'preview')
    for (const text of ['9007199254740993', '来源已变化', '来源无法核实', '缺少与当前内容匹配的来源修订', 'Excel/CAD'])
      expect(w.text()).toContain(text)
    expect(w.text()).not.toMatch(/SOURCE_|STALE|UNKNOWN/)
    expect(w.find('[data-seal]').exists()).toBe(false)
  })
  it('仅诊断草稿和情景版，筛选不能隐藏全量阻断', async () => {
    const w = render('zh-CN', keys, { ...props, versions: [{ ...version, status: 'Draft', purpose: 'Scenario' }] })
    await fill(w)
    await w.get('[name=blockingOnly]').setValue(true)
    const issues = ['SCENARIO_NOT_ELIGIBLE', 'DESIGN_NOT_READY', 'VALIDATION_NOT_CURRENT'].map(code => ({ code, severity: 'Blocking', logicalId: null }))
    post.mockResolvedValueOnce({ ...preview, status: 'Draft', purpose: 'Scenario', designEligible: false, productionEligible: false,
      validationStatus: 'UNKNOWN', validationRunId: null, filteredItems: 0, items: [], totalIssues: 3, blockingCount: 3, issues })
    await click(w, 'preview')
    expect(w.text()).toContain('情景版不能封存')
    expect(w.text()).toContain('草稿')
    expect(w.text()).toContain('3')
    expect(w.find('[data-reserve]').exists()).toBe(false)
  })
  it('翻页只接收同一预览，游标失效后重新预览', async () => {
    const w = render()
    await fill(w)
    const first = { ...preview, totalItems: 51, filteredItems: 51, items: Array.from({ length: 50 }, (_, i) => ({
      ...row, objectType: 'Floor', logicalId: id(100 + i), sequenceNo: i + 1, sourceState: null,
      legacyPublishVersion: null, sourceLocationVersion: null, versionsDiffer: null, afterCode: 'F' + i })), nextCursor: 'page2' }
    post.mockResolvedValueOnce(first)
    await click(w, 'preview')
    get.mockResolvedValueOnce({ ...first, nextCursor: null, items: [{ ...row, sequenceNo: 51 }] })
    await click(w, 'more')
    expect(get).toHaveBeenCalledWith(root + 'previews/preview-ticket/items', expect.objectContaining({ params: expect.objectContaining({ cursor: 'page2', limit: 50 }) }))
    expect(w.text()).toContain('A01')
    post.mockResolvedValueOnce(first)
    await click(w, 'preview')
    get.mockRejectedValueOnce(failure(412, 'SPACE_PREVIEW_STALE'))
    await click(w, 'more')
    expect(w.text()).toContain('重新预览')
    expect(w.find('[data-reserve]').exists()).toBe(false)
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
    get.mockResolvedValueOnce({ result, currentEffect: 'FROZEN', targets })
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
    [413, 'SPACE_ADOPTION_TOO_LARGE', '超出'], [404, 'RESOURCE_NOT_FOUND', '受限'], [403, 'SPACE_EXTERNAL_SUBJECT_DENIED', '受限']])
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
  it('未知后查无、受限和回执不符均保留原键，只查询不重发', async () => {
    const w = render()
    await ready(w)
    post.mockRejectedValueOnce(failure(503, 'SPACE_PUBLICATION_UNKNOWN'))
    await click(w, 'seal')
    const record = saved()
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
    auth.clearTabIdentity()
    expect(saved()).toBeTruthy()
    localStorage.setItem(auth.AUTH_EPOCH, 'new-session')
    auth.clearTabIdentity()
    expect(saved()).toBeNull()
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
    get.mockResolvedValueOnce({ result: { ...result, bindingId: id(32) }, currentEffect: 'FROZEN', targets })
      .mockReturnValueOnce(late.promise)
    await click(w, 'original')
    expect(w.find('a[download]').exists()).toBe(false)
    await click(w, 'original')
    await w.get('[name=versionId]').setValue('')
    late.resolve({ result, currentEffect: 'FROZEN', targets })
    await flushPromises()
    expect(w.find('a[download]').exists()).toBe(false)
    expect(w.text()).not.toContain(result.bindingId)
  })
  it('请求无法落盘时不发送', async () => {
    const w = render()
    await ready(w)
    const disk = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error() })
    try { await click(w, 'seal') } finally { disk.mockRestore() }
    expect(post).toHaveBeenCalledTimes(2)
    expect(w.text()).toContain('保存')
  })
  it.each(['reason', 'decisionId', 'digest', 'versionId', 'blockingOnly', 'manifestKind', 'reset', 'scope'])('改稿或切换 %s 后丢弃迟到回执并保留未决原件', async field => {
    const w = render()
    await ready(w)
    const blocked = defer()
    post.mockReturnValueOnce(blocked.promise)
    await click(w, 'seal')
    const pending = saved()
    if (field === 'scope') await w.setProps({ versions: [{ ...version, contentRevision: 7 }] })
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
