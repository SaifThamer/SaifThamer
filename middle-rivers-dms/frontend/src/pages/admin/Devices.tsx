import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { get, post, put, qs } from '../../api'
import { dateTime, relative } from '../../labels'
import { useUnits } from '../../session'
import type { Page } from '../../types'
import { ActionDialog, Alert, Button, Dialog, Empty, Field, PageHead, Pager, Query, Tabs, useRun } from '../../ui'

interface Session { id: string; account: string; unit: string; createdAt: string; lastSeenAt: string; ip: string }
interface Device { id: number; name: string; hostName: string | null; ip: string; userAgent: string | null; appVersion: string | null; status: 'Pending' | 'Allowed' | 'Blocked'; unitId: number | null; unit: string | null; firstSeenAt: string; lastSeenAt: string; sessions: Session[]; online: boolean; current: boolean }
interface Attempt { id: number; username: string; ip: string; device: string | null; success: boolean; reason: string | null; at: string }
const label = { Pending: 'بانتظار الموافقة', Allowed: 'مسموح', Blocked: 'محظور' }
const reasons: Record<string, string> = { bad_credentials: 'اسم أو كلمة مرور خاطئة', locked: 'الحساب مقفل', device_pending: 'الجهاز بانتظار الموافقة', device_blocked: 'الجهاز محظور', device_unit: 'الجهاز مخصص لجهة أخرى', too_many_sessions: 'تجاوز عدد الجلسات', inactive: 'الحساب معطل' }

