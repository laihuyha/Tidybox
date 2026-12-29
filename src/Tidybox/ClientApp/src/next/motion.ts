import { flushSync } from 'react-dom'

// Motion runs only when an event asks for it, never from rendering, so the 15-second refresh replays nothing.
// Lists: elements with data-f are matched before and after a change; data-n marks numbers that roll when they change.
export const FAST = 120
const BASE = 180
const SLOW = 240
const EASE = 'cubic-bezier(.2,.7,.2,1)'
const COLUMN_WAIT = 150
const STAGGER = 18
const MAX_MOVING = 10
const calm = matchMedia('(prefers-reduced-motion: reduce)')

const off = () => calm.matches || document.documentElement.dataset.motion === 'tat'
const light = () => document.documentElement.dataset.motion === 'nhe'

export function play(el: Element | null, frames: Keyframe[], ms: number, options: KeyframeAnimationOptions = {}): Animation | null {
  if (!el || off()) return null
  if (light()) {
    frames = frames.map(f => ({ opacity: f.opacity }))
    if (frames[0].opacity === undefined) return null
  }
  return el.animate(frames, { duration: ms, easing: EASE, fill: 'backwards', ...options })
}

export const rise = (el: Element | null, ms = BASE, px = 10) =>
  play(el, [{ opacity: 0, transform: `translateY(${px}px)` }, { opacity: 1, transform: 'none' }], ms)

const marked = (attr: 'f' | 'n') => [...document.querySelectorAll<HTMLElement>(`[data-${attr}]`)]
const onScreen = (r: DOMRect) => r.width > 0 && r.bottom > 0 && r.top < innerHeight && r.right > 0 && r.left < innerWidth

// Applies a state change and slides what stayed to its new place, lets what left fade out, fades in what is new when asked.
export function change(update: () => void, { leave = true, enter = false } = {}) {
  if (off()) return flushSync(update)
  const before = new Map<string, { rect: DOMRect; el: HTMLElement }>()
  for (const el of marked('f')) {
    const rect = el.getBoundingClientRect()
    if (onScreen(rect)) before.set(el.dataset.f!, { rect, el: el.tagName === 'SECTION' ? el : (el.cloneNode(true) as HTMLElement) })
  }
  const numbers = new Map(marked('n').map(el => [el.dataset.n, el.textContent]))
  flushSync(update)

  const after = marked('f')
  const kept = new Set(after.map(el => el.dataset.f!))
  const columnLeft = leave && [...before.keys()].some(k => k.startsWith('col:') && !kept.has(k))
  const slid = new Set<Element>()
  let entered = 0
  for (const el of after) {
    const old = before.get(el.dataset.f!)
    const rect = el.getBoundingClientRect()
    if (!onScreen(rect)) continue
    if (!old) {
      if (enter && entered < MAX_MOVING) play(el, [{ opacity: 0, transform: 'scale(.96)' }, { opacity: 1, transform: 'none' }], BASE, { delay: STAGGER * entered++ })
      continue
    }
    const box = el.parentElement?.closest('[data-f]')
    if (box && slid.has(box)) continue
    const x = old.rect.left - rect.left
    const y = old.rect.top - rect.top
    if (Math.abs(x) + Math.abs(y) <= 1) continue
    if (Math.abs(x) > 1) slid.add(el)
    play(el, [{ transform: `translate(${x}px,${y}px)` }, { transform: 'none' }], BASE, { delay: columnLeft ? COLUMN_WAIT : 0 })
  }
  if (leave) letGo([...before].filter(([key, { el }]) => !kept.has(key) && el.tagName !== 'SECTION').map(([, old]) => old), columnLeft)
  for (const el of marked('n')) {
    const old = numbers.get(el.dataset.n)
    if (old !== undefined && old !== el.textContent) play(el, [{ opacity: 0.2, transform: 'translateY(55%)' }, { opacity: 1, transform: 'none' }], BASE)
  }
}

// What React removed is shown once more as a copy outside its tree, so the next key press never waits for it.
function letGo(gone: { rect: DOMRect; el: HTMLElement }[], together: boolean) {
  gone.slice(0, MAX_MOVING).forEach(({ rect, el }, i) => {
    el.removeAttribute('data-f')
    el.querySelectorAll('[data-f],[data-n]').forEach(x => { x.removeAttribute('data-f'); x.removeAttribute('data-n') })
    el.setAttribute('aria-hidden', 'true')
    el.inert = true
    el.classList.add('ghost')
    Object.assign(el.style, { left: `${rect.left}px`, top: `${rect.top}px`, width: `${rect.width}px`, height: `${rect.height}px` })
    document.body.append(el)
    const run = play(el, [{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'translateX(28px)' }], BASE, { delay: together ? 0 : STAGGER * i, fill: 'both' })
    if (run) run.onfinish = run.oncancel = () => el.remove()
    else el.remove()
  })
}

// Switching screens or light and dark cross-fades the whole view; the sidebar keeps its own layer and stands still.
export function screen(update: () => void, theme = false) {
  if (off() || !document.startViewTransition) return flushSync(update)
  const root = document.documentElement
  root.style.setProperty('--vt', `${SLOW}ms`)
  root.style.setProperty('--vy', light() ? '0px' : '8px')
  root.classList.toggle('vt-theme', theme)
  // A second switch before the first ends skips the first one's animation; its update still ran.
  document.startViewTransition(() => flushSync(update)).ready.catch(() => {})
}
