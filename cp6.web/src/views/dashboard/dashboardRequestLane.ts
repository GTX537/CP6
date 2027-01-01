type Task = () => void

/**
 * 限制工作台同时发出的读取数。
 * 后端按会话串行核对授权，同时发出十几个请求只会互相等待，并触发客户端 10 秒超时。
 * 排队期间不计入请求超时；signal 取消后立即让出名额，未发出的请求不再发出。
 */
export function createRequestLane(limit: number) {
  const waiting: Task[] = []
  let running = 0

  function next() {
    while (running < limit && waiting.length) {
      running++
      waiting.shift()!()
    }
  }

  return function run<T>(request: () => Promise<T>, signal?: AbortSignal): Promise<T> {
    return new Promise<T>((resolve, reject) => {
      let started = false
      let released = false
      const release = () => {
        if (released) return
        released = true
        signal?.removeEventListener('abort', cancel)
        if (started) { running--; next() }
      }
      const cancel = () => {
        const index = waiting.indexOf(start)
        if (index >= 0) waiting.splice(index, 1)
        release()
        reject(new DOMException('Aborted', 'AbortError'))
      }
      const start = () => {
        started = true
        // 有名额时同步发出，与直接调用的时序一致；同步异常也按失败处理。
        new Promise<T>(settle => settle(request())).then(resolve, reject).finally(release)
      }
      if (signal?.aborted) return cancel()
      signal?.addEventListener('abort', cancel)
      waiting.push(start)
      next()
    })
  }
}

/** 指标卡与经营图表共用同一队列。 */
export const dashboardLane = createRequestLane(3)
