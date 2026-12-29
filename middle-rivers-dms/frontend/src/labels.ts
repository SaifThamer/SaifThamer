import type { Conf, Priority, RecStatus, TxStatus } from './types'

export const txStatus: Record<TxStatus, string> = {
  New: 'جديد', AwaitingReferral: 'بانتظار الإحالة', Referred: 'تمت الإحالة', AwaitingReceipt: 'بانتظار الاستلام', InProgress: 'قيد العمل', AwaitingInfo: 'بانتظار معلومات إضافية',
  Answered: 'تمت الإجابة', Returned: 'أعيد إلى القسم المحيل', Completed: 'مكتمل', Archived: 'مؤرشف',
}
export const recStatus: Record<RecStatus, string> = {
  Queued: 'بانتظار الدور', Sent: 'بانتظار الاستلام', Received: 'مستلمة', InProgress: 'قيد العمل', InfoRequested: 'بانتظار معلومات', Completed: 'منجزة', Returned: 'معادة', Rejected: 'مرفوضة', Cancelled: 'ملغاة',
}
export const priority: Record<Priority, string> = { Normal: 'اعتيادي', High: 'مهم', Urgent: 'عاجل' }
export const conf: Record<Conf, string> = { Normal: 'عادي', Internal: 'داخلي', Secret: 'سري', TopSecret: 'سري للغاية' }
export const confOrder: Conf[] = ['Normal', 'Internal', 'Secret', 'TopSecret']
export const mode = { Single: 'إحالة واحدة', Parallel: 'بالتوازي', Sequential: 'بالتتابع' }

/** يعزل أرقام المعاملات داخل النص العربي كي لا ينقلب ترتيب جزأيها حول الشرطة. */
export const ltr = (s: string) => s.replace(/\d{4}-\d{6,}/g, '\u2066$&\u2069')

const d2 = (n: number) => String(n).padStart(2, '0')
export const date = (s?: string | null) => {
  if (!s) return '—'
  if (/^\d{4}-\d{2}-\d{2}$/.test(s)) return s.replaceAll('-', '/')
  const d = new Date(s)
  return `${d.getFullYear()}/${d2(d.getMonth() + 1)}/${d2(d.getDate())}`
}
export const time = (s: string) => { const d = new Date(s); return `${d2(d.getHours())}:${d2(d.getMinutes())}` }
export const dateTime = (s?: string | null) => (s ? `${date(s)} ${time(s)}` : '—')

const rtf = new Intl.RelativeTimeFormat('ar-u-nu-latn', { numeric: 'auto' })
export function relative(s?: string | null) {
  if (!s) return '—'
  const sec = (new Date(s).getTime() - Date.now()) / 1000
  const a = Math.abs(sec)
  if (a < 45) return 'الآن'
  if (a < 3600) return rtf.format(Math.round(sec / 60), 'minute')
  if (a < 86400) return rtf.format(Math.round(sec / 3600), 'hour')
  if (a < 86400 * 30) return rtf.format(Math.round(sec / 86400), 'day')
  return date(s)
}
export const duration = (h: number) => (h < 1 ? `${Math.round(h * 60)} دقيقة` : h < 48 ? `${+h.toFixed(1)} ساعة` : `${+(h / 24).toFixed(1)} يوم`)
export const clock = (sec: number) => `${d2(Math.floor(sec / 60))}:${d2(Math.floor(sec % 60))}`
export const size = (b: number) => (b < 1024 ? `${b} بايت` : b < 1048576 ? `${(b / 1024).toFixed(0)} ك.ب` : b < 1073741824 ? `${(b / 1048576).toFixed(1)} م.ب` : `${(b / 1073741824).toFixed(1)} غ.ب`)
export const today = () => { const d = new Date(); return `${d.getFullYear()}-${d2(d.getMonth() + 1)}-${d2(d.getDate())}` }
export const daysAgo = (n: number) => { const d = new Date(Date.now() - n * 864e5); return `${d.getFullYear()}-${d2(d.getMonth() + 1)}-${d2(d.getDate())}` }
/** تاريخ ISO ← قيمة حقل datetime-local بالتوقيت المحلي */
export const toLocalInput = (s?: string | null) => { if (!s) return ''; const d = new Date(s); return `${d.getFullYear()}-${d2(d.getMonth() + 1)}-${d2(d.getDate())}T${d2(d.getHours())}:${d2(d.getMinutes())}` }
export const fromLocalInput = (s: string) => (s ? new Date(s).toISOString() : null)
