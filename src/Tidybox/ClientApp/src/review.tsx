import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react'
import { failureReason, reviewCounts, timedOut, type Account, type ApplyOutcome } from './api'
import { client, type SecondOpinion } from './client'
import { Consistency } from './consistency'
import { FAILED, Inbox, percent, type Pick, type ReviewList } from './inbox'
import { ask, count, Icon } from './ui'

type ApplyResult = ApplyOutcome & { failed: { accountId: string; reason: string }[] }
type Tab = 'inbox' | 'tidy' | 'auto'
type Toast = { text: string; undo: number[]; mails: number }
const modelName = (model: string) => model.charAt(0).toUpperCase() + model.slice(1)

const TABS: [Tab, string][] = [['inbox', 'Thư chờ duyệt'], ['tidy', 'Dọn nhóm'], ['auto', 'Tự gắn nhãn']]
const PAGE = 100
const MAX_TAKE = 500
const ACTION_TIMEOUT_MS = 300_000
// D14: auto-label is worth switching on once the AI agrees with you on 90% of at least 100 reviewed mails.
const TARGET_RATE = 0.9
const TARGET_REVIEWED = 100

function accuracyHint(reviewed: number, agreed: number): string {
  if (reviewed < TARGET_REVIEWED) return `Duyệt thêm ${count.format(TARGET_REVIEWED - reviewed)} thư để đủ ${TARGET_REVIEWED} thư đo độ đúng. Đạt ${percent.format(TARGET_RATE)} thì nên bật tự gắn nhãn.`
  return agreed / reviewed >= TARGET_RATE
    ? 'Đã đạt mức để bật tự gắn nhãn.'
    : `Chưa đạt ${percent.format(TARGET_RATE)}: nên giữ duyệt tay.`
}

function resultText(result: ApplyResult): string {
  return `Đã gắn nhãn ${count.format(result.applied)} thư.`
    + (result.skipped > 0 ? ` ${count.format(result.skipped)} thư giữ nguyên vì đã có nhóm (bạn hoặc luật đã xếp).` : '')
    + (result.failed.length > 0 ? ` Chưa gắn được ở ${result.failed.length} tài khoản: ${result.failed.map(f => f.reason).join('; ')}` : '')
}

// The two lookups below only feed the toast's Hoàn tác button; if one fails, the action still shows in Nhật ký with its own Hoàn tác.
async function latestActionId(): Promise<number | null> {
  try {
    const rows = await client.actions.list()
    return rows[0]?.id ?? 0
  } catch {
    return null
  }
}

async function reviewActionsSince(before: number | null): Promise<number[]> {
  if (before === null) return []
  try {
    const rows = await client.actions.list()
    return rows.filter(r => r.id > before && r.reason === 'review' && r.canUndo).map(r => r.id)
  } catch {
    return []
  }
}

function Tabs({ tab, total, onTab }: { tab: Tab; total: number | null; onTab: (t: Tab) => void }) {
  const refs = useRef<(HTMLButtonElement | null)[]>([])
  function onKeyDown(e: KeyboardEvent, at: number) {
    const step = { ArrowRight: 1, ArrowLeft: -1 }[e.key]
    if (!step) return
    e.preventDefault()
    const next = (at + step + TABS.length) % TABS.length
    onTab(TABS[next][0])
    refs.current[next]?.focus()
  }
  return (
    <div className="subtabs" role="tablist" aria-label="Phần của màn Duyệt">
      {TABS.map(([value, label], at) => (
        <button key={value} ref={el => { refs.current[at] = el }} type="button" role="tab" id={`tab-${value}`}
          aria-selected={tab === value} aria-controls={tab === value ? `panel-${value}` : undefined} tabIndex={tab === value ? 0 : -1}
          onClick={() => onTab(value)} onKeyDown={e => onKeyDown(e, at)}>
          {label}
          {value === 'inbox' && total !== null && total > 0 && <span className="count num">{count.format(total)}</span>}
        </button>
      ))}
    </div>
  )
}

