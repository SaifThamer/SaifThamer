import { useInfiniteQuery, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowRight, Check, CheckCheck, Clock, FileText, MapPin, Paperclip, Phone, Pin, PinOff, Reply, Search, SendHorizontal, Users, X } from 'lucide-react'
import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { ApiError, del, get, post, qs, type UploadedFile } from '../api'
import { useCalls } from '../calls'
import { CoordEditor, CoordList, CoordMap } from '../coords'
import { FileRow, Uploader } from '../files'
import { date, dateTime, ltr, relative, time } from '../labels'
import { PresenceDot, useRt } from '../realtime'
import { useCan, useMe, useUnits } from '../session'
import type { Conversation, Coord, Message } from '../types'
import { ActionDialog, Button, Dialog, Empty, Loading, Query, useRun } from '../ui'
import { uuid } from './BookForms'

interface Out { conversationId: number; clientKey: string; body: string; replyToId: number | null; attachmentIds: string[]; files: UploadedFile[]; coordinate: Coord | null; at: string; error?: string }

/** صندوق صادر محفوظ على الجهاز: الرسالة تبقى فيه حتى يؤكد الخادم وصولها. */
function useOutbox() {
  const me = useMe(), qc = useQueryClient(), { state } = useRt()
  const key = 'dms.outbox.' + me.unit.id
  const [list, setList] = useState<Out[]>(() => { try { return JSON.parse(localStorage.getItem(key) ?? '[]') } catch { return [] } })
  const ref = useRef(list)
  const sending = useRef(false)
  const save = (l: Out[]) => { ref.current = l; setList(l); localStorage.setItem(key, JSON.stringify(l)) }
  const flush = async () => {
    if (sending.current) return
    sending.current = true
    try {
      for (let m; (m = ref.current.find(x => !x.error)); ) {
        const { clientKey, conversationId } = m
        try {
          const sent = await post<Message>(`/conversations/${conversationId}/messages`, { body: m.body, replyToId: m.replyToId, attachmentIds: m.attachmentIds, coordinate: m.coordinate, clientKey })
          qc.setQueryData<{ pages: Message[][]; pageParams: unknown[] }>(['messages', conversationId], d => d && !d.pages.some(p => p.some(x => x.id === sent.id)) ? { ...d, pages: [[...d.pages[0], sent], ...d.pages.slice(1)] } : d)
          save(ref.current.filter(x => x.clientKey !== clientKey))
        } catch (e) {
          const s = (e as ApiError).status
          if (s === 0 || s === 401 || s >= 500) return // تُعاد المحاولة عند عودة الاتصال
          save(ref.current.map(x => (x.clientKey === clientKey ? { ...x, error: (e as Error).message } : x)))
        }
      }
    } finally { sending.current = false }
  }
  useEffect(() => { flush(); const t = setInterval(flush, 5000); return () => clearInterval(t) }, [state]) // eslint-disable-line react-hooks/exhaustive-deps
  return {
    list, add: (o: Out) => { save([...ref.current, o]); flush() }, drop: (k: string) => save(ref.current.filter(x => x.clientKey !== k)),
    retry: (k: string) => { save(ref.current.map(x => (x.clientKey === k ? { ...x, error: undefined } : x))); flush() },
  }
}

const useTitle = () => { const me = useMe(); return (c: Conversation) => (c.kind === 'Direct' ? c.members.find(m => m.unitId !== me.unit.id)?.name ?? '' : c.kind === 'Group' ? c.title! : ltr(`معاملة ${c.transactionNumber}`)) }

