import { memo, useCallback, useEffect, useMemo, useRef, useState, type RefObject } from 'react'
import { accountEmail, failureReason, reviewCounts, timedOut } from '../api'
import { client } from '../client'
import { Consistency } from '../consistency'
import { percent, type Pick, type ReviewItem, type ReviewList } from '../inbox'
import { AccountDot, accountSlots, ask, count, dayTime, Icon } from '../ui'
import { useData } from './data'
import { change, screen } from './motion'
import { Account, AccountFilter, Empty, ErrorNote, Frame, Peek, say, shortTime, SkeletonBoard, Tabs, type ScreenProps } from './parts'
import { AutoPanel, SecondOpinionCard } from './reviewAuto'

type Tab = 'inbox' | 'tidy' | 'auto'
type Decision = { jobId: number; category: string | null }
type Loaded = { list: ReviewList; counts: Map<string, number> }

const REFRESH_MS = 15_000
const MAX_TAKE = 500
const MAX_BATCH = 1_000
const COLUMN_PAGE = 40
const ACTION_TIMEOUT_MS = 300_000
const KEYS = ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0']
const UNSORTED = ''
const LOW_CONFIDENCE = 0.7
const UNDO_WEEK = 'Hoàn tác được ở Nhật ký trong 7 ngày.'
const NO_CATEGORIES: string[] = []
const TABS: [Tab, string][] = [['inbox', 'Thư chờ duyệt'], ['tidy', 'Dọn nhóm'], ['auto', 'Tự gắn nhãn']]

const subjectOf = (item: ReviewItem) => item.subject?.trim() || '(không có tiêu đề)'
const columnOf = (item: ReviewItem) => (item.failed ? UNSORTED : item.category ?? UNSORTED)
const columnName = (column: string) => column || 'AI chưa xếp'
const gmailLink = (email: string, gmailId: string) =>
  `https://mail.google.com/mail/?authuser=${encodeURIComponent(email)}#all/${encodeURIComponent(gmailId)}`

/* ---------- decisions wait here and go to Gmail one request at a time, so the next key never waits for Gmail ---------- */
// Outside the component: leaving the screen lets what was decided finish.
const work = { queue: [] as Decision[], sending: [] as Decision[], undo: null as (() => void) | null }
export const reviewBusy = () => work.queue.length + work.sending.length > 0
const undecided = () => new Set([...work.queue, ...work.sending].map(d => d.jobId))

// The two lookups only feed the message's Hoàn tác button; if one fails, the action still shows in Nhật ký with its own.
async function reviewActionsAfter(before: number | null): Promise<number[]> {
  if (before === null) return []
  const rows = await client.actions.list().catch(() => [])
  return rows.filter(r => r.id > before && r.reason === 'review' && r.canUndo).map(r => r.id)
}

// Returns what went wrong for some accounts, or null when every mail was handled.
async function sendPicks(items: Pick[], onUndo: (actions: number[], mails: number) => void): Promise<string | null> {
  const before = await client.actions.list().then(rows => rows[0]?.id ?? 0, () => null)
  const result = await client.review.apply(items, ACTION_TIMEOUT_MS)
  const undo = result.applied > 0 ? await reviewActionsAfter(before) : []
  const categories = new Set(items.map(i => i.category))
  work.undo = undo.length > 0 ? () => onUndo(undo, result.applied) : null
  say(`Đã gắn nhãn ${count.format(result.applied)} thư${categories.size === 1 && result.applied > 0 ? ` vào ${items[0].category}` : ''}.`
    + (result.skipped > 0 ? ` ${count.format(result.skipped)} thư giữ nguyên vì đã có nhóm (bạn hoặc luật đã xếp).` : ''),
  work.undo ?? undefined)
  return result.failed.length > 0 ? `chưa gắn được ở ${result.failed.length} tài khoản: ${result.failed.map(f => f.reason).join('; ')}` : null
}

