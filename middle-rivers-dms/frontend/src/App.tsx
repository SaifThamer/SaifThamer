import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Archive, Bell, BellOff, BookDown, BookUp, Building2, ChartColumn, ClipboardList, Database, Gauge, HeartPulse, KeyRound, LogOut, Map, Menu, MessageSquare, Monitor, Moon, Phone, ScrollText, Search, Settings, Sun, Users, Volume2, X } from 'lucide-react'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { NavLink, Navigate, Route, Routes, useLocation, useNavigate } from 'react-router-dom'
import { get, post } from './api'
import { CallProvider } from './calls'
import { ltr, relative } from './labels'
import { AuditPage } from './pages/admin/Audit'
import { AccountsPage } from './pages/admin/Accounts'
import { BackupPage } from './pages/admin/Backup'
import { DevicesPage } from './pages/admin/Devices'
import { HealthPage } from './pages/admin/Health'
import { SettingsPage } from './pages/admin/Settings'
import { UnitsPage } from './pages/admin/Units'
import { BooksPage } from './pages/Books'
import { CallsPage } from './pages/Calls'
import { ChatPage } from './pages/Chat'
import { Dashboard } from './pages/Dashboard'
import { GisPage } from './pages/Gis'
import { ChangePassword, Login } from './pages/Login'
import { ReferralsPage } from './pages/Referrals'
import { ReportsPage } from './pages/Reports'
import { SearchPage } from './pages/Search'
import { TxPage } from './pages/Transaction'
import { RealtimeProvider, useRt } from './realtime'
import { SessionProvider, signOut, useCan, useMe, useMeQuery } from './session'
import { applyTheme, currentTheme } from './theme'
import type { Conversation, Notice } from './types'
import { Button, Dialog, Empty, Loading, MoreMenu, PriorityTag, useRun, useStored } from './ui'

export function App() {
  const me = useMeQuery()
  if (me.isPending) return <div className="center"><Loading />{me.failureCount > 0 && <p className="muted">تعذر الوصول إلى الخادم، تجري إعادة المحاولة</p>}</div>
  if (me.error) return <div className="center"><Empty title={me.error.message}><Button onClick={() => me.refetch()}>إعادة المحاولة</Button></Empty></div>
  if (!me.data) return <Login />
  return (
    <SessionProvider me={me.data}>
      {me.data.mustChangePassword ? <ChangePassword forced /> : <RealtimeProvider><CallProvider><Shell /></CallProvider></RealtimeProvider>}
    </SessionProvider>
  )
}

const item = (to: string, icon: ReactNode, label: string, count?: number, urgent?: boolean) => (
  <NavLink key={to} to={to} end={to === '/'}>{icon}<span>{label}</span>{!!count && <b className={`count ${urgent ? 'count-hot' : ''}`}>{count}</b>}</NavLink>
)