function AutoPanel({ list, busy, onAuto }: { list: ReviewList; busy: boolean; onAuto: (enabled: boolean) => void }) {
  const { accuracy } = list
  return (
    <section className="card review-auto" aria-labelledby="auto-title">
      <header className="card-head">
        <h2 id="auto-title">Tự gắn nhãn</h2>
        <label className="switch" title={list.reviewAll ? 'Đang tắt' : 'Đang bật'}>
          <input type="checkbox" role="switch" checked={!list.reviewAll} disabled={busy} onChange={() => onAuto(list.reviewAll)} />
          <span className="sr-only">Tự gắn nhãn thư AI chắc chắn</span>
        </label>
      </header>
      <dl className="kv">
        <div>
          <dt>AI đúng</dt>
          <dd className="num">
            {accuracy.reviewed === 0
              ? 'Chưa duyệt thư nào'
              : `${count.format(accuracy.agreed)}/${count.format(accuracy.reviewed)} thư (${percent.format(accuracy.agreed / accuracy.reviewed)})`}
          </dd>
        </div>
      </dl>
      <p className="ai-note">{accuracyHint(accuracy.reviewed, accuracy.agreed)}</p>
      <p className="ai-note">
        {list.reviewAll
          ? 'Đang tắt: mọi kết quả AI chờ bạn duyệt ở đây.'
          : `Đang bật: thư AI chắc từ ${percent.format(list.minConfidence)} được gắn nhãn ở vòng đồng bộ; thư không chắc vào đây.`}
      </p>
    </section>
  )
}

