import http from '../http'
import type {
  IApplySpaceWarehouseTemplateFloorRequest,
  IApplySpaceWarehouseTemplateFloorResponse,
  ICreateSpaceFloorRequest,
  ICreateSpaceFloorResponse,
  ICreateSpaceVersionRequest,
  ICreateSpaceVersionResponse,
  ICreateTenantSpaceWarehouseTemplateFromDraftRequest,
  ICreateTenantSpaceWarehouseTemplateRequest,
  ICreateTenantSpaceWarehouseTemplateResponse,
  ISpaceModelDto,
  ISpaceDraftWarehouseTemplatePreviewDto,
  ISpaceSceneFloorDto,
  ISpaceVersionCompatibilityDto,
  ISpaceVersionDto,
  ISpaceWarehouseTemplateDto,
  ISpaceWarehouseTemplateInstantiationPreviewDto,
} from '../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

const root = '/space/design/v1'

export function spaceId(value: unknown): string {
  return typeof value === 'string' && /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(value) &&
    value !== '00000000-0000-0000-0000-000000000000' ? value.toLowerCase() : ''
}

export function sameSpaceId(left: unknown, right: unknown) {
  return Boolean(spaceId(left)) && spaceId(left) === spaceId(right)
}

type VersionScope = {
  versionId?: string
  siteId?: string
  status?: string
  contentRevision?: number
} & ({ kind: 'scene' } | { kind?: 'version'; modelId?: string; creationSource?: string })

const legacySources = ['Blank', 'PublishedVersion', 'SystemTemplate', 'TenantTemplate']

function complete(value: object, fields: string[]) {
  return fields.every(field => {
    if (!Object.hasOwn(value, field)) return false
    const item = Reflect.get(value, field)
    return field === 'contentRevision'
      ? Number.isSafeInteger(item) && item >= 0
      : typeof item === 'string' && !!item.trim()
  })
}

// 只允许同一对象、同一修订的已知旧来源。场景没有来源字段，必须由兼容查询补足。
export function versionReadOnlyReason(scope: VersionScope, view?: ISpaceVersionCompatibilityDto | null): string {
  const unavailable = '只读：暂时无法核实版本，请重新加载。'
  const fields = ['versionId', 'siteId', 'status', 'contentRevision']
  if (!view || !complete(scope, fields) ||
    !complete(view, [...fields, 'modelId', 'creationSource', 'freezeState', 'compatibilityCode']) ||
    !sameSpaceId(scope.versionId, view.versionId) || !sameSpaceId(scope.siteId, view.siteId) ||
    !spaceId(view.modelId) || scope.status !== view.status || scope.contentRevision !== view.contentRevision ||
    (view.currentPublishedVersionId != null && !spaceId(view.currentPublishedVersionId))) return unavailable
  if (scope.kind !== 'scene' && (!complete(scope, ['modelId', 'creationSource']) ||
    !sameSpaceId(scope.modelId, view.modelId) || scope.creationSource !== view.creationSource)) return unavailable
  if (view.freezeState === 'Frozen' || view.compatibilityCode === 'SOURCE_VERSION_FROZEN')
    return '只读：此版本已永久冻结，请查看当前活动草稿。'
  if (view.freezeState !== 'Unfrozen' || view.frozenBindingId != null)
    return '只读：冻结记录不完整或不一致，请重新核对。'
  if (!legacySources.includes(view.creationSource))
    return '只读：当前编辑器不支持此版本来源，已保留可查看的内容。'
  if (!['Draft', 'Ready'].includes(view.status) || !Object.hasOwn(view, 'activeDraftVersionId') ||
    !sameSpaceId(view.activeDraftVersionId, scope.versionId))
    return '只读：此版本不是当前可编辑草稿，请返回项目核对。'
  return view.compatibilityCode === 'EDITABLE' ? '' : unavailable
}

export function confirmsEmptySlot(model: ISpaceModelDto, view: ISpaceVersionCompatibilityDto | null) {
  return !!view && complete(view, ['siteId', 'modelId', 'versionId', 'currentPublishedVersionId', 'status',
    'creationSource', 'contentRevision', 'freezeState', 'compatibilityCode']) &&
    sameSpaceId(view.siteId, model.siteId) && sameSpaceId(view.modelId, model.id) &&
    sameSpaceId(view.versionId, model.currentPublishedVersionId) &&
    sameSpaceId(view.versionId, view.currentPublishedVersionId) && view.activeDraftVersionId == null &&
    view.status === 'Published' && legacySources.includes(view.creationSource) &&
    view.freezeState === 'Unfrozen' && view.frozenBindingId == null && view.compatibilityCode === 'VERSION_NOT_EDITABLE'
}

