import type { DailyTrendDto, DefectTop5Dto, ProcessProgressDto } from '@/types/mes/mes'

/** 与 MesDashboardController 的 RequirePermission 相同；前端判断只决定是否请求，授权仍由后端执行。 */
export const productionInsightPermission = 'mes-dashboard:query'

export interface ProductionInsights {
  trend: DailyTrendDto[]
  processes: ProcessProgressDto[]
  defects: DefectTop5Dto[]
}

function record(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}
const amount = (value: unknown) => typeof value === 'number' && Number.isFinite(value) && value >= 0
const optionalText = (value: unknown) => value == null || typeof value === 'string'

function rows(value: unknown, valid: (row: Record<string, unknown>) => boolean): Record<string, unknown>[] {
  if (!record(value) || value.code !== 0 || !Array.isArray(value.data) || !value.data.every(row => record(row) && valid(row))) {
    throw new Error('Invalid production insight response')
  }
  return value.data
}

export function parseProductionInsights(value: unknown): ProductionInsights {
  if (!Array.isArray(value) || value.length !== 3) throw new Error('Invalid production insight response')
  return {
    trend: rows(value[0], row => typeof row.date === 'string' && /^\d{4}-\d{2}-\d{2}/.test(row.date)
      && amount(row.goodQty) && amount(row.defectQty)) as unknown as DailyTrendDto[],
    processes: rows(value[1], row => typeof row.processCd === 'string' && optionalText(row.processName)
      && amount(row.notStarted) && amount(row.inProgress) && amount(row.completed)) as unknown as ProcessProgressDto[],
    defects: rows(value[2], row => typeof row.categoryCd === 'string' && optionalText(row.categoryName)
      && amount(row.count) && amount(row.qty)) as unknown as DefectTop5Dto[],
  }
}

/** 不良率（%）。当日没有产出时返回 null，不能当作零不良。 */
export function defectRate(row: Pick<DailyTrendDto, 'goodQty' | 'defectQty'>): number | null {
  const total = row.goodQty + row.defectQty
  return total > 0 ? row.defectQty / total * 100 : null
}

/** 坐标轴上限取 1、1.5、2、3、4、5、6、8、10 的十进制倍数。 */
export function axisMax(max: number): number {
  if (!(max > 0)) return 1
  const unit = 10 ** Math.floor(Math.log10(max))
  return ([1, 1.5, 2, 3, 4, 5, 6, 8].find(step => step * unit >= max) ?? 10) * unit
}