/* ---------- cards ---------- */
const Card = memo(function Card({ item, email, slot, isCurrent, picked, onOpen, onPick }: {
  item: ReviewItem; email: string; slot: number | undefined; isCurrent: boolean; picked: boolean
  onOpen: (jobId: number) => void; onPick: (jobId: number) => void
}) {
  return (
    <li className={`cd${isCurrent ? ' on' : ''}${picked ? ' pk' : ''}`} data-f={`mail:${item.jobId}`}>
      <input type="checkbox" checked={picked} onChange={() => onPick(item.jobId)} aria-label={`Chọn thư ${subjectOf(item)}`} />
      <button type="button" className="bare op" data-job={item.jobId} aria-current={isCurrent ? 'true' : undefined} onClick={() => onOpen(item.jobId)}>
        <span className="sr-only">{email}, </span>
        <span className="truncate meta">{item.from ?? 'Không rõ người gửi'}</span>
        <span className="subject">{subjectOf(item)}</span>
        {item.refused && <span className="row meta low"><Icon name="alert" />Gmail từ chối</span>}
        <span className="row meta">
          <AccountDot slot={slot} title={email} /><span className="truncate" aria-hidden="true">{email.split('@')[0]}</span>
          {columnOf(item) !== UNSORTED && item.confidence !== null && <span className={item.confidence < LOW_CONFIDENCE ? 'low' : undefined}>{percent.format(item.confidence)}<span className="sr-only"> chắc</span></span>}
          {item.receivedUtc && <span className="end">{shortTime(item.receivedUtc)}</span>}
        </span>
      </button>
    </li>
  )
})

function CategoryGrid({ categories, suggested, onChoose }: { categories: string[]; suggested: string | null; onChoose: (category: string) => void }) {
  return (
    <div className="cat-grid">
      {categories.map((c, i) => c !== suggested && (
        <button key={c} type="button" aria-keyshortcuts={KEYS[i]} onClick={() => onChoose(c)}>
          {KEYS[i] && <kbd aria-hidden="true">{KEYS[i]}</kbd>}<span className="truncate">{c}</span>
        </button>
      ))}
    </div>
  )
}

function MailDetail({ item, email, slot, categories, onApply, onSkip }: {
  item: ReviewItem; email: string; slot: number | undefined; categories: string[]; onApply: (category: string) => void; onSkip: () => void
}) {
  const suggested = columnOf(item) || null
  return (
    <>
      <h2>{subjectOf(item)}</h2>
      <div className="pair">
        <span className="row"><span className="truncate" title={item.from ?? undefined}>{item.from ?? 'Không rõ người gửi'}</span>
          {item.receivedUtc && <span className="end meta">{dayTime.format(new Date(item.receivedUtc))}</span>}</span>
        <Account email={email} slot={slot} />
      </div>
      <p className="snippet">{item.snippet ?? 'Không có đoạn trích.'}</p>
      {suggested ? (
        <div className="stack tight">
          <button type="button" className="primary" aria-keyshortcuts="Enter" onClick={() => onApply(suggested)}>
            <span className="truncate">Đúng, xếp vào {suggested}</span><kbd aria-hidden="true">Enter</kbd>
          </button>
          <p className="meta">
            {item.refused ? <><Icon name="alert" /> Gmail từ chối lần trước: </> : item.confidence !== null && `AI chắc ${percent.format(item.confidence)}. `}{item.reason}
          </p>
          {item.current && item.current !== suggested && <p className="meta">Đang ở nhóm {item.current}.</p>}
        </div>
      ) : <p><b>AI chưa xếp được.</b> <span className="meta">Chọn nhóm bên dưới.</span></p>}
      <h3>{suggested ? 'Nhóm khác' : 'Xếp vào nhóm'}</h3>
      <CategoryGrid categories={categories} suggested={suggested} onChoose={onApply} />
      <div className="row">
        <button type="button" aria-keyshortcuts="b" onClick={onSkip}>Bỏ qua<kbd aria-hidden="true">b</kbd></button>
        <a className="btn" href={gmailLink(email, item.gmailId)} target="_blank" rel="noopener noreferrer">Mở trong Gmail<Icon name="arrow" /></a>
      </div>
      <p className="meta">Phím: j/k chuyển thư, ←/→ chuyển cột, Enter đúng, số chọn nhóm, b bỏ qua, z hoàn tác, x chọn nhiều, Esc bỏ chọn.</p>
    </>
  )
}

