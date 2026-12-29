import { useEffect, useRef, useState, type FormEvent } from 'react'
import { failureReason, type Account, type Combinator, type Rule, type RuleInput } from '../api'
import { client } from '../client'
import { labelText } from '../preview'
import { ask, Icon } from '../ui'
import { setGuard } from './parts'

type Unsubscribe = 'any' | 'yes' | 'no'
export type Draft = {
  id: number | null; name: string; enabled: boolean; allAccounts: boolean; accountIds: string[]; combinator: Combinator
  fromPattern: string; domainPattern: string; subjectContains: string; subjectRegex: string; listIdPattern: string
  hasUnsubscribe: Unsubscribe; category: string; markRead: boolean; markImportant: boolean; noAi: boolean
}

const UNSUBSCRIBE: Record<Unsubscribe, boolean | null> = { any: null, yes: true, no: false }

export function draftOf(rule: Rule | null): Draft {
  return {
    id: rule?.id ?? null, name: rule?.name ?? '', enabled: rule?.enabled ?? true,
    allAccounts: !rule || rule.accountIds.length === 0, accountIds: rule?.accountIds ?? [], combinator: rule?.combinator ?? 'And',
    fromPattern: rule?.fromPattern ?? '', domainPattern: rule?.domainPattern ?? '', subjectContains: rule?.subjectContains ?? '',
    subjectRegex: rule?.subjectRegex ?? '', listIdPattern: rule?.listIdPattern ?? '',
    hasUnsubscribe: rule?.hasUnsubscribe == null ? 'any' : rule.hasUnsubscribe ? 'yes' : 'no',
    category: rule?.category ?? '', markRead: rule?.markRead ?? false, markImportant: rule?.markImportant ?? false, noAi: rule?.noAi ?? false,
  }
}

function inputOf(draft: Draft): RuleInput {
  const blank = (text: string) => text.trim() || null
  return {
    name: draft.name.trim(), enabled: draft.enabled, accountIds: draft.allAccounts ? [] : draft.accountIds, combinator: draft.combinator,
    fromPattern: blank(draft.fromPattern), domainPattern: blank(draft.domainPattern), subjectContains: blank(draft.subjectContains),
    subjectRegex: blank(draft.subjectRegex), listIdPattern: blank(draft.listIdPattern), hasUnsubscribe: UNSUBSCRIBE[draft.hasUnsubscribe],
    category: draft.category, markRead: draft.markRead, markImportant: draft.markImportant, noAi: draft.noAi,
  }
}

const askToDrop = () => ask({ title: 'Bỏ các thay đổi chưa lưu?', body: 'Luật đang sửa chưa được lưu.', confirm: 'Bỏ thay đổi' })

