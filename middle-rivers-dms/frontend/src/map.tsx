import { useQuery } from '@tanstack/react-query'
import L from 'leaflet'
import 'leaflet/dist/leaflet.css'
import { useEffect, useRef, useState } from 'react'
import { ApiError, get } from './api'
import { Alert, Field, Loading } from './ui'

export interface GeoFeature { name: string; type: 'Point' | 'LineString' | 'Polygon'; points: [number, number][] }
interface LocalMap { id: string; name: string; minZoom: number; maxZoom: number }
export interface CrsInfo { code: string; name: string; projected: boolean }
export const useCrs = () => useQuery({ queryKey: ['crs'], queryFn: () => get<CrsInfo[]>('/gis/crs'), staleTime: Infinity }).data ?? []

/** خريطة محلية بالكامل: خرائط أساس من الخادم إن وُجدت، وإلا فحدود العراق وأنهاره المضمنة مع النظام. */
export function MapView({ features, onPick, height = 420 }: { features: GeoFeature[]; onPick?: (lat: number, lon: number) => void; height?: number }) {
  const el = useRef<HTMLDivElement>(null)
  const map = useRef<L.Map | null>(null)
  const layer = useRef<L.FeatureGroup | null>(null)
  const pick = useRef(onPick)
  pick.current = onPick
  const base = useQuery({ queryKey: ['basemap'], queryFn: () => fetch('/iraq-base.geojson').then(r => r.json()), staleTime: Infinity }).data
  const maps = useQuery({ queryKey: ['maps'], queryFn: () => get<LocalMap[]>('/gis/maps'), staleTime: 300_000 }).data

  useEffect(() => {
    const m = L.map(el.current!, { center: [32.6, 44.4], zoom: 7, maxZoom: 19, attributionControl: false, zoomControl: false })
    L.control.zoom({ position: 'topleft', zoomInTitle: 'تكبير', zoomOutTitle: 'تصغير' }).addTo(m)
    L.control.scale({ imperial: false }).addTo(m)
    m.on('click', e => pick.current?.(e.latlng.lat, e.latlng.wrap().lng))
    map.current = m
    layer.current = L.featureGroup().addTo(m)
    const o = new ResizeObserver(() => m.invalidateSize())
    o.observe(el.current!)
    return () => { o.disconnect(); m.remove() }
  }, [])

  useEffect(() => {
    if (!base || !maps || !map.current) return
    const vector = L.geoJSON(base, {
      interactive: false,
      style: f => {
        const k = f?.properties.kind
        return k === 'river' ? { color: '#4A9BB5', weight: 2 } : k === 'lake' ? { color: '#4A9BB5', weight: 1, fillColor: '#A9D3E0', fillOpacity: 0.9 } : k === 'country' ? { color: '#8A7B5C', weight: 1.6, fillColor: '#F3EEDF', fillOpacity: 0.85 } : { color: '#C3B797', weight: 0.8, dashArray: '3 3', fill: false }
      },
    })
    const layers: Record<string, L.Layer> = { 'الحدود والأنهار': vector }
    for (const m of maps) layers[m.name] = L.tileLayer(`/api/gis/tiles/${encodeURIComponent(m.id)}/{z}/{x}/{y}`, { minNativeZoom: m.minZoom, maxNativeZoom: m.maxZoom, maxZoom: 19 })
    ;(maps[0] ? layers[maps[0].name] : vector).addTo(map.current)
    const c = maps.length ? L.control.layers(layers, undefined, { position: 'topright' }).addTo(map.current) : null
    return () => { c?.remove(); Object.values(layers).forEach(l => l.remove()) }
  }, [base, maps])

  useEffect(() => {
    const g = layer.current
    if (!g || !map.current) return
    g.clearLayers()
    for (const f of features) {
      const pts = f.points.map(([x, y]) => [y, x] as [number, number])
      const s = { color: '#B4531D', weight: 3, fillColor: '#E9812F', fillOpacity: 0.35 }
      const l = f.type === 'Point' ? L.circleMarker(pts[0], { ...s, radius: 7, fillOpacity: 0.95, color: '#fff', weight: 2 }) : f.type === 'LineString' ? L.polyline(pts, s) : L.polygon(pts, s)
      const box = document.createElement('div')
      box.dir = 'auto'
      box.textContent = `${f.name || 'بلا اسم'}${f.type === 'Point' ? ` (${pts[0][0].toFixed(6)}, ${pts[0][1].toFixed(6)})` : ''}`
      l.bindPopup(box).addTo(g)
    }
    if (features.length) map.current.fitBounds(g.getBounds().pad(0.3), { maxZoom: 13, animate: false })
  }, [features])

  return <div ref={el} className="map" style={{ height }} dir="ltr" role="application" aria-label="خريطة" />
}

export function CrsSelect({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const crs = useCrs()
  return (
    <select value={value} onChange={e => onChange(e.target.value)}>
      <option value="">اختاروا نظام الإحداثيات</option>
      {crs.map(c => <option key={c.code} value={c.code}>{c.name}{c.code !== 'OTHER' && ` — ${c.code}`}</option>)}
    </select>
  )
}

export function GeoFileMap({ file }: { file: { id: string; extension: string } }) {
  const [crs, setCrs] = useState('')
  const needs = file.extension === 'csv'
  const q = useQuery({ queryKey: ['geo', file.id, crs], queryFn: () => get<GeoFeature[]>(`/gis/file/${file.id}${crs ? '?crs=' + crs : ''}`), enabled: !needs || !!crs, retry: false, staleTime: Infinity })
  return (
    <div className="stack">
      {needs && <Field label="نظام إحداثيات الملف" required hint="ملفات CSV لا تصرح بنظامها. اسألوا مصدر الملف إن لم يكن معروفاً."><CrsSelect value={crs} onChange={setCrs} /></Field>}
      {q.error && <Alert kind="error">{(q.error as ApiError).message}</Alert>}
      {q.isFetching && <Loading />}
      {q.data && <><p className="muted">{q.data.length} عنصر مكاني</p><MapView features={q.data} height={520} /></>}
    </div>
  )
}