export function DevicesPage() {
  const [tab, setTab] = useState<'devices' | 'attempts'>('devices')
  const q = useQuery({ queryKey: ['devices'], queryFn: () => get<Device[]>('/admin/devices'), refetchInterval: 30_000 })
  const qc = useQueryClient(), { run, busy } = useRun()
  const [edit, setEdit] = useState<Device | null>(null)
  const [block, setBlock] = useState<Device | null>(null)
  const [page, setPage] = useState(1)
  const [failed, setFailed] = useState(true)
  const attempts = useQuery({ queryKey: ['attempts', page, failed], queryFn: () => get<Page<Attempt>>('/admin/attempts' + qs({ page, failed })), enabled: tab === 'attempts' })
  const save = (d: Device, status: Device['status']) => put('/admin/devices/' + d.id, { name: d.name, unitId: d.unitId, status }).then(() => qc.invalidateQueries({ queryKey: ['devices'] }))
  const pending = q.data?.filter(d => d.status === 'Pending').length ?? 0
  return (
    <>
      <PageHead title="الأجهزة والجلسات" />
      <Tabs value={tab} onChange={setTab} items={[{ id: 'devices', label: 'الأجهزة', count: pending }, { id: 'attempts', label: 'محاولات الدخول' }]} />
      {tab === 'devices' ? <Query q={q}>{list => <>
        {pending > 0 && <Alert kind="warn">{pending} جهاز بانتظار الموافقة. تأكدوا من الاسم والعنوان قبل السماح.</Alert>}
        <div className="table-wrap"><table className="table"><thead><tr><th>الجهاز</th><th>العنوان</th><th>المستخدم الحالي</th><th>الاتصال</th><th>أول ظهور</th><th>الحالة</th><th /></tr></thead><tbody>{list.map(d => (
          <tr key={d.id}>
            <td><strong>{d.name}</strong>{d.current && <span className="tag">هذا الجهاز</span>}<small className="muted block" title={d.userAgent ?? ''}>{[d.hostName, d.unit && `مخصص لـ${d.unit}`, d.appVersion && `الإصدار ${d.appVersion}`].filter(Boolean).join(' · ')}</small></td><td dir="ltr">{d.ip}</td>
            <td>{d.sessions.length === 0 ? '—' : d.sessions.map(s => <div key={s.id}>{s.account} <small className="muted">منذ {dateTime(s.createdAt)}</small></div>)}</td>
            <td><span className={`presence ${d.online ? 'online' : 'offline'}`} /> {d.online ? 'متصل' : relative(d.lastSeenAt)}</td><td className="nowrap">{dateTime(d.firstSeenAt)}</td><td className={d.status === 'Blocked' ? 'text-late' : ''}>{label[d.status]}</td>
            <td><div className="row">{d.status !== 'Allowed' && <Button kind="primary" busy={busy} onClick={() => run(() => save(d, 'Allowed'), `سُمح للجهاز ${d.name}`)}>السماح</Button>}{d.status !== 'Blocked' && !d.current && <Button className="text-danger" onClick={() => setBlock(d)}>حظر</Button>}{d.sessions.length > 0 && !d.current && <Button onClick={() => run(async () => { await post('/admin/sessions/end', { deviceId: d.id }); qc.invalidateQueries({ queryKey: ['devices'] }) }, 'أُنهيت جلسات الجهاز')}>إنهاء الجلسة</Button>}<Button kind="quiet" onClick={() => setEdit(d)}>تعديل</Button></div></td>
          </tr>
        ))}</tbody></table></div></>}</Query> : <>
        <div className="filters"><label className="check"><input type="checkbox" checked={failed} onChange={e => { setFailed(e.target.checked); setPage(1) }} />الفاشلة فقط</label></div>
        <Query q={attempts}>{d => d.items.length === 0 ? <Empty title="لا توجد محاولات" /> : <><div className="table-wrap"><table className="table"><thead><tr><th>الوقت</th><th>اسم الدخول</th><th>العنوان</th><th>الجهاز</th><th>النتيجة</th></tr></thead><tbody>{d.items.map(a => <tr key={a.id}><td className="nowrap">{dateTime(a.at)}</td><td>{a.username}</td><td dir="ltr">{a.ip}</td><td>{a.device ?? '—'}</td><td className={a.success ? '' : 'text-late'}>{a.success ? 'نجح' : reasons[a.reason ?? ''] ?? a.reason ?? 'فشل'}</td></tr>)}</tbody></table></div><Pager {...d} onPage={setPage} /></>}</Query></>}
      {block && <ActionDialog title={`حظر ${block.name}`} text="ينقطع الجهاز فوراً ولا يستطيع الدخول بأي حساب حتى يُسمح له من جديد." danger confirmText="حظر الجهاز" onClose={() => setBlock(null)} onRun={() => save(block, 'Blocked')} />}
      {edit && <EditDevice d={edit} onClose={() => setEdit(null)} />}
    </>
  )
}

function EditDevice({ d, onClose }: { d: Device; onClose: () => void }) {
  const units = useUnits(), qc = useQueryClient(), { run, busy } = useRun()
  const [name, setName] = useState(d.name)
  const [unitId, setUnit] = useState(d.unitId ? String(d.unitId) : '')
  const save = async (e: React.FormEvent) => { e.preventDefault(); if (await run(() => put('/admin/devices/' + d.id, { name, status: d.status, unitId: unitId ? +unitId : null }), 'حُفظت بيانات الجهاز')) { qc.invalidateQueries({ queryKey: ['devices'] }); onClose() } }
  return <Dialog title="تعديل الجهاز" size="sm" onClose={onClose} footer={<Button kind="primary" type="submit" form="device" busy={busy}>حفظ</Button>}><form id="device" className="stack" onSubmit={save}><Field label="اسم الجهاز" required><input required maxLength={80} value={name} onChange={e => setName(e.target.value)} /></Field><Field label="مخصص لجهة واحدة" hint="عند التخصيص لا يُقبل من هذا الجهاز دخول أي حساب آخر"><select value={unitId} onChange={e => setUnit(e.target.value)}><option value="">غير مخصص</option>{units.map(u => <option key={u.id} value={u.id}>{u.name}</option>)}</select></Field></form></Dialog>
}
