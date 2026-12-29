import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { AccountAiSwitch, AiCard, useAiStatus, type AiState } from '../ai'
import { api, failureReason, reviewCounts, type Account, type MachineStatus, type ResortJob } from '../api'
import { client } from '../client'
import { ResumeRulesButton } from '../overview'
import { waitsForApply } from '../resort'
import { AccountDot, accountSlots, ago, clockTime, count, dayTime, Icon, NoData, type IconName } from '../ui'
import { useData } from './data'
import { dayMonth, Empty, ErrorNote, Frame } from './parts'

type Health = 'reauth' | 'stale' | 'gap' | 'pending' | 'ok'
type Todo = { key: string; icon: IconName; tone?: 'neg' | 'warn'; text: ReactNode; action?: ReactNode }

const STALE_AFTER_MS = 2 * 60_000
const TICK_MS = 5_000
const REFRESH_MS = 15_000
const UNSORTED = 'AI chưa xếp'

function healthOf(account: Account, now: number): Health {
  if (account.status === 'NeedsReauth') return 'reauth'
  if (!account.lastSyncAtUtc) return 'pending'
  if (now - Date.parse(account.lastSyncAtUtc) > STALE_AFTER_MS) return 'stale'
  return account.gapFromUtc ? 'gap' : 'ok'
}

function useNow(): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const tick = () => { if (!document.hidden) setNow(Date.now()) }
    const timer = setInterval(tick, TICK_MS)
    document.addEventListener('visibilitychange', tick)
    return () => {
      clearInterval(timer)
      document.removeEventListener('visibilitychange', tick)
    }
  }, [])
  return now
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
      <button type="button" className="text" onClick={() => void start()} disabled={busy}>{busy ? 'Đang bắt đầu...' : label}<span className="sr-only"> cho {account.email}</span></button>
      {error && <span className="inline-error" role="alert"><Icon name="alert" />{error}</span>}
    </>
  )
}

function accountTodos(account: Account, now: number, connecting: boolean, onConnect: () => void, onReload: () => Promise<void>): Todo[] {
  const { id, email } = account
  const health = healthOf(account, now)
  const todos: Todo[] = []
  if (health === 'reauth') todos.push({
    key: `reauth-${id}`, icon: 'alert', tone: 'neg', text: <>Cần kết nối lại <b>{email}</b></>,
    action: <button type="button" className="danger" onClick={onConnect} disabled={connecting}>Kết nối lại<span className="sr-only"> {email}</span></button>,
  })
  if (health === 'stale') todos.push({
    key: `stale-${id}`, icon: 'clock', tone: 'warn',
    text: <><b>{email}</b> chưa đồng bộ được, lần cuối {ago(account.lastSyncAtUtc!, now)}{account.syncError && `. ${account.syncError}`}</>,
  })
  if (account.gapFromUtc && account.gapToUtc) todos.push({
    key: `gap-${id}`, icon: 'clock', tone: 'warn',
    text: <><b>{email}</b> hở từ {dayTime.format(Date.parse(account.gapFromUtc))} đến {dayTime.format(Date.parse(account.gapToUtc))}: thư đến trong khoảng này chưa được xử lý</>,
    action: account.status === 'Connected' && <ResortButton account={account} fromUtc={account.gapFromUtc} toUtc={account.gapToUtc} label="Sắp xếp lại khoảng này" />,
  })
  if (account.status === 'Connected' && account.oldMail === 'missing') todos.push({
    key: `old-${id}`, icon: 'inbox', text: <><b>{email}</b>: chưa nạp thư trước {dayMonth(account.connectedAtUtc)}, thư cũ chưa được xếp</>,
    action: <ResortButton account={account} fromUtc={null} toUtc={new Date(now).toISOString()} label="Nạp thư cũ" />,
  })
  if (account.oldMail === 'loading') todos.push({
    key: `loading-${id}`, icon: 'clock', text: <>Đang nạp thư cũ của <b>{email}</b>. Xong thì bấm Áp dụng ở Sắp xếp lại.</>,
    action: <a href="#/sap-xep">Xem tiến độ</a>,
  })
  if (account.rulesPaused) todos.push({
    key: `paused-${id}`, icon: 'pause', text: <><b>{email}</b>: luật tự dừng vì xếp hơn 200 thư trong 1 giờ. Thư mới vẫn được lưu, chưa được xếp.</>,
    action: <ResumeRulesButton account={account} onDone={onReload} />,
  })
  return todos
}

