import { ClipboardPaste, Copy, MapPin, Plus, Trash2 } from 'lucide-react'
import { lazy, Suspense, useMemo, useState } from 'react'
import { post } from './api'
import type { Coord } from './types'
import { Alert, Button, Field, Loading, useToast } from './ui'

const MapView = lazy(() => import('./map').then(m => ({ default: m.MapView })))
const CrsSelect = lazy(() => import('./map').then(m => ({ default: m.CrsSelect })))

const num = (s: string) => Number(s.replace(/[٠-٩]/g, d => String(d.charCodeAt(0) - 0x660)).replace('٫', '.').trim())

/** درجات/دقائق/ثوانٍ أو درجات عشرية ← رقم */
function parseAngle(s: string) {
  const m = s.match(/(-?\d+(?:\.\d+)?)\s*°\s*(\d+(?:\.\d+)?)?\s*['′]?\s*(\d+(?:\.\d+)?)?/)
  if (!m) return num(s.replace(/[NSEWنشقغ]/gi, ''))
  const v = Math.abs(+m[1]) + (+(m[2] ?? 0)) / 60 + (+(m[3] ?? 0)) / 3600
  return m[1].startsWith('-') || /[SW]/i.test(s) ? -v : v
}

/** يفسر سطراً ملصقاً: «اسم, قيمة, قيمة» أو «قيمة قيمة». الترتيب: عرض ثم طول للجغرافي، وشرقي ثم شمالي للمسقط. */
export function parseLine(line: string, geographic: boolean): Omit<Coord, 'crs' | 'lat' | 'lon'> | null {
  const sep = /[,;\t،]/.test(line) ? /[,;\t،]+/ : /\s+(?=[-\d٠-٩])/
  const parts = line.split(sep).map(p => p.trim()).filter(Boolean)
  const vals = parts.map(p => ({ p, v: parseAngle(p) })).filter(o => Number.isFinite(o.v) && /[\d٠-٩]/.test(o.p))
  if (vals.length < 2) return null
  const label = parts.filter(p => !vals.some(o => o.p === p)).join(' ')
  const [a, b] = vals.slice(-2).map(o => o.v)
  return geographic ? { label, x: b, y: a } : { label, x: a, y: b }
}

export function CoordEditor({ value, onChange }: { value: Coord[]; onChange: (c: Coord[]) => void }) {
  const toast = useToast()
  const [crs, setCrs] = useState('')
  const [label, setLabel] = useState('')
  const [a, setA] = useState('')
  const [b, setB] = useState('')
  const [paste, setPaste] = useState<string | null>(null)
  const [error, setError] = useState('')
  const geo = crs === 'EPSG:4326'
  const add = async (list: { label: string; x: number; y: number }[]) => {
    setError('')
    if (!crs) { setError('حددوا نظام الإحداثيات أولاً'); return false }
    try {
      const out: Coord[] = []
      for (const p of list) out.push({ x: p.x, y: p.y, label: p.label || `نقطة ${value.length + out.length + 1}`, crs, ...(await post<{ lat: number | null; lon: number | null }>('/gis/convert', { crs, x: p.x, y: p.y })) })
      onChange([...value, ...out])
      return true
    } catch (e) { setError((e as Error).message); return false }
  }
  const single = async () => {
    const [n1, n2] = [parseAngle(a), parseAngle(b)]
    if (!a || !b || !Number.isFinite(n1) || !Number.isFinite(n2)) { setError('أدخلوا القيمتين كأرقام'); return }
    if (await add([geo ? { label, x: n2, y: n1 } : { label, x: n1, y: n2 }])) { setLabel(''); setA(''); setB('') }
  }
  const fromPaste = async () => {
    const lines = (paste ?? '').split('\n').filter(l => l.trim())
    const parsed = lines.map(l => parseLine(l, geo))
    const bad = parsed.findIndex(p => !p)
    if (bad >= 0) { setError(`تعذر فهم السطر ${bad + 1}: ${lines[bad]}`); return }
    if (lines.length && (await add(parsed as { label: string; x: number; y: number }[]))) { setPaste(null); toast(`أُضيفت ${lines.length} نقطة`) }
  }
  return (
    <div className="coords-editor">
      <Suspense fallback={<Loading />}>
        <div className="form-grid">
          <Field label="نظام الإحداثيات (CRS)" required><CrsSelect value={crs} onChange={setCrs} /></Field>
          <Field label="اسم النقطة"><input value={label} onChange={e => setLabel(e.target.value)} /></Field>
          <Field label={geo ? 'خط العرض (Latitude)' : 'الإحداثي الشرقي (E)'}><input dir="ltr" inputMode="decimal" value={a} onChange={e => setA(e.target.value)} placeholder={geo ? '32.4821' : '440000'} /></Field>
          <Field label={geo ? 'خط الطول (Longitude)' : 'الإحداثي الشمالي (N)'}><input dir="ltr" inputMode="decimal" value={b} onChange={e => setB(e.target.value)} placeholder={geo ? '44.4275' : '3594000'} /></Field>
        </div>
      </Suspense>
      <div className="row"><Button icon={<Plus size={16} />} onClick={single}>إضافة النقطة</Button><Button icon={<ClipboardPaste size={16} />} onClick={() => setPaste(paste === null ? '' : null)}>لصق قائمة</Button></div>
      {paste !== null && <><Field label="نقطة في كل سطر" hint={geo ? 'اسم, خط العرض, خط الطول' : 'اسم, شرقي, شمالي'}><textarea dir="auto" rows={4} value={paste} onChange={e => setPaste(e.target.value)} /></Field><div className="row"><Button kind="primary" onClick={fromPaste}>إضافة القائمة</Button></div></>}
      {error && <Alert kind="error">{error}</Alert>}
      {value.length > 0 && <CoordList items={value} onRemove={i => onChange(value.filter((_, k) => k !== i))} />}
    </div>
  )
}

export const coordText = (c: Coord) => (c.crs === 'EPSG:4326' ? `${c.y}, ${c.x}` : `${c.x}, ${c.y}`)

export function CoordList({ items, onRemove }: { items: Coord[]; onRemove?: (i: number) => void }) {
  const toast = useToast()
  const copy = async (c: Coord) => {
    try { await navigator.clipboard.writeText(coordText(c)); toast('نُسخت الإحداثيات') } catch { toast('المتصفح منع النسخ', 'error') }
  }
  return (
    <ul className="coord-list">
      {items.map((c, i) => (
        <li key={c.id ?? i}>
          <MapPin size={16} aria-hidden /><strong>{c.label}</strong><bdi dir="ltr" className="mono">{coordText(c)}</bdi><span className="tag" dir="ltr">{c.crs}</span>
          {c.lat === null && <span className="muted">غير قابلة للعرض على الخريطة</span>}<span className="grow" />
          <Button kind="quiet" icon={<Copy size={16} />} onClick={() => copy(c)} aria-label={`نسخ إحداثيات ${c.label}`} />
          {onRemove && <Button kind="quiet" icon={<Trash2 size={16} />} onClick={() => onRemove(i)} aria-label={`حذف ${c.label}`} />}
        </li>
      ))}
    </ul>
  )
}

export function CoordMap({ items, height }: { items: Coord[]; height?: number }) {
  const features = useMemo(() => items.filter(c => c.lat !== null).map(c => ({ name: c.label, type: 'Point' as const, points: [[c.lon!, c.lat!] as [number, number]] })), [items])
  return <Suspense fallback={<Loading />}><MapView features={features} height={height} /></Suspense>
}
