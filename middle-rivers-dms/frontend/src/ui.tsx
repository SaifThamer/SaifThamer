import { AlertTriangle, CheckCircle2, ChevronDown, ChevronLeft, ChevronRight, Info, LoaderCircle, X } from 'lucide-react'
import { createContext, useCallback, useContext, useEffect, useId, useRef, useState, type ButtonHTMLAttributes, type ReactNode } from 'react'
import { conf, ltr, priority, recStatus, txStatus } from './labels'
import type { Conf, Priority, RecStatus, TxStatus } from './types'

export function Button({ kind = 'plain', busy, icon, children, className = '', ...p }: ButtonHTMLAttributes<HTMLButtonElement> & { kind?: 'plain' | 'primary' | 'danger' | 'quiet'; busy?: boolean; icon?: ReactNode }) {
  return (
    <button type="button" {...p} disabled={p.disabled || busy} className={`btn btn-${kind} ${!children ? 'btn-icon' : ''} ${className}`}>
      {busy ? <LoaderCircle className="spin" size={16} /> : icon}
      {children}
    </button>
  )
}

export function Field({ label, hint, error, required, wide, children }: { label: string; hint?: ReactNode; error?: string; required?: boolean; wide?: boolean; children: ReactNode }) {
  return (
    <label className={`field ${wide ? 'wide' : ''}`}>
      <span className="field-label">{label}{required && <b className="req" aria-hidden> *</b>}</span>
      {children}
      {error ? <span className="field-error">{error}</span> : hint && <span className="field-hint">{hint}</span>}
    </label>
  )
}

export function Dialog({ title, onClose, children, footer, size = 'md', dirty }: { title: ReactNode; onClose: () => void; children: ReactNode; footer?: ReactNode; size?: 'sm' | 'md' | 'lg' | 'xl'; dirty?: boolean }) {
  const ref = useRef<HTMLDialogElement>(null)
  const id = useId()
  const [confirm, setConfirm] = useState(false)
  useEffect(() => { ref.current?.showModal() }, [])
  const close = () => (dirty ? setConfirm(true) : onClose())
  return (
    <dialog ref={ref} className={`dialog dialog-${size}`} aria-labelledby={id} onCancel={e => { e.preventDefault(); if (e.target === e.currentTarget) close() }}>
      <header className="dialog-head"><h2 id={id}>{title}</h2><Button kind="quiet" icon={<X size={18} />} onClick={close} aria-label="إغلاق" /></header>
      <div className="dialog-body">{children}</div>
      {confirm
        ? <footer className="dialog-foot warn"><span>لديكم بيانات لم تُحفظ. هل تتجاهلونها؟</span><Button kind="danger" onClick={onClose}>تجاهل البيانات</Button><Button onClick={() => setConfirm(false)}>متابعة التحرير</Button></footer>
        : footer && <footer className="dialog-foot">{footer}</footer>}
    </dialog>
  )
}

/** نافذة إجراء موحدة: تأكيد مع حقل نص اختياري أو إلزامي، وتبقى مفتوحة عند الخطأ. */
export function ActionDialog({ title, text, label, required, confirmText, danger, password, onRun, onClose, children }: {
  title: string; text?: ReactNode; label?: string; required?: boolean; confirmText: string; danger?: boolean; password?: boolean; onRun: (value: string) => Promise<unknown>; onClose: () => void; children?: ReactNode
}) {
  const [value, setValue] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const run = async () => {
    if (required && !value.trim()) { setError(`الحقل «${label}» مطلوب`); return }
    setBusy(true); setError('')
    try { await onRun(value); onClose() } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }
  return (
    <Dialog title={title} onClose={onClose} size="sm" dirty={!password && !!value.trim()} footer={<><Button kind={danger ? 'danger' : 'primary'} busy={busy} onClick={run}>{confirmText}</Button><Button onClick={onClose}>رجوع</Button></>}>
      {text && <p className="dialog-text">{text}</p>}
      {label && <Field label={label} required={required} error={error}>{password ? <input type="password" autoFocus value={value} onChange={e => setValue(e.target.value)} onKeyDown={e => e.key === 'Enter' && run()} /> : <textarea autoFocus rows={4} value={value} onChange={e => setValue(e.target.value)} />}</Field>}
      {children}
      {error && !label && <Alert kind="error">{error}</Alert>}
    </Dialog>
  )
}

