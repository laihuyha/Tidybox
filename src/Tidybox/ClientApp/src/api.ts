export type AccountStatus = 'Connected' | 'NeedsReauth'

export type Account = {
  id: string
  email: string
  status: AccountStatus
  connectedAtUtc: string
  lastSyncAtUtc: string | null
  // Why the last sync rounds failed; cleared by the next one that works.
  syncError?: string | null
  gapFromUtc: string | null
  gapToUtc: string | null
  inboxUnread: number | null
  rulesPaused: boolean
  rulesHeld: number
  oldMail: 'loaded' | 'loading' | 'missing'
}

export type MachineStatus = {
  dataDir: string
  clientSecretFound: boolean
  clientSecretPath: string
  claudePath: string | null
  claudeConfigDir: string
  claudeModel: string
}

export type Combinator = 'And' | 'Or'

export type RuleInput = {
  name: string
  enabled: boolean
  accountIds: string[]
  combinator: Combinator
  fromPattern: string | null
  domainPattern: string | null
  subjectContains: string | null
  subjectRegex: string | null
  listIdPattern: string | null
  hasUnsubscribe: boolean | null
  category: string
  markRead: boolean
  markImportant: boolean
  noAi: boolean
}

export type Rule = RuleInput & { id: number; priority: number; isTemplate: boolean }

export type Service = { domain: string; name: string; isBank: boolean; source: 'Seed' | 'User' }

export type PreviewSample = { accountId: string; receivedUtc: string | null; from: string | null; subject: string | null; currentCategory: string | null }
export type RulePreview = { id: string; total: number; byAccount: Record<string, number>; samples: PreviewSample[]; expiresAtUtc: string }
export type ApplyResult = { applied: number; skipped: number; failed: { accountId: string; reason: string }[] }

export type ActionReason = 'rule' | 'preview' | 'ai' | 'review' | 'same-kind' | 'service' | 'user-moved' | 'undo'
export type ActionEntry = {
  id: number
  accountId: string
  reason: ActionReason
  ruleId: number | null
  ruleName: string | null
  labelPath: string | null
  count: number
  added: string[]
  removed: string[]
  executedAtUtc: string
  undoneAtUtc: string | null
  // Gmail did not answer; the next sync round keeps the row if the change landed, drops it if not.
  unconfirmed: boolean
  canUndo: boolean
}
export type UndoResult = { undone: number; skipped: number }

export type ResortState = 'Queued' | 'Running' | 'Done' | 'Cancelled' | 'Failed'
export type ResortMatch = { ruleId: number; ruleName: string | null; category: string | null; count: number }
export type ResortJob = {
  id: number
  accountId: string
  fromUtc: string | null
  toUtc: string
  state: ResortState
  scanned: number
  imported: number
  error: string | null
  createdAtUtc: string
  finishedAtUtc: string | null
  appliedAtUtc: string | null
  applying: boolean
  matches: ResortMatch[]
  total: number
  aiCandidates: number
  aiCalls: number
}
export type ApplyOutcome = { applied: number; skipped: number }
export type ResortApplied = ApplyOutcome & { aiQueued: number; aiError: string | null }
export type RuleSuggestion = { domain: string; category: string; count: number }

export type AiAccount = { id: string; email: string; aiEnabled: boolean }
export type AiStatus = {
  enabled: boolean
  reviewAll: boolean
  running: boolean
  pausedUntilUtc: string | null
  reason: string | null
  loginFailed: boolean
  callsToday: number
  dailyCalls: number
  queued: number
  ready: number
  needsReview: number
  applied: number
  results: AiResult[]
  accounts: AiAccount[]
  providers: AiProvider[]
}
export type AiProvider = { name: string; tool: string | null; on: boolean; installed: boolean; signedIn: boolean; current: boolean; restingUntilUtc: string | null }
export type AiResult = { category: string; total: number; sure: number }

export const accountEmail = (accounts: Account[] | null, id: string) =>
  accounts === null ? 'tài khoản' : accounts.find(a => a.id === id)?.email ?? 'tài khoản đã gỡ'

type Method = 'GET' | 'POST' | 'PUT' | 'DELETE'
export type ApiResult<T> = { ok: boolean; status: number; body: T | null }

class ApiError extends Error {}

export async function api<T>(method: Method, url: string, timeoutMs = 10_000): Promise<ApiResult<T>> {
  const res = await fetch(url, { method, headers: { Accept: 'application/json' }, signal: AbortSignal.timeout(timeoutMs) })
  const body = (await res.json().catch(() => null)) as T | null
  return { ok: res.ok, status: res.status, body }
}

export async function send<T = null>(method: Method, url: string, data?: unknown, timeoutMs = 10_000): Promise<T> {
  const res = await fetch(url, {
    method,
    headers: data === undefined ? { Accept: 'application/json' } : { Accept: 'application/json', 'Content-Type': 'application/json' },
    body: data === undefined ? undefined : JSON.stringify(data),
    signal: AbortSignal.timeout(timeoutMs),
  })
  const body = await res.json().catch(() => null)
  if (!res.ok) throw new ApiError(typeof body?.detail === 'string' ? body.detail : `HTTP ${res.status}`)
  return body as T
}

// ponytail: one small GET per account (5 today); add per-account counts to /api/review if that grows.
// An account whose count fails to load is left out, so its cell shows "–" instead of a wrong number.
export async function reviewCounts(accountIds: string[]): Promise<Map<string, number>> {
  const counts = await Promise.all(accountIds.map(async id => {
    try {
      const body = await send<{ shown: number }>('GET', `/api/review?take=1&accountId=${encodeURIComponent(id)}`)
      return [id, body.shown] as const
    } catch {
      return null
    }
  }))
  return new Map(counts.filter((c): c is readonly [string, number] => c !== null))
}

export const timedOut = (err: unknown) => err instanceof DOMException && err.name === 'TimeoutError'

export function failureReason(err: unknown): string {
  if (err instanceof ApiError || (err instanceof Error && err.message.startsWith('HTTP'))) return err.message
  if (timedOut(err)) return 'Tidybox không phản hồi trong thời gian chờ'
  return 'không kết nối được Tidybox'
}
