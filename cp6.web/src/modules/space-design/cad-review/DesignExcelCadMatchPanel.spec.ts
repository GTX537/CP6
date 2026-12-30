// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import fixture from './importPreview.fixture.json'
import { matchesLookup, reviewable, sameId, samePreview, type PendingReview } from './importReview'
import type { MatchPage, ReviewLookup } from '@/api/space/designExcelCadMatch'
import { designExcelCadMatchApi } from '@/api/space/designExcelCadMatch'
import DesignExcelCadMatchPanel from './DesignExcelCadMatchPanel.vue'

vi.mock('@/api/space/designExcelCadMatch', () => ({
  designExcelCadMatchApi: {
    get: vi.fn(),
    start: vi.fn(),
    lookup: vi.fn(),
    download: vi.fn(),
    confirm: vi.fn(),
    getConfirmation: vi.fn(),
  },
}))

const identity = vi.hoisted(() => ({ value: 'test-A' }))
vi.mock('@/auth/identity', () => ({ identityStamp: () => identity.value, AUTH_EVENT: 'test-identity' }))

const response = {
  jobId: 'job-1',
  modelVersionId: 'version-1',
  jobStatus: 'Succeeded',
  processorVersion: 'space-excel-cad-match-v1',
  excelSourceId: 'excel-1',
  preflightJobId: 'preflight-1',
  cadSourceId: 'cad-1',
  cadParseJobId: 'cad-job-1',
  floorLogicalId: 'floor-1',
  expectedContentRevision: 7,
  artifactId: 'artifact-1',
  artifactPayloadSha256: 'a'.repeat(64),
  fileSha256: 'b'.repeat(64),
  canConfirm: true,
  summary: {
    excelRackRowCount: 1,
    newCount: 1,
    updateCount: 0,
    unchangedCount: 0,
    unmatchedCount: 0,
    conflictCount: 0,
    errorCount: 0,
    locatableCount: 1,
  },
  totalRowCount: 1,
  returnedRowCount: 1,
  rows: [{
    excelRowId: 'row-1',
    sourceSheet: 'Racks',
    rowNumber: 2,
    values: { rackCode: 'R-001' },
    disposition: 'New',
    matchedSourceRef: 'H:160',
    differenceFields: [],
    errorCodes: [],
    location: {
      kind: 'Entity',
      floorLogicalId: 'floor-1',
      anchor: { x: 3_000, y: 3_500, z: 0 },
      suggestedPaddingMillimeters: 250,
      canFocusCanvas: true,
    },
    matchEvidenceSha256: 'c'.repeat(64),
  }],
}

const editableProps = {
  versionId: 'version-1',
  jobId: 'job-1',
  currentContentRevision: 7,
  currentFloorRevision: 3,
  clientInstanceId: 'client-1',
  leaseId: 'lease-1',
}

