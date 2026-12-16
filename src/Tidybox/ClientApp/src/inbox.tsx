import { useEffect, useRef, useState, type KeyboardEvent as ReactKeyboardEvent, type ReactNode } from 'react'
import { accountEmail, type Account } from './api'
import { AccountDot, accountSlots, ask, count, dayTime, Icon } from './ui'

export type ReviewItem = {
  jobId: number
  accountId: string
  gmailId: string
  receivedUtc: string | null
  from: string | null
  subject: string | null
  snippet: string | null
  category: string | null
  confidence: number | null
  reason: string | null
  failed: boolean
  refused?: boolean
  current: string | null
}
export type Facet = { category: string | null; count: number }
export type ReviewList = {
  reviewAll: boolean
  minConfidence: number
  total: number
  shown: number
  accuracy: { reviewed: number; agreed: number }
  facets: Facet[]
  items: ReviewItem[]
}
export type Pick = { jobId: number; category: string }

export const FAILED = '__failed'
const KEYS = ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0']
export const percent = new Intl.NumberFormat('vi-VN', { style: 'percent', maximumFractionDigits: 0 })

const gmailLink = (email: string, gmailId: string) =>
  `https://mail.google.com/mail/?authuser=${encodeURIComponent(email)}#all/${encodeURIComponent(gmailId)}`
const subjectOf = (item: ReviewItem) => item.subject?.trim() || '(không có tiêu đề)'
const suggests = (item: ReviewItem) => !item.failed && item.category !== null

// Shortcuts work while focus is inside the inbox, except in text fields (row checkboxes keep them); Enter/Space on a focused button or link keep their native click.
function ignoresKey(e: KeyboardEvent): boolean {
  const target = e.target
  if (!(target instanceof HTMLElement)) return false
  if (target.closest('input:not([type=checkbox]):not([type=radio]), textarea, select, [contenteditable="true"]')) return true
  const activates = e.key === 'Enter' || e.key === ' '
  return activates && !target.classList.contains('mail-open') && target.closest('button, a, summary') !== null
}

export function FilterButton({ pressed, onClick, children, total }: { pressed: boolean; onClick: () => void; children: ReactNode; total?: number }) {
  return (
    <li>
      <button type="button" className="filter" aria-current={pressed ? 'true' : undefined} onClick={onClick}>
        <span className="filter-name">{children}</span>
        {total !== undefined && <span className="num filter-count">{count.format(total)}</span>}
      </button>
    </li>
  )
}

function Filters({ list, accounts, slots, filter, accountId, accountCounts, onFilter, onAccount }: {
  list: ReviewList; accounts: Account[]; slots: Map<string, number>; filter: string; accountId: string
  accountCounts: Map<string, number>; onFilter: (c: string) => void; onAccount: (id: string) => void
}) {
  return (
    <div className="mail-filters" role="group" aria-label="Lọc thư chờ duyệt">
      <h2 className="filter-title">Tài khoản</h2>
      <ul className="filter-list">
        <FilterButton pressed={accountId === ''} onClick={() => onAccount('')} total={list.total}>Mọi tài khoản</FilterButton>
        {accounts.map(a => (
          <FilterButton key={a.id} pressed={accountId === a.id} onClick={() => onAccount(a.id)} total={accountCounts.get(a.id)}>
            <AccountDot slot={slots.get(a.id)} /><span className="truncate">{a.email}</span>
          </FilterButton>
        ))}
      </ul>
      <h2 className="filter-title">Nhóm AI gợi ý{accountId && <span className="meta"> · đếm mọi tài khoản</span>}</h2>
      <ul className="filter-list">
        <FilterButton pressed={filter === ''} onClick={() => onFilter('')} total={list.total}>Mọi nhóm</FilterButton>
        {list.facets.map(f => {
          const value = f.category ?? FAILED
          return (
            <FilterButton key={value} pressed={filter === value} onClick={() => onFilter(value)} total={f.count}>
              {f.category ?? 'AI chưa xếp được'}
            </FilterButton>
          )
        })}
      </ul>
    </div>
  )
}