export function RuleForm({ initial, categories, accounts, onSaved, onCancel }: {
  initial: Draft; categories: string[]; accounts: Account[] | null; onSaved: (rule: Rule) => void; onCancel: () => void
}) {
  const [draft, setDraft] = useState(initial)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const mounted = useRef(true)
  useEffect(() => {
    mounted.current = true
    return () => { mounted.current = false; setGuard(null) }
  }, [])

  function set<K extends keyof Draft>(key: K, value: Draft[K]) {
    setGuard(askToDrop)
    setDraft(d => ({ ...d, [key]: value }))
  }

  async function save(e: FormEvent) {
    e.preventDefault()
    if (!draft.allAccounts && draft.accountIds.length === 0) return setError('Chọn ít nhất một tài khoản, hoặc chọn "Mọi tài khoản".')
    setSaving(true)
    setError(null)
    try {
      const rule = await (draft.id === null ? client.rules.create(inputOf(draft)) : client.rules.update(draft.id, inputOf(draft)))
      if (!mounted.current) return
      setGuard(null)
      onSaved(rule)
    } catch (err) {
      setError(`Chưa lưu được luật: ${failureReason(err)}`)
      setSaving(false)
    }
  }

  return (
    <form className="stack rule-form" onSubmit={e => void save(e)}>
      <h2>{draft.id === null ? 'Luật mới' : 'Sửa luật'}</h2>
      <p className="meta">Áp cho thư mới từ lúc lưu. Thư đã có thì dùng Chạy thử.</p>
      <label className="field"><span>Tên luật</span>
        <input required maxLength={100} autoFocus value={draft.name} onChange={e => set('name', e.target.value)} placeholder="Ví dụ: Quảng cáo Shopee" />
      </label>
      <label className="field"><span>Xếp vào nhóm</span>
        <select required value={draft.category} onChange={e => set('category', e.target.value)}>
          <option value="">Chọn nhóm</option>
          {categories.map(c => <option key={c}>{c}</option>)}
        </select>
      </label>
      {draft.category && (
        <p className="meta">
          Gắn nhãn <span className="label-chip">{labelText(draft.category)}</span>
          {draft.category !== 'Khác' && ` theo danh sách Dịch vụ. Người gửi chưa có trong danh sách, hoặc không xác thực được là dịch vụ đó, vào Hub/${draft.category}/Khác.`}
          {draft.category === 'Rác' && ' Thư thanh toán (hoá đơn, biên nhận, giao dịch) không bao giờ vào Rác: luật bỏ qua thư đó.'}
        </p>
      )}
      <fieldset className="stack tight"><legend>Điều kiện</legend>
        <label className="check"><input type="radio" name="combinator" checked={draft.combinator === 'And'} onChange={() => set('combinator', 'And')} />Khớp mọi điều kiện đã điền</label>
        <label className="check"><input type="radio" name="combinator" checked={draft.combinator === 'Or'} onChange={() => set('combinator', 'Or')} />Khớp một điều kiện bất kỳ</label>
        <label className="field"><span>Domain người gửi</span>
          <input value={draft.domainPattern} maxLength={2000} onChange={e => set('domainPattern', e.target.value)} placeholder="shopee.vn, lazada.vn" />
          <small>Khớp cả subdomain: shopee.vn khớp mail.shopee.vn. Nhiều domain cách nhau bằng dấu phẩy.</small>
        </label>
        <label className="field"><span>Địa chỉ người gửi</span>
          <input value={draft.fromPattern} maxLength={2000} onChange={e => set('fromPattern', e.target.value)} placeholder="*@news.shopee.vn" />
          <small>Dấu * thay cho đoạn chữ bất kỳ.</small>
        </label>
        <label className="field"><span>Tiêu đề có chữ</span>
          <textarea rows={2} value={draft.subjectContains} maxLength={2000} onChange={e => set('subjectContains', e.target.value)} placeholder="khuyến mãi, giảm giá" />
          <small>Không phân biệt hoa thường, có dấu hay không dấu.</small>
        </label>
        <details open={Boolean(initial.subjectRegex || initial.listIdPattern || initial.hasUnsubscribe !== 'any')}>
          <summary>Điều kiện nâng cao</summary>
          <div className="stack tight">
            <label className="field"><span>Tiêu đề khớp biểu thức (regex)</span>
              <input value={draft.subjectRegex} maxLength={200} onChange={e => set('subjectRegex', e.target.value)} placeholder="^\[Đơn hàng #\d+\]" spellCheck={false} />
            </label>
            <label className="field"><span>List-Id</span>
              <input value={draft.listIdPattern} maxLength={2000} onChange={e => set('listIdPattern', e.target.value)} placeholder="news.shopee.vn" />
            </label>
            <label className="field"><span>Nút huỷ đăng ký trong thư</span>
              <select value={draft.hasUnsubscribe} onChange={e => set('hasUnsubscribe', e.target.value as Unsubscribe)}>
                <option value="any">Không xét</option><option value="yes">Có nút huỷ đăng ký</option><option value="no">Không có nút huỷ đăng ký</option>
              </select>
            </label>
          </div>
        </details>
      </fieldset>
      <fieldset className="stack tight"><legend>Làm thêm</legend>
        <label className="check"><input type="checkbox" checked={draft.markRead} onChange={e => set('markRead', e.target.checked)} />Đánh dấu đã đọc</label>
        <label className="check"><input type="checkbox" checked={draft.markImportant} onChange={e => set('markImportant', e.target.checked)} />Đánh dấu quan trọng</label>
        <p className="meta">Hai việc trên chỉ làm với thư qua kiểm tra người gửi (DMARC), để thư giả mạo không bị đánh dấu thay bạn.</p>
        <label className="check"><input type="checkbox" checked={draft.noAi} onChange={e => set('noAi', e.target.checked)} />Không gửi thư khớp luật này cho AI</label>
      </fieldset>
      <fieldset className="stack tight"><legend>Tài khoản</legend>
        <label className="check"><input type="radio" name="scope" checked={draft.allAccounts} onChange={() => set('allAccounts', true)} />Mọi tài khoản</label>
        <label className="check"><input type="radio" name="scope" checked={!draft.allAccounts} onChange={() => set('allAccounts', false)} />Chọn tài khoản</label>
        {!draft.allAccounts && (accounts ?? []).map(a => (
          <label key={a.id} className="check pick" title={a.email}>
            <input type="checkbox" checked={draft.accountIds.includes(a.id)}
              onChange={e => set('accountIds', e.target.checked ? [...draft.accountIds, a.id] : draft.accountIds.filter(x => x !== a.id))} />
            <span className="truncate">{a.email}</span>
          </label>
        ))}
        {!draft.allAccounts && accounts?.length === 0 && <p className="meta">Chưa có tài khoản nào.</p>}
      </fieldset>
      <label className="check"><input type="checkbox" checked={draft.enabled} onChange={e => set('enabled', e.target.checked)} />Bật luật khi lưu</label>
      {error && <p className="notice error" role="alert"><Icon name="alert" /><span>{error}</span></p>}
      <div className="row form-actions">
        <button type="submit" className="primary" disabled={saving}>{saving ? 'Đang lưu...' : 'Lưu luật'}</button>
        <button type="button" onClick={onCancel} disabled={saving}>Huỷ</button>
      </div>
    </form>
  )
}
