import { useEffect, useRef, useState, type ReactNode } from 'react'
import { openWith } from './next/choice'

export type IconName = 'alert' | 'clock' | 'check' | 'arrow' | 'inbox' | 'monitor' | 'up' | 'down' | 'plus' | 'pause'
  | 'overview' | 'review' | 'rules' | 'activity' | 'resort' | 'close' | 'theme' | 'calendar'
export type ThemeMode = 'system' | 'light' | 'paper' | 'dark' | 'navy' | 'contrast'

const THEME_MODES: [ThemeMode, string][] = [
  ['system', 'Theo hệ thống'], ['light', 'Sáng'], ['paper', 'Giấy ấm'], ['dark', 'Tối'], ['navy', 'Xanh đêm'], ['contrast', 'Tương phản cao'],
]
const THEME_KEY = 'tidybox.theme'
const ACCOUNT_SLOTS = 5

export const count = new Intl.NumberFormat('vi-VN')
export const clockTime = new Intl.DateTimeFormat('vi-VN', { hour: '2-digit', minute: '2-digit', second: '2-digit' })
export const dayTime = new Intl.DateTimeFormat('vi-VN', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' })

function readPref<T extends string>(key: string, allowed: readonly T[], fallback: T): T {
  try {
    const value = localStorage.getItem(key)
    return allowed.includes(value as T) ? (value as T) : fallback
  } catch {
    return fallback
  }
}

function savePref(key: string, value: string) {
  try {
    localStorage.setItem(key, value)
  } catch {
    // Storage blocked (private window): the choice still applies until the tab closes.
  }
}

export const savedMode = () => readPref<ThemeMode>(THEME_KEY, THEME_MODES.map(([m]) => m), 'system')
export const saveMode = (value: ThemeMode) => savePref(THEME_KEY, value)

export function applyTheme(mode: ThemeMode) {
  const root = document.documentElement
  if (mode === 'system') delete root.dataset.theme
  else root.dataset.theme = mode
}

// Ordered by connect time so each account keeps one colour on every screen, and a newly connected one does not shift the others.
export function accountSlots(accounts: { id: string; connectedAtUtc: string }[]): Map<string, number> {
  const ordered = [...accounts].sort((a, b) => a.connectedAtUtc.localeCompare(b.connectedAtUtc) || a.id.localeCompare(b.id))
  return new Map(ordered.map((a, i) => [a.id, i % ACCOUNT_SLOTS]))
}

export function AccountDot({ slot, title }: { slot: number | undefined; title?: string }) {
  return <span className={slot === undefined ? 'acct-dot' : `acct-dot slot-${slot}`} title={title} aria-hidden="true" />
}

export function ago(iso: string, now: number): string {
  const seconds = Math.max(0, Math.round((now - Date.parse(iso)) / 1000))
  if (seconds < 60) return `${seconds} giây trước`
  const minutes = Math.round(seconds / 60)
  if (minutes < 60) return `${minutes} phút trước`
  const hours = Math.round(minutes / 60)
  return hours < 48 ? `${hours} giờ trước` : `${Math.round(hours / 24)} ngày trước`
}

export function Mark() {
  return (
    <span className="mark" aria-hidden="true">
      <svg viewBox="0 0 24 24">
        <rect x="3" y="4" width="18" height="16" rx="3" />
        <path d="M3 13h5l1.5 2.5h5L16 13h5" />
      </svg>
    </span>
  )
}

export function Icon({ name }: { name: IconName }) {
  const paths: Record<IconName, ReactNode> = {
    alert: <><circle cx="12" cy="12" r="9" /><path d="M12 7.5v5.5M12 16.5v.01" /></>,
    clock: <><circle cx="12" cy="12" r="9" /><path d="M12 7v5l3 2" /></>,
    check: <><circle cx="12" cy="12" r="9" /><path d="m8 12.5 2.5 2.5L16 9.5" /></>,
    arrow: <path d="M8 16 16 8M9.5 8H16v6.5" />,
    inbox: <><rect x="3" y="4" width="18" height="16" rx="3" /><path d="M3 13h5l1.5 2.5h5L16 13h5" /></>,
    monitor: <><rect x="3" y="4" width="18" height="12" rx="2" /><path d="M8.5 20h7M12 16v4" /></>,
    up: <path d="m6 14.5 6-6 6 6" />,
    down: <path d="m6 9.5 6 6 6-6" />,
    plus: <path d="M12 5v14M5 12h14" />,
    pause: <><circle cx="12" cy="12" r="9" /><path d="M10 9v6M14 9v6" /></>,
    overview: <><rect x="4" y="4" width="7" height="7" rx="1.5" /><rect x="13" y="4" width="7" height="7" rx="1.5" /><rect x="4" y="13" width="7" height="7" rx="1.5" /><rect x="13" y="13" width="7" height="7" rx="1.5" /></>,
    review: <><path d="M4 14h4l1.5 2.5h5L16 14h4" /><rect x="4" y="4" width="16" height="16" rx="2.5" /><path d="m9 9 2 2 4-4" /></>,
    rules: <path d="M4 6h16M7 12h10M10 18h4" />,
    close: <path d="M7 7l10 10M17 7 7 17" />,
    theme: <><circle cx="12" cy="12" r="9" /><path d="M12 3a9 9 0 0 0 0 18Z" fill="currentColor" /></>,
    activity: <><path d="M3.5 12a8.5 8.5 0 1 0 2.5-6" /><path d="M3.5 4.5V8H7" /><path d="M12 8v4l2.5 2" /></>,
    calendar: <><rect x="4" y="5" width="16" height="15" rx="2" /><path d="M4 10h16M8.5 3v4M15.5 3v4" /></>,
    resort: <><path d="M19.5 10A8 8 0 0 0 5.6 7.2L4 9" /><path d="M4 4.5V9h4.5" /><path d="M4.5 14a8 8 0 0 0 13.9 2.8L20 15" /><path d="M20 19.5V15h-4.5" /></>,
  }
  return <svg className="icon" viewBox="0 0 24 24" aria-hidden="true">{paths[name]}</svg>
}

export function NoData() {
  return <span className="dash" title="Chưa có số liệu"><span aria-hidden="true">–</span><span className="sr-only">Chưa có số liệu</span></span>
}

export function ThemeMenu({ mode, onMode }: { mode: ThemeMode; onMode: (m: ThemeMode) => void }) {
  const label = THEME_MODES.find(([value]) => value === mode)?.[1]
  return (
    <>
      <button type="button" className="rail-item" popoverTarget="theme-menu" aria-haspopup="dialog">
        <Icon name="theme" />
        <span className="rail-tip">Giao diện: {label}</span>
      </button>
      <div id="theme-menu" className="theme-menu" popover="auto"
        onToggle={e => { if ((e.nativeEvent as ToggleEvent).newState === 'open') e.currentTarget.querySelector<HTMLInputElement>('input:checked')?.focus() }}>
        <fieldset>
          <legend>Giao diện</legend>
          {THEME_MODES.map(([value, text]) => (
            <label key={value} className="theme-option">
              <input type="radio" name="theme" value={value} checked={mode === value} onChange={() => onMode(value)} />
              {value === 'system'
                ? <span className="theme-swatch"><Icon name="monitor" /></span>
                : <span className="theme-swatch" data-theme={value} aria-hidden="true">Aa</span>}
              <span>{text}</span>
            </label>
          ))}
        </fieldset>
        <button type="button" className="text" onClick={() => void tryNextLook()}>Dùng giao diện mới</button>
      </div>
    </>
  )
}

// Switching reloads the page, so an open rule editor would lose what was typed.
async function tryNextLook() {
  if (document.querySelector('.editor') && !(await ask({ title: 'Bỏ luật đang sửa để đổi giao diện?', body: 'Phần chưa lưu sẽ mất.', confirm: 'Đổi giao diện' }))) return
  openWith(true)
}

export type Ask = { title: string; body?: string; confirm: string }

let openAsk: ((ask: Ask, done: (ok: boolean) => void) => void) | null = null

// In place of window.confirm: the same yes/no, drawn in the app's own look. Falls back to confirm() if no host is mounted.
export function ask(options: Ask): Promise<boolean> {
  return new Promise(resolve => openAsk ? openAsk(options, resolve) : resolve(window.confirm(options.title)))
}

export function ConfirmHost() {
  const dialog = useRef<HTMLDialogElement>(null)
  const pending = useRef<((ok: boolean) => void) | null>(null)
  const [current, setCurrent] = useState<Ask | null>(null)

  useEffect(() => {
    openAsk = (next, done) => {
      pending.current?.(false)
      pending.current = done
      setCurrent(next)
    }
    return () => { openAsk = null }
  }, [])

  useEffect(() => {
    if (current && !dialog.current?.open) dialog.current?.showModal()
  }, [current])

  function close(ok: boolean) {
    pending.current?.(ok)
    pending.current = null
    dialog.current?.close()
    setCurrent(null)
  }

  return (
    <dialog ref={dialog} className="confirm" aria-labelledby="confirm-title" aria-describedby={current?.body ? 'confirm-body' : undefined}
      onCancel={e => { e.preventDefault(); close(false) }}>
      {current && (
        <form onSubmit={e => { e.preventDefault(); close(true) }}>
          <h2 id="confirm-title">{current.title}</h2>
          {current.body && <p id="confirm-body">{current.body}</p>}
          <div className="confirm-actions">
            <button type="button" onClick={() => close(false)}>Huỷ</button>
            <button type="submit" className="primary">{current.confirm}</button>
          </div>
        </form>
      )}
    </dialog>
  )
}
