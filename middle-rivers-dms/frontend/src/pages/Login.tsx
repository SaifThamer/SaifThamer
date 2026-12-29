import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { ApiError, get, post } from '../api'
import { Alert, Button, Field, useToast } from '../ui'

export function Login() {
  const qc = useQueryClient()
  const org = useQuery({ queryKey: ['public'], queryFn: () => get<{ name: string; system: string; logo: string; version: string }>('/public') }).data
  const [username, setUsername] = useState(localStorage.getItem('dms.username') ?? '')
  const [password, setPassword] = useState('')
  const [device, setDevice] = useState(localStorage.getItem('dms.device') ?? '')
  const [error, setError] = useState<{ code: string; message: string } | null>(null)
  const [busy, setBusy] = useState(false)
  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    setBusy(true); setError(null)
    try {
      localStorage.setItem('dms.username', username); localStorage.setItem('dms.device', device)
      await post('/auth/login', { username, password, deviceName: device, appVersion: org?.version })
      await qc.resetQueries({ queryKey: ['me'] })
    } catch (e) { const x = e as ApiError; setError({ code: x.code, message: x.message }) } finally { setBusy(false) }
  }
  return (
    <div className="login">
      <div className="login-art" aria-hidden>
        <svg viewBox="0 0 400 800" preserveAspectRatio="xMidYMid slice"><path d="M90 -20C90 180 190 200 185 380S70 600 150 820" /><path d="M320 -20C320 160 215 220 225 390S330 590 250 820" /><path d="M185 380C195 400 215 405 225 390" className="canal" /></svg>
      </div>
      <form onSubmit={submit} className="login-card">
        <img src={org?.logo || '/icon.svg'} alt="" />
        <h1>{org?.name ?? 'مديرية الموارد المائية'}</h1>
        <p className="muted">{org?.system}</p>
        <Field label="اسم القسم أو الشعبة" required><input autoFocus={!username} autoComplete="username" value={username} onChange={e => setUsername(e.target.value)} placeholder="قسم الدراسات والتصاميم" required /></Field>
        <Field label="كلمة المرور" required><input autoFocus={!!username} type="password" autoComplete="current-password" value={password} onChange={e => setPassword(e.target.value)} required /></Field>
        <Field label="اسم هذا الجهاز" hint="يظهر لمدير النظام عند أول دخول من الجهاز"><input value={device} onChange={e => setDevice(e.target.value)} maxLength={80} placeholder="حاسبة المدخل" /></Field>
        {error && <Alert kind={error.code === 'device_pending' ? 'warn' : 'error'}>{error.message}{error.code === 'device_pending' && ' بعد الموافقة أعيدوا تسجيل الدخول.'}</Alert>}
        <Button type="submit" kind="primary" busy={busy}>دخول</Button>
      </form>
    </div>
  )
}

export function ChangePassword({ forced, onDone }: { forced?: boolean; onDone?: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const [f, setF] = useState({ current: '', next: '', again: '' })
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (f.next !== f.again) { setError('كلمتا المرور الجديدتان غير متطابقتين'); return }
    setBusy(true); setError('')
    try { await post('/auth/password', { current: f.current, next: f.next }); toast('غُيّرت كلمة المرور'); await qc.resetQueries({ queryKey: ['me'] }); onDone?.() } catch (x) { setError((x as Error).message) } finally { setBusy(false) }
  }
  const form = (
    <form onSubmit={submit} className={forced ? 'login-card' : 'stack'}>
      {forced && <><h1>تغيير كلمة المرور</h1><p className="muted">يجب تعيين كلمة مرور جديدة قبل المتابعة.</p></>}
      <Field label="كلمة المرور الحالية" required><input type="password" autoFocus autoComplete="current-password" value={f.current} onChange={e => setF({ ...f, current: e.target.value })} required /></Field>
      <Field label="كلمة المرور الجديدة" required hint="10 أحرف على الأقل، تتضمن أحرفاً وأرقاماً"><input type="password" autoComplete="new-password" minLength={10} value={f.next} onChange={e => setF({ ...f, next: e.target.value })} required /></Field>
      <Field label="تأكيد كلمة المرور الجديدة" required><input type="password" autoComplete="new-password" value={f.again} onChange={e => setF({ ...f, again: e.target.value })} required /></Field>
      {error && <Alert kind="error">{error}</Alert>}
      <Button type="submit" kind="primary" busy={busy}>حفظ كلمة المرور</Button>
      {forced && <Button kind="quiet" onClick={async () => { await post('/auth/logout'); qc.setQueryData(["me"], null) }}>تسجيل الخروج</Button>}
    </form>
  )
  return forced ? <div className="login solo">{form}</div> : form
}