export function ChatPage() {
  const { id } = useParams(), nav = useNavigate(), me = useMe(), units = useUnits(), title = useTitle(), { run } = useRun()
  const out = useOutbox()
  const [text, setText] = useState('')
  const [group, setGroup] = useState(false)
  const q = useQuery({ queryKey: ['conversations'], queryFn: () => get<Conversation[]>('/conversations') })
  const found = useQuery({ queryKey: ['chat-search', text], queryFn: () => get<Message[]>('/conversations/search?q=' + encodeURIComponent(text)), enabled: text.trim().length > 1 }).data
  const current = q.data?.find(c => c.id === Number(id))
  // محادثة فُتحت للتو قد لا تكون ضمن القائمة المحملة بعد
  const missing = !!id && !!q.data && !current
  useEffect(() => { if (missing) q.refetch() }, [id, missing]) // eslint-disable-line react-hooks/exhaustive-deps
  const direct = (unitId: number) => run(async () => nav('/chat/' + (await post('/conversations/direct/' + unitId)).id))
  const others = units.filter(u => u.id !== me.unit.id && !q.data?.some(c => c.kind === 'Direct' && c.members.some(m => m.unitId === u.id)))
  const match = (s: string) => !text.trim() || s.replace(/[\u2066\u2069]/g, '').includes(text.trim())
  return (
    <div className={`chat ${id ? 'has-open' : ''}`}>
      <aside className="chat-list">
        <div className="row"><h1 className="grow">المحادثات</h1><Button icon={<Users size={16} />} onClick={() => setGroup(true)}>مجموعة</Button></div>
        <div className="searchbox"><Search size={16} aria-hidden /><input type="search" value={text} onChange={e => setText(e.target.value)} placeholder="بحث في المحادثات والرسائل" aria-label="بحث في المحادثات والرسائل" /></div>
        <Query q={q}>{list => (
          <ul>
            {list.filter(c => match(title(c) + (c.transactionSubject ?? ''))).map(c => (
              <li key={c.id}><Link to={'/chat/' + c.id} aria-current={c.id === current?.id}>
                {c.kind === 'Direct' ? <PresenceDot unitId={c.members.find(m => m.unitId !== me.unit.id)?.unitId ?? 0} /> : c.kind === 'Group' ? <Users size={15} aria-hidden /> : <FileText size={15} aria-hidden />}
                <span className="grow"><strong className="ellipsis">{title(c)}</strong><small className="muted ellipsis">{c.last ? `${c.last.unitId === me.unit.id ? 'أنتم' : c.last.unit}: ${c.last.body || 'مرفق'}` : c.transactionSubject ?? 'لا توجد رسائل'}</small></span>
                <span className="chat-meta"><small className="muted">{relative(c.lastMessageAt)}</small>{c.unread > 0 && <b className="count count-hot">{c.unread}</b>}</span>
              </Link></li>
            ))}
            {!!found?.length && <><h3>رسائل مطابقة</h3>{found.map(m => <li key={'m' + m.id}><Link to={'/chat/' + m.conversationId}><span className="grow"><strong>{m.unit}</strong><small className="muted ellipsis">{m.body || m.attachments[0]?.fileName}</small></span><small className="muted">{date(m.createdAt)}</small></Link></li>)}</>}
            {others.some(u => match(u.name)) && <><h3>بدء محادثة</h3>{others.filter(u => match(u.name)).map(u => <li key={'u' + u.id}><button onClick={() => direct(u.id)}><PresenceDot unitId={u.id} /><span className="grow">{u.name}</span></button></li>)}</>}
          </ul>
        )}</Query>
      </aside>
      {current ? <Room key={current.id} c={current} title={title(current)} out={out} /> : <section className="room">{id && q.isFetching ? <Loading /> : <Empty title={missing ? 'المحادثة غير متاحة' : 'اختاروا محادثة'}>المحادثات المرتبطة بمعاملة تُفتح من صفحة المعاملة نفسها.</Empty>}</section>}
      {group && <GroupDialog onClose={() => setGroup(false)} onDone={i => nav('/chat/' + i)} />}
    </div>
  )
}

