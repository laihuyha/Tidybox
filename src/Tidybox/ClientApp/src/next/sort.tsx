import { useEffect, useRef, useState, type FormEvent } from 'react'
import { accountEmail, failureReason, timedOut, type Account as AccountRow, type ResortApplied, type ResortJob } from '../api'
import { client } from '../client'
import { labelText } from '../preview'
import { waitsForApply } from '../resort'
import { accountSlots, ask, count, dayTime, Icon, type IconName } from '../ui'
import { useData } from './data'
import { change } from './motion'
import { Account, AccountFilter, ErrorNote, Frame, say, SkeletonRows, type ScreenProps } from './parts'

const ACTIVE_REFRESH_MS = 3_000
const IDLE_REFRESH_MS = 15_000
const APPLY_TIMEOUT_MS = 120_000
const DAY_MS = 86_400_000
const DEFAULT_DAYS = 7

const isActive = (job: ResortJob) => job.state === 'Queued' || job.state === 'Running'
type Group = 'scan' | 'wait' | 'done'
const groupOf = (job: ResortJob): Group => (isActive(job) ? 'scan' : waitsForApply(job) ? 'wait' : 'done')
const GROUPS: [Group, string, string][] = [
  ['scan', 'Đang quét', 'Không có lượt nào đang quét.'],
  ['wait', 'Chờ Áp dụng', 'Quét xong thì lượt chuyển sang đây để bạn xem số thư trước khi áp.'],
  ['done', 'Đã xong', 'Chưa có lượt nào xong.'],
]

function dateInput(ms: number): string {
  const d = new Date(ms)
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}
const startOfDay = (value: string) => new Date(`${value}T00:00:00`).getTime()
const shownDate = (iso: string) => iso.split('-').reverse().join('/')

function parseShownDate(text: string): string | null {
  const m = /^(\d{1,2})\/(\d{1,2})\/(\d{4})$/.exec(text.trim())
  if (!m) return null
  const [day, month, year] = m.slice(1).map(Number)
  const d = new Date(year, month - 1, day)
  return d.getFullYear() === year && d.getMonth() === month - 1 && d.getDate() === day ? dateInput(d.getTime()) : null
}

// A native date input shows the browser's locale (mm/dd/yyyy in an English Edge), so the text is dd/mm/yyyy like the
// rest of the app and the native calendar only opens from the button.
function DateField({ label, value, onChange, max, disabled }: { label: string; value: string; onChange: (iso: string) => void; max: string; disabled?: boolean }) {
  const [draft, setDraft] = useState<string | null>(null)
  const picker = useRef<HTMLInputElement>(null)
  function typed(input: HTMLInputElement) {
    setDraft(input.value)
    const iso = parseShownDate(input.value)
    const problem = input.value.trim() === '' ? '' : iso === null ? 'Nhập ngày dạng ngày/tháng/năm, ví dụ 05/12/2026.' : iso > max ? 'Không chọn được ngày sau hôm nay.' : ''
    input.setCustomValidity(problem)
    if (iso && !problem) onChange(iso)
  }
  return (
    <div className="field"><label><span>{label}</span>
      <input type="text" inputMode="numeric" placeholder="dd/mm/yyyy" autoComplete="off" required disabled={disabled} value={draft ?? shownDate(value)}
        onChange={e => typed(e.target)} onBlur={e => { e.target.setCustomValidity(''); setDraft(null) }} /></label>
      <button type="button" className="icon-btn" disabled={disabled} onClick={() => picker.current?.showPicker()}><Icon name="calendar" /><span className="sr-only">Chọn {label.toLowerCase()} trên lịch</span></button>
      <input ref={picker} type="date" className="date-picker" tabIndex={-1} aria-hidden="true" max={max} value={value}
        onChange={e => { setDraft(null); if (e.target.value) onChange(e.target.value) }} />
    </div>
  )
}

