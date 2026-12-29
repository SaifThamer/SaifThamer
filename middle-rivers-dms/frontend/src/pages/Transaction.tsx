import { useQuery } from '@tanstack/react-query'
import { Archive, BookUp, Check, CheckCheck, FilePlus2, History, MessageSquare, Pencil, RotateCcw, Send, Lock } from 'lucide-react'
import { useMemo, useState, type ReactNode } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { get, post } from '../api'
import { CoordEditor, CoordList, CoordMap } from '../coords'
import { canPreview, FileRow, FileViewer, Uploader } from '../files'
import { conf, date, dateTime, fromLocalInput, ltr, mode, relative, toLocalInput } from '../labels'
import { useCan, useMe } from '../session'
import type { Attachment, Coord, RecAction, Recipient, Tx } from '../types'
import { ActionDialog, Alert, Button, ConfTag, Dialog, Empty, Field, MoreMenu, PriorityTag, Query, RecBadge, TxBadge, useRun, useToast } from '../ui'
import { EditTxForm, OutgoingForm } from './BookForms'
import { ReferralForm } from './ReferralForm'

const resolved = ['Completed', 'Cancelled']
const responseKind = { Answer: 'إجابة', Rejection: 'سبب الرفض', InfoRequest: 'طلب معلومات', InfoReply: 'رد على طلب المعلومات', Return: 'سبب الإعادة', Cancellation: 'سبب الإلغاء', Reissue: 'سبب إعادة التوجيه' }

const actions: Record<RecAction, { label: string; title: string; field?: string; danger?: boolean; ok: string }> = {
  Receive: { label: 'تأكيد الاستلام', title: 'تأكيد الاستلام الرسمي', ok: 'سُجل الاستلام الرسمي' },
  Reject: { label: 'رفض الإحالة', title: 'رفض الإحالة', field: 'سبب الرفض', danger: true, ok: 'رُفضت الإحالة وأُبلغ القسم المحيل' },
  RequestInfo: { label: 'طلب معلومات', title: 'طلب معلومات إضافية', field: 'المعلومات المطلوبة', ok: 'أُرسل طلب المعلومات' },
  ProvideInfo: { label: 'تزويد المعلومات', title: 'الرد على طلب المعلومات', field: 'الرد', ok: 'أُرسلت المعلومات' },
  Start: { label: 'بدء العمل', title: 'بدء العمل', ok: 'سُجل بدء العمل' },
  Complete: { label: 'إنجاز وإرسال الرد', title: 'إنجاز المهمة وإرسال الرد', field: 'نص الرد', ok: 'أُرسل الرد إلى القسم المحيل' },
  Return: { label: 'إعادة للقسم المحيل', title: 'إعادة المعاملة إلى القسم المحيل', field: 'سبب الإعادة', danger: true, ok: 'أُعيدت المعاملة' },
  Cancel: { label: 'إلغاء الإحالة', title: 'إلغاء الإحالة', field: 'سبب الإلغاء', danger: true, ok: 'أُلغيت الإحالة' },
  Reissue: { label: 'إعادة التوجيه', title: 'إعادة التوجيه إلى الجهة نفسها', field: 'المطلوب استكماله', ok: 'أُعيد توجيه المعاملة' },
}
const recipientActions: Partial<Record<Recipient['status'], RecAction[]>> = {
  Sent: ['Receive', 'RequestInfo', 'Reject'], Received: ['Start', 'Complete', 'RequestInfo', 'Return'], InProgress: ['Complete', 'RequestInfo', 'Return'], InfoRequested: ['Return'],
}
/** ما يظهر زراً مباشراً لدى القسم المستلم؛ والباقي في «إجراء آخر». */
const main: RecAction[] = ['Receive', 'Start', 'Complete']
const senderActions = (r: Recipient): RecAction[] => [...(r.status === 'InfoRequested' ? ['ProvideInfo' as const] : []), ...(['Returned', 'Rejected', 'Completed'].includes(r.status) ? ['Reissue' as const] : []), ...(!resolved.includes(r.status) ? ['Cancel' as const] : [])]

