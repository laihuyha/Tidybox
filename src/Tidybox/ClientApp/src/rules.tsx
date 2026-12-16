import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { failureReason, type Account, type Combinator, type Rule, type RuleInput, type RuleSuggestion, type Service } from './api'
import { client } from './client'
import { ResumeRulesButton } from './overview'
import { PreviewCard } from './preview'
import { ask, count, Icon } from './ui'

type Unsubscribe = 'any' | 'yes' | 'no'

type Draft = {
  id: number | null
  name: string
  enabled: boolean
  allAccounts: boolean
  accountIds: string[]
  combinator: Combinator
  fromPattern: string
  domainPattern: string
  subjectContains: string
  subjectRegex: string
  listIdPattern: string
  hasUnsubscribe: Unsubscribe
  category: string
  markRead: boolean
  markImportant: boolean
  noAi: boolean
  suggested?: boolean
}

const UNSUBSCRIBE: Record<Unsubscribe, boolean | null> = { any: null, yes: true, no: false }
const JUNK = 'Rác'
const OTHER = 'Khác'
const NO_SLASH = String.raw`[^\/]+`

const fold = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/gi, 'd').toLowerCase()

function draftOf(rule: Rule | null): Draft {
  return {
    id: rule?.id ?? null,
    name: rule?.name ?? '',
    enabled: rule?.enabled ?? true,
    allAccounts: !rule || rule.accountIds.length === 0,
    accountIds: rule?.accountIds ?? [],
    combinator: rule?.combinator ?? 'And',
    fromPattern: rule?.fromPattern ?? '',
    domainPattern: rule?.domainPattern ?? '',
    subjectContains: rule?.subjectContains ?? '',
    subjectRegex: rule?.subjectRegex ?? '',
    listIdPattern: rule?.listIdPattern ?? '',
    hasUnsubscribe: rule?.hasUnsubscribe == null ? 'any' : rule.hasUnsubscribe ? 'yes' : 'no',
    category: rule?.category ?? '',
    markRead: rule?.markRead ?? false,
    markImportant: rule?.markImportant ?? false,
    noAi: rule?.noAi ?? false,
  }
}

function inputOf(draft: Draft): RuleInput {
  const blank = (text: string) => text.trim() || null
  return {
    name: draft.name.trim(),
    enabled: draft.enabled,
    accountIds: draft.allAccounts ? [] : draft.accountIds,
    combinator: draft.combinator,
    fromPattern: blank(draft.fromPattern),
    domainPattern: blank(draft.domainPattern),
    subjectContains: blank(draft.subjectContains),
    subjectRegex: blank(draft.subjectRegex),
    listIdPattern: blank(draft.listIdPattern),
    hasUnsubscribe: UNSUBSCRIBE[draft.hasUnsubscribe],
    category: draft.category,
    markRead: draft.markRead,
    markImportant: draft.markImportant,
    noAi: draft.noAi,
  }
}

function conditionText(rule: Rule): string {
  const parts = [
    rule.domainPattern && `domain ${rule.domainPattern}`,
    rule.fromPattern && `người gửi ${rule.fromPattern}`,
    rule.subjectContains && `tiêu đề có ${rule.subjectContains}`,
    rule.subjectRegex && `tiêu đề khớp ${rule.subjectRegex}`,
    rule.listIdPattern && `List-Id ${rule.listIdPattern}`,
    rule.hasUnsubscribe === true && 'có nút huỷ đăng ký',
    rule.hasUnsubscribe === false && 'không có nút huỷ đăng ký',
  ].filter((part): part is string => Boolean(part))
  return `Khi ${parts.join(rule.combinator === 'And' ? ' và ' : ' hoặc ')}`
}

function labelOf(category: string) {
  return category === OTHER ? `Hub/${OTHER}` : `Hub/${category}/<dịch vụ>`
}

function scopeText(rule: Rule, accounts: Account[] | null): { text: string; detail?: string } {
  if (rule.accountIds.length === 0) return { text: 'Mọi tài khoản' }
  if (accounts === null) return { text: `${rule.accountIds.length} tài khoản` }
  const emails = rule.accountIds.map(id => accounts.find(a => a.id === id)?.email ?? 'tài khoản đã gỡ')
  return emails.length === 1 ? { text: emails[0] } : { text: `${emails.length} tài khoản`, detail: emails.join(', ') }
}

