import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Pencil, Plus, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { del, get, post, put } from '../../api'
import { conf } from '../../labels'
import type { Conf } from '../../types'
import { ActionDialog, Alert, Button, Dialog, Field, PageHead, Query, useToast } from '../../ui'
import { ConfSelect } from '../BookForms'

export interface AdminUnit { id: number; kind: 'Department' | 'Section'; parentId: number | null; parent: string | null; name: string; code: string; description: string | null; manager: string | null; clearance: Conf; isHost: boolean; isActive: boolean; accounts: number; transactions: number; openTasks: number }

export function UnitsPage() {
  const q = useQuery({ queryKey: ['admin-units'], queryFn: () => get<AdminUnit[]>('/admin/units') }), qc = useQueryClient()
  const [edit, setEdit] = useState<Partial<AdminUnit> | null>(null)
  const [remove, setRemove] = useState<AdminUnit | null>(null)
  const refresh = () => { qc.invalidateQueries({ queryKey: ['admin-units'] }); qc.invalidateQueries({ queryKey: ['directory'] }) }
  return (
    <>
      <PageHead title="الأقسام والشعب"><Button kind="primary" icon={<Plus size={17} />} onClick={() => setEdit({ kind: 'Department', clearance: 'Internal', isActive: true })}>إضافة قسم أو شعبة</Button></PageHead>
      <Query q={q}>{list => <div className="table-wrap"><table className="table"><thead><tr><th>الاسم</th><th>الرمز</th><th>النوع</th><th>المسؤول</th><th>تخويل السرية</th><th>الحسابات</th><th>المعاملات</th><th>المهام المفتوحة</th><th>الحالة</th><th /></tr></thead><tbody>{list.map(u => (
        <tr key={u.id}><td><strong>{u.name}</strong>{u.isHost && <span className="tag">الخادم</span>}{u.description && <small className="muted block">{u.description}</small>}</td><td dir="ltr">{u.code}</td><td>{u.kind === 'Department' ? 'قسم' : `شعبة${u.parent ? ` — ${u.parent}` : ''}`}</td><td>{u.manager || '—'}</td><td>{conf[u.clearance]}</td><td>{u.accounts || <span className="text-late">بلا حساب</span>}</td><td>{u.transactions}</td><td>{u.openTasks}</td><td>{u.isActive ? 'فعال' : <span className="muted">معطل</span>}</td>
          <td className="nowrap"><Button kind="quiet" icon={<Pencil size={16} />} aria-label={`تعديل ${u.name}`} onClick={() => setEdit(u)} />{!u.isHost && <Button kind="quiet" icon={<Trash2 size={16} />} aria-label={`حذف ${u.name}`} onClick={() => setRemove(u)} />}</td></tr>
      ))}</tbody></table></div>}</Query>
      {edit && <UnitForm unit={edit} parents={q.data?.filter(u => u.kind === 'Department' && u.id !== edit.id) ?? []} onClose={() => setEdit(null)} onDone={refresh} />}
      {remove && <ActionDialog title={`حذف ${remove.name}`} text="يُسمح بالحذف فقط إن لم ترتبط بالجهة سجلات. إن وُجدت سجلات فعطلوها من شاشة التعديل." danger confirmText="حذف" onClose={() => setRemove(null)} onRun={async () => { await del('/admin/units/' + remove.id); refresh() }} />}
    </>
  )
}

function UnitForm({ unit, parents, onClose, onDone }: { unit: Partial<AdminUnit>; parents: AdminUnit[]; onClose: () => void; onDone: () => void }) {
  const toast = useToast()
  const [f, setF] = useState({ kind: unit.kind!, parentId: unit.parentId ?? null, name: unit.name ?? '', code: unit.code ?? '', description: unit.description ?? '', manager: unit.manager ?? '', clearance: unit.clearance!, isActive: unit.isActive! })
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const save = async (e: React.FormEvent) => {
    e.preventDefault(); setBusy(true); setError('')
    try { await (unit.id ? put('/admin/units/' + unit.id, f) : post('/admin/units', f)); toast('حُفظت بيانات الجهة'); onDone(); onClose() } catch (x) { setError((x as Error).message) } finally { setBusy(false) }
  }
  return (
    <Dialog title={unit.id ? `تعديل ${unit.name}` : 'إضافة قسم أو شعبة'} onClose={onClose} footer={<><Button kind="primary" type="submit" form="unit" busy={busy}>حفظ</Button>{error && <Alert kind="error">{error}</Alert>}</>}>
      <form id="unit" className="form-grid" onSubmit={save}>
        <Field label="النوع"><select value={f.kind} onChange={e => setF({ ...f, kind: e.target.value as 'Section' })}><option value="Department">قسم</option><option value="Section">شعبة</option></select></Field>
        {f.kind === 'Section' ? <Field label="القسم التابعة له"><select value={f.parentId ?? ''} onChange={e => setF({ ...f, parentId: e.target.value ? +e.target.value : null })}><option value="">مستقلة</option>{parents.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}</select></Field> : <span />}
        <Field label="الاسم" required><input required maxLength={120} value={f.name} onChange={e => setF({ ...f, name: e.target.value })} /></Field>
        <Field label="الرمز" required hint="يظهر في أرقام المعاملات"><input required maxLength={20} dir="ltr" value={f.code} onChange={e => setF({ ...f, code: e.target.value })} /></Field>
        <Field label="المسؤول"><input value={f.manager} onChange={e => setF({ ...f, manager: e.target.value })} /></Field>
        <Field label="أعلى درجة سرية يطلع عليها"><ConfSelect value={f.clearance} onChange={v => setF({ ...f, clearance: v })} /></Field>
        <Field label="الوصف" wide><textarea rows={2} value={f.description} onChange={e => setF({ ...f, description: e.target.value })} /></Field>
        {unit.id && <label className="check"><input type="checkbox" checked={f.isActive} disabled={unit.isHost} onChange={e => setF({ ...f, isActive: e.target.checked })} />فعال</label>}
      </form>
    </Dialog>
  )
}