/** مراحل التسليم الخمس متمايزة: وصول الملف إلى الجهاز ليس استلاماً رسمياً. */
export function Delivery({ r }: { r: Pick<Recipient, 'createdAt' | 'sentAt' | 'deliveredAt' | 'openedAt' | 'receivedAt' | 'status'> }) {
  if (!r.sentAt) return <p className="muted">تُرسل تلقائياً عند إنجاز الخطوة السابقة.</p>
  const steps = [['أُرسلت', r.sentAt], ['وصلت الخادم', r.sentAt], ['وصلت جهاز المستلم', r.deliveredAt], ['فُتحت', r.openedAt], ['استُلمت رسمياً', r.receivedAt]] as const
  return (
    <ol className="delivery" aria-label="مراحل التسليم">
      {steps.map(([t, at], i) => <li key={t} className={at ? 'done' : ''}><i>{at && (i === 4 ? <CheckCheck size={12} /> : <Check size={12} />)}</i><span>{t}</span><small>{at ? dateTime(at).slice(5) : '—'}</small></li>)}
    </ol>
  )
}

function RespondDialog({ r, action, onClose }: { r: Recipient; action: RecAction; onClose: () => void }) {
  const a = actions[action], toast = useToast()
  const [text, setText] = useState('')
  const [deadline, setDeadline] = useState('')
  const [files, setFiles] = useState<{ ids: string[]; busy: boolean }>({ ids: [], busy: false })
  const [coords, setCoords] = useState<Coord[]>([])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const send = async () => {
    if (!text.trim()) { setError(`الحقل «${a.field}» مطلوب`); return }
    setBusy(true); setError('')
    try { await post(`/recipients/${r.id}/action`, { action, text, attachmentIds: files.ids, coordinates: coords, deadline: action === 'Reissue' ? fromLocalInput(deadline) : null }); toast(a.ok); onClose() } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }
  return (
    <Dialog title={a.title} dirty={!!text || files.ids.length > 0} onClose={onClose} footer={<><Button kind={a.danger ? 'danger' : 'primary'} busy={busy || files.busy} onClick={send}>{files.busy ? 'بانتظار اكتمال الرفع' : a.label}</Button>{error && <Alert kind="error">{error}</Alert>}</>}>
      <div className="stack">
        <p className="quote"><strong>المطلوب:</strong> {r.requirement}</p>
        <Field label={a.field!} required><textarea autoFocus rows={5} value={text} onChange={e => setText(e.target.value)} /></Field>
        {action === 'Reissue' && <Field label="الموعد النهائي الجديد" hint="اتركوه فارغاً للإبقاء على الموعد السابق"><input type="datetime-local" value={deadline} onChange={e => setDeadline(e.target.value)} /></Field>}
        <Uploader compact onChange={(ids, b) => setFiles({ ids, busy: b })} />
        <details><summary>إضافة إحداثيات{coords.length > 0 && ` (${coords.length})`}</summary><CoordEditor value={coords} onChange={setCoords} /></details>
      </div>
    </Dialog>
  )
}

function ExtendDialog({ r, onClose }: { r: Recipient; onClose: () => void }) {
  const [deadline, setDeadline] = useState(toLocalInput(r.deadline))
  return (
    <ActionDialog title={`تمديد موعد ${r.unit}`} label="سبب التمديد" required confirmText="حفظ الموعد الجديد" onClose={onClose}
      onRun={reason => { if (!deadline) throw new Error('حددوا الموعد الجديد'); return post(`/recipients/${r.id}/extend`, { deadline: fromLocalInput(deadline), reason }) }}>
      <Field label="الموعد الجديد" required><input type="datetime-local" value={deadline} onChange={e => setDeadline(e.target.value)} /></Field>
    </ActionDialog>
  )
}

