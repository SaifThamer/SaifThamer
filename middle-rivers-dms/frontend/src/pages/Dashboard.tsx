import { useQuery } from '@tanstack/react-query'
import { AlarmClock, BookDown, BookUp, CircleCheck, Hourglass, Inbox, Send, TimerReset } from 'lucide-react'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { get } from '../api'
import { Bars, LineChart } from '../charts'
import { dateTime, relative, txStatus } from '../labels'
import { useRt } from '../realtime'
import { useCan, useMe } from '../session'
import type { Priority, RecStatus, TxStatus } from '../types'
import { Button, Empty, PageHead, PriorityTag, Query, RecBadge, useStored } from '../ui'
import { IncomingForm, OutgoingForm } from './BookForms'

interface Data {
  incoming: number; outgoing: number; inProgress: number; referredOut: number; awaitingReceipt: number; myTasks: number; late: number; completed: number
  byStatus: { status: TxStatus; count: number }[]; daily: { day: string; incoming: number; outgoing: number }[]
  urgent: { id: number; txId: number; number: string; subject: string; fromUnit: string; requirement: string; priority: Priority; status: RecStatus; deadline: string | null; late: boolean }[]
  lateReferrals: { id: number; txId: number; number: string; subject: string; toUnit: string; status: RecStatus; deadline: string }[]
}

export function Dashboard() {
  const me = useMe(), can = useCan(), nav = useNavigate(), rt = useRt()
  const daily = can('tx.create') || can('tx.refer')
  const [form, setForm] = useState<'in' | 'out' | null>(null)
  const [stats, setStats] = useStored('dms-stats')
  const q = useQuery({ queryKey: ['dashboard'], queryFn: () => get<Data>('/dashboard'), refetchInterval: 60_000 })
  const numbers = (d: Data) => <>
          <section className="figures">
            {([['الكتب الواردة', d.incoming, '/incoming', BookDown], ['الكتب الصادرة', d.outgoing, '/outgoing', BookUp], ['قيد الإنجاز', d.inProgress, '/incoming?status=open', TimerReset], ['محالة إلى أقسام أخرى', d.referredOut, '/referrals?box=out&status=open', Send], ['مكتملة', d.completed, '/incoming?status=Completed', CircleCheck]] as const).map(([t, n, to, I]) => (
              daily ? <Link key={t} to={to}><I size={17} aria-hidden /><span>{t}</span><b>{n}</b></Link> : <div key={t}><I size={17} aria-hidden /><span>{t}</span><b>{n}</b></div>
            ))}
            <div><span className={`presence ${rt.state === 'online' ? 'online' : 'offline'}`} /><span>الأقسام المتصلة الآن</span><b>{rt.online.length}</b></div>
          </section>
          <div className="cols">
            <section className="panel wide-panel"><h2>حركة الكتب خلال 30 يوماً</h2><LineChart rows={d.daily} x="day" series={[{ key: 'incoming', label: 'الوارد', color: 'var(--series-1)' }, { key: 'outgoing', label: 'الصادر', color: 'var(--series-2)' }]} /></section>
            <section className="panel"><h2>المعاملات بحسب الحالة</h2>{d.byStatus.length === 0 ? <Empty title="لا توجد معاملات بعد" /> : <Bars rows={d.byStatus.sort((a, b) => b.count - a.count).map(s => ({ id: s.status, label: txStatus[s.status], value: s.count }))} onPick={daily ? id => nav('/search?status=' + id) : undefined} />}</section>
          </div>
  </>
  return (
    <>
      <PageHead title="لوحة المتابعة" sub={me.unit.name}>
        <div className="page-actions">
          {can('tx.create') && <Button kind="primary" icon={<BookDown size={17} />} onClick={() => setForm('in')}>تسجيل كتاب وارد</Button>}
          {can('book.outgoing') && <Button icon={<BookUp size={17} />} onClick={() => setForm('out')}>إنشاء كتاب صادر</Button>}
        </div>
      </PageHead>
      {form === 'in' && <IncomingForm onClose={() => setForm(null)} />}{form === 'out' && <OutgoingForm onClose={() => setForm(null)} />}
      <Query q={q}>{d => (
        <>
          {daily && <section className="focus">
            <Link to="/referrals?status=Sent" className={d.awaitingReceipt ? 'hot' : ''}><Inbox size={20} /><b>{d.awaitingReceipt}</b><span>بانتظار تأكيد استلامكم</span></Link>
            <Link to="/referrals?late=true" className={d.late ? 'late' : ''}><AlarmClock size={20} /><b>{d.late}</b><span>متأخرة عن موعدها</span></Link>
            <Link to="/referrals?status=open"><Hourglass size={20} /><b>{d.myTasks}</b><span>مهام مفتوحة لديكم</span></Link>
          </section>}
          {daily && <div className="cols">
            <section className="panel">
              <h2>الأقرب موعداً لديكم</h2>
              {d.urgent.length === 0 ? <Empty title="لا توجد مهام مفتوحة">تظهر هنا الإحالات الواردة إليكم مرتبة بحسب موعد إنجازها.</Empty> : <ul className="tasks">{d.urgent.map(t => (
                <li key={t.id}><Link to={`/tx/${t.txId}`}><div className="grow"><strong>{t.subject}</strong><small className="muted"><bdi>{t.number}</bdi> · من {t.fromUnit}</small></div><div className="task-end"><RecBadge status={t.status} late={t.late} /><small className={t.late ? 'text-late' : 'muted'}>{t.deadline ? relative(t.deadline) : 'بلا موعد'}{t.priority !== 'Normal' && <> <PriorityTag value={t.priority} /></>}</small></div></Link></li>
              ))}</ul>}
            </section>
            <section className="panel">
              <h2>تأخرت لدى أقسام أخرى</h2>
              {d.lateReferrals.length === 0 ? <Empty title="لا توجد إحالات متأخرة">كل ما أحلتموه ما زال ضمن موعده.</Empty> : <ul className="tasks">{d.lateReferrals.map(t => (
                <li key={t.id}><Link to={`/tx/${t.txId}`}><div className="grow"><strong>{t.subject}</strong><small className="muted"><bdi>{t.number}</bdi> · لدى {t.toUnit}</small></div><div className="task-end"><RecBadge status={t.status} /><small className="text-late" title={dateTime(t.deadline)}>{relative(t.deadline)}</small></div></Link></li>
              ))}</ul>}
            </section>
          </div>}
          {daily ? <details className="stats" open={stats} onToggle={e => setStats(e.currentTarget.open)}><summary>الأرقام والإحصاءات</summary>{stats && numbers(d)}</details> : numbers(d)}
        </>
      )}</Query>
    </>
  )
}