function NewJob({ accounts, onStarted }: { accounts: AccountRow[] | null; onStarted: (email: string) => Promise<void> }) {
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
    }
    setSaving(false)
  }
  return (
    <form className="card job-form" aria-label="Lượt mới" onSubmit={e => void start(e)}>
      <label className="field"><span>Tài khoản</span>
        <select required value={chosen} onChange={e => setAccountId(e.target.value)} disabled={connected.length === 0}>
          {connected.length === 0 && <option value="">{accounts === null ? 'Đang tải tài khoản...' : 'Chưa có tài khoản nào đang kết nối'}</option>}
          {connected.map(a => <option key={a.id} value={a.id}>{a.email}</option>)}
        </select>
      </label>
      <DateField label="Từ ngày" disabled={whole} value={from} onChange={setFrom} max={today} />
      <DateField label="Đến hết ngày" value={to} onChange={setTo} max={today} />
      <label className="check"><input type="checkbox" checked={whole} onChange={e => setWhole(e.target.checked)} />Toàn bộ hộp thư</label>
      <button type="submit" className="primary" disabled={saving || !chosen}>{saving ? 'Đang bắt đầu...' : 'Bắt đầu quét'}</button>
      <p className="meta">
        Chưa đổi gì trong Gmail cho tới khi bạn bấm Áp dụng. Tidybox nạp thư chưa lưu trong khoảng này (khoảng 5 phút cho 1.000 thư), rồi chạy các luật đang bật.
        Thư bạn đã tự xếp giữ nguyên. Thư không khớp luật nào có thể gửi AI ở bước Áp dụng.
      </p>
      {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
    </form>
  )
}

function rangeText(job: ResortJob): string {
  const to = dayTime.format(Date.parse(job.toUtc))
  return job.fromUtc ? `${dayTime.format(Date.parse(job.fromUtc))} đến ${to}` : `Mọi thư trước ${to}`
}

function applyText(ruled: number, toAi: number): string {
  if (ruled === 0) return `Gửi AI ${count.format(toAi)} thư`
  return `Áp dụng cho ${count.format(ruled)} thư` + (toAi > 0 ? `, gửi AI ${count.format(toAi)}` : '')
}

function appliedText(job: ResortJob, result: ResortApplied, useAi: boolean): string {
  return [
    job.total > 0 && `Đã áp luật cho ${count.format(result.applied)} thư. Hoàn tác được ở màn Nhật ký.`,
    result.skipped > 0 && `${count.format(result.skipped)} thư bỏ qua vì đã đổi từ lúc quét.`,
    useAi && !result.aiError && `Đã đưa ${count.format(result.aiQueued)} thư vào hàng chờ AI: thư AI chắc chắn tự có nhãn, còn lại vào màn Duyệt.`,
  ].filter(Boolean).join(' ')
}

function stateOf(job: ResortJob): [IconName, string] | null {
  if (job.applying) return ['clock', 'Đang áp vào Gmail']
  if (job.state === 'Queued') return ['clock', 'Đang chờ lượt']
  if (job.state === 'Running') return ['clock', 'Đang quét']
  if (job.state === 'Cancelled') return ['close', 'Đã huỷ']
  if (job.state === 'Failed') return ['alert', 'Đã dừng']
  if (job.appliedAtUtc) return ['check', `Đã áp ${dayTime.format(Date.parse(job.appliedAtUtc))}`]
  return waitsForApply(job) ? null : ['check', 'Không có gì để áp']
}

function JobCard({ job, email, slot, busy, onCancel, onApply }: {
  job: ResortJob; email: string; slot: number | undefined; busy: boolean; onCancel: () => void; onApply: (useAi: boolean) => void
}) {
  const [useAi, setUseAi] = useState(true)
  const waiting = waitsForApply(job)
  const offerAi = waiting && job.aiCandidates > 0
  const toAi = offerAi && useAi ? job.aiCandidates : 0
  const state = stateOf(job)
  return (
    <li className="job" data-f={`job:${job.id}`}>
      <b><Account email={email} slot={slot} /></b>
      <span>{rangeText(job)}</span>
      {state && <span className="row"><Icon name={state[0]} />{state[1]}</span>}
      <span className="meta">{count.format(job.scanned)} thư đã xét, {count.format(job.imported)} nạp thêm</span>
      {job.error && <p className="notice error"><Icon name="alert" /><span>{job.error}</span></p>}
      {job.state === 'Done' && job.total > 0 && (
        <ul className="matches" aria-label="Số thư theo luật">
          {job.matches.map(m => (
            <li key={m.ruleId}>
              <span className="truncate" title={m.ruleName ?? undefined}>{m.ruleName ?? '(luật đã xoá)'}</span><span className="num">{count.format(m.count)} thư</span>
              {m.category && <span><span className="label-chip">{labelText(m.category)}</span></span>}
            </li>
          ))}
        </ul>
      )}
      {offerAi && (
        <label className="check top"><input type="checkbox" checked={useAi} disabled={busy || job.applying} onChange={e => setUseAi(e.target.checked)} />
          Gửi AI {count.format(job.aiCandidates)} thư không khớp luật (tối đa {count.format(job.aiCalls)} lần gọi)</label>
      )}
      {isActive(job) && <button type="button" disabled={busy} onClick={onCancel}>Huỷ<span className="sr-only"> lượt của {email}</span></button>}
      {waiting && (job.total > 0 || toAi > 0) && (
        <button type="button" className="primary" disabled={busy || job.applying} onClick={() => onApply(toAi > 0)}>
          {busy || job.applying ? 'Đang áp...' : applyText(job.total, toAi)}<span className="sr-only"> của {email}</span></button>
      )}
    </li>
  )
}

