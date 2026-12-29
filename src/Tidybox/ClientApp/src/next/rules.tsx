import { useCallback, useEffect, useRef, useState } from 'react'
import { failureReason, type Account, type Rule, type RuleSuggestion } from '../api'
import { client } from '../client'
import { ResumeRulesButton } from '../overview'
import { labelText, PreviewCard } from '../preview'
import { ask, count, Icon } from '../ui'
import { useData } from './data'
import { change, screen } from './motion'
import { AccountFilter, Empty, ErrorNote, Frame, mayLeave, Peek, say, SkeletonRows, Tabs, type ScreenProps } from './parts'
import { draftOf, RuleForm, type Draft } from './ruleForm'
import { Services } from './services'

type Tab = 'order' | 'services'
type Side = { kind: 'info' } | { kind: 'try' } | { kind: 'edit'; draft: Draft }

function conditionText(rule: Rule): string {
  const parts = [
    rule.domainPattern && `domain ${rule.domainPattern}`,
    rule.fromPattern && `người gửi ${rule.fromPattern}`,
    rule.subjectContains && `tiêu đề có ${rule.subjectContains}`,
    rule.subjectRegex && `tiêu đề khớp ${rule.subjectRegex}`,
    rule.listIdPattern && `List-Id ${rule.listIdPattern}`,
    rule.hasUnsubscribe === true && 'có nút huỷ đăng ký',
    rule.hasUnsubscribe === false && 'không có nút huỷ đăng ký',
  ].filter(Boolean)
  return `Khi ${parts.join(rule.combinator === 'And' ? ' và ' : ' hoặc ')}`
}

const emailsOf = (rule: Rule, accounts: Account[] | null) => rule.accountIds.map(id => accounts?.find(a => a.id === id)?.email ?? 'tài khoản đã gỡ')

function scopeText(rule: Rule, accounts: Account[] | null): string {
  if (rule.accountIds.length === 0) return 'Mọi tài khoản'
  return rule.accountIds.length === 1 ? emailsOf(rule, accounts)[0] : `${rule.accountIds.length} tài khoản`
}

async function fetchRules() {
  // Suggestions are a hint: when they fail to load the rules still show.
  const [rules, categories, suggestions] = await Promise.all([client.rules.list(), client.categories(), client.rules.suggestions().catch((): RuleSuggestion[] => [])])
  return { rules, categories, suggestions }
}

function RuleRow({ rule, place, first, last, accounts, selected, onSelect, onToggle, onMove }: {
  rule: Rule; place: number; first: boolean; last: boolean; accounts: Account[] | null; selected: boolean
  onSelect: () => void; onToggle: () => void; onMove: (by: -1 | 1) => void
}) {
  return (
    <li className={`li rule${rule.enabled ? '' : ' off'}${selected ? ' on' : ''}`} data-f={`rule:${rule.id}`}>
      <span className="meta num">{place}</span>
      <button type="button" className="bare op" aria-current={selected ? 'true' : undefined} onClick={onSelect}>
        <span className="row"><b className="truncate">{rule.name}</b>{rule.isTemplate && <span className="tag">Mẫu</span>}{!rule.enabled && <span className="tag">Đang tắt</span>}</span>
        <span className="meta truncate">{conditionText(rule)}</span>
      </button>
      <span className="pair"><span><span className="label-chip">{labelText(rule.category)}</span></span><span className="meta truncate">{scopeText(rule, accounts)}</span></span>
      <span className="row ctl">
        <label className="switch"><input type="checkbox" role="switch" checked={rule.enabled} onChange={onToggle} /><span className="sr-only">Bật luật {rule.name}</span></label>
        <button type="button" className="icon-btn" data-move={`-1:${rule.id}`} disabled={first} onClick={() => onMove(-1)}><Icon name="up" /><span className="sr-only">Đưa luật {rule.name} lên trên</span></button>
        <button type="button" className="icon-btn" data-move={`1:${rule.id}`} disabled={last} onClick={() => onMove(1)}><Icon name="down" /><span className="sr-only">Đưa luật {rule.name} xuống dưới</span></button>
      </span>
    </li>
  )
}

function RuleInfo({ rule, accounts, onTry, onEdit, onDelete }: { rule: Rule; accounts: Account[] | null; onTry: () => void; onEdit: () => void; onDelete: () => void }) {
  const extras = [rule.markRead && 'Đánh dấu đã đọc', rule.markImportant && 'Đánh dấu quan trọng', rule.noAi && 'Không gửi AI'].filter((x): x is string => Boolean(x))
  const emails = emailsOf(rule, accounts)
  const lines = (values: string[], none: string) => (values.length === 0 ? none : values.map(v => <span key={v} className="line" title={v}>{v}</span>))
  return (
    <>
      <h2>{rule.name}</h2>
      <p className="wrap-any">{conditionText(rule)}</p>
      <div><span className="label-chip">{labelText(rule.category)}</span></div>
      <dl className="kv">
        <div><dt>Trạng thái</dt><dd>{rule.enabled ? 'Đang bật' : 'Đang tắt'}</dd></div>
        <div><dt>Tài khoản</dt><dd>{lines(emails, 'Mọi tài khoản')}</dd></div>
        <div><dt>Làm thêm</dt><dd>{lines(extras, 'Không')}</dd></div>
      </dl>
      <div className="row">
        <button type="button" className="primary" onClick={onTry}>Chạy thử</button>
        <button type="button" onClick={onEdit}>Sửa</button>
        <button type="button" className="text end" onClick={onDelete}>Xoá luật</button>
      </div>
    </>
  )
}

