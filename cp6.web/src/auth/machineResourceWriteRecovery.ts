export const MACHINE_RESOURCE_WRITE_PREFIX = 'cp6-machine-resource-write-v1:'
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const empty = '00000000-0000-0000-0000-000000000000'

export function resourceUuid(value: unknown): string | null {
  return typeof value === 'string' && uuid.test(value) && value !== empty ? value.toLowerCase() : null
}

export function matchResourceWriteReceipt(value: unknown, operation: unknown, resource: unknown): boolean {
  const expectedOperation = resourceUuid(operation)
  const expectedResource = resourceUuid(resource)
  if (!expectedOperation || !expectedResource || value == null || typeof value !== 'object') return false
  const result = value as Record<string, unknown>
  return ['operationId', 'objectId', 'kind', 'version', 'digest', 'changed'].every(key => Object.hasOwn(result, key)) &&
    resourceUuid(result.operationId) === expectedOperation && resourceUuid(result.objectId) === expectedResource &&
    result.kind === 'MACHINE' && typeof result.version === 'string' && /^[1-9]\d*$/.test(result.version) &&
    typeof result.digest === 'string' && /^[0-9a-f]{64}$/.test(result.digest) && typeof result.changed === 'boolean'
}

export function resourceWriteOperationState(value: unknown, operation: unknown, resource: unknown): 'COMMITTED' | 'CLOSED' | null {
  const expectedOperation = resourceUuid(operation)
  const expectedResource = resourceUuid(resource)
  if (!expectedOperation || !expectedResource || value == null || typeof value !== 'object') return null
  const observed = value as Record<string, unknown>
  if (!['operationId', 'resourceId', 'kind', 'state'].every(key => Object.hasOwn(observed, key)) ||
    resourceUuid(observed.operationId) !== expectedOperation || resourceUuid(observed.resourceId) !== expectedResource ||
    observed.kind !== 'MACHINE') return null
  if (observed.state === 'CLOSED' && observed.result == null) return 'CLOSED'
  if (observed.state === 'COMMITTED' && Object.hasOwn(observed, 'result') &&
    matchResourceWriteReceipt(observed.result, expectedOperation, expectedResource)) return 'COMMITTED'
  return null
}
