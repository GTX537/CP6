// @vitest-environment jsdom
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { reactive } from 'vue'
import ElementPlus from 'element-plus'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, newEpoch } from '@/auth/identity'
import PrView from './PrView.vue'

const api = vi.hoisted(() => ({ get: vi.fn(), list: vi.fn(), oldDetail: vi.fn() }))
vi.mock('@/api/http', () => ({ default: { get: api.get } }))
vi.mock('@/api/pur/pur', () => ({ prApi: { list: api.list, get: api.oldDetail } }))
vi.mock('@/api/sys/rolePerm', () => ({ rolePermApi: { myActions: vi.fn() } }))
vi.mock('vue-router', () => ({ useRoute: () => route, useRouter: () => ({ replace: vi.fn() }) }))
const route = reactive<{ query: { sourcePrId?: string; prNo?: string } }>({ query: {} })
const a = 'ab290000-0000-4000-8000-000000000001'
const b = 'ab290000-0000-4000-8000-000000000002'
const lineId = 'bc290000-0000-4000-8000-000000000001'
function sample(prId = a, revision = '1') {
  const line = { prLineId: lineId, lineNo: 1, itemKey: '轴承', quantity: '100.00000000', uomCode: 'EA',
    requiredDate: null, requiredDateConstraint: 'NONE', technicalResult: 'UNKNOWN', suggestedSupplierId: null,
    protected: '10.00000000', executed: '40.00000000', remaining: '50.00000000',
    sources: ['FREE', 'PROTECTED', 'EXECUTED'].map((state, i) => ({
      grantId: 'cd290000-0000-4000-8000-00000000000' + i, rootOwner: 'PLAN-PO', rootKey: 'R1',
      generation: '1', sourceId: '计划分配甲', sourceLineId: '明细' + i, state,
      quantity: ['50.00000000','10.00000000','40.00000000'][i],
    })),
    estimateAmount: '1.2500', currencyCode: 'CNY', priceUom: 'EA',
    estimateReason: null, blockers: ['TECHNICAL_BASIS_MISSING', 'SUPPLY_BASIS_MISSING'] }
  return { prId, prNo: prId === a ? 'PR3-20261201-0001' : 'PR3-20261201-0002', businessRevision: revision,
    documentState: 'DRAFT', approval: revision === '1' ? 'NOT_SUBMITTED' : 'STALE', sourceKind: 'PLAN',
    legalEntityKey: '法人甲', siteKey: '基地甲', requestDate: '2026-12-01', canSubmit: false,
    blockers: revision === '1' ? ['APPROVAL_SOURCE_MISSING'] : ['APPROVAL_SOURCE_MISSING','REVISION_CHANGED'],
    lines: [line], asOf: '2026-12-01T10:00:00.000Z' }
}
function open() {
  const pinia = createPinia()
  setActivePinia(pinia)
  const perm = usePermissionStore()
  perm.applyCurrent(['pur-pr:query'])
  const page = mount(PrView, { global: {
    plugins: [pinia, ElementPlus, createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })],
    directives: { permission: {} }, stubs: { PrSourceForm: true, ApprovalPanel: true },
  } })
  return { page, perm }
}
enableAutoUnmount(afterEach)
beforeEach(() => {
  vi.resetAllMocks()
  route.query = { sourcePrId: a.toUpperCase() }
  api.list.mockResolvedValue({ data: [] })
  api.get.mockResolvedValue(sample())
})