function RuleRow({ rule, index, total, accounts, busy, editing, onToggle, onMove, onPreview, onEdit, onDelete }: {
  rule: Rule; index: number; total: number; accounts: Account[] | null; busy: boolean; editing: boolean
  onToggle: () => void; onMove: (delta: -1 | 1) => void; onPreview: () => void; onEdit: () => void; onDelete: () => void
}) {
  const when = conditionText(rule)
  const scope = scopeText(rule, accounts)
  return (
    <li className={`rule${rule.enabled ? '' : ' off'}${editing ? ' editing' : ''}`}>
      <span className="order num" aria-hidden="true">{index + 1}</span>
      <div className="rule-main">
        <div className="rule-title">
          <span className="rule-name">{rule.name}</span>
          {rule.isTemplate && <span className="tag">Mẫu</span>}
          {!rule.enabled && <span className="tag">Đang tắt</span>}
        </div>
        <p className="rule-when" title={when}>{when}</p>
        <div className="rule-then">
          <span className="label-chip">{labelOf(rule.category)}</span>
          {rule.markRead && <span className="tag">Đánh dấu đã đọc</span>}
          {rule.markImportant && <span className="tag">Đánh dấu quan trọng</span>}
          {rule.noAi && <span className="tag">Không gửi AI</span>}
          <span className="scope" title={scope.detail}>
            {scope.text}{scope.detail && <span className="sr-only">: {scope.detail}</span>}
          </span>
        </div>
      </div>
      <div className="rule-act">
        <label className="switch" title={rule.enabled ? 'Đang bật' : 'Đang tắt'}>
          <input type="checkbox" role="switch" checked={rule.enabled} onChange={onToggle} disabled={busy} />
          <span className="sr-only">Bật luật {rule.name}</span>
        </label>
        <button type="button" className="icon-btn" data-move={`-1:${rule.id}`} onClick={() => onMove(-1)} disabled={busy || index === 0}>
          <Icon name="up" /><span className="sr-only">Đưa luật {rule.name} lên trên</span>
        </button>
        <button type="button" className="icon-btn" data-move={`1:${rule.id}`} onClick={() => onMove(1)} disabled={busy || index === total - 1}>
          <Icon name="down" /><span className="sr-only">Đưa luật {rule.name} xuống dưới</span>
        </button>
        <span className="rule-links">
          <button type="button" className="text" onClick={onPreview} disabled={busy}>Chạy thử<span className="sr-only"> luật {rule.name}</span></button>
          <button type="button" className="text" onClick={onEdit} disabled={busy}>Sửa<span className="sr-only"> luật {rule.name}</span></button>
          <button type="button" className="text remove" onClick={onDelete} disabled={busy}>Xoá<span className="sr-only"> luật {rule.name}</span></button>
        </span>
      </div>
    </li>
  )
}

