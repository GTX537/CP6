// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createHash, randomUUID } from 'node:crypto'
import { createI18n } from 'vue-i18n'
import { normalizeEstimateTag } from './estimateCalculationRecovery'
import EstimateCalculationPanel from './EstimateCalculationPanel.vue'
import { matchesVersionReceipt, type VersionIntent } from './estimateVersionRecovery'
const mocks = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), stamp: '身份甲' }))
vi.mock('@/api/http', () => ({ default: { get: mocks.get, post: mocks.post } }))
vi.mock('@/auth/browserAuthentication', () => ({ authenticationCanRead: () => true }))
vi.mock('@/auth/identity', () => ({ AUTH_EVENT: 'cp6-auth-changed', identityStamp: () => mocks.stamp }))

const estimateId = 'abcdefab-0000-4000-8000-000000000001'
const runId = 'abcdefab-0000-4000-8000-000000000002'
const planId = 'abcdefab-0000-4000-8000-000000000003'
const digest = 'a'.repeat(64)
const reference = { runId, runNo: 1, inputDigest: digest, resultDigest: digest }
const version = { estimateId, versionNo: 1, digest }
const head = { estimateId, draftRevision: 2, etag: `"EST-DRAFT:${estimateId}:2"`, inputDigest: digest,
  model: { schemaVersion: 'EST-GENERAL/2', formulaVersion: 'EST-CALC-2', formulaDigest: digest,
    profile: 'GENERAL_MATERIAL', profileRevision: '1' }, incompleteReasons: [], engineeringReadiness: 'UNKNOWN',
  calculationReadiness: 'READY_TO_CHECK', quoteReadiness: 'OWNER_REQUIRED' }
const run = { estimateId, draftRevision: 2, formulaDigest: digest, reference,
  result: { currency: 'CNY', outputUnit: 'EA', basisQuality: 'OWNER_SOURCED', costScope: 'AS_DECLARED',
    quoteReadiness: 'OWNER_REQUIRED', engineeringReadiness: 'UNKNOWN', exclusions: [], assumptions: [],
    tiers: [{ slot: 1, quantity: '1', totalCost: '1', unitCost: '1', proposedPrice: null, proposedAmount: null,
      area: null, markupPercent: null, grossMarginPercent: null, lines: [{ lineId: runId, label: '服务',
        usageOrigin: 'MANUAL_INPUT', usageQuantity: '1', measureUnit: 'EA', rateAmount: '1', cost: '1' }] }] } }
const preview = { estimateId, draftRevision: 2, run: reference, model: head.model, canApply: true,
  requiredAssumptionAcknowledgements: [], issues: [], plan: { planId, digest, expiresAt: '2030-01-01T00:00:00.000Z' },
  disclosure: { declaredMaterialIdentityIds: [], excludedMaterialIds: [], manualUsageLineIds: [runId], unresolvedFields: [], digest } }
