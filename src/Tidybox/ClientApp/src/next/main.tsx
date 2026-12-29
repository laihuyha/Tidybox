import '@fontsource-variable/archivo'
import './next.css'
import { StrictMode, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { failureReason, type Account, type MachineStatus } from '../api'
import { ScreenBoundary } from '../boundary'
import { client } from '../client'
import { usePolling } from '../polling'
import { ConfirmHost, count, Icon, type IconName } from '../ui'
import { openWith } from './choice'
import { Log } from './log'
import { applyLook, AXES, DEFAULT_LOOK, onSystemMode, savedLook, saveLook, type Axis, type Look } from './look'
import { change, FAST, rise, screen } from './motion'
import { Overview } from './overview'
import { isGuarded, mayLeave, say, SideSlot, ToastHost } from './parts'
import { Review, reviewBusy } from './review'
import { Rules } from './rules'
import { Sort } from './sort'

type Route = 'overview' | 'review' | 'rules' | 'log' | 'sort'
const ROUTES: [Route, string, string, IconName][] = [
  ['overview', '#/', 'Tổng quan', 'overview'], ['review', '#/duyet', 'Duyệt', 'review'], ['rules', '#/luat', 'Luật', 'rules'],
  ['log', '#/nhat-ky', 'Nhật ký', 'activity'], ['sort', '#/sap-xep', 'Sắp xếp lại', 'resort'],
]
const REFRESH_MS = 15_000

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
const isGoogleSignIn = (url: string) => URL.canParse(url) && new URL(url).origin === 'https://accounts.google.com'

function useRoute(): Route {
  const [route, setRoute] = useState(() => routeOf(location.hash))
  const shown = useRef(location.hash)
  useEffect(() => {
    const onHash = async () => {
      const to = location.hash
      if (routeOf(to) === routeOf(shown.current)) return
      if (!(await mayLeave())) return history.replaceState(null, '', shown.current || '#/')
      shown.current = to
      screen(() => setRoute(routeOf(to)))
    }
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])
  const first = useRef(true)
  useEffect(() => {
    document.title = `${ROUTES.find(([r]) => r === route)![2]} · Tidybox`
    if (!first.current) document.querySelector<HTMLElement>('main h1')?.focus()
    first.current = false
  }, [route])
  return route
}

function LookMenu({ look, onLook }: { look: Look; onLook: (look: Look, theme: boolean) => void }) {
  async function backToOld() {
    if (await mayLeave()) openWith(false)
  }
  return (
    <>
      <button type="button" className="bare nv look-open" popoverTarget="look-menu" aria-haspopup="dialog"><Icon name="theme" />Giao diện</button>
      <div id="look-menu" className="menu" popover="auto" role="dialog" aria-label="Giao diện"
        onToggle={e => {
          if ((e.nativeEvent as ToggleEvent).newState !== 'open') return
          rise(e.currentTarget, FAST, 6)
          e.currentTarget.querySelector<HTMLElement>('[aria-pressed=true]')?.focus()
        }}>
        <label className="row"><b>Giao diện mới</b>
          <span className="switch end"><input type="checkbox" role="switch" checked onChange={() => void backToOld()} /></span>
        </label>
        <p className="meta">Tắt để về giao diện cũ, đúng màn đang xem.</p>
        {(Object.keys(AXES) as Axis[]).map(axis => (
          <div key={axis} className="sg" role="group" aria-label={AXES[axis].label}>
            <span>{AXES[axis].label}</span>
            <div>
              {AXES[axis].options.map(([value, text]) => (
                <button key={value} type="button" className="bare" aria-pressed={look[axis] === value}
                  onClick={() => onLook({ ...look, [axis]: value }, axis === 'mode')}>{text}</button>
              ))}
            </div>
          </div>
        ))}
        <button type="button" className="text" onClick={() => onLook(DEFAULT_LOOK, true)}>Về mặc định</button>
      </div>
    </>
  )
}

function App() {
  const route = useRoute()
  const [accounts, setAccounts] = useState<Account[] | null>(null)
  const [listError, setListError] = useState<string | null>(null)
  const [lastLoaded, setLastLoaded] = useState<number | null>(null)
  const [machine, setMachine] = useState<MachineStatus | null>(null)
  const [connecting, setConnecting] = useState(false)
  const [toReview, setToReview] = useState<number | null>(null)
  const [look, setLook] = useState(savedLook)
  const [picked, setPicked] = useState('')
  const [slot, setSlot] = useState<HTMLElement | null>(null)
  const startCategory = useRef<string | null>(null)
  const accountId = accounts === null || accounts.some(a => a.id === picked) ? picked : ''

  useEffect(() => onSystemMode(() => applyLook(look)), [look])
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
  usePolling(loadAccounts, REFRESH_MS)

  useEffect(() => {
    const query = new URLSearchParams(location.search)
    if (query.has('connected')) say('Đã kết nối tài khoản.')
    else if (query.has('error')) say(CONNECT_ERRORS[query.get('error') ?? ''] ?? 'Kết nối thất bại.')
    if (location.search) history.replaceState(null, '', location.pathname + location.hash)
    client.status()
      .then(r => r.ok && r.body ? setMachine(r.body) : say(`Không đọc được cài đặt (HTTP ${r.status}).`))
      .catch(err => say(`Không đọc được cài đặt: ${failureReason(err)}.`))

    const onPageShow = (e: PageTransitionEvent) => { if (e.persisted) setConnecting(false) }
    const onLeave = (e: BeforeUnloadEvent) => { if (isGuarded() || reviewBusy()) e.preventDefault() }
    window.addEventListener('pageshow', onPageShow)
    window.addEventListener('beforeunload', onLeave)
    return () => {
      window.removeEventListener('pageshow', onPageShow)
      window.removeEventListener('beforeunload', onLeave)
    }
  }, [])

  function chooseLook(next: Look, theme: boolean) {
    const apply = () => { applyLook(next); setLook(next) }
    if (theme) screen(apply, true)
    else change(apply, { leave: false })
    saveLook(next)
  }

  async function connect() {
    setConnecting(true)
    try {
      const { ok, status, body } = await client.accounts.connect()
      if (ok && body?.url && isGoogleSignIn(body.url)) return location.assign(body.url)
      say(status === 409 ? CONNECT_ERRORS.setup : `Không bắt đầu kết nối được (HTTP ${status}).`)
    } catch (err) {
      say(`Không bắt đầu kết nối được: ${failureReason(err)}.`)
    }
    setConnecting(false)
  }

  function openCategory(category: string) {
    startCategory.current = category
    setPicked('')
    location.hash = '#/duyet'
  }

  const side = useMemo(() => ({ slot, onAccount: (id: string) => change(() => setPicked(id), { leave: false }) }), [slot])
  const common = { accounts, accountId }
  return (
    <SideSlot value={side}>
      <div className="wrap">
        <div className="side">
          <span className="logo"><Icon name="inbox" />Tidybox</span>
          <nav aria-label="Màn hình">
            {ROUTES.map(([value, href, label, icon]) => (
              <a key={value} className="nv" href={href} aria-current={route === value ? 'page' : undefined}>
                <Icon name={icon} />{label}
                {value === 'review' && toReview !== null && toReview > 0 && (
                  <span className="end"><span data-n="nav">{count.format(toReview)}</span><span className="sr-only"> thư chờ</span></span>
                )}
              </a>
            ))}
          </nav>
          <div ref={setSlot} />
          <LookMenu look={look} onLook={chooseLook} />
        </div>
        <ScreenBoundary key={route}>
          {route === 'overview' && <Overview accounts={accounts} listError={listError} lastLoaded={lastLoaded} machine={machine} connecting={connecting}
            onConnect={() => void connect()} onReload={loadAccounts} onCategory={openCategory} />}
          {route === 'review' && <Review {...common} startCategory={startCategory} onTotal={setToReview} />}
          {route === 'rules' && <Rules {...common} onReload={loadAccounts} />}
          {route === 'log' && <Log {...common} />}
          {route === 'sort' && <Sort {...common} />}
        </ScreenBoundary>
      </div>
      <ToastHost />
      <ConfirmHost />
    </SideSlot>
  )
}

applyLook(savedLook())
createRoot(document.getElementById('root')!, {
  // The shell itself broke: a blank page would leave no way back to the old look.
  onUncaughtError: error => { console.error('The new look crashed, going back to the old one', error); openWith(false) },
}).render(<StrictMode><App /></StrictMode>)
