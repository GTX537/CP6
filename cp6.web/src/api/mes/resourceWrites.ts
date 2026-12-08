import http from '../http'
import type { ResourceReference, ResourceResult } from './resourceSources'

export interface ResourceWriteDetail {
  resource: ResourceReference
  writeToken: string
  axes: { master: string; capability: string; assignment: string; control: string }
  lifecycle: string
  currentWorkCenterId: string | null
  siteId: string | null
  masterName: string | null
  capabilities: Array<{ key: string; valueKind: 'DECIMAL' | 'ENUM'; decimalValue?: string; enumValue?: string }> | null
  allowedActions: { editMaster: boolean }
}

export interface ResourceNamePatch { name: string }
export interface ResourceMasterOperation {
  operationId: string
  resourceId: string
  kind: 'MACHINE' | 'WORK_CENTER'
  state: 'COMMITTED' | 'CLOSED'
  result?: ResourceResult | null
}

export function machineResourceWrites(id: string) {
  const root = `/mes/res/v1/machines/${encodeURIComponent(id)}`
  const localErrors = { handleErrorLocally: true, headers: {} }
  return {
    read: () => http.get<unknown, ResourceWriteDetail>(root, localErrors),
    patch: (operationId: string, condition: string, body: ResourceNamePatch) =>
      http.patch<unknown, ResourceResult>(root, body, {
        ...localErrors,
        headers: { 'X-Command-Id': operationId, 'X-Resource-Write-Token': condition },
      }),
    result: (operationId: string) =>
      http.get<unknown, ResourceMasterOperation>(`${root}/commands/${encodeURIComponent(operationId)}`, localErrors),
    close: (operationId: string) =>
      http.post<unknown, ResourceMasterOperation>(`${root}/commands/${encodeURIComponent(operationId)}/close`, undefined, localErrors),
  }
}
