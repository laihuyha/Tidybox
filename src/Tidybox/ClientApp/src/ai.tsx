import { useCallback, useEffect, useRef, useState } from 'react'
import { failureReason, type AiAccount, type AiProvider, type AiStatus, type ApplyOutcome } from './api'
import { client, type ClaudeLogin } from './client'
import { usePolling } from './polling'
import { ask, count, Icon } from './ui'

const REFRESH_MS = 10_000
const APPLY_TIMEOUT_MS = 900_000
const LOGIN_POLL_MS = 3_000
const LOGIN_WAIT_MS = 180_000
const hourMinute = new Intl.DateTimeFormat('vi-VN', { hour: '2-digit', minute: '2-digit' })
const day = new Intl.DateTimeFormat('vi-VN', { day: '2-digit', month: '2-digit', year: 'numeric' })

function loginDetail(login: ClaudeLogin): string {
  if (!login.loggedIn) return 'AI chỉ chạy khi Claude Code đã đăng nhập gói Claude.'
  if (login.method !== 'claude.ai') return 'Đang đăng nhập bằng cách khác gói Claude: đăng nhập lại bằng gói Claude.'
  return [login.plan && `Gói ${login.plan.charAt(0).toUpperCase()}${login.plan.slice(1)}`,login.expiresUtc && `hết hạn ${day.format(new Date(login.expiresUtc))}`].filter(Boolean).join(' · ')
}

function loginTitle(login: ClaudeLogin | null, error: string | null): string {
  if (login === null) return error ?? 'Đang đọc đăng nhập Claude...'
  return login.loggedIn ? `Claude: ${login.email ?? 'đã đăng nhập'}` : 'Claude Code chưa đăng nhập'
}

function loginAction(login: ClaudeLogin | null, waiting: boolean): string {
  if (waiting) return 'Đang chờ đăng nhập...'
  return login?.loggedIn ? 'Đăng nhập lại' : 'Đăng nhập Claude'
}

function loginHealthy(login: ClaudeLogin, status: AiStatus): boolean {
  if (!login.loggedIn || login.method !== 'claude.ai' || status.loginFailed) return false
  return !login.expiresUtc || new Date(login.expiresUtc).getTime() > Date.now()
}

type ApplyResult = ApplyOutcome & { failed: { accountId: string; reason: string }[] }
type Outcome = { ok: boolean; text: string; detail?: string }

function applyOutcome(result: ApplyResult): Outcome {
  const kept = result.skipped > 0
    ? `${count.format(result.skipped)} thư giữ nguyên: bạn hoặc luật đã xếp, hoặc thư thanh toán bị AI xếp vào Rác, Quảng cáo.` : ''
  const failed = result.failed.length > 0
    ? `Chưa gắn được ở ${result.failed.length} tài khoản: ${result.failed.map(f => f.reason).join('; ')}` : ''
  return {
    ok: result.failed.length === 0,
    text: result.applied > 0 ? `Đã gắn nhãn ${count.format(result.applied)} thư.` : 'Không có thư nào cần gắn thêm.',
    detail: [kept, failed].filter(Boolean).join(' ') || undefined,
  }
}

