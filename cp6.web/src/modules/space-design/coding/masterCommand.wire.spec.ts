// @vitest-environment jsdom
import { describe, expect, it } from 'vitest'
import { checkMaster, matchesResult, type MasterRequest, type PendingCommand } from './masterCommand'
import samples from './masterCommand.wire.json'

// 取自隔离 PostgreSQL 的 11 份合法预览。直接答复与原键查回正文逐字节相同，只保留一份。
describe('图元和布局的实际命令答复', () => {
  it.each(samples)('$name', ({ request, preview, result }) => {
    const scope = { version: preview.modelVersionId, floor: preview.floorLogicalId }
    const input = request as unknown as MasterRequest
    expect(checkMaster(scope, input, preview)).toBe(true)
    expect(checkMaster(scope, input, { ...preview, publishedLocationCount: null })).toBe(false)
    for (const change of preview.changes) {
      const changes = preview.changes.map(x => x === change ? { ...x, published: undefined } : x)
      expect(checkMaster(scope, input, { ...preview, changes })).toBe(false)
    }
    const pending: PendingCommand = { ...scope, stamp: '模拟身份', kind: 'master', phase: 'UNKNOWN',
      body: { ...input, proposalHash: preview.proposalHash }, expected: preview.expected }
    expect(matchesResult(pending, result)).toBe(true)
    expect(matchesResult(pending, { ...result, idempotentReplay: true })).toBe(true)
    expect(matchesResult(pending, { ...result, commandBatchId: undefined })).toBe(false)
  })
})
