// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, RouterLinkStub } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import ElementPlus, { ElMessage, ElMessageBox, ElSelect, type Action } from 'element-plus'
import SpacePublishManagementView from '../SpacePublishManagementView.vue'
import http from '@/api/http'
import { identityStamp, SPACE_FREEZE_RECOVERY_KEY } from '@/auth/identity'
import { usePermissionStore } from '@/stores/permission'
import { siteApi } from '@/api/space/site'
import { publishManagementApi } from '@/api/space/publishManagement'
import { SpaceHistoricalRepublishDto, SpacePublishAttemptDto, SpacePublishPreviewDto, SpaceValidationRunDto, SpaceVersionDto }
  from '../../../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

const { routeQuery } = vi.hoisted(() => ({ routeQuery: {} as Record<string, string> }))

vi.mock('vue-router', () => ({ useRoute: () => ({ query: routeQuery }) }))
vi.mock('@/api/http', () => ({ default: { get: vi.fn(), post: vi.fn() } }))

vi.mock('@/api/space/site', () => ({ siteApi: { list: vi.fn() } }))
vi.mock('@/api/space/publishManagement', () => ({
  publishManagementApi: {
    getModel: vi.fn(),
    getVersions: vi.fn(),
    getActivities: vi.fn(),
    createValidation: vi.fn(),
    getValidation: vi.fn(),
    getPreview: vi.fn(),
    createAttempt: vi.fn(),
    getAttempt: vi.fn(),
    retryAttempt: vi.fn(),
    startRepublish: vi.fn(),
    getRepublish: vi.fn(),
  },
}))

const model = {
  id: 'm1', siteId: 's1', mode: 'Design', cutoverState: 'Ready',
  currentPublishedVersionId: 'v1', rowVersion: 'rv',
}
const versions = [
  { id: 'v3', modelId: 'm1', siteId: 's1', versionNo: '3', name: 'Q3 layout', status: 'Ready', purpose: 'Production' },
  { id: 'v1', modelId: 'm1', siteId: 's1', versionNo: '1', name: 'Current', status: 'Published', purpose: 'Production' },
  { id: 'v0', modelId: 'm1', siteId: 's1', versionNo: '0', name: 'Stable history', status: 'Superseded', purpose: 'Production' },
].map(v => new SpaceVersionDto({ ...v, creationSource: 'Blank', contentRevision: 1, openBlockingCount: 0,
  createdAtUtc: new Date('2026-08-01T00:00:00Z'), updatedAtUtc: new Date('2026-08-02T00:00:00Z') }))
const passedValidation = {
  id: 'val1', modelVersionId: 'v3', status: 'Passed', blockingCount: 0, warningCount: 1, infoCount: 2, issues: [],
}
const preview = SpacePublishPreviewDto.fromJS({
  targetVersionId: 'v3', baseVersionId: 'v1', validationRunId: 'val1', validationStatus: 'Passed',
  validationBlockingCount: 0, validationWarningCount: 1,
  warningAcknowledgementHash: 'a'.repeat(64),
  planHash: '1234567890abcdef', adapterId: 'wms-test', publishable: true,
  itemCount: 1, changeCount: 1, matchedItemCount: 1,
  changes: { createCount: 1, updateMasterCount: 0, updateGeometryOnlyCount: 0, disableCount: 0, restoreCount: 0, noOpCount: 0 },
  wmsImpact: { wmsCreateCount: 1, wmsUpdateCount: 0, wmsDisableCount: 0, wmsRestoreCount: 0, wmsNoOpCount: 0, runtimeOnlyCount: 0, blockingCount: 0 },
  items: [{ sequenceNo: 1, objectType: 'Location', logicalId: 'l1', action: 'Create', afterCode: 'A-01', impactCode: 'WmsCreate', blocking: false }],
})
const completedAttempt = new SpacePublishAttemptDto({
  id: 'a1', siteId: 's1', targetVersionId: 'v3', status: 'Completed', currentStep: 'Completed',
  summary: 'Published', jobAttemptCount: 1, jobMaxAttempts: 5, batches: [], auditEvents: [], openReconciliationIssueCount: 0,
})