function RuleEditor({ initial, categories, accounts, onDirty, onSaved, onCancel }: {
  initial: Draft; categories: string[]; accounts: Account[] | null
  onDirty: () => void; onSaved: (rule: Rule, stillOpen: boolean) => void; onCancel: () => void
}) {
  const [draft, setDraft] = useState(initial)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const mounted = useRef(true)
  useEffect(() => {
    mounted.current = true
    return () => { mounted.current = false }
  }, [])
  const hasAdvanced = Boolean(initial.subjectRegex || initial.listIdPattern || initial.hasUnsubscribe !== 'any')

  function set<K extends keyof Draft>(key: K, value: Draft[K]) {
    onDirty()
    setDraft(d => ({ ...d, [key]: value }))
  }

  function toggleAccount(id: string, checked: boolean) {
    onDirty()
    setDraft(d => ({ ...d, accountIds: checked ? [...d.accountIds, id] : d.accountIds.filter(x => x !== id) }))
  }

  async function save(e: FormEvent) {
    e.preventDefault()
    if (!draft.allAccounts && draft.accountIds.length === 0) return setError('Chọn ít nhất một tài khoản, hoặc chọn "Mọi tài khoản".')
    setSaving(true)
    setError(null)
    try {
      const input = inputOf(draft)
      const rule = draft.id === null
        ? await client.rules.create(input)
        : await client.rules.update(draft.id, input)
      onSaved(rule, mounted.current)
    } catch (err) {
      setError(`Chưa lưu được luật: ${failureReason(err)}`)
      setSaving(false)
    }
  }

  return (
    <section className="card editor" aria-labelledby="editor-title">
      <header className="card-head">
        <h2 id="editor-title">{draft.id === null ? 'Luật mới' : 'Sửa luật'}</h2>
        <span className="meta">Áp cho thư mới từ lúc lưu. Thư đã có: dùng Chạy thử</span>
      </header>
      <form className="form" onSubmit={save}>
        <div className="form-grid">
          <label className="field">
            <span>Tên luật</span>
            <input required maxLength={100} autoFocus value={draft.name} onChange={e => set('name', e.target.value)} placeholder="Ví dụ: Quảng cáo Shopee" />
          </label>
          <label className="field">
            <span>Xếp vào nhóm</span>
            <select required value={draft.category} onChange={e => set('category', e.target.value)} disabled={categories.length === 0}>
              <option value="">Chọn nhóm</option>
              {categories.map(c => <option key={c} value={c}>{c}</option>)}
            </select>
          </label>
        </div>
        {draft.category && (
          <p className="hint">
            Gắn nhãn <span className="label-chip">{labelOf(draft.category)}</span>
            {draft.category !== OTHER && ` theo danh sách Dịch vụ. Người gửi chưa có trong danh sách, hoặc không xác thực được là dịch vụ đó, vào Hub/${draft.category}/${OTHER}.`}
            {draft.category === JUNK && ' Thư thanh toán (hoá đơn, biên nhận, giao dịch) không bao giờ vào Rác: luật bỏ qua thư đó.'}
          </p>
        )}

        <fieldset className="group">
          <legend>Điều kiện</legend>
          <div className="choice">
            <label className="check"><input type="radio" name="combinator" checked={draft.combinator === 'And'} onChange={() => set('combinator', 'And')} />Khớp mọi điều kiện đã điền</label>
            <label className="check"><input type="radio" name="combinator" checked={draft.combinator === 'Or'} onChange={() => set('combinator', 'Or')} />Khớp một điều kiện bất kỳ</label>
          </div>
          <label className="field">
            <span>Domain người gửi</span>
            <input value={draft.domainPattern} maxLength={2000} onChange={e => set('domainPattern', e.target.value)} placeholder="shopee.vn, lazada.vn" />
            <small>Khớp cả subdomain: shopee.vn khớp mail.shopee.vn. Nhiều domain cách nhau bằng dấu phẩy.</small>
          </label>
          <label className="field">
            <span>Địa chỉ người gửi</span>
            <input value={draft.fromPattern} maxLength={2000} onChange={e => set('fromPattern', e.target.value)} placeholder="*@news.shopee.vn" />
            <small>Dấu * thay cho đoạn chữ bất kỳ.</small>
          </label>
          <label className="field">
            <span>Tiêu đề có chữ</span>
            <textarea rows={2} value={draft.subjectContains} maxLength={2000} onChange={e => set('subjectContains', e.target.value)} placeholder="khuyến mãi, giảm giá" />
            <small>Không phân biệt hoa thường, có dấu hay không dấu.</small>
          </label>
          <details className="more" open={hasAdvanced}>
            <summary>Điều kiện nâng cao</summary>
            <label className="field">
              <span>Tiêu đề khớp biểu thức (regex)</span>
              <input value={draft.subjectRegex} maxLength={200} onChange={e => set('subjectRegex', e.target.value)} placeholder="^\[Đơn hàng #\d+\]" spellCheck={false} />
            </label>
            <label className="field">
              <span>List-Id</span>
              <input value={draft.listIdPattern} maxLength={2000} onChange={e => set('listIdPattern', e.target.value)} placeholder="news.shopee.vn" />
            </label>
            <label className="field">
              <span>Nút huỷ đăng ký trong thư</span>
              <select value={draft.hasUnsubscribe} onChange={e => set('hasUnsubscribe', e.target.value as Unsubscribe)}>
                <option value="any">Không xét</option>
                <option value="yes">Có nút huỷ đăng ký</option>
                <option value="no">Không có nút huỷ đăng ký</option>
              </select>
            </label>
          </details>
        </fieldset>

        <fieldset className="group">
          <legend>Làm thêm</legend>
          <label className="check"><input type="checkbox" checked={draft.markRead} onChange={e => set('markRead', e.target.checked)} />Đánh dấu đã đọc</label>
          <label className="check"><input type="checkbox" checked={draft.markImportant} onChange={e => set('markImportant', e.target.checked)} />Đánh dấu quan trọng</label>
          <p className="hint">Hai việc trên chỉ làm với thư qua kiểm tra người gửi (DMARC), để thư giả mạo không bị đánh dấu thay bạn.</p>
          <label className="check"><input type="checkbox" checked={draft.noAi} onChange={e => set('noAi', e.target.checked)} />Không gửi thư khớp luật này cho AI (khi có phân loại bằng AI)</label>
        </fieldset>

        <fieldset className="group">
          <legend>Tài khoản</legend>
          <div className="choice">
            <label className="check"><input type="radio" name="scope" checked={draft.allAccounts} onChange={() => set('allAccounts', true)} />Mọi tài khoản</label>
            <label className="check"><input type="radio" name="scope" checked={!draft.allAccounts} onChange={() => set('allAccounts', false)} />Chọn tài khoản</label>
          </div>
          {!draft.allAccounts && (accounts === null
            ? <p className="hint">Đang tải tài khoản...</p>
            : (
              accounts.length === 0 ? <p className="hint">Chưa có tài khoản nào.</p> : <div className="account-picks">
                {accounts.map(a => (
                  <label key={a.id} className="check" title={a.email}>
                    <input type="checkbox" checked={draft.accountIds.includes(a.id)} onChange={e => toggleAccount(a.id, e.target.checked)} />
                    <span className="truncate">{a.email}</span>
                  </label>
                ))}
              </div>
            ))}
        </fieldset>

        <label className="check"><input type="checkbox" checked={draft.enabled} onChange={e => set('enabled', e.target.checked)} />Bật luật khi lưu</label>
        {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
        <div className="form-actions">
          <button type="submit" className="primary" disabled={saving}>{saving ? 'Đang lưu...' : 'Lưu luật'}</button>
          <button type="button" onClick={onCancel} disabled={saving}>Huỷ</button>
        </div>
      </form>
    </section>
  )
}

function ServiceRow({ service, busy, onSave, onDelete }: {
  service: Service; busy: boolean; onSave: (name: string, isBank: boolean) => Promise<boolean>; onDelete: () => void
}) {
  const [editing, setEditing] = useState(false)
  const [name, setName] = useState(service.name)
  const [isBank, setIsBank] = useState(service.isBank)
  const editButton = useRef<HTMLButtonElement>(null)
  const wasEditing = useRef(false)

  useEffect(() => {
    if (!editing && wasEditing.current) editButton.current?.focus()
    wasEditing.current = editing
  }, [editing])

  async function save(e: FormEvent) {
    e.preventDefault()
    if (await onSave(name, isBank)) setEditing(false)
  }

  function cancel() {
    setEditing(false)
    setName(service.name)
    setIsBank(service.isBank)
  }

  if (editing) return (
    <li className="svc">
      <form className="svc-edit" onSubmit={save}>
        <span className="svc-domain">{service.domain}</span>
        <label className="field">
          <span className="sr-only">Tên dịch vụ của {service.domain}</span>
          <input required maxLength={50} pattern={NO_SLASH} title="Không dùng dấu /" autoFocus value={name} onChange={e => setName(e.target.value)} />
        </label>
        <label className="check"><input type="checkbox" checked={isBank} onChange={e => setIsBank(e.target.checked)} />Ngân hàng</label>
        <div className="svc-act">
          <button type="submit" disabled={busy}>Lưu</button>
          <button type="button" onClick={cancel}>Huỷ</button>
        </div>
        <p className="hint">Thư đã gắn nhãn theo tên cũ giữ nhãn cũ; thư mới dùng tên mới.</p>
      </form>
    </li>
  )

  return (
    <li className="svc">
      <div className="svc-main">
        <span className="svc-name">{service.name}</span>
        {service.isBank && <span className="tag">Ngân hàng</span>}
        <span className="svc-domain">{service.domain}</span>
      </div>
      <div className="svc-act">
        <button ref={editButton} type="button" className="text" onClick={() => setEditing(true)} disabled={busy}>Sửa<span className="sr-only"> {service.domain}</span></button>
        <button type="button" className="text remove" onClick={onDelete} disabled={busy}>Xoá<span className="sr-only"> {service.domain}</span></button>
      </div>
    </li>
  )
}

function ServicesCard() {
  const [services, setServices] = useState<Service[] | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [done, setDone] = useState<string | null>(null)
  const [query, setQuery] = useState('')
  const [adding, setAdding] = useState({ domain: '', name: '', isBank: false })
  const [busy, setBusy] = useState(false)

  const load = useCallback(async () => {
    try {
      setServices(await client.services.list())
      setLoadError(null)
    } catch (err) {
      setLoadError(`Không tải được danh sách dịch vụ (${failureReason(err)}).`)
    }
  }, [])
  useEffect(() => { void load() }, [load])

  async function run(action: () => Promise<unknown>, failure: string, success: string): Promise<boolean> {
    setBusy(true)
    setError(null)
    setDone(null)
    try {
      await action()
      setDone(success)
      await load()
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
    const domain = adding.domain.trim().replace(/^@/, '').toLowerCase()
    if (await run(() => client.services.add(adding), 'Chưa thêm được', `Đã thêm ${domain}.`)) {
      setAdding({ domain: '', name: '', isBank: false })
      setQuery('')
    }
  }

  async function remove(service: Service) {
    if (!(await ask({
      title: `Xoá ${service.domain} (${service.name})?`,
      body: 'Thư sau này từ domain này vào nhãn con Khác.',
      confirm: 'Xoá',
    }))) return
    void run(() => client.services.remove(service.domain), 'Chưa xoá được', `Đã xoá ${service.domain}.`)
  }

  const needle = fold(query.trim())
  const shown = services?.filter(s => !needle || fold(s.name).includes(needle) || s.domain.includes(needle)) ?? []
  return (
    <section className="card services" aria-labelledby="services-title">
      <header className="card-head">
        <h2 id="services-title">Dịch vụ</h2>
        {services && <span className="meta">{services.length} domain</span>}
      </header>
      <p className="hint card-hint">Tên dịch vụ là tên nhãn con: thư từ shopee.vn vào Hub/&lt;Nhóm&gt;/Shopee. Ngân hàng vào Hub/&lt;Nhóm&gt;/Ngân hàng/&lt;Tên&gt;.</p>
      <form className="svc-add" onSubmit={add}>
        <label className="field">
          <span>Domain</span>
          <input required maxLength={253} value={adding.domain} onChange={e => setAdding(a => ({ ...a, domain: e.target.value }))} placeholder="shopee.vn" spellCheck={false} />
        </label>
        <label className="field">
          <span>Tên dịch vụ</span>
          <input required maxLength={50} pattern={NO_SLASH} title="Không dùng dấu /" value={adding.name} onChange={e => setAdding(a => ({ ...a, name: e.target.value }))} placeholder="Shopee" />
        </label>
        <label className="check"><input type="checkbox" checked={adding.isBank} onChange={e => setAdding(a => ({ ...a, isBank: e.target.checked }))} />Ngân hàng</label>
        <button type="submit" disabled={busy}><Icon name="plus" />Thêm</button>
      </form>
      <output className="card-status">{done && <span className="hint">{done}</span>}</output>
      {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
      {loadError && (
        <p className="notice error" role="alert">
          <Icon name="alert" />
          <span>{loadError} <button type="button" className="text" onClick={() => void load()}>Thử lại</button></span>
        </p>
      )}
      {services === null && !loadError && <p className="hint card-hint">Đang tải dịch vụ...</p>}
      {services?.length === 0 && <p className="hint card-hint">Chưa có dịch vụ nào. Thư từ mọi domain vào nhãn con Khác.</p>}
      {services && services.length > 0 && (
        <>
          <label className="field search">
            <span className="sr-only">Tìm dịch vụ</span>
            <input type="search" value={query} onChange={e => setQuery(e.target.value)} placeholder="Tìm theo tên hoặc domain" />
          </label>
          <ul className="svc-list">
            {shown.map(s => (
              <ServiceRow key={s.domain} service={s} busy={busy}
                onSave={(name, isBank) => run(() => client.services.update({ domain: s.domain, name, isBank }), 'Chưa lưu được', `Đã lưu ${s.domain}.`)}
                onDelete={() => remove(s)} />
            ))}
            {shown.length === 0 && <li className="svc hint">Không có dịch vụ nào khớp "{query.trim()}".</li>}
          </ul>
        </>
      )}
    </section>
  )
}

function headline(rules: Rule[] | null, failed: boolean, enabled: number, paused: number): [boolean, string] {
  if (rules === null) return [false, failed ? 'Chưa tải được danh sách luật.' : 'Đang tải luật...']
  if (rules.length === 0) return [false, 'Chưa có luật nào. Thư mới chỉ được lưu, chưa được xếp vào nhóm.']
  if (enabled === 0) return [true, 'Mọi luật đang tắt. Thư mới chưa được xếp vào nhóm.']
  if (paused > 0) return [true, `Luật đang dừng ở ${paused} tài khoản. Bật lại ở khung bên dưới.`]
  return [false, `${enabled} luật đang bật. Thư mới đi qua các luật theo thứ tự, luật đầu tiên khớp được áp.`]
}

type FocusMove = { id: number; delta: -1 | 1 }

// Remembers what opened a panel and gives it focus back when the panel closes.
function useReturnFocus(open: boolean) {
  const opener = useRef<HTMLElement | null>(null)
  useEffect(() => {
    if (open || !opener.current) return
    const target = opener.current
    opener.current = null
    if (target.isConnected && !(target as HTMLButtonElement).disabled) target.focus()
  }, [open])
  return opener
}

const focused = () => (document.activeElement instanceof HTMLElement ? document.activeElement : null)

export function Rules({ accounts, onReload }: { accounts: Account[] | null; onReload: () => Promise<void> }) {
  const [rules, setRules] = useState<Rule[] | null>(null)
  const [suggestions, setSuggestions] = useState<RuleSuggestion[]>([])
  const [categories, setCategories] = useState<string[]>([])
  const [loadError, setLoadError] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [flash, setFlash] = useState<string | null>(null)
  const [editing, setEditing] = useState<Draft | null>(null)
  // Bumped on every open, so opening the same rule again starts from the saved rule, not the discarded draft.
  const [editorKey, setEditorKey] = useState(0)
  const [previewing, setPreviewing] = useState<Rule | null>(null)
  const [applying, setApplying] = useState(false)
  const [busy, setBusy] = useState(false)
  const [focusMove, setFocusMove] = useState<FocusMove | null>(null)
  const dirty = useRef(false)
  const openerRef = useReturnFocus(editing !== null)
  const previewOpenerRef = useReturnFocus(previewing !== null)
  const latestLoad = useRef(0)

  const load = useCallback(async () => {
    const attempt = ++latestLoad.current
    try {
      // Suggestions are a hint: when they fail to load the rules still show.
      const [list, groups, suggested] = await Promise.all([
        client.rules.list(), client.categories(),
        client.rules.suggestions().catch(() => []),
      ])
      if (attempt !== latestLoad.current) return
      setRules(list)
      setCategories(groups)
      setSuggestions(suggested)
      setLoadError(null)
    } catch (err) {
      if (attempt === latestLoad.current) setLoadError(`Không tải được danh sách luật (${failureReason(err)}).`)
    }
  }, [])
  useEffect(() => { void load() }, [load])

  useEffect(() => {
    if (!focusMove || busy) return
    const find = (delta: number) => document.querySelector<HTMLButtonElement>(`[data-move="${delta}:${focusMove.id}"]`)
    const same = find(focusMove.delta)
    ;(same && !same.disabled ? same : find(-focusMove.delta))?.focus()
    setFocusMove(null)
  }, [focusMove, busy])

  async function run(action: () => Promise<unknown>, failure: string, done?: string): Promise<boolean> {
    setBusy(true)
    setError(null)
    setFlash(null)
    try {
      await action()
      if (done) setFlash(done)
      return true
    } catch (err) {
      setError(`${failure}: ${failureReason(err)}`)
      return false
    } finally {
      await load()
      setBusy(false)
    }
  }

  async function openEditor(draft: Draft) {
    if (editing && dirty.current && !(await ask({ title: 'Bỏ các thay đổi chưa lưu của luật đang sửa?', confirm: 'Bỏ thay đổi' }))) return
    dirty.current = false
    openerRef.current = focused()
    setEditorKey(k => k + 1)
    setEditing(draft)
  }

  function openPreview(rule: Rule) {
    if (previewing?.id === rule.id) return document.getElementById('preview-title')?.focus()
    previewOpenerRef.current = focused()
    setPreviewing(rule)
  }

  function closePreviewOf(ruleId: number) {
    if (previewing?.id !== ruleId) return
    previewOpenerRef.current = null
    setPreviewing(null)
  }

  async function cancelEditor() {
    if (dirty.current && !(await ask({ title: 'Bỏ các thay đổi chưa lưu?', confirm: 'Bỏ thay đổi' }))) return
    dirty.current = false
    setEditing(null)
  }

  async function move(index: number, delta: -1 | 1) {
    if (!rules) return
    const before = rules
    const rule = rules[index]
    const ids = rules.map(r => r.id)
    ;[ids[index], ids[index + delta]] = [ids[index + delta], ids[index]]
    setRules(ids.map(id => rules.find(r => r.id === id)!))
    const done = `Đã đưa luật "${rule.name}" ${delta < 0 ? 'lên' : 'xuống'} vị trí ${index + delta + 1}.`
    if (!await run(() => client.rules.reorder(ids), 'Chưa đổi được thứ tự', done)) setRules(before)
    setFocusMove({ id: rule.id, delta })
  }

  async function remove(rule: Rule) {
    if (!(await ask({ title: `Xoá luật "${rule.name}"?`, body: 'Thư luật này đã xếp vẫn giữ nhãn.', confirm: 'Xoá luật' }))) return
    if (editing?.id === rule.id) {
      dirty.current = false
      openerRef.current = null
      setEditing(null)
    }
    closePreviewOf(rule.id)
    await run(async () => {
      await client.rules.remove(rule.id)
      setRules(list => list && list.filter(r => r.id !== rule.id))
    }, 'Chưa xoá được luật', `Đã xoá luật "${rule.name}".`)
    document.getElementById('rules-title')?.focus()
  }

  const fromSuggestion = (s: RuleSuggestion) =>
    openEditor({ ...draftOf(null), name: `Thư từ ${s.domain}`, domainPattern: s.domain, category: s.category, suggested: true })

  function saved(rule: Rule, stillOpen: boolean, isNew: boolean, suggested: boolean) {
    void load()
    closePreviewOf(rule.id)
    if (!stillOpen) return
    dirty.current = false
    setEditing(null)
    // Mail already filed by hand stays as it is; the dry run shows what else of that domain the rule would take.
    if (suggested) {
      openPreview(rule)
      setFlash(`Đã thêm luật "${rule.name}". Khung Chạy thử cho biết luật sẽ xếp bao nhiêu thư cũ; bấm Áp dụng nếu đúng.`)
      return
    }
    setFlash(isNew
      ? `Đã thêm luật "${rule.name}" ở cuối danh sách (thứ ${(rules?.length ?? 0) + 1}). Đưa lên nếu cần xét trước các luật khác.`
      : `Đã lưu luật "${rule.name}".`)
  }

  const paused = accounts?.filter(a => a.rulesPaused) ?? []
  const enabled = rules?.filter(r => r.enabled).length ?? 0
  const [warn, message] = headline(rules, loadError !== null, enabled, paused.length)
  return (
    <>
      <div className="screen-head head-row">
        <div>
          <h1 tabIndex={-1}>Luật</h1>
          <p className={warn ? 'head-meta hold-text' : 'meta head-meta'}>{warn && <Icon name="pause" />}{message}</p>
        </div>
        <button type="button" className={editing ? undefined : 'primary'} onClick={() => openEditor(draftOf(null))}
          disabled={editing?.id === null || categories.length === 0}>
          <Icon name="plus" />Thêm luật
        </button>
      </div>
      {paused.length > 0 && (
        <div className="notice hold" role="status">
          <Icon name="pause" />
          <div>
            <p>Luật đang dừng ở {paused.length} tài khoản vì đã xếp hơn 200 thư trong 1 giờ. Thư mới vẫn được lưu, chưa được xếp.</p>
            <ul className="paused-list">
              {paused.map(a => <li key={a.id}><span className="truncate">{a.email}</span><ResumeRulesButton account={a} onDone={onReload} /></li>)}
            </ul>
          </div>
        </div>
      )}
      <output className="flash">{flash && <span className="notice">{flash}</span>}</output>
      <div className="rules-layout">
        <div className="stack">
          {suggestions.length > 0 && (
            <section className="card" aria-labelledby="suggest-title">
              <header className="card-head">
                <h2 id="suggest-title">Đề xuất luật</h2>
                <span className="meta">Từ thư bạn tự xếp, ít nhất 3 thư cùng domain vào một nhóm</span>
              </header>
              <ul className="suggest-list">
                {suggestions.map(s => (
                  <li key={s.domain}>
                    <span className="suggest-what">
                      <span className="truncate">{s.domain}</span>
                      <span aria-hidden="true">→</span><span className="sr-only">vào nhóm</span>
                      <span className="label-chip">{s.category}</span>
                    </span>
                    <span className="meta">{count.format(s.count)} thư bạn đã xếp</span>
                    <button type="button" onClick={() => void fromSuggestion(s)} disabled={busy || applying || editing?.id === null}>
                      Tạo luật<span className="sr-only"> cho {s.domain}</span>
                    </button>
                  </li>
                ))}
              </ul>
            </section>
          )}
          <section className="card rules" aria-labelledby="rules-title">
            <header className="card-head">
              <h2 id="rules-title" tabIndex={-1}>Thứ tự xét</h2>
              {rules && rules.length > 0 && <span className="meta">Luật trên cùng được xét trước</span>}
            </header>
            {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
            {loadError && (
              <p className="notice error" role="alert">
                <Icon name="alert" />
                <span>{loadError} <button type="button" className="text" onClick={() => void load()}>Thử lại</button></span>
              </p>
            )}
            {rules === null && !loadError && <p className="hint card-hint">Đang tải luật...</p>}
            {rules?.length === 0 && (
              <div className="empty">
                <span className="empty-mark"><Icon name="inbox" /></span>
                <div>
                  <p className="empty-title">Chưa có luật nào</p>
                  <p className="hint">Ví dụ: thư từ domain shopee.vn vào nhóm Quảng cáo và đánh dấu đã đọc.</p>
                </div>
                <button type="button" onClick={() => openEditor(draftOf(null))} disabled={categories.length === 0}>Thêm luật</button>
              </div>
            )}
            {rules && rules.length > 0 && (
              <ol className="rule-list">
                {rules.map((rule, i) => (
                  <RuleRow key={rule.id} rule={rule} index={i} total={rules.length} accounts={accounts} busy={busy || applying}
                    editing={editing?.id === rule.id || previewing?.id === rule.id}
                    onToggle={() => void run(() => client.rules.update(rule.id, { ...rule, enabled: !rule.enabled }), 'Chưa đổi được trạng thái luật')}
                    onMove={delta => void move(i, delta)}
                    onPreview={() => openPreview(rule)}
                    onEdit={() => openEditor(draftOf(rule))}
                    onDelete={() => void remove(rule)} />
                ))}
              </ol>
            )}
          </section>
        </div>
        <div className="stack rules-side">
          {editing && (
            <RuleEditor key={editorKey} initial={editing} categories={categories} accounts={accounts}
              onDirty={() => { dirty.current = true }}
              onSaved={(rule, stillOpen) => saved(rule, stillOpen, editing.id === null, editing.suggested === true)}
              onCancel={cancelEditor} />
          )}
          {previewing && (
            <PreviewCard key={previewing.id} rule={previewing} accounts={accounts}
              onClose={() => setPreviewing(null)}
              onApplying={setApplying}
              onApplied={message => {
                setFlash(message)
                setPreviewing(p => (p?.id === previewing.id ? null : p))
              }} />
          )}
          <ServicesCard />
        </div>
      </div>
    </>
  )
}