function TodoList({ accounts, now, jobs, jobsError, connecting, onConnect, onReload }: {
  accounts: Account[]; now: number; jobs: ResortJob[] | null; jobsError: string | null; connecting: boolean; onConnect: () => void; onReload: () => Promise<void>
}) {
  const waiting = jobs?.filter(waitsForApply).length ?? 0
  const rank = { neg: 0, warn: 1, none: 2 }
  const todos = accounts.flatMap(a => accountTodos(a, now, connecting, onConnect, onReload)).sort((a, b) => rank[a.tone ?? 'none'] - rank[b.tone ?? 'none'])
  if (waiting > 0) todos.push({
    key: 'resort', icon: 'resort', text: <><b>{count.format(waiting)} lượt</b> Sắp xếp lại đã quét xong, chờ Áp dụng</>, action: <a href="#/sap-xep">Xem lượt</a>,
  })
  if (jobsError) todos.push({ key: 'resort-error', icon: 'alert', text: jobsError })
  const first = accounts.filter(a => healthOf(a, now) === 'pending').length
  return (
    <section className="card" aria-labelledby="todo-title">
      <header className="card-head"><h2 id="todo-title">Việc cần làm</h2></header>
      {todos.length === 0
        ? <p className="row">{jobs === null ? 'Đang kiểm việc cần làm...' : <><Icon name="check" />
            {first === 0 ? `Không có việc nào. Cả ${accounts.length} tài khoản đang đồng bộ bình thường.` : `Không có việc nào. ${first} tài khoản đang chờ đồng bộ lần đầu.`}</>}</p>
        : <ul>{todos.map(t => (
            <li key={t.key} className={`todo ${t.tone ?? ''}`}><Icon name={t.icon} /><span>{t.text}</span>{t.action && <span className="end">{t.action}</span>}</li>
          ))}</ul>}
    </section>
  )
}

function Sync({ account, now }: { account: Account; now: number }) {
  const health = healthOf(account, now)
  return (
    <span className="sync">
      {health === 'reauth' && <span className="st neg"><Icon name="alert" />Cần kết nối lại</span>}
      {health === 'stale' && <span className="st warn"><Icon name="clock" />Chưa đồng bộ được</span>}
      {health === 'pending' && <span className="st"><Icon name="clock" />Chờ lượt đầu</span>}
      {(health === 'ok' || health === 'gap') && <span className="st"><Icon name="check" />{ago(account.lastSyncAtUtc!, now)}</span>}
      {account.gapFromUtc && <span className="st warn"><Icon name="clock" />Hở</span>}
      {account.rulesPaused && <span className="st"><Icon name="pause" />Luật dừng</span>}
    </span>
  )
}

const sum = (values: number[]) => (values.length === 0 ? <NoData /> : count.format(values.reduce((a, b) => a + b, 0)))