function mountView() {
  return mount(SpacePublishManagementView, {
    global: {
      plugins: [createPinia(), createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': {} }, missingWarn: false, fallbackWarn: false }), ElementPlus],
      directives: { permission: { mounted: () => undefined } },
      stubs: { RouterLink: RouterLinkStub },
    },
    attachTo: document.body,
  })
}

async function selectSite(wrapper: ReturnType<typeof mountView>) {
  await flushPromises()
  wrapper.findComponent(ElSelect).vm.$emit('update:modelValue', 's1')
  await flushPromises()
}

function deferred<T>() {
  let resolve!: (value: T) => void, reject!: (error: unknown) => void
  const promise = new Promise<T>((yes, no) => { resolve = yes; reject = no })
  return { promise, resolve, reject }
}

const id = (n: number) => 'aaaaaaaa-aaaa-4aaa-8aaa-' + String(n).padStart(12, '0')
const hash = 'a'.repeat(64)

describe('SpacePublishManagementView', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    for (const key of Object.keys(routeQuery)) delete routeQuery[key]
    vi.stubGlobal('crypto', { randomUUID: () => '00000000-0000-4000-8000-000000000001' })
    vi.mocked(siteApi.list).mockResolvedValue({ code: 0, message: '', data: [{ id: 's1', siteCode: 'SEA', siteName: 'Seattle', enable: true }] })
    vi.mocked(publishManagementApi.getModel).mockResolvedValue(model)
    vi.mocked(publishManagementApi.getVersions).mockResolvedValue({ items: versions })
    vi.mocked(publishManagementApi.getActivities).mockResolvedValue({ items: [] })
    vi.mocked(publishManagementApi.createValidation).mockResolvedValue({
      validation: new SpaceValidationRunDto({ ...passedValidation, status: 'Queued' }), reused: false,
    })
    vi.mocked(publishManagementApi.getValidation).mockResolvedValue(passedValidation)
    vi.mocked(publishManagementApi.getPreview).mockResolvedValue(preview)
    vi.mocked(publishManagementApi.createAttempt).mockResolvedValue({ attempt: completedAttempt, idempotentReplay: false })
    vi.mocked(publishManagementApi.getAttempt).mockResolvedValue(completedAttempt)
  })

  afterEach(() => {
    document.body.innerHTML = ''
    vi.unstubAllGlobals()
  })

  it('独立封存入口按模型读权显示，旧批次结果不能确认完整采用', async () => {
    const wrapper = mountView()
    expect(wrapper.find('[data-freeze]').exists()).toBe(false)
    usePermissionStore().applyCurrent(['space:model:read'])
    await selectSite(wrapper)
    expect(wrapper.get('[data-freeze]').text()).toContain('旧批次完成或部分成功均不能证明完整采用')
    expect(wrapper.find('[data-seal]').exists()).toBe(false)
    wrapper.unmount()
  })

  function pendingRecord() {
    return {
      identityStamp: identityStamp(), operationKind: 'SOURCE_FREEZE', targetKey: 'source-version:' + id(1), operationKey: 'original',
      body: { versionId: id(1), previewId: 'ticket', previewDigest: hash, contextRef: hash, expectedContentRevision: 6,
        expectedWriteGateRevision: '1', reason: '已核对', sourceDecisionRef: { owner: 'SPACE-PUB-01', id: id(2), version: '1', digest: hash } },
      expected: { publicationId: id(3), publicationRef: 'space:' + id(3), publicationVersion: '1', versionId: id(1),
        targetId: id(4), contentRevision: 6, contentHash: hash, expectedPublishedVersionId: id(5),
        expectedModelRevision: 'AQAAAAAAAAA=', sourceRevision: 1, validationRunId: id(6), manifestDigest: hash, memberManifestDigest: hash },
    }
  }

  it('带站点刷新时，初次加载模型不能清掉原编号的查无结果或触发重发', async () => {
    routeQuery.siteId = 's1'
    const record = JSON.stringify(pendingRecord())
    sessionStorage.setItem(SPACE_FREEZE_RECOVERY_KEY, record)
    vi.mocked(http.get).mockRejectedValueOnce({ response: { status: 404, data: { code: 404, message: 'RESOURCE_NOT_FOUND' } } })
    const wrapper = mountView()
    try {
      usePermissionStore().applyCurrent(['space:model:read'])
      await flushPromises()
      expect(publishManagementApi.getModel).toHaveBeenCalledWith('s1')
      expect(http.get).toHaveBeenCalledTimes(1)
      expect(wrapper.get('[data-freeze]').text()).toContain('访问受限或找不到记录')
      expect(sessionStorage.getItem(SPACE_FREEZE_RECOVERY_KEY)).toBe(record)
      expect(http.post).not.toHaveBeenCalled()
    } finally {
      wrapper.unmount()
      sessionStorage.removeItem(SPACE_FREEZE_RECOVERY_KEY)
    }
  })

  it.each(['无站点', '站点不存在', '当前站失败', '无读权'])('首次等待结束后按读权查回，%s', async scenario => {
    if (scenario !== '无站点') routeQuery.siteId = scenario === '站点不存在' ? 'missing' : 's1'
    if (scenario === '当前站失败') vi.mocked(publishManagementApi.getModel).mockRejectedValueOnce(new Error())
    const error = vi.spyOn(ElMessage, 'error')
    sessionStorage.setItem(SPACE_FREEZE_RECOVERY_KEY, JSON.stringify(pendingRecord()))
    if (scenario !== '无读权') vi.mocked(http.get).mockRejectedValueOnce({ response: { status: 404 } })
    const wrapper = mountView()
    try {
      if (scenario !== '无读权') usePermissionStore().applyCurrent(['space:model:read'])
      await flushPromises()
      expect(error).toHaveBeenCalledTimes(scenario === '当前站失败' ? 1 : 0)
      expect(wrapper.find('[data-freeze]').exists()).toBe(scenario !== '无读权')
      expect(http.get).toHaveBeenCalledTimes(scenario === '无读权' ? 0 : 1)
      expect(http.post).not.toHaveBeenCalled()
    } finally {
      wrapper.unmount()
      error.mockRestore()
      sessionStorage.removeItem(SPACE_FREEZE_RECOVERY_KEY)
    }
  })

  it.each(['旧站先到', '新站先到', '旧站失败'])('切站交错，%s 仅当前范围可挂载、查回和写入', async order => {
    Object.assign(routeQuery, { siteId: 's1', versionId: 'v3', action: 'validate' })
    const site = id(10), nextModel = { ...model, id: id(11), siteId: site, currentPublishedVersionId: id(5) }
    vi.mocked(siteApi.list).mockResolvedValue({ code: 0, message: '', data: ['s1', site].map(value =>
      ({ id: value, siteCode: value, siteName: value, enable: true })) })
    const old = deferred<typeof model>(), current = deferred<typeof model>()
    vi.mocked(publishManagementApi.getModel).mockReturnValueOnce(old.promise).mockReturnValueOnce(current.promise)
    vi.mocked(publishManagementApi.getVersions).mockResolvedValueOnce({ items: versions }).mockResolvedValueOnce({
      items: [new SpaceVersionDto({ ...versions[0]!, id: id(1), modelId: nextModel.id, siteId: site, name: '新站设计版' })],
    })
    const record = pendingRecord()
    sessionStorage.setItem(SPACE_FREEZE_RECOVERY_KEY, JSON.stringify(record))
    vi.mocked(http.get).mockResolvedValueOnce({ ...record.expected, bindingId: id(7), freezeRevision: 2,
      previousCurrent: id(5), sealedModelRevision: 'AwAAAAAAAAA=', intentDigest: hash, state: 'FROZEN',
      transport: 'AWAITING_DELIVERY_AUTHORIZATION', wmsAdoption: 'UNKNOWN', runtime: 'UNKNOWN', promotion: 'WAITING_OWNER_FACTS' })
    const error = vi.spyOn(ElMessage, 'error')
    const wrapper = mountView()
    try {
      usePermissionStore().applyCurrent(['space:model:read'])
      await flushPromises()
      wrapper.findComponent(ElSelect).vm.$emit('update:modelValue', site)
      await flushPromises()
      expect(vi.mocked(publishManagementApi.getModel).mock.calls).toEqual([['s1'], [site]])
      if (order !== '新站先到') {
        if (order === '旧站失败') old.reject(new Error('旧站加载失败'))
        else old.resolve(model)
        await flushPromises()
        expect(error).not.toHaveBeenCalled()
        expect(http.get).not.toHaveBeenCalled()
        expect(wrapper.find('[data-freeze]').exists()).toBe(false)
      }
      current.resolve(nextModel)
      await flushPromises()
      expect(wrapper.get('[data-freeze]').text()).toContain(id(7))
      expect(sessionStorage.getItem(SPACE_FREEZE_RECOVERY_KEY)).toBeNull()
      if (order === '新站先到') {
        old.resolve(model)
        await flushPromises()
      }
      expect(wrapper.get('[data-freeze]').text()).toContain(id(7))
      expect(wrapper.get('[name=versionId]').text()).toContain('新站设计版')
      expect(wrapper.text()).not.toContain('v1 · Current')
      expect(http.get).toHaveBeenCalledTimes(1)
      expect(http.post).not.toHaveBeenCalled()
      expect(publishManagementApi.createValidation).not.toHaveBeenCalled()
    } finally {
      wrapper.unmount()
      error.mockRestore()
      sessionStorage.removeItem(SPACE_FREEZE_RECOVERY_KEY)
    }
  })

  it.each(['验证', '预览'])('切站交错，旧%s不能启动后续步骤或写回差异', async step => {
    const validation = deferred<typeof passedValidation>(), detail = deferred<typeof preview>()
    if (step === '验证') vi.mocked(publishManagementApi.getValidation).mockReturnValueOnce(validation.promise)
    else vi.mocked(publishManagementApi.getPreview).mockReturnValueOnce(detail.promise)
    const wrapper = mountView()
    await selectSite(wrapper)
    await wrapper.findAll('button').find(button => button.text().includes('开始验证'))!.trigger('click')
    await flushPromises()
    expect(publishManagementApi.getValidation).toHaveBeenCalledOnce()
    wrapper.findComponent(ElSelect).vm.$emit('update:modelValue', 's2')
    await flushPromises()
    validation.resolve(passedValidation)
    detail.resolve(preview)
    await flushPromises()
    if (step === '验证') expect(publishManagementApi.getPreview).not.toHaveBeenCalled()
    else expect(publishManagementApi.getPreview).toHaveBeenCalledOnce()
    expect(wrapper.text()).not.toContain('A-01')
    wrapper.unmount()
  })

  it('迟到的活动详情不能覆盖后选的记录', async () => {
    const old = deferred<typeof completedAttempt>()
    vi.mocked(publishManagementApi.getActivities).mockResolvedValue({ items: ['a1', 'a2'].map(value => ({
      id: value, siteId: 's1', targetVersionId: 'v3', targetVersionNo: '3', targetVersionName: value,
      status: 'Completed', currentStep: 'Completed', startedAtUtc: '2026-08-08T12:00:00Z', jobStatus: 'Completed',
      jobAttemptCount: 1, jobMaxAttempts: 5, openReconciliationIssueCount: 0,
    })) })
    vi.mocked(publishManagementApi.getAttempt).mockReturnValueOnce(old.promise)
      .mockResolvedValueOnce({ ...completedAttempt, id: 'a2', summary: '后选的发布' })
    const wrapper = mountView()
    await selectSite(wrapper)
    const buttons = wrapper.findAll('.activity-item')
    await buttons[0]!.trigger('click')
    await buttons[1]!.trigger('click')
    await flushPromises()
    old.resolve(completedAttempt)
    await flushPromises()
    expect(wrapper.text()).toContain('后选的发布')
    wrapper.unmount()
  })

  it('切回原站后仍丢弃第一次请求，保留新稿', async () => {
    routeQuery.siteId = 's1'
    const old = deferred<typeof model>()
    vi.mocked(publishManagementApi.getModel).mockReturnValueOnce(old.promise)
    const wrapper = mountView()
    usePermissionStore().applyCurrent(['space:model:read'])
    await flushPromises()
    for (const value of ['s2', 's1']) {
      wrapper.findComponent(ElSelect).vm.$emit('update:modelValue', value)
      await flushPromises()
    }
    await wrapper.get('[name=version]').setValue('新稿')
    old.resolve({ ...model, mode: '旧模型' })
    await flushPromises()
    expect(wrapper.text()).not.toContain('旧模型')
    expect((wrapper.get('[name=version]').element as HTMLInputElement).value).toBe('新稿')
    wrapper.unmount()
  })

  it('旧站发布返回后不再轮询或刷新新站', async () => {
    const old = deferred<{ attempt: typeof completedAttempt }>()
    vi.mocked(publishManagementApi.createAttempt).mockReturnValueOnce(old.promise)
    const wrapper = mountView()
    await selectSite(wrapper)
    await wrapper.get('.validation-card button').trigger('click')
    await flushPromises()
    await wrapper.get('.risk-check input').setValue(true)
    await wrapper.get('.warning-check input').setValue(true)
    await wrapper.findAll('button').find(button => button.text().includes('启动生产发布'))!.trigger('click')
    expect(publishManagementApi.createAttempt).toHaveBeenCalledOnce()
    wrapper.findComponent(ElSelect).vm.$emit('update:modelValue', 's2')
    await flushPromises()
    old.resolve({ attempt: completedAttempt })
    await flushPromises()
    expect(publishManagementApi.getAttempt).not.toHaveBeenCalled()
    expect(publishManagementApi.getModel).toHaveBeenCalledTimes(2)
    wrapper.unmount()
  })

  it('旧站回退轮询返回后不打开发布记录或刷新新站', async () => {
    const old = deferred<{ publishAttemptId: string }>()
    vi.mocked(publishManagementApi.startRepublish).mockResolvedValueOnce({ republish: new SpaceHistoricalRepublishDto({ id: 'r1' }) })
    vi.mocked(publishManagementApi.getRepublish).mockReturnValueOnce(old.promise)
    const wrapper = mountView()
    await selectSite(wrapper)
    await wrapper.get('.rollback-card button').trigger('click')
    await flushPromises()
    wrapper.findAllComponents(ElSelect).at(-1)!.vm.$emit('update:modelValue', 'v0')
    await wrapper.get('.dialog-form textarea').setValue('已核实')
    await wrapper.get('.dialog-form input[type=checkbox]').setValue(true)
    await wrapper.findAll('button').find(button => button.text() === '启动回退')!.trigger('click')
    await flushPromises()
    expect(publishManagementApi.getRepublish).toHaveBeenCalledWith('r1')
    wrapper.findComponent(ElSelect).vm.$emit('update:modelValue', 's2')
    await flushPromises()
    old.resolve({ publishAttemptId: 'a1' })
    await flushPromises()
    expect(publishManagementApi.getAttempt).not.toHaveBeenCalled()
    expect(publishManagementApi.getModel).toHaveBeenCalledTimes(2)
    wrapper.unmount()
  })

  it('完成验证、差异确认并携带稳定幂等键启动发布', async () => {
    const wrapper = mountView()
    await selectSite(wrapper)
    expect(publishManagementApi.getModel).toHaveBeenCalledWith('s1')
    expect(wrapper.text()).toContain('v1 · Current')

    const validate = wrapper.findAll('button').find(button => button.text().includes('开始验证'))!
    await validate.trigger('click')
    await flushPromises()
    expect(publishManagementApi.createValidation).toHaveBeenCalledWith('v3')
    expect(publishManagementApi.getPreview).toHaveBeenCalledWith('v3', expect.objectContaining({ limit: 100 }))
    expect(wrapper.text()).toContain('A-01')

    const checkbox = wrapper.find('.risk-check input')
    await checkbox.setValue(true)
    const publishButton = wrapper.findAll('button').find(button => button.text().includes('启动生产发布'))!
    expect(publishButton.attributes('disabled')).toBeDefined()
    await wrapper.find('.warning-check input').setValue(true)
    expect(publishButton.attributes('disabled')).toBeUndefined()
    await publishButton.trigger('click')
    await flushPromises()
    expect(publishManagementApi.createAttempt).toHaveBeenCalledWith(
      'v3',
      expect.objectContaining({
        expectedPublishedVersionId: 'v1',
        validationRunId: 'val1',
        planHash: '1234567890abcdef',
        warningAcknowledgementHash: 'a'.repeat(64),
      }),
      'space-publish-00000000-0000-4000-8000-000000000001',
    )
    expect(wrapper.text()).toContain('已完成')
  })

  it('从 Space Studio 深链进入时选择指定版本并自动启动正式验证，但不自动发布', async () => {
    routeQuery.siteId = 's1'
    routeQuery.versionId = 'v3'
    routeQuery.action = 'publish'

    mountView()
    await flushPromises()

    expect(publishManagementApi.createValidation).toHaveBeenCalledWith('v3')
    expect(publishManagementApi.getPreview).toHaveBeenCalledWith('v3', expect.objectContaining({ limit: 100 }))
    expect(publishManagementApi.createAttempt).not.toHaveBeenCalled()
  })

  it('没有 Warning 时不要求额外认领，也不提交认领哈希', async () => {
    vi.mocked(publishManagementApi.getPreview).mockResolvedValue({
      ...preview,
      validationWarningCount: 0,
      warningAcknowledgementHash: undefined,
    })
    const wrapper = mountView()
    await selectSite(wrapper)
    await wrapper.findAll('button').find(button => button.text().includes('开始验证'))!.trigger('click')
    await flushPromises()

    expect(wrapper.find('.warning-check').exists()).toBe(false)
    await wrapper.find('.risk-check input').setValue(true)
    const publishButton = wrapper.findAll('button').find(button => button.text().includes('启动生产发布'))!
    expect(publishButton.attributes('disabled')).toBeUndefined()
    await publishButton.trigger('click')
    await flushPromises()

    expect(publishManagementApi.createAttempt).toHaveBeenCalledWith(
      'v3',
      expect.objectContaining({ warningAcknowledgementHash: undefined }),
      'space-publish-00000000-0000-4000-8000-000000000001',
    )
  })

  it('恢复失败发布记录并提交带原因的人工重试', async () => {
    const failed = { ...completedAttempt, id: 'a-failed', status: 'FailedNoEffect', currentStep: 'ApplyWms', lastErrorCode: 'WMS_TIMEOUT', summary: 'No external effect' }
    vi.mocked(publishManagementApi.getActivities).mockResolvedValue({ items: [{
      id: 'a-failed', siteId: 's1', targetVersionId: 'v3', targetVersionNo: '3', targetVersionName: 'Q3 layout',
      status: 'FailedNoEffect', currentStep: 'ApplyWms', startedAtUtc: '2026-08-08T12:00:00Z', jobStatus: 'Failed',
      jobAttemptCount: 5, jobMaxAttempts: 5, openReconciliationIssueCount: 0,
    }] })
    vi.mocked(publishManagementApi.getAttempt).mockResolvedValue(failed)
    vi.mocked(publishManagementApi.retryAttempt).mockResolvedValue({ attempt: completedAttempt, idempotentReplay: false })
    const wrapper = mountView()
    await selectSite(wrapper)
    await wrapper.find('.activity-item').trigger('click')
    await flushPromises()
    await wrapper.findAll('button').find(button => button.text().includes('人工重试'))!.trigger('click')
    await flushPromises()
    const reason = document.body.querySelector('textarea')!
    reason.value = 'WMS 已恢复'
    reason.dispatchEvent(new Event('input'))
    await flushPromises()
    const confirm = Array.from(document.body.querySelectorAll('button')).find(button => button.textContent?.includes('确认重试'))!
    confirm.click()
    await flushPromises()
    expect(publishManagementApi.retryAttempt).toHaveBeenCalledWith(
      'a-failed',
      expect.objectContaining({ reason: 'WMS 已恢复' }),
      'space-publish-retry-00000000-0000-4000-8000-000000000001',
    )
  })

  it('把 409 冲突作为可恢复业务状态展示，不丢失当前发布幂等键', async () => {
    // 无输入框时弹窗只返回操作名。
    const dialogs: { alert: (...args: Parameters<typeof ElMessageBox.alert>) => Promise<Action> } = ElMessageBox
    const alert = vi.spyOn(dialogs, 'alert').mockResolvedValue('confirm')
    vi.mocked(publishManagementApi.createAttempt).mockRejectedValue({ response: { status: 409, data: { code: 'SPACE_VERSION_CONFLICT', detail: '线上版本已经变化', recoveryAction: 'refresh-publish-preview' } } })
    const wrapper = mountView()
    await selectSite(wrapper)
    await wrapper.findAll('button').find(button => button.text().includes('开始验证'))!.trigger('click')
    await flushPromises()
    await wrapper.find('.risk-check input').setValue(true)
    await wrapper.find('.warning-check input').setValue(true)
    await wrapper.findAll('button').find(button => button.text().includes('启动生产发布'))!.trigger('click')
    await flushPromises()
    expect(alert).toHaveBeenCalledWith(expect.stringContaining('线上版本已经变化'), 'SPACE_VERSION_CONFLICT', expect.objectContaining({ type: 'warning' }))
  })
})
