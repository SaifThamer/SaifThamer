import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Bookmark, X } from 'lucide-react'
import { useEffect, useState } from 'react'
import { del, get, post, qs } from '../api'
import { conf, priority, txStatus } from '../labels'
import { useUnits } from '../session'
import type { BookRow, Page } from '../types'
import { ActionDialog, Button, Empty, Field, PageHead, Pager, Query, useRun } from '../ui'
import { BooksTable, useParams2 } from './Books'

const keys = ['q', 'number', 'txNumber', 'party', 'subject', 'keywords', 'category', 'direction', 'status', 'priority', 'confidentiality', 'fromUnit', 'toUnit', 'attachment', 'from', 'to', 'late'] as const

export function SearchPage() {
  const [p, set] = useParams2(), units = useUnits(), qc = useQueryClient(), { run } = useRun()
  const pick = (o: Record<string, string>) => Object.fromEntries(keys.map(k => [k, o[k] ?? ''])) as Record<(typeof keys)[number], string>
  const [f, setF] = useState(pick(p))
  const url = JSON.stringify(pick(p))
  useEffect(() => setF(JSON.parse(url)), [url])
  const [save, setSave] = useState(false)
  const active = keys.some(k => p[k])
  const sort = p.sort ?? '-updated'
  const query = { ...pick(p), sort: sort.replace('-', ''), asc: !sort.startsWith('-'), page: p.page, size: 25 }
  const q = useQuery({ queryKey: ['books', 'search', query], queryFn: () => get<Page<BookRow>>('/books' + qs(query)), enabled: active, placeholderData: x => x })
  const saved = useQuery({ queryKey: ['searches'], queryFn: () => get<{ id: number; name: string; query: string }[]>('/searches') })
  const on = (k: (typeof keys)[number]) => ({ value: f[k], onChange: (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value }) })
  const opts = (o: Record<string, string>) => <><option value="">الكل</option>{Object.entries(o).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</>
  const unitOpts = <><option value="">الكل</option>{units.map(u => <option key={u.id} value={u.id}>{u.name}</option>)}</>
  return (
    <>
      <PageHead title="البحث المركزي" sub="يشمل المعاملات والكتب وأسماء المرفقات المصرح لكم بالاطلاع عليها" />
      {!!saved.data?.length && <div className="saved">{saved.data.map(s => <span key={s.id} className="chip"><button onClick={() => { const o = Object.fromEntries(new URLSearchParams(s.query)); set(pick(o)) }}><Bookmark size={14} aria-hidden /> {s.name}</button><button aria-label={`حذف البحث ${s.name}`} onClick={() => run(async () => { await del('/searches/' + s.id); saved.refetch() }, 'حُذف البحث المحفوظ')}><X size={14} /></button></span>)}</div>}
      <form className="panel" onSubmit={e => { e.preventDefault(); set(f) }}>
        <Field label="بحث في كل الحقول"><input type="search" autoFocus {...on('q')} placeholder="رقم، موضوع، جهة، كلمة مفتاحية، اسم ملف" /></Field>
        <div className="form-grid four">
          <Field label="رقم الكتاب"><input {...on('number')} /></Field><Field label="رقم المعاملة"><input {...on('txNumber')} /></Field><Field label="الجهة"><input {...on('party')} /></Field><Field label="الموضوع"><input {...on('subject')} /></Field>
          <Field label="القسم المحيل"><select {...on('fromUnit')}>{unitOpts}</select></Field><Field label="القسم المستلم"><select {...on('toUnit')}>{unitOpts}</select></Field><Field label="الحالة"><select {...on('status')}>{opts(txStatus)}</select></Field><Field label="النوع"><select {...on('direction')}>{opts({ Incoming: 'وارد', Outgoing: 'صادر' })}</select></Field>
          <Field label="من تاريخ"><input type="date" {...on('from')} /></Field><Field label="إلى تاريخ"><input type="date" {...on('to')} /></Field><Field label="الأهمية"><select {...on('priority')}>{opts(priority)}</select></Field><Field label="السرية"><select {...on('confidentiality')}>{opts(conf)}</select></Field>
          <Field label="الكلمات المفتاحية"><input {...on('keywords')} /></Field><Field label="التصنيف"><input {...on('category')} /></Field><Field label="نوع المرفق"><select {...on('attachment')}>{opts({ pdf: 'PDF', word: 'Word', excel: 'Excel', image: 'صور', gis: 'ملفات جغرافية' })}</select></Field><label className="check"><input type="checkbox" checked={f.late === 'true'} onChange={e => setF({ ...f, late: e.target.checked ? 'true' : '' })} />المتأخرة فقط</label>
        </div>
        <div className="row"><Button type="submit" kind="primary">بحث</Button><Button onClick={() => set(pick({}))}>مسح</Button>{active && <Button kind="quiet" icon={<Bookmark size={16} />} onClick={() => setSave(true)}>حفظ هذا البحث</Button>}</div>
      </form>
      {active && <Query q={q}>{d => d.items.length === 0 ? <Empty title="لا توجد نتائج">خففوا المعايير أو جربوا جزءاً من الرقم أو الموضوع.</Empty> : <><p className="muted">{d.total} نتيجة</p><BooksTable data={d} sort={sort} party="الجهة" onSort={s => set({ sort: s })} /><Pager {...d} onPage={n => set({ page: String(n) }, true)} /></>}</Query>}
      {save && <ActionDialog title="حفظ البحث" label="اسم البحث" required confirmText="حفظ" onClose={() => setSave(false)} onRun={async name => { await post('/searches', { name, query: qs(pick(p)).slice(1) }); qc.invalidateQueries({ queryKey: ['searches'] }) }} />}
    </>
  )
}
