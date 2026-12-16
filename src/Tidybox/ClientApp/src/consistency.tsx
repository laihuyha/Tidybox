import { useCallback, useEffect, useState } from 'react'
import { accountEmail, failureReason, type Account } from './api'
import { client, type ConsistencyStatus as Status, type EmptyLabels, type Failed, type SplitSender } from './client'
import { ask, count, Icon } from './ui'

const ACTION_TIMEOUT_MS = 300_000
const SENDER_PAGE = 20

const failedText = (failed: Failed) =>
  failed.length > 0 ? ` Chưa làm được ở ${failed.length} tài khoản: ${failed.map(f => f.reason).join('; ')}` : ''

function SplitRow({ sender, categories, busy, onFile, onKeep }: {
  sender: SplitSender; categories: string[]; busy: boolean; onFile: (category: string) => void; onKeep: () => void
}) {
  const used = sender.groups.map(g => g.category)
  // Choosing only picks: arrow keys on a closed select fire change, so the Gmail write waits for the button.
  const [picked, setPicked] = useState('')
  return (
    <li className="review split">
      <div className="review-main">
        <span className="review-subject">{sender.sender}</span>
        <div className="review-ai">
          {sender.groups.map(g => <span key={g.category} className="tag">{g.category} <span className="num">{count.format(g.count)}</span></span>)}
        </div>
      </div>
      <div className="review-act">
        <select value={picked} disabled={busy} aria-label={`Nhóm để xếp mọi thư của ${sender.sender}`}
          onChange={e => setPicked(e.target.value)}>
          <option value="">Xếp cả vào...</option>
          {[...used, ...categories.filter(c => !used.includes(c))].map(c => <option key={c} value={c}>{c}</option>)}
        </select>
        <button type="button" disabled={busy || !picked} onClick={() => onFile(picked)}>
          Xếp<span className="sr-only"> mọi thư của {sender.sender} vào {picked}</span>
        </button>
        <button type="button" className="text" disabled={busy} onClick={onKeep}>
          Giữ tách<span className="sr-only"> {sender.sender}</span>
        </button>
      </div>
    </li>
  )
}

