import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { get, postReliable, put } from '../api'
import { CoordEditor } from '../coords'
import { Uploader } from '../files'
import { conf, confOrder, fromLocalInput, priority, toLocalInput, today } from '../labels'
import { useMe } from '../session'
import type { Conf, Coord, Priority, Tx } from '../types'
import { Alert, Button, Dialog, Field, MoreFields, useToast } from '../ui'

const useLookups = () => useQuery({ queryKey: ['lookups'], queryFn: () => get<{ categories: string[]; parties: string[] }>('/lookups'), staleTime: 60_000 }).data
export const uuid = () => crypto.randomUUID()

export function PrioritySelect({ value, onChange }: { value: Priority; onChange: (v: Priority) => void }) {
  return <select value={value} onChange={e => onChange(e.target.value as Priority)}>{Object.entries(priority).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select>
}
export function ConfSelect({ value, onChange, max }: { value: Conf; onChange: (v: Conf) => void; max?: Conf }) {
  const list = max ? confOrder.slice(0, confOrder.indexOf(max) + 1) : confOrder
  return <select value={value} onChange={e => onChange(e.target.value as Conf)}>{list.map(k => <option key={k} value={k}>{conf[k]}</option>)}</select>
}

/** حالة مشتركة لنماذج الإرسال المضمون: المفتاح ثابت طوال عمر النافذة فلا يتكرر السجل. */
export function useSubmit() {
  const [key] = useState(uuid)
  const [busy, setBusy] = useState(false)
  const [waiting, setWaiting] = useState(false)
  const [error, setError] = useState('')
  const submit = async <T,>(url: string, body: object, done: (r: T) => void) => {
    setBusy(true); setError('')
    try { done(await postReliable<T>(url, { ...body, clientKey: key }, setWaiting)) } catch (e) { setError((e as Error).message) } finally { setBusy(false); setWaiting(false) }
  }
  const status = <>{waiting && <Alert kind="warn">الخادم غير متاح الآن. البيانات محفوظة في هذه النافذة وستُرسل تلقائياً عند عودة الاتصال، فلا تغلقوها.</Alert>}{error && <Alert kind="error">{error}</Alert>}</>
  return { busy, submit, status, setError }
}

export function IncomingForm({ onClose }: { onClose: () => void }) {
  const me = useMe(), nav = useNavigate(), toast = useToast(), look = useLookups()
  const { busy, submit, status } = useSubmit()
  const [f, setF] = useState({ number: '', bookDate: today(), receivedDate: today(), party: '', subject: '', category: '', keywords: '', notes: '', priority: 'Normal' as Priority, confidentiality: 'Normal' as Conf, deadline: '', needsReferral: true })
  const [files, setFiles] = useState<{ ids: string[]; busy: boolean }>({ ids: [], busy: false })
  const [coords, setCoords] = useState<Coord[]>([])
  const on = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value })
  const send = (e: React.FormEvent) => { e.preventDefault(); submit<{ id: number; number: string }>('/books/incoming', { ...f, deadline: fromLocalInput(f.deadline), attachmentIds: files.ids, coordinates: coords }, r => { toast(`سُجل الكتاب بالرقم ${r.number}`); onClose(); nav(`/tx/${r.id}`) }) }
  return (
    <Dialog title="تسجيل كتاب وارد" size="lg" dirty={!!(f.subject || f.number || files.ids.length)} onClose={onClose} footer={<><Button kind="primary" type="submit" form="incoming" busy={busy || files.busy}>{files.busy ? 'بانتظار اكتمال الرفع' : 'تسجيل الكتاب'}</Button>{status}</>}>
      <form id="incoming" onSubmit={send} className="form-grid">
        <Field label="رقم الكتاب" required><input autoFocus required maxLength={60} value={f.number} onChange={on('number')} /></Field>
        <Field label="الجهة المرسلة" required><input required list="parties" maxLength={200} value={f.party} onChange={on('party')} /></Field>
        <Field label="تاريخ الكتاب" required><input type="date" required max={today()} value={f.bookDate} onChange={on('bookDate')} /></Field>
        <Field label="الموعد النهائي للإنجاز"><input type="datetime-local" value={f.deadline} onChange={on('deadline')} /></Field>
        <Field label="موضوع الكتاب" required wide><input required maxLength={500} value={f.subject} onChange={on('subject')} /></Field>
        <div className="wide field"><span className="field-label">الكتاب الأصلي والمرفقات</span><Uploader onChange={(ids, busy) => setFiles({ ids, busy })} /></div>
        <MoreFields hint={`(الأهمية: ${priority[f.priority]}، السرية: ${conf[f.confidentiality]}، الاستلام: ${f.receivedDate === today() ? 'اليوم' : f.receivedDate})`}>
        <Field label="تاريخ الاستلام" required><input type="date" required max={today()} value={f.receivedDate} onChange={on('receivedDate')} /></Field>
        <Field label="التصنيف"><input list="categories" maxLength={100} value={f.category} onChange={on('category')} /></Field>
        <Field label="الكلمات المفتاحية"><input maxLength={500} value={f.keywords} onChange={on('keywords')} /></Field>
        <Field label="درجة الأهمية"><PrioritySelect value={f.priority} onChange={v => setF({ ...f, priority: v })} /></Field>
        <Field label="درجة السرية" hint={`تخويل قسمكم: ${conf[me.unit.clearance]}`}><ConfSelect max={me.unit.clearance} value={f.confidentiality} onChange={v => setF({ ...f, confidentiality: v })} /></Field>
        <label className="check"><input type="checkbox" checked={f.needsReferral} onChange={e => setF({ ...f, needsReferral: e.target.checked })} />يحتاج إلى إحالة لقسم آخر</label>
        <Field label="الملاحظات" wide><textarea rows={3} value={f.notes} onChange={on('notes')} /></Field>
        <details className="wide"><summary>إضافة إحداثيات للموقع{coords.length > 0 && ` (${coords.length})`}</summary><CoordEditor value={coords} onChange={setCoords} /></details>
        </MoreFields>
      </form>
      <datalist id="parties">{look?.parties.map(p => <option key={p} value={p} />)}</datalist><datalist id="categories">{look?.categories.map(p => <option key={p} value={p} />)}</datalist>
    </Dialog>
  )
}