function AccountsTable({ accounts, now, waiting, ai }: { accounts: Account[]; now: number; waiting: Map<string, number>; ai: AiState }) {
  const slots = accountSlots(accounts)
  const rows = [...accounts].sort((a, b) => a.email.localeCompare(b.email))
  return (
    <section className="card" aria-labelledby="accounts-title">
      <header className="card-head"><h2 id="accounts-title">Tài khoản</h2></header>
      <table>
        <thead><tr>
          <th scope="col">Tài khoản</th><th scope="col">Đồng bộ</th><th scope="col" className="num">Chưa đọc</th><th scope="col" className="num">Chờ duyệt</th>
          <th scope="col">AI{ai.status && !ai.status.enabled && ' (đang tắt)'}</th><th scope="col"><span className="sr-only">Mở Gmail</span></th>
        </tr></thead>
        <tbody>
          {rows.map(a => {
            const aiAccount = ai.status?.accounts.find(x => x.id === a.id)
            const toReview = waiting.get(a.id)
            return (
              <tr key={a.id}>
                <th scope="row" className="acct"><span className="row"><AccountDot slot={slots.get(a.id)} /><b className="truncate" title={a.email}>{a.email}</b></span></th>
                <td><Sync account={a} now={now} /></td>
                <td className="num">{a.inboxUnread == null ? <NoData /> : count.format(a.inboxUnread)}</td>
                <td className="num">{toReview === undefined ? <NoData /> : count.format(toReview)}</td>
                <td>{aiAccount ? <AccountAiSwitch account={aiAccount} onChanged={ai.load} /> : <NoData />}</td>
                <td className="num"><a href={`https://mail.google.com/mail/?authuser=${encodeURIComponent(a.email)}`} target="_blank" rel="noreferrer">Mở Gmail<span className="sr-only"> của {a.email}</span></a></td>
              </tr>
            )
          })}
        </tbody>
        <tfoot><tr>
          <th scope="row">Cộng</th><td /><td className="num">{sum(rows.flatMap(a => a.inboxUnread ?? []))}</td><td className="num">{sum([...waiting.values()])}</td><td /><td />
        </tr></tfoot>
      </table>
    </section>
  )
}

function Waiting({ onCategory }: { onCategory: (category: string) => void }) {
  const fetchFacets = useCallback(() => client.review.list('take=1'), [])
  const { data, error } = useData('facets', fetchFacets, 'số thư chờ duyệt', REFRESH_MS)
  // The API groups by the AI's answer, and a failed mail has none.
  const facets = [...(data?.facets ?? [])].sort((a, b) => b.count - a.count)
  const most = Math.max(1, ...facets.map(f => f.count))
  return (
    <section className="card" aria-labelledby="waiting-title">
      <header className="card-head">
        <h2 id="waiting-title">{data ? <><span data-n="waiting">{count.format(data.total)}</span> thư chờ duyệt</> : 'Thư chờ duyệt'}</h2>
        <a className="btn primary" href="#/duyet">Mở Duyệt</a>
      </header>
      {error && !data && <p>{error}</p>}
      {data?.total === 0 && <p className="meta">Không còn thư nào chờ duyệt.</p>}
      <div className="dist">
        {facets.map(f => (
          <button key={f.category ?? ''} type="button" className="bare" onClick={() => onCategory(f.category ?? '')}>
            <span>{f.category ?? UNSORTED}</span><i style={{ width: `${(f.count / most) * 100}%` }} /><b className="num">{count.format(f.count)}</b><span className="sr-only"> thư, mở ở Duyệt</span>
          </button>
        ))}
      </div>
    </section>
  )
}

function Diagnostics({ accounts }: { accounts: Account[] }) {
  const [target, setTarget] = useState('')
  const [busy, setBusy] = useState(false)
  const [output, setOutput] = useState<string | null>(null)
  const accountId = target || (accounts[0]?.id ?? '')
  async function run(url: string) {
    setBusy(true)
    setOutput('Đang chạy...')
    setOutput(JSON.stringify(await api('POST', url).catch(err => ({ error: String(err) })), null, 2))
    setBusy(false)
  }
  const accountUrl = (action: string) => `/api/accounts/${encodeURIComponent(accountId)}/${action}`
  return (
    <details>
      <summary>Chẩn đoán</summary>
      <div className="stack tight">
        <label className="field"><span>Tài khoản</span>
          <select value={accountId} onChange={e => setTarget(e.target.value)} disabled={accounts.length === 0}>
            {accounts.map(a => <option key={a.id} value={a.id}>{a.email}</option>)}
          </select>
        </label>
        <button type="button" disabled={busy || !accountId} onClick={() => void run(accountUrl('probe'))}>Gọi thử Gmail API</button>
        <button type="button" disabled={busy || !accountId} onClick={() => void run(accountUrl('claude-login-check'))}>Kiểm thư Claude-Login</button>
        <button type="button" disabled={busy} onClick={() => void run('/api/ai/probe')}>Phân loại 5 thư giả</button>
        <button type="button" disabled={busy} onClick={() => void run('/api/ai/init-check')}>Kiểm những gì Claude nạp</button>
        <p className="meta">Hai nút cuối gọi Claude bằng gói của bạn. Phân loại 5 thư giả dùng đúng prompt của AI, chỉ chạy khi AI đang bật và tính vào trần lượt gọi trong ngày.</p>
        {output && <pre tabIndex={0}>{output}</pre>}
      </div>
    </details>
  )
}

