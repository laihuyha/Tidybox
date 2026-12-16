import { useCallback, useRef, useState } from 'react'
import { usePolling } from './polling'
import { accountEmail, failureReason, timedOut, type Account, type ActionEntry, type ActionReason } from './api'
import { client } from './client'
import { FilterButton } from './inbox'
import { accountSlots, AccountDot, ask, count, dayTime, Icon } from './ui'

const REFRESH_MS = 15_000
const UNDO_TIMEOUT_MS = 60_000
const MAX_ROWS = 500
const isUserLabel = (id: string) => id.startsWith('Label_')

type Kind = 'rule' | 'ai' | 'you' | 'undo'
const KINDS: [Kind, string][] = [['rule', 'Luật'], ['ai', 'AI'], ['you', 'Bạn xếp'], ['undo', 'Hoàn tác']]
const KIND_OF: Record<ActionReason, Kind> = {
  rule: 'rule', preview: 'rule', ai: 'ai', review: 'you', 'same-kind': 'you', service: 'you', 'user-moved': 'you', undo: 'undo',
}

// One run = what one account got from one source within one minute: an AI batch writes one action per label.
type Run = { key: string; accountId: string; reason: ActionReason; ruleName: string | null; at: string; count: number; entries: ActionEntry[] }

function runsOf(entries: ActionEntry[]): Run[] {
  const runs = new Map<string, Run>()
  for (const entry of entries) {
    const key = [entry.accountId, entry.reason, entry.ruleId ?? '', entry.executedAtUtc.slice(0, 16)].join('|')
    const run = runs.get(key)
    if (run) {
      run.entries.push(entry)
      run.count += entry.count
    } else {
      runs.set(key, { key, accountId: entry.accountId, reason: entry.reason, ruleName: entry.ruleName, at: entry.executedAtUtc, count: entry.count, entries: [entry] })
    }
  }
  return [...runs.values()]
}

function runTitle(run: Run): string {
  const n = count.format(run.count)
  const rule = run.ruleName ? `"${run.ruleName}"` : '(đã xoá)'
  switch (run.reason) {
    case 'rule': return `Luật ${rule} xếp ${n} thư mới`
    case 'preview': return `Áp luật ${rule} cho ${n} thư đã có`
    case 'ai': return `AI gắn nhãn ${n} thư`
    case 'review': return `Bạn duyệt ${n} thư AI gợi ý`
    case 'same-kind': return `Xếp ${n} thư theo thư cùng loại`
    case 'service': return `Chuyển ${n} thư sang nhãn dịch vụ`
    case 'undo': return `Hoàn tác ${n} thư`
    case 'user-moved': return `Bỏ nhãn nhóm cũ của ${n} thư bạn chuyển trong Gmail`
  }
}

function tagsOf(entry: ActionEntry): string[] {
  const has = (list: string[], id: string) => list.includes(id)
  return [
    has(entry.removed, 'UNREAD') && 'Đánh dấu đã đọc',
    has(entry.added, 'UNREAD') && 'Đánh dấu chưa đọc',
    has(entry.added, 'IMPORTANT') && 'Đánh dấu quan trọng',
    has(entry.removed, 'IMPORTANT') && 'Bỏ đánh dấu quan trọng',
    entry.reason === 'preview' && entry.removed.some(isUserLabel) && 'Bỏ nhãn nhóm cũ',
    entry.reason === 'undo' && entry.added.some(isUserLabel) && 'Trả nhãn nhóm cũ',
  ].filter((tag): tag is string => Boolean(tag))
}

const undoable = (run: Run) => run.entries.filter(e => e.canUndo && !e.undoneAtUtc)
const labelsOf = (run: Run) => [...new Set(run.entries.map(e => e.labelPath).filter((p): p is string => p !== null))]

function Labels({ run }: { run: Run }) {
  const labels = labelsOf(run)
  if (labels.length === 0) return null
  return labels.length === 1 ? <span className="label-chip">{labels[0]}</span> : <span className="meta">{count.format(labels.length)} nhãn</span>
}