export const designProjectApi = {
  getModel(siteId: string) {
    return http.get<unknown, ISpaceModelDto>(
      `${root}/sites/${encodeURIComponent(siteId)}/model`,
    )
  },

  getVersion(versionId: string) {
    return http.get<unknown, ISpaceVersionDto>(
      `${root}/versions/${encodeURIComponent(versionId)}`,
    )
  },

  getVersionCompatibility(versionId: string) {
    return http.get<unknown, ISpaceVersionCompatibilityDto>(
      `${root}/versions/${encodeURIComponent(versionId)}/compatibility`,
    )
  },

  getFloors(versionId: string) {
    return http.get<unknown, ISpaceSceneFloorDto[]>(
      `${root}/versions/${encodeURIComponent(versionId)}/floors`,
    )
  },

  createBlankVersion(
    siteId: string,
    name: string,
    idempotencyKey: string = crypto.randomUUID(),
  ) {
    return this.createVersion(
      siteId,
      {
        name,
        basedOnVersionId: undefined,
        createMode: 'Blank',
      },
      idempotencyKey,
    )
  },

  createVersion(
    siteId: string,
    request: ICreateSpaceVersionRequest,
    idempotencyKey: string = crypto.randomUUID(),
  ) {
    return http.post<unknown, ICreateSpaceVersionResponse>(
      `${root}/sites/${encodeURIComponent(siteId)}/versions`,
      request,
      {
        headers: { 'Idempotency-Key': idempotencyKey },
      },
    )
  },

  createFloor(
    versionId: string,
    request: ICreateSpaceFloorRequest,
    idempotencyKey: string = crypto.randomUUID(),
  ) {
    return http.post<unknown, ICreateSpaceFloorResponse>(
      `${root}/versions/${encodeURIComponent(versionId)}/floors`,
      request,
      {
        headers: { 'Idempotency-Key': idempotencyKey },
      },
    )
  },

  getWarehouseTemplates(scope?: 'System' | 'Tenant') {
    return http.get<unknown, ISpaceWarehouseTemplateDto[]>(
      `${root}/templates`,
      scope ? { params: { scope } } : undefined,
    )
  },

  createTenantWarehouseTemplate(
    request: ICreateTenantSpaceWarehouseTemplateRequest,
    idempotencyKey: string = crypto.randomUUID(),
  ) {
    return http.post<unknown, ICreateTenantSpaceWarehouseTemplateResponse>(
      `${root}/templates`,
      request,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    )
  },

  previewTenantWarehouseTemplateFromDraft(
    versionId: string,
    expectedContentRevision: number,
  ) {
    return http.post<unknown, ISpaceDraftWarehouseTemplatePreviewDto>(
      `${root}/versions/${encodeURIComponent(versionId)}/tenant-template-preview`,
      { expectedContentRevision },
    )
  },

  createTenantWarehouseTemplateFromDraft(
    versionId: string,
    request: ICreateTenantSpaceWarehouseTemplateFromDraftRequest,
    idempotencyKey: string = crypto.randomUUID(),
  ) {
    return http.post<unknown, ICreateTenantSpaceWarehouseTemplateResponse>(
      `${root}/versions/${encodeURIComponent(versionId)}/tenant-templates`,
      request,
      { headers: { 'Idempotency-Key': idempotencyKey } },
    )
  },

  previewWarehouseTemplate(templateId: string, templateVersionId: string) {
    return http.post<unknown, ISpaceWarehouseTemplateInstantiationPreviewDto>(
      `${root}/templates/${encodeURIComponent(templateId)}/instantiate`,
      { templateVersionId },
    )
  },

  applyWarehouseTemplateFloor(
    versionId: string,
    floorLogicalId: string,
    templateId: string,
    request: IApplySpaceWarehouseTemplateFloorRequest,
  ) {
    return http.post<unknown, IApplySpaceWarehouseTemplateFloorResponse>(
      `${root}/versions/${encodeURIComponent(versionId)}` +
        `/floors/${encodeURIComponent(floorLogicalId)}` +
        `/templates/${encodeURIComponent(templateId)}:apply`,
      request,
    )
  },
}
