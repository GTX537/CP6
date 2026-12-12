import http from '../http'

export interface FactTime {
  value: string
  originalText: string
  zoneId: string
}

export interface FactObservation {
  kind: 'ACTUAL_RUN' | 'ACTUAL_DOWN' | 'STATE_OBSERVATION'
  start: FactTime
  end: FactTime | null
  observedState?: string
  reasonRef?: { code: string; version: string }
  description?: string
}

export interface ResourceFactEvent {
  eventId: string
  revision: string
  observation: FactObservation
}

export interface ResourceFact {
  factId: string
  machineId: string
  decisionRevision: string
  timelineVersion: string
  record: ResourceFactEvent
  effective: ResourceFactEvent | null
  candidateId: string | null
  withdrawn: boolean
  state: string
}

export interface ResourceFactConflict {
  conflictId: string
  version: string
  timelineVersion: string
  memberDigest: string
  members: string[]
  resolved: boolean
}

export interface FactIdentity {
  machineId: string
  commandId: string
  intentId: string
  evidenceId: string
}

export interface FactReceipt extends FactIdentity {
  status: 'COMMITTED' | 'REJECTED'
  decisionOutcome: 'APPLIED' | 'PENDING' | 'REJECTED'
  errorCode: string | null
}

export interface FactLookup extends FactIdentity {
  lookupState: 'IN_PROGRESS' | 'TERMINAL'
  intentState: 'READY' | 'COMPLETED' | 'REJECTED'
  retryMode: 'QUERY_RESULT'
  commandResult: FactReceipt | null
}

export interface FactTimeline {
  machineId: string
  timelineVersion: string
  facts: ResourceFact[]
  conflicts: ResourceFactConflict[]
}

export function factPredecessor(fact: ResourceFact) {
  return {
    expectedRecordEventId: fact.record.eventId,
    expectedRecordRevision: fact.record.revision,
    expectedEffectiveEventId: fact.effective?.eventId ?? null,
    expectedDecisionRevision: fact.decisionRevision,
    expectedTimelineVersion: fact.timelineVersion,
  }
}

export function resourceFacts(machineId: string) {
  const root = '/mes/res/v1'
  const machine = `${root}/machines/${encodeURIComponent(machineId)}`
  const localErrors = { handleErrorLocally: true, headers: {} }
  return {
    timeline: () => http.post<unknown, FactTimeline>(`${machine}/facts/search`, undefined, localErrors),
    write: (path: string, commandId: string, body: unknown) =>
      http.post<unknown, FactLookup>(`${root}${path}`, body, {
        ...localErrors, headers: { 'X-Command-Id': commandId },
      }),
    read: (commandId: string) => http.get<unknown, FactLookup>(`${root}/commands/${encodeURIComponent(commandId)}`, localErrors),
    resume: (intentId: string) => http.post<unknown, FactLookup>(`${root}/processing-intents/${encodeURIComponent(intentId)}/retry`, undefined, localErrors),
  }
}