export function TxPage() {
  const { id } = useParams()
  const q = useQuery({ queryKey: ['tx', Number(id)], queryFn: () => get<Tx>('/transactions/' + id) })
  return <Query q={q}>{t => <View key={t.id} t={t} />}</Query>
}

function View({ t }: { t: Tx }) {
  const me = useMe(), can = useCan(), nav = useNavigate()
  const { busy, run } = useRun()
  const [open, setOpen] = useState<'refer' | 'edit' | 'outgoing' | 'close' | 'reopen' | 'archive' | 'note' | null>(null)
  const [sub, setSub] = useState<Recipient | null>(null)
  const [act, setAct] = useState<{ r: Recipient; action: RecAction } | null>(null)
  const [extend, setExtend] = useState<Recipient | null>(null)
  const [preview, setPreview] = useState<Attachment | null>(null)
  const [allHistory, setAllHistory] = useState(false)
  const closed = t.status === 'Completed' || t.status === 'Archived'
  const mine = t.recipients.filter(r => r.unitId === me.unit.id && r.status in recipientActions)
  const replaced = useMemo(() => new Set(t.attachments.map(a => a.previousVersionId)), [t.attachments])
  const original = preview ?? t.attachments.find(a => a.bookId && canPreview(a.extension)) ?? null
  const byUnit = useMemo(() => Object.entries(Object.groupBy(t.attachments, a => a.unit)) as [string, Attachment[]][], [t.attachments])

  const perform = (r: Recipient, action: RecAction) => (action === 'Receive' || action === 'Start' ? run(() => post(`/recipients/${r.id}/action`, { action }), actions[action].ok) : setAct({ r, action }))
  const buttons = (r: Recipient, list: RecAction[]) => list.map((a, i) => <Button key={a} busy={busy && (a === 'Receive' || a === 'Start')} kind={i === 0 && !actions[a].danger ? 'primary' : actions[a].danger ? 'quiet' : 'plain'} className={actions[a].danger ? 'text-danger' : ''} onClick={() => perform(r, a)}>{actions[a].label}</Button>)

  const tree = (parent: number | null, depth = 0): ReactNode => t.referrals.filter(r => r.parentRecipientId === parent).map(ref => (
    <article key={ref.id} className="referral" style={{ marginInlineStart: depth * 22 }}>
      <header><strong>{ref.fromUnit}</strong><span className="muted">{depth > 0 && 'إحالة فرعية · '}{mode[ref.mode]} · {dateTime(ref.createdAt)}</span></header>
      {ref.note && <p>{ref.note}</p>}
      {t.recipients.filter(r => r.referralId === ref.id).map(r => {
        const late = !r.finishedAt && !!r.deadline && new Date(r.deadline) < new Date()
        const canSend = ref.fromUnitId === me.unit.id && can('tx.refer') && !closed
        return (
          <section key={r.id} className={`recipient ${late ? 'is-late' : ''}`}>
            <div className="recipient-head">
              {ref.mode === 'Sequential' && <b className="step">{r.step}</b>}
              <div className="grow"><strong>{r.unit}</strong> <RecBadge status={r.status} late={late} />{!r.mandatory && <span className="muted"> اختيارية</span>}{r.attempt > 1 && <span className="muted"> المحاولة {r.attempt}</span>}</div>
              <span className={late ? 'text-late' : 'muted'}>{r.deadline ? `الموعد ${dateTime(r.deadline)}` : 'بلا موعد'} {r.priority !== 'Normal' && <PriorityTag value={r.priority} />}</span>
            </div>
            <p>{r.requirement}</p>
            <Delivery r={r} />
            {r.responses.map(x => <div key={x.id} className={`response k-${x.kind}`}><header><strong>{x.unit}</strong><span className="muted">{responseKind[x.kind]} · {dateTime(x.createdAt)}</span></header><p>{x.body}</p>{t.attachments.filter(a => a.responseId === x.id).map(a => <FileRow key={a.id} file={a} onPreview={() => setPreview(a)} />)}</div>)}
            {canSend && senderActions(r).length > 0 && <div className="row">{buttons(r, senderActions(r))}{!r.finishedAt && r.sentAt && <Button kind="quiet" onClick={() => setExtend(r)}>تمديد الموعد</Button>}</div>}
            {tree(r.id, depth + 1)}
          </section>
        )
      })}
    </article>
  ))

  return (
    <div className="tx">
      <header className="tx-head">
        <div className="tx-title"><p><bdi className="mono">{t.number}</bdi><TxBadge status={t.status} late={t.late} /><ConfTag value={t.confidentiality} always />{t.priority !== 'Normal' && <PriorityTag value={t.priority} />}{t.isDemo && <span className="tag">بيانات تجريبية</span>}</p><h1>{t.subject}</h1></div>
        <div className="page-actions">
          {t.can.refer && <Button kind={mine.length ? 'plain' : 'primary'} icon={<Send size={16} />} onClick={() => setOpen('refer')}>إحالة</Button>}
          {t.can.outgoing && <Button icon={<BookUp size={16} />} onClick={() => setOpen('outgoing')}>كتاب صادر</Button>}
          {t.can.close && <Button icon={<Lock size={16} />} onClick={() => setOpen('close')}>إغلاق</Button>}
          {t.can.archive && <Button icon={<Archive size={16} />} onClick={() => setOpen('archive')}>أرشفة</Button>}
          {(can('chat.use') || t.can.attach || t.can.edit || t.can.reopen) && <MoreMenu label="المزيد">
            {t.can.attach && <Button kind="quiet" icon={<FilePlus2 size={16} />} onClick={() => setOpen('note')}>ملاحظة أو ملف</Button>}
            {can('chat.use') && <Button kind="quiet" icon={<MessageSquare size={16} />} onClick={() => run(async () => nav('/chat/' + (await post(`/transactions/${t.id}/conversation`)).id))}>المحادثة</Button>}
            {t.can.edit && <Button kind="quiet" icon={<Pencil size={16} />} onClick={() => setOpen('edit')}>تعديل</Button>}
            {t.can.reopen && <Button kind="quiet" icon={<RotateCcw size={16} />} onClick={() => setOpen('reopen')}>إعادة فتح</Button>}
          </MoreMenu>}
        </div>
      </header>

      {!closed && mine.map(r => (
        <section key={r.id} className="my-task" aria-label="المطلوب من قسمكم">
          <div className="grow"><h2>المطلوب من {me.unit.name}</h2><p>{r.requirement}</p><small className={r.deadline && new Date(r.deadline) < new Date() ? 'text-late' : 'muted'}>من {t.referrals.find(x => x.id === r.referralId)?.fromUnit} · {r.deadline ? `الموعد ${dateTime(r.deadline)} (${relative(r.deadline)})` : 'بلا موعد نهائي'}</small></div>
          <div className="row"><RecBadge status={r.status} />{can('tx.refer') && <>{buttons(r, recipientActions[r.status]!.filter(a => main.includes(a)))}<MoreMenu label="إجراء آخر">
            {['Received', 'InProgress'].includes(r.status) && <Button kind="quiet" onClick={() => setSub(r)}>إحالة فرعية</Button>}
            {recipientActions[r.status]!.filter(a => !main.includes(a)).map(a => <Button key={a} kind="quiet" className={actions[a].danger ? 'text-danger' : ''} onClick={() => perform(r, a)}>{actions[a].label}</Button>)}
          </MoreMenu></>}</div>
        </section>
      ))}

      <div className="tx-grid">
        <div className="stack">
          <section className="panel">
            <h2>البيانات الأساسية</h2>
            {t.books.map(b => (
              <div key={b.id} className="book"><span className={`dir dir-${b.direction}`}>{b.direction === 'Incoming' ? 'وارد' : 'صادر'}</span>
                <dl className="facts"><div><dt>رقم الكتاب</dt><dd><bdi>{b.number}</bdi></dd></div><div><dt>تاريخه</dt><dd>{date(b.bookDate)}</dd></div>{b.receivedDate && <div><dt>تاريخ الاستلام</dt><dd>{date(b.receivedDate)}</dd></div>}<div><dt>{b.direction === 'Incoming' ? 'الجهة المرسلة' : 'الجهة الموجه إليها'}</dt><dd>{b.party}</dd></div><div><dt>سجله</dt><dd>{b.unit}</dd></div>{b.direction !== t.books[0].direction && <div><dt>الموضوع</dt><dd>{b.subject}</dd></div>}</dl></div>
            ))}
            <dl className="facts"><div><dt>القسم المسؤول</dt><dd>{t.ownerUnit}</dd></div><div><dt>الموعد النهائي</dt><dd className={t.late ? 'text-late' : ''}>{t.deadline ? dateTime(t.deadline) : 'غير محدد'}</dd></div><div><dt>السرية</dt><dd>{conf[t.confidentiality]}</dd></div><div><dt>التصنيف</dt><dd>{t.category || '—'}</dd></div>{t.keywords && <div><dt>الكلمات المفتاحية</dt><dd>{t.keywords}</dd></div>}<div><dt>سُجلت</dt><dd>{dateTime(t.createdAt)}</dd></div>{t.completedAt && <div><dt>أُغلقت</dt><dd>{dateTime(t.completedAt)}</dd></div>}</dl>
            {t.notes && <p className="quote">{t.notes}</p>}
          </section>

          <section className="panel">
            <h2>الإحالات والردود</h2>
            {t.referrals.length === 0 ? <Empty title="لم تُحل المعاملة بعد">{t.can.refer && <Button kind="primary" icon={<Send size={16} />} onClick={() => setOpen('refer')}>إحالة إلى قسم</Button>}</Empty> : tree(null)}
          </section>

          <section className="panel">
            <h2>الملفات بحسب القسم</h2>
            {byUnit.length === 0 && <Empty title="لا توجد ملفات مرفقة" />}
            {byUnit.map(([unit, list]) => <div key={unit} className="file-group"><h3>{unit}</h3>{list.map(a => (
              <FileRow key={a.id} file={a} onPreview={() => setPreview(a)} meta={<>{dateTime(a.createdAt)}{a.bookId && ' · مرفق بالكتاب'}{a.previousVersionId && <> · نسخة معدلة من «{t.attachments.find(x => x.id === a.previousVersionId)?.fileName}»</>}{replaced.has(a.id) && ' · توجد نسخة أحدث'}</>} />
            ))}</div>)}
          </section>
          {t.coordinates.length > 0 && <section className="panel"><h2>الإحداثيات</h2><CoordList items={t.coordinates} /><CoordMap items={t.coordinates} height={300} /></section>}
        </div>

        <aside className="stack">
          <section className="panel"><h2>{original ? <span dir="auto">{original.fileName}</span> : 'المرفق الأصلي'}</h2>{original ? <FileViewer file={original} /> : <Empty title="لا يوجد ملف قابل للمعاينة">تُعاين ملفات PDF والصور والخرائط هنا، وتُنزل بقية الأنواع.</Empty>}</section>
          <section className="panel">
            <h2><History size={17} aria-hidden /> سجل الحركات</h2>
            <ol className="timeline">{[...t.history].reverse().slice(0, allHistory ? undefined : 4).map(h => <li key={h.id}><p>{ltr(h.summary)}</p>{h.changes && <pre>{h.changes}</pre>}<small className="muted">{dateTime(h.at)} · {h.unit ?? 'النظام'}{h.device && ` · ${h.device}`}{h.ip && <> · <bdi dir="ltr">{h.ip}</bdi></>}</small></li>)}</ol>
            {t.history.length > 4 && <button className="link" onClick={() => setAllHistory(!allHistory)}>{allHistory ? 'عرض آخر الحركات فقط' : `عرض كل الحركات (${t.history.length})`}</button>}
          </section>
        </aside>
      </div>

      {open === 'refer' && <ReferralForm tx={t} onClose={() => setOpen(null)} />}
      {sub && <ReferralForm tx={t} parent={sub} onClose={() => setSub(null)} />}
      {act && <RespondDialog {...act} onClose={() => setAct(null)} />}
      {extend && <ExtendDialog r={extend} onClose={() => setExtend(null)} />}
      {open === 'edit' && <EditTxForm tx={t} onClose={() => setOpen(null)} />}
      {open === 'outgoing' && <OutgoingForm tx={t} onClose={() => setOpen(null)} />}
      {open === 'note' && <NoteDialog tx={t} replaced={replaced} onClose={() => setOpen(null)} />}
      {open === 'close' && <ActionDialog title="إغلاق المعاملة" text={t.blocking > 0 ? `لا يمكن الإغلاق الآن: ${t.blocking} إحالة إلزامية لم تُنجز. أنجزوها أو ألغوها أولاً.` : 'بعد الإغلاق لا تُقبل إحالات أو ملفات جديدة إلا بإعادة الفتح.'} label="خلاصة الإغلاق" confirmText="إغلاق المعاملة" onRun={text => post(`/transactions/${t.id}/close`, { text })} onClose={() => setOpen(null)} />}
      {open === 'reopen' && <ActionDialog title="إعادة فتح المعاملة" label="سبب إعادة الفتح" required confirmText="إعادة الفتح" onRun={text => post(`/transactions/${t.id}/reopen`, { text })} onClose={() => setOpen(null)} />}
      {open === 'archive' && <ActionDialog title="أرشفة المعاملة" text="تنتقل المعاملة إلى الأرشيف وتبقى قابلة للبحث والاطلاع." confirmText="أرشفة" onRun={() => post(`/transactions/${t.id}/archive`)} onClose={() => setOpen(null)} />}
    </div>
  )
}

