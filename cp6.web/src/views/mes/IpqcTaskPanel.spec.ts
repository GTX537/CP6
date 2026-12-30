import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, shallowMount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { nextTick } from 'vue'
import { AUTH_EPOCH, AUTH_EVENT } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import Entry from './QualityInspectionEntryView.vue'

const get = vi.hoisted(() => vi.fn())
vi.mock('@/api/http', () => ({ default: { get } }))
vi.mock('@/api/mes/mes', () => ({
  qualityInspectionApi: { getAllTemplateCodes: async () => ({ data: [] }) }, workOrderApi: {},
}))
vi.mock('element-plus', () => ({ ElMessage: {} }))
vi.mock('vue-router', () => ({ useRoute: () => ({ query: {} }) }))
vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))

const root = 'a1123456-789a-4bcd-a123-123456789abc'
const task = 'bf123456-789a-4bcd-a123-123456789abc'
const sourceId = 'cd123456-789a-4bcd-a123-123456789abc'
const outputId = 'dd123456-789a-4bcd-a123-123456789abc'
const planId = 'ea123456-789a-4bcd-a123-123456789abc'
const instance = 'fa123456-789a-4bcd-a123-123456789abc'
const issuer = 'Main.Mes.IpqcSource.v1'
const digest = 'a'.repeat(64)
function sample(kind = 'EXEC', revision = '3') {
  const head = { owner: issuer, id: sourceId, version: kind === 'EXEC' ? '7' : '1', digest }
  const key = { rootId: root, sourceId: kind === 'EXEC' ? sourceId : outputId, kind, revision: head.version }
  const source = { key, head, mapping: { ...head, id: 'ab123456-789a-4bcd-a123-123456789abc' } }
  const domain = { ...head, id: 'ab123456-789a-4bcd-a123-123456789abd', version: '1' }
  const memberSet = { ...head, id: 'ab123456-789a-4bcd-a123-123456789abe' }
  const unitRef = { id: 'ab123456-789a-4bcd-a123-123456789abf', version: '1' }
  const range = { from: '0', to: '1' }
  const memberId = 'ce123456-789a-4bcd-a123-123456789abc/6'
  const population = { populationQuantity: '1', unitKind: 'DISCRETE', domain, memberSet, lot: head,
    ranges: [range], members: [{ memberId, range, evidence: head }] }
  const policyRef = { owner: 'QA-POL', id: 'ce123456-789a-4bcd-a123-123456789abd', version: '5', digest }
  const planRef = { owner: 'QA-PLAN', id: planId, version: '12', digest }
  const requirementId = 'R-001'
  const plan = { schema: 'QAP-PLAN-INSTANCE-1', id: instance, taskOwner: 'QA-IPQC', planRef,
    policyRef, canonicalPolicyVersionRef: { ...policyRef }, resolutionRef: { ...policyRef, id: instance },
    createdAt: '2026-12-28T04:30:00+00:00', selectionSeed: null,
    instructions: [{ requirementId, ruleKind: 'FULL_COUNT', requiredSampleCount: '1' }],
    population: { schema: 'QAP-POPULATION-1', domainRef: domain, sourceContextRef: policyRef, unitRef,
      scopeRanges: [range], lotRef: head, memberSetRef: memberSet, complete: true,
      populationQuantity: '1', unitKind: 'DISCRETE' } }
  const resolution = { operationId: instance, source: structuredClone(source), planInstance: structuredClone(plan),
    originalDigest: digest, digest, context: { familyId: digest } }
  return { id: task, revision, state: kind === 'EXEC' ? 'MEASURING' : 'FROZEN', cycle: 1, familyId: digest,
    source, plan, resolution, population, requirements: [{ id: requirementId, characteristic: '外观' }],
    roster: [{ requirementId, kind: 'FULL_COUNT', members: population.members }],
    slots: [{ id: 'b'.repeat(64), requirementId, memberId, pointId: '1', episode: '1', range }], digest }
}

const query = 'mes-quality-inspection:query', bind = 'mes-quality-inspection:ipqc.bind'
const output = 'mes-production-result:output.read'
let permissions: ReturnType<typeof usePermissionStore>
let view: ReturnType<typeof shallowMount>
const result = () => view.find('.ipqc-task table')
const alert = () => view.get('.ipqc-task [role="alert"]').text()
const edit = (name: string, value: string) => view.get(`.ipqc-task input[name="${name}"]`).setValue(value)
async function open() {
  const panel = view.find<HTMLDetailsElement>('details.ipqc-task')
  expect(panel.exists(), '录入页应有独立的只读检验任务面板').toBe(true)
  panel.element.open = true
  await panel.trigger('toggle')
  await vi.dynamicImportSettled()
  await edit('rootId', root)
  await edit('taskId', task)
  await edit('revision', '3')
}
async function read() {
  await view.get('.ipqc-task form').trigger('submit')
  await flushPromises()
}
function pending() {
  let resolve!: (value: unknown) => void, reject!: (error: unknown) => void
  get.mockReturnValueOnce(new Promise((yes, no) => { resolve = yes; reject = no }))
  return { resolve, reject }
}
beforeEach(() => {
  get.mockReset()
  const pinia = createPinia()
  setActivePinia(pinia)
  permissions = usePermissionStore()
  permissions.applyCurrent([query, bind, output])
  view = shallowMount(Entry, { global: { plugins: [pinia], directives: { permission: {} },
    config: { warnHandler: () => {} }, stubs: { ElCard: true, IpqcTaskPanel: false } } })
})
afterEach(() => { view.unmount() })

