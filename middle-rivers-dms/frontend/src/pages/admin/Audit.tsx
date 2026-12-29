import { useQuery } from '@tanstack/react-query'
import { get, qs } from '../../api'
import { dateTime } from '../../labels'
import { useUnits } from '../../session'
import type { Page } from '../../types'
import { Empty, PageHead, Pager, Query } from '../../ui'
import { useParams2 } from '../Books'

interface Row { id: number; at: string; action: string; entity: string | null; entityId: string | null; details: string | null; success: boolean; ip: string | null; unit: string | null; device: string | null }
const groups: Record<string, string> = { auth: 'الدخول وكلمات المرور', access: 'محاولات وصول مرفوضة', unit: 'الأقسام والشعب', account: 'الحسابات', role: 'الأدوار', device: 'الأجهزة', session: 'الجلسات', settings: 'الإعدادات', backup: 'النسخ الاحتياطي', report: 'تصدير التقارير', tx: 'المعاملات', demo: 'البيانات التجريبية' }
const names: Record<string, string> = {
  'access.denied': 'محاولة وصول غير مصرح', 'auth.login': 'تسجيل دخول', 'auth.logout': 'تسجيل خروج', 'auth.admin_reset': 'استرجاع حساب المدير من الخادم', 'auth.password_changed': 'تغيير كلمة المرور', 'account.create': 'إنشاء حساب', 'account.update': 'تعديل حساب', 'account.bulk_create': 'إنشاء حسابات للأقسام', 'account.password_reset': 'إعادة تعيين كلمة مرور',
  'backup.create': 'إنشاء نسخة احتياطية', 'backup.verify': 'فحص نسخة احتياطية', 'backup.drill': 'اختبار استعادة', 'backup.restore': 'استعادة نسخة', 'backup.restore_requested': 'طلب استعادة نسخة', 'demo.create': 'إنشاء بيانات تجريبية', 'demo.purge': 'حذف البيانات التجريبية',
  'device.update': 'تعديل جهاز', 'device.allowed': 'السماح لجهاز', 'device.blocked': 'حظر جهاز', 'device.pending': 'تعليق جهاز', 'report.export': 'تصدير تقرير', 'role.create': 'إنشاء دور', 'role.update': 'تعديل دور', 'role.delete': 'حذف دور', 'session.terminate': 'إنهاء جلسات', 'settings.update': 'تعديل إعداد', 'tx.reopen': 'إعادة فتح معاملة',
  'unit.create': 'إضافة جهة', 'unit.update': 'تعديل جهة', 'unit.disable': 'تعطيل جهة', 'unit.delete': 'حذف جهة',
}

export function AuditPage() {
  const [p, set] = useParams2(), units = useUnits()
  const q = useQuery({ queryKey: ['audit', p], queryFn: () => get<Page<Row>>('/admin/audit' + qs(p)), placeholderData: x => x })
  return (
    <>
      <PageHead title="سجل التدقيق" sub="سجل دائم لا يمكن تعديله أو حذفه من داخل النظام" />
      <div className="filters">
        <select aria-label="نوع العملية" value={p.action ?? ''} onChange={e => set({ action: e.target.value })}><option value="">كل العمليات</option>{Object.entries(groups).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select>
        <select aria-label="الجهة" value={p.unitId ?? ''} onChange={e => set({ unitId: e.target.value })}><option value="">كل الجهات</option>{units.map(u => <option key={u.id} value={u.id}>{u.name}</option>)}</select>
        <label className="inline">من<input type="date" value={p.from ?? ''} onChange={e => set({ from: e.target.value })} /></label><label className="inline">إلى<input type="date" value={p.to ?? ''} onChange={e => set({ to: e.target.value })} /></label>
        <label className="check"><input type="checkbox" checked={p.failed === 'true'} onChange={e => set({ failed: e.target.checked ? 'true' : '' })} />المرفوضة والفاشلة فقط</label>
      </div>
      <Query q={q}>{d => d.items.length === 0 ? <Empty title="لا توجد سجلات مطابقة" /> : <><div className="table-wrap"><table className="table"><thead><tr><th>الوقت</th><th>العملية</th><th>الجهة</th><th>الجهاز</th><th>العنوان</th><th className="col-main">التفاصيل</th></tr></thead><tbody>{d.items.map(r => <tr key={r.id} className={r.success ? '' : 'is-late'}><td className="nowrap">{dateTime(r.at)}</td><td>{names[r.action] ?? r.action}{!r.success && <span className="text-late"> مرفوضة</span>}</td><td>{r.unit ?? 'النظام'}</td><td>{r.device ?? '—'}</td><td dir="ltr">{r.ip ?? '—'}</td><td className="col-main" dir="auto">{r.details}</td></tr>)}</tbody></table></div><Pager {...d} onPage={n => set({ page: String(n) }, true)} /></>}</Query>
    </>
  )
}
