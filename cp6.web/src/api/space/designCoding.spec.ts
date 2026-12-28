import { beforeEach, describe, expect, it, vi } from 'vitest'
import http from '@/api/http'
import { designCodingApi, masterApi } from './designCoding'

vi.mock('@/api/http', () => ({
  default: { post: vi.fn(), get: vi.fn() },
}))

describe('designCodingApi', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    vi.mocked(http.post).mockResolvedValue({})
  })

  it('查回与登记核对分别绑定原批次，由页面解释 404 并检查禁止缓存标记', async () => {
    const scope = { version: 'v1', floor: 'f1' }
    await masterApi.get(scope, 'b1')
    await masterApi.context(scope)
    const body = { schemaVersion: 1, commandBatchId: 'b1', leaseId: 'l1', clientInstanceId: 'c1',
      mode: 'rebuild', expectedFloorRevision: 1, expectedContentRevision: 2, proposalHash: 'a'.repeat(64) }
    await masterApi.resolve(scope, 'b1', body)
    const base = '/space/design/v1/versions/v1/floors/f1/command-batches/b1'
    expect(vi.mocked(http.get).mock.calls.map(([url]) => url)).toEqual([base, base.replace('b1', 'context')])
    expect(http.post).toHaveBeenCalledWith(base + '/registration', { coding: body }, expect.any(Object))
    for (const config of [...vi.mocked(http.get).mock.calls.map(x => x[1]), vi.mocked(http.post).mock.calls[0]?.[2]]) {
      expect(config).toMatchObject({ handleErrorLocally: true })
      if (!Array.isArray(config?.transformResponse)) throw new Error('没有响应检查')
      const parse = config.transformResponse[0] as (data: string, headers: object, status: number) => unknown
      for (const status of [200, 400, 403, 404, 409, 422, 500, 503]) {
        expect(() => parse('{}', {}, status)).toThrow()
        expect(parse('{}', { 'cache-control': 'no-store' }, status)).toEqual({})
      }
    }
  })

  it('previews without an edit lease and binds both revision fences', async () => {
    await designCodingApi.preview('version-1', 'floor-1', {
      schemaVersion: 1,
      mode: 'fill-empty',
      expectedFloorRevision: 7,
      expectedContentRevision: 12,
    })

    expect(http.post).toHaveBeenCalledWith(
      '/space/design/v1/versions/version-1/floors/floor-1/location-codes:preview',
      {
        schemaVersion: 1,
        mode: 'fill-empty',
        expectedFloorRevision: 7,
        expectedContentRevision: 12,
      },
      expect.objectContaining({ transformResponse: expect.any(Array) }),
    )
  })

  it.each([200, 400, 404, 409, 422, 503])('所有状态均须返回禁止缓存标记 %s', async status => {
    await designCodingApi.preview('version-1', 'floor-1', {
      schemaVersion: 1, mode: 'fill-empty', expectedFloorRevision: 7, expectedContentRevision: 12,
    })
    const transforms = vi.mocked(http.post).mock.calls[0]?.[2]?.transformResponse
    if (!Array.isArray(transforms)) throw new Error('没有响应检查')
    const parse = transforms[0] as (data: string, headers: object, status: number) => unknown
    expect(() => parse('{}', {}, status)).toThrow()
    expect(parse('{}', { 'cache-control': 'private, no-store' }, status)).toEqual({})
  })

  it('reuses the same proposal and command batch for an idempotent retry', async () => {
    const envelope = designCodingApi.createEnvelope({
      schemaVersion: 1,
      modelVersionId: 'version-1',
      floorLogicalId: 'floor-1',
      mode: 'rebuild',
      scopeZoneLogicalId: 'zone-1',
      baseFloorRevision: 7,
      baseContentRevision: 12,
      proposalHash: 'a'.repeat(64),
      ruleSetHash: 'b'.repeat(64),
      changedCount: 2,
      unchangedCount: 0,
      protectedCount: 1,
      rules: [],
      items: [],
    }, 'client-1', 'lease-1')

    await designCodingApi.apply('version-1', 'floor-1', envelope)
    await designCodingApi.apply('version-1', 'floor-1', envelope)

    expect(envelope).toMatchObject({
      clientInstanceId: 'client-1',
      leaseId: 'lease-1',
      mode: 'rebuild',
      scopeZoneLogicalId: 'zone-1',
      expectedFloorRevision: 7,
      expectedContentRevision: 12,
      proposalHash: 'a'.repeat(64),
    })
    expect(envelope.commandBatchId).toBeTruthy()
    expect(vi.mocked(http.post).mock.calls[0]?.[1]).toBe(envelope)
    expect(vi.mocked(http.post).mock.calls[1]?.[1]).toBe(envelope)
  })
})