describe('DesignExcelCadMatchPanel', () => {
  afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks() })

  beforeEach(() => {
    vi.clearAllMocks()
    identity.value = 'test-A'
    localStorage.clear()
    vi.stubGlobal('navigator', { locks: { request: async (_: string, _options: unknown, action: (lock: object) => Promise<void>) => action({}) } })
    vi.mocked(designExcelCadMatchApi.get).mockResolvedValue(response as never)
    vi.mocked(designExcelCadMatchApi.confirm).mockResolvedValue({
      matchJobId: 'job-1',
      applyJobId: 'apply-1',
      commandBatchId: 'batch-1',
      jobStatus: 'Queued',
      jobStatusUrl: '/apply-1',
      idempotentReplay: false,
    } as never)
    vi.mocked(designExcelCadMatchApi.getConfirmation).mockResolvedValue({
      matchJobId: 'job-1',
      applyJobId: 'apply-1',
      commandBatchId: 'batch-1',
      jobStatus: 'Succeeded',
      expectedContentRevision: 7,
      idempotentReplay: false,
      result: {
        schemaVersion: 2,
        historySha256: 'd'.repeat(64),
        historyCommandCount: 3,
      },
    } as never)
  })

  it('换作业后忽略迟到的成功和失败，撤去前一份预览', async () => {
    let complete!: (value: never) => void
    let fail!: (error: Error) => void
    vi.mocked(designExcelCadMatchApi.get)
      .mockReturnValueOnce(new Promise(resolve => { complete = resolve }))
      .mockReturnValueOnce(new Promise((_, reject) => { fail = reject }))
      .mockResolvedValueOnce({ ...response, jobId: 'job-3',
        rows: [{ ...response.rows[0], values: { rackCode: 'R-003' } }] } as never)
    const wrapper = mount(DesignExcelCadMatchPanel, {
      props: editableProps, global: { plugins: [ElementPlus] },
    })
    await wrapper.setProps({ jobId: 'job-2' })
    await wrapper.setProps({ jobId: 'job-3' })
    await flushPromises()
    expect(wrapper.text()).toContain('R-003')
    complete(response as never)
    fail(new Error('旧作业失败'))
    await flushPromises()
    expect(wrapper.text()).toContain('R-003')
    expect(wrapper.text()).not.toContain('R-001')
    expect(wrapper.find('[data-test="match-error"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('后继作业失败时展示具体原因，返回旧预览后只提示重新匹配', async () => {
    const page = fullPage()
    page.importPreview!.successorJobId = 'job-2'
    vi.mocked(designExcelCadMatchApi.get)
      .mockResolvedValueOnce(page)
      .mockResolvedValueOnce({ ...response, jobId: 'job-2', jobStatus: 'Failed', canConfirm: false,
        lastErrorCode: 'SOURCE_VERSION_FROZEN', lastErrorSummary: '当前设计版本已冻结', rows: [] } as never)
      .mockResolvedValueOnce({ ...response, canConfirm: false } as never)
    const wrapper = mount(DesignExcelCadMatchPanel, { props: editableProps, global: { plugins: [ElementPlus] } })
    await flushPromises()
    await wrapper.get('[data-test="open-successor"]').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('当前设计版本已冻结')
    expect(wrapper.text()).toContain('SOURCE_VERSION_FROZEN')
    expect(wrapper.text()).not.toContain('缺少版本化来源')
    await wrapper.findAll('button').find(button => button.text().includes('返回原预览'))!.trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('缺少版本化来源')
    expect(wrapper.text()).toContain('重新匹配')
    expect(wrapper.text()).not.toContain('当前设计版本已冻结')
    wrapper.unmount()
  })

  it('人工确认单位与原图检测结果分开显示，原始边界不标为毫米', async () => {
    const page = fullPage()
    Object.assign(page.importPreview!.coordinates, {
      detectedUnit: 'Unknown', detectedScaleToMillimeters: null, confirmedUnit: 'Meter',
      confirmedScaleToMillimeters: 1000, sourceBounds: { minX: 0, minY: 0, maxX: 1, maxY: 1.2 },
    })
    vi.mocked(designExcelCadMatchApi.get).mockResolvedValueOnce(page)
    const wrapper = mount(DesignExcelCadMatchPanel, { props: editableProps, global: { plugins: [ElementPlus] } })
    await flushPromises()
    expect(wrapper.text()).toContain('原图未声明单位')
    expect(wrapper.text()).toContain('人工确认单位 米')
    expect(wrapper.text()).toContain('原图边界（原始坐标）')
    expect(wrapper.text()).toContain('1.2')
    wrapper.unmount()
  })

  it('只读显示固定来源和坐标，未知许可不能确认', async () => {
    vi.mocked(designExcelCadMatchApi.get).mockResolvedValueOnce({
      ...response, canConfirm: false,
      importPreview: {
        providerStatus: 'UNKNOWN', memberCount: 3, isCurrent: true,
        excel: { originalName: '货架.xlsx', parserVersion: 'excel-v1', mappingProfileVersion: 2 },
        cad: { originalName: '仓库.dxf', parserVersion: 'cad-v3', mappingProfileVersion: 7 },
        coordinates: { confirmedUnit: 'Meter', confirmedScaleToMillimeters: 1000,
          targetFloor: { coordinateSystem: 'LOCAL_MM_Z_UP' } },
      },
    } as never)
    const wrapper = mount(DesignExcelCadMatchPanel, {
      props: editableProps, global: { plugins: [ElementPlus] },
    })
    await flushPromises()
    for (const field of ['货架.xlsx', '仓库.dxf', 'cad-v3', 'LOCAL_MM_Z_UP', '1000', '许可未核实'])
      expect(wrapper.text()).toContain(field)
    expect(wrapper.get('[data-test="confirm-match"]').attributes('disabled')).toBeDefined()
    wrapper.unmount()
  })

  it('loads only server-authoritative rows and emits a locate intent', async () => {
    const wrapper = mount(DesignExcelCadMatchPanel, {
      props: {
        ...editableProps,
      },
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(designExcelCadMatchApi.get).toHaveBeenCalledWith(
      'version-1',
      'job-1',
      {
        disposition: undefined,
        rackCode: undefined,
        sourceRef: undefined,
        onlyLocatable: false,
        limit: 50,
        cursor: undefined,
      },
    )
    expect(wrapper.get('[data-test="match-summary"]').text()).toContain('新增 1')
    expect(wrapper.text()).toContain('满足后续确认条件')
    expect(wrapper.text()).toContain('R-001')
    await wrapper.get('[data-test="match-row"]').trigger('click')
    expect(wrapper.emitted('locate')?.[0]?.[0]).toMatchObject({
      excelRowId: 'row-1',
      matchedSourceRef: 'H:160',
    })
  })

  it('automatically refreshes a queued match until the authoritative artifact is ready', async () => {
    vi.useFakeTimers()
    vi.mocked(designExcelCadMatchApi.get)
      .mockResolvedValueOnce({ ...response, jobStatus: 'Running', canConfirm: false } as never)
      .mockResolvedValueOnce(response as never)
    const wrapper = mount(DesignExcelCadMatchPanel, {
      props: { ...editableProps },
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()
    expect(wrapper.get('[data-test="match-pending"]').text())
      .toContain('自动刷新进度')

    await vi.advanceTimersByTimeAsync(2_000)
    await flushPromises()
    expect(designExcelCadMatchApi.get).toHaveBeenCalledTimes(2)
    expect(wrapper.get('[data-test="match-summary"]').text()).toContain('新增 1')
    wrapper.unmount()
  })

  it('marks a drifted Draft stale and disables canvas location', async () => {
    const wrapper = mount(DesignExcelCadMatchPanel, {
      props: {
        ...editableProps,
        currentContentRevision: 8,
      },
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.get('[data-test="match-stale"]').text())
      .toContain('当前 Draft 已发生变化')
    expect(wrapper.get('[data-test="match-row"]').attributes('disabled'))
      .toBeDefined()
    expect(wrapper.text()).toContain('当前仅可审阅')
  })

  it('keeps confirmation read-only without an owned edit lease', async () => {
    const wrapper = mount(DesignExcelCadMatchPanel, {
      props: {
        ...editableProps,
        leaseId: undefined,
      },
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.get('[data-test="confirm-match"]').attributes('disabled'))
      .toBeDefined()
    expect(wrapper.text()).toContain('当前仅可审阅')
    expect(designExcelCadMatchApi.confirm).not.toHaveBeenCalled()
  })

  it('requires an explicit click and confirms the exact artifact identity', async () => {
    const wrapper = mount(DesignExcelCadMatchPanel, {
      props: {
        ...editableProps,
      },
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(designExcelCadMatchApi.confirm).not.toHaveBeenCalled()
    await wrapper.get('[data-test="confirm-match"]').trigger('click')
    await flushPromises()

    expect(designExcelCadMatchApi.confirm).toHaveBeenCalledWith(
      'version-1',
      'job-1',
      {
        confirmed: true,
        artifactId: 'artifact-1',
        artifactPayloadSha256: 'a'.repeat(64),
        expectedContentRevision: 7,
        clientInstanceId: 'client-1',
        leaseId: 'lease-1',
        expectedFloorRevision: 3,
      },
      `excel-cad-apply:job-1:${'a'.repeat(64)}`,
    )
    expect(designExcelCadMatchApi.getConfirmation).toHaveBeenCalledWith(
      'version-1',
      'job-1',
      'apply-1',
    )
    expect(wrapper.get('[data-test="confirmation-succeeded"]').text())
      .toContain('重复确认不会重复创建货架')
    expect(wrapper.emitted('applied')?.[0]?.[0]).toMatchObject({
      applyJobId: 'apply-1',
      result: {
        historySha256: 'd'.repeat(64),
        historyCommandCount: 3,
      },
    })
  })

  function fullPage() {
    const source = (name: string, sourceId: string, jobId: string) => ({
      sourceId, jobId, fileId: name, attemptId: 'attempt-1', originalName: name,
      sha256: 'b'.repeat(64), parserVersion: 'v1', mappingProfileVersion: 1,
      mappingDefinitionSha256: 'e'.repeat(64), mappingProfileId: 'mapping', sizeBytes: 300,
    })
    return {
      ...response, canConfirm: false,
      rows: [{ ...response.rows[0], values: { rackCode: 'R-001', xMillimeters: 0, yMillimeters: 20 } }],
      importPreview: {
        schemaVersion: 1, siteId: 'site-1', providerStatus: 'UNKNOWN', isCurrent: true, reviews: [], memberCount: 1,
        excel: source('原表.xlsx', 'excel-1', 'preflight-1'), cad: source('原图.dxf', 'cad-1', 'cad-job-1'),
        coordinates: { unitConfirmed: true, confirmedUnit: 'Millimeter', confirmedScaleToMillimeters: 1,
          sourceSha256: 'b'.repeat(64), transformSha256: 'f'.repeat(64),
          targetFloor: { coordinateSystem: 'LOCAL_MM_Z_UP', floorLogicalId: 'floor-1' } },
      },
    } as unknown as MatchPage
  }

  function accepted(record: PendingReview): ReviewLookup {
    return { operationId: record.key, parentJobId: 'JOB-1', artifactPayloadSha256: 'a'.repeat(64),
      state: 'REGISTERED', jobId: 'job-4', review: {
        ...record.body.review, actorId: 'user-1', reviewedAtUtc: '2026-12-29T12:34:00.000Z',
        before: record.before, after: { ...record.before, xMillimeters: 22, yMillimeters: 20 },
      } }
  }

  it('提交时先保存原编号，卸载重挂只读查回，换身份立即撤下原预览', async () => {
    const current = fullPage()
    vi.mocked(designExcelCadMatchApi.get).mockResolvedValue(current)
    let resume!: (response: never) => void
    vi.mocked(designExcelCadMatchApi.start).mockImplementationOnce(() => {
      expect(localStorage.length).toBe(1)
      return new Promise(resolve => { resume = resolve })
    })
    const open = () => mount(DesignExcelCadMatchPanel, { props: editableProps, global: { plugins: [ElementPlus] } })
    const first = open()
    await flushPromises()
    await first.get('[aria-label="审核原行"]').setValue('row-1')
    await first.get('[aria-label="校正 X"]').setValue(22)
    await first.get('[aria-label="审核理由"]').setValue('现场复尺')
    await first.get('[data-test="review"]').trigger('click')
    await flushPromises()
    expect(designExcelCadMatchApi.start).toHaveBeenCalledTimes(1)
    const saved = JSON.parse(localStorage.getItem(localStorage.key(0)!)!) as PendingReview
    expect(saved.body.review).toMatchObject({ xMillimeters: 22, yMillimeters: 20, reason: '现场复尺' })
    expect(designExcelCadMatchApi.start).toHaveBeenCalledWith('version-1', saved.body, saved.key)
    first.unmount()
    vi.mocked(designExcelCadMatchApi.lookup).mockResolvedValueOnce(accepted(saved))
    const again = open()
    await flushPromises()
    expect(designExcelCadMatchApi.lookup).toHaveBeenCalledWith('version-1', 'job-1', saved.key)
    expect(again.find('[data-test="open-successor"]').exists()).toBe(true)
    expect(localStorage.length).toBe(0)
    expect(designExcelCadMatchApi.start).toHaveBeenCalledTimes(1)
    identity.value = 'test-B'
    window.dispatchEvent(new Event('test-identity'))
    resume({ jobId: 'job-4' } as never)
    await flushPromises()
    expect(again.text()).not.toContain('原图.dxf')
    expect(again.text()).not.toContain('R-001')
    expect(designExcelCadMatchApi.lookup).toHaveBeenCalledTimes(1)
    again.unmount()
  })

  it('校正回执要求两侧原行、证据和坐标存在，不能两侧同缺或单侧缺失', () => {
    const page = fullPage()
    const record: PendingReview = {
      stamp: 'test-A', key: 'key', version: 'VERSION-1', before: { xMillimeters: 0, yMillimeters: 20 },
      body: { ...response, review: { parentJobId: 'job-1', artifactPayloadSha256: 'a'.repeat(64),
        excelRowId: 'row-1', matchEvidenceSha256: 'c'.repeat(64), decision: 'Correct',
        reason: '复尺', xMillimeters: 22, yMillimeters: 20 } },
    }
    expect(sameId('{A03D2097-38D3-4261-8230-99A5407C13E4}', 'a03d209738d34261823099a5407c13e4')).toBe(true)
    expect(sameId(undefined, undefined)).toBe(false)
    expect(samePreview(page, record)).toBe(true)
    expect(matchesLookup(record, accepted(record))).toBe(true)
    for (const key of ['parentJobId', 'artifactPayloadSha256', 'excelRowId', 'matchEvidenceSha256',
      'decision', 'reason', 'xMillimeters', 'yMillimeters']) {
      const input = structuredClone(record)
      const result = structuredClone(accepted(record))
      const after = key.endsWith('Millimeters') ? result.review!.after : result.review!
      Reflect.deleteProperty(after, key)
      expect(matchesLookup(input, result), key).toBe(false)
      Reflect.deleteProperty(input.body.review, key)
      expect(matchesLookup(input, result), key).toBe(false)
    }
    const damaged = accepted(record)
    damaged.review!.before = { xMillimeters: Number.NaN, yMillimeters: 20 }
    expect(matchesLookup(record, damaged)).toBe(false)
    Reflect.deleteProperty(page, 'floorLogicalId')
    Reflect.deleteProperty(record.body, 'floorLogicalId')
    expect(samePreview(page, record)).toBe(false)
  })

  it('刷新撤权后清空来源、坐标、前次结果和按钮', async () => {
    vi.mocked(designExcelCadMatchApi.get).mockResolvedValueOnce(fullPage()).mockRejectedValueOnce(new Error('404'))
    const wrapper = mount(DesignExcelCadMatchPanel, { props: editableProps, global: { plugins: [ElementPlus] } })
    await flushPromises()
    expect(wrapper.text()).toContain('原图.dxf')
    await wrapper.findAll('button').find(b => b.text().includes('应用筛选'))!.trigger('click')
    await flushPromises()
    expect(wrapper.text()).not.toContain('原图.dxf')
    expect(wrapper.text()).not.toContain('R-001')
    expect(wrapper.find('[data-test="review"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it.each([400, 404, 409, 422, 503, 0])('首次与重试收到 %i 后，只按原编号查回，断线或撤权不清记录', async status => {
    vi.mocked(designExcelCadMatchApi.get).mockResolvedValue(fullPage())
    const error = status ? { response: { status, data: { code: 'SPACE_CONCURRENCY_CONFLICT' } } } : new Error()
    vi.mocked(designExcelCadMatchApi.start).mockRejectedValue(error)
    vi.mocked(designExcelCadMatchApi.lookup).mockImplementation(async (_, parentJobId, operationId) => ({
      operationId, parentJobId, state: 'UNREGISTERED', artifactPayloadSha256: 'a'.repeat(64),
    }))
    const wrapper = mount(DesignExcelCadMatchPanel, { props: editableProps, global: { plugins: [ElementPlus] } })
    await flushPromises()
    await wrapper.get('[aria-label="审核原行"]').setValue('row-1')
    await wrapper.get('[aria-label="校正 X"]').setValue(22)
    await wrapper.get('[aria-label="审核理由"]').setValue('现场复尺')
    await wrapper.get('[data-test="review"]').trigger('click')
    await flushPromises()
    const original = localStorage.getItem(localStorage.key(0)!)
    expect(original).toBeTruthy()
    const retry = wrapper.findAll('button').find(b => b.text() === '原编号重试')!
    await retry.trigger('click')
    await flushPromises()
    expect(designExcelCadMatchApi.start).toHaveBeenCalledTimes(2)
    const calls = vi.mocked(designExcelCadMatchApi.start).mock.calls
    expect(calls[0]).toEqual(calls[1])
    expect(localStorage.getItem(localStorage.key(0)!)).toBe(original)
    vi.mocked(designExcelCadMatchApi.lookup).mockRejectedValueOnce(error)
    await wrapper.findAll('button').find(b => b.text() === '查回审核记录')!.trigger('click')
    await flushPromises()
    expect(localStorage.getItem(localStorage.key(0)!)).toBe(original)
    expect(wrapper.text()).toContain('审核结果尚未核实')
    vi.spyOn(window, 'confirm').mockReturnValueOnce(true)
    await wrapper.findAll('button').find(b => b.text() === '核实后结束')!.trigger('click')
    await flushPromises()
    expect(localStorage.length).toBe(0)
    wrapper.unmount()
  })

  it.each(['SOURCE_STALE', 'SUCCESSOR_EXISTS'])('查回明确未登记并拒绝 %s，核实结束时再查一次', async reason => {
    vi.mocked(designExcelCadMatchApi.get).mockResolvedValue(fullPage())
    vi.mocked(designExcelCadMatchApi.start).mockRejectedValueOnce(new Error())
    vi.mocked(designExcelCadMatchApi.lookup).mockImplementation(async (_, parentJobId, operationId) => ({
      operationId, parentJobId, reason, state: 'REJECTED', artifactPayloadSha256: 'a'.repeat(64),
    }))
    const wrapper = mount(DesignExcelCadMatchPanel, { props: editableProps, global: { plugins: [ElementPlus] } })
    await flushPromises()
    await wrapper.get('[aria-label="审核原行"]').setValue('row-1')
    await wrapper.get('[aria-label="校正 X"]').setValue(22)
    await wrapper.get('[aria-label="审核理由"]').setValue('现场复尺')
    await wrapper.get('[data-test="review"]').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('来源已变化或已有后续预览')
    expect(localStorage.length).toBe(1)
    vi.spyOn(window, 'confirm').mockReturnValueOnce(true)
    vi.mocked(designExcelCadMatchApi.lookup).mockRejectedValueOnce(new Error())
    await wrapper.findAll('button').find(b => b.text() === '核实后结束')!.trigger('click')
    await flushPromises()
    expect(designExcelCadMatchApi.lookup).toHaveBeenCalledTimes(2)
    expect(localStorage.length).toBe(1)
    wrapper.unmount()
  })

  it('隔离主机真实序列化样本逐字段核对原件与查回', () => {
    const page = fixture.page as unknown as MatchPage
    const record: PendingReview = {
      stamp: 'test-A', key: fixture.lookup.operationId, version: fixture.page.modelVersionId,
      body: fixture.request as PendingReview['body'],
      before: fixture.page.rows[0]!.values as unknown as PendingReview['before'],
    }
    const result = fixture.lookup as unknown as ReviewLookup
    expect(reviewable(page)).toBe(true)
    expect(samePreview(page, record)).toBe(true)
    expect(matchesLookup(record, result)).toBe(true)
    for (const field of ['jobId', 'modelVersionId', 'artifactPayloadSha256', 'expectedContentRevision',
      'excelSourceId', 'cadSourceId', 'cadParseJobId', 'preflightJobId', 'floorLogicalId']) {
      const bad = structuredClone(page)
      Reflect.deleteProperty(bad, field)
      expect(samePreview(bad, record), field).toBe(false)
    }
    for (const field of ['operationId', 'parentJobId', 'artifactPayloadSha256', 'jobId', 'state', 'review']) {
      const bad = structuredClone(result)
      Reflect.deleteProperty(bad, field)
      expect(matchesLookup(record, bad), field).toBe(false)
    }
    for (const field of Object.keys(result.review!)) {
      const bad = structuredClone(result)
      Reflect.deleteProperty(bad.review!, field)
      expect(matchesLookup(record, bad), field).toBe(false)
    }
    for (const group of ['before', 'after'] as const) {
      for (const field of Object.keys(result.review![group])) {
        const bad = structuredClone(result)
        Reflect.set(bad.review![group], field, '变更')
        expect(matchesLookup(record, bad), group + field).toBe(false)
      }
    }
  })
})
