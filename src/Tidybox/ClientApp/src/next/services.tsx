import { useEffect, useRef, useState, type FormEvent } from 'react'
import { failureReason, type Service } from '../api'
import { client } from '../client'
import { ask, Icon } from '../ui'
import { useData } from './data'
import { change } from './motion'
import { ErrorNote, say } from './parts'

const NO_SLASH = String.raw`[^\/]+`
const EMPTY = { domain: '', name: '', isBank: false }
const fold = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/gi, 'd').toLowerCase()

function Row({ service, busy, onSave, onDelete }: {
  service: Service; busy: boolean; onSave: (name: string, isBank: boolean) => Promise<boolean>; onDelete: () => void
}) {
  const [draft, setDraft] = useState<{ name: string; isBank: boolean } | null>(null)
  const editButton = useRef<HTMLButtonElement>(null)
  const wasEditing = useRef(false)
  const editing = draft !== null
  useEffect(() => {
    if (!editing && wasEditing.current) editButton.current?.focus()
    wasEditing.current = editing
  }, [editing])

  async function save(e: FormEvent) {
    e.preventDefault()
    if (draft && await onSave(draft.name, draft.isBank)) setDraft(null)
  }
  if (draft) return (
    <tr>
      <td colSpan={4}>
        <form className="svc-edit" onSubmit={e => void save(e)}>
          <span className="truncate">{service.domain}</span>
          <input required maxLength={50} pattern={NO_SLASH} title="Không dùng dấu /" autoFocus value={draft.name} aria-label={`Tên dịch vụ của ${service.domain}`}
            onChange={e => setDraft({ ...draft, name: e.target.value })} />
          <label className="check"><input type="checkbox" checked={draft.isBank} onChange={e => setDraft({ ...draft, isBank: e.target.checked })} />Ngân hàng</label>
          <button type="submit" disabled={busy}>Lưu</button>
          <button type="button" onClick={() => setDraft(null)}>Huỷ</button>
          <p className="meta">Thư đã gắn nhãn theo tên cũ giữ nhãn cũ; thư mới dùng tên mới.</p>
        </form>
      </td>
    </tr>
  )
  return (
    <tr data-f={`svc:${service.domain}`}>
      <td><b>{service.name}</b></td><td>{service.domain}</td><td>{service.isBank && <span className="tag">Ngân hàng</span>}</td>
      <td className="num"><span className="row links">
        <button ref={editButton} type="button" className="text" disabled={busy} onClick={() => setDraft({ name: service.name, isBank: service.isBank })}>Sửa<span className="sr-only"> {service.domain}</span></button>
        <button type="button" className="text" disabled={busy} onClick={onDelete}>Xoá<span className="sr-only"> {service.domain}</span></button>
      </span></td>
    </tr>
  )
}

export function Services() {
  const { data: services, error: loadError, load } = useData('services', client.services.list, 'danh sách dịch vụ')
  const [error, setError] = useState<string | null>(null)
  const [query, setQuery] = useState('')
  const [adding, setAdding] = useState(EMPTY)
  const [busy, setBusy] = useState(false)

  async function run(action: () => Promise<unknown>, failure: string, success: string): Promise<boolean> {
    setBusy(true)
    setError(null)
    try {
      await action()
      say(success)
      await load(update => change(update, { enter: true }))
      return true
    } catch (err) {
      setError(`${failure}: ${failureReason(err)}`)
      return false
    } finally {
      setBusy(false)
    }
  }

  async function add(e: FormEvent) {
    e.preventDefault()
    if (!(await run(() => client.services.add(adding), 'Chưa thêm được', `Đã thêm ${adding.domain.trim().replace(/^@/, '').toLowerCase()}.`))) return
    setAdding(EMPTY)
    setQuery('')
  }

  async function remove(service: Service) {
    if (await ask({ title: `Xoá ${service.domain} (${service.name})?`, body: 'Thư sau này từ domain này vào nhãn con Khác.', confirm: 'Xoá' }))
      void run(() => client.services.remove(service.domain), 'Chưa xoá được', `Đã xoá ${service.domain}.`)
  }

  const needle = fold(query.trim())
  const shown = services?.filter(s => fold(s.name).includes(needle) || s.domain.includes(needle)) ?? []
  return (
    <div className="scroll">
      <form className="card svc-add" onSubmit={e => void add(e)}>
        <label className="field"><span>Domain</span>
          <input required maxLength={253} value={adding.domain} onChange={e => setAdding({ ...adding, domain: e.target.value })} placeholder="shopee.vn" spellCheck={false} /></label>
        <label className="field"><span>Tên dịch vụ</span>
          <input required maxLength={50} pattern={NO_SLASH} title="Không dùng dấu /" value={adding.name} onChange={e => setAdding({ ...adding, name: e.target.value })} placeholder="Shopee" /></label>
        <label className="check"><input type="checkbox" checked={adding.isBank} onChange={e => setAdding({ ...adding, isBank: e.target.checked })} />Ngân hàng</label>
        <button type="submit" className="primary" disabled={busy}>Thêm dịch vụ</button>
        <p className="meta">Tên dịch vụ là tên nhãn con: thư từ shopee.vn vào Hub/&lt;Nhóm&gt;/Shopee. Ngân hàng vào Hub/&lt;Nhóm&gt;/Ngân hàng/&lt;Tên&gt;.</p>
        {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
      </form>
      <ErrorNote text={loadError} onRetry={() => void load()} />
      <section className="card" aria-label="Danh sách dịch vụ">
        <header className="card-head">
          <h2>{services ? `${services.length} domain` : loadError ? 'Chưa tải được' : 'Đang tải dịch vụ...'}</h2>
          <input type="search" value={query} onChange={e => setQuery(e.target.value)} placeholder="Tìm theo tên hoặc domain" aria-label="Tìm dịch vụ" />
        </header>
        {services?.length === 0 && <p className="meta">Chưa có dịch vụ nào. Thư từ mọi domain vào nhãn con Khác.</p>}
        {services && services.length > 0 && shown.length === 0 && <p className="meta">Không có dịch vụ nào khớp "{query.trim()}".</p>}
        {shown.length > 0 && (
          <table>
            <thead><tr><th scope="col">Dịch vụ</th><th scope="col">Domain</th><th scope="col"><span className="sr-only">Loại</span></th><th scope="col"><span className="sr-only">Thao tác</span></th></tr></thead>
            <tbody>
              {shown.map(s => <Row key={s.domain} service={s} busy={busy} onDelete={() => void remove(s)}
                onSave={(name, isBank) => run(() => client.services.update({ domain: s.domain, name, isBank }), 'Chưa lưu được', `Đã lưu ${s.domain}.`)} />)}
            </tbody>
          </table>
        )}
      </section>
    </div>
  )
}
