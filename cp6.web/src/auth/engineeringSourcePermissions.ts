import type { EngineeringIterationSnapshot } from '@/api/plm/engineeringIteration'
import { watch } from 'vue'
import { usePermissionStore } from '@/stores/permission'

export const engineeringAuthorityEvent = 'cp6-workspace-authority-changed'

export function useEngineeringSourcePermissions(clear: () => void) {
  const permissions = usePermissionStore()
  // 任一来源撤权即丢弃已显示和在途的组合原件。动作集合相同的字段或对象变化由权限版本事件通知。
  watch(() => permissions.loaded ? [...(permissions.actionKeys ?? [])] : [], (current, previous) => {
    if (previous.some(key => !current.includes(key))) clear()
  }, { flush: 'sync' })
  return (actions: string[] | undefined) => !!actions?.length && permissions.loaded && actions.every(key => permissions.has(key))
}

export function iterationRowWritable(value: EngineeringIterationSnapshot) {
  return value.isCurrent !== false && !value.missing.includes('ENGINEERING_PRODUCT_REQUIRED')
}
