import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { accountEmail, failureReason, timedOut, type Account, type ResortApplied, type ResortJob, type ResortState } from './api'
import { client } from './client'
import { labelText } from './preview'
import { AccountDot, accountSlots, ask, count, dayTime, Icon, NoData, type IconName } from './ui'

const ACTIVE_REFRESH_MS = 3_000
const IDLE_REFRESH_MS = 15_000
const APPLY_TIMEOUT_MS = 120_000
const DAY_MS = 86_400_000
const DEFAULT_DAYS = 7

const STATE_TEXT: Record<ResortState, string> = {
  Queued: 'Đang chờ lượt', Running: 'Đang quét', Done: 'Quét xong', Cancelled: 'Đã huỷ', Failed: 'Đã dừng',
}
const STATE_ICON: Record<ResortState, IconName> = { Queued: 'clock', Running: 'clock', Done: 'check', Cancelled: 'close', Failed: 'alert' }

const isActive = (job: ResortJob) => job.state === 'Queued' || job.state === 'Running'
export const waitsForApply = (job: ResortJob) => job.state === 'Done' && !job.appliedAtUtc && (job.total > 0 || job.aiCandidates > 0)

function dateInput(ms: number): string {
  const d = new Date(ms)
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

const startOfDay = (value: string) => new Date(`${value}T00:00:00`).getTime()

const shownDate = (iso: string) => (iso ? iso.split('-').reverse().join('/') : '')

function parseShownDate(text: string): string | null {
  const m = /^(\d{1,2})\/(\d{1,2})\/(\d{4})$/.exec(text.trim())
  if (!m) return null
  const [day, month, year] = [Number(m[1]), Number(m[2]), Number(m[3])]
  const d = new Date(year, month - 1, day)
  return d.getFullYear() === year && d.getMonth() === month - 1 && d.getDate() === day ? dateInput(d.getTime()) : null
}

// A native date input shows the browser's locale (mm/dd/yyyy in an English Edge), so the text is dd/mm/yyyy like the
// rest of the app and the native calendar only opens from the button.
function DateField({ label, value, onChange, max, disabled, required }: {
  label: string; value: string; onChange: (iso: string) => void; max?: string; disabled?: boolean; required?: boolean
}) {
  const [draft, setDraft] = useState<string | null>(null)
  const picker = useRef<HTMLInputElement>(null)

  function typed(input: HTMLInputElement) {
    setDraft(input.value)
    const iso = parseShownDate(input.value)
    const problem = input.value.trim() === '' ? '' : iso === null ? 'Nhập ngày dạng ngày/tháng/năm, ví dụ 05/12/2026.'
      : max && iso > max ? 'Không chọn được ngày sau hôm nay.' : ''
    input.setCustomValidity(problem)
    if (iso && !problem) onChange(iso)
  }

  return (
    <label className="field field-date">
      <span>{label}</span>
      <span className="date-input">
        <input type="text" inputMode="numeric" placeholder="dd/mm/yyyy" autoComplete="off" required={required} disabled={disabled}
          value={draft ?? shownDate(value)} onChange={e => typed(e.target)}
          onBlur={e => { e.target.setCustomValidity(''); setDraft(null) }} />
        <button type="button" disabled={disabled} onClick={() => picker.current?.showPicker()}>
          <Icon name="calendar" /><span className="sr-only">Chọn {label.toLowerCase()} trên lịch</span>
        </button>
        <input ref={picker} type="date" className="date-picker" tabIndex={-1} aria-hidden="true" max={max} value={value}
          onChange={e => { setDraft(null); if (e.target.value) onChange(e.target.value) }} />
      </span>
    </label>
  )
}

function rangeText(job: ResortJob): string {
  const to = dayTime.format(Date.parse(job.toUtc))
  return job.fromUtc ? `${dayTime.format(Date.parse(job.fromUtc))} → ${to}` : `Mọi thư trước ${to}`
}

function applyText(ruled: number, toAi: number): string {
  if (ruled === 0) return `Gửi AI ${count.format(toAi)} thư`
  return `Áp dụng cho ${count.format(ruled)} thư` + (toAi > 0 ? `, gửi AI ${count.format(toAi)}` : '')
}

function confirmApply(job: ResortJob, toAi: number): Promise<boolean> {
  const rules = job.total > 0 ? `Luật gắn nhãn ${count.format(job.total)} thư trong Gmail, hoàn tác được ở Nhật ký. ` : ''
  const ai = toAi > 0 ? `${count.format(toAi)} thư không khớp luật vào hàng chờ AI: thư AI chắc chắn tự có nhãn, còn lại vào màn Duyệt.` : ''
  return ask({ title: `${applyText(job.total, toAi)}?`, body: rules + ai, confirm: 'Áp dụng' })
}

function appliedText(job: ResortJob, result: ResortApplied, useAi: boolean): string {
  const rules = job.total > 0 ? `Đã áp luật cho ${count.format(result.applied)} thư. Hoàn tác được ở màn Nhật ký.` : ''
  const skipped = result.skipped > 0 ? ` ${count.format(result.skipped)} thư bỏ qua vì đã đổi từ lúc quét.` : ''
  const ai = useAi && !result.aiError ? ` Đã đưa ${count.format(result.aiQueued)} thư vào hàng chờ AI: thư AI chắc chắn tự có nhãn, còn lại vào màn Duyệt.` : ''
  return rules + skipped + ai
}

const stillApplying = (action: string, err: unknown) => action === 'apply' && timedOut(err)

const focusJobs = (preventScroll: boolean) => document.getElementById('resort-jobs-title')?.focus({ preventScroll })

function NewJobForm({ accounts, onStarted }: { accounts: Account[] | null; onStarted: (email: string) => Promise<void> }) {
  const [accountId, setAccountId] = useState('')
  const [whole, setWhole] = useState(false)
  const [from, setFrom] = useState(() => dateInput(Date.now() - (DEFAULT_DAYS - 1) * DAY_MS))
  const [to, setTo] = useState(() => dateInput(Date.now()))
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const connected = accounts?.filter(a => a.status === 'Connected') ?? []
  const chosen = connected.some(a => a.id === accountId) ? accountId : connected[0]?.id ?? ''
  const today = dateInput(Date.now())

  async function start(e: FormEvent) {
    e.preventDefault()
    if (!whole && from > to) return setError('Ngày bắt đầu phải trước ngày kết thúc.')
    setSaving(true)
    setError(null)
    try {
      await client.resort.start({
        accountId: chosen,
        fromUtc: whole ? null : new Date(startOfDay(from)).toISOString(),
        toUtc: new Date(startOfDay(to) + DAY_MS).toISOString(),
      })
      await onStarted(accountEmail(accounts, chosen))
    } catch (err) {
      setError(`Chưa bắt đầu được: ${failureReason(err)}`)
    } finally {
      setSaving(false)
    }
  }

  return (
    <section className="card resort-new" aria-labelledby="resort-new-title">
      <header className="card-head">
        <h2 id="resort-new-title">Lượt mới</h2>
        <span className="meta">Chưa đổi gì trong Gmail cho tới khi bạn bấm Áp dụng</span>
      </header>
      <form className="inline-form" onSubmit={start}>
        <label className="field field-account">
          <span>Tài khoản</span>
          <select required value={chosen} onChange={e => setAccountId(e.target.value)} disabled={connected.length === 0}>
            {accounts === null && <option value="">Đang tải tài khoản...</option>}
            {accounts !== null && connected.length === 0 && <option value="">Chưa có tài khoản nào đang kết nối</option>}
            {connected.map(a => <option key={a.id} value={a.id}>{a.email}</option>)}
          </select>
        </label>
        <DateField label="Từ ngày" required={!whole} disabled={whole} value={from} onChange={setFrom} max={today} />
        <DateField label="Đến hết ngày" required value={to} onChange={setTo} max={today} />
        <label className="check"><input type="checkbox" checked={whole} onChange={e => setWhole(e.target.checked)} />Toàn bộ hộp thư</label>
        <button type="submit" className="primary" disabled={saving || !chosen}>{saving ? 'Đang bắt đầu...' : 'Bắt đầu quét'}</button>
      </form>
      <p className="hint card-hint">
        Tidybox nạp thư chưa lưu trong khoảng này (khoảng 5 phút cho 1.000 thư), rồi chạy các luật đang bật theo thứ tự.
        Thư đã có nhãn Hub do bạn xếp giữ nguyên. Thư không khớp luật nào có thể gửi AI ở bước Áp dụng.
      </p>
      {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
    </section>
  )
}

function stateOf(job: ResortJob): [IconName, string] {
  if (job.applying) return ['clock', 'Đang áp vào Gmail']
  if (job.state !== 'Done') return [STATE_ICON[job.state], STATE_TEXT[job.state]]
  if (job.appliedAtUtc) return ['check', `Đã áp ${dayTime.format(Date.parse(job.appliedAtUtc))}`]
  return waitsForApply(job) ? ['clock', 'Chờ Áp dụng'] : ['check', 'Không có gì để áp']
}

function JobState({ job }: { job: ResortJob }) {
  const [icon, text] = stateOf(job)
  return <span className={waitsForApply(job) && !job.applying ? 'job-state is-waiting' : 'job-state'}><Icon name={icon} />{text}</span>
}

function JobDetail({ job, offerAi, useAi, applying, onUseAi }: {
  job: ResortJob; offerAi: boolean; useAi: boolean; applying: boolean; onUseAi: (on: boolean) => void
}) {
  return (
    <>
      {job.error && <p className="notice error inline"><Icon name="alert" /><span>{job.error}</span></p>}
      {job.state === 'Done' && job.total > 0 && (
        <ul className="match-list" aria-label="Số thư theo luật">
          {job.matches.map(m => (
            <li key={m.ruleId}>
              <span className="match-rule">
                <span className="truncate">{m.ruleName ?? '(luật đã xoá)'}</span>
                {m.category && <span className="label-chip">{labelText(m.category)}</span>}
              </span>
              <span className="num">{count.format(m.count)} thư</span>
            </li>
          ))}
        </ul>
      )}
      {offerAi && (
        <label className="check">
          <input type="checkbox" checked={useAi} onChange={e => onUseAi(e.target.checked)} disabled={applying} />
          Gửi AI {count.format(job.aiCandidates)} thư không khớp luật (tối đa {count.format(job.aiCalls)} lần gọi)
        </label>
      )}
    </>
  )
}

function JobRow({ job, accounts, slot, busy, onCancel, onApply }: {
  job: ResortJob; accounts: Account[] | null; slot: number | undefined; busy: boolean; onCancel: () => void; onApply: (useAi: boolean) => void
}) {
  const [useAi, setUseAi] = useState(true)
  const [open, setOpen] = useState(() => waitsForApply(job) || job.error !== null)
  const needsApply = waitsForApply(job)
  useEffect(() => { if (needsApply) setOpen(true) }, [needsApply])
  const email = accountEmail(accounts, job.accountId)
  const done = job.state === 'Done'
  const waiting = done && !job.appliedAtUtc
  const offerAi = waiting && job.aiCandidates > 0
  const sendAi = offerAi && useAi
  const applying = busy || job.applying
  const hasDetail = (done && job.total > 0) || offerAi || job.error !== null
  const detailId = `resort-job-${job.id}`
  return (
    <>
      <tr className={open && hasDetail ? 'is-open' : undefined}>
        <th scope="row"><span className="acct"><AccountDot slot={slot} /><span className="truncate" title={email}>{email}</span></span></th>
        <td>{rangeText(job)}</td>
        <td><JobState job={job} />{isActive(job) && <span className="sr-only">, đang chạy</span>}</td>
        <td className="num">{count.format(job.scanned)}</td>
        <td className="num">{count.format(job.imported)}</td>
        <td className="num">{done ? count.format(job.total) : <NoData />}</td>
        <td className="act">
          <span className="row-actions">
            {hasDetail && (
              <button type="button" className="text" aria-expanded={open} aria-controls={detailId} onClick={() => setOpen(o => !o)}>
                <Icon name={open ? 'up' : 'down'} />Chi tiết<span className="sr-only"> lượt của {email}</span>
              </button>
            )}
            {isActive(job) && <button type="button" onClick={onCancel} disabled={busy}>Huỷ<span className="sr-only"> lượt của {email}</span></button>}
            {waiting && (job.total > 0 || sendAi) && (
              <button type="button" className="primary" onClick={() => onApply(sendAi)} disabled={applying}>
                {applying ? 'Đang áp...' : applyText(job.total, sendAi ? job.aiCandidates : 0)}
                <span className="sr-only"> của {email}</span>
              </button>
            )}
          </span>
        </td>
      </tr>
      {hasDetail && (
        <tr className="detail-row" id={detailId} hidden={!open}>
          <td colSpan={7}>
            <JobDetail job={job} offerAi={offerAi} useAi={useAi} applying={applying} onUseAi={setUseAi} />
          </td>
        </tr>
      )}
    </>
  )
}

export function Resort({ accounts }: { accounts: Account[] | null }) {
  const [jobs, setJobs] = useState<ResortJob[] | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [flash, setFlash] = useState<string | null>(null)
  const [busy, setBusy] = useState<ReadonlySet<number>>(() => new Set())
  const started = useRef(0)
  const shown = useRef(0)

  // Any answer newer than the one on screen is used, so polling faster than the server answers cannot freeze the list.
  const load = useCallback(async () => {
    const attempt = ++started.current
    try {
      const list = await client.resort.list()
      if (attempt < shown.current) return
      shown.current = attempt
      setJobs(list)
      setLoadError(null)
    } catch (err) {
      if (attempt > shown.current) setLoadError(`Không tải được các lượt (${failureReason(err)}).`)
    }
  }, [])

  const active = jobs?.some(j => isActive(j) || j.applying) ?? false
  useEffect(() => { void load() }, [load])
  useEffect(() => {
    const refresh = setInterval(() => { if (!document.hidden) void load() }, active ? ACTIVE_REFRESH_MS : IDLE_REFRESH_MS)
    return () => clearInterval(refresh)
  }, [active, load])

  async function onStarted(email: string) {
    setError(null)
    setFlash(`Đã bắt đầu quét ${email}. Tiến độ hiện ở mục Các lượt.`)
    await load()
    focusJobs(false)
  }

  async function act(job: ResortJob, action: 'cancel' | 'apply', useAi = false) {
    if (action === 'apply' && !(await confirmApply(job, useAi ? job.aiCandidates : 0))) return
    const trigger = document.activeElement
    setBusy(ids => new Set(ids).add(job.id))
    setError(null)
    setFlash(null)
    try {
      if (action === 'cancel') {
        await client.resort.cancel(job.id)
      } else {
        const result = await client.resort.apply(job.id, useAi, APPLY_TIMEOUT_MS)
        setFlash(appliedText(job, result, useAi))
        if (result.aiError) setError(result.aiError)
      }
    } catch (err) {
      if (stillApplying(action, err))
        setFlash('Tidybox vẫn đang áp trong nền. Màn này tự cập nhật khi xong, từng thao tác có ở màn Nhật ký.')
      else
        setError(`${action === 'cancel' ? 'Chưa huỷ được' : 'Chưa áp được'}: ${failureReason(err)}`)
    } finally {
      await load()
      setBusy(ids => {
        const next = new Set(ids)
        next.delete(job.id)
        return next
      })
      const focused = document.activeElement
      if (focused === trigger || focused === document.body || !trigger?.isConnected) focusJobs(true)
    }
  }

  const running = jobs?.filter(isActive).length ?? 0
  const slots = accountSlots(accounts ?? [])
  return (
    <>
      <div className="screen-head">
        <h1 tabIndex={-1}>Sắp xếp lại</h1>
        <p className="meta head-meta">
          {running > 0 ? `${running} lượt đang quét, màn này tự cập nhật.` : 'Chạy luật lên thư cũ theo khoảng ngày, xem số thư rồi mới áp.'}
        </p>
      </div>
      <output className="flash">{flash && <span className="notice">{flash}</span>}</output>
      <NewJobForm accounts={accounts} onStarted={onStarted} />
      <section className="card resort-jobs" aria-labelledby="resort-jobs-title">
        <header className="card-head">
          <h2 id="resort-jobs-title" tabIndex={-1}>Các lượt</h2>
          <span className="meta">Mới nhất ở trên · "Không có gì để áp": thư đã đúng nhóm, do bạn xếp, hoặc không khớp luật nào</span>
        </header>
        {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
        {loadError && (
          <p className="notice error" role="alert">
            <Icon name="alert" />
            <span>{loadError} <button type="button" className="text" onClick={() => void load()}>Thử lại</button></span>
          </p>
        )}
        {jobs === null && !loadError && <p className="hint card-hint">Đang tải...</p>}
        {jobs?.length === 0 && (
          <div className="empty">
            <span className="empty-mark"><Icon name="inbox" /></span>
            <div>
              <p className="empty-title">Chưa có lượt nào</p>
              <p className="hint">Chọn tài khoản và khoảng ngày ở khung Lượt mới để xếp thư cũ theo luật.</p>
            </div>
          </div>
        )}
        {jobs && jobs.length > 0 && (
          <div className="table-scroll">
            <table className="data">
              <thead>
                <tr>
                  <th scope="col">Tài khoản</th>
                  <th scope="col">Khoảng thư</th>
                  <th scope="col">Trạng thái</th>
                  <th scope="col" className="num">Đã xét</th>
                  <th scope="col" className="num">Nạp thêm</th>
                  <th scope="col" className="num">Luật xếp</th>
                  <th scope="col"><span className="sr-only">Thao tác</span></th>
                </tr>
              </thead>
              <tbody>
                {jobs.map(job => (
                  <JobRow key={job.id} job={job} accounts={accounts} slot={slots.get(job.accountId)} busy={busy.has(job.id)}
                    onCancel={() => void act(job, 'cancel')} onApply={useAi => void act(job, 'apply', useAi)} />
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </>
  )
}
