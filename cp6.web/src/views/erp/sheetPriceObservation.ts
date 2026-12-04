function present(value: unknown): value is string | number {
  return typeof value === 'string' ? value.length > 0 : typeof value === 'number' && Number.isFinite(value)
}

export function exactPriceFields(left: unknown, right: unknown, fields: readonly string[]): boolean {
  if (!left || typeof left !== 'object' || !right || typeof right !== 'object') return false
  const first = left as Record<string, unknown>
  const second = right as Record<string, unknown>
  return fields.every(key => Object.hasOwn(first, key) && Object.hasOwn(second, key) &&
    present(first[key]) && present(second[key]) && first[key] === second[key])
}
