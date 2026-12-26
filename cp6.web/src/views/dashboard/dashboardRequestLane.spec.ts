import { describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import { createRequestLane } from './dashboardRequestLane'

function held() {
  let resolve!: (value: string) => void
  const request = vi.fn(() => new Promise<string>(yes => { resolve = yes }))
  return { request, resolve: (value: string) => resolve(value) }
}

describe('工作台请求队列', () => {
  it('不超过并发上限，按顺序补位，失败也让出名额', async () => {
    const run = createRequestLane(2)
    const first = held(), third = held()
    const a = run(first.request)
    const b = run(() => Promise.reject(new Error('offline')))
    const c = run(third.request)
    expect(third.request).not.toHaveBeenCalled()
    await expect(b).rejects.toThrow('offline')
    await flushPromises()
    expect(third.request).toHaveBeenCalledOnce()
    first.resolve('one'); third.resolve('three')
    await expect(Promise.all([a, c])).resolves.toEqual(['one', 'three'])
  })

  it('取消运行中的请求立即让位，取消排队的请求不再发出', async () => {
    const run = createRequestLane(1)
    const running = new AbortController(), queued = new AbortController()
    const never = held(), skipped = held()
    const a = run(never.request, running.signal)
    const b = run(skipped.request, queued.signal)
    const c = run(async () => 'next')
    const rejected = [expect(a).rejects.toThrow('Aborted'), expect(b).rejects.toThrow('Aborted')]
    queued.abort(); running.abort()
    await Promise.all(rejected)
    await expect(c).resolves.toBe('next')
    expect(skipped.request).not.toHaveBeenCalled()
  })
})
