import { useQuery } from '@tanstack/react-query'
import { FileDown, Printer, Sheet } from 'lucide-react'
import { useState } from 'react'
import { get, qs } from '../api'
import { Bars } from '../charts'
import { date, dateTime, daysAgo, duration, today } from '../labels'
import { useCan, useMe, useUnits } from '../session'
import { Alert, Empty, Field, PageHead, Query } from '../ui'

interface Report { key: string; title: string; period: string; columns: { title: string; type: string }[]; rows: (string | number | null)[][]; summary: Record<string, string | number>; truncated: boolean }
const cell = (v: string | number | null, type: string) => (v === null || v === '' ? '—' : type === 'date' ? date(String(v)) : type === 'datetime' ? dateTime(String(v)) : type === 'duration' ? duration(Number(v)) : v)

export function ReportsPage() {
  const me = useMe(), can = useCan(), units = useUnits()
  const list = useQuery({ queryKey: ['reports'], queryFn: () => get<{ key: string; title: string }[]>('/reports') }).data ?? []
  const [f, setF] = useState({ key: 'incoming', from: daysAgo(30), to: today(), unitId: '' })
  const params = { from: f.from, to: f.to, unitId: f.unitId }
  const ok = !!f.from && !!f.to && f.from <= f.to
  const q = useQuery({ queryKey: ['report', f], queryFn: () => get<Report>(`/reports/${f.key}${qs(params)}`), enabled: ok, staleTime: 0 })
  const link = (format: string) => `/api/reports/${f.key}${qs({ ...params, format })}`
  return (
    <>
      <PageHead title="التقارير">{q.data && <><a className="btn btn-plain" href={link('pdf')} download><FileDown size={16} />PDF</a><a className="btn btn-plain" href={link('xlsx')} download><Sheet size={16} />Excel</a><button className="btn btn-plain" onClick={() => window.print()}><Printer size={16} />طباعة</button></>}</PageHead>
      <div className="filters report-filters">
        <Field label="التقرير"><select value={f.key} onChange={e => setF({ ...f, key: e.target.value })}>{list.map(r => <option key={r.key} value={r.key}>{r.title}</option>)}</select></Field>
        <Field label="من"><input type="date" value={f.from} onChange={e => setF({ ...f, from: e.target.value })} /></Field><Field label="إلى"><input type="date" value={f.to} onChange={e => setF({ ...f, to: e.target.value })} /></Field>
        {can('reports.all') && <Field label="القسم"><select value={f.unitId} onChange={e => setF({ ...f, unitId: e.target.value })}><option value="">جميع الأقسام</option>{units.map(u => <option key={u.id} value={u.id}>{u.name}</option>)}</select></Field>}
      </div>
      {!ok ? <Alert kind="warn">حددوا فترة صحيحة: تاريخ البداية قبل تاريخ النهاية.</Alert> : <Query q={q}>{r => {
        const num = r.columns.findIndex(c => c.type === 'duration' || c.type === 'number')
        const chart = ['performance', 'duration'].includes(r.key) && r.rows.length > 1 && num > 0 ? r.rows.filter(x => typeof x[num] === 'number').slice(0, 15) : []
        return (
          <article className="report">
            <header className="print-only"><strong>{me.org.name}</strong><span>{me.org.system}</span></header>
            <h2>{r.title}</h2><p className="muted">{r.period} · {can('reports.all') ? (f.unitId ? units.find(u => u.id === +f.unitId)?.name : 'جميع الأقسام') : me.unit.name}</p>
            {Object.keys(r.summary).length > 0 && <dl className="summary">{Object.entries(r.summary).map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v}</dd></div>)}</dl>}
            {r.truncated && <Alert kind="warn">عُرضت أول {r.rows.length} نتيجة. ضيّقوا الفترة لعرض البقية.</Alert>}
            {chart.length > 1 && <section className="panel"><h3>{r.columns[num].title}</h3><Bars rows={chart.map(x => ({ label: String(x[0]), value: Number(x[num]), text: String(cell(x[num], r.columns[num].type)) }))} /></section>}
            {r.rows.length === 0 ? <Empty title="لا توجد بيانات في هذه الفترة" /> : <div className="table-wrap"><table className="table"><thead><tr><th>ت</th>{r.columns.map(c => <th key={c.title}>{c.title}</th>)}</tr></thead><tbody>{r.rows.map((x, i) => <tr key={i}><td className="muted">{i + 1}</td>{x.map((v, k) => <td key={k} className={r.columns[k].type !== 'text' ? 'nowrap' : ''}>{r.columns[k].type === 'text' ? <span dir="auto">{cell(v, 'text')}</span> : cell(v, r.columns[k].type)}</td>)}</tr>)}</tbody></table></div>}
          </article>
        )
      }}</Query>}
    </>
  )
}
