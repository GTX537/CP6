import http from '../http'
import type { EngineeringEnvelope } from './engineeringProducts'
import type { Attempt, Delivery, Issue, Overview, Revision } from '@/auth/technicalRelease'
import { baselineResponse } from '@/auth/baselineRecovery'

const root = '/technical-releases/owner-v1'
const config = { timeout: 480000, handleErrorLocally: true }
const get = <T>(path: string) => http.get<unknown, EngineeringEnvelope<T>>(root + path, config).then(baselineResponse)
const post = <T>(path: string, body: unknown) => http.post<unknown, EngineeringEnvelope<T>>(root + path, body, config).then(baselineResponse)
export const technicalRelease = {
  issue: (body: Issue) => post<Revision>('/revisions', body),
  original: (release: string, operation: string) => get<Revision>('/' + encodeURIComponent(release) + '/operations/' + encodeURIComponent(operation)),
  read: (release: string, version: number) => get<Overview>('/' + encodeURIComponent(release) + '/revisions/' + version),
  send: (body: Attempt) => post<Delivery>('/attempts', body),
  attempt: (body: Attempt) => get<Delivery>('/' + encodeURIComponent(body.releaseId) + '/revisions/' + body.revision + '/attempts/' + encodeURIComponent(body.operationId)),
}