function Machine({ machine, accounts }: { machine: MachineStatus | null; accounts: Account[] }) {
  const rows: [string, string, boolean][] = machine ? [
    ['client_secret.json', machine.clientSecretFound ? 'Có' : `Chưa có, đặt vào ${machine.clientSecretPath}`, !machine.clientSecretFound],
    ['claude.exe', machine.claudePath ?? 'Không tìm thấy', machine.claudePath === null],
    ['Model', machine.claudeModel, false], ['Dữ liệu', machine.dataDir, false],
  ] : []
  return (
    <section className="card" aria-labelledby="machine-title">
      <header className="card-head"><h2 id="machine-title">Máy này</h2></header>
      {machine === null ? <p className="meta">Đang đọc cài đặt...</p>
        : <dl className="kv">{rows.map(([label, value, bad]) => <div key={label}><dt>{label}</dt><dd className={bad ? 'bad' : undefined} title={value}>{value}</dd></div>)}</dl>}
      <Diagnostics accounts={accounts} />
    </section>
  )
}

export function Overview({ accounts, listError, lastLoaded, machine, connecting, onConnect, onReload, onCategory }: {
  accounts: Account[] | null; listError: string | null; lastLoaded: number | null; machine: MachineStatus | null; connecting: boolean
  onConnect: () => void; onReload: () => Promise<void>; onCategory: (category: string) => void
}) {
  const now = useNow()
  const ai = useAiStatus()
  const { data: jobs, error: jobsError } = useData('resort', client.resort.list, 'các lượt Sắp xếp lại', REFRESH_MS)
  const accountIds = (accounts ?? []).map(a => a.id).join(',')
  const fetchCounts = useCallback(() => reviewCounts(accountIds ? accountIds.split(',') : []), [accountIds])
  const { data: waiting } = useData('review-counts', fetchCounts, 'số thư chờ duyệt', REFRESH_MS)

  return (
    <Frame title="Tổng quan"
      head={<>
        <span className="meta truncate">{lastLoaded && `Tự làm mới mỗi 15 giây, lần cuối ${clockTime.format(lastLoaded)}`}</span>
        <button type="button" className="end" onClick={onConnect} disabled={connecting}>{connecting ? 'Đang mở Google...' : 'Kết nối tài khoản'}</button>
      </>}
      notes={<ErrorNote text={listError} at={lastLoaded} onRetry={() => void onReload()} />}>
      <div className="scroll">
        {accounts?.length === 0 ? (
          <div className="card">
            <Empty title="Chưa có tài khoản nào" action={<button type="button" className="primary" onClick={onConnect} disabled={connecting}>Kết nối tài khoản Gmail</button>}>
              Kết nối tài khoản Gmail đầu tiên để thấy thư chưa đọc, thư chờ duyệt và trạng thái đồng bộ.
            </Empty>
          </div>
        ) : (
          <div className="ov">
            {accounts === null ? <p role="status" className="card">{listError ? 'Tidybox có đang chạy không?' : 'Đang tải tài khoản...'}</p> : (
              <>
                <TodoList accounts={accounts} now={now} jobs={jobs} jobsError={jobsError} connecting={connecting} onConnect={onConnect} onReload={onReload} />
                <AccountsTable accounts={accounts} now={now} waiting={waiting ?? new Map()} ai={ai} />
                <Waiting onCategory={onCategory} />
              </>
            )}
            <div className="ov-side">
              <AiCard ai={ai} onChanged={onReload} />
              <Machine machine={machine} accounts={accounts ?? []} />
            </div>
          </div>
        )}
      </div>
    </Frame>
  )
}