export function Rules({ accounts, accountId, onReload }: ScreenProps & { onReload: () => Promise<void> }) {
  const { data, at, error: loadError, load, set } = useData('rules', fetchRules, 'danh sách luật')
  const [tab, setTab] = useState<Tab>('order')
  const [selected, setSelected] = useState<number | null>(null)
  const [side, setSide] = useState<Side>({ kind: 'info' })
  // Bumped on every open, so opening the same rule again starts from the saved rule, not the discarded draft.
  const [opened, setOpened] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [applying, setApplying] = useState(false)
  const saves = useRef<Promise<unknown>>(Promise.resolve())
  const moved = useRef<{ id: number; by: number } | null>(null)

  const rules = data?.rules ?? []
  const shown = rules.filter(r => !accountId || r.accountIds.length === 0 || r.accountIds.includes(accountId))
  const rule = rules.find(r => r.id === selected) ?? (side.kind === 'info' ? shown[0] : undefined) ?? null
  const paused = accounts?.filter(a => a.rulesPaused) ?? []

  // The button just pressed keeps focus on its rule; at either end it is disabled, so its twin takes over.
  useEffect(() => {
    if (!moved.current) return
    const { id, by } = moved.current
    moved.current = null
    const find = (delta: number) => document.querySelector<HTMLButtonElement>(`[data-move="${delta}:${id}"]`)
    const same = find(by)
    ;(same && !same.disabled ? same : find(-by))?.focus()
  }, [data])

  const putRules = (update: (list: Rule[]) => Rule[]) => set(d => ({ ...d, rules: update(d.rules) }))

  // Saves run one after another in the order they were made; a failed one brings back what the server has.
  function save(action: () => Promise<unknown>, failure: string, done?: string) {
    setError(null)
    saves.current = saves.current.then(async () => {
      try {
        await action()
        if (done) say(done)
      } catch (err) {
        setError(`${failure}: ${failureReason(err)}`)
        await load()
      }
    })
  }

  // Steps over the rules the account filter hides, so one press always moves the row on screen.
  function move(target: Rule, by: -1 | 1) {
    const neighbour = shown[shown.indexOf(target) + by]
    if (!neighbour) return
    const ids = rules.map(r => r.id).filter(id => id !== target.id)
    ids.splice(ids.indexOf(neighbour.id) + (by > 0 ? 1 : 0), 0, target.id)
    moved.current = { id: target.id, by }
    change(() => putRules(list => ids.map(id => list.find(r => r.id === id)!)))
    save(() => client.rules.reorder(ids), 'Chưa đổi được thứ tự', `Đã đưa luật "${target.name}" ${by < 0 ? 'lên' : 'xuống'} vị trí ${ids.indexOf(target.id) + 1}.`)
  }

  function toggle(target: Rule) {
    const next = { ...target, enabled: !target.enabled }
    putRules(list => list.map(r => (r.id === target.id ? next : r)))
    save(() => client.rules.update(target.id, next), 'Chưa đổi được trạng thái luật')
  }

  async function show(next: Side, id: number | null) {
    if (applying || !(await mayLeave())) return
    setSelected(id)
    setSide(next)
    setOpened(n => n + 1)
  }
  const edit = (draft: Draft) => show({ kind: 'edit', draft }, draft.id)

  async function remove(target: Rule) {
    if (!(await ask({ title: `Xoá luật "${target.name}"?`, body: 'Thư luật này đã xếp vẫn giữ nhãn.', confirm: 'Xoá luật' }))) return
    save(async () => {
      await client.rules.remove(target.id)
      change(() => { putRules(list => list.filter(r => r.id !== target.id)); setSelected(null) })
      document.querySelector<HTMLElement>('main h1')?.focus()
    }, 'Chưa xoá được luật', `Đã xoá luật "${target.name}".`)
  }

  const saved = useCallback(async (savedRule: Rule, isNew: boolean) => {
    await load(update => change(() => {
      update()
      setSelected(savedRule.id)
      // A new rule opens its dry run at once: it reads only, and shows how much old mail the rule would take.
      setSide({ kind: isNew ? 'try' : 'info' })
    }, { enter: true }))
    say(isNew ? `Đã thêm luật "${savedRule.name}" ở cuối danh sách. Khung bên phải cho biết luật sẽ xếp bao nhiêu thư cũ.` : `Đã lưu luật "${savedRule.name}".`)
  }, [load])

  const enabled = rules.filter(r => r.enabled).length
  const noCategories = !data || data.categories.length === 0
  let panel = <p className="meta">Chọn một luật để xem, chạy thử hoặc sửa.</p>
  if (side.kind === 'edit') panel = (
    <RuleForm key={opened} initial={side.draft} categories={data?.categories ?? []} accounts={accounts}
      onSaved={r => void saved(r, side.draft.id === null)} onCancel={() => void show({ kind: 'info' }, side.draft.id)} />
  )
  else if (rule && side.kind === 'try') panel = (
    <PreviewCard key={rule.id} rule={rule} accounts={accounts} onClose={() => void show({ kind: 'info' }, rule.id)} onApplying={setApplying}
      onApplied={message => { say(message); setSide({ kind: 'info' }) }} />
  )
  else if (rule) panel = (
    <RuleInfo rule={rule} accounts={accounts} onTry={() => void show({ kind: 'try' }, rule.id)} onEdit={() => void edit(draftOf(rule))} onDelete={() => void remove(rule)} />
  )

  const addButton = (primary: boolean) => (
    <button type="button" className={primary ? 'primary' : undefined} disabled={noCategories || applying} onClick={() => void edit(draftOf(null))}><Icon name="plus" />Thêm luật</button>
  )
  return (
    <Frame title="Luật"
      head={<>
        <Tabs label="Phần của màn Luật" value={tab} options={[['order', 'Thứ tự xét'], ['services', 'Dịch vụ']]}
          onChange={next => void mayLeave().then(ok => { if (ok) screen(() => { setTab(next); setSide({ kind: 'info' }) }) })} />
        {tab === 'order' && <>
          <span className="meta truncate">{rules.length > 0 && (enabled === 0 ? 'Mọi luật đang tắt, thư mới chưa được xếp' : `${enabled} luật đang bật, luật trên cùng được xét trước`)}</span>
          <span className="end">{addButton(side.kind !== 'edit')}</span>
        </>}
      </>}
      notes={<>
        {paused.map(a => (
          <div key={a.id} className="note"><Icon name="pause" /><span>Luật đang dừng ở <b>{a.email}</b> vì đã xếp hơn 200 thư trong 1 giờ. Thư mới vẫn được lưu, chưa được xếp.</span>
            <span className="end"><ResumeRulesButton account={a} onDone={onReload} /></span></div>
        ))}
        {tab === 'order' && <ErrorNote text={loadError} at={data && at} onRetry={() => void load()} />}
        <ErrorNote text={error} />
      </>}>
      {tab === 'order' && <AccountFilter accounts={accounts} accountId={accountId}
        countOf={id => (data ? rules.filter(r => !id || r.accountIds.length === 0 || r.accountIds.includes(id)).length : null)} />}
      {tab === 'services' ? <Services /> : !data ? (loadError ? <div /> : <SkeletonRows />) : (
        <div className={side.kind === 'edit' ? 'peekwrap wide' : 'peekwrap'}>
          <div className="scroll">
            {data.suggestions.length > 0 && (
              <section className="list" aria-labelledby="suggest-title">
                <h2 id="suggest-title">Đề xuất từ thư bạn tự xếp</h2>
                {data.suggestions.map(s => (
                  <div key={s.domain} className="li suggest">
                    <span className="truncate"><b>{s.domain}</b> vào nhóm</span><span className="label-chip">{s.category}</span><span className="meta">{count.format(s.count)} thư</span>
                    <button type="button" className="text" disabled={applying} onClick={() => void edit({ ...draftOf(null), name: `Thư từ ${s.domain}`, domainPattern: s.domain, category: s.category })}>
                      Tạo luật<span className="sr-only"> cho {s.domain}</span></button>
                  </div>
                ))}
              </section>
            )}
            {shown.length > 0 ? (
              <ol className="list" aria-label="Luật theo thứ tự xét">
                {shown.map((r, i) => (
                  <RuleRow key={r.id} rule={r} place={rules.indexOf(r) + 1} first={i === 0} last={i === shown.length - 1} accounts={accounts} selected={r.id === rule?.id}
                    onSelect={() => void show({ kind: 'info' }, r.id)} onToggle={() => toggle(r)} onMove={by => move(r, by)} />
                ))}
              </ol>
            ) : (
              <div className="list">
                {rules.length > 0
                  ? <Empty title="Không có luật nào cho tài khoản này">Bấm Mọi tài khoản ở thanh bên để xem đủ.</Empty>
                  : <Empty title="Chưa có luật nào" action={addButton(false)}>Ví dụ: thư từ domain shopee.vn vào nhóm Quảng cáo và đánh dấu đã đọc.</Empty>}
              </div>
            )}
          </div>
          <Peek label="Chi tiết luật" subject={`${side.kind}:${side.kind === 'edit' ? opened : rule?.id}`}>{panel}</Peek>
        </div>
      )}
    </Frame>
  )
}
