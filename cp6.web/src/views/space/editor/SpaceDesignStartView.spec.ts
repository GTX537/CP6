// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { reactive } from 'vue'
import { AUTH_EVENT } from '@/auth/identity'
import { designProjectApi } from '@/api/space/designProject'
import SpaceDesignStartView from './SpaceDesignStartView.vue'
import {
  SpaceSceneFloorDto,
  SpaceWarehouseTemplateDto,
  SpaceWarehouseTemplateInstantiationPreviewDto,
} from '../../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

const { push } = vi.hoisted(() => ({ push: vi.fn() }))
const route = reactive({ params: { siteId: 'bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0' } })
enableAutoUnmount(afterEach)

vi.mock('vue-router', () => ({
  useRoute: () => route,
  useRouter: () => ({ push }),
}))

vi.mock('@/api/http', () => ({ default: {} }))
vi.mock('@/api/space/designProject', async importActual => ({
  ...await importActual<typeof import('@/api/space/designProject')>(),
  designProjectApi: {
    getModel: vi.fn(),
    getVersion: vi.fn(),
    getVersionCompatibility: vi.fn(),
    getFloors: vi.fn(),
    createVersion: vi.fn(),
    createFloor: vi.fn(),
    getWarehouseTemplates: vi.fn(),
    previewWarehouseTemplate: vi.fn(),
  },
}))

const model = {
  id: '71ca1140-6792-4fee-ba4e-a3b85426aeaa',
  siteId: 'bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0',
  mode: 'DesignV1',
  cutoverState: 'Active',
  activeDraftVersionId: 'fccd5155-6f55-48f7-9071-0dc1ffd6a447',
  currentPublishedVersionId: '5b892cae-ff41-46e6-b186-776b5b76257d',
  rowVersion: 'rv-model',
}

const version = {
  id: 'fccd5155-6f55-48f7-9071-0dc1ffd6a447',
  modelId: '71ca1140-6792-4fee-ba4e-a3b85426aeaa',
  siteId: 'bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0',
  versionNo: 'V2',
  name: 'Blank warehouse',
  status: 'Draft',
  contentRevision: 0,
  rowVersion: 'rv-version',
  purpose: 'Production',
  creationSource: 'Blank',
  createdBy: '00000000-0000-0000-0000-000000000001',
  createdAtUtc: new Date('2026-08-15T12:00:00Z'),
  updatedAtUtc: new Date('2026-08-15T12:30:00Z'),
  openBlockingCount: 2,
}

const floor = SpaceSceneFloorDto.fromJS({
  revision: {
    revisionId: 'floor-revision-1',
    logicalId: 'floor-1',
    lifecycleState: 'Active',
    rowVersion: 'rv-floor',
  },
  siteLogicalId: 'bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0',
  level: 1,
  floorCode: 'F1',
  name: 'Ground floor',
  elevation: 0,
  height: 6000,
  boundaryJson: '[]',
  coordinateSystem: 'LOCAL_MM_Z_UP',
  underlayOffsetX: 0,
  underlayOffsetY: 0,
  underlayRotationZ: 0,
  revisionNumber: 0,
})

const warehouseTemplate = SpaceWarehouseTemplateDto.fromJS({
  id: 'template-1',
  scope: 'System',
  templateCode: 'SPACE-STANDARD-01',
  name: 'CP6 标准货架仓',
  description: 'Standard warehouse',
  status: 'Active',
  latestVersion: {
    id: 'template-version-1',
    versionNo: 1,
    schemaVersion: 1,
    contentHash: 'a'.repeat(64),
    status: 'Ready',
    counts: { floors: 2, zones: 7, aisles: 20, racks: 500, locations: 10_000 },
  },
})

const warehouseTemplatePreview = SpaceWarehouseTemplateInstantiationPreviewDto.fromJS({
  schemaVersion: 1,
  templateId: 'template-1',
  templateVersionId: 'template-version-1',
  templateContentHash: 'a'.repeat(64),
  proposalHash: 'b'.repeat(64),
  counts: { floors: 2, zones: 7, aisles: 20, racks: 500, locations: 10_000 },
  floors: [],
  zones: [],
  aisles: [],
  racks: [],
  writesDraft: false,
})