function NoteDialog({ tx, replaced, onClose }: { tx: Tx; replaced: Set<string | null>; onClose: () => void }) {
  const [text, setText] = useState('')
  const [prev, setPrev] = useState('')
  const [files, setFiles] = useState<{ ids: string[]; busy: boolean }>({ ids: [], busy: false })
  const [coords, setCoords] = useState<Coord[]>([])
  const [error, setError] = useState('')
  const { busy, run } = useRun()
  const send = async () => {
    if (!text.trim() && !files.ids.length && !coords.length) { setError('اكتبوا ملاحظة أو أرفقوا ملفاً'); return }
    if (prev && files.ids.length !== 1) { setError('ارفعوا ملفاً واحداً كنسخة معدلة'); return }
    if (await run(() => post(`/transactions/${tx.id}/notes`, { text, attachmentIds: files.ids, previousVersionId: prev || null, coordinates: coords }), 'أُضيفت إلى المعاملة')) onClose()
  }
  return (
    <Dialog title="إضافة ملاحظة أو ملف" dirty={!!text || files.ids.length > 0} onClose={onClose} footer={<><Button kind="primary" busy={busy || files.busy} onClick={send}>إضافة</Button>{error && <Alert kind="error">{error}</Alert>}</>}>
      <div className="stack">
        <Field label="الملاحظة"><textarea autoFocus rows={4} value={text} onChange={e => setText(e.target.value)} /></Field>
        <Uploader compact onChange={(ids, b) => setFiles({ ids, busy: b })} />
        {tx.attachments.length > 0 && <Field label="الملف المرفوع نسخة معدلة من" hint="تبقى النسخة الأصلية محفوظة"><select value={prev} onChange={e => setPrev(e.target.value)}><option value="">ملف جديد مستقل</option>{tx.attachments.filter(a => !replaced.has(a.id)).map(a => <option key={a.id} value={a.id}>{a.fileName}</option>)}</select></Field>}
        <details><summary>إضافة إحداثيات</summary><CoordEditor value={coords} onChange={setCoords} /></details>
      </div>
    </Dialog>
  )
}