// D14: what waits for review goes once more through a stronger model; mail of accounts with the AI off stays out.
function SecondOpinionCard({ reviewAll, onStarted }: { reviewAll: boolean; onStarted: () => void }) {
  const [info, setInfo] = useState<SecondOpinion | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [flash, setFlash] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const load = useCallback(async () => {
    try {
      setInfo(await client.review.secondOpinion())
    } catch (err) {
      setError(`Chưa đếm được thư (${failureReason(err)}).`)
    }
  }, [])

  useEffect(() => {
    void load()
  }, [load])

  async function start(ready: SecondOpinion) {
    if (!(await ask({
      title: `Chấm lại ${count.format(ready.jobs)} thư bằng ${modelName(ready.model)}?`,
      body: `Tối đa ${count.format(ready.calls)} lần gọi Claude, hôm nay còn ${count.format(ready.callsLeft)} lần. Trong lúc chấm, các thư này tạm rời danh sách. `
        + (reviewAll ? 'Kết quả mới vẫn chờ bạn duyệt ở đây.' : 'Thư được chấm chắc chắn sẽ có nhãn ở vòng đồng bộ kế tiếp, còn lại quay về đây kèm gợi ý mới.'),
      confirm: `Chấm lại ${count.format(ready.jobs)} thư`,
    }))) return
    setBusy(true)
    setError(null)
    setFlash(null)
    try {
      const r = await client.review.startSecondOpinion(ready.model, ACTION_TIMEOUT_MS)
      setFlash(r.jobs === 0 ? 'Không còn thư nào cần chấm lại.' : `Đang chấm lại ${count.format(r.jobs)} thư (${count.format(r.calls)} lần gọi). Tiến độ ở thẻ AI, màn Tổng quan.`)
      onStarted()
    } catch (err) {
      setError(`Chưa bắt đầu được: ${failureReason(err)}`)
    } finally {
      setBusy(false)
      void load()
    }
  }

  const blocked = info !== null && (info.running || info.jobs === 0 || info.calls > info.callsLeft)
  return (
    <section className="card second-opinion" aria-labelledby="second-title">
      <header className="card-head">
        <h2 id="second-title">Ý kiến thứ hai</h2>
      </header>
      <p className="ai-note">
        {info === null ? 'Đang đếm thư...'
          : info.running ? 'Đang chấm lại. Tiến độ ở thẻ AI, màn Tổng quan.'
          : info.jobs === 0 ? 'Không có thư nào chờ duyệt để chấm lại.'
          : `${count.format(info.jobs)} thư chờ duyệt có thể gửi ${modelName(info.model)} xét lại, tối đa ${count.format(info.calls)} lần gọi (hôm nay còn ${count.format(info.callsLeft)} lần). Không tính tài khoản tắt AI.`}
      </p>
      {info !== null && info.gone > 0 && <p className="ai-note">{count.format(info.gone)} thư đã vào Thùng rác hoặc Spam sẽ rời danh sách, không gửi đi.</p>}
      {info !== null && !info.running && info.calls > info.callsLeft && <p className="ai-note">Không đủ lượt gọi hôm nay. Thử lại ngày mai.</p>}
      {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
      <output>{flash && <p className="ai-note">{flash}</p>}</output>
      <div className="form-actions card-foot">
        <button type="button" className="primary" disabled={busy || info === null || blocked} onClick={() => info && void start(info)}>
          {busy ? 'Đang bắt đầu...' : `Chấm lại${info && info.jobs > 0 ? ` ${count.format(info.jobs)} thư` : ''}`}
        </button>
      </div>
    </section>
  )
}

export function Review({ accounts, onTotal }: { accounts: Account[] | null; onTotal: (total: number) => void }) {
  const [tab, setTab] = useState<Tab>('inbox')
  const [list, setList] = useState<ReviewList | null>(null)
  const [categories, setCategories] = useState<string[]>([])
  const [filter, setFilter] = useState('')
  const [accountId, setAccountId] = useState('')
  const [take, setTake] = useState(PAGE)
  const [accountCounts, setAccountCounts] = useState<Map<string, number>>(() => new Map())
  const [loadError, setLoadError] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [toast, setToast] = useState<Toast | null>(null)
  const [busy, setBusy] = useState(false)
  const latestLoad = useRef(0)
  const accountIds = (accounts ?? []).map(a => a.id).join(',')

  const load = useCallback(async () => {
    const attempt = ++latestLoad.current
    const query = new URLSearchParams({ take: String(take) })
    if (filter) query.set('category', filter)
    if (accountId) query.set('accountId', accountId)
    try {
      const body = await client.review.list(query)
      if (attempt !== latestLoad.current) return
      setList(body)
      onTotal(body.total)
      if (filter && !body.facets.some(f => (f.category ?? FAILED) === filter)) setFilter('')
      setLoadError(null)
    } catch (err) {
      if (attempt === latestLoad.current) setLoadError(`Không tải được danh sách duyệt (${failureReason(err)}).`)
    }
  }, [take, filter, accountId, onTotal])

  const loadCounts = useCallback(async () => {
    setAccountCounts(await reviewCounts(accountIds ? accountIds.split(',') : []))
  }, [accountIds])

  useEffect(() => {
    void load()
  }, [load])
  // act() awaits for seconds; it reloads with the filter the person has picked by then, not the one it started under.
  const latestLoadFn = useRef(load)
  useEffect(() => { latestLoadFn.current = load }, [load])

  useEffect(() => {
    void loadCounts()
  }, [loadCounts])

  useEffect(() => {
    client.categories().then(setCategories).catch(err => setError(`Không đọc được danh sách nhóm (${failureReason(err)}).`))
  }, [])

  async function act(run: () => Promise<Toast>) {
    setBusy(true)
    setError(null)
    try {
      setToast(await run())
    } catch (err) {
      setError(`Chưa làm được: ${failureReason(err)}`)
    } finally {
      await latestLoadFn.current()
      void loadCounts()
      setBusy(false)
    }
  }

  const apply = (items: Pick[]) => act(async () => {
    const before = await latestActionId()
    const result = await client.review.apply(items, ACTION_TIMEOUT_MS)
    return { text: resultText(result), undo: result.applied > 0 ? await reviewActionsSince(before) : [], mails: result.applied }
  })

  const skip = (jobIds: number[]) => act(async () => {
    const { skipped } = await client.review.skip(jobIds)
    return { text: `Đã bỏ qua ${count.format(skipped)} thư. Thư giữ nguyên, không gắn nhãn.`, undo: [], mails: 0 }
  })

  async function undo(ids: number[], mails: number) {
    if (!(await ask({
      title: `Gỡ nhãn vừa gắn cho ${count.format(mails)} thư?`,
      body: 'Thư được trả nhãn như trước. Thư không quay lại danh sách chờ duyệt.',
      confirm: 'Hoàn tác',
    }))) return
    await act(async () => {
      let undone = 0
      try {
        for (const id of ids) undone += (await client.actions.undo(id, ACTION_TIMEOUT_MS)).undone
      } catch (err) {
        if (!timedOut(err)) throw err
        return { text: `Hoàn tác lâu quá nên đã dừng sau ${count.format(undone)} thư. Làm nốt ở màn Nhật ký.`, undo: [], mails: 0 }
      }
      return { text: `Đã gỡ nhãn vừa gắn cho ${count.format(undone)} thư.`, undo: [], mails: 0 }
    })
  }

  const setAuto = (enabled: boolean) => act(async () => {
    await client.review.setAuto(enabled)
    return {
      text: enabled
        ? 'Đã bật tự gắn nhãn: thư mới AI chắc chắn sẽ có nhãn ở vòng đồng bộ kế tiếp.'
        : 'Đã tắt tự gắn nhãn: mọi kết quả AI mới chờ bạn duyệt.',
      undo: [],
      mails: 0,
    }
  })

  function chooseFilter(category: string) {
    setFilter(category)
    setTake(PAGE)
  }

  function chooseAccount(id: string) {
    setAccountId(id)
    setTake(PAGE)
  }

  const canMore = list !== null && list.items.length < list.shown && take < MAX_TAKE
  return (
    <>
      <div className="screen-head">
        <h1 tabIndex={-1}>Duyệt</h1>
        <Tabs tab={tab} total={list?.total ?? null} onTab={setTab} />
      </div>
      {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
      {loadError && (
        <p className="notice error" role="alert">
          <Icon name="alert" />
          <span>{loadError} <button type="button" className="text" onClick={() => void load()}>Thử lại</button></span>
        </p>
      )}

      <div role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
        {tab === 'inbox' && list && (
          <Inbox list={list} accounts={accounts} categories={categories} filter={filter} accountId={accountId}
            accountCounts={accountCounts} busy={busy} onFilter={chooseFilter} onAccount={chooseAccount}
            onMore={canMore ? () => setTake(t => Math.min(t + PAGE, MAX_TAKE)) : null} onApply={apply} onSkip={skip} />
        )}
        {tab === 'inbox' && list === null && !loadError && <p className="hint">Đang tải danh sách duyệt...</p>}
        {tab === 'tidy' && (
          <div className="stack panel-wide">
            <Consistency accounts={accounts} categories={categories} onChanged={() => { void load(); void loadCounts() }} />
          </div>
        )}
        {tab === 'auto' && list && (
          <div className="stack panel-narrow">
            <AutoPanel list={list} busy={busy} onAuto={enabled => void setAuto(enabled)} />
            <SecondOpinionCard reviewAll={list.reviewAll} onStarted={() => { void load(); void loadCounts() }} />
          </div>
        )}
      </div>

      <output className="toast-host">
        {toast && (
          <span className="toast">
            <span>{toast.text}</span>
            {toast.undo.length > 0 && (
              <button type="button" className="text" disabled={busy} onClick={() => void undo(toast.undo, toast.mails)}>Hoàn tác</button>
            )}
            <button type="button" className="toast-close" aria-label="Đóng thông báo" onClick={() => setToast(null)}>
              <Icon name="close" />
            </button>
          </span>
        )}
      </output>
    </>
  )
}