export function Alert({ kind = 'info', children }: { kind?: 'info' | 'error' | 'warn' | 'ok'; children: ReactNode }) {
  const I = { info: Info, error: AlertTriangle, warn: AlertTriangle, ok: CheckCircle2 }[kind]
  return <div className={`alert alert-${kind}`} role={kind === 'error' ? 'alert' : undefined}><I size={18} /><div>{children}</div></div>
}

export const TxBadge = ({ status, late }: { status: TxStatus; late?: boolean }) => (
  <span className="badges"><span className={`badge st-${status}`}>{txStatus[status]}</span>{late && <span className="badge st-Late">متأخر</span>}</span>
)
export const RecBadge = ({ status, late }: { status: RecStatus; late?: boolean }) => (
  <span className="badges"><span className={`badge rs-${status}`}>{recStatus[status]}</span>{late && <span className="badge st-Late">متأخر</span>}</span>
)
export const PriorityTag = ({ value }: { value: Priority }) => (value === 'Normal' ? <span className="muted">{priority[value]}</span> : <span className={`prio prio-${value}`}>{priority[value]}</span>)
export const ConfTag = ({ value, always }: { value: Conf; always?: boolean }) => (value === 'Normal' && !always ? null : <span className={`conf conf-${value}`}>{conf[value]}</span>)

export const Loading = () => <div className="loading"><LoaderCircle className="spin" size={22} /><span>جارٍ التحميل</span></div>
export function Empty({ title, children }: { title: string; children?: ReactNode }) { return <div className="empty"><strong>{title}</strong>{children && <div>{children}</div>}</div> }

/** يعرض حالة التحميل أو الخطأ قبل عرض البيانات. */
/** أثناء تغيير الفلتر أو الصفحة تبقى النتيجة السابقة ظاهرة لكنها باهتة ولا تُضغط، كي لا يُفتح صف غير المقصود. */
export function Query<T>({ q, children }: { q: { data?: T; error: Error | null; isPending: boolean; isPlaceholderData?: boolean; refetch: () => unknown }; children: (d: T) => ReactNode }) {
  if (q.data !== undefined) return <div className={q.isPlaceholderData ? 'result stale' : 'result'} aria-busy={q.isPlaceholderData}>{children(q.data)}</div>
  if (q.error) return <div className="empty"><strong>{q.error.message}</strong><Button onClick={() => q.refetch()}>إعادة المحاولة</Button></div>
  return <Loading />
}

export function Pager({ page, size, total, onPage }: { page: number; size: number; total: number; onPage: (p: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / size))
  if (total === 0) return null
  return (
    <nav className="pager" aria-label="الصفحات">
      <span>{(page - 1) * size + 1}–{Math.min(total, page * size)} من {total}</span>
      <Button kind="quiet" icon={<ChevronRight size={18} />} disabled={page <= 1} onClick={() => onPage(page - 1)} aria-label="الصفحة السابقة" />
      <span>{page} / {pages}</span>
      <Button kind="quiet" icon={<ChevronLeft size={18} />} disabled={page >= pages} onClick={() => onPage(page + 1)} aria-label="الصفحة التالية" />
    </nav>
  )
}

export function Tabs<T extends string>({ value, onChange, items }: { value: T; onChange: (v: T) => void; items: { id: T; label: ReactNode; count?: number }[] }) {
  return (
    <div className="tabs" role="tablist">
      {items.map(i => <button key={i.id} role="tab" aria-selected={i.id === value} onClick={() => onChange(i.id)}>{i.label}{!!i.count && <span className="count">{i.count}</span>}</button>)}
    </div>
  )
}