function BulkDetail({ chosen, agreeable, categories, onAgree, onMove, onSkip, onClear }: {
  chosen: number; agreeable: number; categories: string[]; onAgree: () => void; onMove: (category: string) => void; onSkip: () => void; onClear: () => void
}) {
  return (
    <>
      <h2>Đã chọn {count.format(chosen)} thư</h2>
      <button type="button" className="primary" disabled={agreeable === 0} onClick={onAgree}>Đúng cả {count.format(agreeable)} thư theo AI<kbd aria-hidden="true">Enter</kbd></button>
      {agreeable < chosen && <p className="meta">{count.format(chosen - agreeable)} thư AI chưa xếp được không tính.</p>}
      <h3>Xếp cả {count.format(chosen)} thư vào nhóm</h3>
      <CategoryGrid categories={categories} suggested={null} onChoose={onMove} />
      <div className="row">
        <button type="button" aria-keyshortcuts="b" onClick={onSkip}>Bỏ qua {count.format(chosen)} thư<kbd aria-hidden="true">b</kbd></button>
        <button type="button" className="text" onClick={onClear}>Bỏ chọn</button>
      </div>
    </>
  )
}

// Text fields keep their keys, and so does a focused button or link for Enter and Space. A card is the list itself, so its keys are ours.
function ignoresKey(e: KeyboardEvent): boolean {
  if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || document.querySelector('dialog[open], :popover-open')) return true
  if (e.repeat && !['j', 'k', 'ArrowLeft', 'ArrowRight'].includes(e.key)) return true
  if (!(e.target instanceof HTMLElement)) return false
  if (e.target.closest('input:not([type=checkbox]), textarea, select')) return true
  return (e.key === 'Enter' || e.key === ' ') && e.target.closest('button:not(.op), a, summary') !== null
}

