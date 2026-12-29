import { lazy, Suspense, useState } from 'react'
import { post } from '../api'
import { CoordEditor, CoordMap } from '../coords'
import { isGeo, Uploader } from '../files'
import type { Coord } from '../types'
import { Alert, Button, Empty, Field, Loading, PageHead, Tabs } from '../ui'

const CrsSelect = lazy(() => import('../map').then(m => ({ default: m.CrsSelect })))
const GeoFileMap = lazy(() => import('../map').then(m => ({ default: m.GeoFileMap })))

/** أداة مستقلة: تحويل الإحداثيات ومعاينة الملفات الجغرافية قبل إرفاقها بمعاملة. */
export function GisPage() {
  const [tab, setTab] = useState<'points' | 'file'>('points')
  const [coords, setCoords] = useState<Coord[]>([])
  const [crs, setCrs] = useState('')
  const [file, setFile] = useState<{ id: string; extension: string } | null>(null)
  const [error, setError] = useState('')
  const uploaded = (f?: { id: string; extension: string }) => {
    const ok = !f || isGeo(f.extension)
    setFile(ok ? f ?? null : null); setError(ok ? '' : 'الملف ليس KML أو KMZ أو GeoJSON أو CSV')
  }
  return (
    <>
      <PageHead title="الإحداثيات والخرائط" sub="الخريطة محفوظة على الخادم المحلي ولا تتصل بالإنترنت" />
      <Tabs value={tab} onChange={setTab} items={[{ id: 'points', label: 'نقاط وتحويل' }, { id: 'file', label: 'معاينة ملف جغرافي' }]} />
      {tab === 'points' ? (
        <div className="gis">
          <section className="panel"><CoordEditor value={coords} onChange={setCoords} />{coords.length > 0 && <Converted coords={coords} crs={crs} setCrs={setCrs} />}</section>
          <section className="panel"><CoordMap items={coords} height={560} /></section>
        </div>
      ) : (
        <section className="panel stack"><Uploader single onChange={(_, busy, files) => { if (!busy) uploaded(files[0]) }} />{error && <Alert kind="error">{error}</Alert>}{file ? <Suspense fallback={<Loading />}><GeoFileMap file={file} /></Suspense> : <Empty title="اختاروا ملفاً لعرضه">الأنواع المدعومة: KML وKMZ وGeoJSON وCSV. لا يُربط الملف بأي معاملة من هنا ويُحذف تلقائياً.</Empty>}</section>
      )}
    </>
  )
}

function Converted({ coords, crs, setCrs }: { coords: Coord[]; crs: string; setCrs: (s: string) => void }) {
  const [rows, setRows] = useState<{ label: string; x: number; y: number }[]>([])
  const [error, setError] = useState('')
  const convert = async () => {
    setError('')
    try { setRows(await post('/gis/project', { crs, points: coords.filter(c => c.lat !== null).map(c => ({ label: c.label, lat: c.lat, lon: c.lon })) })) } catch (e) { setError((e as Error).message) }
  }
  return (
    <div className="stack">
      <h2>تحويل إلى نظام آخر</h2>
      <Suspense fallback={null}><Field label="النظام المطلوب"><CrsSelect value={crs} onChange={v => { setCrs(v); setRows([]) }} /></Field></Suspense>
      <div className="row"><Button disabled={!crs} onClick={convert}>تحويل {coords.length} نقطة</Button></div>
      {error && <Alert kind="error">{error}</Alert>}
      {rows.length > 0 && <table className="table"><thead><tr><th>النقطة</th><th>{crs === 'EPSG:4326' ? 'خط الطول' : 'شرقي'}</th><th>{crs === 'EPSG:4326' ? 'خط العرض' : 'شمالي'}</th></tr></thead><tbody>{rows.map((r, i) => <tr key={i}><td>{r.label}</td><td className="mono" dir="ltr">{r.x}</td><td className="mono" dir="ltr">{r.y}</td></tr>)}</tbody></table>}
    </div>
  )
}
