import { useCallback, useState } from 'react'
import { failureReason } from '../api'
import { client, type SecondOpinion } from '../client'
import { percent, type ReviewList } from '../inbox'
import { ask, count, Icon } from '../ui'
import { useData } from './data'
import { say } from './parts'

const ACTION_TIMEOUT_MS = 300_000
// D14: auto-label is worth switching on once the AI agrees with you on 90% of at least 100 reviewed mails.
const TARGET_RATE = 0.9
const TARGET_REVIEWED = 100
const modelName = (model: string) => model.charAt(0).toUpperCase() + model.slice(1)

function accuracyHint(reviewed: number, agreed: number): string {
  if (reviewed < TARGET_REVIEWED) return `Duyệt thêm ${count.format(TARGET_REVIEWED - reviewed)} thư để đủ ${TARGET_REVIEWED} thư đo độ đúng. Đạt ${percent.format(TARGET_RATE)} thì nên bật.`
  return agreed / reviewed >= TARGET_RATE ? 'Đã đạt mức để bật tự gắn nhãn.' : `Chưa đạt ${percent.format(TARGET_RATE)}: nên giữ duyệt tay.`
}

export function AutoPanel({ list, busy, onAuto }: { list: ReviewList; busy: boolean; onAuto: (enabled: boolean) => void }) {
  const { reviewed, agreed } = list.accuracy
  const rate = reviewed === 0 ? 0 : agreed / reviewed
  return (
    <section className="card" aria-labelledby="auto-title">
      <header className="card-head">
        <h2 id="auto-title">Tự gắn nhãn thư AI chắc chắn</h2>
        <label className="switch">
          <input type="checkbox" role="switch" checked={!list.reviewAll} disabled={busy} onChange={() => onAuto(list.reviewAll)} />
          <span className="sr-only">Tự gắn nhãn thư AI chắc chắn</span>
        </label>
      </header>
      {reviewed === 0 ? <p>Chưa duyệt thư nào.</p> : (
        <>
          <p><b className="big">{percent.format(rate)}</b> AI đúng, {count.format(agreed)}/{count.format(reviewed)} thư bạn đã duyệt</p>
          <div className="meter" role="img" aria-label={`AI đúng ${percent.format(rate)}, nên bật từ ${percent.format(TARGET_RATE)}`}>
            <i style={{ width: `${rate * 100}%` }} /><u style={{ left: `${TARGET_RATE * 100}%` }} />
          </div>
        </>
      )}
      <p className="meta">{accuracyHint(reviewed, agreed)}</p>
      <p className="meta">
        {list.reviewAll ? 'Đang tắt: mọi kết quả AI chờ bạn duyệt.'
          : `Đang bật: thư AI chắc từ ${percent.format(list.minConfidence)} được gắn nhãn ở vòng đồng bộ; thư không chắc vào hàng duyệt.`}
      </p>
    </section>
  )
}

// D14: what waits for review goes once more through a stronger model; mail of accounts with the AI off stays out.
export function SecondOpinionCard({ reviewAll, onStarted }: { reviewAll: boolean; onStarted: () => void }) {
  const { data: info, error: loadError, load } = useData('second-opinion', client.review.secondOpinion, 'số thư chấm lại')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const start = useCallback(async (ready: SecondOpinion) => {
    if (!(await ask({
      title: `Chấm lại ${count.format(ready.jobs)} thư bằng ${modelName(ready.model)}?`,
      body: `Tối đa ${count.format(ready.calls)} lần gọi Claude, hôm nay còn ${count.format(ready.callsLeft)} lần. Trong lúc chấm, các thư này tạm rời danh sách. `
        + (reviewAll ? 'Kết quả mới vẫn chờ bạn duyệt ở đây.' : 'Thư được chấm chắc chắn sẽ có nhãn ở vòng đồng bộ kế tiếp, còn lại quay về đây kèm gợi ý mới.'),
      confirm: `Chấm lại ${count.format(ready.jobs)} thư`,
    }))) return
    setBusy(true)
    setError(null)
    try {
      const r = await client.review.startSecondOpinion(ready.model, ACTION_TIMEOUT_MS)
      say(r.jobs === 0 ? 'Không còn thư nào cần chấm lại.' : `Đang chấm lại ${count.format(r.jobs)} thư (${count.format(r.calls)} lần gọi). Tiến độ ở thẻ AI, màn Tổng quan.`)
      onStarted()
    } catch (err) {
      setError(`Chưa bắt đầu được: ${failureReason(err)}`)
    }
    setBusy(false)
    void load()
  }, [load, onStarted, reviewAll])

  const tooMany = info !== null && !info.running && info.calls > info.callsLeft
  const problem = error ?? loadError
  return (
    <section className="card" aria-labelledby="second-title">
      <header className="card-head"><h2 id="second-title">Ý kiến thứ hai</h2></header>
      <p>
        {info === null ? 'Đang đếm thư...'
          : info.running ? 'Đang chấm lại. Tiến độ ở thẻ AI, màn Tổng quan.'
          : info.jobs === 0 ? 'Không có thư nào chờ duyệt để chấm lại.'
          : `${count.format(info.jobs)} thư chờ duyệt có thể gửi ${modelName(info.model)} xét lại, tối đa ${count.format(info.calls)} lần gọi. Hôm nay còn ${count.format(info.callsLeft)} lần. Không tính tài khoản tắt AI.`}
      </p>
      {info !== null && info.gone > 0 && <p className="meta">{count.format(info.gone)} thư đã vào Thùng rác hoặc Spam sẽ rời danh sách, không gửi đi.</p>}
      {tooMany && <p className="meta">Không đủ lượt gọi hôm nay. Thử lại ngày mai.</p>}
      {problem && <p className="notice error" role="alert"><Icon name="alert" /><span>{problem}</span></p>}
      <button type="button" disabled={busy || info === null || info.running || info.jobs === 0 || tooMany} onClick={() => info && void start(info)}>
        {busy ? 'Đang bắt đầu...' : `Chấm lại${info && info.jobs > 0 ? ` ${count.format(info.jobs)} thư` : ''}`}
      </button>
    </section>
  )
}
