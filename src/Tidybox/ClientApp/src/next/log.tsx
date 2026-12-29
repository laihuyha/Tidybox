import { useState, type ReactNode } from 'react'
import { accountEmail, failureReason, timedOut, type ActionEntry, type ActionReason } from '../api'
import { client } from '../client'
import { accountSlots, ask, count, dayTime, Icon, type IconName } from '../ui'
import { useData } from './data'
import { change } from './motion'
import { Account, AccountFilter, dayName, Empty, ErrorNote, Frame, hourMinute, Peek, say, SkeletonRows, Tabs, type ScreenProps } from './parts'

const REFRESH_MS = 15_000
const UNDO_TIMEOUT_MS = 60_000
const MAX_ROWS = 500
const isUserLabel = (id: string) => id.startsWith('Label_')

type Kind = 'rule' | 'ai' | 'you' | 'undo'
const KINDS: Record<Kind, { icon: IconName | 'ai' | 'you' | 'undo'; label: string }> = {
  rule: { icon: 'rules', label: 'Luật' }, ai: { icon: 'ai', label: 'AI' }, you: { icon: 'you', label: 'Bạn xếp' }, undo: { icon: 'undo', label: 'Hoàn tác' },
}
const KIND_OF: Record<ActionReason, Kind> = {
  rule: 'rule', preview: 'rule', ai: 'ai', review: 'you', 'same-kind': 'you', service: 'you', 'user-moved': 'you', undo: 'undo',
}

const OWN_ICONS: Partial<Record<string, ReactNode>> = {
  ai: <path d="M12 4v4M12 16v4M4 12h4M16 12h4M6.8 6.8l2.4 2.4M14.8 14.8l2.4 2.4M17.2 6.8l-2.4 2.4M9.2 14.8l-2.4 2.4" />,
  you: <><circle cx="12" cy="8.5" r="3.5" /><path d="M5 19.5a7 7 0 0 1 14 0" /></>,
  undo: <><path d="M8.5 5 4.5 9l4 4" /><path d="M5 9h9a5 5 0 0 1 0 10h-3" /></>,
}
function KindIcon({ kind }: { kind: Kind }) {
  const { icon, label } = KINDS[kind]
  const own = OWN_ICONS[icon]
  return <span className="meta" title={label}>{own ? <svg className="icon" viewBox="0 0 24 24" aria-hidden="true">{own}</svg> : <Icon name={icon as IconName} />}<span className="sr-only">{label}</span></span>
}

// One run = what one account got from one source within one minute: an AI batch writes one action per label.
type Run = { key: string; accountId: string; reason: ActionReason; ruleName: string | null; at: string; count: number; entries: ActionEntry[] }

