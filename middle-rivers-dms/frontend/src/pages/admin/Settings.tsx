import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { del, get, post, put } from '../../api'
import { ActionDialog, Alert, Button, Field, PageHead, Query, useRun, useToast } from '../../ui'

interface Setting { key: string; group: string; label: string; type: 'text' | 'int' | 'bool' | 'time' | 'image'; hint: string | null; value: string }

export function SettingsPage() {
  const q = useQuery({ queryKey: ['settings'], queryFn: () => get<Setting[]>('/admin/settings') })
  return <><PageHead title="الإعدادات" /><Query q={q}>{s => <Form key={JSON.stringify(s)} list={s} />}</Query><Demo /></>
}

function Form({ list }: { list: Setting[] }) {
  const [v, setV] = useState(() => Object.fromEntries(list.map(s => [s.key, s.value])))
  const { busy, run } = useRun(), qc = useQueryClient(), toast = useToast()
  const changed = list.filter(s => v[s.key] !== s.value)
  const save = (e: React.FormEvent) => { e.preventDefault(); run(async () => { await put('/admin/settings', Object.fromEntries(changed.map(s => [s.key, v[s.key]]))); await qc.invalidateQueries({ queryKey: ['settings'] }) }, 'حُفظت الإعدادات') }
  const image = (key: string, f?: File) => {
    if (!f) return
    if (!['image/png', 'image/jpeg'].includes(f.type) || f.size > 300 * 1024) { toast('اختاروا صورة PNG أو JPG لا تتجاوز 300 كيلوبايت', 'error'); return }
    const r = new FileReader()
    r.onload = () => setV(x => ({ ...x, [key]: String(r.result) }))
    r.readAsDataURL(f)
  }
  const input = (s: Setting) => s.type === 'bool' ? <label key={s.key} className="check"><input type="checkbox" checked={v[s.key] === 'true'} onChange={e => setV({ ...v, [s.key]: String(e.target.checked) })} /><span>{s.label}{s.hint && <small className="muted block">{s.hint}</small>}</span></label>
    : s.type === 'image' ? <div key={s.key} className="field"><span className="field-label">{s.label}</span><div className="row">{v[s.key] && <img className="logo-preview" src={v[s.key]} alt="الشعار الحالي" />}<input type="file" accept="image/png,image/jpeg" aria-label={s.label} onChange={e => image(s.key, e.target.files?.[0])} />{v[s.key] && <Button onClick={() => setV({ ...v, [s.key]: '' })}>إزالة الشعار</Button>}</div><span className="field-hint">{s.hint}</span></div>
      : <Field key={s.key} label={s.label} hint={s.hint}><input type={s.type === 'int' ? 'number' : s.type} value={v[s.key]} onChange={e => setV({ ...v, [s.key]: e.target.value })} /></Field>
  return (
    <form onSubmit={save} className="stack">
      {[...new Set(list.map(s => s.group))].map(g => <section key={g} className="panel"><h2>{g}</h2><div className="form-grid">{list.filter(s => s.group === g).map(input)}</div></section>)}
      <div className="savebar"><Button type="submit" kind="primary" busy={busy} disabled={changed.length === 0}>حفظ الإعدادات</Button>{changed.length > 0 && <><span className="muted">{changed.length} تغيير غير محفوظ</span><Button onClick={() => setV(Object.fromEntries(list.map(s => [s.key, s.value])))}>تراجع</Button></>}</div>
    </form>
  )
}

function Demo() {
  const q = useQuery({ queryKey: ['demo'], queryFn: () => get<{ count: number }>('/admin/demo') }), qc = useQueryClient(), { busy, run } = useRun()
  const [ask, setAsk] = useState(false)
  const count = q.data?.count ?? 0
  return (
    <section className="panel stack">
      <h2>البيانات التجريبية</h2>
      <p>{count > 0 ? `توجد ${count} معاملة تجريبية. احذفوها قبل بدء العمل الفعلي؛ لا تتأثر المعاملات الحقيقية.` : 'معاملات نموذجية للتدريب، تحمل علامة «بيانات تجريبية» ويمكن حذفها كاملة لاحقاً.'}</p>
      <div className="row">{count > 0 ? <Button kind="danger" onClick={() => setAsk(true)}>حذف البيانات التجريبية</Button> : <Button busy={busy} onClick={() => run(async () => { await post('/admin/demo'); qc.invalidateQueries() }, 'أُنشئت البيانات التجريبية')}>إنشاء بيانات تجريبية</Button>}</div>
      {ask && <ActionDialog title="حذف البيانات التجريبية" danger confirmText="حذف" onClose={() => setAsk(false)} onRun={async () => { await del('/admin/demo'); qc.invalidateQueries() }}><Alert kind="warn">تُحذف {count} معاملة تجريبية مع إحالاتها وملفاتها نهائياً.</Alert></ActionDialog>}
    </section>
  )
}