// One kind of mail in one group: the AI's odd ones out, senders split across groups, and Hub labels left empty.
export function Consistency({ accounts, categories, onChanged }: { accounts: Account[] | null; categories: string[]; onChanged: () => void }) {
  const [status, setStatus] = useState<Status | null>(null)
  const [empty, setEmpty] = useState<EmptyLabels | null>(null)
  const [shown, setShown] = useState(SENDER_PAGE)
  const [busy, setBusy] = useState(false)
  const [flash, setFlash] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(async () => {
    try {
      setStatus(await client.consistency.status())
    } catch (err) {
      setError(`Không kiểm được thư lệch nhóm (${failureReason(err)}).`)
    }
  }, [])

  useEffect(() => {
    void load()
  }, [load])

  async function act(run: () => Promise<string>) {
    setBusy(true)
    setError(null)
    setFlash(null)
    try {
      setFlash(await run())
    } catch (err) {
      setError(`Chưa làm được: ${failureReason(err)}`)
    } finally {
      await load()
      onChanged()
      setBusy(false)
    }
  }

  async function settle() {
    if (!status) return
    if (!(await ask({
      title: `Chuyển ${count.format(status.moves)} thư về nhóm của thư cùng loại và đổi ${count.format(status.suggestions)} gợi ý ở màn Duyệt?`,
      body: 'Chỉ đổi nhãn Hub, hoàn tác được ở Nhật ký trong 7 ngày. Nhãn không còn thư sau khi chuyển sẽ bị xoá, thư thì không.',
      confirm: `Chuyển ${count.format(status.moves)} thư`,
    }))) return
    void act(async () => {
      const r = await client.consistency.settle(ACTION_TIMEOUT_MS)
      return `Đã chuyển ${count.format(r.moved)} thư, đổi ${count.format(r.suggested)} gợi ý.`
        + (r.skipped > 0 ? ` ${count.format(r.skipped)} thư giữ nguyên vì đã đổi nhóm từ trước.` : '') + failedText(r.failed)
    })
  }

  const countEmpty = () => act(async () => {
    const r = await client.consistency.emptyLabels(ACTION_TIMEOUT_MS)
    setEmpty(r)
    const total = r.accounts.reduce((n, a) => n + a.labels.length, 0)
    return (total === 0 ? 'Không có nhãn Hub nào trống.' : `Có ${count.format(total)} nhãn Hub không còn thư nào.`) + failedText(r.failed)
  })

  async function prune() {
    if (!(await ask({
      title: `Xoá ${count.format(emptyCount)} nhãn Hub không còn thư nào?`,
      body: 'Chỉ xoá nhãn, không xoá thư. Nhãn tự có lại khi có thư mới vào nhóm đó.',
      confirm: 'Xoá nhãn trống',
    }))) return
    void act(async () => {
      const r = await client.consistency.pruneLabels(ACTION_TIMEOUT_MS)
      setEmpty(null)
      return `Đã xoá ${count.format(r.accounts.reduce((n, a) => n + a.labels.length, 0))} nhãn trống.` + failedText(r.failed)
    })
  }

  async function fileSender(sender: string, total: number, category: string) {
    if (!(await ask({
      title: `Xếp tối đa ${count.format(total)} thư của ${sender} vào nhóm ${category}?`,
      body: `Tidybox tạo luật "Người gửi ${sender}" ở màn Luật để thư sau cũng vào đó. `
        + 'Thư bạn đã tự xếp và thư luật khác đã xếp (như cảnh báo bảo mật) giữ nguyên. Hoàn tác được ở Nhật ký trong 7 ngày.',
      confirm: `Xếp vào ${category}`,
    }))) return
    void act(async () => {
      const r = await client.consistency.fileSender(sender, category, ACTION_TIMEOUT_MS)
      return `Đã xếp ${count.format(r.applied)} thư của ${sender} vào ${category} và tạo luật cho thư sau.` + failedText(r.failed)
    })
  }

  const keep = (sender: string) => act(async () => {
    await client.consistency.keepSender(sender)
    return `Giữ tách ${sender}: người gửi này không hiện ở đây nữa.`
  })

  const emptyCount = empty?.accounts.reduce((n, a) => n + a.labels.length, 0) ?? 0
  const senders = status?.senders ?? []
  return (
    <>
      <section className="card review-auto" aria-labelledby="same-title">
        <header className="card-head">
          <h2 id="same-title">Thư cùng loại, cùng nhóm</h2>
        </header>
        <output className="flash">{flash && <span className="notice">{flash}</span>}</output>
        {error && <p className="notice error inline" role="alert"><Icon name="alert" /><span>{error}</span></p>}
        {status === null && !error && <p className="hint card-hint">Đang kiểm thư lệch nhóm...</p>}
        {status && (
          <>
            <dl className="kv">
              <div>
                <dt>Thư xếp lệch</dt>
                <dd className="num">{count.format(status.moves)}</dd>
              </div>
              <div>
                <dt>Gợi ý sẽ đổi</dt>
                <dd className="num">{count.format(status.suggestions)}</dd>
              </div>
            </dl>
            {status.pairs.length > 0 && (
              <ul className="pairs" aria-label="Nhóm sẽ đổi">
                {status.pairs.map(p => (
                  <li key={`${p.from}>${p.to}`}>
                    <span className="label-chip">{p.from}</span>
                    <span aria-hidden="true">→</span><span className="sr-only">sang</span>
                    <span className="label-chip">{p.to}</span>
                    <span className="meta num">{count.format(p.count)} thư</span>
                  </li>
                ))}
              </ul>
            )}
            {status.moves + status.suggestions === 0 && <p className="ai-note">Không có thư nào lệch nhóm cùng loại.</p>}
            <p className="ai-note">
              Thư xếp lệch: AI đã gắn nhãn khác với các thư cùng loại. Gợi ý sẽ đổi: thư chờ duyệt mà gợi ý của AI khác nhóm của thư cùng loại.
              Cùng loại là cùng người gửi, cùng mẫu tiêu đề, chỉ khác số; loại nào có từ 3 thư và 80% ở một nhóm thì cả loại theo nhóm đó, thư mới cũng vậy.
            </p>
            <div className="ai-actions">
              {status.moves + status.suggestions > 0 && (
                <button type="button" className="primary" disabled={busy} onClick={settle}>
                  {status.moves > 0 ? `Chuyển ${count.format(status.moves)} thư về nhóm cùng loại` : `Đổi ${count.format(status.suggestions)} gợi ý theo nhóm cùng loại`}
                </button>
              )}
              <button type="button" disabled={busy} onClick={() => void countEmpty()}>Đếm nhãn trống</button>
              {emptyCount > 0 && <button type="button" disabled={busy} onClick={prune}>Xoá {count.format(emptyCount)} nhãn trống</button>}
            </div>
            {emptyCount > 0 && (
              <details className="empty-labels">
                <summary>Xem {count.format(emptyCount)} nhãn trống</summary>
                {empty!.accounts.filter(a => a.labels.length > 0).map(a => (
                  <div key={a.accountId}>
                    <p className="meta">{accountEmail(accounts, a.accountId)}</p>
                    <ul>{a.labels.map(l => <li key={l}>{l}</li>)}</ul>
                  </div>
                ))}
              </details>
            )}
          </>
        )}
      </section>

      {senders.length > 0 && (
        <section className="card review-auto" aria-labelledby="split-title">
          <header className="card-head">
            <h2 id="split-title">Người gửi ở nhiều nhóm <span className="count num">{count.format(senders.length)}</span></h2>
          </header>
          <p className="ai-note">
            Chọn một nhóm cho cả người gửi, hoặc bấm Giữ tách khi người đó gửi nhiều loại thư thật (vd biên nhận và quảng cáo). Thư do luật xếp không tính ở đây.
          </p>
          <ul className="review-list">
            {senders.slice(0, shown).map(s => (
              <SplitRow key={s.sender} sender={s} categories={categories} busy={busy}
                onFile={category => fileSender(s.sender, s.total, category)} onKeep={() => void keep(s.sender)} />
            ))}
          </ul>
          {shown < senders.length && (
            <div className="card-foot review-foot">
              <span className="meta">Đang hiện {count.format(shown)}/{count.format(senders.length)} người gửi, nhiều thư nhất ở trên.</span>
              <button type="button" onClick={() => setShown(n => n + SENDER_PAGE)}>Hiện thêm</button>
            </div>
          )}
        </section>
      )}
    </>
  )
}
