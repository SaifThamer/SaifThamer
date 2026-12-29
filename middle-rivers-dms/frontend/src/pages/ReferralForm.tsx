import { ArrowDown, ArrowUp, Plus, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { CoordEditor } from '../coords'
import { Uploader } from '../files'
import { confOrder, fromLocalInput, toLocalInput } from '../labels'
import { PresenceDot } from '../realtime'
import { useMe, useUnits } from '../session'
import type { Coord, Priority, Recipient, Tx } from '../types'
import { Button, Dialog, Field, MoreFields, useToast } from '../ui'
import { PrioritySelect, useSubmit } from './BookForms'

interface Row { key: number; unitId: string; requirement: string; priority: Priority; deadline: string; mandatory: boolean }

export function ReferralForm({ tx, parent, onClose }: { tx: Tx; parent?: Recipient; onClose: () => void }) {
  const me = useMe(), units = useUnits(), toast = useToast()
  const { busy, submit, status, setError } = useSubmit()
  const blank = (): Row => ({ key: Math.random(), unitId: '', requirement: '', priority: tx.priority, deadline: toLocalInput(parent?.deadline ?? tx.deadline), mandatory: true })
  const [rows, setRows] = useState<Row[]>([blank()])
  const [sequential, setSequential] = useState(false)
  const [note, setNote] = useState('')
  const [files, setFiles] = useState<{ ids: string[]; busy: boolean }>({ ids: [], busy: false })
  const [coords, setCoords] = useState<Coord[]>([])
  const patch = (k: number, p: Partial<Row>) => setRows(l => l.map(r => (r.key === k ? { ...r, ...p } : r)))
  const move = (i: number, d: number) => setRows(l => { const n = [...l]; [n[i], n[i + d]] = [n[i + d], n[i]]; return n })
  const allowed = (c: string) => confOrder.indexOf(c as never) >= confOrder.indexOf(tx.confidentiality)
  const send = (e: React.FormEvent) => {
    e.preventDefault()
    if (new Set(rows.map(r => r.unitId)).size !== rows.length) { setError('اختيرت الجهة نفسها أكثر من مرة'); return }
    submit(`/transactions/${tx.id}/referrals`, { mode: rows.length === 1 ? 'Single' : sequential ? 'Sequential' : 'Parallel', note, parentRecipientId: parent?.id ?? null, attachmentIds: files.ids, coordinates: coords, recipients: rows.map(r => ({ unitId: +r.unitId, requirement: r.requirement, priority: r.priority, deadline: fromLocalInput(r.deadline), mandatory: r.mandatory })) }, () => { toast(rows.length === 1 ? 'أُرسلت الإحالة' : 'أُرسلت الإحالة إلى الجهات المختارة'); onClose() })
  }
  const extras = (r: Row) => <>
    <Field label="الأولوية"><PrioritySelect value={r.priority} onChange={v => patch(r.key, { priority: v })} /></Field>
    <label className="check"><input type="checkbox" checked={r.mandatory} onChange={e => patch(r.key, { mandatory: e.target.checked })} />إلزامية قبل إغلاق المعاملة</label>
  </>
  const many = rows.length > 1
  return (
    <Dialog title={<>{parent ? 'إحالة فرعية للمعاملة' : 'إحالة المعاملة'} <bdi>{tx.number}</bdi></>} size="lg" dirty={rows.some(r => r.requirement) || files.ids.length > 0} onClose={onClose} footer={<><Button kind="primary" type="submit" form="referral" busy={busy || files.busy}>{files.busy ? 'بانتظار اكتمال الرفع' : 'إرسال الإحالة'}</Button>{status}</>}>
      <form id="referral" className="stack" onSubmit={send}>
        {rows.map((r, i) => (
          <fieldset key={r.key} className="recipient-form">
            <legend>{rows.length > 1 && sequential ? `الخطوة ${i + 1}` : rows.length > 1 ? `الجهة ${i + 1}` : 'الجهة المستلمة'}</legend>
            <div className="form-grid">
              <Field label="القسم أو الشعبة" required><div className="with-dot"><select required value={r.unitId} onChange={e => patch(r.key, { unitId: e.target.value })}><option value="">اختاروا الجهة</option>{units.filter(u => u.id !== me.unit.id).map(u => <option key={u.id} value={u.id} disabled={!allowed(u.clearance)}>{u.name}{u.parent ? ` — ${u.parent}` : ''}{!allowed(u.clearance) ? ' (دون درجة السرية)' : ''}</option>)}</select>{r.unitId && <PresenceDot unitId={+r.unitId} />}</div></Field>
              <Field label="الموعد النهائي"><input type="datetime-local" value={r.deadline} onChange={e => patch(r.key, { deadline: e.target.value })} /></Field>
              <Field label="المطلوب تنفيذه" required wide><textarea required rows={2} maxLength={2000} value={r.requirement} onChange={e => patch(r.key, { requirement: e.target.value })} placeholder="إعداد خريطة الموقع وتزويدنا بإحداثيات المقاطع" /></Field>
              {many && <MoreFields title={`خيارات الجهة ${i + 1}`}>{extras(r)}</MoreFields>}
            </div>
            {rows.length > 1 && <div className="row">{sequential && <><Button kind="quiet" icon={<ArrowUp size={16} />} disabled={i === 0} onClick={() => move(i, -1)} aria-label="تقديم الخطوة" /><Button kind="quiet" icon={<ArrowDown size={16} />} disabled={i === rows.length - 1} onClick={() => move(i, 1)} aria-label="تأخير الخطوة" /></>}<Button kind="quiet" icon={<Trash2 size={16} />} onClick={() => setRows(l => l.filter(x => x.key !== r.key))}>حذف الجهة</Button></div>}
          </fieldset>
        ))}
        <div className="row"><Button icon={<Plus size={16} />} onClick={() => setRows(l => [...l, blank()])}>إضافة جهة أخرى</Button></div>
        {rows.length > 1 && <div className="choice" role="radiogroup" aria-label="طريقة الإحالة">
          <label><input type="radio" name="mode" checked={!sequential} onChange={() => setSequential(false)} /><span><strong>بالتوازي</strong>تصل إلى الجميع الآن ويعملون معاً</span></label>
          <label><input type="radio" name="mode" checked={sequential} onChange={() => setSequential(true)} /><span><strong>بالتتابع</strong>تصل إلى كل جهة بعد إنجاز التي قبلها</span></label>
        </div>}
        <Uploader compact onChange={(ids, b) => setFiles({ ids, busy: b })} />
        <MoreFields>
          {!many && extras(rows[0])}
          <Field label={many ? 'ملاحظة عامة للجميع' : 'ملاحظة'} wide><textarea rows={2} value={note} onChange={e => setNote(e.target.value)} /></Field>
          <details className="wide"><summary>إضافة إحداثيات{coords.length > 0 && ` (${coords.length})`}</summary><CoordEditor value={coords} onChange={setCoords} /></details>
        </MoreFields>
      </form>
    </Dialog>
  )
}