function EntryList({ run, busy, onUndo }: { run: Run; busy: boolean; onUndo: (entries: ActionEntry[], title: string) => void }) {
  return (
    <ul className="run-entries">
      {run.entries.map(entry => {
        const what = entry.labelPath ?? 'Không đổi nhãn nhóm'
        return (
          <li key={entry.id} className={entry.undoneAtUtc ? 'is-undone' : undefined}>
            <span className="run-entry-what">
              {entry.labelPath && <span className="meta">{entry.reason === 'undo' ? 'Gỡ' : 'Gắn'}</span>}
              <span className={entry.labelPath ? 'label-chip' : 'meta'}>{what}</span>
              {tagsOf(entry).map(tag => <span key={tag} className="tag">{tag}</span>)}
              {entry.unconfirmed && !entry.undoneAtUtc && (
                <span className="tag" title="Gmail chưa trả lời; lượt đồng bộ sau sẽ kiểm lại thay đổi này">Chưa xác nhận</span>
              )}
            </span>
            <span className="num">{count.format(entry.count)} thư</span>
            <span className="run-entry-act">
              {entry.undoneAtUtc
                ? <span className="meta">Đã hoàn tác {dayTime.format(new Date(entry.undoneAtUtc))}</span>
                : entry.canUndo && (
                  <button type="button" className="text" disabled={busy} onClick={() => onUndo([entry], `${runTitle(run)}, nhãn ${what}`)}>
                    Hoàn tác<span className="sr-only"> nhãn {what}</span>
                  </button>
                )}
            </span>
          </li>
        )
      })}
    </ul>
  )
}

function RunRow({ run, email, slot, busy, onUndo }: {
  run: Run; email: string; slot: number | undefined; busy: boolean; onUndo: (entries: ActionEntry[], title: string) => void
}) {
  const [open, setOpen] = useState(false)
  const title = runTitle(run)
  const when = dayTime.format(new Date(run.at))
  const pending = undoable(run)
  const allUndone = run.entries.every(e => e.undoneAtUtc)
  const single = run.entries.length === 1 ? run.entries[0] : null
  const detailId = `run-${run.key}`
  return (
    <>
      <tr className={[allUndone && 'is-undone', open && 'is-open'].filter(Boolean).join(' ') || undefined}>
        <td className="nowrap">{when}</td>
        <td><span className="acct"><AccountDot slot={slot} /><span className="truncate" title={email}>{email}</span></span></td>
        <th scope="row" className="run-title">
          {title}
          {single && tagsOf(single).map(tag => <span key={tag} className="tag">{tag}</span>)}
        </th>
        <td><Labels run={run} /></td>
        <td className="act">
          <span className="row-actions">
            {!single && (
              <button type="button" className="text" aria-expanded={open} aria-controls={detailId} onClick={() => setOpen(o => !o)}>
                <Icon name={open ? 'up' : 'down'} />Chi tiết<span className="sr-only">: {title}, {when}</span>
              </button>
            )}
            {allUndone && <span className="meta">Đã hoàn tác</span>}
            {pending.length > 0 && (
              <button type="button" className="text" disabled={busy} onClick={() => onUndo(pending, title)}>
                Hoàn tác<span className="sr-only">: {title}, {when}, {email}</span>
              </button>
            )}
          </span>
        </td>
      </tr>
      {!single && (
        <tr className="detail-row" id={detailId} hidden={!open}>
          <td colSpan={5}><EntryList run={run} busy={busy} onUndo={onUndo} /></td>
        </tr>
      )}
    </>
  )
}

function headline(entries: ActionEntry[] | null, failed: boolean, runs: number): string {
  if (entries === null) return failed ? 'Chưa tải được nhật ký.' : 'Đang tải nhật ký...'
  if (entries.length === 0) return 'Chưa có thao tác nào trong 7 ngày qua.'
  const rows = entries.length >= MAX_ROWS ? `${count.format(MAX_ROWS)} thao tác gần nhất` : `${count.format(entries.length)} thao tác trong 7 ngày qua`
  return `${rows}, gom thành ${count.format(runs)} lượt. Thao tác của luật và AI hoàn tác được trong 7 ngày.`
}

function useActions() {
  const [entries, setEntries] = useState<ActionEntry[] | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const latestLoad = useRef(0)

  const load = useCallback(async () => {
    const attempt = ++latestLoad.current
    try {
      const list = await client.actions.list()
      if (attempt !== latestLoad.current) return
      setEntries(list)
      setLoadError(null)
    } catch (err) {
      if (attempt === latestLoad.current) setLoadError(`Không tải được nhật ký (${failureReason(err)}).`)
    }
  }, [])

  usePolling(load, REFRESH_MS)

  return { entries, loadError, load }
}

