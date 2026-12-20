import http from '../http'

const base = '/wms/reservations/v1/'
export const reservationApi = {
  send(path: string, body: object, command?: string) {
    const options = { handleErrorLocally: true, headers: command ? { 'Idempotency-Key': command } : {} }
    return http.post<unknown, Record<string, any>>(base + path, body, options)
  },
  get(path: string) {
    const options = { handleErrorLocally: true, headers: { 'Cache-Control': 'no-store' } }
    return http.get<unknown, Record<string, any>>(base + path, options)
  },
}
