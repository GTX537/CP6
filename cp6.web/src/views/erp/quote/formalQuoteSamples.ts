import samples from './formalQuoteWire.json'
import { freezeBasis } from './formalQuoteChecks'

// 固定原件与待验响应分开克隆。普通读取的 request 为 null。
export function read(name: string) {
  return { ...structuredClone(Reflect.get(samples, name)), request: null }
}
const prior: Record<string, string> = {
  save: 'create', submit: 'save', receive: 'submit', apply: 'receive', seal: 'apply',
  alias: 'apply', copy: 'seal', revise: 'seal',
}
export function original(name: string) {
  const command = structuredClone(Reflect.get(samples, name).request)
  const intent = { command, status: 'UNKNOWN' as const, identityStamp: 'A' }
  if (command.action === 'CREATE') return intent
  const previous = prior[name]
  let head = read(previous ?? name)
  // 这两组没有采集前一修订，按原动作构造测试前态，响应仍用控制器原样本。
  if (!previous) {
    const sealing = name === 'estimate'
    head = { ...head, eTag: command.ifMatch, phase: sealing ? 'APPROVED' : 'REVIEW',
      versionNo: sealing ? 0 : head.versionNo, revision: head.revision - 1 }
  }
  return { ...intent, basis: freezeBasis(head, name === 'save' ? samples.selection.sources : undefined) }
}
