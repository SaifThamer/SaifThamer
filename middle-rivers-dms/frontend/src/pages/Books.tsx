import { useQuery } from '@tanstack/react-query'
import { ArrowDownUp, Paperclip, Plus, Search } from 'lucide-react'
import { useEffect, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { get, qs } from '../api'
import { date, relative, txStatus } from '../labels'
import { useCan } from '../session'
import type { BookRow, Page } from '../types'
import { Button, ConfTag, Empty, PageHead, Pager, PriorityTag, Query, RecBadge, Tabs, TxBadge, useStored } from '../ui'
import { IncomingForm, OutgoingForm } from './BookForms'

export function useParams2() {
  const [p, setP] = useSearchParams()
  const set = (o: Record<string, string | undefined>, keepPage = false) => setP(prev => {
    const n = new URLSearchParams(prev)
    if (!keepPage) n.delete('page')
    for (const [k, v] of Object.entries(o)) if (v) n.set(k, v); else n.delete(k)
    return n
  }, { replace: true })
  return [Object.fromEntries(p) as Record<string, string>, set] as const
}

/** حقل بحث يؤجل الطلب حتى يتوقف المستخدم عن الكتابة. */
export function SearchBox({ value, onChange, placeholder }: { value: string; onChange: (v: string) => void; placeholder: string }) {
  const [v, setV] = useState(value)
  useEffect(() => setV(value), [value])
  useEffect(() => { if (v === value) return; const t = setTimeout(() => onChange(v), 300); return () => clearTimeout(t) })
  return <div className="searchbox"><Search size={16} aria-hidden /><input type="search" value={v} onChange={e => setV(e.target.value)} placeholder={placeholder} aria-label={placeholder} /></div>
}

export function BooksTable({ data, sort, onSort, party }: { data: Page<BookRow>; sort: string; onSort: (s: string) => void; party: string }) {
  const nav = useNavigate()
  const [all, setAll] = useStored('dms-columns')
  const [key, asc] = [sort.replace('-', ''), !sort.startsWith('-') && sort !== '']
  const Th = ({ id, children }: { id: string; children: string }) => <th aria-sort={key === id ? (asc ? 'ascending' : 'descending') : undefined}><button onClick={() => onSort(key === id && !asc ? id : '-' + id)}>{children}<ArrowDownUp size={13} aria-hidden className={key === id ? 'on' : ''} /></button></th>
  return (
    <><div className="table-wrap">
      <table className="table rows-link">
        <thead><tr>{all && <th>ت</th>}<Th id="number">رقم المعاملة</Th><th>رقم الكتاب</th><Th id="date">تاريخه</Th><Th id="party">{party}</Th><th className="col-main">الموضوع</th>{all && <><th>القسم المحيل</th><Th id="received">تاريخ الاستلام</Th></>}<th>الحالة</th>{all && <Th id="updated">آخر تحديث</Th>}<th><span className="sr">الإجراءات</span></th></tr></thead>
        <tbody>
          {data.items.map((b, i) => (
            <tr key={b.bookId} className={b.late ? 'is-late' : ''} onClick={() => nav(`/tx/${b.transactionId}`)}>
              {all && <td className="muted">{(data.page - 1) * data.size + i + 1}</td>}
              <td className="nowrap"><bdi>{b.txNumber}</bdi></td><td className="nowrap"><bdi>{b.number}</bdi></td><td className="nowrap">{date(b.bookDate)}</td><td>{b.party}</td>
              <td className="col-main"><span className="subject">{b.subject}</span><span className="sub-tags">{!all && b.mine && <span className="muted">من {b.mine.fromUnit}</span>}<ConfTag value={b.confidentiality} />{b.priority !== 'Normal' && <PriorityTag value={b.priority} />}{b.attachments > 0 && <span className="muted"><Paperclip size={12} aria-hidden /> {b.attachments}</span>}{b.referred.length > 0 && b.isOwner && <span className="muted">لدى: {b.referred.join('، ')}</span>}</span></td>
              {all && <><td>{b.mine?.fromUnit ?? <span className="muted">{b.isOwner ? 'تسجيل قسمنا' : b.owner}</span>}</td>
              <td className="nowrap">{date(b.mine ? b.mine.receivedAt : b.receivedDate)}</td></>}
              <td><TxBadge status={b.status} late={b.late} />{b.mine && <div className="mine">لدينا: <RecBadge status={b.mine.status} /></div>}</td>
              {all && <td className="nowrap muted">{relative(b.updatedAt)}</td>}
              <td><Button onClick={e => { e.stopPropagation(); nav(`/tx/${b.transactionId}`) }}>فتح</Button></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
    <button className="link table-more" onClick={() => setAll(!all)}>{all ? 'عرض الأعمدة الأساسية' : 'عرض كل الأعمدة'}</button></>
  )
}

export function BooksPage({ direction, archive }: { direction?: 'Incoming' | 'Outgoing'; archive?: boolean }) {
  const [p, set] = useParams2()
  const can = useCan()
  const [form, setForm] = useState(false)
  const incoming = direction === 'Incoming'
  const [more, setMore] = useState(!!(p.priority || p.from || p.to))
  const sort = p.sort ?? '-updated'
  const query = { direction, scope: p.scope, q: p.q, status: archive ? 'Archived' : p.status, late: p.late, priority: p.priority, from: p.from, to: p.to, sort: sort.replace('-', ''), asc: !sort.startsWith('-'), page: p.page, size: 25 }
  const q = useQuery({ queryKey: ['books', query], queryFn: () => get<Page<BookRow>>('/books' + qs(query)), placeholderData: x => x })
  const filtered = ['q', 'status', 'late', 'priority', 'from', 'to', 'scope'].some(k => p[k])
  return (
    <>
      <PageHead title={archive ? 'الأرشيف' : incoming ? 'الكتب الواردة' : 'الكتب الصادرة'}>
        {!archive && can(incoming ? 'tx.create' : 'book.outgoing') && <Button kind="primary" icon={<Plus size={17} />} onClick={() => setForm(true)}>{incoming ? 'تسجيل كتاب وارد' : 'إنشاء كتاب صادر'}</Button>}
      </PageHead>
      <div className="filters">
        {!archive && <Tabs value={p.scope ?? ''} onChange={v => set({ scope: v })} items={[{ id: '', label: 'الكل' }, { id: 'own', label: 'سجلها قسمنا' }, { id: 'referred', label: 'محالة إلينا' }]} />}
        <SearchBox value={p.q ?? ''} onChange={v => set({ q: v })} placeholder="رقم، موضوع، جهة، كلمة مفتاحية" />
        {!archive && <select aria-label="الحالة" value={p.late ? 'late' : p.status ?? ''} onChange={e => set(e.target.value === 'late' ? { late: 'true', status: '' } : { status: e.target.value, late: '' })}><option value="">كل الحالات</option><option value="open">المفتوحة فقط</option><option value="late">المتأخرة</option>{Object.entries(txStatus).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select>}
        {more ? <><select aria-label="الأهمية" value={p.priority ?? ''} onChange={e => set({ priority: e.target.value })}><option value="">كل درجات الأهمية</option><option value="Urgent">عاجل</option><option value="High">مهم</option><option value="Normal">اعتيادي</option></select>
        <label className="inline">من<input type="date" value={p.from ?? ''} onChange={e => set({ from: e.target.value })} /></label><label className="inline">إلى<input type="date" value={p.to ?? ''} onChange={e => set({ to: e.target.value })} /></label></> : <Button kind="quiet" onClick={() => setMore(true)}>فلاتر أخرى</Button>}
        {filtered && <Button kind="quiet" onClick={() => set({ q: '', status: '', late: '', priority: '', from: '', to: '', scope: '' })}>مسح الفلاتر</Button>}
      </div>
      <Query q={q}>{d => d.items.length === 0
        ? <Empty title={filtered ? 'لا توجد كتب تطابق الفلاتر' : archive ? 'لا توجد كتب مؤرشفة' : incoming ? 'لا توجد كتب واردة بعد' : 'لا توجد كتب صادرة بعد'}>{!filtered && !archive && (incoming ? 'سجلوا أول كتاب وارد، أو انتظروا إحالة من قسم آخر.' : 'أنشئوا كتاباً صادراً مستقلاً أو جواباً على معاملة واردة.')}</Empty>
        : <><BooksTable data={d} sort={sort} onSort={s => set({ sort: s })} party={direction === 'Outgoing' ? 'الجهة الموجه إليها' : direction ? 'الجهة المرسلة' : 'الجهة'} /><Pager {...d} onPage={n => set({ page: String(n) }, true)} /></>}</Query>
      {form && (incoming ? <IncomingForm onClose={() => setForm(false)} /> : <OutgoingForm onClose={() => setForm(false)} />)}
    </>
  )
}
