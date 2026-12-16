import { useEffect, useRef, useState } from 'react'
import { accountEmail, failureReason, type Account, type ApplyResult, type Rule, type RulePreview } from './api'
import { client } from './client'
import { ask, count, dayTime, Icon } from './ui'

const PREVIEW_TIMEOUT_MS = 60_000
const APPLY_TIMEOUT_MS = 120_000

type Phase = { kind: 'loading' } | { kind: 'error'; message: string } | { kind: 'ready'; preview: RulePreview }

export function labelText(category: string) {
  return category === 'Khác' ? 'Hub/Khác' : `Hub/${category}/<dịch vụ>`
}

function PreviewBody({ rule, preview, accounts }: { rule: Rule; preview: RulePreview; accounts: Account[] | null }) {
  if (preview.total === 0) return (
    <div className="card-hint preview-sum">
      <p className="preview-none">Không có thư đã lưu nào khớp luật này.</p>
      <p className="hint">
        Không tính thư đã ở nhóm {rule.category}, thư bạn tự chuyển nhóm trong Gmail{rule.category === 'Rác' && ', thư thanh toán'}.
        Chạy thử chỉ xét thư đã lưu từ lúc kết nối tài khoản.
      </p>
    </div>
  )

  const actions = [rule.markRead && 'đánh dấu đã đọc', rule.markImportant && 'đánh dấu quan trọng'].filter(Boolean).join(', ')
  const byAccount = Object.entries(preview.byAccount).sort(([, a], [, b]) => b - a)
  return (
    <>
      <p className="card-hint preview-sum">
        <strong>{count.format(preview.total)} thư</strong> sẽ vào <span className="label-chip">{labelText(rule.category)}</span>
        {actions && `, ${actions}`}.
      </p>
      {byAccount.length > 1 && (
        <ul className="by-account" aria-label="Số thư theo tài khoản">
          {byAccount.map(([id, n]) => (
            <li key={id}><span className="truncate">{accountEmail(accounts, id)}</span><span className="num">{count.format(n)}</span></li>
          ))}
        </ul>
      )}
      <ul className="sample-list" aria-label="Thư mẫu">
        {preview.samples.map((s, i) => (
          <li key={i} className="sample">
            <span className="sample-subject truncate">{s.subject?.trim() || '(không có tiêu đề)'}</span>
            <span className="sample-meta">
              {[s.from, s.receivedUtc && dayTime.format(new Date(s.receivedUtc)), byAccount.length > 1 && accountEmail(accounts, s.accountId),
                s.currentCategory && `đang ở ${s.currentCategory}`].filter(Boolean).join(' · ')}
            </span>
          </li>
        ))}
      </ul>
      {preview.total > preview.samples.length && (
        <p className="hint card-hint">Hiện {preview.samples.length} thư mới nhất trong {count.format(preview.total)} thư.</p>
      )}
    </>
  )
}

export function PreviewCard({ rule, accounts, onClose, onApplied, onApplying }: {
  rule: Rule; accounts: Account[] | null; onClose: () => void; onApplied: (message: string) => void; onApplying: (applying: boolean) => void
}) {
  const [phase, setPhase] = useState<Phase>({ kind: 'loading' })
  const [run, setRun] = useState(0)
  const [applying, setApplying] = useState(false)
  const [applyError, setApplyError] = useState<string | null>(null)
  const [failed, setFailed] = useState<ApplyResult['failed']>([])
  const appliedSoFar = useRef(0)
  const heading = useRef<HTMLHeadingElement>(null)

  useEffect(() => {
    let live = true
    heading.current?.focus()
    setPhase({ kind: 'loading' })
    setApplyError(null)
    setFailed([])
    appliedSoFar.current = 0
    client.rules.preview(rule.id, PREVIEW_TIMEOUT_MS)
      .then(preview => { if (live) setPhase({ kind: 'ready', preview }) })
      .catch(err => { if (live) setPhase({ kind: 'error', message: `Chưa chạy thử được: ${failureReason(err)}` }) })
    return () => { live = false }
  }, [rule.id, run])

  useEffect(() => {
    onApplying(applying)
    return () => onApplying(false)
  }, [applying, onApplying])

  async function apply(preview: RulePreview) {
    if (!(await ask({
      title: `Áp luật "${rule.name}" cho ${count.format(preview.total)} thư?`,
      body: 'Luật gắn nhãn các thư này trong Gmail. Hoàn tác được ở Nhật ký trong 7 ngày.',
      confirm: 'Áp dụng',
    }))) return
    setApplying(true)
    setApplyError(null)
    try {
      const result = await client.rules.applyPreview(preview.id, APPLY_TIMEOUT_MS)
      appliedSoFar.current += result.applied
      const done = `Đã áp luật "${rule.name}" cho ${count.format(appliedSoFar.current)} thư.`
        + (result.skipped > 0 ? ` ${count.format(result.skipped)} thư bỏ qua vì đã đổi từ lúc chạy thử.` : '')
      setFailed(result.failed)
      if (result.failed.length === 0) return onApplied(done)
      setApplyError(`${done} Chưa áp được ở ${result.failed.length} tài khoản:`)
    } catch (err) {
      setFailed([])
      setApplyError(`Chưa áp được: ${failureReason(err)}`)
    } finally {
      setApplying(false)
    }
    heading.current?.focus()
  }

  const ready = phase.kind === 'ready' ? phase.preview : null
  const status = phase.kind === 'loading' ? 'Đang xét các thư đã lưu...'
    : applying ? 'Đang áp vào Gmail, có thể mất đến 2 phút...'
    : ready ? `${count.format(ready.total)} thư khớp luật.` : ''
  const again = <button type="button" className="text" onClick={() => setRun(n => n + 1)} disabled={applying}>Chạy thử lại</button>
  return (
    <section className="card preview" aria-labelledby="preview-title" aria-busy={phase.kind === 'loading' || applying}>
      <header className="card-head">
        <h2 id="preview-title" ref={heading} tabIndex={-1}>Chạy thử: {rule.name}</h2>
        <span className="meta">Chưa đổi gì trong Gmail</span>
      </header>
      <output className={ready && !applying ? 'sr-only' : 'card-status'}>{status && <span className="hint">{status}</span>}</output>
      {phase.kind === 'error' && (
        <p className="notice error" role="alert"><Icon name="alert" /><span>{phase.message} {again}</span></p>
      )}
      {ready && <PreviewBody rule={rule} preview={ready} accounts={accounts} />}
      {applyError && (
        <div className="notice error" role="alert">
          <Icon name="alert" />
          <div>
            <p>{applyError} {failed.length === 0 && again}</p>
            {failed.length > 0 && (
              <ul className="failures">
                {failed.map(f => <li key={f.accountId}>{accountEmail(accounts, f.accountId)}: {f.reason}</li>)}
              </ul>
            )}
          </div>
        </div>
      )}
      {ready && ready.total > 0 && (
        <p className="hint card-hint">
          Chạy thử dùng luật đã lưu, xét thư đã lưu từ lúc kết nối tài khoản. Kết quả dùng được trong 1 giờ.
        </p>
      )}
      <div className="form-actions card-foot">
        {ready && ready.total > 0 && (
          <button type="button" className="primary" onClick={() => void apply(ready)} disabled={applying}>
            {applying ? 'Đang áp...' : failed.length > 0 ? 'Áp lại cho tài khoản còn thiếu' : `Áp dụng cho ${count.format(ready.total)} thư`}
          </button>
        )}
        <button type="button" onClick={onClose} disabled={applying}>Đóng</button>
      </div>
    </section>
  )
}