export function Activity({ accounts }: { accounts: Account[] | null }) {
  const { entries, loadError, load } = useActions()
  const [error, setError] = useState<string | null>(null)
  const [flash, setFlash] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [accountId, setAccountId] = useState('')
  const [kind, setKind] = useState<Kind | ''>('')

  async function undo(targets: ActionEntry[], title: string) {
    const mails = targets.reduce((n, e) => n + e.count, 0)
    if (!(await ask({
      title: `Hoàn tác "${title}" trên ${count.format(mails)} thư?`,
      body: 'Thư được trả nhãn và trạng thái đọc như trước, và luật, AI sẽ không xếp lại các thư này.',
      confirm: 'Hoàn tác',
    }))) return
    setBusy(true)
    setError(null)
    setFlash(null)
    let undone = 0
    let skipped = 0
    try {
      for (const entry of targets) {
        const result = await client.actions.undo(entry.id, UNDO_TIMEOUT_MS)
        undone += result.undone
        skipped += result.skipped
      }
      setFlash(`Đã hoàn tác ${count.format(undone)} thư.`
        + (skipped > 0 ? ` ${count.format(skipped)} thư giữ nguyên vì đã đổi sau thao tác này (bạn chuyển nhóm, xoá thư, hoặc luật khác đã xếp lại).` : ''))
    } catch (err) {
      const partial = undone > 0 ? ` Đã hoàn tác ${count.format(undone)} thư trước khi lỗi.` : ''
      setError(`Chưa hoàn tác xong (${failureReason(err)}).${partial}` + (timedOut(err) ? ' Bấm Hoàn tác lần nữa để làm nốt phần còn lại.' : ''))
    } finally {
      await load()
      setBusy(false)
      document.getElementById('activity-title')?.focus({ preventScroll: true })
    }
  }

  const runs = runsOf(entries ?? [])
  const byAccount = (id: string) => runs.filter(r => r.accountId === id).length
  const byKind = (k: Kind) => runs.filter(r => KIND_OF[r.reason] === k).length
  const shownRuns = runs.filter(r => (!accountId || r.accountId === accountId) && (!kind || KIND_OF[r.reason] === kind))
  const slots = accountSlots(accounts ?? [])
  return (
    <>
      <div className="screen-head">
        <h1 tabIndex={-1}>Nhật ký</h1>
        <p className="meta head-meta">{headline(entries, loadError !== null, runs.length)}</p>
      </div>
      <output className="flash">{flash && <span className="notice">{flash}</span>}</output>
      <div className="inbox is-two-col">
        <div className="mail-filters" role="group" aria-label="Lọc nhật ký">
          <h2 className="filter-title">Tài khoản</h2>
          <ul className="filter-list">
            <FilterButton pressed={accountId === ''} onClick={() => setAccountId('')} total={runs.length}>Mọi tài khoản</FilterButton>
            {(accounts ?? []).map(a => (
              <FilterButton key={a.id} pressed={accountId === a.id} onClick={() => setAccountId(a.id)} total={byAccount(a.id)}>
                <AccountDot slot={slots.get(a.id)} /><span className="truncate">{a.email}</span>
              </FilterButton>
            ))}
          </ul>
          <h2 className="filter-title">Loại</h2>
          <ul className="filter-list">
            <FilterButton pressed={kind === ''} onClick={() => setKind('')} total={runs.length}>Mọi loại</FilterButton>
            {KINDS.map(([value, label]) => (
              <FilterButton key={value} pressed={kind === value} onClick={() => setKind(value)} total={byKind(value)}>{label}</FilterButton>
            ))}
          </ul>
        </div>
        <section className="log-runs" aria-labelledby="activity-title">
          <div className="mail-toolbar">
            <h2 id="activity-title" className="toolbar-title" tabIndex={-1}>Các lượt</h2>
            <span className="meta">Mới nhất ở trên · đếm theo lượt</span>
          </div>
          {error && <p className="notice error inline" role="alert"><Icon name="alert" /><span>{error}</span></p>}
          {loadError && (
            <p className="notice error inline" role="alert">
              <Icon name="alert" />
              <span>{loadError} <button type="button" className="text" onClick={() => void load()}>Thử lại</button></span>
            </p>
          )}
          {entries === null && !loadError && <p className="hint mail-none">Đang tải nhật ký...</p>}
          {entries?.length === 0 && (
            <div className="empty">
              <span className="empty-mark"><Icon name="inbox" /></span>
              <div>
                <p className="empty-title">Chưa có thao tác nào</p>
                <p className="hint">Khi luật hoặc AI xếp thư, mỗi lượt gắn nhãn hiện ở đây kèm Hoàn tác.</p>
              </div>
            </div>
          )}
          {runs.length > 0 && shownRuns.length === 0 && <p className="hint mail-none">Không có lượt nào khớp bộ lọc.</p>}
          {shownRuns.length > 0 && (
            <div className="table-scroll">
              <table className="data">
                <thead>
                  <tr>
                    <th scope="col">Lúc</th>
                    <th scope="col">Tài khoản</th>
                    <th scope="col">Việc</th>
                    <th scope="col">Nhãn</th>
                    <th scope="col"><span className="sr-only">Thao tác</span></th>
                  </tr>
                </thead>
                <tbody>
                  {shownRuns.map(run => (
                    <RunRow key={run.key} run={run} email={accountEmail(accounts, run.accountId)} slot={slots.get(run.accountId)} busy={busy}
                      onUndo={(targets, title) => void undo(targets, title)} />
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      </div>
    </>
  )
}
