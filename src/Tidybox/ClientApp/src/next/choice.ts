// Which look the page opens with. The old one is the default; both menus call openWith to switch.
const KEY = 'tidybox.ui'

export function wantsNext(): boolean {
  try {
    return localStorage.getItem(KEY) === 'next'
  } catch {
    return false
  }
}

// Reloads instead of swapping in place: each look brings its own style sheet. The hash stays, so the same screen opens.
export function openWith(next: boolean) {
  try {
    if (next) localStorage.setItem(KEY, 'next')
    else localStorage.removeItem(KEY)
  } catch {
    // Storage blocked (private window): the page reloads into the default look.
  }
  location.reload()
}