describe('登记采购申请只读核对', () => {
  it('丁二 取消中的单据不提示已批准可用，续期不卸载当前申请', async () => {
    api.get.mockResolvedValue({...sample(),approval:'APPLIED',documentState:'CANCEL_PENDING'})
    const {page}=open()
    await flushPromises()
    expect(page.text()).toContain('撤销中')
    expect(page.text()).not.toContain('当前版本已批准')
    const n=api.get.mock.calls.length
    window.dispatchEvent(new Event(AUTH_EVENT))
    await flushPromises()
    expect(api.get.mock.calls).toHaveLength(n)
  })
  it('丁一 旧转单权限不能选价，批准后须同时具备准备和商业读取权限', async () => {
    // 每次重装权限会先清空旧读数再重读，三次都核同一份批准稿。
    api.get.mockResolvedValue({ ...sample(), documentState:'APPROVED', approval:'APPLIED', rowVersion:'AAAAAAAAAAI=' })
    const { page, perm } = open()
    await flushPromises()
    const actions=['pur-pr:query','pur-pr:history.read','pur-pr:source.read','pur-pr:approval.read',
      'pur-pr:convert','pur-po:query','pur-po:source.read','pur-po:commercial.read']
    perm.applyCurrent(actions)
    await flushPromises()
    expect(page.find('[data-test="commercial-search"]').exists()).toBe(false)
    perm.applyCurrent([...actions,'pur-pr:convert.prepare','pur-pr:commercial.read'])
    await flushPromises()
    expect(api.get.mock.calls.filter(([url])=>url.endsWith(a)).length).toBeGreaterThan(1)
    expect(page.text()).toContain('当前版本已批准')
    expect(page.find('[data-test="commercial-search"]').exists()).toBe(true)
    perm.applyCurrent([...actions,'pur-pr:convert.prepare'])
    await flushPromises()
    expect(page.find('[data-test="commercial-search"]').exists()).toBe(false)
  })
  it('乙二 只有审批读权才能展开审批双轴，先读当前申请上下文', async () => {
    const { page, perm } = open()
    await flushPromises()
    expect(page.find('[data-test="pr-approval"]').exists()).toBe(false)
    perm.applyCurrent(['pur-pr:query','pur-pr:approval.read'])
    await flushPromises()
    api.get.mockClear()
    await page.get('[data-test="pr-approval"]').trigger('click')
    await flushPromises()
    expect(api.get.mock.calls[0]?.[0]).toBe('/pur/pr/v1/requests/' + a + '/approval-context')
    expect(page.text()).toContain('无法核实')
  })
  it('乙一返工 展示授权、审批人与估价的具体原因和下一步', async () => {
    const report = sample()
    report.blockers = ['TECHNICAL_BASIS_UNRESOLVED','NOT_AUTHORIZED','REQUESTER_ID_UNRESOLVED',
      'SOURCE_POLICY_MISMATCH','ESTIMATE_STALE','INDEPENDENT_APPROVER_REQUIRED','APPROVAL_AUTHORITY_EXPIRED',
      'SUPPLY_BASIS_REQUIRED','SUPPLY_POLICY_UNKNOWN','SHARE_NOT_MOVABLE','SUPPLIER_STALE']
    api.get.mockResolvedValueOnce(report)
    const { page } = open()
    await flushPromises()
    const panel = page.get('[aria-label="申请修订与份额"]')
    expect(panel.text()).not.toContain('依据未知，请核实原件')
    for (const text of ['技术依据','权限','系统用户编号','当前政策','估价已失效','独立审批人','建议供应商'])
      expect(panel.text()).toContain(text)
  })

  it('人工来源核实受限时提示由有权限的人核对，不误报登记失效', async () => {
    const report = sample()
    report.sourceKind = 'MANUAL'
    report.lines[0]!.blockers = ['SOURCE_VERIFICATION_RESTRICTED']
    api.get.mockResolvedValueOnce(report)
    const { page } = open()
    await flushPromises()
    const panel = page.get('[aria-label="申请修订与份额"]')
    expect(panel.text()).toContain('以你当前的权限无法核实来源，请由申请人或有权限的人核对')
    expect(panel.text()).not.toContain('来源未登记或登记已失效')
    expect(panel.text()).toContain('尚不能送审')
    expect(panel.findAll('button').some(button => button.text() === '送审')).toBe(false)
  })

  it('按 UUID 值打开本版，显示各桶、来源、估价和逐行阻断，不触发旧申请动作', async () => {
    const { page } = open()
    await flushPromises()
    expect(api.get).toHaveBeenCalledWith('/pur/pr/v1/requests/' + a, expect.objectContaining({
      params: expect.objectContaining({ view: 'readiness' }),
    }))
    expect(api.oldDetail).not.toHaveBeenCalled()
    const panel = page.get('[aria-label="申请修订与份额"]')
    for (const text of ['第 1 版', '轴承','计划分配甲','已占用','10.00000000','已转单','40.00000000','剩余','50.00000000',
      '估价不是成交价','CNY','1.2500','尚不能送审','缺少技术依据','缺少供应依据','审批来源尚未接入'])
      expect(panel.text()).toContain(text)
    expect(panel.findAll('button').some(button => button.text() === '送审')).toBe(false)
  })

  it('刷新先撤下旧读数，新版未知份额不补零，按币种分列', async () => {
    const { page } = open()
    await flushPromises()
    let finish!: (value: unknown) => void
    api.get.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    await page.get('[data-test="refresh-readiness"]').trigger('click')
    expect(page.text()).not.toContain('50.00000000')
    expect(api.get.mock.lastCall?.[1].params.expectedRevision).toBe('1')
    const next = sample(a, '2')
    const line = next.lines[0]!
    finish({ ...next,
      lines: [{ ...line, sources: [], protected: null, executed: null, remaining: null, blockers: ['SHARE_INCONSISTENT'] },
        { ...line, lineNo: 2, prLineId: b, sources: [], protected: null, executed: null, remaining: null,
          quantity: '6.00000000', currencyCode: 'USD', estimateAmount: '7.5000', blockers: ['SHARE_UNKNOWN'] }] })
    await flushPromises()
    const text = page.get('[aria-label="申请修订与份额"]').text()
    for (const item of ['第 2 版','修订已变更','未知','份额记录不一致','CNY','USD','7.5000']) expect(text).toContain(item)
    expect(text).not.toContain('50.00000000')
  })

  it.each(['成功','拒绝'])('切换申请丢弃迟到的%s结果，撤权后清空', async outcome => {
    let finish!: () => void
    api.get.mockImplementationOnce(() => new Promise((resolve, reject) => {
      finish = () => outcome === '成功' ? resolve(sample()) : reject({ response: { status: 404 } })
    })).mockResolvedValueOnce(sample(b))
    const { page, perm } = open()
    await flushPromises()
    route.query.sourcePrId = b
    await flushPromises()
    finish()
    await flushPromises()
    expect(page.text()).toContain('PR3-20261201-0002')
    expect(page.text()).not.toContain('PR3-20261201-0001')
    perm.applyCurrent([])
    await flushPromises()
    expect(page.text()).not.toContain('轴承')
  })

  it('权限重取失败、身份切换和错单均不能保留上一份结果，仍可重查', async () => {
    const { page } = open()
    await flushPromises()
    expect(page.text()).toContain('轴承')
    api.get.mockRejectedValueOnce({ response: { status: 404 } })
    window.dispatchEvent(new Event('cp6-workspace-authority-changed'))
    await flushPromises()
    expect(page.text()).not.toContain('轴承')
    expect(page.text()).toContain('当前范围内未找到申请')
    api.get.mockResolvedValueOnce(sample(b))
    await page.get('[data-test="refresh-readiness"]').trigger('click')
    await flushPromises()
    expect(page.text()).not.toContain('轴承')
    api.get.mockResolvedValueOnce(sample())
    await page.get('[data-test="refresh-readiness"]').trigger('click')
    await flushPromises()
    expect(page.text()).toContain('轴承')
    api.get.mockImplementationOnce(() => new Promise(() => {}))
    newEpoch()
    await flushPromises()
    expect(page.text()).not.toContain('轴承')
  })

  it('未登记的旧链接只读取旧详情', async () => {
    route.query = { prNo: 'PR-OLD' }
    api.oldDetail.mockResolvedValue({ data: { prNo: 'PR-OLD', lines: [], status: 0 } })
    const { page } = open()
    await flushPromises()
    expect(api.oldDetail).toHaveBeenCalledWith('PR-OLD')
    expect(api.get).not.toHaveBeenCalled()
    expect(page.find('[aria-label="申请修订与份额"]').exists()).toBe(false)
  })

  it('估价按币种和计价单位分列，缺失依据不替换成零或总价，来源可展开', async () => {
    const draft = sample()
    const line = draft.lines[0]!
    api.get.mockResolvedValueOnce({ ...draft, lines: [line,
      { ...line, prLineId: b, lineNo: 2, priceUom: 'BOX', estimateReason: 'ESTIMATE_UOM_MISMATCH', sources: [],
        protected: null, executed: null, remaining: null, blockers: ['SHARE_INCONSISTENT'] },
      { ...line, prLineId: a, lineNo: 3, estimateAmount: null, priceUom: null, currencyCode: null,
        estimateReason: 'PLAN_ESTIMATE_NOT_PROVIDED', sources: [], protected: null, executed: null, remaining: null,
        blockers: ['SHARE_INCONSISTENT'] }] })
    const { page } = open()
    await flushPromises()
    const panel = page.get('[aria-label="申请修订与份额"]')
    expect(panel.findAll('.estimates section > strong').map(s => s.text())).toEqual(['CNY / EA', 'CNY / BOX', '无可用估价'])
    expect(panel.text()).toContain('计划未提供估价')
    expect(panel.text()).not.toContain('125.00')
    await panel.get('summary').trigger('click')
    expect(panel.get('details').text()).toContain('计划分配甲')
    route.query = {}
    await flushPromises()
    expect(page.text()).not.toContain('轴承')
  })
})
it('乙一按申请入口提供只读送审校验，不走旧审批', async () => {
  const { page } = open()
  await flushPromises()
  const panel = page.get('[aria-label="申请修订与份额"]')
  expect(panel.text()).toContain('校验送审条件')
  expect(api.oldDetail).not.toHaveBeenCalled()
})
