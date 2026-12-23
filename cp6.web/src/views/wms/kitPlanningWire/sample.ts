import type { KitOptions, KitOriginal, KitPlan, KitRecord, KitSelection, KitStock, KitSummary } from '@/api/wms/kitPlanning'
import one from './one.json'
import two from './two.json'
import adjacent from './adjacent.json'
import exempt from './exempt.json'
import reverse from './reverse.json'

// 复核时用服务端 DTO 和 KitCompositionV1.Plan 生成的模拟业务原件，按场景合并七份 JSON，保留所有字段。
export interface Sample {
  row: KitSummary
  record: KitRecord
  options: KitOptions
  selection: KitSelection
  stock: KitStock
  plan: KitPlan
  original: KitOriginal
}

// JSON 导入会把字符串字面量推为 string。保留所有键（包括可空键），接口加字段时要求同步刷新样本。
type WireShape<T> = T extends (infer U)[] ? WireShape<U>[] :
  T extends object ? { [K in keyof T]-?: WireShape<T[K]> } :
  T extends string ? string : T
const samples = { one, two, adjacent, exempt, reverse } satisfies Record<string, WireShape<Sample>>
export function sample(name: keyof typeof samples = 'one'): Sample {
  return structuredClone(samples[name]) as Sample
}
