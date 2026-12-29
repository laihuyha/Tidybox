// Every aspect of the look is one data-* attribute on <html>; components only read CSS tokens. next.css holds the values.
export const AXES = {
  palette: { label: 'Bảng màu', options: [['hoanghon', 'Hoàng hôn'], ['bien', 'Biển'], ['rung', 'Rừng'], ['thong', 'Thông'], ['than', 'Than']] },
  mode: { label: 'Sáng tối', options: [['auto', 'Theo máy'], ['light', 'Sáng'], ['dark', 'Tối']] },
  density: { label: 'Mật độ', options: [['thoang', 'Thoáng'], ['vua', 'Vừa'], ['day', 'Dày']] },
  text: { label: 'Cỡ chữ', options: [['nho', 'Nhỏ'], ['vua', 'Vừa'], ['lon', 'Lớn']] },
  radius: { label: 'Bo góc', options: [['vuong', 'Vuông'], ['vua', 'Vừa'], ['tron', 'Tròn']] },
  motion: { label: 'Chuyển động', options: [['du', 'Đầy đủ'], ['nhe', 'Nhẹ'], ['tat', 'Tắt']] },
} as const

export type Axis = keyof typeof AXES
export type Look = Record<Axis, string>

const KEY = 'tidybox.look'
export const DEFAULT_LOOK: Look = { palette: 'hoanghon', mode: 'auto', density: 'vua', text: 'vua', radius: 'vua', motion: 'du' }
const systemDark = matchMedia('(prefers-color-scheme: dark)')

export function savedLook(): Look {
  const look = { ...DEFAULT_LOOK }
  try {
    const saved = JSON.parse(localStorage.getItem(KEY) ?? '{}')
    for (const axis of Object.keys(AXES) as Axis[])
      if (AXES[axis].options.some(([value]) => value === saved?.[axis])) look[axis] = saved[axis]
  } catch {
    // Blocked or unreadable storage: the defaults apply.
  }
  return look
}

export function saveLook(look: Look) {
  try {
    localStorage.setItem(KEY, JSON.stringify(look))
  } catch {
    // Storage blocked (private window): the choice still applies until the tab closes.
  }
}

export function applyLook(look: Look) {
  const mode = look.mode === 'auto' ? (systemDark.matches ? 'dark' : 'light') : look.mode
  Object.assign(document.documentElement.dataset, { ...look, mode, layout: 'cot' })
}

export function onSystemMode(run: () => void) {
  systemDark.addEventListener('change', run)
  return () => systemDark.removeEventListener('change', run)
}