function GroupDialog({ onClose, onDone, conversation }: { onClose: () => void; onDone?: (id: number) => void; conversation?: Conversation }) {
  const me = useMe(), units = useUnits()
  const [ids, setIds] = useState<number[]>([])
  const list = units.filter(u => u.id !== me.unit.id && !conversation?.members.some(m => m.unitId === u.id))
  const picker = <fieldset className="picks"><legend className="field-label">الأعضاء</legend>{list.map(u => <label key={u.id} className="check"><input type="checkbox" checked={ids.includes(u.id)} onChange={e => setIds(e.target.checked ? [...ids, u.id] : ids.filter(i => i !== u.id))} />{u.name}</label>)}</fieldset>
  return conversation
    ? <ActionDialog title="إضافة أعضاء" confirmText="إضافة" onClose={onClose} onRun={() => post(`/conversations/${conversation.id}/members`, { unitIds: ids })}>{picker}</ActionDialog>
    : <ActionDialog title="مجموعة جديدة" label="اسم المجموعة" required confirmText="إنشاء المجموعة" onClose={onClose} onRun={async title => onDone?.((await post('/conversations/group', { title, unitIds: ids })).id)}>{picker}</ActionDialog>
}

function Room({ c, title, out }: { c: Conversation; title: string; out: ReturnType<typeof useOutbox> }) {
  const me = useMe(), can = useCan(), qc = useQueryClient(), nav = useNavigate(), { online } = useRt(), { start } = useCalls(), { run } = useRun()
  const [panel, setPanel] = useState<'search' | 'pinned' | null>(null)
  const [find, setFind] = useState('')
  const [reply, setReply] = useState<Message | null>(null)
  const [members, setMembers] = useState(false)
  const [point, setPoint] = useState<Coord | null>(null)
  const box = useRef<HTMLDivElement>(null)
  const stick = useRef(true)
  const q = useInfiniteQuery({
    queryKey: ['messages', c.id], initialPageParam: 0, queryFn: ({ pageParam }) => get<Message[]>(`/conversations/${c.id}/messages${qs({ before: pageParam || undefined })}`),
    getNextPageParam: last => (last.length === 50 ? last[0].id : undefined),
  })
  const side = useQuery({ queryKey: ['messages', c.id, panel, find], queryFn: () => get<Message[]>(`/conversations/${c.id}/messages${qs({ pinned: panel === 'pinned', q: panel === 'search' ? find : '' })}`), enabled: panel === 'pinned' || (panel === 'search' && find.trim().length > 1) }).data
  const messages = useMemo(() => [...(q.data?.pages ?? [])].reverse().flat(), [q.data])
  const waiting = out.list.filter(o => o.conversationId === c.id && !messages.some(m => m.clientKey === o.clientKey))
  const last = messages.at(-1)?.id
  useEffect(() => {
    const read = () => { if (last && c.unread > 0 && document.visibilityState === 'visible') post(`/conversations/${c.id}/read`, { id: last }).then(() => qc.invalidateQueries({ queryKey: ['conversations'] })).catch(() => {}) }
    read()
    document.addEventListener('visibilitychange', read)
    return () => document.removeEventListener('visibilitychange', read)
  }, [last, c.id, c.unread, qc])
  useLayoutEffect(() => { if (stick.current && box.current) box.current.scrollTop = box.current.scrollHeight }, [last, waiting.length, q.isPending])
  const older = async () => { const h = box.current!.scrollHeight; stick.current = false; await q.fetchNextPage(); requestAnimationFrame(() => { if (box.current) box.current.scrollTop = box.current.scrollHeight - h }) }
  const peers = c.members.filter(m => m.unitId !== me.unit.id)
  const status = (m: Message) => {
    const read = peers.filter(p => p.lastReadId >= m.id).length, got = peers.filter(p => p.lastDeliveredId >= m.id).length
    const t = read === peers.length ? 'قُرئت' : read ? `قرأها ${read} من ${peers.length}` : got === peers.length ? 'وصلت' : got ? `وصلت إلى ${got} من ${peers.length}` : 'وصلت الخادم'
    return <span title={t} aria-label={t} className={read === peers.length ? 'read' : ''}>{got === peers.length ? <CheckCheck size={14} /> : <Check size={14} />}</span>
  }
  const pin = (m: Message) => run(() => (m.pinnedAt ? del(`/messages/${m.id}/pin`) : post(`/messages/${m.id}/pin`)))
  const peer = c.kind === 'Direct' ? peers[0] : undefined
  let day = ''
  return (
    <section className="room" aria-label={title}>
      <header className="room-head">
        <Button kind="quiet" className="back" icon={<ArrowRight size={18} />} aria-label="رجوع إلى القائمة" onClick={() => nav('/chat')} />
        <div className="grow"><h2>{title}{peer && <PresenceDot unitId={peer.unitId} />}</h2>{c.kind !== 'Direct' && <small className="muted ellipsis">{c.transactionId ? <Link to={'/tx/' + c.transactionId}>{c.transactionSubject}</Link> : c.members.map(m => m.name).join('، ')}</small>}</div>
        {peer && can('call.use') && me.callsEnabled && <Button icon={<Phone size={16} />} disabled={!online.includes(peer.unitId)} onClick={() => start(peer.unitId, peer.name)}>اتصال</Button>}
        {c.kind === 'Group' && c.createdByUnitId === me.unit.id && <Button kind="quiet" icon={<Users size={17} />} onClick={() => setMembers(true)} aria-label="إضافة أعضاء" />}
        <Button kind="quiet" icon={<Pin size={17} />} aria-pressed={panel === 'pinned'} aria-label="الرسائل المثبتة" onClick={() => setPanel(panel === 'pinned' ? null : 'pinned')} />
        <Button kind="quiet" icon={<Search size={17} />} aria-pressed={panel === 'search'} aria-label="بحث في المحادثة" onClick={() => setPanel(panel === 'search' ? null : 'search')} />
      </header>
      {panel && <div className="room-panel">{panel === 'search' && <input autoFocus type="search" value={find} onChange={e => setFind(e.target.value)} placeholder="بحث في هذه المحادثة" aria-label="بحث في هذه المحادثة" />}{side?.length === 0 && <p className="muted">{panel === 'pinned' ? 'لا توجد رسائل مثبتة' : 'لا توجد نتائج'}</p>}<ul>{side?.map(m => <li key={m.id}><strong>{m.unit}</strong> <small className="muted">{dateTime(m.createdAt)}</small><p dir="auto">{m.body || m.attachments[0]?.fileName || m.coordinate?.label}</p></li>)}</ul></div>}
      <div className="messages" ref={box} onScroll={e => { const b = e.currentTarget; stick.current = b.scrollHeight - b.scrollTop - b.clientHeight < 80 }}>
        {q.hasNextPage && <Button kind="quiet" busy={q.isFetchingNextPage} onClick={older}>عرض رسائل أقدم</Button>}
        {q.isPending ? <Loading /> : messages.length + waiting.length === 0 && <Empty title="لا توجد رسائل بعد" />}
        {messages.map(m => {
          const d = date(m.createdAt), head = d !== day
          day = d
          const own = m.unitId === me.unit.id
          return (
            <div key={m.id} className="msg-wrap">
              {head && <p className="day">{d}</p>}
              <article className={`msg ${own ? 'own' : ''}`}>
                {!own && c.kind !== 'Direct' && <strong className="msg-unit">{m.unit}</strong>}
                {m.replyTo && <blockquote><strong>{m.replyTo.unit}</strong><span dir="auto">{m.replyTo.body || 'مرفق'}</span></blockquote>}
                {m.body && <p dir="auto">{m.body}</p>}
                {m.attachments.map(a => <FileRow key={a.id} file={a} />)}
                {m.coordinate && <button className="msg-point" onClick={() => setPoint(m.coordinate)}><MapPin size={16} aria-hidden />{m.coordinate.label}<bdi dir="ltr" className="mono">{m.coordinate.crs}</bdi></button>}
                <footer>{m.pinnedAt && <Pin size={12} aria-label="مثبتة" />}<time>{time(m.createdAt)}</time>{own && status(m)}<span className="msg-tools"><button onClick={() => setReply(m)} aria-label="الرد على الرسالة"><Reply size={15} /></button><button onClick={() => pin(m)} aria-label={m.pinnedAt ? 'إلغاء التثبيت' : 'تثبيت'}>{m.pinnedAt ? <PinOff size={15} /> : <Pin size={15} />}</button></span></footer>
              </article>
            </div>
          )
        })}
        {waiting.map(o => <div key={o.clientKey} className="msg-wrap"><article className="msg own pending"><p dir="auto">{o.body}</p>{o.files.map(f => <span key={f.id} dir="auto">{f.fileName}</span>)}{o.coordinate && <span>{o.coordinate.label}</span>}<footer>{o.error ? <><span className="field-error">{o.error}</span><button onClick={() => out.retry(o.clientKey)}>إعادة المحاولة</button><button onClick={() => out.drop(o.clientKey)}>حذف</button></> : <><Clock size={13} aria-hidden /> بانتظار الإرسال</>}</footer></article></div>)}
      </div>
      <Composer reply={reply} clearReply={() => setReply(null)} onSend={o => { stick.current = true; out.add({ ...o, conversationId: c.id, replyToId: reply?.id ?? null, clientKey: uuid(), at: new Date().toISOString() }); setReply(null) }} />
      {members && <GroupDialog conversation={c} onClose={() => setMembers(false)} />}
      {point && <Dialog title={point.label} size="lg" onClose={() => setPoint(null)}><CoordList items={[point]} />{point.lat !== null && <CoordMap items={[point]} height={400} />}</Dialog>}
    </section>
  )
}