export function OutgoingForm({ onClose, tx }: { onClose: () => void; tx?: Tx }) {
  const me = useMe(), nav = useNavigate(), toast = useToast(), look = useLookups()
  const { busy, submit, status } = useSubmit()
  const [f, setF] = useState({ number: '', bookDate: today(), party: tx?.books[0]?.direction === 'Incoming' ? tx.books[0].party : '', subject: tx ? `جواب: ${tx.subject}` : '', notes: '', category: '', priority: 'Normal' as Priority, confidentiality: 'Normal' as Conf })
  const [link, setLink] = useState<{ id: number; number: string; subject: string } | null>(tx ?? null)
  const [text, setText] = useState('')
  const [files, setFiles] = useState<{ ids: string[]; busy: boolean }>({ ids: [], busy: false })
  const found = useQuery({ queryKey: ['suggest', text], queryFn: () => get<{ id: number; number: string; subject: string }[]>('/transactions/suggest?q=' + encodeURIComponent(text)), enabled: !link && text.trim().length > 1 }).data
  const on = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value })
  const send = (e: React.FormEvent) => { e.preventDefault(); submit<{ id: number; number: string }>('/books/outgoing', { ...f, transactionId: link?.id, attachmentIds: files.ids }, r => { toast(link ? 'أُضيف الكتاب الصادر إلى المعاملة' : `سُجل الكتاب بالرقم ${r.number}`); onClose(); nav(`/tx/${r.id}`) }) }
  return (
    <Dialog title="إنشاء كتاب صادر" size="lg" dirty={!!(f.number || files.ids.length)} onClose={onClose} footer={<><Button kind="primary" type="submit" form="outgoing" busy={busy || files.busy}>{files.busy ? 'بانتظار اكتمال الرفع' : 'حفظ الكتاب الصادر'}</Button>{status}</>}>
      <form id="outgoing" onSubmit={send} className="form-grid">
        <div className="wide field">
          <span className="field-label">جواب على معاملة واردة</span>
          {link ? <div className="linked"><bdi>{link.number}</bdi><span className="grow">{link.subject}</span>{!tx && <Button kind="quiet" onClick={() => setLink(null)}>إلغاء الربط</Button>}</div>
            : <><input type="search" value={text} onChange={e => setText(e.target.value)} placeholder="ابحثوا برقم المعاملة أو موضوعها، أو اتركوه فارغاً لكتاب مستقل" aria-label="بحث عن معاملة لربطها" />{found && <ul className="suggest">{found.length === 0 ? <li className="muted">لا توجد معاملة مفتوحة مطابقة</li> : found.map(t => <li key={t.id}><button type="button" onClick={() => { setLink(t); setText('') }}><bdi>{t.number}</bdi> {t.subject}</button></li>)}</ul>}</>}
        </div>
        <Field label="رقم الكتاب" required><input autoFocus required maxLength={60} value={f.number} onChange={on('number')} /></Field>
        <Field label="تاريخ الكتاب" required><input type="date" required value={f.bookDate} onChange={on('bookDate')} /></Field>
        <Field label="الجهة الموجه إليها" required wide><input required list="parties" maxLength={200} value={f.party} onChange={on('party')} /></Field>
        <Field label="الموضوع" required wide><input required maxLength={500} value={f.subject} onChange={on('subject')} /></Field>
        <div className="wide field"><span className="field-label">المستندات</span><Uploader onChange={(ids, busy) => setFiles({ ids, busy })} /></div>
        <MoreFields hint={link ? undefined : `(الأهمية: ${priority[f.priority]}، السرية: ${conf[f.confidentiality]})`}>
        {!link && <><Field label="درجة الأهمية"><PrioritySelect value={f.priority} onChange={v => setF({ ...f, priority: v })} /></Field><Field label="درجة السرية"><ConfSelect max={me.unit.clearance} value={f.confidentiality} onChange={v => setF({ ...f, confidentiality: v })} /></Field></>}
        <Field label="الملاحظات" wide><textarea rows={3} value={f.notes} onChange={on('notes')} /></Field>
        </MoreFields>
      </form>
      <datalist id="parties">{look?.parties.map(p => <option key={p} value={p} />)}</datalist>
    </Dialog>
  )
}

