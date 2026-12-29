import { useCallback, useEffect, useRef, useState } from 'react'
import { failureReason } from '../api'

type Loaded<T> = { data: T; at: number }

// The last answer of each list, so coming back to a screen shows it at once while the fresh one loads.
const cache = new Map<string, Loaded<unknown>>()

// Loads now, then every `ms` while the tab is shown (0 = only when asked). Pass a stable `fetcher`; a new one loads again.
export function useData<T>(key: string, fetcher: () => Promise<T>, what: string, ms = 0) {
  const [loaded, setLoaded] = useState<Loaded<T> | null>(() => (cache.get(key) as Loaded<T> | undefined) ?? null)
  const [error, setError] = useState<string | null>(null)
  const latest = useRef(0)
  const waiting = useRef(false)

  const show = useCallback((next: Loaded<T>) => {
    cache.set(key, next)
    setLoaded(next)
  }, [key])

  const load = useCallback(async (commit: (update: () => void) => void = run => run()): Promise<boolean> => {
    const attempt = ++latest.current
    waiting.current = true
    try {
      const data = await fetcher()
      if (attempt !== latest.current) return false
      commit(() => { show({ data, at: Date.now() }); setError(null) })
      return true
    } catch (err) {
      if (attempt === latest.current) setError(`Không tải được ${what} (${failureReason(err)}).`)
      return false
    } finally {
      if (attempt === latest.current) waiting.current = false
    }
  }, [fetcher, show, what])

  useEffect(() => {
    void load()
    // A slow answer is waited for, not overtaken: overtaking it every time would freeze the list.
    const again = () => { if (!document.hidden && !waiting.current) void load() }
    if (ms === 0) return
    const timer = setInterval(again, ms)
    document.addEventListener('visibilitychange', again)
    return () => {
      clearInterval(timer)
      document.removeEventListener('visibilitychange', again)
    }
  }, [load, ms])

  const set = useCallback((update: (data: T) => T) => {
    const now = cache.get(key) as Loaded<T> | undefined
    if (now) show({ ...now, data: update(now.data) })
  }, [key, show])

  return { data: loaded?.data ?? null, at: loaded?.at ?? null, error, load, set }
}