const elapsed = (ms: number) => {
  const seconds = Math.max(0, Math.floor(ms / 1_000))
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`
}

async function readLogin(): Promise<ClaudeLogin> {
  const res = await client.ai.login()
  if (!res.ok || res.body === null) throw new Error(`HTTP ${res.status}`)
  return res.body
}

function stateText(status: AiStatus): string {
  if (!status.enabled) return status.reason ? 'Đã tắt vì kiểm an toàn không đạt' : 'Đang tắt'
  if (status.pausedUntilUtc) return `Tạm dừng tới ${hourMinute.format(new Date(status.pausedUntilUtc))}`
  if (status.running) return `Đang gửi thư cho ${status.providers.find(p => p.current)?.name ?? 'AI'}`
  return status.queued > 0 ? 'Đang gom thư để gửi' : 'Đang rảnh'
}

function providerState(p: AiProvider): string {
  if (!p.installed) return `Cần cài ${p.tool ?? 'Claude Code'} để dùng`
  if (!p.signedIn) return 'Chưa đăng nhập'
  if (!p.on) return 'Đang tắt, không nhận thư'
  if (p.restingUntilUtc) return `Bị lỗi, thử lại lúc ${hourMinute.format(new Date(p.restingUntilUtc))}`
  return p.current ? 'Đang dùng' : 'Dự phòng'
}

// The AIs in use come first, in their order; one switched on goes to the end of them.
function AiPriority({ providers, busy, onChange }: { providers: AiProvider[]; busy: boolean; onChange: (names: string[]) => void }) {
  const names = providers.filter(p => p.on).map(p => p.name)
  const [note, setNote] = useState<string | null>(null)

  async function open(request: () => Promise<unknown>, opened: string) {
    try {
      await request()
      setNote(opened)
    } catch (err) {
      setNote(`Chưa mở được cửa sổ (${failureReason(err)}).`)
    }
  }

  async function install(p: AiProvider) {
    const go = await ask({
      title: `Cài ${p.tool} để dùng ${p.name}?`,
      body: `Tidybox mở một cửa sổ chạy winget để tải và cài ${p.tool} bản chính thức. Không cài thì ${p.name} được bỏ qua, các AI khác vẫn chạy.`,
      confirm: `Cài ${p.tool}`,
    })
    if (go) await open(() => client.ai.installProvider(p.name), `Cửa sổ cài ${p.tool} đã mở. Cài xong, dòng ${p.name} tự cập nhật để bạn đăng nhập.`)
  }

  function move(index: number, by: number) {
    const next = [...names]
    next.splice(index + by, 0, ...next.splice(index, 1))
    onChange(next)
  }
  return (
    <div className="ai-priority">
      <h3 id="ai-priority-title">Thứ tự ưu tiên</h3>
      <p>Mỗi lúc một AI xử lý thư, AI trên cùng trước. AI bị lỗi thì thư chuyển sang AI kế tiếp đang bật.</p>
      <ol aria-labelledby="ai-priority-title">
        {providers.map((p, i) => (
          <li key={p.name}>
            <span className="ai-login-who">{p.name}<span className="ai-login-detail">{providerState(p)}</span></span>
            {p.tool && !p.installed && <button type="button" onClick={() => install(p)}>Cài đặt<span className="sr-only"> {p.tool}</span></button>}
            {p.tool && p.installed && (!p.signedIn || p.restingUntilUtc) && (
              <button type="button" onClick={() => open(() => client.ai.loginProvider(p.name), `Cửa sổ đăng nhập ${p.name} đã mở: đăng nhập bằng tài khoản có gói của bạn.`)}>
                Đăng nhập<span className="sr-only"> {p.name}</span>
              </button>
            )}
            <button type="button" className="icon-btn" onClick={() => move(i, -1)} disabled={busy || !p.on || i === 0}>
              <Icon name="up" /><span className="sr-only">Đưa {p.name} lên trên</span>
            </button>
            <button type="button" className="icon-btn" onClick={() => move(i, 1)} disabled={busy || !p.on || i === names.length - 1}>
              <Icon name="down" /><span className="sr-only">Đưa {p.name} xuống dưới</span>
            </button>
            <label className="switch" title={p.on ? 'Đang dùng' : 'Không dùng'}>
              <input type="checkbox" role="switch" checked={p.on} disabled={busy || (p.on ? names.length === 1 : !p.installed)}
                onChange={() => onChange(p.on ? names.filter(n => n !== p.name) : [...names, p.name])} />
              <span className="sr-only">Dùng {p.name}</span>
            </label>
          </li>
        ))}
      </ol>
      {note && <p role="status">{note}</p>}
      <p>AI được bật sẽ nhận người gửi, tiêu đề và đoạn trích của thư đang chờ phân loại.</p>
    </div>
  )
}

const sureTotal = (status: AiStatus) => status.results.reduce((sum, r) => sum + r.sure, 0)

export function useAiStatus() {
  const [status, setStatus] = useState<AiStatus | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(async () => {
    try {
      const res = await client.ai.status()
      if (!res.ok || res.body === null) throw new Error(`HTTP ${res.status}`)
      setStatus(res.body)
      setError(null)
    } catch (err) {
      setError(`Chưa đọc được trạng thái AI (${failureReason(err)}).`)
    }
  }, [])

  usePolling(load, REFRESH_MS)

  return { status, error, load }
}

export type AiState = ReturnType<typeof useAiStatus>

export function AccountAiSwitch({ account, onChanged }: { account: AiAccount; onChanged: () => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function toggle() {
    setBusy(true)
    setError(null)
    try {
      await client.ai.setAccount(account.id, !account.aiEnabled)
      await onChanged()
    } catch (err) {
      setError(`Chưa đổi được (${failureReason(err)}).`)
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <label className="switch" title={account.aiEnabled ? 'Gửi thư cho AI' : 'Không gửi thư cho AI'}>
        <input type="checkbox" role="switch" checked={account.aiEnabled} disabled={busy} onChange={() => void toggle()} />
        <span className="sr-only">Dùng AI cho {account.email}</span>
      </label>
      {error && <span className="inline-error" role="alert"><Icon name="alert" />{error}</span>}
    </>
  )
}

export function AiCard({ ai, onChanged }: { ai: AiState; onChanged?: () => unknown }) {
  const { status, load } = ai
  const [actionError, setError] = useState<string | null>(null)
  const error = actionError ?? ai.error
  const [busy, setBusy] = useState(false)
  const [flash, setFlash] = useState<string | null>(null)
  const [applying, setApplying] = useState<{ total: number; started: number } | null>(null)
  const [outcome, setOutcome] = useState<Outcome | null>(null)
  const [clock, setClock] = useState(() => Date.now())

  useEffect(() => {
    if (!applying) return
    const timer = setInterval(() => setClock(Date.now()), 1_000)
    return () => clearInterval(timer)
  }, [applying])
  const [login, setLogin] = useState<ClaudeLogin | null>(null)
  const [loginError, setLoginError] = useState<string | null>(null)
  const [waitingLogin, setWaitingLogin] = useState(false)
  const mounted = useRef(true)

  useEffect(() => {
    mounted.current = true
    readLogin().then(setLogin, err => setLoginError(`Chưa đọc được đăng nhập Claude (${failureReason(err)}).`))
    return () => { mounted.current = false }
  }, [])

  async function backfill() {
    setBusy(true)
    setFlash(null)
    setError(null)
    try {
      const { queued } = await client.ai.backfill(60_000)
      setFlash(queued > 0 ? `Đã đưa ${count.format(queued)} thư cũ vào hàng chờ AI.` : 'Không còn thư cũ nào cần gửi AI.')
      await load()
    } catch (err) {
      setError(`Chưa gửi được thư cũ (${failureReason(err)}).`)
    } finally {
      setBusy(false)
    }
  }

  async function apply(sure: number) {
    const go = await ask({
      title: `Gắn nhãn ${count.format(sure)} thư AI chắc chắn?`,
      body: 'Tidybox thêm nhãn Hub theo nhóm AI chọn; thư AI đổi nhóm được gỡ nhãn Hub cũ. Không đánh dấu đã đọc, không lưu trữ. Hoàn tác được ở Nhật ký trong 7 ngày.',
      confirm: `Gắn nhãn ${count.format(sure)} thư`,
    })
    if (!go) return
    setBusy(true)
    setFlash(null)
    setOutcome(null)
    setApplying({ total: sure, started: Date.now() })
    try {
      setOutcome(applyOutcome(await client.ai.apply(APPLY_TIMEOUT_MS)))
    } catch (err) {
      setOutcome({ ok: false, text: `Chưa gắn nhãn xong (${failureReason(err)}).`, detail: 'Thư đã gắn vẫn giữ nhãn. Bấm lại để gắn phần còn lại.' })
    } finally {
      setApplying(null)
      setBusy(false)
      await load()
      onChanged?.()
    }
  }

  // Sign-in happens in a window of its own; this waits for `claude auth status` to show a new login, then lifts a login pause.
  async function openLogin() {
    const before = login
    const pausedAtStart = status?.enabled === true && status.pausedUntilUtc !== null
    setWaitingLogin(true)
    setLoginError(null)
    try {
      await client.ai.startLogin()
      for (const until = Date.now() + LOGIN_WAIT_MS; Date.now() < until && mounted.current;) {
        await new Promise(resolve => setTimeout(resolve, LOGIN_POLL_MS))
        const now = await readLogin()
        setLogin(now)
        if (now.loggedIn && (!before?.loggedIn || now.email !== before.email || now.expiresUtc !== before.expiresUtc)) {
          if (pausedAtStart) await change(() => client.ai.setEnabled(true))
          return
        }
      }
    } catch (err) {
      setLoginError(`Chưa mở được đăng nhập Claude (${failureReason(err)}).`)
    } finally {
      setWaitingLogin(false)
    }
  }

  async function change(request: () => Promise<unknown>) {
    setBusy(true)
    setError(null)
    try {
      await request()
      await load()
    } catch (err) {
      setError(`Chưa đổi được (${failureReason(err)}).`)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="card ai" aria-labelledby="ai-title">
      <header className="card-head">
        <h2 id="ai-title">AI phân loại</h2>
        {status && (
          <label className="switch" title={status.enabled ? 'Đang bật' : 'Đang tắt'}>
            <input type="checkbox" role="switch" checked={status.enabled} disabled={busy}
              onChange={() => change(() => client.ai.setEnabled(!status.enabled))} />
            <span className="sr-only">Bật AI phân loại</span>
          </label>
        )}
      </header>
      {status === null ? <p className="ai-note">{error ?? 'Đang đọc trạng thái...'}</p> : (
        <>
          <p className="ai-state" aria-live="polite">{stateText(status)}</p>
          {status.reason && <p className="ai-note">{status.reason}</p>}
          <div className="ai-login">
            <div className="ai-login-who">
              <span className="ai-email" title={login?.email ?? undefined}>{loginTitle(login, loginError)}</span>
              {login && <span className="ai-login-detail">{loginDetail(login)}</span>}
            </div>
            {(waitingLogin || (login ? !loginHealthy(login, status) : loginError !== null)) && (
              <button type="button" className={login && !login.loggedIn ? 'primary' : undefined} disabled={waitingLogin} onClick={openLogin}>
                {loginAction(login, waitingLogin)}
              </button>
            )}
          </div>
          {waitingLogin && <p className="ai-note" role="status">Cửa sổ đăng nhập đã mở: đăng nhập trên trình duyệt, thẻ này tự cập nhật.</p>}
          {login && loginError && <p className="ai-note" role="alert">{loginError}</p>}
          {status.providers.length > 1 && (
            <AiPriority providers={status.providers} busy={busy} onChange={names => change(() => client.ai.setPriority(names))} />
          )}
          <dl className="kv">
            <div><dt>Hôm nay</dt><dd className="num">{count.format(status.callsToday)}/{count.format(status.dailyCalls)} lần gọi</dd></div>
            <div><dt>Đang chờ gửi</dt><dd className="num">{count.format(status.queued)} thư</dd></div>
            <div><dt>Đã gắn nhãn</dt><dd className="num">{count.format(status.applied)} thư</dd></div>
          </dl>
          <div className="ai-actions">
            <button type="button" disabled={busy || !status.enabled} onClick={backfill}>Gửi AI các thư cũ</button>
            {(sureTotal(status) > 0 || applying) && (
              <button type="button" className="primary" disabled={busy} onClick={() => apply(sureTotal(status))}>
                {applying ? 'Đang gắn nhãn...' : `Gắn nhãn ${count.format(sureTotal(status))} thư chắc chắn`}
              </button>
            )}
          </div>
          {applying && (
            <div className="notice ai-run" role="status">
              <Icon name="clock" />
              <p>
                Đang gắn nhãn {count.format(applying.total)} thư vào Gmail<span aria-hidden="true"> · {elapsed(clock - applying.started)}</span>
                <span className="meta">Vài nghìn thư mất khoảng 1–2 phút. Giữ trang này mở tới khi xong.</span>
              </p>
            </div>
          )}
          {outcome && (
            <div className={outcome.ok ? 'notice ai-run ok' : 'notice error ai-run'} role={outcome.ok ? 'status' : 'alert'}>
              <Icon name={outcome.ok ? 'check' : 'alert'} />
              <p>{outcome.text}{outcome.detail && <span className="meta">{outcome.detail}</span>}</p>
            </div>
          )}
          {flash && <p className="ai-note" role="status">{flash}</p>}
          {status.results.length > 0 && (
            <details className="ai-more">
              <summary>Kết quả AI chưa gắn nhãn theo nhóm</summary>
              <table className="ai-results">
                <thead><tr><th scope="col">Nhóm</th><th scope="col" className="num">Thư</th><th scope="col" className="num">Chắc chắn</th></tr></thead>
                <tbody>
                  {status.results.map(r => (
                    <tr key={r.category}><th scope="row">{r.category}</th><td className="num">{count.format(r.total)}</td><td className="num">{count.format(r.sure)}</td></tr>
                  ))}
                </tbody>
              </table>
            </details>
          )}
          <p className="ai-note">Bật hay tắt AI cho từng tài khoản ở cột AI của bảng Tài khoản.</p>
          {status.reviewAll && (
            <p className="ai-note">AI không tự gắn nhãn khi chưa đo độ đúng: kết quả chờ bạn duyệt, hoặc bấm Gắn nhãn cho thư chắc chắn.</p>
          )}
          {error && <p className="ai-note" role="alert">{error}</p>}
        </>
      )}
    </section>
  )
}
