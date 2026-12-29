import { createContext, useContext, useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import type { Account } from '../api'
import { AccountDot, accountSlots, clockTime, count, Icon } from '../ui'
import { FAST, play, rise } from './motion'

// What every screen gets from the shell: the accounts, and the account picked in the sidebar.
export type ScreenProps = { accounts: Account[] | null; accountId: string }

const TODAY_TIME = new Intl.DateTimeFormat('vi-VN', { hour: '2-digit', minute: '2-digit' })
const DAY_MONTH = new Intl.DateTimeFormat('vi-VN', { day: '2-digit', month: '2-digit' })
export const hourMinute = (iso: string) => TODAY_TIME.format(new Date(iso))
export const dayMonth = (iso: string) => DAY_MONTH.format(new Date(iso))
const sameDay = (a: Date, b: Date) => a.toDateString() === b.toDateString()
export const shortTime = (iso: string) => (sameDay(new Date(iso), new Date()) ? hourMinute(iso) : dayMonth(iso))

export function dayName(iso: string): string {
  const day = new Date(iso)
  const yesterday = new Date()
  yesterday.setDate(yesterday.getDate() - 1)
  if (sameDay(day, new Date())) return `Hôm nay, ${dayMonth(iso)}`
  return sameDay(day, yesterday) ? `Hôm qua, ${dayMonth(iso)}` : dayMonth(iso)
}

/* An open editor registers here; leaving its screen, its tab or the new look asks first. */
type Guard = () => Promise<boolean>
let guard: Guard | null = null
export const setGuard = (next: Guard | null) => { guard = next }
export const isGuarded = () => guard !== null
export async function mayLeave(): Promise<boolean> {
  if (guard && !(await guard())) return false
  guard = null
  return true
}

/* ---------- screen frame ---------- */
export function Frame({ title, head, notes, children }: { title: string; head?: ReactNode; notes?: ReactNode; children: ReactNode }) {
  return (
    <main className="main">
      <header className="head"><h1 tabIndex={-1}>{title}</h1>{head}</header>
      <div>{notes}</div>
      {children}
    </main>
  )
}

export function ErrorNote({ text, at, onRetry }: { text: string | null; at?: number | null; onRetry?: () => void }) {
  if (!text) return null
  return (
    <div className="note" role="alert">
      <Icon name="alert" />
      <span>{text}{at ? ` Số liệu dưới đây lấy lúc ${clockTime.format(at)}.` : ''}</span>
      {onRetry && <button type="button" className="text" onClick={onRetry}>Thử lại</button>}
    </div>
  )
}

export function Empty({ title, children, action }: { title: string; children: ReactNode; action?: ReactNode }) {
  return <div className="none"><Icon name="inbox" /><b>{title}</b><span>{children}</span>{action}</div>
}

const Bar = ({ w, h = 12 }: { w: number; h?: number }) => <span className="sk" style={{ width: `${w}%`, height: h }} />

export function SkeletonRows() {
  return (
    <div className="scroll" role="status">
      <span className="sr-only">Đang tải...</span>
      <div className="list">{[70, 52, 81, 60, 74, 48, 66].map(w => <div key={w} className="li sk-row"><Bar w={w} /><Bar w={80} /></div>)}</div>
    </div>
  )
}

export function SkeletonBoard() {
  return (
    <div className="peekwrap" role="status">
      <span className="sr-only">Đang tải...</span>
      <div className="board">
        {[5, 4, 6].map(n => (
          <div key={n} className="col">
            <header><Bar w={50} /><Bar w={100} h={30} /></header>
            <div className="cards">{Array.from({ length: n }, (_, i) => <div key={i} className="cd sk-card"><Bar w={55} /><Bar w={92} /><Bar w={38} /></div>)}</div>
          </div>
        ))}
      </div>
      <div className="peek"><div className="stack"><Bar w={90} h={20} /><Bar w={60} /><Bar w={100} h={64} /><Bar w={100} h={34} /></div></div>
    </div>
  )
}

export function Tabs<T extends string>({ label, value, options, onChange }: {
  label: string; value: T; options: [T, ReactNode][]; onChange: (value: T) => void
}) {
  const refs = useRef<(HTMLButtonElement | null)[]>([])
  function onKeyDown(e: KeyboardEvent, at: number) {
    const step = { ArrowRight: 1, ArrowLeft: -1 }[e.key]
    if (!step) return
    e.preventDefault()
    const next = (at + step + options.length) % options.length
    refs.current[next]?.focus()
    onChange(options[next][0])
  }
  return (
    <div className="tabs" role="tablist" aria-label={label}>
      {options.map(([key, text], at) => (
        <button key={key} ref={el => { refs.current[at] = el }} type="button" role="tab" className="bare" aria-selected={value === key}
          tabIndex={value === key ? 0 : -1} onClick={() => { if (key !== value) onChange(key) }} onKeyDown={e => onKeyDown(e, at)}>
          {text}
        </button>
      ))}
    </div>
  )
}

// The panel on the right. It scrolls back to the top and fades in when `subject` changes, not on a refresh.
export function Peek({ label, subject, children }: { label: string; subject: string; children: ReactNode }) {
  const box = useRef<HTMLElement>(null)
  const shown = useRef(subject)
  useEffect(() => {
    if (shown.current === subject) return
    shown.current = subject
    box.current?.scrollTo(0, 0)
    rise(box.current?.firstElementChild ?? null, FAST, 4)
  }, [subject])
  return <aside ref={box} className="peek" aria-label={label}><div className="stack">{children}</div></aside>
}

export function Account({ email, slot }: { email: string; slot: number | undefined }) {
  return <span className="row"><AccountDot slot={slot} /><span className="truncate" title={email}>{email}</span></span>
}

/* ---------- account filter, drawn by each screen into the sidebar with that screen's own counts ---------- */
export const SideSlot = createContext<{ slot: HTMLElement | null; onAccount: (id: string) => void }>({ slot: null, onAccount: () => {} })

export function AccountFilter({ accounts, accountId, countOf }: ScreenProps & { countOf: (accountId: string) => number | null }) {
  const { slot, onAccount } = useContext(SideSlot)
  if (!slot || !accounts || accounts.length === 0) return null
  const slots = accountSlots(accounts)
  const item = (id: string, name: ReactNode, title?: string) => {
    const n = countOf(id)
    return (
      <button key={id} type="button" className="bare nv" aria-current={accountId === id ? 'true' : undefined} title={title} onClick={() => onAccount(id)}>
        {name}{n !== null && <span className="end" data-n={`acc:${id}`}>{count.format(n)}</span>}
      </button>
    )
  }
  return createPortal(
    <div role="group" aria-label="Lọc theo tài khoản">
      <h2>Lọc theo tài khoản</h2>
      {item('', 'Mọi tài khoản')}
      {accounts.map(a => item(a.id, <><AccountDot slot={slots.get(a.id)} /><span className="truncate">{a.email.split('@')[0]}</span></>, a.email))}
    </div>, slot)
}

/* ---------- one message at a time, from anywhere ---------- */
type Message = { text: string; undo?: () => void }
let show: ((message: Message) => void) | null = null
export const say = (text: string, undo?: () => void) => show?.({ text, undo })

export function ToastHost() {
  const [message, setMessage] = useState<Message | null>(null)
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    show = setMessage
    return () => { show = null }
  }, [])
  const open = message !== null
  // A message that replaces another changes in place; only the first one moves in.
  useEffect(() => { if (open) rise(box.current) }, [open])

  function close() {
    const fade = play(box.current, [{ opacity: 1 }, { opacity: 0 }], FAST, { fill: 'both' })
    if (fade) fade.onfinish = () => setMessage(null)
    else setMessage(null)
  }
  return (
    <div role="status">
      {message && (
        <div className="toast" ref={box}>
          <span>{message.text}</span>
          {message.undo && <button type="button" className="text" onClick={message.undo}>Hoàn tác</button>}
          <button type="button" className="bare toast-close" aria-label="Đóng thông báo" onClick={close}><Icon name="close" /></button>
        </div>
      )}
    </div>
  )
}