function runsOf(entries: ActionEntry[]): Run[] {
  const runs = new Map<string, Run>()
  for (const entry of entries) {
    const { accountId, reason, ruleName, executedAtUtc: at } = entry
    const key = [accountId, reason, entry.ruleId ?? '', at.slice(0, 16)].join('|')
    const run = runs.get(key) ?? { key, accountId, reason, ruleName, at, count: 0, entries: [] }
    run.entries.push(entry)
    run.count += entry.count
    runs.set(key, run)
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

function tagsOf({ added, removed, reason }: ActionEntry): string[] {
  return [
    removed.includes('UNREAD') && 'Đánh dấu đã đọc',
    added.includes('UNREAD') && 'Đánh dấu chưa đọc',
    added.includes('IMPORTANT') && 'Đánh dấu quan trọng',
    removed.includes('IMPORTANT') && 'Bỏ đánh dấu quan trọng',
    reason === 'preview' && removed.some(isUserLabel) && 'Bỏ nhãn nhóm cũ',
    reason === 'undo' && added.some(isUserLabel) && 'Trả nhãn nhóm cũ',
  ].filter((tag): tag is string => Boolean(tag))
}

const undoable = (run: Run) => run.entries.filter(e => e.canUndo && !e.undoneAtUtc)
const allUndone = (run: Run) => run.entries.every(e => e.undoneAtUtc)
const mailsIn = (entries: ActionEntry[]) => entries.reduce((n, e) => n + e.count, 0)

function RunDetail({ run, email, slot, busy, onUndo }: {
  run: Run; email: string; slot: number | undefined; busy: boolean; onUndo: (entries: ActionEntry[], title: string) => void
}) {
  const pending = undoable(run)
  return (
    <>
      <h2>{runTitle(run)}</h2>
      <Account email={email} slot={slot} />
      <p className="meta">{KINDS[KIND_OF[run.reason]].label}, {hourMinute(run.at)}, {dayName(run.at).toLowerCase()}</p>
      <ul>
        {run.entries.map(entry => {
          const what = entry.labelPath ?? 'Không đổi nhãn nhóm'
          return (
            <li key={entry.id} className="entry">
              <span className="row"><span className={entry.labelPath ? 'label-chip' : 'meta'} title={what}>{what}</span><span className="end">{count.format(entry.count)} thư</span></span>
              <span className="row wraps">
                {tagsOf(entry).map(tag => <span key={tag} className="tag">{tag}</span>)}
                {entry.unconfirmed && !entry.undoneAtUtc && <span className="tag" title="Gmail chưa trả lời; lượt đồng bộ sau sẽ kiểm lại thay đổi này">Chưa xác nhận</span>}
                {entry.undoneAtUtc ? <span className="end meta">Đã hoàn tác {dayTime.format(new Date(entry.undoneAtUtc))}</span>
                  : entry.canUndo && run.entries.length > 1 && (
                    <button type="button" className="text end" disabled={busy} onClick={() => onUndo([entry], `${runTitle(run)}, nhãn ${what}`)}>Hoàn tác nhãn này<span className="sr-only">: {what}</span></button>
                  )}
              </span>
            </li>
          )
        })}
      </ul>
      {pending.length > 0 && <>
        <button type="button" disabled={busy} onClick={() => onUndo(pending, runTitle(run))}>Hoàn tác {count.format(mailsIn(pending))} thư</button>
        <p className="meta">Hoàn tác trả nhãn và trạng thái đọc như trước. Luật và AI sẽ không xếp lại các thư này.</p>
      </>}
    </>
  )
}

export function Log({ accounts, accountId }: ScreenProps) {
  const { data: entries, at, error: loadError, load } = useData('actions', client.actions.list, 'nhật ký', REFRESH_MS)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [kind, setKind] = useState<Kind | ''>('')
  const [selected, setSelected] = useState<string | null>(null)

  async function undo(targets: ActionEntry[], title: string) {
    if (!(await ask({
      title: `Hoàn tác "${title}" trên ${count.format(mailsIn(targets))} thư?`,
      body: 'Thư được trả nhãn và trạng thái đọc như trước, và luật, AI sẽ không xếp lại các thư này.',
      confirm: 'Hoàn tác',
    }))) return
    setBusy(true)
    setError(null)
    let undone = 0
    let skipped = 0
    try {
      for (const entry of targets) {
        const result = await client.actions.undo(entry.id, UNDO_TIMEOUT_MS)
        undone += result.undone
        skipped += result.skipped
      }
      say(`Đã hoàn tác ${count.format(undone)} thư.`
        + (skipped > 0 ? ` ${count.format(skipped)} thư giữ nguyên vì đã đổi sau thao tác này (bạn chuyển nhóm, xoá thư, hoặc luật khác đã xếp lại).` : ''))
    } catch (err) {
      const partial = undone > 0 ? ` Đã hoàn tác ${count.format(undone)} thư trước khi lỗi.` : ''
      setError(`Chưa hoàn tác xong (${failureReason(err)}).${partial}` + (timedOut(err) ? ' Bấm Hoàn tác lần nữa để làm nốt phần còn lại.' : ''))
    }
    await load(update => change(update, { enter: true }))
    setBusy(false)
    if (document.activeElement === document.body) document.querySelector<HTMLElement>('main h1')?.focus({ preventScroll: true })
  }

  const runs = runsOf(entries ?? [])
  const mine = runs.filter(r => !accountId || r.accountId === accountId)
  const kindCount = (k: Kind) => count.format(mine.filter(r => KIND_OF[r.reason] === k).length)
  const shown = mine.filter(r => !kind || KIND_OF[r.reason] === kind)
  const run = shown.find(r => r.key === selected) ?? shown[0]
  const slots = accountSlots(accounts ?? [])
  const days = new Map<string, Run[]>()
  for (const r of shown) days.set(dayName(r.at), [...(days.get(dayName(r.at)) ?? []), r])

  return (
    <Frame title="Nhật ký"
      head={<>
        <Tabs<Kind | ''> label="Loại lượt" value={kind} onChange={next => change(() => setKind(next), { leave: false })}
          options={[['', `Mọi loại (${count.format(mine.length)})`], ...(Object.keys(KINDS) as Kind[]).map((k): [Kind, string] => [k, `${KINDS[k].label} (${kindCount(k)})`])]} />
        <span className="end meta truncate">{(entries?.length ?? 0) >= MAX_ROWS ? `${MAX_ROWS} thao tác gần nhất, hoàn tác được trong 7 ngày` : 'Hoàn tác được trong 7 ngày'}</span>
      </>}
      notes={<><ErrorNote text={loadError} at={entries && at} onRetry={() => void load()} /><ErrorNote text={error} /></>}>
      <AccountFilter accounts={accounts} accountId={accountId} countOf={id => (entries ? runs.filter(r => !id || r.accountId === id).length : null)} />
      {!entries ? (loadError ? <div /> : <SkeletonRows />) : !run ? (
        <div className="scroll"><div className="list">
          {runs.length > 0 ? <Empty title="Không có lượt nào khớp bộ lọc">Đổi loại ở trên hoặc tài khoản ở thanh bên.</Empty>
            : <Empty title="Chưa có thao tác nào trong 7 ngày qua">Khi luật hoặc AI xếp thư, mỗi lượt gắn nhãn hiện ở đây kèm Hoàn tác.</Empty>}
        </div></div>
      ) : (
        <div className="peekwrap">
          <div className="scroll">
            {[...days].map(([day, dayRuns]) => (
              <section key={day} className="list" aria-label={day}>
                <h2>{day}</h2>
                <ul>
                  {dayRuns.map(r => {
                    const email = accountEmail(accounts, r.accountId)
                    const labels = [...new Set(r.entries.map(e => e.labelPath).filter(p => p !== null))]
                    return (
                      <li key={r.key} className={`li log${r === run ? ' on' : ''}${allUndone(r) ? ' off' : ''}`} data-f={`run:${r.key}`}>
                        <span className="meta">{hourMinute(r.at)}</span>
                        <KindIcon kind={KIND_OF[r.reason]} />
                        <button type="button" className="bare op" aria-current={r === run ? 'true' : undefined} onClick={() => setSelected(r.key)}>
                          <b className="truncate">{runTitle(r)}</b><span className="meta"><Account email={email} slot={slots.get(r.accountId)} /></span>
                        </button>
                        <span className="truncate">{labels.length === 1 ? <span className="label-chip" title={labels[0]}>{labels[0]}</span> : labels.length > 1 && <span className="meta">{count.format(labels.length)} nhãn</span>}</span>
                        <span className="num ctl">
                          {allUndone(r) ? <span className="meta">Đã hoàn tác</span> : undoable(r).length > 0 && (
                            <button type="button" className="text" disabled={busy} onClick={() => void undo(undoable(r), runTitle(r))}>Hoàn tác<span className="sr-only">: {runTitle(r)}, {hourMinute(r.at)}, {email}</span></button>
                          )}
                        </span>
                      </li>
                    )
                  })}
                </ul>
              </section>
            ))}
          </div>
          <Peek label="Chi tiết lượt" subject={run.key}>
            <RunDetail run={run} email={accountEmail(accounts, run.accountId)} slot={slots.get(run.accountId)} busy={busy} onUndo={(t, title) => void undo(t, title)} />
          </Peek>
        </div>
      )}
    </Frame>
  )
}
