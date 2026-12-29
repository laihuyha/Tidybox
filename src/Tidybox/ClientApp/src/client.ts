import {
  api, send, type Account, type ActionEntry, type AiStatus, type ApplyResult, type MachineStatus, type ResortApplied, type ResortJob,
  type Rule, type RuleInput, type RulePreview, type RuleSuggestion, type Service, type UndoResult,
} from './api'
import type { Pick, ReviewList } from './inbox'

// One typed function per endpoint the screens call, so a route or a response shape lives in one place.
// api() keeps the status for callers that branch on it; send() throws with the server's message.

export type ClaudeLogin = { loggedIn: boolean; email: string | null; orgName: string | null; plan: string | null; method: string | null; expiresUtc: string | null }
export type SecondOpinion = { running: boolean; model: string; jobs: number; calls: number; gone: number; callsLeft: number }

export type Failed = { accountId: string; reason: string }[]
export type Pair = { from: string; to: string; count: number }
export type SplitSender = { sender: string; total: number; byAi: number; groups: { category: string; count: number }[] }
export type ConsistencyStatus = { moves: number; pairs: Pair[]; suggestions: number; senders: SplitSender[] }
export type EmptyLabels = { accounts: { accountId: string; labels: string[] }[]; failed: Failed }
export type Settled = { moved: number; skipped: number; suggested: number; failed: Failed }
export type Filed = { ruleId: number; applied: number; skipped: number; failed: Failed }

export type ResortRange = { accountId: string; fromUtc: string | null; toUtc: string }

const id = encodeURIComponent

export const client = {
  status: () => api<MachineStatus>('GET', '/api/status'),
  categories: () => send<string[]>('GET', '/api/categories'),

  accounts: {
    list: () => api<Account[]>('GET', '/api/accounts'),
    connect: () => api<{ url: string }>('POST', '/api/accounts/connect'),
    resumeRules: (accountId: string) => send('POST', `/api/accounts/${id(accountId)}/resume-rules`),
  },

  actions: {
    list: () => send<ActionEntry[]>('GET', '/api/actions'),
    undo: (actionId: number, timeoutMs?: number) => send<UndoResult>('POST', `/api/actions/${actionId}/undo`, undefined, timeoutMs),
  },

  ai: {
    status: () => api<AiStatus>('GET', '/api/ai'),
    login: () => api<ClaudeLogin>('GET', '/api/ai/login'),
    startLogin: () => send('POST', '/api/ai/login'),
    setEnabled: (enabled: boolean) => send('POST', enabled ? '/api/ai/enable' : '/api/ai/disable'),
    setAccount: (accountId: string, enabled: boolean) => send('POST', `/api/ai/accounts/${id(accountId)}`, { enabled }),
    installProvider: (name: string) => send('POST', `/api/ai/providers/${id(name)}/install`),
    loginProvider: (name: string) => send('POST', `/api/ai/providers/${id(name)}/login`),
    setPriority: (names: string[]) => send('POST', '/api/ai/priority', { names }),
    backfill: (timeoutMs?: number) => send<{ queued: number }>('POST', '/api/ai/backfill', undefined, timeoutMs),
    apply: (timeoutMs?: number) => send<ApplyResult>('POST', '/api/ai/apply', {}, timeoutMs),
  },

  review: {
    list: (query: URLSearchParams | string) => send<ReviewList>('GET', `/api/review?${query}`),
    shownFor: (accountId: string) => send<{ shown: number }>('GET', `/api/review?take=1&accountId=${id(accountId)}`),
    apply: (items: Pick[], timeoutMs?: number) => send<ApplyResult>('POST', '/api/review/apply', { items }, timeoutMs),
    skip: (jobIds: number[]) => send<{ skipped: number }>('POST', '/api/review/skip', { jobIds }),
    setAuto: (enabled: boolean) => send('POST', '/api/review/auto', { enabled }),
    secondOpinion: () => send<SecondOpinion>('GET', '/api/review/second-opinion'),
    startSecondOpinion: (model: string, timeoutMs?: number) =>
      send<{ jobs: number; calls: number }>('POST', '/api/review/second-opinion', { model }, timeoutMs),
  },

  consistency: {
    status: () => send<ConsistencyStatus>('GET', '/api/consistency'),
    settle: (timeoutMs?: number) => send<Settled>('POST', '/api/consistency/settle', undefined, timeoutMs),
    emptyLabels: (timeoutMs?: number) => send<EmptyLabels>('GET', '/api/consistency/labels', undefined, timeoutMs),
    pruneLabels: (timeoutMs?: number) => send<EmptyLabels>('POST', '/api/consistency/labels/prune', undefined, timeoutMs),
    fileSender: (sender: string, category: string, timeoutMs?: number) =>
      send<Filed>('POST', '/api/consistency/senders/file', { sender, category }, timeoutMs),
    keepSender: (sender: string) => send('POST', '/api/consistency/senders/keep', { sender }),
  },

  resort: {
    list: () => send<ResortJob[]>('GET', '/api/resort'),
    start: (range: ResortRange) => send('POST', '/api/resort', range),
    cancel: (jobId: number) => send('POST', `/api/resort/${jobId}/cancel`),
    apply: (jobId: number, useAi: boolean, timeoutMs?: number) => send<ResortApplied>('POST', `/api/resort/${jobId}/apply`, { useAi }, timeoutMs),
  },

  rules: {
    list: () => send<Rule[]>('GET', '/api/rules'),
    suggestions: () => send<RuleSuggestion[]>('GET', '/api/rules/suggestions'),
    create: (input: RuleInput) => send<Rule>('POST', '/api/rules', input),
    update: (ruleId: number, input: RuleInput) => send<Rule>('PUT', `/api/rules/${ruleId}`, input),
    remove: (ruleId: number) => send('DELETE', `/api/rules/${ruleId}`),
    reorder: (ids: number[]) => send('POST', '/api/rules/order', { ids }),
    preview: (ruleId: number, timeoutMs?: number) => send<RulePreview>('POST', `/api/rules/${ruleId}/preview`, undefined, timeoutMs),
    applyPreview: (previewId: string, timeoutMs?: number) => send<ApplyResult>('POST', `/api/previews/${previewId}/apply`, undefined, timeoutMs),
  },

  services: {
    list: () => send<Service[]>('GET', '/api/services'),
    add: (service: Omit<Service, 'source'>) => send('POST', '/api/services', service),
    update: (service: Omit<Service, 'source'>) => send('PUT', `/api/services/${id(service.domain)}`, service),
    remove: (domain: string) => send('DELETE', `/api/services/${id(domain)}`),
  },
}
