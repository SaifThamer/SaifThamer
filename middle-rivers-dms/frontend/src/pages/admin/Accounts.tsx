import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Copy, KeyRound, Pencil, Plus, Printer, Trash2, UserPlus } from 'lucide-react'
import { useState } from 'react'
import { del, get, post, put } from '../../api'
import { relative } from '../../labels'
import { useUnits } from '../../session'
import { ActionDialog, Alert, Button, Dialog, Field, PageHead, Query, Tabs, useRun, useToast } from '../../ui'

interface Account { id: number; unitId: number; unit: string; username: string; isActive: boolean; mustChangePassword: boolean; maxSessions: number; lastLoginAt: string | null; locked: boolean; roles: { id: number; name: string }[]; sessions: number }
interface Role { id: number; code: string; name: string; isSystem: boolean; permissions: string[] }
interface Roles { roles: Role[]; permissions: { code: string; name: string; category: string }[] }
type Cred = { username: string; password: string }

export function AccountsPage() {
  const [tab, setTab] = useState<'accounts' | 'roles'>('accounts')
  const qc = useQueryClient(), { run, busy } = useRun()
  const accounts = useQuery({ queryKey: ['admin-accounts'], queryFn: () => get<Account[]>('/admin/accounts') })
  const roles = useQuery({ queryKey: ['admin-roles'], queryFn: () => get<Roles>('/admin/roles') })
  const refresh = () => { qc.invalidateQueries({ queryKey: ['admin-accounts'] }); qc.invalidateQueries({ queryKey: ['admin-roles'] }) }
  const [edit, setEdit] = useState<Account | 'new' | null>(null)
  const [role, setRole] = useState<Role | 'new' | null>(null)
  const [reset, setReset] = useState<Account | null>(null)
  const [drop, setDrop] = useState<Role | null>(null)
  const [creds, setCreds] = useState<Cred[] | null>(null)
  const missing = () => run(async () => { const r = await post<Cred[]>('/admin/accounts/missing'); if (!r.length) throw new Error('لكل الأقسام والشعب الفعالة حسابات'); setCreds(r); refresh() })
  return (
    <>
      <PageHead title="الحسابات والأدوار" sub="الدخول باسم القسم أو الشعبة، لا بأسماء الموظفين">{tab === 'accounts' ? <><Button icon={<UserPlus size={17} />} busy={busy} onClick={missing}>إنشاء حسابات للأقسام الناقصة</Button><Button kind="primary" icon={<Plus size={17} />} onClick={() => setEdit('new')}>إضافة حساب</Button></> : <Button kind="primary" icon={<Plus size={17} />} onClick={() => setRole('new')}>إضافة دور</Button>}</PageHead>
      <Tabs value={tab} onChange={setTab} items={[{ id: 'accounts', label: 'الحسابات' }, { id: 'roles', label: 'الأدوار والصلاحيات' }]} />
      {tab === 'accounts' ? <Query q={accounts}>{list => <div className="table-wrap"><table className="table"><thead><tr><th>اسم الدخول</th><th>الجهة</th><th>الأدوار</th><th>الجلسات</th><th>آخر دخول</th><th>الحالة</th><th /></tr></thead><tbody>{list.map(a => (
        <tr key={a.id}><td><strong>{a.username}</strong></td><td>{a.unit}</td><td>{a.roles.map(r => r.name).join('، ')}</td><td>{a.sessions} من {a.maxSessions}</td><td className="nowrap">{relative(a.lastLoginAt)}</td><td>{!a.isActive ? <span className="muted">معطل</span> : a.locked ? <span className="text-late">مقفل مؤقتاً</span> : a.mustChangePassword ? 'ينتظر تغيير كلمة المرور' : 'فعال'}</td>
          <td className="nowrap"><Button kind="quiet" icon={<Pencil size={16} />} aria-label={`تعديل ${a.username}`} onClick={() => setEdit(a)} /><Button kind="quiet" icon={<KeyRound size={16} />} aria-label={`إعادة تعيين كلمة مرور ${a.username}`} onClick={() => setReset(a)} /></td></tr>
      ))}</tbody></table></div>}</Query> : <Query q={roles}>{r => <div className="cards">{r.roles.map(x => <section key={x.id} className="panel"><div className="row"><h2 className="grow">{x.name}</h2><Button kind="quiet" icon={<Pencil size={16} />} aria-label={`تعديل ${x.name}`} onClick={() => setRole(x)} />{!x.isSystem && <Button kind="quiet" icon={<Trash2 size={16} />} aria-label={`حذف ${x.name}`} onClick={() => setDrop(x)} />}</div><ul className="plain">{r.permissions.filter(p => x.permissions.includes(p.code)).map(p => <li key={p.code}>{p.name}</li>)}</ul></section>)}</div>}</Query>}
      {edit && roles.data && <AccountForm account={edit === 'new' ? null : edit} roles={roles.data.roles} onClose={() => setEdit(null)} onDone={c => { refresh(); if (c) setCreds([c]) }} />}
      {role && roles.data && <RoleForm role={role === 'new' ? null : role} all={roles.data.permissions} onClose={() => setRole(null)} onDone={refresh} />}
      {reset && <ActionDialog title="إعادة تعيين كلمة المرور" text={<>تُولَّد كلمة مرور مؤقتة لحساب «{reset.username}» وتنتهي جلساته الحالية، ويُطلب تغييرها عند الدخول.</>} confirmText="إعادة التعيين" onClose={() => setReset(null)} onRun={async () => { const r = await post<{ password: string }>(`/admin/accounts/${reset.id}/password`, {}); setCreds([{ username: reset.username, password: r.password }]); refresh() }} />}
      {drop && <ActionDialog title={`حذف الدور «${drop.name}»`} danger confirmText="حذف" onClose={() => setDrop(null)} onRun={async () => { await del('/admin/roles/' + drop.id); refresh() }} />}
      {creds && <Credentials list={creds} onClose={() => setCreds(null)} />}
    </>
  )
}