function MailRow({ item, email, slot, isCurrent, picked, onOpen, onPick }: {
  item: ReviewItem; email: string; slot: number | undefined; isCurrent: boolean; picked: boolean
  onOpen: () => void; onPick: (on: boolean) => void
}) {
  const subject = subjectOf(item)
  const classes = ['mail', isCurrent && 'is-current', picked && 'is-picked'].filter(Boolean).join(' ')
  return (
    <li className={classes}>
      <label className="check mail-pick">
        <input type="checkbox" checked={picked} onChange={e => onPick(e.target.checked)} />
        <span className="sr-only">Chọn thư {subject}</span>
      </label>
      <button type="button" className="mail-open" data-job={item.jobId} aria-current={isCurrent ? 'true' : undefined} onClick={onOpen} onFocus={onOpen}>
        <span className="mail-line">
          <AccountDot slot={slot} title={email} />
          <span className="mail-from truncate">{item.from ?? 'Không rõ người gửi'}</span>
          <span className="sr-only"> · {email} · </span>
          {item.receivedUtc && <span className="mail-time">{dayTime.format(new Date(item.receivedUtc))}</span>}
        </span>
        <span className="mail-line">
          <span className="mail-subject truncate">{subject}</span>
          <span className="tag">
            {suggests(item) ? <>{item.category}{item.confidence !== null && ` ${percent.format(item.confidence)}`}</> : 'AI chưa xếp'}
          </span>
          {item.refused && <span className="tag">Gmail từ chối</span>}
        </span>
      </button>
    </li>
  )
}

function CategoryGrid({ categories, suggested, busy, onChoose }: {
  categories: string[]; suggested: string | null; busy: boolean; onChoose: (category: string) => void
}) {
  return (
    <div className="cat-grid">
      {categories.map((c, i) => (
        <button key={c} type="button" className={c === suggested ? 'cat is-suggested' : 'cat'} disabled={busy}
          aria-keyshortcuts={KEYS[i]} onClick={() => onChoose(c)}>
          <kbd aria-hidden="true">{KEYS[i] ?? ''}</kbd>
          <span className="truncate">{c}</span>
          {c === suggested && <span className="sr-only">, AI gợi ý</span>}
        </button>
      ))}
    </div>
  )
}

function MailDetail({ item, email, slot, categories, busy, onApply, onSkip }: {
  item: ReviewItem; email: string; slot: number | undefined; categories: string[]; busy: boolean
  onApply: (category: string) => void; onSkip: () => void
}) {
  const suggested = suggests(item) ? item.category : null
  return (
    <section className="mail-detail" aria-labelledby="detail-subject">
      <h2 id="detail-subject" className="detail-subject">{subjectOf(item)}</h2>
      <p className="detail-meta">
        <AccountDot slot={slot} /><span className="truncate">{email}</span>
      </p>
      <p className="detail-meta">
        <span className="truncate">{item.from ?? 'Không rõ người gửi'}</span>
        {item.receivedUtc && <span className="nowrap">{dayTime.format(new Date(item.receivedUtc))}</span>}
      </p>
      <p className={item.snippet ? 'detail-snippet' : 'detail-snippet is-empty'}>{item.snippet ?? 'Không có đoạn trích.'}</p>

      <div className="detail-ai">
        {suggested ? (
          <>
            <p className="detail-suggest">
              <span className="meta">AI gợi ý</span>
              <span className="label-chip">{suggested}</span>
              {item.confidence !== null && <span className="tag">chắc {percent.format(item.confidence)}</span>}
              {item.current && item.current !== suggested && <span className="tag">Đang ở {item.current}</span>}
            </p>
            {item.reason && (item.refused
              ? <p className="inline-error"><Icon name="alert" /><span>{item.reason}</span></p>
              : <p className="review-why">{item.reason}</p>)}
            <button type="button" className="primary detail-agree" disabled={busy} aria-keyshortcuts="Enter" onClick={() => onApply(suggested)}>
              Đúng, xếp vào {suggested}<kbd aria-hidden="true">Enter</kbd>
            </button>
          </>
        ) : <p className="detail-suggest"><span className="tag">AI chưa xếp được</span><span className="meta">Chọn nhóm bên dưới.</span></p>}
      </div>

      <h3 className="detail-title">{suggested ? 'Nhóm khác' : 'Xếp vào nhóm'}</h3>
      <CategoryGrid categories={categories} suggested={suggested} busy={busy} onChoose={onApply} />

      <div className="detail-foot">
        <button type="button" disabled={busy} onClick={onSkip}>Bỏ qua</button>
        <a className="open" href={gmailLink(email, item.gmailId)} target="_blank" rel="noopener noreferrer">
          Mở trong Gmail<Icon name="arrow" />
        </a>
      </div>
      <p className="hint keys-hint">Phím khi đang ở danh sách: j/k chuyển thư · Enter đúng · 1–9, 0 chọn nhóm · x chọn nhiều · Esc bỏ chọn</p>
    </section>
  )
}

