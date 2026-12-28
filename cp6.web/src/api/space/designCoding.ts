import http from '@/api/http'
import type { AxiosRequestConfig } from 'axios'
import type { MasterProposal, MasterRequest, PendingCommand } from '@/modules/space-design/coding/masterCommand'
import type {
  IApplySpaceLocationCodesRequest,
  IApplySpaceLocationCodesResponse,
  IPreviewSpaceLocationCodesRequest,
  IPreviewSpaceLocationCodesResponse,
} from '../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

const root = '/space/design/v1'
const options: AxiosRequestConfig = {
  transformResponse: [(data: string, headers) => {
    if (!String(headers['cache-control'] ?? '').split(',').some(value => value.trim().toLowerCase() === 'no-store'))
      throw new Error('命令响应缺少禁止缓存标记')
    return JSON.parse(data)
  }],
}
type Scope = Pick<PendingCommand, 'version' | 'floor'>
// 404 只是核对的中间结果，交由恢复流程统一提示。
const lookupOptions = { ...options, handleErrorLocally: true }
const path = ({ version, floor }: Scope) => `${root}/versions/${version}/floors/${floor}`

export const masterApi = {
  preview(scope: Scope, request: MasterRequest) {
    return http.post<unknown, MasterProposal>(path(scope) + '/master-commands:preview', request, options)
  },
  post(scope: Scope, kind: PendingCommand['kind'], body: PendingCommand['body']) {
    return http.post<unknown, unknown>(path(scope) + (kind === 'coding' ? '/location-codes:apply' : '/master-commands:apply'), body, options)
  },
  get(scope: Scope, batch: string) {
    return http.get<unknown, unknown>(path(scope) + '/command-batches/' + batch, lookupOptions)
  },
  context(scope: Scope) {
    return http.get<unknown, unknown>(path(scope) + '/command-batches/context', lookupOptions)
  },
  resolve(scope: Scope, batch: string, body: PendingCommand['body']) {
    const input = 'mode' in body ? { coding: body } : { master: body }
    return http.post<unknown, unknown>(path(scope) + '/command-batches/' + batch + '/registration', input, lookupOptions)
  },
}

export type LocationCodingEnvelope = IApplySpaceLocationCodesRequest

export const designCodingApi = {
  preview(
    versionId: string,
    floorLogicalId: string,
    request: IPreviewSpaceLocationCodesRequest,
  ) {
    return http.post<unknown, IPreviewSpaceLocationCodesResponse>(
      `${root}/versions/${versionId}/floors/${floorLogicalId}/location-codes:preview`,
      request,
      options,
    )
  },

  createEnvelope(
    preview: IPreviewSpaceLocationCodesResponse,
    clientInstanceId: string,
    leaseId: string,
  ): LocationCodingEnvelope {
    return {
      schemaVersion: 1,
      commandBatchId: crypto.randomUUID(),
      clientInstanceId,
      leaseId,
      mode: preview.mode,
      scopeZoneLogicalId: preview.scopeZoneLogicalId,
      expectedFloorRevision: preview.baseFloorRevision,
      expectedContentRevision: preview.baseContentRevision,
      proposalHash: preview.proposalHash,
    }
  },

  apply(
    versionId: string,
    floorLogicalId: string,
    envelope: LocationCodingEnvelope,
  ) {
    return http.post<unknown, IApplySpaceLocationCodesResponse>(
      `${root}/versions/${versionId}/floors/${floorLogicalId}/location-codes:apply`,
      envelope,
      options,
    )
  },
}
