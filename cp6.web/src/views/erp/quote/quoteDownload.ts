import http from '@/api/http'
import type { QuoteReply } from './formalQuoteContract'
import { id } from './formalQuoteChecks'
import { validPublic, type DocumentAccess, type PublicDocument } from './quoteDocument'

export const noStore = (v: unknown) => typeof v === 'string' && v.split(',').some(x => x.trim().toLowerCase() === 'no-store')
export function transformResponse(raw: string, headers: Record<string, unknown>) {
  if (!noStore(headers['cache-control'])) throw Error('正式报价响应缺少禁止缓存指令')
  return JSON.parse(raw)
}

// 签发回执、历史和按版查询共用同一取件校验。短期凭据仅在本次调用中传递。
export async function downloadQuote(root: string, number: number,
  item: Pick<PublicDocument, 'documentId' | 'issuedAt' | 'sha256' | 'byteLength'>, current: () => boolean) {
  const address = '/main/v1/quotations/' + root + '/documents/' + item.documentId
  const { data } = await http.get<never, QuoteReply<DocumentAccess>>(address, { transformResponse })
  if (!current()) return
  const d = data?.document
  if (!validPublic(d, root, number) || id(d.documentId) !== id(item.documentId) || d.issuedAt !== item.issuedAt ||
    d.sha256 !== item.sha256 || d.byteLength !== item.byteLength || !Object.hasOwn(data, 'ticket') || !Object.hasOwn(data, 'expiresAt') ||
    typeof data.ticket !== 'string' || !data.ticket.trim() ||
    !(Date.parse(data.expiresAt) > Date.now())) throw Error()
  const pdf = await http.post<never, ArrayBuffer>(address + '/download', { ticket: data.ticket }, {
    responseType: 'arraybuffer', transformResponse: (bytes: ArrayBuffer, headers: Record<string, unknown>) => {
      if (!noStore(headers['cache-control']) || headers['content-type'] !== 'application/pdf') throw Error()
      return bytes
    } })
  const hash = await crypto.subtle.digest('SHA-256', pdf)
  const sha = Array.from(new Uint8Array(hash), x => x.toString(16).padStart(2, '0')).join('')
  if (!current()) return
  if (pdf.byteLength !== item.byteLength || sha !== item.sha256) throw Error()
  const link = document.createElement('a')
  link.href = URL.createObjectURL(new Blob([pdf], { type: 'application/pdf' }))
  link.download = '报价单-' + d.documentId + '.pdf'
  link.click()
  setTimeout(() => URL.revokeObjectURL(link.href), 30000)
}