export function Review({ accounts, accountId, startCategory, onTotal }: ScreenProps & { startCategory: RefObject<string | null>; onTotal: (total: number) => void }) {
  const [tab, setTab] = useState<Tab>('inbox')
  const [current, setCurrent] = useState<number | null>(null)
  const [picked, setPicked] = useState<ReadonlySet<number>>(() => new Set())
  const [hidden, setHidden] = useState<ReadonlySet<number>>(undecided)
  const [shownIn, setShownIn] = useState<Record<string, number>>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const accountIds = (accounts ?? []).map(a => a.id).join(',')

  const fetchReview = useCallback(async (): Promise<Loaded> => {
    const query = new URLSearchParams({ take: String(MAX_TAKE) })
    if (accountId) query.set('accountId', accountId)
    const list = await client.review.list(query)
    if (list.items.length < list.total) return { list, counts: await reviewCounts(accountIds ? accountIds.split(',') : []) }
    const counts = new Map(accountIds.split(',').map(id => [id, 0]))
    for (const item of list.items) counts.set(item.accountId, (counts.get(item.accountId) ?? 0) + 1)
    return { list, counts }
  }, [accountId, accountIds])
  const { data, at, error: loadError, load } = useData('review', fetchReview, 'danh sách duyệt', REFRESH_MS)

  const groups = useData('categories', client.categories, 'danh sách nhóm')
  const categories = groups.data ?? NO_CATEGORIES
  // The groups set the column order, so the board waits for them, unless they failed to load.
  const ready = groups.data !== null || groups.error !== null

  // A mail decided here stays hidden until a list loaded after Gmail answered says where it went.
  useEffect(() => { setHidden(undecided()) }, [data])

  const list = data?.list ?? null
  const items = useMemo(() => {
    const rank = new Map([...categories, UNSORTED].map((c, i) => [c, i]))
    const place = (item: ReviewItem) => rank.get(columnOf(item)) ?? categories.length
    return (list?.items ?? []).filter(i => !hidden.has(i.jobId) && (!accountId || i.accountId === accountId)).sort((a, b) => place(a) - place(b))
  }, [list, categories, hidden, accountId])
  const total = (list?.total ?? 0) - (list?.items ?? []).filter(i => hidden.has(i.jobId)).length
  useEffect(() => { if (list) onTotal(total) }, [list, total, onTotal])

  const columns = useMemo(() => {
    const byColumn = new Map<string, ReviewItem[]>()
    for (const item of items) byColumn.set(columnOf(item), [...(byColumn.get(columnOf(item)) ?? []), item])
    return [...byColumn]
  }, [items])

  // Coming from a group on Tổng quan: start at the first mail of that column.
  useEffect(() => {
    if (startCategory.current === null || items.length === 0) return
    const first = items.find(i => columnOf(i) === startCategory.current)
    startCategory.current = null
    if (first) setCurrent(first.jobId)
  }, [items, startCategory])

  const item = items.find(i => i.jobId === current) ?? items[0] ?? null
  const chosen = useMemo(() => items.filter(i => picked.has(i.jobId)), [items, picked])
  const agreeable = chosen.filter(i => columnOf(i) !== UNSORTED)
  const slots = useMemo(() => accountSlots(accounts ?? []), [accounts])

  const board = useRef<HTMLDivElement>(null)
  const shownJob = useRef<number | null>(null)
  const jobId = ready ? item?.jobId ?? null : null
  useEffect(() => {
    const first = shownJob.current === null
    if (shownJob.current === jobId) return
    shownJob.current = jobId
    const card = board.current?.querySelector<HTMLButtonElement>(`[data-job="${jobId}"]`)
    if (!card) return
    card.closest('li')!.scrollIntoView({ block: 'nearest', inline: 'nearest' })
    const active = document.activeElement
    if (!first && (active === document.body || active?.classList.contains('op'))) card.focus({ preventScroll: true })
  }, [jobId, tab])

  const send = useCallback(async () => {
    if (work.sending.length > 0) return
    let problem: string | null = null
    while (work.queue.length > 0) {
      work.sending = work.queue.splice(0, MAX_BATCH)
      const picks = work.sending.filter((d): d is Pick => d.category !== null)
      const skips = work.sending.filter(d => d.category === null).map(d => d.jobId)
      try {
        if (skips.length > 0) say(`Đã bỏ qua ${count.format((await client.review.skip(skips)).skipped)} thư. Thư giữ nguyên, không gắn nhãn.`)
        if (picks.length > 0) problem = await sendPicks(picks, (actions, mails) => void undoRef.current(actions, mails)) ?? problem
      } catch (err) {
        problem = failureReason(err)
      }
      work.sending = []
      await loadRef.current(update => change(update, { leave: false, enter: true }))
    }
    if (problem) setError(`Chưa làm xong (${problem}). Thư chưa gắn được nằm lại ở đây.`)
  }, [])

  async function undo(actions: number[], mails: number) {
    const offered = work.undo
    if (!(await ask({
      title: `Gỡ nhãn vừa gắn cho ${count.format(mails)} thư?`,
      body: 'Thư được trả nhãn như trước. Thư không quay lại danh sách chờ duyệt.',
      confirm: 'Hoàn tác',
    }))) return
    if (work.undo === offered) work.undo = null
    let undone = 0
    try {
      for (const id of actions) undone += (await client.actions.undo(id, ACTION_TIMEOUT_MS)).undone
      say(`Đã gỡ nhãn vừa gắn cho ${count.format(undone)} thư.`)
    } catch (err) {
      if (timedOut(err)) say(`Hoàn tác lâu quá nên đã dừng sau ${count.format(undone)} thư. Làm nốt ở màn Nhật ký.`)
      else setError(`Chưa hoàn tác được: ${failureReason(err)}`)
    }
    void loadRef.current()
  }
  // The queue outlives renders, so it reaches the newest load and undo through refs.
  const loadRef = useRef(load)
  const undoRef = useRef(undo)
  useEffect(() => { loadRef.current = load; undoRef.current = undo })

  function decide(targets: ReviewItem[], categoryOf: (item: ReviewItem) => string | null) {
    if (targets.length === 0) return
    const ids = new Set(targets.map(t => t.jobId))
    const at = item ? items.indexOf(item) : 0
    const next = items.slice(at).find(i => !ids.has(i.jobId)) ?? items.slice(0, at).reverse().find(i => !ids.has(i.jobId))
    work.queue.push(...targets.map(t => ({ jobId: t.jobId, category: categoryOf(t) })))
    change(() => {
      setError(null)
      setHidden(undecided())
      setPicked(new Set())
      setCurrent(next?.jobId ?? null)
    })
    void send()
  }

  async function agreeWith(targets: ReviewItem[], where: string) {
    if (targets.length === 0 || !(await ask({
      title: `Gắn nhãn ${count.format(targets.length)} thư ${where}?`,
      body: `Chỉ thêm nhãn Hub; thư đang ở nhóm khác được gỡ nhãn Hub cũ. ${UNDO_WEEK}`,
      confirm: `Gắn nhãn ${count.format(targets.length)} thư`,
    }))) return
    decide(targets, columnOf)
  }

  async function put(category: string) {
    if (chosen.length === 0) return item ? decide([item], () => category) : undefined
    if (await ask({ title: `Xếp ${count.format(chosen.length)} thư vào nhóm ${category}?`, body: UNDO_WEEK, confirm: `Xếp vào ${category}` })) decide(chosen, () => category)
  }
  const agreeChosen = () => void agreeWith(agreeable, 'theo nhóm AI gợi ý')
  const skip = () => decide(chosen.length > 0 ? chosen : item ? [item] : [], () => null)

  function step(by: number) {
    const next = items[Math.max(0, Math.min(items.length - 1, items.indexOf(item!) + by))]
    if (next) goTo(next)
  }
  function hop(by: number) {
    const next = columns[columns.findIndex(([c]) => c === columnOf(item!)) + by]
    if (next) goTo(next[1][0])
  }
  // A mail past its column's page has no card yet: open that much of the column first.
  function goTo(next: ReviewItem) {
    const at = columns.find(([c]) => c === columnOf(next))![1].indexOf(next)
    setShownIn(s => (at < (s[columnOf(next)] ?? COLUMN_PAGE) ? s : { ...s, [columnOf(next)]: at + COLUMN_PAGE }))
    setCurrent(next.jobId)
  }

  const togglePick = useCallback((id: number) => {
    setPicked(old => {
      const next = new Set(old)
      if (!next.delete(id)) next.add(id)
      return next
    })
    setCurrent(id)
  }, [])
  const open = useCallback((id: number) => {
    setPicked(new Set())
    setCurrent(id)
  }, [])

  function shortcut(key: string): (() => void) | null {
    if (key === 'z') return work.undo
    if (!item) return null
    const category = categories[KEYS.indexOf(key)]
    if (key === 'j') return () => step(1)
    if (key === 'k') return () => step(-1)
    if (key === 'ArrowRight') return () => hop(1)
    if (key === 'ArrowLeft') return () => hop(-1)
    if (key === 'b') return skip
    if (key === 'x') return () => togglePick(item.jobId)
    if (key === 'Escape' && chosen.length > 0) return () => setPicked(new Set())
    if (key === 'Enter' && chosen.length > 0) return agreeChosen
    if (key === 'Enter' && columnOf(item) !== UNSORTED) return () => decide([item], columnOf)
    return category ? () => void put(category) : null
  }
  const onKey = useRef<(e: KeyboardEvent) => void>(() => {})
  useEffect(() => {
    onKey.current = e => {
      if (tab !== 'inbox' || ignoresKey(e)) return
      const run = shortcut(e.key)
      if (!run) return
      e.preventDefault()
      run()
    }
  })
  useEffect(() => {
    const listen = (e: KeyboardEvent) => onKey.current(e)
    document.addEventListener('keydown', listen)
    return () => document.removeEventListener('keydown', listen)
  }, [])

  async function setAuto(enabled: boolean) {
    setBusy(true)
    setError(null)
    try {
      await client.review.setAuto(enabled)
      say(enabled ? 'Đã bật tự gắn nhãn: thư mới AI chắc chắn sẽ có nhãn ở vòng đồng bộ kế tiếp.' : 'Đã tắt tự gắn nhãn: mọi kết quả AI mới chờ bạn duyệt.')
    } catch (err) {
      setError(`Chưa đổi được: ${failureReason(err)}`)
    }
    await load()
    setBusy(false)
  }

  const reload = () => void load()
  const hiddenOf = (id: string) => (list?.items ?? []).filter(i => hidden.has(i.jobId) && i.accountId === id).length
  const countOf = (id: string) => {
    if (!data) return null
    if (id === '') return total
    const n = data.counts.get(id)
    return n === undefined ? null : Math.max(0, n - hiddenOf(id))
  }
  const partial = list !== null && list.items.length < list.shown
  const allPicked = items.length > 0 && chosen.length === items.length

  let body = <SkeletonBoard />
  if (tab === 'tidy') body = <div className="scroll"><div className="two"><Consistency accounts={accounts} categories={categories} onChanged={reload} /></div></div>
  else if (!list && loadError) body = <div />
  else if (list && tab === 'auto') body = (
    <div className="scroll"><div className="two">
      <AutoPanel list={list} busy={busy} onAuto={enabled => void setAuto(enabled)} />
      <SecondOpinionCard reviewAll={list.reviewAll} onStarted={reload} />
    </div></div>
  )
  else if (list && ready && !item) body = accountId && total > 0
    ? <Empty title="Tài khoản này không còn thư nào chờ duyệt">Bấm Mọi tài khoản ở thanh bên để xem thư của hộp khác.</Empty>
    : <Empty title="Không còn thư nào chờ duyệt">Thư AI không chắc chắn sẽ hiện ở đây để bạn chọn nhóm.</Empty>
  else if (list && ready && item) body = (
    <div className="peekwrap">
      <div className="boardwrap">
      <nav className="groups" aria-label="Đi tới cột">
        {columns.map(([column, mails]) => (
          <button key={column} type="button" className="bare" aria-current={column === columnOf(item) ? 'true' : undefined} onClick={() => goTo(mails[0])}>
            {columnName(column)}<span className="meta">{count.format(mails.length)}</span>
          </button>
        ))}
      </nav>
      <div className="board" ref={board}>
        {columns.map(([column, mails]) => (
          <section key={column} className="col" data-f={`col:${column}`} aria-label={columnName(column)}>
            <header>
              <span className="row"><b className="truncate">{columnName(column)}</b><span className="end meta" data-n={`col:${column}`}>{count.format(mails.length)}</span></span>
              {column === UNSORTED ? <span className="meta col-hint">Chọn nhóm cho từng thư</span>
                : <button type="button" className="text" onClick={() => void agreeWith(mails, `vào ${column}`)}>Đúng cả {count.format(mails.length)} thư<span className="sr-only"> vào {column}</span></button>}
            </header>
            <ul className="cards">
              {mails.slice(0, shownIn[column] ?? COLUMN_PAGE).map(m => (
                <Card key={m.jobId} item={m} email={accountEmail(accounts, m.accountId)} slot={slots.get(m.accountId)} isCurrent={m === item}
                  picked={picked.has(m.jobId)} onOpen={open} onPick={togglePick} />
              ))}
              {mails.length > (shownIn[column] ?? COLUMN_PAGE) && (
                <li><button type="button" onClick={() => setShownIn(s => ({ ...s, [column]: (s[column] ?? COLUMN_PAGE) + COLUMN_PAGE }))}>
                  Hiện thêm {count.format(Math.min(COLUMN_PAGE, mails.length - (shownIn[column] ?? COLUMN_PAGE)))} thư
                </button></li>
              )}
            </ul>
          </section>
        ))}
      </div>
      </div>
      <Peek label="Thư đang chọn" subject={chosen.length > 0 ? 'bulk' : String(item.jobId)}>
        {chosen.length > 0
          ? <BulkDetail chosen={chosen.length} agreeable={agreeable.length} categories={categories} onAgree={agreeChosen} onMove={c => void put(c)}
              onSkip={skip} onClear={() => setPicked(new Set())} />
          : <MailDetail item={item} email={accountEmail(accounts, item.accountId)} slot={slots.get(item.accountId)} categories={categories}
              onApply={c => decide([item], () => c)} onSkip={skip} />}
      </Peek>
    </div>
  )

  return (
    <Frame title="Duyệt"
      head={<>
        <Tabs label="Phần của màn Duyệt" value={tab} options={TABS} onChange={next => screen(() => setTab(next))} />
        {tab === 'inbox' && item && (
          <label className="check end">
            <input type="checkbox" checked={allPicked} onChange={() => setPicked(allPicked ? new Set() : new Set(items.map(i => i.jobId)))} />
            {chosen.length > 0 ? `Đã chọn ${count.format(chosen.length)}` : 'Chọn tất cả'}
          </label>
        )}
      </>}
      notes={<>
        <ErrorNote text={loadError} at={list && at} onRetry={reload} />
        <ErrorNote text={groups.error} onRetry={() => void groups.load()} />
        <ErrorNote text={error} />
        {partial && tab === 'inbox' && <p className="note">Đang xem {count.format(list.items.length)} thư mới nhất trong {count.format(list.shown)} thư. Duyệt bớt thì thư cũ hơn hiện ra.</p>}
      </>}>
      {tab === 'inbox' && <AccountFilter accounts={accounts} accountId={accountId} countOf={countOf} />}
      {body}
    </Frame>
  )
}
