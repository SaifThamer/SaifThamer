import { useQuery } from '@tanstack/react-query'
import { useNavigate } from 'react-router-dom'
import { get, qs } from '../api'
import { dateTime, mode, recStatus, relative } from '../labels'
import type { Conf, Page, Priority, RecStatus } from '../types'
import { Button, ConfTag, Empty, PageHead, Pager, PriorityTag, Query, RecBadge, Tabs } from '../ui'
import { SearchBox, useParams2 } from './Books'
import { Delivery } from './Transaction'

interface Row { id: number; txId: number; number: string; subject: string; confidentiality: Conf; fromUnit: string; toUnit: string; requirement: string; priority: Priority; status: RecStatus; deadline: string | null; mandatory: boolean; mode: keyof typeof mode; step: number; subReferral: boolean; createdAt: string; sentAt: string | null; deliveredAt: string | null; openedAt: string | null; receivedAt: string | null; finishedAt: string | null; late: boolean }

export function ReferralsPage() {
  const [p, set] = useParams2(), nav = useNavigate()
  const box = p.box ?? 'in'
  const q = useQuery({ queryKey: ['referrals', p], queryFn: () => get<Page<Row>>('/referrals' + qs({ box, status: p.status, late: p.late, q: p.q, page: p.page, size: 20 })), placeholderData: x => x })
  return (
    <>
      <PageHead title="الإحالات الداخلية" />
      <div className="filters">
        <Tabs value={box} onChange={v => set({ box: v, status: '', late: '' })} items={[{ id: 'in', label: 'واردة إلينا' }, { id: 'out', label: 'أرسلناها' }]} />
        <SearchBox value={p.q ?? ''} onChange={v => set({ q: v })} placeholder="رقم المعاملة أو موضوعها" />
        <select aria-label="الحالة" value={p.late ? 'late' : p.status ?? ''} onChange={e => set(e.target.value === 'late' ? { late: 'true', status: '' } : { status: e.target.value, late: '' })}><option value="">كل الحالات</option><option value="open">المفتوحة فقط</option><option value="late">المتأخرة</option>{Object.entries(recStatus).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select>
      </div>
      <Query q={q}>{d => d.items.length === 0 ? <Empty title="لا توجد إحالات هنا">{box === 'in' ? 'تظهر الإحالات فور إرسالها من الأقسام الأخرى.' : 'أحيلوا معاملة من صفحة تفاصيلها.'}</Empty> : (
        <><ul className="ref-list">{d.items.map(r => (
          <li key={r.id} className={r.late ? 'is-late' : ''}>
            <div className="ref-main">
              <p className="muted"><bdi>{r.number}</bdi> · {box === 'in' ? `من ${r.fromUnit}` : `إلى ${r.toUnit}`}{r.mode === 'Sequential' && ` · الخطوة ${r.step}`}{r.subReferral && ' · إحالة فرعية'} <ConfTag value={r.confidentiality} /></p>
              <h3>{r.subject}</h3><p>{r.requirement}</p>
            </div>
            <Delivery r={r} />
            <div className="ref-end"><RecBadge status={r.status} late={r.late} /><small className={r.late ? 'text-late' : 'muted'} title={dateTime(r.deadline)}>{r.deadline ? `الموعد ${relative(r.deadline)}` : 'بلا موعد'}</small>{r.priority !== 'Normal' && <PriorityTag value={r.priority} />}<Button kind={box === 'in' && r.status === 'Sent' ? 'primary' : 'plain'} onClick={() => nav(`/tx/${r.txId}`)}>فتح</Button></div>
          </li>
        ))}</ul><Pager {...d} onPage={n => set({ page: String(n) }, true)} /></>
      )}</Query>
    </>
  )
}
