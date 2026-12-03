export function purchaseId(value: unknown): string | undefined {
  if (typeof value !== 'string') return
  const spelling = value.replace(/^\{(.*)\}$/, '$1').replace(/^\((.*)\)$/, '$1')
  if (!/^(?:[0-9a-f]{32}|[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})$/i.test(spelling)) return
  const digits = spelling.replaceAll('-', '').toLowerCase()
  if (!/^[0-9a-f]{32}$/.test(digits) || /^0+$/.test(digits)) return
  return [digits.slice(0,8), digits.slice(8,12), digits.slice(12,16), digits.slice(16,20), digits.slice(20)].join('-')
}