export function Sort({ accounts, accountId }: ScreenProps) {
  const [active, setActive] = useState(false)
  const { data: jobs, at, error: loadError, load } = useData('resort', client.resort.list, 'các lượt', active ? ACTIVE_REFRESH_MS : IDLE_REFRESH_MS)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState<ReadonlySet<number>>(() => new Set())
  const running = jobs?.some(j => isActive(j) || j.applying) ?? false
  useEffect(() => { setActive(running) }, [running])
  const animated = (update: () => void) => change(update, { enter: true })

  async function onStarted(email: string) {
    setError(null)
    say(`Đã bắt đầu quét ${email}.`)
    await load(animated)
  }

  async function act(job: ResortJob, action: 'cancel' | 'apply', useAi = false) {
    if (action === 'apply' && !(await ask({
      title: `${applyText(job.total, useAi ? job.aiCandidates : 0)}?`,
      body: (job.total > 0 ? `Luật gắn nhãn ${count.format(job.total)} thư trong Gmail, hoàn tác được ở Nhật ký. ` : '')
        + (useAi ? `${count.format(job.aiCandidates)} thư không khớp luật vào hàng chờ AI: thư AI chắc chắn tự có nhãn, còn lại vào màn Duyệt.` : ''),
      confirm: 'Áp dụng',
    }))) return
    setBusy(ids => new Set(ids).add(job.id))
    setError(null)
    try {
      if (action === 'cancel') await client.resort.cancel(job.id)
      else {
        const result = await client.resort.apply(job.id, useAi, APPLY_TIMEOUT_MS)
        say(appliedText(job, result, useAi))
        if (result.aiError) setError(result.aiError)
      }
    } catch (err) {
      if (action === 'apply' && timedOut(err)) say('Tidybox vẫn đang áp trong nền. Màn này tự cập nhật khi xong, từng thao tác có ở màn Nhật ký.')
      else setError(`${action === 'cancel' ? 'Chưa huỷ được' : 'Chưa áp được'}: ${failureReason(err)}`)
    }
    await load(animated)
    setBusy(ids => new Set([...ids].filter(id => id !== job.id)))
    if (document.activeElement === document.body) document.querySelector<HTMLElement>('main h1')?.focus({ preventScroll: true })
  }

  const slots = accountSlots(accounts ?? [])
  const shown = jobs?.filter(j => !accountId || j.accountId === accountId) ?? []
  return (
    <Frame title="Sắp xếp lại" head={<span className="meta truncate">Chạy luật lên thư cũ theo khoảng ngày, xem số thư rồi mới áp</span>}
      notes={<><ErrorNote text={loadError} at={jobs && at} onRetry={() => void load()} /><ErrorNote text={error} /></>}>
      <AccountFilter accounts={accounts} accountId={accountId} countOf={id => (jobs ? jobs.filter(j => !id || j.accountId === id).length : null)} />
      <div className="scroll">
        <NewJob accounts={accounts} onStarted={onStarted} />
        {!jobs ? !loadError && <SkeletonRows /> : (
          <div className="jobs">
            {GROUPS.map(([group, title, none]) => {
              const list = shown.filter(j => groupOf(j) === group)
              return (
                <section key={group} aria-label={title}>
                  <h2 className="row">{title}<span className="end meta" data-n={`jobs:${group}`}>{count.format(list.length)}</span></h2>
                  {list.length === 0 ? <p className="meta">{none}</p> : (
                    <ul>{list.map(job => (
                      <JobCard key={job.id} job={job} email={accountEmail(accounts, job.accountId)} slot={slots.get(job.accountId)} busy={busy.has(job.id)}
                        onCancel={() => void act(job, 'cancel')} onApply={useAi => void act(job, 'apply', useAi)} />
                    ))}</ul>
                  )}
                </section>
              )
            })}
          </div>
        )}
      </div>
    </Frame>
  )
}
