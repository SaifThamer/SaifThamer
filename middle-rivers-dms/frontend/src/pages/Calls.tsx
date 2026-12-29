import { useQuery } from '@tanstack/react-query'
import { MessageSquare, Phone, PhoneIncoming, PhoneOutgoing } from 'lucide-react'
import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { get, post } from '../api'
import { useCalls } from '../calls'
import { clock, dateTime } from '../labels'
import { PresenceDot, useRt } from '../realtime'
import { useCan, useMe, useUnits } from '../session'
import type { Page } from '../types'
import { Button, Empty, PageHead, Pager, Query, useRun } from '../ui'

interface Call { id: string; outgoing: boolean; peerId: number; peer: string; outcome: string; startedAt: string; answeredAt: string | null; endedAt: string | null }
const outcome: Record<string, string> = { Ringing: 'يرن الآن', Active: 'جارية', Completed: 'تمت', Rejected: 'مرفوضة', Missed: 'لم يُرد عليها', Busy: 'مشغول', Cancelled: 'ملغاة', Failed: 'انقطعت' }

export function CallsPage() {
  const me = useMe(), units = useUnits(), { start } = useCalls(), { online } = useRt(), can = useCan(), nav = useNavigate(), { run } = useRun()
  const [page, setPage] = useState(1)
  const q = useQuery({ queryKey: ['calls', page], queryFn: () => get<Page<Call>>('/calls?page=' + page) })
  const list = units.filter(u => u.id !== me.unit.id).sort((a, b) => +online.includes(b.id) - +online.includes(a.id))
  return (
    <>
      <PageHead title="المكالمات" sub="لا يسجل النظام صوت المكالمات؛ يحفظ أوقاتها ومددها فقط" />
      <div className="cols">
        <section className="panel"><h2>دليل الأقسام</h2><ul className="directory">{list.map(u => <li key={u.id}><PresenceDot unitId={u.id} /><span className="grow">{u.name}</span>{can('chat.use') && <Button kind="quiet" icon={<MessageSquare size={17} />} aria-label={`محادثة ${u.name}`} onClick={() => run(async () => nav('/chat/' + (await post('/conversations/direct/' + u.id)).id))} />}<Button icon={<Phone size={16} />} disabled={!online.includes(u.id)} onClick={() => start(u.id, u.name)} aria-label={`اتصال بـ${u.name}`}>اتصال</Button></li>)}</ul></section>
        <section className="panel"><h2>سجل المكالمات</h2><Query q={q}>{d => d.items.length === 0 ? <Empty title="لا توجد مكالمات بعد" /> : <><ul className="directory">{d.items.map(c => <li key={c.id}>{c.outgoing ? <PhoneOutgoing size={17} aria-label="صادرة" /> : <PhoneIncoming size={17} aria-label="واردة" />}<span className="grow"><strong>{c.peer}</strong><small className="muted">{dateTime(c.startedAt)}</small></span><span className={!c.outgoing && c.outcome === 'Missed' ? 'text-late' : 'muted'}>{!c.outgoing && c.outcome === 'Missed' ? 'فائتة' : outcome[c.outcome]}{c.answeredAt && c.endedAt && ` ${clock((+new Date(c.endedAt) - +new Date(c.answeredAt)) / 1000)}`}</span></li>)}</ul><Pager {...d} onPage={setPage} /></>}</Query></section>
      </div>
    </>
  )
}