describe('按版读取检验任务', () => {
  it('只按显式目标读取工序任务，UUID 按值匹配，保留复测位置和原坐标', async () => {
    await open()
    await edit('rootId', `{${root.toUpperCase()}}`)
    await edit('taskId', task.toUpperCase().replaceAll('-', ''))
    expect(get).not.toHaveBeenCalled()
    const body = sample()
    body.slots.push({ ...body.slots[0]!, id: 'c'.repeat(64), episode: '2' })
    body.source.key.rootId = root.toUpperCase()
    body.plan.planRef.id = planId.toUpperCase()
    get.mockResolvedValueOnce(body)
    await read()
    expect(get).toHaveBeenCalledExactlyOnceWith(`/mes/inspections/ipqc/${root}/tasks/${task}/revisions/3`,
      expect.objectContaining({ handleErrorLocally: true }))
    const text = view.get('.ipqc-task').text().toLowerCase()
    for (const part of ['工序检验', '测量中', '来源版本', '7', sourceId, instance, planId, '12', '离散',
      body.population.memberSet.id, 'R-001', body.slots[0]!.memberId, '[0, 1)', '复测']) expect(text).toContain(part.toLowerCase())
    expect(view.findAll('.ipqc-task tbody tr')).toHaveLength(2)
    expect(text).not.toContain('判定合格')
  })

  it('终检分别显示产出号与质量来源号，任务已冻结不推断检验合格', async () => {
    await open()
    get.mockResolvedValueOnce(sample('OUTPUT'))
    await read()
    for (const part of ['终检', '已冻结', outputId, sourceId]) expect(view.text()).toContain(part)
    expect(view.text()).not.toContain('工序检验')
    expect(view.text()).not.toContain('判定合格')
    permissions.actionKeys.delete(output)
    await nextTick()
    expect(view.text()).not.toContain(outputId)
  })

  it('拒绝空目标、无效 UUID、隐式与非规范版号，最大 Int64 逐字传递', async () => {
    await open()
    for (const name of ['rootId', 'taskId']) {
      for (const value of ['', '无效', '0'.repeat(32)]) { await edit(name, value); await read() }
      await edit(name, name === 'rootId' ? root : task)
    }
    for (const value of ['', '0', '-1', '01', '1.0', '1e1', ' 3', 'latest', '9223372036854775808']) {
      await edit('revision', value)
      await read()
    }
    expect(get).not.toHaveBeenCalled()
    const max = '9223372036854775807'
    await edit('revision', max)
    get.mockResolvedValueOnce(sample('EXEC', max))
    await read()
    expect(get.mock.calls[0]?.[0]).toMatch(/\/revisions\/9223372036854775807$/)
    expect(result().exists()).toBe(true)
  })

  it.each([
    ['任务不同', 'id', root], ['根不同', 'source.key.rootId', task], ['版不同', 'revision', '2'],
    ['来源类型', 'source.key.kind', 'GOOD'], ['来源版本', 'source.key.revision', ''],
    ['来源编号', 'source.key.sourceId', null], ['来源签发方', 'source.head.owner', 'QA-POL'],
    ['计划编号', 'plan.id', undefined], ['计划签发方', 'plan.planRef.owner', 'QA-POL'],
    ['计划摘要', 'plan.planRef.digest', 'b'.repeat(64)], ['计划版', 'plan.planRef.version', '6'],
    ['计划引用', 'plan.planRef.id', sourceId], ['策略版本', 'plan.canonicalPolicyVersionRef.version', '2'],
    ['状态空白', 'state', '  '], ['未知状态', 'state', 'PASS'], ['非有限周期', 'cycle', Infinity],
    ['总体空值', 'population.populationQuantity', null], ['总体不符', 'plan.population.populationQuantity', '9'],
    ['区间空白', 'population.ranges.0.from', ' '], ['成员集错签发方', 'population.memberSet.owner', 'QA'],
    ['槽位为空', 'slots', []], ['槽位空成员', 'slots.0.memberId', ''], ['槽位空要求', 'slots.0.requirementId', null],
    ['槽位缺轮次', 'slots.0.episode', undefined], ['槽位缺测点', 'slots.0.pointId', ''],
    ['槽位范围', 'slots.0.range.to', null], ['摘要缺失', 'digest', undefined],
  ])('%s 时整份不显示', async (_, path, value) => {
    await open()
    const body = structuredClone(sample())
    const keys = String(path).split('.')
    const last = keys.pop()!
    const parent = keys.reduce((o, k) => o[k], body as any)
    if (value === undefined) delete parent[last]
    else parent[last] = value
    get.mockResolvedValueOnce(body)
    await read()
    expect(result().exists()).toBe(false)
    expect(view.text()).not.toContain(sourceId)
    expect(alert()).toContain('核对')
  })

  it('两侧同缺、单侧继承字段、稀疏位置都不能匹配', async () => {
    await open()
    const both = sample(), inherited = sample(), sparse = sample()
    Reflect.deleteProperty(both.plan.planRef, 'id')
    Reflect.deleteProperty(both.resolution.planInstance.planRef, 'id')
    inherited.source.key = Object.create(inherited.source.key)
    sparse.slots.length = 2
    for (const body of [both, inherited, sparse]) {
      get.mockResolvedValueOnce(body)
      await read()
      expect(result().exists()).toBe(false)
      expect(alert()).toContain('核对')
    }
  })

  it('不存在的版本与撤权同提示，拒绝和断线均清旧值且允许重查', async () => {
    await open()
    const messages: string[] = []
    for (const status of [404, 403, 409, 503, 0]) {
      get.mockResolvedValueOnce(sample())
      await read()
      expect(result().exists()).toBe(true)
      get.mockRejectedValueOnce(status ? { response: { status, data: { message: '内部信息' } } } : new Error())
      await read()
      expect(view.text()).not.toContain(sourceId)
      expect(view.text()).not.toContain('内部信息')
      messages.push(alert())
    }
    expect(messages[0]).toBe(messages[1])
    expect(messages[2]).toContain('重试')
  })

  it.each(['rootId', 'taskId', 'revision'])('切换 %s 立即清空，切回同一目标也丢弃旧成功与失败', async name => {
    await open()
    get.mockResolvedValueOnce(sample())
    await read()
    expect(result().exists()).toBe(true)
    const original = { rootId: root, taskId: task, revision: '3' }[name]!
    const change = () => edit(name, name === 'revision' ? '4' : planId)
    await change()
    expect(view.text()).not.toContain(sourceId)
    await edit(name, original)
    for (const fail of [false, true]) {
      const late = pending()
      await read()
      await change()
      await edit(name, original)
      get.mockResolvedValueOnce(sample('OUTPUT'))
      await read()
      if (fail) late.reject({ response: { status: 404 } })
      else late.resolve(sample())
      await flushPromises()
      expect(view.text()).toContain(outputId)
      expect(view.find('.ipqc-task [role="alert"]').exists()).toBe(false)
    }
  })

  it.each(['更换身份', '跨页签换人', '撤销查询', '撤销绑定', '收起面板'])('%s 清屏并作废在途读取', async reason => {
    await open()
    const reset = async () => {
      if (reason.startsWith('撤销')) permissions.actionKeys.delete(reason === '撤销查询' ? query : bind)
      else if (reason === '收起面板') {
        const panel = view.get<HTMLDetailsElement>('details.ipqc-task')
        panel.element.open = false
        await panel.trigger('toggle')
      } else {
        localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
        window.dispatchEvent(new Event(reason === '更换身份' ? AUTH_EVENT : 'storage'))
      }
      await nextTick()
      expect(view.text()).not.toContain(sourceId)
      if (reason.startsWith('撤销')) {
        expect(view.find('.ipqc-task form').exists()).toBe(false)
        expect(alert()).toContain('无权查看')
        permissions.applyCurrent([query, bind, output])
        await nextTick()
      } else if (reason === '收起面板') {
        expect(view.find('.ipqc-task form').exists()).toBe(false)
        const panel = view.get<HTMLDetailsElement>('details.ipqc-task')
        panel.element.open = true
        await panel.trigger('toggle')
        await vi.dynamicImportSettled()
      }
      for (const field of ['rootId', 'taskId', 'revision'])
        expect(view.get<HTMLInputElement>(`[name="${field}"]`).element.value).toBe('')
      expect(result().exists()).toBe(false)
    }
    get.mockResolvedValueOnce(sample())
    await read()
    expect(result().exists()).toBe(true)
    await reset()
    await open()
    const late = pending()
    await read()
    await reset()
    late.resolve(sample())
    await flushPromises()
    expect(view.text()).not.toContain(sourceId)
  })

  it('身份戳先变、事件未到时不采用旧返回', async () => {
    await open()
    const late = pending()
    await read()
    localStorage.setItem(AUTH_EPOCH, crypto.randomUUID())
    late.resolve(sample())
    await flushPromises()
    expect(view.text()).not.toContain(sourceId)
    expect(view.get<HTMLInputElement>('[name="taskId"]').element.value).toBe('')
  })
})