export const PageHead = ({ title, children, sub }: { title: ReactNode; children?: ReactNode; sub?: ReactNode }) => (
  <header className="page-head"><div><h1>{title}</h1>{sub && <p>{sub}</p>}</div>{children && <div className="page-actions">{children}</div>}</header>
)

// ───── التنبيهات العابرة ─────

type Toast = { id: number; kind: 'ok' | 'error'; text: string }
const ToastCtx = createContext<(text: string, kind?: Toast['kind']) => void>(() => {})
export const useToast = () => useContext(ToastCtx)

export function ToastProvider({ children }: { children: ReactNode }) {
  const [list, setList] = useState<Toast[]>([])
  const add = useCallback((text: string, kind: Toast['kind'] = 'ok') => {
    const id = Math.random()
    setList(l => [...l, { id, kind, text }])
    setTimeout(() => setList(l => l.filter(t => t.id !== id)), kind === 'ok' ? 3500 : 7000)
  }, [])
  // طبقة علوية تُعاد إظهارها مع كل تنبيه كي تعلو على النوافذ المفتوحة
  const layer = useRef<HTMLDivElement>(null)
  useEffect(() => { layer.current?.hidePopover(); if (list.length) layer.current?.showPopover() }, [list])
  return <ToastCtx.Provider value={add}>{children}<div ref={layer} popover="manual" className="toasts" role="status">{list.map(t => <Alert key={t.id} kind={t.kind}>{ltr(t.text)}</Alert>)}</div></ToastCtx.Provider>
}

/** ينفذ عملية مع حالة انشغال ورسالة نجاح أو خطأ. */
export function useRun() {
  const toast = useToast()
  const [busy, setBusy] = useState(false)
  const run = async (f: () => Promise<unknown>, ok?: string) => {
    setBusy(true)
    try { await f(); if (ok) toast(ok); return true } catch (e) { toast((e as Error).message, 'error'); return false } finally { setBusy(false) }
  }
  return { busy, run }
}

/** اختيار عرض يُحفظ على هذا الجهاز. */
export function useStored(key: string, initial = false) {
  const [v, setV] = useState(() => { const s = localStorage.getItem(key); return s === null ? initial : s === '1' })
  return [v, (n: boolean) => { localStorage.setItem(key, n ? '1' : '0'); setV(n) }] as const
}

/** خانات غير لازمة في العمل المعتاد. تُفتح وحدها إن كانت إحداها غير صحيحة كي لا يتوقف الحفظ بلا سبب ظاهر. */
export const MoreFields = ({ title = 'خيارات إضافية', hint, children }: { title?: string; hint?: string; children: ReactNode }) => (
  <details className="wide more-fields" onInvalidCapture={e => { e.currentTarget.open = true }}><summary>{title}{hint && <small className="muted"> {hint}</small>}</summary><div className="form-grid">{children}</div></details>
)

/** زر يفتح قائمة الإجراءات الأقل استعمالاً. */
export function MoreMenu({ label, icon, kind, children }: { label: string; icon?: ReactNode; kind?: 'plain' | 'quiet'; children: ReactNode }) {
  const [open, setOpen] = useState(false)
  const [fromStart, setFromStart] = useState(false)
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (!open) return
    const f = (e: Event) => { if (e instanceof KeyboardEvent ? e.key === 'Escape' : !box.current?.contains(e.target as Node)) setOpen(false) }
    document.addEventListener('pointerdown', f); document.addEventListener('keydown', f)
    return () => { document.removeEventListener('pointerdown', f); document.removeEventListener('keydown', f) }
  }, [open])
  return (
    <div className="more-menu" ref={box}>
      <Button kind={kind} icon={icon} aria-expanded={open} onClick={() => { setFromStart(box.current!.getBoundingClientRect().left + 240 > innerWidth); setOpen(!open) }}>{label}<ChevronDown size={15} aria-hidden /></Button>
      {open && <div className={`more-list ${fromStart ? 'from-start' : ''}`} onClick={() => setOpen(false)}>{children}</div>}
    </div>
  )
}