function panel() {
  return mount(EstimateCalculationPanel, { props: { head, canEdit: true },
    global: { plugins: [createI18n({ legacy: false, locale: 'zh-CN', missingWarn: false, fallbackWarn: false })],
      stubs: { ElButton: { template: '<button type="button"><slot /></button>' } } } })
}
async function calculate() {
  mocks.post.mockImplementationOnce((_url, _input, config) => ({ code: 0, data: run, receipt: {
    commandKey: config.headers['Idempotency-Key'], estimateId, draftRevision: 2, etag: head.etag, reference,
    formulaDigest: digest, state: 'COMMITTED' } }))
  const vm = panel()
  await vm.get('input').setValue('重算')
  await vm.get('form').trigger('submit')
  await flushPromises()
  expect(vm.text()).toContain('仅测算成本')
  await vm.get('[data-test="purpose"]').setValue('供产品参考')
  return vm
}
describe('版本封存与原键恢复', () => {
  it('接受真实 Main eTag，拒绝冲突与空标签', () => {
    const { etag, ...body } = head
    expect(normalizeEstimateTag({ ...body, eTag: etag })).toEqual(head)
    expect(normalizeEstimateTag({ ...head, eTag: '错误标签' })).toBeUndefined()
    expect(normalizeEstimateTag({ ...body, eTag: '' })).toBeUndefined()
  })
  it('两侧同缺、单侧缺、无穷数、空摘要、跨根回执均无效', () => {
    const intent: VersionIntent = { identityStamp: '身份甲', commandKey: planId, estimateId, etag: head.etag,
      operation: 'SEAL', run: reference, body: { expectedDraftRevision: 2, plan: preview.plan,
        acknowledgedAssumptions: [], acknowledgedDisclosureDigest: digest, reason: '明示用途' } }
    const receipt = { commandKey: planId.toUpperCase(), estimateId, operation: 'SEAL', outcome: 'APPLIED',
      draftRevision: 2, run: reference, version, receiptHash: digest, planDigest: digest, disclosureDigest: digest,
      control: { version, state: 'AVAILABLE', controlRevision: 1, etag: `"EST-CONTROL:${estimateId}:1:1"` } }
    expect(matchesVersionReceipt(receipt,intent)).toBe(true)
    const { resultDigest: _removed, ...bad } = reference
    const wrong = { ...intent, run: bad } as VersionIntent
    expect(matchesVersionReceipt(receipt,wrong)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, run: bad },intent)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, run: bad },wrong)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, version: { ...version, versionNo: Infinity } },intent)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, receiptHash: '' },intent)).toBe(false)
    expect(matchesVersionReceipt({ ...receipt, estimateId: runId },intent)).toBe(false)
  })
  beforeEach(() => {
    sessionStorage.clear(); mocks.stamp = '身份甲'; mocks.post.mockReset(); mocks.get.mockReset()
    vi.stubGlobal('crypto', { randomUUID, subtle: { digest: async (name: string, bytes: Uint8Array) =>
      createHash(name).update(bytes).digest() } })
  })
  afterEach(() => { vi.unstubAllGlobals() })
  const slot = `cp6.estimate.version:${estimateId}`
  const saved = () => JSON.parse(sessionStorage.getItem(slot) ?? 'null')
  const failure = (status: number, message: string) => ({ isAxiosError: true, response: { status, data: { message } } })
  const query = async (vm: ReturnType<typeof panel>) => {
    await vm.get('[data-test="query"]').trigger('click')
    await flushPromises()
  }
  // 按服务端的字段顺序构造独立测试向量，不能用本地 JSON 正文摘要代替。
  function proof(i: VersionIntent) {
    const hash = (domain: string, value: unknown) => createHash('sha256')
      .update(domain + '\n' + JSON.stringify(value)).digest('hex')
    const b = i.body
    const body = 'plan' in b ? { acknowledgedAssumptions: b.acknowledgedAssumptions,
      acknowledgedDisclosureDigest: b.acknowledgedDisclosureDigest, expectedDraftRevision: b.expectedDraftRevision,
      plan: { digest: b.plan.digest, expiresAt: b.plan.expiresAt, planId: b.plan.planId }, reason: b.reason } :
      { action: b.action, expectedControlRevision: b.expectedControlRevision, reason: b.reason,
        version: { digest: b.version.digest, estimateId, versionNo: b.version.versionNo } }
    return hash('EST-VERSION-RECOVERY-2', { commandKey: i.commandKey, etag: i.etag,
      hash: hash('EST-VERSION-COMMAND-2',body), id: estimateId, number: 'version' in b ? b.version.versionNo : null,
      operation: i.operation })
  }
  function original(i: VersionIntent) {
    const seal = i.operation === 'SEAL'
    return { code: 0, versionIntentDigest: proof(i), data: { commandKey: i.commandKey, estimateId, operation: i.operation, outcome: 'APPLIED',
      draftRevision: 2, run: reference, version, receiptHash: digest, planDigest: digest, disclosureDigest: digest,
      control: { version, state: seal ? 'AVAILABLE' : 'WITHDRAWN', controlRevision: seal ? 1 : 2,
        eTag: `"EST-CONTROL:${estimateId}:1:${seal ? 1 : 2}"` } } }
  }
  async function startWrite(operation: 'SEAL' | 'WITHDRAW', send: () => Promise<unknown>) {
    const vm = operation === 'SEAL' ? await calculate() : panel()
    const button = (text: string) => vm.findAll('.versions button').find(b => b.text() === text)!
    if (operation === 'SEAL') {
      mocks.post.mockResolvedValueOnce({ code: 0, data: preview })
      await button('封存预览').trigger('click'); await flushPromises()
      await vm.get('[data-test="ack"]').setValue(true)
      await vm.get('[data-test="reason"]').setValue('保存依据')
    } else {
      mocks.post.mockResolvedValueOnce({ code: 0, data: { items: [{ reference: version, state: 'AVAILABLE',
        purposeNote: '原依据', controlRevision: 1, etag: `"EST-CONTROL:${estimateId}:1:1"` }] } })
      await button('查看历史版本').trigger('click'); await flushPromises()
      await button('撤回版本').trigger('click'); await vm.get('.versions input').setValue('停止使用')
    }
    mocks.post.mockImplementationOnce(send)
    await button(operation === 'SEAL' ? '确认封存' : '确认撤回').trigger('click'); await flushPromises()
    return vm
  }
  for (const operation of ['SEAL','WITHDRAW'] as const) {
    const success = operation === 'SEAL' ? 'V1 · 已封存' : 'V1 · 已撤回'
    it(`${operation} 旧原件先返回 200，不能抢在异体 409 前显示成功或清槽`, async () => {
      let reject!: (error: unknown) => void
      const vm = await startWrite(operation, () => new Promise((_,r) => { reject = r }))
      const i = saved(), count = mocks.post.mock.calls.length
      vm.unmount()
      const next = panel()
      mocks.get.mockResolvedValueOnce(original({ ...i, body: { ...i.body, reason: '原先的理由' } }))
      await query(next)
      expect.soft(next.text()).not.toContain(success)
      expect.soft(saved()).toEqual(i)
      reject(failure(409,'KEY_REUSED_WITH_DIFFERENT_INTENT')); await flushPromises()
      expect(next.text()).not.toContain(success)
      expect(saved()).toEqual({ ...i, phase: 'REJECTED' })
      expect(next.find('[data-test="restart"]').exists()).toBe(true)
      expect(next.find('[data-test="query"]').exists()).toBe(false)
      expect(next.find('[data-test="retry"]').exists()).toBe(false)
      expect(mocks.get).toHaveBeenCalledTimes(1)
      expect(mocks.post).toHaveBeenCalledTimes(count)
      next.unmount()
    })
    it(`${operation} 只剩 UNKNOWN 时，完整指纹仅理由不同也必须明确拒绝`, async () => {
      const vm = await startWrite(operation, async () => { throw new Error('断连') })
      const i = saved(), count = mocks.post.mock.calls.length
      vm.unmount()
      const next = panel()
      mocks.get.mockResolvedValueOnce(original({ ...i, body: { ...i.body, reason: '仅此字段不同' } }))
      await query(next)
      expect(next.text()).not.toContain(success)
      expect(next.text()).toContain('原命令键已用于其他请求')
      expect(saved()).toEqual({ ...i, phase: 'REJECTED' })
      next.unmount()
      const end = panel()
      expect(end.find('[data-test="query"]').exists()).toBe(false)
      expect(end.find('[data-test="restart"]').exists()).toBe(true)
      await end.get('[data-test="restart"]').trigger('click')
      expect(saved()).toBeNull()
      expect(mocks.get).toHaveBeenCalledTimes(1)
      expect(mocks.post).toHaveBeenCalledTimes(count)
      end.unmount()
    })
    it(`${operation} 查回缺少指纹、错键均保持未知，真实同键同体才显示成功`, async () => {
      const vm = await startWrite(operation, async () => { throw new Error('断连') })
      const i = saved(), ok = original(i)
      for (const bad of [undefined,null,'','不合法']) {
        mocks.get.mockResolvedValueOnce({ ...ok, versionIntentDigest: bad }); await query(vm)
        expect(vm.text()).not.toContain(success)
        expect(saved()).toEqual(i)
      }
      mocks.get.mockResolvedValueOnce(original({ ...i, commandKey: runId })); await query(vm)
      expect(saved()).toEqual(i)
      mocks.get.mockResolvedValueOnce(ok); await query(vm)
      expect(vm.text()).toContain(success)
      expect(saved()).toBeNull()
      vm.unmount()
    })
    it(`${operation} 连续重挂时相同指纹也不能提前确认，暂拒后只准原键原体`, async () => {
      let reject!: (e: unknown) => void
      const vm = await startWrite(operation, () => new Promise((_,r) => { reject = r }))
      const i = saved(), first = mocks.post.mock.calls.at(-1)
      vm.unmount()
      const second = panel()
      second.unmount()
      const next = panel()
      mocks.get.mockResolvedValueOnce(original(i))
      await query(next)
      expect(next.text()).not.toContain(success)
      expect(saved()).toEqual(i)
      expect(next.find('[data-test="retry"]').exists()).toBe(false)
      reject(failure(409,'LOCK_BUSY')); await flushPromises()
      expect(saved()).toEqual({ ...i, phase: 'RETRYABLE' })
      mocks.post.mockRejectedValueOnce(failure(503,'TECHNICAL_RETRY'))
      await next.get('[data-test="retry"]').trigger('click'); await flushPromises()
      expect(mocks.post.mock.calls.at(-1)).toEqual(first)
      expect(saved().phase).toBe('ROLLED_BACK')
      next.unmount()
    })
    it(`${operation} 保存的理由被改变后，即使查回指纹吻合修改后的正文也不能采用`, async () => {
      const vm = await startWrite(operation, async () => { throw new Error('断连') })
      const i = saved()
      vm.unmount()
      const changed = { ...i, body: { ...i.body, reason: '改后的理由' } }
      sessionStorage.setItem(slot,JSON.stringify(changed))
      const next = panel()
      mocks.get.mockResolvedValueOnce(original(changed))
      await query(next)
      expect(next.text()).not.toContain(success)
      expect(saved()).toEqual(changed)
      expect(next.find('[data-test="retry"]').exists()).toBe(false)
      next.unmount()
    })
    it(`${operation} 在途重挂只查 A19，404 未见仍未知，迟到成功与原回执仅收敛一次`, async () => {
      let resolve!: (value: unknown) => void
      const pending = new Promise(r => { resolve = r })
      const vm = await startWrite(operation, () => pending)
      const i = saved(), count = mocks.post.mock.calls.length
      vm.unmount()
      const second = panel()
      expect(second.find('[data-test="retry"]').exists()).toBe(false)
      expect(second.find('[data-test="revise"]').exists()).toBe(false)
      mocks.get.mockRejectedValueOnce(failure(404,'NOT_FOUND'))
      await query(second)
      expect(mocks.get.mock.calls[0]![0]).toBe('/main/v2/estimates/commands/' + i.commandKey)
      expect(saved()).toEqual(i)
      expect(second.text()).not.toContain('按原命令重试')
      mocks.get.mockResolvedValueOnce(original(i))
      resolve(original(i)); await flushPromises()
      expect(second.text()).toContain(operation === 'SEAL' ? 'V1 · 已封存' : 'V1 · 已撤回')
      expect(saved()).toBeNull()
      expect(mocks.post).toHaveBeenCalledTimes(count)
      second.unmount()
    })
    it(`${operation} 发送前同步保存 UNKNOWN，显式无效果证明才允许原键原体重试`, async () => {
      let before, retryBefore
      const vm = await startWrite(operation, async () => { before = saved(); throw failure(503,'COMMIT_UNKNOWN') })
      const first = mocks.post.mock.calls.at(-1)!, i = saved()
      expect(before).toMatchObject({ phase: 'UNKNOWN', identityStamp: '身份甲', operation, body: first[1],
        commandKey: first[2].headers['Idempotency-Key'], etag: first[2].headers['If-Match'],
        bodyDigest: createHash('sha256').update(JSON.stringify(first[1])).digest('hex'), sentAt: expect.any(Number) })
      expect(i.sentAt).toBeGreaterThan(0)
      const proof = { commandKey: i.commandKey, estimateId, operation, bodyDigest: i.bodyDigest, etag: i.etag,
        state: 'ROLLED_BACK', noEffectProven: true }
      for (const bad of [{ noEffectProven: false },{ state: 'IN_FLIGHT' },{ bodyDigest: 'b'.repeat(64) },
        { commandKey: runId },{ etag: '' },{ operation: null },{ estimateId: undefined }]) {
        mocks.get.mockResolvedValueOnce({ code: 0, data: { ...proof, ...bad } }); await query(vm)
        expect(vm.text()).not.toContain('按原命令重试')
      }
      mocks.get.mockResolvedValueOnce({ code: 0, data: proof }); await query(vm)
      vm.unmount()
      const second = panel()
      mocks.post.mockImplementationOnce(async () => { retryBefore = saved(); return original(i) })
      await second.get('[data-test="retry"]').trigger('click'); await flushPromises()
      expect(retryBefore).toMatchObject({ phase: 'UNKNOWN', commandKey: i.commandKey, bodyDigest: i.bodyDigest })
      expect(mocks.post.mock.calls.at(-1)).toEqual(first)
      expect(saved()).toBeNull()
      second.unmount()
    })
  }
  for (const source of ['POST','A19'] as const) {
    it(`${source} 活动面板归档拒绝时仅第二次 setItem 失败仍显示终态，不能覆盖换键后的记录`, async () => {
      const write = Storage.prototype.setItem
      let writes = 0
      const spy = vi.spyOn(Storage.prototype,'setItem').mockImplementation(function(this: Storage,k,v) {
        if (k === slot && ++writes === 2) throw new Error('存储空间不足')
        write.call(this,k,v)
      })
      try {
        const vm = await startWrite('SEAL',async () => {
          if (source === 'POST') throw failure(409,'KEY_REUSED_WITH_DIFFERENT_INTENT')
          throw new Error('断连')
        })
        const i = saved()
        if (source === 'A19') {
          mocks.get.mockResolvedValueOnce(original({ ...i, body: { ...i.body, reason: '原始理由' } }))
          await query(vm)
        }
        expect(writes).toBe(2)
        expect(vm.text()).toContain('本次操作已拒绝')
        expect(vm.text()).toContain('拒绝结果尚未保存')
        expect(vm.find('[data-test="query"]').exists()).toBe(false)
        expect(vm.find('[data-test="retry"]').exists()).toBe(false)
        const newer = { ...i, commandKey: runId }
        sessionStorage.setItem(slot,JSON.stringify(newer))
        await vm.get('[data-test="archive"]').trigger('click')
        expect(saved()).toEqual(newer)
        expect(vm.find('[data-test="query"]').exists()).toBe(true)
        expect(mocks.post).toHaveBeenCalledTimes(3)
        vm.unmount()
      } finally { spy.mockRestore() }
    })
  }
  it('只有第二次 setItem 失败，拒绝在重挂后仍优先，旧回执无效，手动归档不重发', async () => {
    const write = Storage.prototype.setItem
    let writes = 0, reject!: (e: unknown) => void, reply!: (r: unknown) => void
    const spy = vi.spyOn(Storage.prototype,'setItem').mockImplementation(function(this: Storage,k,v) {
      if (k === slot && ++writes === 2) throw new Error('存储空间不足')
      write.call(this,k,v)
    })
    try {
      const vm = await startWrite('WITHDRAW', () => new Promise((_,r) => { reject = r }))
      const i = saved()
      vm.unmount()
      const next = panel()
      mocks.get.mockReturnValueOnce(new Promise(r => { reply = r }))
      await query(next)
      reject(failure(409,'KEY_REUSED_WITH_DIFFERENT_INTENT')); await flushPromises()
      reply(original(i)); await flushPromises()
      expect(writes).toBe(2)
      expect(saved()).toEqual(i)
      expect(next.text()).toContain('本次操作已拒绝')
      expect(next.text()).toContain('拒绝结果尚未保存')
      expect(next.text()).not.toContain('V1 · 已撤回')
      expect(next.find('[data-test="query"]').exists()).toBe(false)
      next.unmount()
      const end = panel()
      expect(end.find('[data-test="query"]').exists()).toBe(false)
      await end.get('[data-test="archive"]').trigger('click')
      expect(saved()).toEqual({ ...i, phase: 'REJECTED' })
      expect(end.find('[data-test="restart"]').exists()).toBe(true)
      expect(end.find('[data-test="archive"]').exists()).toBe(false)
      expect(mocks.get).toHaveBeenCalledTimes(1)
      expect(mocks.post).toHaveBeenCalledTimes(2)
      end.unmount()
    } finally { spy.mockRestore() }
  })
  it('重挂后的异体拒绝使在途查询失效，迟到原件不能覆盖终态', async () => {
    let reject!: (error: unknown) => void, resolve!: (result: unknown) => void
    const vm = await startWrite('WITHDRAW', () => new Promise((_,r) => { reject = r }))
    const i = saved()
    vm.unmount()
    const second = panel()
    mocks.get.mockReturnValueOnce(new Promise(r => { resolve = r }))
    await query(second)
    reject(failure(409,'KEY_REUSED_WITH_DIFFERENT_INTENT')); await flushPromises()
    resolve(original(i)); await flushPromises()
    expect(saved()).toEqual({ ...i, phase: 'REJECTED' })
    expect(second.find('[data-test="restart"]').exists()).toBe(true)
    expect(second.text()).not.toContain('V1 · 已撤回')
    expect(mocks.post).toHaveBeenCalledTimes(2)
    second.unmount()
  })
  it('旧记录只查原键，已准重试的正文与摘要不符时不发送', async () => {
    const vm = await startWrite('WITHDRAW', async () => { throw failure(409,'LOCK_BUSY') })
    const i = saved()
    vm.unmount()
    const { phase: _phase, bodyDigest: _digest, sentAt: _sent, ...legacy } = i
    sessionStorage.setItem(slot,JSON.stringify(legacy))
    const old = panel()
    expect(old.find('[data-test="query"]').exists()).toBe(true)
    expect(old.find('[data-test="retry"]').exists()).toBe(false)
    old.unmount()
    sessionStorage.setItem(slot,JSON.stringify({ ...i, body: { ...i.body, reason: '非原正文' } }))
    const second = panel()
    await second.get('[data-test="retry"]').trigger('click'); await flushPromises()
    expect(second.text()).toContain('原命令正文摘要不符')
    expect(mocks.post).toHaveBeenCalledTimes(2)
    second.unmount()
  })
  it('卸载空档收到明确异体拒绝，再重挂也不进入查询循环', async () => {
    let reject!: (error: unknown) => void
    const vm = await startWrite('WITHDRAW', () => new Promise((_,r) => { reject = r }))
    vm.unmount()
    reject(failure(409,'KEY_REUSED_WITH_DIFFERENT_INTENT')); await flushPromises()
    const second = panel()
    expect(second.find('[data-test="restart"]').exists()).toBe(true)
    expect(second.find('[data-test="query"]').exists()).toBe(false)
    expect(second.find('[data-test="retry"]').exists()).toBe(false)
    expect(mocks.get).not.toHaveBeenCalled()
    second.unmount()
  })
  it('旧请求迟到拒绝不能覆盖已换身份的新记录', async () => {
    let reject!: (error: unknown) => void
    const vm = await startWrite('WITHDRAW', () => new Promise((_,r) => { reject = r }))
    vm.unmount()
    const other = { ...saved(), identityStamp: '身份乙', commandKey: runId }
    mocks.stamp = '身份乙'
    sessionStorage.setItem(slot,JSON.stringify(other))
    reject(failure(409,'KEY_REUSED_WITH_DIFFERENT_INTENT')); await flushPromises()
    expect(saved()).toEqual(other)
  })
  it('恢复记录写入失败时不发送撤回', async () => {
    const save = vi.spyOn(Storage.prototype,'setItem').mockImplementation(() => { throw new Error('存储空间不足') })
    try {
      const vm = await startWrite('WITHDRAW', async () => { throw new Error('不得提交') })
      expect(mocks.post).toHaveBeenCalledTimes(1)
      expect(vm.text()).toContain('无法更新恢复记录')
      expect(saved()).toBeNull()
      vm.unmount()
    } finally { save.mockRestore() }
  })
  it('409 异体明确终止，须用户重新发起并确认才分配新键', async () => {
    const vm = await startWrite('SEAL',async () => { throw failure(409,'KEY_REUSED_WITH_DIFFERENT_INTENT') })
    const first = mocks.post.mock.calls.at(-1)!
    expect(vm.text()).toContain('原命令键已用于其他请求')
    expect(vm.text()).not.toContain('查询原命令')
    expect(vm.text()).not.toContain('按原命令重试')
    await vm.get('[data-test="restart"]').trigger('click')
    expect(mocks.post).toHaveBeenCalledTimes(3)
    expect(saved()).toBeNull()
    mocks.post.mockResolvedValueOnce({ code: 0, data: preview })
    await vm.get('[data-test="preview"]').trigger('click'); await flushPromises()
    await vm.get('[data-test="reason"]').setValue('重新确认')
    await vm.get('[data-test="ack"]').setValue(true)
    mocks.post.mockRejectedValueOnce(new Error('断连'))
    await vm.get('[data-test="seal"]').trigger('click'); await flushPromises()
    expect(saved().commandKey).not.toBe(first[2].headers['Idempotency-Key'])
    expect(mocks.get).not.toHaveBeenCalled()
    vm.unmount()
  })
  it('409 暂时拒绝可重挂同键重试，断连后重新进入未知', async () => {
    const vm = await startWrite('WITHDRAW',async () => { throw failure(409,'LOCK_BUSY') })
    const first = mocks.post.mock.calls.at(-1)!
    vm.unmount()
    const second = panel()
    expect(second.text()).toContain('暂时')
    expect(second.find('[data-test="revise"]').exists()).toBe(false)
    mocks.post.mockRejectedValueOnce(new Error('断连'))
    await second.get('[data-test="retry"]').trigger('click'); await flushPromises()
    expect(mocks.post.mock.calls.at(-1)).toEqual(first)
    expect(saved().phase).toBe('UNKNOWN')
    expect(second.text()).not.toContain('按原命令重试')
    second.unmount()
  })
  it('未知 409、查询自身回滚、异类回执均不放行，查到原件后不再写', async () => {
    const vm = await startWrite('SEAL',async () => { throw failure(409,'UNRECOGNIZED') })
    const i = saved()
    mocks.get.mockRejectedValueOnce(failure(503,'TECHNICAL_RETRY'))
    mocks.get.mockResolvedValueOnce({ code: 0, data: { ...original(i).data, operation: 'SAVE' } })
    for (let n = 0; n < 2; ++n) {
      await query(vm)
      expect(vm.text()).not.toContain('按原命令重试')
      expect(saved()).toEqual(i)
    }
    mocks.get.mockResolvedValueOnce(original(i)); await query(vm)
    expect(vm.text()).toContain('V1 · 已封存')
    expect(saved()).toBeNull()
    expect(mocks.post).toHaveBeenCalledTimes(3)
    vm.unmount()
  })
  it('先确认，再提交，未知重开同键同体，换身份丢弃', async () => {
    const vm = await calculate()
    mocks.post.mockResolvedValueOnce({ code: 0, data: preview })
    await vm.get('[data-test="preview"]').trigger('click')
    await flushPromises()
    expect(vm.get('[data-test="seal"]').attributes('disabled')).toBeDefined()
    await vm.get('[data-test="reason"]').setValue('保存依据')
    await vm.get('[data-test="ack"]').setValue(true)
    mocks.post.mockRejectedValueOnce(new Error('断连'))
    await vm.get('[data-test="seal"]').trigger('click')
    await flushPromises()
    const call = mocks.post.mock.calls[2]!
    expect(call[1].acknowledgedDisclosureDigest).toBe(digest)
    vm.unmount()
    const second = panel()
    expect(second.find('[data-test="retry"]').exists()).toBe(false)
    mocks.get.mockResolvedValueOnce({ code: 0, data: { ...saved(), state: 'ROLLED_BACK', noEffectProven: true } })
    await query(second)
    mocks.post.mockRejectedValueOnce(new Error('断连'))
    await second.get('[data-test="retry"]').trigger('click')
    await flushPromises()
    const retry = mocks.post.mock.calls[3]!
    expect(retry[1]).toEqual(call[1])
    expect(retry[2].headers).toEqual(call[2].headers)
    mocks.stamp = '身份乙'
    window.dispatchEvent(new Event('cp6-auth-changed'))
    await flushPromises()
    expect(second.find('[data-test="retry"]').exists()).toBe(false)
    second.unmount()
  })
  it('说明变动使在途预览失效', async () => {
    const vm = await calculate()
    let resolve!: (value: unknown) => void
    mocks.post.mockReturnValueOnce(new Promise(r => { resolve = r }))
    await vm.get('[data-test="preview"]').trigger('click')
    await vm.get('[data-test="purpose"]').setValue('新意图')
    resolve({ code: 0, data: preview })
    await flushPromises()
    expect(vm.find('[data-test="ack"]').exists()).toBe(false)
    vm.unmount()
  })
  it('已确认回滚允许放弃原正文，重新预览后生成新键', async () => {
    const vm = await calculate()
    const keys = []
    for (const note of ['第一次','更改用途']) {
      await vm.get('[data-test="purpose"]').setValue(note)
      mocks.post.mockResolvedValueOnce({ code: 0, data: preview })
      await vm.get('[data-test="preview"]').trigger('click')
      await flushPromises()
      await vm.get('[data-test="reason"]').setValue('保存依据')
      await vm.get('[data-test="ack"]').setValue(true)
      mocks.post.mockRejectedValueOnce({ isAxiosError: true, response: { status: 503, data: { message: 'TECHNICAL_RETRY' } } })
      await vm.get('[data-test="seal"]').trigger('click')
      await flushPromises()
      keys.push(mocks.post.mock.calls.at(-1)![2].headers['Idempotency-Key'])
      expect(vm.find('[data-test="retry"]').exists()).toBe(true)
      await vm.get('[data-test="revise"]').trigger('click')
    }
    expect(keys[0]).not.toBe(keys[1])
    vm.unmount()
  })
  it('切换草稿后丢弃迟到的历史版本', async () => {
    const vm = panel()
    let resolve!: (value: unknown) => void
    mocks.post.mockReturnValueOnce(new Promise(r => { resolve = r }))
    await vm.get('[data-test="history"]').trigger('click')
    await vm.setProps({ head: { ...head, estimateId: runId } })
    resolve({ code: 0, data: { items: [{ reference: version, state: 'AVAILABLE', purposeNote: '旧版本' }] } })
    await flushPromises()
    expect(vm.text()).not.toContain('旧版本')
    vm.unmount()
  })
  it('撤回绑定所选版本与控制，旧 ETag 失败后提示重新读取', async () => {
    const vm = panel()
    const etag = `"EST-CONTROL:${estimateId}:1:1"`
    mocks.post.mockResolvedValueOnce({ code: 0, data: { items: [
      { reference: version, state: 'AVAILABLE', purposeNote: '原依据', controlRevision: 1, etag },
    ] } })
    await vm.get('[data-test="history"]').trigger('click')
    await flushPromises()
    const button = (name: string) => vm.findAll('button').find(b => b.text() === name)!
    await button('撤回版本').trigger('click')
    await vm.get('.versions input').setValue('撤回这一版')
    mocks.post.mockRejectedValueOnce({ isAxiosError: true, response: { status: 412, data: { message: 'EST_CONTROL_STALE' } } })
    await button('确认撤回').trigger('click')
    await flushPromises()
    expect(mocks.post.mock.calls[1]![1].version).toEqual(version)
    expect(mocks.post.mock.calls[1]![2].headers['If-Match']).toBe(etag)
    expect(vm.text()).toContain('控制状态已变更，请重新读取')
    expect(vm.find('[data-test="retry"]').exists()).toBe(false)
    expect(vm.text()).not.toContain('撤回版本')
    vm.unmount()
  })
})
