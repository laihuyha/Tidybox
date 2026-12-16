import { useEffect, useState, type ReactNode } from 'react'
import { AccountAiSwitch, AiCard, useAiStatus, type AiState } from './ai'
import { api, failureReason, reviewCounts, type Account, type MachineStatus, type ResortJob } from './api'
import { client } from './client'
import { waitsForApply } from './resort'
import { AccountDot, accountSlots, ago, ask, clockTime, count, dayTime, Icon, NoData, type IconName } from './ui'

type Health = 'reauth' | 'stale' | 'gap' | 'pending' | 'ok'
type Tone = 'negative' | 'warning' | 'neutral'
type Todo = { key: string; icon: IconName; tone: Tone; text: ReactNode; action?: ReactNode }

const STALE_AFTER_MS = 2 * 60_000
const dayMonth = new Intl.DateTimeFormat('vi-VN', { day: '2-digit', month: '2-digit' })

function healthOf(account: Account, now: number): Health {
  if (account.status === 'NeedsReauth') return 'reauth'
  if (!account.lastSyncAtUtc) return 'pending'
  if (now - Date.parse(account.lastSyncAtUtc) > STALE_AFTER_MS) return 'stale'
  return account.gapFromUtc ? 'gap' : 'ok'
}

const TICK_MS = 5_000

function useNow(): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const tick = setInterval(() => { if (!document.hidden) setNow(Date.now()) }, TICK_MS)
    const onVisibility = () => { if (!document.hidden) setNow(Date.now()) }
    document.addEventListener('visibilitychange', onVisibility)
    return () => {
      clearInterval(tick)
      document.removeEventListener('visibilitychange', onVisibility)
    }
  }, [])
  return now
}

function allClearText(accounts: Account[], now: number): string {
  const first = accounts.filter(a => healthOf(a, now) === 'pending').length
  if (first === 0) return `Không có việc nào cần làm. Cả ${accounts.length} tài khoản đang đồng bộ bình thường.`
  return `Không có việc nào cần làm. ${first} tài khoản đang chờ đồng bộ lần đầu.`
}

function gmailUrl(email: string): string {
  return `https://mail.google.com/mail/?authuser=${encodeURIComponent(email)}`
}