function Credentials({ list, onClose }: { list: Cred[]; onClose: () => void }) {
  const toast = useToast()
  return (
    <Dialog title="كلمات المرور المؤقتة" onClose={onClose} footer={<><Button kind="primary" onClick={onClose}>سلّمتها، إغلاق</Button><Button icon={<Copy size={16} />} onClick={() => navigator.clipboard.writeText(list.map(c => `${c.username}\t${c.password}`).join('\n')).then(() => toast('نُسخت'), () => toast('المتصفح منع النسخ', 'error'))}>نسخ</Button><Button icon={<Printer size={16} />} onClick={() => window.print()}>طباعة</Button></>}>
      <Alert kind="warn">تُعرض مرة واحدة فقط ولا يحتفظ النظام بنصها. سلّموها إلى كل قسم مباشرة.</Alert>
      <table className="table creds"><thead><tr><th>اسم الدخول</th><th>كلمة المرور</th></tr></thead><tbody>{list.map(c => <tr key={c.username}><td>{c.username}</td><td><code dir="ltr">{c.password}</code></td></tr>)}</tbody></table>
    </Dialog>
  )
}

function AccountForm({ account, roles, onClose, onDone }: { account: Account | null; roles: Role[]; onClose: () => void; onDone: (c?: Cred) => void }) {
  const units = useUnits(), toast = useToast()
  const [f, setF] = useState({ unitId: account?.unitId ?? 0, username: account?.username ?? '', password: '', roleIds: account?.roles.map(r => r.id) ?? roles.filter(r => r.code === 'unit').map(r => r.id), maxSessions: account?.maxSessions ?? 10, isActive: account?.isActive ?? true })
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const save = async (e: React.FormEvent) => {
    e.preventDefault(); setBusy(true); setError('')
    try { const r = await (account ? put('/admin/accounts/' + account.id, f) : post<{ password: string | null }>('/admin/accounts', f)); toast('حُفظ الحساب'); onDone(r.password ? { username: f.username, password: r.password } : undefined); onClose() } catch (x) { setError((x as Error).message) } finally { setBusy(false) }
  }
  return (
    <Dialog title={account ? `تعديل حساب ${account.username}` : 'إضافة حساب'} onClose={onClose} footer={<><Button kind="primary" type="submit" form="account" busy={busy}>حفظ</Button>{error && <Alert kind="error">{error}</Alert>}</>}>
      <form id="account" className="form-grid" onSubmit={save}>
        <Field label="القسم أو الشعبة" required><select required value={f.unitId || ''} onChange={e => { const u = units.find(x => x.id === +e.target.value); setF({ ...f, unitId: +e.target.value, username: f.username || u?.name || '' }) }}><option value="">اختاروا الجهة</option>{units.map(u => <option key={u.id} value={u.id}>{u.name}</option>)}</select></Field>
        <Field label="اسم الدخول" required><input required value={f.username} onChange={e => setF({ ...f, username: e.target.value })} /></Field>
        {!account && <Field label="كلمة مرور مؤقتة" hint="اتركوها فارغة ليولدها النظام"><input type="password" autoComplete="new-password" value={f.password} onChange={e => setF({ ...f, password: e.target.value })} /></Field>}
        <Field label="أقصى عدد جلسات متزامنة"><input type="number" min={1} max={200} value={f.maxSessions} onChange={e => setF({ ...f, maxSessions: +e.target.value })} /></Field>
        <fieldset className="picks wide"><legend className="field-label">الأدوار</legend>{roles.map(r => <label key={r.id} className="check"><input type="checkbox" checked={f.roleIds.includes(r.id)} onChange={e => setF({ ...f, roleIds: e.target.checked ? [...f.roleIds, r.id] : f.roleIds.filter(i => i !== r.id) })} />{r.name}</label>)}</fieldset>
        {account && <label className="check"><input type="checkbox" checked={f.isActive} onChange={e => setF({ ...f, isActive: e.target.checked })} />الحساب فعال</label>}
      </form>
    </Dialog>
  )
}

function RoleForm({ role, all, onClose, onDone }: { role: Role | null; all: Roles['permissions']; onClose: () => void; onDone: () => void }) {
  const [name, setName] = useState(role?.name ?? '')
  const [perms, setPerms] = useState(role?.permissions ?? [])
  const { busy, run } = useRun()
  const save = async (e: React.FormEvent) => { e.preventDefault(); if (await run(() => (role ? put('/admin/roles/' + role.id, { name, permissions: perms }) : post('/admin/roles', { name, permissions: perms })), 'حُفظ الدور')) { onDone(); onClose() } }
  return (
    <Dialog title={role ? 'تعديل الدور' : 'إضافة دور'} onClose={onClose} footer={<Button kind="primary" type="submit" form="role" busy={busy}>حفظ</Button>}>
      <form id="role" className="stack" onSubmit={save}>
        <Field label="اسم الدور" required><input required value={name} onChange={e => setName(e.target.value)} /></Field>
        {[...new Set(all.map(p => p.category))].map(c => <fieldset key={c} className="picks"><legend className="field-label">{c}</legend>{all.filter(p => p.category === c).map(p => <label key={p.code} className="check"><input type="checkbox" checked={perms.includes(p.code)} onChange={e => setPerms(e.target.checked ? [...perms, p.code] : perms.filter(x => x !== p.code))} />{p.name}</label>)}</fieldset>)}
      </form>
    </Dialog>
  )
}