function BulkDetail({ chosen, agreeable, categories, busy, onAgree, onMove, onSkip, onClear }: {
  chosen: number; agreeable: number; categories: string[]; busy: boolean
  onAgree: () => void; onMove: (category: string) => void; onSkip: () => void; onClear: () => void
}) {
  return (
    <section className="mail-detail" aria-labelledby="bulk-title">
      <h2 id="bulk-title" className="detail-subject">Đã chọn {count.format(chosen)} thư</h2>
      <div className="detail-ai">
        <button type="button" className="primary detail-agree" disabled={busy || agreeable === 0} onClick={onAgree}>
          Đúng cả {count.format(agreeable)} thư theo AI<kbd aria-hidden="true">Enter</kbd>
        </button>
        {agreeable < chosen && <p className="hint">{count.format(chosen - agreeable)} thư AI chưa xếp được không tính.</p>}
      </div>
      <h3 className="detail-title">Xếp cả {count.format(chosen)} thư vào nhóm</h3>
      <CategoryGrid categories={categories} suggested={null} busy={busy} onChoose={onMove} />
      <div className="detail-foot">
        <button type="button" disabled={busy} onClick={onSkip}>Bỏ qua {count.format(chosen)} thư</button>
        <button type="button" className="text" onClick={onClear}>Bỏ chọn</button>
      </div>
    </section>
  )
}

