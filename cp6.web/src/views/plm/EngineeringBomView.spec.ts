import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { reactive } from 'vue'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import type { BomCommand, BomSnapshot } from '@/api/plm/engineeringBom'
const api = vi.hoisted(() => ({ scope: vi.fn(), list: vi.fn(), read: vi.fn(), diff: vi.fn(), legacy: vi.fn(), save: vi.fn(), operation: vi.fn(), items: vi.fn(), whereUsed: vi.fn(), parents: vi.fn(), parent: vi.fn(), sites: vi.fn(), mappings: vi.fn(), routes: vi.fn(), units: vi.fn(), decide: vi.fn(), pinned: vi.fn(), approval: vi.fn(), authenticated: true, denied: [] as string[] }))
vi.mock('@/api/plm/engineeringBom', () => ({ bomApi: api }))
vi.mock('@/api/plm/engineeringRevisions', () => ({ revisionApi: { list: api.parents, read: api.parent } }))
vi.mock('@/api/plm/engineeringRouting', () => ({ routingApi: { list: api.routes } }))
vi.mock('@/api/plm/engineeringProducts', () => ({ engineeringApi: { siteChoices: api.sites, mappings: api.mappings } }))
vi.mock('@/api/erp/uomProfiles', () => ({ uomApi: { list: api.units } }))
vi.mock('@/stores/permission', () => ({ usePermissionStore: () => ({ loaded: true, has: (key: string) => !api.denied.includes(key), loadMyActions: vi.fn() }) }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => api.authenticated }))
import View from './EngineeringBomView.vue'
import BomProvidedMaterials from './BomProvidedMaterials.vue'
import type { UomVersion } from '@/api/erp/uomProfiles'
import { pendingBom } from '@/auth/engineeringBomRecovery'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
const guid = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`
const scope = { tenantId: guid(1), actorId: guid(2) }
const reference = (owner: string, n: number, version = '1') => ({ owner, id: guid(n), version, digest: 'a'.repeat(64) })
const product = reference('Main.Plm.EngineeringProduct.v1', 3), revision = reference('Main.Plm.EngineeringRevision.v1', 4)
const row: BomSnapshot = { tenantId: scope.tenantId, reference: reference('Main.Plm.EngineeringBom.v1', 5), etag: guid(6), isCurrent: true,
  body: { name: 'Private assembly', kind: 'EBOM', revisionOrigin: revision, productRef: product, siteRef: null, routingRef: null, occurrences: [{ occurrenceId: guid(7), parentOccurrenceId: null, path: 'left', semanticOrder: 10, name: 'Left plate', itemRef: null, quantity: '1', unitRef: null, quantityBasis: 'Per assembly', loss: null, lossBasis: '', applicability: 'UNKNOWN', reason: '', configurationCondition: '', substitutionRequirement: '', routingOccurrenceId: null, note: '' }] },
  action: 'CREATE', reason: 'Initial structure', parentVersion: null, actorId: scope.actorId, recordedAt: '2026-10-27T00:00:00Z', legacy: null, originalJson: '{"original":"exact"}', missing: ['UNIT_REQUIRED'], materialConfigurationQualified: false, state: 'DRAFT', readiness: 'DRAFT_ONLY' }
const parent = { tenantId: scope.tenantId, reference: revision, revisionCode: 'ENG0001', isCurrent: true, state: 'DRAFT', draft: { productRef: product, goal: 'Actual revision' } }
const key = (r: ReturnType<typeof reference>) => `${r.owner}:${r.id}:${r.version}:${r.digest}`
const ok = <T>(data: T) => ({ code: 0, data })
let view: VueWrapper | undefined, persisted: BomSnapshot
const button = (text: string) => view!.findAll('button').find(b => b.text() === text)!
const field = (name: string) => view!.get(`[aria-label="${name}"]`)
async function click(text: string) { await button(text).trigger('click'); await flushPromises() }
async function submit(label: string) { field(label).element.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); await flushPromises() }
async function render() { view = mount(View); await flushPromises() }
async function opened() { await render(); await click('打开 BOM'); await field('BOM修改原因').setValue('Explicit revision') }
beforeEach(() => {
  vi.resetAllMocks(); localStorage.clear(); localStorage.setItem(AUTH_EPOCH, 'first'); api.authenticated = true; api.denied = reactive<string[]>([]); persisted = structuredClone(row)
  api.scope.mockResolvedValue(ok(scope)); api.list.mockImplementation(async () => ok([structuredClone(persisted)])); api.read.mockImplementation(async () => ok(structuredClone(persisted)))
  for (const name of ['sites', 'mappings', 'routes', 'units', 'items', 'whereUsed'] as const) api[name].mockResolvedValue(ok([]))
  api.parents.mockResolvedValue(ok([parent]))
  api.save.mockImplementation(async (input: BomCommand) => { persisted = { ...persisted, reference: { ...persisted.reference, id: input.bomId, version: input.action === 'CREATE' ? '1' : '2' }, body: structuredClone(input.body) }; return ok({ operationId: input.operationId, kind: 'ENGINEERING_BOM', objectId: input.bomId, version: persisted.reference.version, digest: 'b'.repeat(64) }) })
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: (_key: string, _options: unknown, action: (lock: object) => unknown) => action({}) } })
})
afterEach(() => { view?.unmount(); view = undefined })
it('固定时显式确认配置，原回执须匹配工单与决定类型', async () => {
  persisted.materialConfigurationQualified = true
  const rule = reference('Main.Plm.ConfigurationRule.v1', 12)
  persisted.body.materialScope = { rule, mapping: reference('Main.Plm.EngineeringMapping.v1', 13), businessProduct: reference('Main.Erp.ProductIdentity.v1', 14),
    workOrderBaseCode: 'S1', customerCode: 'C1', validFrom: '2026-01-01T00:00:00Z', validTo: '2027-01-01T00:00:00Z',
    options: [{ name: '厚度', type: 'DECIMAL', decimal: '0.000000000000000001' }] }
  await opened()
  const section = view!.findAll('section').find(s => s.find('h2').text() === '生产材料引用')!
  const control = (caption: string) => section.findAll('label').find(l => l.text().includes(caption))!.get('input')
  await control('工单 UUID').setValue(guid(18))
  await control('材料决定依据').setValue('SIMULATED 工单采用')
  expect(button('固定工单材料引用').attributes('disabled')).toBeDefined()
  await control('已核对工单').setValue(true)
  api.decide.mockImplementation(async c => ok({ operationId: c.operationId, kind: 'BOM_MATERIAL_PIN', objectId: c.bom.id, version: '1', digest: row.reference.digest, workOrderId: guid(19) }))
  await click('固定工单材料引用')
  expect(api.decide.mock.calls[0]![0]).toMatchObject({ bom: row.reference, expectedEtag: row.etag, workOrderId: guid(18),
    options: persisted.body.materialScope.options })
  const pending = pendingBom(scope)!
  expect(pending).toMatchObject({ kind: 'BOM_MATERIAL_PIN', workOrderId: guid(18) })
  api.operation.mockResolvedValue(ok({ state: 'COMMITTED', operationId: pending.operationId, result: { operationId: pending.operationId,
    kind: 'BOM_MATERIAL_PIN', objectId: row.reference.id, version: '2', digest: row.reference.digest, workOrderId: guid(18) } }))
  await click('查询原操作')
  expect(pendingBom(scope)).toEqual(pending)
  api.operation.mockResolvedValue(ok({ state: 'COMMITTED', operationId: pending.operationId, result: { operationId: pending.operationId,
    kind: 'BOM_MATERIAL_PIN', objectId: row.reference.id, version: '1', digest: row.reference.digest, workOrderId: guid(18) } }))
  await click('查询原操作')
  expect(pendingBom(scope)).toBeNull()
})

function materialSnapshot(qualified = true) {
  const bom = structuredClone(row)
  bom.body.materialScope = { rule: reference('Main.Plm.ConfigurationRule.v1', 61), mapping: reference('Main.Plm.EngineeringMapping.v1', 62),
    businessProduct: reference('Main.Erp.ProductIdentity.v1', 63), workOrderBaseCode: 'B1', customerCode: 'C1',
    validFrom: '2020-01-01T00:00:00Z', validTo: '2099-01-01T00:00:00Z', options: [{ name: '颜色', type: 'STRING', text: '黑' }] }
  const unit = { ...reference('Main.Erp.UomProfile.v1', 64), owner: 'Main.Erp.UomProfile.v1' as const }
  bom.body.occurrences[0] = { ...bom.body.occurrences[0]!, unitRef: unit, applicability: 'APPLIES' }
  bom.materialConfigurationQualified = qualified
  return bom
}
function decisionInput(caption: string) {
  return view!.findAll('label').find(l => l.text().includes(caption))!.get('input')
}
const materialReads = [
  { query: 'mes-work-order:query', endpoint: 'pinned' },
  { query: 'erp-uom-profile:query', endpoint: 'pinned' },
  { query: 'erp-uom-profile:query', endpoint: 'approval' },
  { query: 'plm-configuration-rule:query', endpoint: 'pinned' },
  { query: 'plm-configuration-rule:query', endpoint: 'approval' },
] as const
it.each(materialReads.flatMap(pair => [false, true].map(inFlight => ({ ...pair, inFlight }))))(
  '保留 BOM 查询，撤销 $query 后清除 $endpoint，含在途请求=$inFlight', async ({ query, endpoint, inFlight }) => {
    persisted = materialSnapshot()
    const item = reference('Main.Erp.ProductIdentity.v1', 71), unit = persisted.body.occurrences[0]!.unitRef!
    const quantity = { item, from: unit, to: unit, quantity: '3', convertedQuantity: '30.000001', convertedLoss: '0.000001' }
    const evidence = { tenantId: scope.tenantId, bom: persisted.reference, actorId: guid(72), reason: 'SIMULATED 私有批准依据',
      occurrences: [{ occurrenceId: guid(73), required: quantity, effectiveMaterials: [quantity] }] }
    const order = guid(74)
    const response = ok(endpoint === 'approval' ? evidence : { tenantId: scope.tenantId, workOrderId: order,
      workOrderNo: 'SIMULATED-PRIVATE-WO', approval: evidence })
    api[endpoint].mockResolvedValue(response)
    await opened()
    if (endpoint === 'pinned') await decisionInput('工单 UUID').setValue(order)
    const caption = endpoint === 'pinned' ? '读取工单固定引用' : '查看该版材料批准'
    await click(caption)
    for (const marker of [evidence.reason, item.id, quantity.convertedQuantity]) expect(view!.text()).toContain(marker)
    if (endpoint === 'pinned') expect(view!.text()).toContain('SIMULATED-PRIVATE-WO')
    let finish: (() => void) | undefined
    if (inFlight) {
      api[endpoint].mockImplementationOnce(() => new Promise(resolve => { finish = () => resolve(response) }))
      await button(caption).trigger('click')
      expect(finish).toBeDefined()
    }
    const before = api[endpoint].mock.calls.length
    const allowed = structuredClone(row)
    allowed.reference.id = guid(75)
    api.list.mockResolvedValue(ok([persisted, allowed]))
    api.read.mockResolvedValue(ok(allowed))
    api.denied.push(query)
    window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
    await flushPromises()
    if (query !== 'mes-work-order:query') expect(view!.findAll('button').filter(b => b.text() === '打开 BOM')).toHaveLength(1)
    const openButtons = view!.findAll('button').filter(b => b.text() === '打开 BOM')
    await openButtons[openButtons.length - 1]!.trigger('click')
    await flushPromises()
    await decisionInput('工单 UUID').setValue(order)
    expect(button(caption).attributes('disabled')).toBeDefined()
    if (query === 'mes-work-order:query') expect(button('查看该版材料批准').attributes('disabled')).toBeUndefined()
    finish?.()
    await flushPromises()
    for (const marker of [evidence.reason, item.id, quantity.convertedQuantity, 'SIMULATED-PRIVATE-WO'])
      expect(view!.text()).not.toContain(marker)
    expect(view!.find('details summary').exists()).toBe(false)
    expect(api[endpoint]).toHaveBeenCalledTimes(before)
  })
it('对象授权版本变化且动作键相同时，丢弃旧工单响应', async () => {
  persisted = materialSnapshot()
  await opened()
  const order = guid(81)
  await decisionInput('工单 UUID').setValue(order)
  let finish!: (value: unknown) => void
  api.pinned.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  await button('读取工单固定引用').trigger('click')
  window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
  await flushPromises()
  await click('打开 BOM')
  finish(ok({ tenantId: scope.tenantId, workOrderId: order, workOrderNo: '失效工单',
    approval: { tenantId: scope.tenantId, bom: row.reference, occurrences: [], reason: '失效依据' } }))
  await flushPromises()
  expect(view!.text()).not.toContain('失效工单')
  expect(view!.text()).not.toContain('失效依据')
})
it.each([true, false])('采用服务端逐位置配置资格决定批准和固定入口：%s', async qualified => {
  persisted = materialSnapshot(qualified)
  if (!qualified) persisted.missing = ['APPLICABILITY_REVIEW_REQUIRED:' + guid(7)]
  await opened()
  await decisionInput('工单 UUID').setValue(guid(85))
  await decisionInput('材料决定依据').setValue('SIMULATED 资格核对')
  await decisionInput('已核对工单').setValue(true)
  for (const caption of ['批准该版完整材料和替代套件', '固定工单材料引用'])
    expect(button(caption).attributes('disabled') === undefined).toBe(qualified)
})

it('同一替代材料的不同版本按准确来源选择，套件保留精确数量和依据', async () => {
  const line = structuredClone(row.body.occurrences[0]!)
  const earlier = reference('Main.Erp.ProductIdentity.v1', 31), later = { ...earlier, version: '2', digest: 'b'.repeat(64) }
  const uom = { ...reference('Main.Erp.UomProfile.v1', 32), owner: 'Main.Erp.UomProfile.v1' as const }
  const unit = { reference: uom, profile: { code: 'G' } } as UomVersion
  view = mount(BomProvidedMaterials, { props: { line, items: [earlier, later].map(r => ({ reference: r, code: 'MAT', name: '替代材料' })), units: [unit] } })
  const selects = view.findAll('select'), inputs = view.findAll('input')
  await selects[0]!.setValue((selects[0]!.element as HTMLSelectElement).options[2]!.value)
  await selects[1]!.setValue((selects[1]!.element as HTMLSelectElement).options[1]!.value)
  await inputs[0]!.setValue('2.000000000000000001'); await inputs[1]!.setValue('0.000000000000000001')
  await inputs[2]!.setValue('净损耗'); await inputs[3]!.setValue('同规格接口安装验证')
  await click('加入替代套件')
  expect(line.provided).toEqual([{ item: later, unit: uom, quantity: '2.000000000000000001', loss: '0.000000000000000001',
    lossBasis: '净损耗', installationEvidence: '同规格接口安装验证' }])
})
it('从确认映射与工程修订原件采用范围，保持十进制选项原文', async () => {
  const rule = reference('Main.Plm.ConfigurationRule.v1', 12), map = reference('Main.Plm.EngineeringMapping.v1', 13)
  const business = reference('Main.Erp.ProductIdentity.v1', 14), site = reference('Main.Space.PhysicalSite.v1', 15)
  const options = [{ name: '厚度', type: 'DECIMAL', decimal: '1.00000000000000000001' }]
  api.mappings.mockResolvedValue(ok([{ reference: map, canAdoptIdentitySite: true, candidate: { engineeringRef: product, businessRef: business, siteRef: site, purpose: '受控映射' } }]))
  api.parent.mockResolvedValue(ok({ ...parent, draft: { ...parent.draft, configuration: { input: { applicability: 'APPLIES', ruleRef: rule, options }, optionCheck: { status: 'OPTIONS_VALIDATED', ruleRef: rule } } }, missing: [] }))
  await opened(); await click('查找确认映射'); await field('BOM导入映射').setValue(key(map))
  await click('采用已选经营映射和工程配置')
  const control = (caption: string) => view!.findAll('label').find(l => l.text().includes(caption))!.get('input')
  await control('工单基地代码').setValue('B1'); await control('适用客户代码').setValue('C1')
  await control('开始时间').setValue('2026-01-01T00:00:00+08:00'); await control('结束时间').setValue('2027-01-01T00:00:00+08:00')
  await field('位置配置选项 1').setValue('厚度')
  await submit('BOM名称')
  expect(api.save.mock.calls[0]![0].body.occurrences[0].requiredOptions).toEqual(options)
  expect(api.save.mock.calls[0]![0].body).toMatchObject({ siteRef: site, materialScope: { mapping: map, businessProduct: business, rule, options, customerCode: 'C1' } })
})
it('creates actual parent-bound structure with distinct repeated materials and an explicit hierarchy', async () => {
  const material = reference('Main.Erp.ProductIdentity.v1', 8); api.items.mockResolvedValue(ok([{ reference: material, code: 'PLATE', name: 'Plate' }]))
  await render(); await click('新建 BOM'); expect(view!.find('[aria-label="BOM名称"]').exists()).toBe(false)
  await submit('工程修订搜索'); await field('工程修订选择').setValue(key(revision)); await field('BOM名称').setValue('Assembly'); await field('BOM修改原因').setValue('Initial structure'); await submit('材料搜索')
  for (const i of [1, 2]) { await click('添加结构位置'); await field(`位置名称 ${i}`).setValue(`Plate ${i}`); await field(`位置路径 ${i}`).setValue(`side/${i}`); await field(`位置材料 ${i}`).setValue(key(material)) }
  const first = (field('父位置 2').element as HTMLSelectElement).options[1]!.value; await field('父位置 2').setValue(first); await submit('BOM名称')
  const sent = api.save.mock.calls[0]![0] as BomCommand; expect(sent.body.revisionOrigin).toEqual(revision); expect(sent.body.occurrences[0]!.itemRef).toEqual(material)
  expect(sent.body.occurrences[1]!.itemRef).toEqual(material); expect(sent.body.occurrences[1]!.parentOccurrenceId).toBe(sent.body.occurrences[0]!.occurrenceId); expect(pendingBom(scope)).toBeNull()
})
it('preserves exact quantity and loss strings with CAS and occurrence identity', async () => {
  await opened(); const exact = '999999999999999999.0000000000000012300'; await field('用量 1').setValue(exact); await field('损耗 1').setValue('0.0000000000001'); await submit('BOM名称')
  const sent = api.save.mock.calls[0]![0] as BomCommand; expect(sent).toMatchObject({ expectedVersion: '1', expectedEtag: row.etag }); expect(sent.body.occurrences[0]).toMatchObject({ occurrenceId: guid(7), quantity: exact, loss: '0.0000000000001' }); expect(view!.text()).toContain('尚未评审或冻结')
})
it('queries exact material usage without merging its separate occurrences', async () => {
  const r = reference('Main.Erp.ProductIdentity.v1', 8); api.items.mockResolvedValue(ok([{ reference: r, code: 'PLATE', name: 'Plate' }]))
  api.whereUsed.mockResolvedValue(ok(['left', 'right'].map((path, i) => ({ bomRef: row.reference, name: row.body.name, kind: 'EBOM', occurrenceId: guid(10 + i), path }))))
  await opened(); await submit('材料搜索'); await field('使用位置材料').setValue(key(r)); await click('查询使用位置'); expect(api.whereUsed).toHaveBeenCalledWith(r, 1); expect(view!.text()).toContain('left'); expect(view!.text()).toContain('right'); expect(api.save).not.toHaveBeenCalled()
})
it('imports only requested actual originals and does not invent item or unit references', async () => {
  const mapping = reference('Main.Plm.EngineeringMapping.v1', 9); api.mappings.mockResolvedValue(ok([{ reference: mapping, canAdoptIdentitySite: true, candidate: { engineeringRef: product, businessRef: reference('Business', 10), siteRef: null, purpose: 'Actual mapping' } }]))
  api.legacy.mockResolvedValue(ok({ mappingRef: mapping, productRef: reference('Business', 10), digest: 'd'.repeat(64), rows: [{ MaterialCd: 'ALIAS' }], suggestedOccurrences: [{ ...row.body.occurrences[0], legacyRowId: guid(7), quantity: '1234567890123.12345678' }] }))
  await opened(); await click('查找确认映射'); await field('BOM导入映射').setValue(key(mapping)); await click('预览现有材料'); expect(api.save).not.toHaveBeenCalled(); await click('采用预览位置'); await submit('BOM名称')
  const sent = api.save.mock.calls[0]![0]; expect(sent.legacyDigest).toBe('d'.repeat(64)); expect(sent.body.occurrences[0]).toMatchObject({ itemRef: null, unitRef: null, quantity: '1234567890123.12345678' }); expect(sent).not.toHaveProperty('rows')
})
it('keeps unknown originals and only clears matching committed recovery without resending', async () => {
  api.save.mockRejectedValue(new Error('response lost')); await opened(); await submit('BOM名称'); const original = pendingBom(scope)!
  expect(Object.keys(JSON.parse(localStorage.getItem(`cp6_engineering_bom_operation_v1:${scope.tenantId}:${scope.actorId}`)!)).sort()).toEqual(['objectId', 'operationId'])
  api.operation.mockResolvedValue(ok({ operationId: original.operationId, state: 'UNKNOWN' })); await click('查询原操作'); expect(pendingBom(scope)).not.toBeNull(); expect(api.save).toHaveBeenCalledTimes(1)
  api.operation.mockResolvedValue(ok({ operationId: original.operationId, state: 'COMMITTED', result: { operationId: original.operationId, kind: 'ENGINEERING_BOM', objectId: row.reference.id, version: '2', digest: 'e'.repeat(64) } })); await click('查询原操作'); expect(pendingBom(scope)).toBeNull(); expect(view!.find('[aria-label="BOM名称"]').exists()).toBe(false)
})
it('retains recovery for mismatched results and refuses writes without browser locks', async () => {
  api.save.mockImplementation(async (input: BomCommand) => ok({ operationId: input.operationId, kind: 'ENGINEERING_BOM', objectId: guid(99), version: '1', digest: 'a'.repeat(64) })); await opened(); await submit('BOM名称'); expect(pendingBom(scope)).not.toBeNull()
  localStorage.clear(); view!.unmount(); view = undefined; Object.defineProperty(navigator, 'locks', { configurable: true, value: undefined }); api.save.mockClear(); await opened(); await submit('BOM名称'); expect(api.save).not.toHaveBeenCalled()
})
it('history keeps unsaved input and current source denial clears private content', async () => {
  await opened(); await field('BOM名称').setValue('Unsaved draft'); api.read.mockResolvedValueOnce(ok({ ...row, body: { ...row.body, name: 'Old assembly' }, isCurrent: false })); await submit('BOM历史版本'); expect((field('BOM名称').element as HTMLInputElement).value).toBe('Unsaved draft')
  api.read.mockRejectedValueOnce({ response: { status: 403 } }); await submit('BOM历史版本'); expect(view!.text()).not.toContain('Private assembly'); expect(view!.find('[aria-label="BOM名称"]').exists()).toBe(false)
})
it('does not read without query rights or restore late sources after identity change', async () => {
  api.denied = ['plm-engineering-bom:query']; await render(); expect(api.scope).not.toHaveBeenCalled(); view!.unmount(); view = undefined; api.denied = []; await opened()
  let resolve!: (value: unknown) => void; api.items.mockImplementationOnce(() => new Promise(r => { resolve = r })); field('材料搜索').element.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); await flushPromises()
  api.authenticated = false; localStorage.setItem(AUTH_EPOCH, 'other'); window.dispatchEvent(new Event(AUTH_EVENT)); resolve(ok([{ secret: 'private material' }])); await flushPromises(); expect(view!.text()).not.toContain('Private assembly'); expect(view!.text()).not.toContain('private material')
})