function Composer({ reply, clearReply, onSend }: { reply: Message | null; clearReply: () => void; onSend: (o: Pick<Out, 'body' | 'attachmentIds' | 'files' | 'coordinate'>) => void }) {
  const [body, setBody] = useState('')
  const [extra, setExtra] = useState<'file' | 'point' | null>(null)
  const [files, setFiles] = useState<{ list: UploadedFile[]; busy: boolean }>({ list: [], busy: false })
  const [coords, setCoords] = useState<Coord[]>([])
  const empty = !body.trim() && !files.list.length && !coords.length
  const send = () => {
    if (empty || files.busy) return
    onSend({ body: body.trim(), attachmentIds: files.list.map(f => f.id), files: files.list, coordinate: coords[0] ?? null })
    setBody(''); setExtra(null); setFiles({ list: [], busy: false }); setCoords([])
  }
  return (
    <footer className="composer">
      {reply && <div className="replying"><Reply size={15} aria-hidden /><span className="grow ellipsis"><strong>{reply.unit}</strong> {reply.body || 'مرفق'}</span><Button kind="quiet" icon={<X size={15} />} aria-label="إلغاء الرد" onClick={clearReply} /></div>}
      {extra === 'file' && <Uploader compact onChange={(_, busy, list) => setFiles({ list, busy })} />}
      {extra === 'point' && <CoordEditor value={coords} onChange={l => setCoords(l.slice(-1))} />}
      <div className="composer-row">
        <Button kind="quiet" icon={<Paperclip size={18} />} aria-pressed={extra === 'file'} aria-label="إرفاق ملف" onClick={() => { setExtra(extra === 'file' ? null : 'file'); setFiles({ list: [], busy: false }) }} />
        <Button kind="quiet" icon={<MapPin size={18} />} aria-pressed={extra === 'point'} aria-label="إرسال إحداثيات" onClick={() => { setExtra(extra === 'point' ? null : 'point'); setCoords([]) }} />
        <textarea rows={1} dir="auto" value={body} onChange={e => setBody(e.target.value)} onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send() } }} placeholder="اكتبوا رسالة" aria-label="نص الرسالة" />
        <Button kind="primary" icon={<SendHorizontal size={18} style={{ transform: 'scaleX(-1)' }} />} aria-label="إرسال" disabled={empty || files.busy} onClick={send} />
      </div>
    </footer>
  )
}
