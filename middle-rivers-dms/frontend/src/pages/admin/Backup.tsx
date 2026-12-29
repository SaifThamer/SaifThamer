import { useQuery, useQueryClient } from '@tanstack/react-query'
import { DatabaseBackup } from 'lucide-react'
import { useState } from 'react'
import { get, post } from '../../api'
import { dateTime, size } from '../../labels'
import { ActionDialog, Alert, Button, Empty, Field, PageHead, Query, useRun, useToast } from '../../ui'

interface Item { id: string; kind: 'Manual' | 'Scheduled' | 'Safety'; status: 'Running' | 'Succeeded' | 'Failed'; fileName: string; size: number; fileCount: number; startedAt: string; verifiedAt: string | null; verifiedOk: boolean | null; drillAt: string | null; drillOk: boolean | null; error: string | null; prunedAt: string | null; hasSecondary: boolean; exists: boolean }
interface Data { items: Item[]; foreign: { fileName: string; size: number; at: string }[]; dir: string; secondaryDir: string; busy: boolean }
const kind = { Manual: 'يدوية', Scheduled: 'تلقائية', Safety: 'نسخة أمان قبل الاستعادة' }

export function BackupPage() {
  const q = useQuery({ queryKey: ['backups'], queryFn: () => get<Data>('/admin/backups'), refetchInterval: x => (x.state.data?.busy ? 3000 : 30_000) }), qc = useQueryClient(), { run, busy } = useRun()
  const [act, setAct] = useState<{ type: 'verify' | 'drill' | 'restore'; fileName: string; foreign?: boolean } | null>(null)
  const refresh = () => qc.invalidateQueries({ queryKey: ['backups'] })
  const buttons = (fileName: string, foreign = false) => <div className="row"><Button onClick={() => setAct({ type: 'verify', fileName, foreign })}>فحص</Button><Button onClick={() => setAct({ type: 'drill', fileName, foreign })}>اختبار استعادة</Button><Button className="text-danger" onClick={() => setAct({ type: 'restore', fileName, foreign })}>استعادة</Button></div>
  return (
    <>
      <PageHead title="النسخ الاحتياطي"><Button kind="primary" icon={<DatabaseBackup size={17} />} busy={busy || q.data?.busy} onClick={() => run(async () => { try { await post('/admin/backups') } finally { refresh() } }, 'أُنشئت النسخة الاحتياطية')}>إنشاء نسخة الآن</Button></PageHead>
      <Query q={q}>{d => (
        <div className="stack">
          {!d.secondaryDir && <Alert kind="warn">لا يوجد مجلد لنسخة منفصلة. تلف قرص الخادم يعني فقدان النظام ونسخه معاً؛ حددوا قرصاً أو جهازاً آخر من الإعدادات.</Alert>}
          <p className="muted">تُحفظ النسخ مشفرة في <bdi dir="ltr">{d.dir}</bdi>{d.secondaryDir && <> ونسخة ثانية في <bdi dir="ltr">{d.secondaryDir}</bdi></>}. احتفظوا بعبارة مرور النسخ خارج الخادم؛ بدونها لا تُفتح النسخ.</p>
          {d.items.length === 0 ? <Empty title="لا توجد نسخ بعد" /> : <div className="table-wrap"><table className="table"><thead><tr><th>التاريخ</th><th>النوع</th><th>الحجم</th><th>النتيجة</th><th>الفحص</th><th>اختبار الاستعادة</th><th /></tr></thead><tbody>{d.items.map(b => (
            <tr key={b.id}><td className="nowrap">{dateTime(b.startedAt)}<small className="muted block" dir="ltr">{b.fileName}</small></td><td>{kind[b.kind]}</td><td className="nowrap">{b.size ? size(b.size) : '—'}</td><td>{b.status === 'Running' ? 'قيد الإنشاء' : b.status === 'Failed' ? <span className="text-late">فشلت: {b.error}</span> : <>ناجحة{b.hasSecondary && <small className="muted block">مع نسخة منفصلة</small>}{b.error && <small className="text-late block">{b.error}</small>}</>}</td>
              <td>{b.verifiedAt ? <span className={b.verifiedOk ? '' : 'text-late'}>{b.verifiedOk ? 'سليمة' : 'تالفة'} <small className="muted block">{dateTime(b.verifiedAt)}</small></span> : '—'}</td><td>{b.drillAt ? <span className={b.drillOk ? '' : 'text-late'}>{b.drillOk ? 'نجح' : 'فشل'} <small className="muted block">{dateTime(b.drillAt)}</small></span> : 'لم يُجرَ'}</td><td>{b.exists ? buttons(b.fileName) : b.prunedAt ? <span className="muted">حُذفت بحسب مدة الاحتفاظ</span> : null}</td></tr>
          ))}</tbody></table></div>}
          {d.foreign.length > 0 && <section className="panel"><h2>نسخ وُضعت يدوياً في المجلد</h2><p className="muted">للاستعادة على خادم بديل انسخوا الملف إلى المجلد أعلاه، ثم أدخلوا عبارة مرور الخادم القديم.</p><ul className="directory">{d.foreign.map(f => <li key={f.fileName}><span className="grow"><bdi dir="ltr">{f.fileName}</bdi><small className="muted block">{dateTime(f.at)} · {size(f.size)}</small></span>{buttons(f.fileName, true)}</li>)}</ul></section>}
        </div>
      )}</Query>
      {act && <BackupAction {...act} onClose={() => { setAct(null); refresh() }} />}
    </>
  )
}

function BackupAction({ type, fileName, foreign, onClose }: { type: 'verify' | 'drill' | 'restore'; fileName: string; foreign?: boolean; onClose: () => void }) {
  const toast = useToast()
  const [passphrase, setPassphrase] = useState('')
  const t = {
    verify: { title: 'فحص سلامة النسخة', text: 'يُفك التشفير وتُطابق بصمة كل ملف.', go: 'فحص' },
    drill: { title: 'اختبار الاستعادة', text: 'تُستعاد النسخة إلى قاعدة مؤقتة ثم تُحذف. لا يتأثر العمل الجاري.', go: 'بدء الاختبار' },
    restore: { title: 'استعادة النسخة', text: <Alert kind="warn">تُستبدل كل بيانات النظام ببيانات هذه النسخة، ويفقد النظام ما سُجل بعدها، وتنتهي جلسات جميع الأقسام. تُؤخذ نسخة أمان من الوضع الحالي أولاً.</Alert>, go: 'استعادة النسخة' },
  }[type]
  return (
    <ActionDialog title={t.title} text={t.text} password={type === 'restore'} label={type === 'restore' ? 'كلمة مرور حسابكم للتأكيد' : undefined} required={type === 'restore'} danger={type === 'restore'} confirmText={t.go} onClose={onClose}
      onRun={async password => {
        const r = await post<{ ok: boolean; error?: string; transactions?: number; files?: number }>('/admin/backups/' + type, { fileName, passphrase: passphrase || null, password })
        if (!r.ok) throw new Error(r.error)
        toast(type === 'verify' ? 'النسخة سليمة' : type === 'drill' ? `نجح الاختبار: ${r.transactions} معاملة و${r.files} ملف` : 'اكتملت الاستعادة')
      }}>
      <p className="muted mono" dir="ltr">{fileName}</p>
      <Field label="عبارة مرور النسخة" required={foreign} hint="اتركوها فارغة إن أُنشئت النسخة على هذا الخادم"><input type="password" autoComplete="off" value={passphrase} onChange={e => setPassphrase(e.target.value)} /></Field>
    </ActionDialog>
  )
}
