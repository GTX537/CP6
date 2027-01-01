import { beforeEach, describe, expect, it, vi } from 'vitest'
import http from '../http'
import { designProjectApi, versionReadOnlyReason } from './designProject'

vi.mock('../http', () => ({
  default: {
    get: vi.fn(),
    post: vi.fn(),
  },
}))

describe('designProjectApi', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })

  it('只读查询按版本编码，不发送创建或租约请求', async () => {
    await designProjectApi.getVersionCompatibility('version/1')
    expect(http.get).toHaveBeenCalledWith('/space/design/v1/versions/version%2F1/compatibility')
    expect(http.post).not.toHaveBeenCalled()
  })

  it('逐项核对旧来源、身份和修订，缺字段与新来源均只读', () => {
    const siteId = crypto.randomUUID()
    const versionId = crypto.randomUUID()
    const modelId = crypto.randomUUID()
    const scope = { siteId, modelId, versionId, contentRevision: 0, status: 'Draft', creationSource: 'Blank' }
    const view = { ...scope, versionId: versionId.toUpperCase(), activeDraftVersionId: versionId,
      compatibilityCode: 'EDITABLE', freezeState: 'Unfrozen' }
    for (const source of ['Blank', 'PublishedVersion', 'SystemTemplate', 'TenantTemplate']) {
      expect(versionReadOnlyReason({ ...scope, creationSource: source }, { ...view, creationSource: source })).toBe('')
    }
    for (const source of ['FrozenSourceVersion', 'SourceStopSuccessor', 'Other', '']) {
      expect(versionReadOnlyReason({ ...scope, creationSource: source }, { ...view, creationSource: source })).toContain('只读')
    }
    for (const key of Object.keys(scope)) {
      const missing = { ...view }
      Reflect.deleteProperty(missing, key)
      const incomplete = { ...scope }
      Reflect.deleteProperty(incomplete, key)
      expect(versionReadOnlyReason(scope, missing)).toContain('只读')
      expect(versionReadOnlyReason(incomplete, missing)).toContain('只读')
      expect(versionReadOnlyReason(incomplete, view)).toContain('只读')
    }
    for (const bad of [{ activeDraftVersionId: crypto.randomUUID() }, { siteId: crypto.randomUUID() },
      { contentRevision: 1 }, { contentRevision: NaN }, { compatibilityCode: 'UNKNOWN' },
      { freezeState: 'Unknown' }, { frozenBindingId: crypto.randomUUID() }, { creationSource: 'TenantTemplate' }]) {
      expect(versionReadOnlyReason(scope, { ...view, ...bad })).toContain('只读')
    }
  })

  it('loads the active design project and its floors', async () => {
    vi.mocked(http.get).mockResolvedValue({} as never)

    await designProjectApi.getModel('site/1')
    await designProjectApi.getVersion('version/1')
    await designProjectApi.getFloors('version/1')

    expect(http.get).toHaveBeenNthCalledWith(
      1,
      '/space/design/v1/sites/site%2F1/model',
    )
    expect(http.get).toHaveBeenNthCalledWith(
      2,
      '/space/design/v1/versions/version%2F1',
    )
    expect(http.get).toHaveBeenNthCalledWith(
      3,
      '/space/design/v1/versions/version%2F1/floors',
    )
  })

  it('creates an explicit blank version and floor with idempotency fences', async () => {
    vi.mocked(http.post).mockResolvedValue({} as never)

    await designProjectApi.createBlankVersion(
      'site-1',
      'Blank warehouse',
      'version-key',
    )
    await designProjectApi.createFloor(
      'version-1',
      {
        floorCode: 'F1',
        name: 'Ground floor',
        level: 1,
        elevation: 0,
        height: 6000,
        expectedContentRevision: 0,
      },
      'floor-key',
    )

    expect(http.post).toHaveBeenNthCalledWith(
      1,
      '/space/design/v1/sites/site-1/versions',
      {
        name: 'Blank warehouse',
        basedOnVersionId: undefined,
        createMode: 'Blank',
      },
      { headers: { 'Idempotency-Key': 'version-key' } },
    )
    expect(http.post).toHaveBeenNthCalledWith(
      2,
      '/space/design/v1/versions/version-1/floors',
      {
        floorCode: 'F1',
        name: 'Ground floor',
        level: 1,
        elevation: 0,
        height: 6000,
        expectedContentRevision: 0,
      },
      { headers: { 'Idempotency-Key': 'floor-key' } },
    )
  })

  it('creates a Draft from a sealed tenant template provenance', async () => {
    vi.mocked(http.post).mockResolvedValue({} as never)

    await designProjectApi.createVersion(
      'site-1',
      {
        name: 'Tenant warehouse',
        createMode: 'TenantTemplate',
        templateId: 'template-1',
        templateVersionId: 'template-version-1',
        templateProposalHash: 'a'.repeat(64),
      },
      'template-version-key',
    )

    expect(http.post).toHaveBeenCalledWith(
      '/space/design/v1/sites/site-1/versions',
      {
        name: 'Tenant warehouse',
        createMode: 'TenantTemplate',
        templateId: 'template-1',
        templateVersionId: 'template-version-1',
        templateProposalHash: 'a'.repeat(64),
      },
      { headers: { 'Idempotency-Key': 'template-version-key' } },
    )
  })

  it('loads and previews the immutable warehouse template catalog', async () => {
    vi.mocked(http.get).mockResolvedValue({} as never)
    vi.mocked(http.post).mockResolvedValue({} as never)

    await designProjectApi.getWarehouseTemplates('System')
    await designProjectApi.previewWarehouseTemplate(
      'template/1',
      'version-1',
    )

    expect(http.get).toHaveBeenCalledWith(
      '/space/design/v1/templates',
      { params: { scope: 'System' } },
    )
    expect(http.post).toHaveBeenCalledWith(
      '/space/design/v1/templates/template%2F1/instantiate',
      { templateVersionId: 'version-1' },
    )
  })

  it('creates a tenant warehouse template with an idempotency key', async () => {
    vi.mocked(http.post).mockResolvedValue({} as never)
    const request = {
      templateCode: 'PRIVATE-01',
      name: 'Private warehouse',
      schemaVersion: 1,
      floors: [],
      zones: [],
      aisles: [],
      racks: [],
    }

    await designProjectApi.createTenantWarehouseTemplate(
      request,
      'tenant-template-key',
    )

    expect(http.post).toHaveBeenCalledWith(
      '/space/design/v1/templates',
      request,
      { headers: { 'Idempotency-Key': 'tenant-template-key' } },
    )
  })

  it('previews and creates a tenant template from the current Draft fence', async () => {
    vi.mocked(http.post).mockResolvedValue({} as never)

    await designProjectApi.previewTenantWarehouseTemplateFromDraft('version/1', 7)
    await designProjectApi.createTenantWarehouseTemplateFromDraft(
      'version/1',
      {
        templateCode: 'DRAFT-01',
        name: 'Draft template',
        expectedContentRevision: 7,
        proposalHash: 'b'.repeat(64),
      },
      'draft-template-key',
    )

    expect(http.post).toHaveBeenNthCalledWith(
      1,
      '/space/design/v1/versions/version%2F1/tenant-template-preview',
      { expectedContentRevision: 7 },
    )
    expect(http.post).toHaveBeenNthCalledWith(
      2,
      '/space/design/v1/versions/version%2F1/tenant-templates',
      {
        templateCode: 'DRAFT-01',
        name: 'Draft template',
        expectedContentRevision: 7,
        proposalHash: 'b'.repeat(64),
      },
      { headers: { 'Idempotency-Key': 'draft-template-key' } },
    )
  })

  it('applies one sealed template floor to a leased Draft floor', async () => {
    vi.mocked(http.post).mockResolvedValue({} as never)
    const request = {
      schemaVersion: 1,
      siteId: 'site-1',
      templateVersionId: 'template-version-1',
      proposalHash: 'a'.repeat(64),
      templateFloorKey: 'F1',
      commandBatchId: 'batch-1',
      clientInstanceId: 'client-1',
      leaseId: 'lease-1',
      expectedFloorRevision: 2,
      expectedContentRevision: 3,
    }

    await designProjectApi.applyWarehouseTemplateFloor(
      'version/1',
      'floor/1',
      'template/1',
      request,
    )

    expect(http.post).toHaveBeenCalledWith(
      '/space/design/v1/versions/version%2F1/floors/floor%2F1/' +
        'templates/template%2F1:apply',
      request,
    )
  })
})
