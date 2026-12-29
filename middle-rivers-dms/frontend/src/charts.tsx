import { useRef, useState } from 'react'
import { date } from './labels'

export interface Series { key: string; label: string; color: string }

/** مخطط خطي بمؤشر متقاطع. البيانات نفسها متاحة كجدول أسفله. */
export function LineChart({ rows, series, x }: { rows: Record<string, any>[]; series: Series[]; x: string }) {
  const [hover, setHover] = useState<number | null>(null)
  const [table, setTable] = useState(false)
  const svg = useRef<SVGSVGElement>(null)
  const W = 720, H = 220, L = 34, R = 12, T = 12, B = 26
  const top = Math.max(4, ...rows.flatMap(r => series.map(s => r[s.key] as number)))
  const step = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 5000].find(s => top / s <= 5) ?? 10000
  const max = Math.ceil(top / step) * step
  const px = (i: number) => W - R - (i / Math.max(1, rows.length - 1)) * (W - L - R) // الزمن يتقدم من اليمين إلى اليسار
  const py = (v: number) => T + (1 - v / max) * (H - T - B)
  const move = (e: React.PointerEvent) => {
    const b = svg.current!.getBoundingClientRect()
    const i = Math.round(((W - R - ((e.clientX - b.left) / b.width) * W) / (W - L - R)) * (rows.length - 1))
    setHover(Math.min(rows.length - 1, Math.max(0, i)))
  }
  const every = Math.ceil(rows.length / 6)
  return (
    <figure className="chart">
      <figcaption className="legend">{series.map(s => <span key={s.key}><i style={{ background: s.color }} />{s.label}</span>)}<button className="link" onClick={() => setTable(!table)}>{table ? 'عرض المخطط' : 'عرض كجدول'}</button></figcaption>
      {table ? <div className="chart-table"><table className="table"><thead><tr><th>التاريخ</th>{series.map(s => <th key={s.key}>{s.label}</th>)}</tr></thead><tbody>{rows.map(r => <tr key={r[x]}><td>{date(r[x])}</td>{series.map(s => <td key={s.key}>{r[s.key]}</td>)}</tr>)}</tbody></table></div> : (
        <div className="chart-box">
          <svg ref={svg} viewBox={`0 0 ${W} ${H}`} onPointerMove={move} onPointerLeave={() => setHover(null)} role="img" aria-label={series.map(s => s.label).join(' و')}>
            {Array.from({ length: max / step + 1 }, (_, i) => i * step).map(v => <g key={v}><line x1={L} x2={W - R} y1={py(v)} y2={py(v)} className="grid" /><text x={L - 6} y={py(v) + 4} textAnchor="end" direction="ltr">{v}</text></g>)}
            {rows.map((r, i) => i % every === 0 && <text key={i} x={px(i)} y={H - 6} textAnchor="middle" direction="ltr">{date(r[x]).slice(5)}</text>)}
            {hover !== null && <line x1={px(hover)} x2={px(hover)} y1={T} y2={H - B} className="cross" />}
            {series.map(s => <path key={s.key} d={rows.map((r, i) => `${i ? 'L' : 'M'}${px(i)},${py(r[s.key])}`).join('')} fill="none" stroke={s.color} strokeWidth={2} strokeLinejoin="round" />)}
            {hover !== null && series.map(s => <circle key={s.key} cx={px(hover)} cy={py(rows[hover][s.key])} r={4.5} fill={s.color} className="ring" />)}
          </svg>
          {hover !== null && <div className="tip" style={{ left: `${(px(hover) / W) * 100}%`, transform: `translateX(${hover < rows.length / 2 ? '-100%' : '0'})` }}><strong>{date(rows[hover][x])}</strong>{series.map(s => <span key={s.key}><i style={{ background: s.color }} />{s.label}: {rows[hover][s.key]}</span>)}</div>}
        </div>
      )}
    </figure>
  )
}

/** أشرطة أفقية لمقارنة مقادير، والقيمة مكتوبة بجوار كل شريط. */
export function Bars({ rows, onPick }: { rows: { label: string; value: number; text?: string; id?: string }[]; onPick?: (id: string) => void }) {
  const max = Math.max(1, ...rows.map(r => r.value))
  return (
    <div className="bars">
      {rows.map(r => {
        const body = <><span className="bar-label">{r.label}</span><span className="bar-track"><i style={{ width: `${(r.value / max) * 100}%` }} /></span><b>{r.text ?? r.value}</b></>
        return onPick && r.id ? <button key={r.label} onClick={() => onPick(r.id!)} title={`${r.label}: ${r.text ?? r.value}`}>{body}</button> : <div key={r.label} title={`${r.label}: ${r.text ?? r.value}`}>{body}</div>
      })}
    </div>
  )
}
