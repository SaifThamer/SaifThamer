import { useQuery } from '@tanstack/react-query'
import { get } from '../../api'
import { date, dateTime, relative } from '../../labels'
import { Alert, PageHead, Query } from '../../ui'

interface Report {
  at: string; startedAt: string; memoryMb: number; machine: string; os: string; connections: number; onlineUnits: number
  database: { ok: boolean; error: string | null; latencyMs: number; sizeMb: number; connections: number; version: string }; disk: { freeGb: number; totalGb: number; minGb: number; ok: boolean }
  certificate: { expires: string | null; ok: boolean }
  storage: { files: number; sizeMb: number }; backup: { fileName: string | null; at: string | null; ok: boolean; secondary: boolean }; jobs: { name: string; lastRun: string; ok: boolean; error: string | null }[]
}

export function HealthPage() {
  const q = useQuery({ queryKey: ['health'], queryFn: () => get<Report>('/admin/health'), refetchInterval: 10_000 })
  return (
    <>
      <PageHead title="مراقبة الخادم" sub="تتحدث كل 10 ثوانٍ" />
      <Query q={q}>{r => {
        const problems = [!r.database.ok && `قاعدة البيانات: ${r.database.error}`, !r.disk.ok && `المساحة الحرة ${r.disk.freeGb} غ.ب أقل من الحد ${r.disk.minGb} غ.ب`, !r.backup.ok && 'لا توجد نسخة احتياطية ناجحة خلال آخر 48 ساعة', !r.backup.secondary && 'لا توجد نسخة احتياطية منفصلة عن قرص الخادم', !r.certificate.ok && `شهادة الخادم تنتهي في ${date(r.certificate.expires!)}؛ شغّلوا ملف التثبيت DMS-Setup على الخادم لتجديدها`, ...r.jobs.filter(j => !j.ok).map(j => `${j.name}: ${j.error}`)].filter(Boolean)
        const row = (k: string, v: React.ReactNode) => <div><dt>{k}</dt><dd>{v}</dd></div>
        return (
          <div className="stack">
            {problems.length === 0 ? <Alert kind="ok">الخادم وقاعدة البيانات والتخزين والنسخ الاحتياطي تعمل بصورة سليمة.</Alert> : <Alert kind="warn"><ul className="plain">{problems.map(p => <li key={String(p)}>{p}</li>)}</ul></Alert>}
            <div className="cols">
              <section className="panel"><h2>الخادم</h2><dl className="facts">{row('الجهاز', <bdi>{r.machine}</bdi>)}{row('نظام التشغيل', <bdi>{r.os}</bdi>)}{row('يعمل منذ', relative(r.startedAt))}{row('الذاكرة', `${r.memoryMb} م.ب`)}{row('الأجهزة المتصلة', r.connections)}{row('الأقسام المتصلة', r.onlineUnits)}</dl></section>
              <section className="panel"><h2>قاعدة البيانات</h2><dl className="facts">{row('الحالة', r.database.ok ? 'تعمل' : <span className="text-late">متوقفة</span>)}{row('زمن الاستجابة', `${r.database.latencyMs} م.ث`)}{row('الحجم', `${r.database.sizeMb} م.ب`)}{row('الاتصالات', r.database.connections)}{row('الإصدار', <bdi>PostgreSQL {r.database.version}</bdi>)}</dl></section>
              <section className="panel"><h2>التخزين</h2><meter min={0} max={r.disk.totalGb} low={r.disk.minGb} value={r.disk.freeGb} aria-label="المساحة الحرة" /><dl className="facts">{row('المساحة الحرة', `${r.disk.freeGb} من ${r.disk.totalGb} غ.ب`)}{row('الملفات', `${r.storage.files} ملف`)}{row('حجم الملفات', `${r.storage.sizeMb} م.ب`)}{row('آخر نسخة احتياطية', r.backup.at ? dateTime(r.backup.at) : 'لا توجد')}</dl></section>
              <section className="panel"><h2>المهام الدورية</h2><ul className="directory">{r.jobs.map(j => <li key={j.name}><span className="grow">{j.name}</span><span className={j.ok ? 'muted' : 'text-late'}>{j.ok ? relative(j.lastRun) : 'فشلت'}</span></li>)}</ul></section>
            </div>
          </div>
        )
      }}</Query>
    </>
  )
}
