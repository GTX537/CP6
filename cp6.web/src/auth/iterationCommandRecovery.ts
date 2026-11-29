import { definitiveRejection } from './definitiveRejection'

// 调用方持有该租户、主体的浏览器写锁。只清理本次登记且已获确定性拒绝的原键。
export async function sendIterationCommand<T>(key: string, original: { operationId: string }, check: () => void,
  write: (id: string) => Promise<T>) {
  check()
  const saved = JSON.stringify(original)
  localStorage.setItem(key, saved)
  if (localStorage.getItem(key) !== saved) throw new Error('无法保存原操作记录。')
  try { return await write(original.operationId) }
  catch (error) {
    if (definitiveRejection(error) && localStorage.getItem(key) === saved) localStorage.removeItem(key)
    throw error
  }
}