const compatibility = {
  versionId: version.id, siteId: version.siteId, modelId: version.modelId, status: version.status,
  creationSource: version.creationSource, contentRevision: version.contentRevision,
  activeDraftVersionId: version.id, currentPublishedVersionId: model.currentPublishedVersionId,
  freezeState: 'Unfrozen', compatibilityCode: 'EDITABLE',
}

describe('SpaceDesignStartView', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    route.params.siteId = model.siteId
    vi.mocked(designProjectApi.getVersionCompatibility).mockImplementation(async id =>
      id === model.currentPublishedVersionId
        ? { ...compatibility, versionId: id, activeDraftVersionId: undefined, status: 'Published',
          compatibilityCode: 'VERSION_NOT_EDITABLE' }
        : compatibility)
    Object.defineProperty(window, 'innerWidth', { value: 1440, configurable: true })
    vi.mocked(designProjectApi.getModel).mockResolvedValue(model)
    vi.mocked(designProjectApi.getVersion).mockResolvedValue(version)
    vi.mocked(designProjectApi.getFloors).mockResolvedValue([floor])
    vi.mocked(designProjectApi.getWarehouseTemplates)
      .mockResolvedValue([warehouseTemplate])
    vi.mocked(designProjectApi.previewWarehouseTemplate)
      .mockResolvedValue(warehouseTemplatePreview)
  })

  it.each(['FrozenSourceVersion', 'SourceStopSuccessor', 'Unknown'])('保留 %s 的可见楼层并禁用新增', async source => {
    vi.mocked(designProjectApi.getVersion).mockResolvedValue({ ...version, creationSource: source })
    vi.mocked(designProjectApi.getVersionCompatibility).mockResolvedValue({ ...compatibility, creationSource: source })
    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()
    expect(wrapper.text()).toContain('只读')
    expect(wrapper.text()).toContain('Ground floor')
    const add = wrapper.get('.section-heading button')
    expect(add.attributes('disabled')).toBeDefined()
    await add.trigger('click')
    expect(wrapper.find('[data-testid="create-floor"]').exists()).toBe(false)
    expect(designProjectApi.createVersion).not.toHaveBeenCalled()
    expect(designProjectApi.createFloor).not.toHaveBeenCalled()
  })

  it('读取失败保留有权内容，重试时不能从缺失的草稿推断空槽', async () => {
    vi.mocked(designProjectApi.getVersionCompatibility).mockRejectedValueOnce(new Error('模拟读取失败'))
    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()
    expect(wrapper.text()).toContain('只读')
    expect(wrapper.text()).toContain('Ground floor')
    vi.mocked(designProjectApi.getVersion).mockRejectedValueOnce(new Error('模拟失效'))
    await wrapper.get('[data-testid="retry-compatibility"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-testid="create-draft"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="create-floor"]').exists()).toBe(false)
    expect(designProjectApi.createVersion).not.toHaveBeenCalled()
  })

  it.each([true, false])('换站和换身份后丢弃旧回包，旧请求成功为 %s', async success => {
    let settle!: () => void
    vi.mocked(designProjectApi.getVersionCompatibility).mockReturnValueOnce(new Promise((resolve, reject) => {
      settle = () => success ? resolve(compatibility) : reject(new Error('旧站点失败'))
    }))
    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()
    expect(wrapper.find('[data-testid="create-draft"]').exists()).toBe(false)
    const next = crypto.randomUUID()
    vi.mocked(designProjectApi.getModel).mockResolvedValue({ ...model, siteId: next })
    vi.mocked(designProjectApi.getVersion).mockResolvedValue({ ...version, siteId: next, name: '新站点草稿' })
    vi.mocked(designProjectApi.getVersionCompatibility).mockResolvedValue({ ...compatibility, siteId: next, freezeState: 'Frozen' })
    route.params.siteId = next
    await flushPromises()
    expect(wrapper.text()).toContain('新站点草稿')
    window.dispatchEvent(new Event(AUTH_EVENT))
    await flushPromises()
    settle()
    await flushPromises()
    expect(wrapper.text()).toContain('新站点草稿')
    expect(wrapper.text()).toContain('只读')
    expect(wrapper.text()).not.toContain('旧站点失败')
    expect(wrapper.get('.section-heading button').attributes('disabled')).toBeDefined()
    expect(designProjectApi.getModel).toHaveBeenCalledTimes(3)
  })

  it('未证实空槽时不能从旧发布指针建稿', async () => {
    vi.mocked(designProjectApi.getModel).mockResolvedValue({ ...model, activeDraftVersionId: undefined })
    vi.mocked(designProjectApi.getVersionCompatibility).mockResolvedValue(compatibility)
    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()
    expect(wrapper.text()).toContain('只读')
    expect(wrapper.find('[data-testid="create-draft"]').exists()).toBe(false)
    expect(designProjectApi.createVersion).not.toHaveBeenCalled()
  })

  it('新增楼层前冻结时同步更新版本摘要，不使用旧修订提交', async () => {
    vi.mocked(designProjectApi.getFloors).mockResolvedValue([])
    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()
    expect(wrapper.text()).toContain('未冻结')
    vi.mocked(designProjectApi.getVersionCompatibility).mockResolvedValue({
      ...compatibility, freezeState: 'Frozen', compatibilityCode: 'SOURCE_VERSION_FROZEN',
      activeDraftVersionId: undefined, frozenBindingId: crypto.randomUUID(),
    })
    for (const [key, value] of Object.entries({
      code: 'F1', name: '地面层', level: '1', elevation: '0', height: '6000', width: '120000', depth: '80000',
    })) await wrapper.get(`[data-testid="floor-${key}"]`).setValue(value)
    await wrapper.get('[data-testid="create-floor"]').trigger('submit')
    await flushPromises()
    expect(designProjectApi.createFloor).not.toHaveBeenCalled()
    expect(wrapper.text()).toContain('只读')
    expect(wrapper.text()).not.toContain('未冻结')
    expect(wrapper.text()).not.toContain(version.id)
    expect(push).not.toHaveBeenCalled()
  })

  it('lists the active Draft floors and opens the selected floor', async () => {
    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()

    expect(designProjectApi.getModel).toHaveBeenCalledWith('bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0')
    expect(designProjectApi.getVersion).toHaveBeenCalledWith('fccd5155-6f55-48f7-9071-0dc1ffd6a447')
    expect(wrapper.text()).toContain('Blank warehouse')
    expect(wrapper.text()).toContain('F1 · Ground floor')
    expect(wrapper.text()).toContain('空白')
    expect(wrapper.text()).toContain('00000000-0000-0000-0000-000000000001')
    expect(wrapper.text()).toContain('Blocking')
    expect(wrapper.text()).toContain('2')

    await wrapper.get('[data-floor-id="floor-1"]').trigger('click')
    expect(push).toHaveBeenCalledWith({
      name: 'space-design-underlay',
      params: { versionId: 'fccd5155-6f55-48f7-9071-0dc1ffd6a447', floorLogicalId: 'floor-1' },
    })
  })

  it('creates a Blank Draft then requires explicit floor measurements', async () => {
    vi.mocked(designProjectApi.getModel).mockResolvedValue({
      ...model,
      activeDraftVersionId: undefined,
    })
    vi.mocked(designProjectApi.getVersion).mockResolvedValue(version)
    vi.mocked(designProjectApi.getFloors).mockResolvedValue([])
    vi.mocked(designProjectApi.createVersion).mockResolvedValue({
      id: 'fccd5155-6f55-48f7-9071-0dc1ffd6a447',
      siteId: 'bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0',
      versionNo: 'V2',
      status: 'Draft',
      rowVersion: 'rv-version',
      jobId: 'job-1',
      jobStatusUrl: '/jobs/job-1',
      idempotentReplay: false,
    })
    vi.mocked(designProjectApi.createFloor).mockResolvedValue({
      floor,
      versionContentRevision: 1,
      idempotentReplay: false,
    })

    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()
    await wrapper.get('[data-testid="draft-name"]').setValue('Blank warehouse')
    await wrapper.get('[data-testid="create-draft"]').trigger('submit')
    await flushPromises()

    await wrapper.get('[data-testid="floor-code"]').setValue('F1')
    await wrapper.get('[data-testid="floor-name"]').setValue('Ground floor')
    await wrapper.get('[data-testid="floor-level"]').setValue('1')
    await wrapper.get('[data-testid="floor-elevation"]').setValue('0')
    await wrapper.get('[data-testid="floor-height"]').setValue('6000')
    await wrapper.get('[data-testid="floor-width"]').setValue('120000')
    await wrapper.get('[data-testid="floor-depth"]').setValue('80000')
    await wrapper.get('[data-testid="create-floor"]').trigger('submit')
    await flushPromises()

    expect(designProjectApi.createVersion).toHaveBeenCalledWith(
      'bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0',
      {
        name: 'Blank warehouse',
        basedOnVersionId: undefined,
        createMode: 'Blank',
        templateId: undefined,
        templateVersionId: undefined,
        templateProposalHash: undefined,
      },
    )
    expect(designProjectApi.createFloor).toHaveBeenCalledWith(
      'fccd5155-6f55-48f7-9071-0dc1ffd6a447',
      {
        floorCode: 'F1',
        name: 'Ground floor',
        level: 1,
        elevation: 0,
        height: 6000,
        expectedContentRevision: 0,
        width: 120000,
        depth: 80000,
      },
    )
    expect(push).toHaveBeenCalledWith({
      name: 'space-design-underlay',
      params: { versionId: 'fccd5155-6f55-48f7-9071-0dc1ffd6a447', floorLogicalId: 'floor-1' },
    })
  })

  it('keeps creation read-only below 1280 pixels', async () => {
    Object.defineProperty(window, 'innerWidth', { value: 1024, configurable: true })
    vi.mocked(designProjectApi.getModel).mockResolvedValue({
      ...model,
      activeDraftVersionId: undefined,
    })

    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()

    expect(wrapper.find('[data-testid="narrow-notice"]').exists()).toBe(true)
    expect(wrapper.get('[data-testid="create-draft"]').attributes('disabled'))
      .toBeDefined()
  })

  it('previews a system warehouse template without writing a Draft', async () => {
    vi.mocked(designProjectApi.getModel).mockResolvedValue({
      ...model,
      activeDraftVersionId: undefined,
    })

    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()

    expect(wrapper.text()).toContain('CP6 标准货架仓')
    await wrapper.get('[data-template-id="template-1"]').trigger('click')
    await flushPromises()

    expect(designProjectApi.previewWarehouseTemplate).toHaveBeenCalledWith(
      'template-1',
      'template-version-1',
    )
    expect(wrapper.text()).toContain('预览已密封，未写入 Draft')
    expect(wrapper.text()).toContain('10000 库位')
    expect(wrapper.text()).toContain('b'.repeat(64))
  })

  it('creates a complete Draft from the sealed system template mode', async () => {
    vi.mocked(designProjectApi.getModel).mockResolvedValue({
      ...model,
      activeDraftVersionId: undefined,
    })
    vi.mocked(designProjectApi.createVersion).mockResolvedValue({
      id: 'fccd5155-6f55-48f7-9071-0dc1ffd6a447',
      siteId: 'bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0',
      versionNo: 'V2',
      status: 'Draft',
      rowVersion: 'rv-version',
      jobId: 'job-1',
      jobStatusUrl: '/jobs/job-1',
      idempotentReplay: false,
    })

    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()
    await wrapper.get('[data-testid="create-mode"]').setValue('SystemTemplate')
    await wrapper.get('[data-testid="create-template-select"]').setValue('template-1')
    await wrapper.get('[data-testid="seal-create-template"]').trigger('click')
    await flushPromises()
    await wrapper.get('[data-testid="draft-name"]').setValue('System warehouse')
    await wrapper.get('[data-testid="create-draft"]').trigger('submit')
    await flushPromises()

    expect(designProjectApi.createVersion).toHaveBeenCalledWith(
      'bbbe040e-6e7f-4a67-9b60-d8efcf9e9ae0',
      {
        name: 'System warehouse',
        basedOnVersionId: undefined,
        createMode: 'SystemTemplate',
        templateId: 'template-1',
        templateVersionId: 'template-version-1',
        templateProposalHash: 'b'.repeat(64),
      },
    )
  })

  it('keeps Blank creation available when the template catalog fails', async () => {
    vi.mocked(designProjectApi.getModel).mockResolvedValue({
      ...model,
      activeDraftVersionId: undefined,
    })
    vi.mocked(designProjectApi.getWarehouseTemplates)
      .mockRejectedValue(new Error('catalog unavailable'))

    const wrapper = mount(SpaceDesignStartView)
    await flushPromises()

    expect(wrapper.text()).toContain('模板目录暂不可用')
    expect(wrapper.text()).toContain('空白 Draft 创建仍可继续')
    expect(wrapper.get('[data-testid="create-draft"]').attributes('disabled'))
      .toBeUndefined()
  })
})