function Shell() {
  const me = useMe(), can = useCan(), rt = useRt(), nav = useNavigate(), loc = useLocation()
  const qc = useQueryClient()
  const { run } = useRun()
  const [menu, setMenu] = useState(false)
  const [theme, setTheme] = useState(currentTheme())
  const [password, setPassword] = useState(false)
  useEffect(() => setMenu(false), [loc.pathname])
  const daily = can('tx.create') || can('tx.refer') || can('book.outgoing')
  const tasks = useQuery({ queryKey: ['referrals', 'pending'], queryFn: () => get<{ total: number }>('/referrals?status=Sent&size=1'), enabled: daily }).data?.total
  const chats = useQuery({ queryKey: ['conversations'], queryFn: () => get<Conversation[]>('/conversations'), enabled: can('chat.use') }).data
  const unread = chats?.reduce((s, c) => s + c.unread, 0)
  const s = { size: 18, 'aria-hidden': true } as const
  const [more, setMore] = useStored('dms-nav-more')
  const toggleTheme = () => { const t = theme === 'dark' ? 'light' : 'dark'; applyTheme(t, true); setTheme(t) }
  const logout = () => run(async () => { await post('/auth/logout'); signOut(qc); nav('/') })
  const admin = [
    can('admin.units') && item('/admin/units', <Building2 {...s} />, 'الأقسام والشعب'), can('admin.accounts') && item('/admin/accounts', <Users {...s} />, 'الحسابات والأدوار'),
    can('admin.devices') && item('/admin/devices', <Monitor {...s} />, 'الأجهزة والجلسات'), can('admin.backup') && item('/admin/backup', <Database {...s} />, 'النسخ الاحتياطي'),
    can('admin.monitor') && item('/admin/health', <HeartPulse {...s} />, 'مراقبة الخادم'), can('admin.audit') && item('/admin/audit', <ScrollText {...s} />, 'سجل التدقيق'), can('admin.settings') && item('/admin/settings', <Settings {...s} />, 'الإعدادات'),
  ].filter(Boolean)
  const extra = [
    daily && item('/search', <Search {...s} />, 'البحث المركزي'), daily && item('/archive', <Archive {...s} />, 'الأرشيف'), daily && item('/gis', <Map {...s} />, 'الإحداثيات والخرائط'),
    can('call.use') && me.callsEnabled && item('/calls', <Phone {...s} />, 'المكالمات'), (can('reports.own') || can('reports.all')) && item('/reports', <ChartColumn {...s} />, 'التقارير'),
  ].filter(Boolean)
  const inExtra = ['/search', '/archive', '/gis', '/calls', '/reports'].some(p => loc.pathname.startsWith(p))
  return (
    <div className="shell">
      <aside className={`side ${menu ? 'open' : ''}`}>
        <div className="brand"><img src={me.org.logo || '/icon.svg'} alt="" /><div><strong>{me.org.name}</strong><small>{me.org.system}</small></div></div>
        <nav>
          {item('/', <Gauge {...s} />, 'لوحة المتابعة')}
          {daily && <>
            {item('/incoming', <BookDown {...s} />, 'الوارد')}{item('/outgoing', <BookUp {...s} />, 'الصادر')}{item('/referrals', <ClipboardList {...s} />, 'الإحالات الداخلية', tasks, true)}
          </>}
          {can('chat.use') && item('/chat', <MessageSquare {...s} />, 'المحادثات', unread)}
          {daily && extra.length > 0 ? <details open={more || inExtra}><summary onClick={e => { e.preventDefault(); if (!inExtra) setMore(!more) }}>المزيد</summary>{extra}</details> : extra}
          {admin.length > 0 && <><h3>إدارة النظام</h3>{admin}</>}
        </nav>
        <footer>الإصدار {me.version}</footer>
      </aside>
      {menu && <div className="scrim" onClick={() => setMenu(false)} />}
      <div className="main">
        <header className="top">
          <Button kind="quiet" className="menu-btn" icon={<Menu size={20} />} aria-label="القائمة" onClick={() => setMenu(true)} />
          <div className="top-unit"><strong>{me.unit.name}</strong><span className="tag" dir="ltr">{me.unit.code}</span></div>
          <span className={`server ${rt.state}`} title={`${me.device} — ${me.ip}`}><i />{{ online: 'متصل بالخادم', offline: 'انقطع الاتصال', connecting: 'جارٍ الاتصال' }[rt.state]}</span>
          <span className="grow" />
          {daily && <form className="quick" onSubmit={e => { e.preventDefault(); nav('/search?q=' + encodeURIComponent(new FormData(e.currentTarget).get('q') as string)) }}><Search size={16} aria-hidden /><input name="q" type="search" placeholder="رقم كتاب، موضوع، جهة" aria-label="بحث سريع" /></form>}
          <NoticeMenu />
          <MoreMenu kind="quiet" label="الحساب">
            <Button kind="quiet" icon={rt.sound ? <BellOff size={18} /> : <Volume2 size={18} />} onClick={() => rt.setSound(!rt.sound)}>{rt.sound ? 'إيقاف التنبيه الصوتي' : 'تشغيل التنبيه الصوتي'}</Button>
            <Button kind="quiet" icon={theme === 'dark' ? <Sun size={18} /> : <Moon size={18} />} onClick={toggleTheme}>{theme === 'dark' ? 'الوضع الفاتح' : 'الوضع الداكن'}</Button>
            <Button kind="quiet" icon={<KeyRound size={18} />} onClick={() => setPassword(true)}>تغيير كلمة المرور</Button>
            <Button kind="quiet" icon={<LogOut size={18} />} onClick={logout}>تسجيل الخروج</Button>
          </MoreMenu>
        </header>
        {rt.state === 'offline' && <div className="offline" role="alert">انقطع الاتصال بالخادم. تجري إعادة الاتصال تلقائياً، ولن يضيع ما أرسلتموه. إن استمر الانقطاع فأبلغوا مدير النظام أن الخادم أو الشبكة متوقفة.</div>}
        <main>
          <Routes>
            <Route path="/" element={<Dashboard />} />
            <Route path="/incoming" element={<BooksPage key="in" direction="Incoming" />} />
            <Route path="/outgoing" element={<BooksPage key="out" direction="Outgoing" />} />
            <Route path="/archive" element={<BooksPage key="arc" archive />} />
            <Route path="/referrals" element={<ReferralsPage />} />
            <Route path="/tx/:id" element={<TxPage />} />
            <Route path="/search" element={<SearchPage />} />
            <Route path="/gis" element={<GisPage />} />
            <Route path="/chat/:id?" element={<ChatPage />} />
            <Route path="/calls" element={<CallsPage />} />
            <Route path="/reports" element={<ReportsPage />} />
            <Route path="/admin/units" element={<UnitsPage />} />
            <Route path="/admin/accounts" element={<AccountsPage />} />
            <Route path="/admin/devices" element={<DevicesPage />} />
            <Route path="/admin/backup" element={<BackupPage />} />
            <Route path="/admin/health" element={<HealthPage />} />
            <Route path="/admin/audit" element={<AuditPage />} />
            <Route path="/admin/settings" element={<SettingsPage />} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        </main>
      </div>
      <div className="live" aria-live="polite">{rt.live[0] && <LiveNotice key={rt.live[0].id} n={rt.live[0]} more={rt.live.length - 1} />}</div>
      {password && <Dialog title="تغيير كلمة المرور" size="sm" onClose={() => setPassword(false)}><ChangePassword onDone={() => setPassword(false)} /></Dialog>}
    </div>
  )
}