export function Inbox({ list, accounts, categories, filter, accountId, accountCounts, busy, onFilter, onAccount, onMore, onApply, onSkip }: {
  list: ReviewList; accounts: Account[] | null; categories: string[]; filter: string; accountId: string
  accountCounts: Map<string, number>; busy: boolean; onFilter: (c: string) => void; onAccount: (id: string) => void
  onMore: (() => void) | null; onApply: (items: Pick[]) => Promise<void>; onSkip: (jobIds: number[]) => Promise<void>
}) {
  const items = list.items
  const [current, setCurrent] = useState<number | null>(items[0]?.jobId ?? null)
  const [picked, setPicked] = useState<Set<number>>(() => new Set())
  const nextAfter = useRef<number | null>(null)
  const listRef = useRef<HTMLUListElement>(null)
  const slots = accountSlots(accounts ?? [])

  useEffect(() => {
    if (items.some(i => i.jobId === current)) return
    const next = nextAfter.current
    nextAfter.current = null
    setCurrent(next !== null && items.some(i => i.jobId === next) ? next : items[0]?.jobId ?? null)
  }, [items, current])

  useEffect(() => {
    setPicked(old => {
      const kept = new Set(items.filter(i => old.has(i.jobId)).map(i => i.jobId))
      return kept.size === old.size ? old : kept
    })
  }, [items])

  useEffect(() => {
    const row = listRef.current?.querySelector<HTMLButtonElement>(`[data-job="${current}"]`)
    if (!row) return
    row.scrollIntoView({ block: 'nearest' })
    // Keys only reach the inbox from inside it: a just-opened page or a row removed under focus hands focus to the current row.
    const active = document.activeElement
    if (active === null || active === document.body || active.matches('main h1') || active.classList.contains('mail-open')) row.focus({ preventScroll: true })
  }, [current])

  const item = items.find(i => i.jobId === current) ?? null
  const chosen = items.filter(i => picked.has(i.jobId))
  const agreeable = chosen.filter(suggests)

  function neighbour(jobId: number): number | null {
    const at = items.findIndex(i => i.jobId === jobId)
    return items[at + 1]?.jobId ?? items[at - 1]?.jobId ?? null
  }

  function move(delta: number) {
    const at = items.findIndex(i => i.jobId === current)
    const next = items[Math.max(0, Math.min(items.length - 1, at + delta))]
    if (next) setCurrent(next.jobId)
  }

  function pick(jobId: number, on: boolean) {
    setPicked(old => {
      const next = new Set(old)
      if (on) next.add(jobId)
      else next.delete(jobId)
      return next
    })
  }

  function applyCurrent(category: string) {
    if (!item) return
    nextAfter.current = neighbour(item.jobId)
    void onApply([{ jobId: item.jobId, category }])
  }

  function skipCurrent() {
    if (!item) return
    nextAfter.current = neighbour(item.jobId)
    void onSkip([item.jobId])
  }

  async function agreeAll() {
    if (agreeable.length === 0) return
    if (!(await ask({
      title: `Gắn nhãn ${count.format(agreeable.length)} thư theo nhóm AI gợi ý?`,
      body: 'Chỉ thêm nhãn Hub; thư đang ở nhóm khác được gỡ nhãn Hub cũ. Hoàn tác được ở Nhật ký trong 7 ngày.',
      confirm: `Gắn nhãn ${count.format(agreeable.length)} thư`,
    }))) return
    await onApply(agreeable.map(i => ({ jobId: i.jobId, category: i.category! })))
  }

  async function moveAll(category: string) {
    if (!(await ask({
      title: `Xếp ${count.format(chosen.length)} thư vào nhóm ${category}?`,
      body: 'Hoàn tác được ở Nhật ký trong 7 ngày.',
      confirm: `Xếp vào ${category}`,
    }))) return
    await onApply(chosen.map(i => ({ jobId: i.jobId, category })))
  }

  async function skipAll() {
    await onSkip(chosen.map(i => i.jobId))
  }

  function shortcut(key: string): (() => void) | null {
    const digit = KEYS.indexOf(key)
    const category = digit >= 0 ? categories[digit] : undefined
    const bulk = chosen.length > 0
    if (key === 'j') return () => move(1)
    if (key === 'k') return () => move(-1)
    if (key === 'x' && item) return () => pick(item.jobId, !picked.has(item.jobId))
    if (key === 'Escape' && bulk) return () => setPicked(new Set())
    if (key === 'Enter' && bulk) return () => void agreeAll()
    if (key === 'Enter' && item && suggests(item)) return () => applyCurrent(item.category!)
    if (category && bulk) return () => void moveAll(category)
    if (category) return () => applyCurrent(category)
    return null
  }

  function onKey(e: ReactKeyboardEvent) {
    if (busy || e.repeat || e.ctrlKey || e.metaKey || e.altKey || ignoresKey(e.nativeEvent)) return
    const run = shortcut(e.key)
    if (!run) return
    e.preventDefault()
    run()
  }

  const allPicked = items.length > 0 && chosen.length === items.length
  let side: ReactNode = <p className="hint mail-none">Chọn một thư để xem gợi ý của AI.</p>
  if (chosen.length > 0) {
    side = (
      <BulkDetail chosen={chosen.length} agreeable={agreeable.length} categories={categories} busy={busy}
        onAgree={() => void agreeAll()} onMove={c => void moveAll(c)} onSkip={() => void skipAll()} onClear={() => setPicked(new Set())} />
    )
  } else if (item) {
    side = (
      <MailDetail item={item} email={accountEmail(accounts, item.accountId)} slot={slots.get(item.accountId)}
        categories={categories} busy={busy} onApply={applyCurrent} onSkip={skipCurrent} />
    )
  }
  return (
    <div className="inbox" onKeyDown={onKey}>
      <Filters list={list} accounts={accounts ?? []} slots={slots} filter={filter} accountId={accountId}
        accountCounts={accountCounts} onFilter={onFilter} onAccount={onAccount} />

      <section className="mail-list" aria-label="Thư chờ duyệt">
        <div className="mail-toolbar">
          <label className="check">
            <input type="checkbox" checked={allPicked} disabled={items.length === 0}
              onChange={e => setPicked(e.target.checked ? new Set(items.map(i => i.jobId)) : new Set())} />
            <span>{chosen.length > 0 ? `Đã chọn ${count.format(chosen.length)}` : 'Chọn tất cả'}</span>
          </label>
          <span className="meta">{count.format(items.length)}/{count.format(list.shown)} thư · mới nhất ở trên</span>
        </div>
        {items.length === 0 ? (
          <div className="empty">
            <span className="empty-mark"><Icon name="inbox" /></span>
            <div>
              <p className="empty-title">{list.total === 0 ? 'Không còn thư nào chờ duyệt' : 'Không có thư nào khớp bộ lọc'}</p>
              <p className="hint">Thư AI không chắc chắn sẽ hiện ở đây để bạn chọn nhóm.</p>
            </div>
          </div>
        ) : (
          <ul className="mail-rows" ref={listRef}>
            {items.map(i => (
              <MailRow key={i.jobId} item={i} email={accountEmail(accounts, i.accountId)} slot={slots.get(i.accountId)}
                isCurrent={i.jobId === current} picked={picked.has(i.jobId)}
                onOpen={() => setCurrent(i.jobId)} onPick={on => pick(i.jobId, on)} />
            ))}
          </ul>
        )}
        {onMore && <div className="mail-more"><button type="button" onClick={onMore}>Hiện thêm</button></div>}
      </section>

      <div className="mail-side">{side}</div>
    </div>
  )
}
