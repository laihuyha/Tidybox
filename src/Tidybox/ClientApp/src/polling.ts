import { useEffect } from 'react'

// Loads now, then every `ms` while the tab is shown, and once more when it comes back into view.
export function usePolling(load: () => unknown, ms: number) {
  useEffect(() => {
    const refresh = () => { if (!document.hidden) void load() }
    void load()
    const timer = setInterval(refresh, ms)
    document.addEventListener('visibilitychange', refresh)
    return () => {
      clearInterval(timer)
      document.removeEventListener('visibilitychange', refresh)
    }
  }, [load, ms])
}