const target = (n: Notice) => (n.transactionId ? `/tx/${n.transactionId}` : n.type === 'DevicePending' ? '/admin/devices' : n.type === 'MissedCall' ? '/calls' : n.type === 'BackupFailed' ? '/admin/backup' : n.type === 'System' ? '/admin/health' : null)

/** بطاقة واحدة للأحدث كي لا تتراكم فوق القائمة؛ والبقية في جرس الإشعارات. */
function LiveNotice({ n, more }: { n: Notice; more: number }) {
  const { dismiss } = useRt()
  const nav = useNavigate()
  useEffect(() => { const t = setTimeout(() => dismiss(n.id), n.priority === 'Urgent' ? 30_000 : 12_000); return () => clearTimeout(t) }, [n, dismiss])
  const to = target(n)
  return (
    <article className={`live-card p-${n.priority}`}>
      <div className="row"><strong className="grow">{ltr(n.title)}</strong><Button kind="quiet" icon={<X size={16} />} aria-label="إخفاء" onClick={() => dismiss(n.id)} /></div>
      <p>{ltr(n.body)}</p>
      <div className="row"><small className="muted grow">{more > 0 ? `و${more} إشعار آخر` : relative(n.createdAt)}</small><PriorityTag value={n.priority} />{to && <Button kind="primary" onClick={() => { dismiss(n.id); post('/notifications/read', { id: n.id }).catch(() => {}); nav(to) }}>فتح</Button>}</div>
    </article>
  )
}

function NoticeMenu() {
  const [open, setOpen] = useState(false)
  const nav = useNavigate()
  const box = useRef<HTMLDivElement>(null)
  const q = useQuery({ queryKey: ['notifications'], queryFn: () => get<{ items: Notice[]; unread: number }>('/notifications?size=40') })
  const unread = q.data?.unread ?? 0
  useEffect(() => { document.title = (unread ? `(${unread}) ` : '') + 'منظومة المراسلات والإحالات' }, [unread])
  useEffect(() => {
    if (!open) return
    const f = (e: Event) => { if (e instanceof KeyboardEvent ? e.key === 'Escape' : !box.current?.contains(e.target as Node)) setOpen(false) }
    document.addEventListener('pointerdown', f); document.addEventListener('keydown', f)
    return () => { document.removeEventListener('pointerdown', f); document.removeEventListener('keydown', f) }
  }, [open])
  return (
    <div className="notice-menu" ref={box}>
      <Button kind="quiet" icon={<Bell size={18} />} aria-label={`الإشعارات (${unread} غير مقروء)`} aria-expanded={open} onClick={() => setOpen(!open)} />{unread > 0 && <b className="dot-count">{unread > 99 ? '99+' : unread}</b>}
      {open && (
        <div className="popover">
          <header className="row"><strong className="grow">الإشعارات</strong>{unread > 0 && <Button kind="quiet" onClick={() => post('/notifications/read', { id: 0 })}>تعليم الكل كمقروء</Button>}</header>
          <div className="notice-list">
            {q.data?.items.map(n => (
              <button key={n.id} className={n.readAt ? '' : 'unread'} onClick={() => { if (!n.readAt) post('/notifications/read', { id: n.id }).catch(() => {}); const t = target(n); if (t) { nav(t); setOpen(false) } }}>
                <strong>{ltr(n.title)}</strong><span>{ltr(n.body)}</span><small className="muted">{relative(n.createdAt)}</small>
              </button>
            ))}
            {q.data?.items.length === 0 && <Empty title="لا توجد إشعارات" />}
          </div>
        </div>
      )}
    </div>
  )
}