export function ResumeRulesButton({ account, onDone }: { account: Account; onDone: () => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function resume() {
    if (!(await ask({
      title: `Bật lại luật cho ${account.email}?`,
      body: `Luật sẽ xét ${count.format(account.rulesHeld)} thư đã lưu trong lúc dừng và gắn nhãn những thư khớp, tối đa 200 thư mỗi giờ. Hoàn tác được ở Nhật ký trong 7 ngày.`,
      confirm: 'Bật lại luật',
    }))) return
    setBusy(true)
    setError(null)
    try {
      await client.accounts.resumeRules(account.id)
      await onDone()
    } catch (err) {
      setError(`Chưa bật lại được (${failureReason(err)}).`)
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <button type="button" className="text" onClick={resume} disabled={busy}>
        {busy ? 'Đang bật lại...' : 'Bật lại luật'}<span className="sr-only"> cho {account.email}</span>
      </button>
      {error && <span className="inline-error" role="alert"><Icon name="alert" />{error}</span>}
    </>
  )
}

function ResortButton({ account, fromUtc, toUtc, label }: { account: Account; fromUtc: string | null; toUtc: string; label: string }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  async function start() {
    setBusy(true)
    setError(null)
    try {
      await client.resort.start({ accountId: account.id, fromUtc, toUtc })
      location.hash = '#/sap-xep'
    } catch (err) {
      setError(`Chưa bắt đầu được (${failureReason(err)}).`)
      setBusy(false)
    }
  }

  return (
    <>
      <button type="button" className="text" onClick={start} disabled={busy}>
        {busy ? 'Đang bắt đầu...' : label}<span className="sr-only"> cho {account.email}</span>
      </button>
      {error && <span className="inline-error" role="alert"><Icon name="alert" />{error}</span>}
    </>
  )
}

function accountTodos(account: Account, now: number, connecting: boolean, onConnect: () => void, onReload: () => Promise<void>): Todo[] {
  const health = healthOf(account, now)
  const todos: Todo[] = []
  if (health === 'reauth') todos.push({
    key: `reauth-${account.id}`, icon: 'alert', tone: 'negative', text: <>Cần kết nối lại <strong>{account.email}</strong></>,
    action: <button type="button" className="danger" onClick={onConnect} disabled={connecting}>Kết nối lại<span className="sr-only"> {account.email}</span></button>,
  })
  if (health === 'stale' && account.lastSyncAtUtc) todos.push({
    key: `stale-${account.id}`, icon: 'clock', tone: 'warning',
    text: <><strong>{account.email}</strong> chưa đồng bộ được · lần cuối {ago(account.lastSyncAtUtc, now)}{account.syncError && <> · {account.syncError}</>}</>,
  })
  if (account.gapFromUtc && account.gapToUtc) todos.push({
    key: `gap-${account.id}`, icon: 'clock', tone: 'warning',
    text: (
      <><strong>{account.email}</strong> hở <span className="nowrap">{dayTime.format(Date.parse(account.gapFromUtc))}</span>
        {' → '}<span className="nowrap">{dayTime.format(Date.parse(account.gapToUtc))}</span>: thư đến trong khoảng này chưa được xử lý</>
    ),
    action: account.status === 'Connected'
      ? <ResortButton account={account} fromUtc={account.gapFromUtc} toUtc={account.gapToUtc} label="Sắp xếp lại khoảng này" />
      : undefined,
  })
  if (account.status === 'Connected' && account.oldMail === 'missing') todos.push({
    key: `old-${account.id}`, icon: 'inbox', tone: 'neutral',
    text: <><strong>{account.email}</strong>: chưa nạp thư trước {dayMonth.format(Date.parse(account.connectedAtUtc))}, thư cũ chưa được xếp</>,
    action: <ResortButton account={account} fromUtc={null} toUtc={new Date(now).toISOString()} label="Nạp thư cũ" />,
  })
  if (account.oldMail === 'loading') todos.push({
    key: `loading-${account.id}`, icon: 'clock', tone: 'neutral',
    text: <>Đang nạp thư cũ của <strong>{account.email}</strong>. Xong thì bấm Áp dụng ở Sắp xếp lại.</>,
    action: <a href="#/sap-xep">Xem tiến độ</a>,
  })
  if (account.rulesPaused) todos.push({
    key: `paused-${account.id}`, icon: 'pause', tone: 'neutral',
    text: <><strong>{account.email}</strong>: luật tự dừng vì xếp hơn 200 thư trong 1 giờ. Thư mới vẫn được lưu, chưa được xếp.</>,
    action: <ResumeRulesButton account={account} onDone={onReload} />,
  })
  return todos
}

function TodoList({ accounts, now, needsReview, jobs, jobsError, connecting, onConnect, onReload }: {
  accounts: Account[]; now: number; needsReview: number | null; jobs: ResortJob[] | null; jobsError: string | null
  connecting: boolean; onConnect: () => void; onReload: () => Promise<void>
}) {
  const waiting = jobs?.filter(waitsForApply).length ?? 0
  const todos = accounts.flatMap(a => accountTodos(a, now, connecting, onConnect, onReload))
  if (needsReview !== null && needsReview > 0) todos.push({
    key: 'review', icon: 'review', tone: 'neutral', text: <><strong>{count.format(needsReview)} thư</strong> AI chưa chắc chờ bạn duyệt</>,
    action: <a className="open" href="#/duyet">Mở Duyệt<Icon name="arrow" /></a>,
  })
  if (waiting > 0) todos.push({
    key: 'resort', icon: 'resort', tone: 'neutral', text: <><strong>{count.format(waiting)} lượt</strong> Sắp xếp lại đã quét xong, chờ Áp dụng</>,
    action: <a className="open" href="#/sap-xep">Xem lượt<Icon name="arrow" /></a>,
  })
  if (jobsError) todos.push({ key: 'resort-error', icon: 'alert', tone: 'neutral', text: jobsError })

  return (
    <section className="todo" aria-labelledby="todo-title">
      <h2 id="todo-title" className="section-title">Việc cần làm</h2>
      {todos.length === 0 && (needsReview === null || (jobs === null && !jobsError)) ? (
        <p className="todo-none">Đang kiểm việc cần làm...</p>
      ) : todos.length === 0 ? (
        <p className="todo-none"><Icon name="check" />{allClearText(accounts, now)}</p>
      ) : (
        <ul className="todo-list">
          {todos.map(t => (
            <li key={t.key} className={`todo-item is-${t.tone}`}>
              <Icon name={t.icon} />
              <span className="todo-text">{t.text}</span>
              {t.action && <span className="todo-act">{t.action}</span>}
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

function SyncCell({ account, now }: { account: Account; now: number }) {
  const health = healthOf(account, now)
  return (
    <span className="sync">
      {health === 'reauth' && <span className="pill negative"><Icon name="alert" />Cần kết nối lại</span>}
      {health === 'stale' && <span className="pill warning"><Icon name="clock" />Chưa đồng bộ được</span>}
      {health === 'pending' && <><Icon name="clock" />Chờ lượt đầu</>}
      {(health === 'ok' || health === 'gap') && account.lastSyncAtUtc && <><Icon name="check" />{ago(account.lastSyncAtUtc, now)}</>}
      {account.gapFromUtc && <span className="pill warning"><Icon name="clock" />Hở</span>}
      {account.rulesPaused && <span className="tag">Luật dừng</span>}
    </span>
  )
}

const sumOf = (values: number[]) => values.reduce((total, n) => total + n, 0)

function AccountsTable({ accounts, now, reviewByAccount, ai }: {
  accounts: Account[]; now: number; reviewByAccount: Map<string, number>; ai: AiState
}) {
  const slots = accountSlots(accounts)
  const rows = [...accounts].sort((a, b) => a.email.localeCompare(b.email))
  const unread = rows.flatMap(a => (a.inboxUnread == null ? [] : [a.inboxUnread]))
  return (
    <section className="card" aria-labelledby="accounts-title">
      <header className="card-head">
        <h2 id="accounts-title">Tài khoản</h2>
        <span className="meta">Màu chấm là màu của tài khoản ở mọi màn</span>
      </header>
      <table className="data">
        <thead>
          <tr>
            <th scope="col">Tài khoản</th>
            <th scope="col">Đồng bộ</th>
            <th scope="col" className="num">Chưa đọc</th>
            <th scope="col" className="num">Chờ duyệt</th>
            <th scope="col">AI{ai.status && !ai.status.enabled && <span className="meta"> · đang tắt</span>}</th>
            <th scope="col"><span className="sr-only">Mở Gmail</span></th>
          </tr>
        </thead>
        <tbody>
          {rows.map(a => {
            const aiAccount = ai.status?.accounts.find(x => x.id === a.id)
            const waiting = reviewByAccount.get(a.id)
            return (
              <tr key={a.id}>
                <th scope="row"><span className="acct"><AccountDot slot={slots.get(a.id)} /><span className="truncate" title={a.email}>{a.email}</span></span></th>
                <td><SyncCell account={a} now={now} /></td>
                <td className="num">{a.inboxUnread == null ? <NoData /> : count.format(a.inboxUnread)}</td>
                <td className="num">{waiting === undefined ? <NoData /> : count.format(waiting)}</td>
                <td>{aiAccount ? <AccountAiSwitch account={aiAccount} onChanged={ai.load} /> : <NoData />}</td>
                <td className="act">
                  <a className="open" href={gmailUrl(a.email)} target="_blank" rel="noreferrer">
                    Mở Gmail<span className="sr-only"> của {a.email}</span><Icon name="arrow" />
                  </a>
                </td>
              </tr>
            )
          })}
        </tbody>
        <tfoot>
          <tr>
            <th scope="row">Cộng</th>
            <td />
            <td className="num">{unread.length === 0 ? <NoData /> : count.format(sumOf(unread))}</td>
            <td className="num">{reviewByAccount.size === 0 ? <NoData /> : count.format(sumOf([...reviewByAccount.values()]))}</td>
            <td />
            <td />
          </tr>
        </tfoot>
      </table>
    </section>
  )
}

function Diagnostics({ accounts }: { accounts: Account[] }) {
  const [target, setTarget] = useState('')
  const [busy, setBusy] = useState(false)
  const [output, setOutput] = useState<string | null>(null)
  const accountId = target || String(accounts[0]?.id ?? '')

  async function run(url: string) {
    setBusy(true)
    setOutput('Đang chạy...')
    try {
      setOutput(JSON.stringify(await api('POST', url), null, 2))
    } catch (err) {
      setOutput(JSON.stringify({ error: String(err) }, null, 2))
    } finally {
      setBusy(false)
    }
  }

  const accountUrl = (action: string) => `/api/accounts/${encodeURIComponent(accountId)}/${action}`
  return (
    <details className="diag">
      <summary>Chẩn đoán</summary>
      <label className="field">
        <span>Tài khoản</span>
        <select value={accountId} onChange={e => setTarget(e.target.value)} disabled={accounts.length === 0}>
          {accounts.map(a => <option key={a.id} value={String(a.id)}>{a.email}</option>)}
        </select>
      </label>
      <div className="buttons">
        <button type="button" disabled={busy || !accountId} onClick={() => run(accountUrl('probe'))}>Gọi thử Gmail API</button>
        <button type="button" disabled={busy || !accountId} onClick={() => run(accountUrl('claude-login-check'))}>Kiểm thư Claude-Login</button>
        <button type="button" disabled={busy} onClick={() => run('/api/ai/probe')}>Phân loại 5 thư giả</button>
        <button type="button" disabled={busy} onClick={() => run('/api/ai/init-check')}>Kiểm những gì Claude nạp</button>
      </div>
      <p className="hint">Hai nút cuối gọi Claude bằng gói của bạn. Phân loại 5 thư giả dùng đúng prompt của AI, chỉ chạy khi AI đang bật và tính vào trần lượt gọi trong ngày.</p>
      {output && <pre className="output">{output}</pre>}
    </details>
  )
}

function MachineCard({ machine, accounts }: { machine: MachineStatus | null; accounts: Account[] }) {
  const rows: [string, string, boolean][] = machine ? [
    ['client_secret.json', machine.clientSecretFound ? 'Có' : `Chưa có, đặt vào ${machine.clientSecretPath}`, !machine.clientSecretFound],
    ['claude.exe', machine.claudePath ?? 'Không tìm thấy', machine.claudePath === null],
    ['Model', machine.claudeModel, false],
    ['Dữ liệu', machine.dataDir, false],
  ] : []
  return (
    <section className="card machine" aria-labelledby="machine-title">
      <header className="card-head"><h2 id="machine-title">Máy này</h2></header>
      {machine === null ? <p className="hint">Đang đọc cài đặt...</p> : (
        <dl className="kv">
          {rows.map(([label, value, bad]) => (
            <div key={label}>
              <dt>{label}</dt>
              <dd className={bad ? 'bad' : undefined} title={value}>{value}</dd>
            </div>
          ))}
        </dl>
      )}
      <Diagnostics accounts={accounts} />
    </section>
  )
}

function NoAccounts({ connecting, onConnect }: { connecting: boolean; onConnect: () => void }) {
  return (
    <section className="card">
      <div className="empty first-run">
        <span className="empty-mark"><Icon name="inbox" /></span>
        <div>
          <p className="empty-title">Chưa có tài khoản nào</p>
          <p className="hint">Kết nối tài khoản Gmail đầu tiên để thấy số thư chưa đọc, thư chờ duyệt và trạng thái đồng bộ ở đây.</p>
        </div>
        <button type="button" className="primary" onClick={onConnect} disabled={connecting}>Kết nối tài khoản Gmail</button>
      </div>
    </section>
  )
}

export function Overview({ accounts, listError, lastLoaded, machine, flash, connecting, onConnect, onReload }: {
  accounts: Account[] | null; listError: string | null; lastLoaded: number | null; machine: MachineStatus | null
  flash: string | null; connecting: boolean; onConnect: () => void; onReload: () => Promise<void>
}) {
  const now = useNow()
  const ai = useAiStatus()
  const [jobs, setJobs] = useState<ResortJob[] | null>(null)
  const [jobsError, setJobsError] = useState<string | null>(null)
  const [reviewByAccount, setReviewByAccount] = useState<Map<string, number>>(() => new Map())
  const accountIds = (accounts ?? []).map(a => a.id).join(',')

  useEffect(() => {
    let live = true
    client.resort.list()
      .then(list => { if (live) { setJobs(list); setJobsError(null) } })
      .catch(err => { if (live) setJobsError(`Chưa đọc được các lượt Sắp xếp lại (${failureReason(err)}).`) })
    void reviewCounts(accountIds ? accountIds.split(',') : []).then(counts => { if (live) setReviewByAccount(counts) })
    return () => { live = false }
  }, [accountIds, lastLoaded])

  let body: ReactNode = <p className="hint">Đang tải tài khoản...</p>
  if (accounts?.length === 0) body = <NoAccounts connecting={connecting} onConnect={onConnect} />
  else if (accounts) body = (
    <>
      <TodoList accounts={accounts} now={now} needsReview={ai.status?.needsReview ?? (ai.error ? 0 : null)} jobs={jobs} jobsError={jobsError}
        connecting={connecting} onConnect={onConnect} onReload={onReload} />
      <AccountsTable accounts={accounts} now={now} reviewByAccount={reviewByAccount} ai={ai} />
    </>
  )

  return (
    <>
      <div className="screen-head head-row">
        <div>
          <h1 tabIndex={-1}>Tổng quan</h1>
          {lastLoaded && (
            <p className="meta head-meta">
              {accounts?.length ?? 0} tài khoản · tự làm mới mỗi 15 giây · lần cuối {clockTime.format(lastLoaded)}
            </p>
          )}
        </div>
        <button type="button" onClick={onConnect} disabled={connecting}>{connecting ? 'Đang mở Google...' : 'Kết nối tài khoản'}</button>
      </div>
      <output className="flash">{flash && <span className="notice">{flash}</span>}</output>
      {listError && (
        <p className="notice error" role="alert">
          <Icon name="alert" />
          <span>
            {listError}{lastLoaded ? ` Số liệu dưới đây lấy lúc ${clockTime.format(lastLoaded)}.` : ' Tidybox có đang chạy không?'}{' '}
            <button type="button" className="text" onClick={onReload}>Thử lại</button>
          </span>
        </p>
      )}
      {body}
      <div className="overview-foot">
        <AiCard ai={ai} onChanged={onReload} />
        <MachineCard machine={machine} accounts={accounts ?? []} />
      </div>
    </>
  )
}
