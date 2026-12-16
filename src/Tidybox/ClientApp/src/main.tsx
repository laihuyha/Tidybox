import '@fontsource-variable/public-sans'
import './app.css'
import { StrictMode, useCallback, useEffect, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { Activity } from './activity'
import { ScreenBoundary } from './boundary'
import { failureReason, type Account, type MachineStatus } from './api'
import { client } from './client'
import { Overview } from './overview'
import { usePolling } from './polling'
import { Resort } from './resort'
import { Review } from './review'
import { Rules } from './rules'
import { applyTheme, clockTime, ConfirmHost, count, Icon, Mark, savedMode, saveMode, ThemeMenu, type IconName, type ThemeMode } from './ui'

type Route = 'overview' | 'rules' | 'review' | 'activity' | 'resort'

const REFRESH_MS = 15_000
const BADGE_MAX = 999
const ROUTES: [Route, string, string, IconName][] = [
  ['overview', '#/', 'Tổng quan', 'overview'], ['review', '#/duyet', 'Duyệt', 'review'], ['rules', '#/luat', 'Luật', 'rules'],
  ['activity', '#/nhat-ky', 'Nhật ký', 'activity'], ['resort', '#/sap-xep', 'Sắp xếp lại', 'resort'],
]

const CONNECT_ERRORS: Record<string, string> = {
  state: 'Phiên kết nối hết hạn hoặc không hợp lệ. Bấm "Kết nối tài khoản" lại.',
  denied: 'Bạn đã huỷ hoặc từ chối cấp quyền.',
  setup: 'Chưa có client_secret.json.',
  exchange: 'Google không đổi được mã đăng nhập. Thử lại.',
  scope: 'Chưa cấp quyền Gmail. Kết nối lại và tick ô quyền Gmail.',
  profile: 'Không đọc được hồ sơ Gmail của tài khoản.',
  internal: 'Lỗi trong Tidybox khi lưu kết nối. Xem log của cửa sổ đang chạy rồi thử lại.',
}

const routeOf = (hash: string): Route => ROUTES.find(([, href]) => href === hash)?.[0] ?? 'overview'

function isGoogleSignIn(url: string): boolean {
  try {
    return new URL(url).origin === 'https://accounts.google.com'
  } catch {
    return false
  }
}

function useRoute(): Route {
  const [route, setRoute] = useState(() => routeOf(location.hash))
  const shown = useRef(route)
  useEffect(() => {
    const onHash = () => setRoute(routeOf(location.hash))
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])
  useEffect(() => {
    document.title = `${ROUTES.find(([r]) => r === route)![2]} · Tidybox`
    if (shown.current === route) return
    shown.current = route
    window.scrollTo(0, 0)
    document.querySelector<HTMLElement>('main h1')?.focus()
  }, [route])
  return route
}

function ReviewBadge({ total }: { total: number }) {
  return (
    <span className="rail-badge">
      <span aria-hidden="true">{total > BADGE_MAX ? `${BADGE_MAX}+` : count.format(total)}</span>
      <span className="sr-only">, {count.format(total)} thư chờ</span>
    </span>
  )
}

function Rail({ route, toReview, listError, lastLoaded, mode, onMode, onRetry }: {
  route: Route; toReview: number | null; listError: string | null; lastLoaded: number | null
  mode: ThemeMode; onMode: (m: ThemeMode) => void; onRetry: () => void
}) {
  return (
    <nav className="rail" aria-label="Màn hình">
      <span className="rail-logo" title="Tidybox"><Mark /><span className="sr-only">Tidybox</span></span>
      <ul className="rail-nav">
        {ROUTES.map(([value, href, label, icon]) => (
          <li key={value}>
            <a className="rail-item" href={href} aria-current={route === value ? 'page' : undefined}>
              <Icon name={icon} />
              <span className="rail-tip">{label}</span>
              {value === 'review' && toReview !== null && toReview > 0 && <ReviewBadge total={toReview} />}
            </a>
          </li>
        ))}
      </ul>
      <div className="rail-foot">
        {listError && (
          <button type="button" className="rail-item" onClick={onRetry}>
            <Icon name="alert" />
            <span className="rail-tip">
              Không tải được danh sách tài khoản{lastLoaded ? ` · lần cuối ${clockTime.format(lastLoaded)}` : ''} · bấm để thử lại
            </span>
          </button>
        )}
        <ThemeMenu mode={mode} onMode={onMode} />
      </div>
    </nav>
  )
}

function App() {
  const route = useRoute()
  const [accounts, setAccounts] = useState<Account[] | null>(null)
  const [listError, setListError] = useState<string | null>(null)
  const [lastLoaded, setLastLoaded] = useState<number | null>(null)
  const [machine, setMachine] = useState<MachineStatus | null>(null)
  const [flash, setFlash] = useState<string | null>(null)
  const [connecting, setConnecting] = useState(false)
  const [mode, setMode] = useState<ThemeMode>(savedMode)
  const [toReview, setToReview] = useState<number | null>(null)

  useEffect(() => applyTheme(mode), [mode])
  // On Duyệt the screen's own list sets the badge; this poll would put back an older count.
  const onReview = useRef(route === 'review')
  useEffect(() => { onReview.current = route === 'review' }, [route])

  const latestLoad = useRef(0)
  const loadAccounts = useCallback(async () => {
    const load = ++latestLoad.current
    try {
      const { ok, status, body } = await client.accounts.list()
      if (load !== latestLoad.current) return
      if (!ok || !Array.isArray(body)) throw new Error(`HTTP ${status}`)
      setAccounts(body)
      setLastLoaded(Date.now())
      setListError(null)
    } catch (err) {
      if (load === latestLoad.current) setListError(`Không tải được danh sách tài khoản (${failureReason(err)}).`)
    }
    client.ai.status().then(r => { if (r.ok && r.body && !onReview.current) setToReview(r.body.needsReview) }).catch(() => {})
  }, [])

  useEffect(() => {
    const query = new URLSearchParams(location.search)
    if (query.has('connected')) setFlash('Đã kết nối tài khoản.')
    else if (query.has('error')) setFlash(CONNECT_ERRORS[query.get('error') ?? ''] ?? 'Kết nối thất bại.')
    if (location.search) history.replaceState(null, '', location.pathname + location.hash)

    client.status()
      .then(r => r.ok && r.body ? setMachine(r.body) : setFlash(`Không đọc được cài đặt (HTTP ${r.status}).`))
      .catch(err => setFlash(`Không đọc được cài đặt: ${failureReason(err)}.`))

    const onPageShow = (e: PageTransitionEvent) => { if (e.persisted) setConnecting(false) }
    window.addEventListener('pageshow', onPageShow)
    return () => window.removeEventListener('pageshow', onPageShow)
  }, [])

  usePolling(loadAccounts, REFRESH_MS)

  function chooseMode(value: ThemeMode) {
    setMode(value)
    saveMode(value)
  }

  async function connect() {
    setConnecting(true)
    setFlash(null)
    try {
      const { ok, status, body } = await client.accounts.connect()
      if (ok && body?.url && isGoogleSignIn(body.url)) return location.assign(body.url)
      setFlash(status === 409 ? CONNECT_ERRORS.setup : `Không bắt đầu kết nối được (HTTP ${status}).`)
    } catch (err) {
      setFlash(`Không bắt đầu kết nối được: ${failureReason(err)}.`)
    }
    setConnecting(false)
  }

  const reload = () => loadAccounts()
  return (
    <div className="shell">
      <Rail route={route} toReview={toReview} listError={listError} lastLoaded={lastLoaded} mode={mode} onMode={chooseMode}
        onRetry={() => void reload()} />
      <main className="page">
        <ScreenBoundary key={route}>
          {route === 'rules' && <Rules accounts={accounts} onReload={reload} />}
          {route === 'review' && <Review accounts={accounts} onTotal={setToReview} />}
          {route === 'activity' && <Activity accounts={accounts} />}
          {route === 'resort' && <Resort accounts={accounts} />}
          {route === 'overview' && <Overview accounts={accounts} listError={listError} lastLoaded={lastLoaded} machine={machine} flash={flash}
                connecting={connecting} onConnect={connect} onReload={reload} />}
        </ScreenBoundary>
      </main>
      <ConfirmHost />
    </div>
  )
}

applyTheme(savedMode())
createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>)