export function EditTxForm({ tx, onClose }: { tx: Tx; onClose: () => void }) {
  const me = useMe(), toast = useToast(), b = tx.books[0]
  const [f, setF] = useState({ subject: tx.subject, category: tx.category ?? '', keywords: tx.keywords ?? '', notes: tx.notes ?? '', priority: tx.priority, confidentiality: tx.confidentiality, deadline: toLocalInput(tx.deadline), bookNumber: b.number, bookDate: b.bookDate, receivedDate: b.receivedDate ?? '', party: b.party })
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const on = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value })
  const save = async (e: React.FormEvent) => {
    e.preventDefault(); setBusy(true); setError('')
    try {
      // الموعد غير المعدَّل يُرسل بقيمته الأصلية كاملة الدقة كي لا يُسجل كتغيير
      await put(`/transactions/${tx.id}`, { ...f, deadline: f.deadline === toLocalInput(tx.deadline) ? tx.deadline : fromLocalInput(f.deadline), receivedDate: f.receivedDate || null, version: tx.version })
      toast('حُفظت التعديلات'); onClose()
    } catch (x) { setError((x as Error).message) } finally { setBusy(false) }
  }
  return (
    <Dialog title={<>تعديل المعاملة <bdi>{tx.number}</bdi></>} size="lg" onClose={onClose} footer={<><Button kind="primary" type="submit" form="edit" busy={busy}>حفظ التعديلات</Button>{error && <Alert kind="error">{error}</Alert>}</>}>
      <form id="edit" className="form-grid" onSubmit={save}>
        <Field label="رقم الكتاب" required><input required value={f.bookNumber} onChange={on('bookNumber')} /></Field>
        <Field label="الجهة" required><input required value={f.party} onChange={on('party')} /></Field>
        <Field label="تاريخ الكتاب" required><input type="date" required value={f.bookDate} onChange={on('bookDate')} /></Field>
        {b.direction === 'Incoming' && <Field label="تاريخ الاستلام"><input type="date" value={f.receivedDate} onChange={on('receivedDate')} /></Field>}
        <Field label="الموضوع" required wide><input required value={f.subject} onChange={on('subject')} /></Field>
        <Field label="التصنيف"><input value={f.category} onChange={on('category')} /></Field><Field label="الكلمات المفتاحية"><input value={f.keywords} onChange={on('keywords')} /></Field>
        <Field label="درجة الأهمية"><PrioritySelect value={f.priority} onChange={v => setF({ ...f, priority: v })} /></Field><Field label="درجة السرية"><ConfSelect max={me.unit.clearance} value={f.confidentiality} onChange={v => setF({ ...f, confidentiality: v })} /></Field>
        <Field label="الموعد النهائي"><input type="datetime-local" value={f.deadline} onChange={on('deadline')} /></Field>
        <Field label="الملاحظات" wide><textarea rows={3} value={f.notes} onChange={on('notes')} /></Field>
      </form>
    </Dialog>
  )
}
