import { Download, Eye, FileImage, FileSpreadsheet, FileText, Map as MapIcon, Maximize, Paperclip, Upload, X, ZoomIn, ZoomOut } from 'lucide-react'
import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import { fileUrl, upload, type UploadedFile } from './api'
import { size } from './labels'
import { useMe } from './session'
import { Button, Dialog, Loading } from './ui'

const PdfView = lazy(() => import('./pdf'))
const GeoFileMap = lazy(() => import('./map').then(m => ({ default: m.GeoFileMap })))

const images = ['jpg', 'jpeg', 'png', 'gif', 'bmp', 'webp']
export const isGeo = (ext: string) => ['kml', 'kmz', 'geojson', 'csv'].includes(ext)
export const canPreview = (ext: string) => ext === 'pdf' || images.includes(ext) || isGeo(ext)
export const FileIcon = ({ ext }: { ext: string }) => {
  const p = { size: 18, 'aria-hidden': true }
  return images.includes(ext) ? <FileImage {...p} /> : isGeo(ext) ? <MapIcon {...p} /> : ['xls', 'xlsx'].includes(ext) ? <FileSpreadsheet {...p} /> : <FileText {...p} />
}

type Item = { key: number; name: string; progress: number; error?: string; file?: UploadedFile; abort: AbortController; raw: File }

/** رفع متعدد مع سحب وإفلات. يعيد معرفات الملفات المكتملة وعلامة وجود رفع جارٍ. */
export function Uploader({ onChange, single, compact }: { onChange: (ids: string[], busy: boolean, files: UploadedFile[]) => void; single?: boolean; compact?: boolean }) {
  const me = useMe()
  const [items, setItems] = useState<Item[]>([])
  const [over, setOver] = useState(false)
  const input = useRef<HTMLInputElement>(null)
  const cb = useRef(onChange)
  cb.current = onChange
  useEffect(() => { const done = items.flatMap(i => (i.file ? [i.file] : [])); cb.current(done.map(f => f.id), items.some(i => !i.file && !i.error), done) }, [items])

  const patch = (key: number, p: Partial<Item>) => setItems(l => l.map(i => (i.key === key ? { ...i, ...p } : i)))
  const send = (i: Item) => upload(i.raw, r => patch(i.key, { progress: r }), i.abort.signal).then(file => patch(i.key, { file, progress: 1 }), e => patch(i.key, { error: e.message }))
  const add = (files: FileList | null) => {
    const list = [...(files ?? [])].slice(0, single ? 1 : 30).map<Item>(raw => {
      const ext = raw.name.split('.').pop()?.toLowerCase() ?? ''
      const error = !me.extensions.includes(ext) ? 'نوع الملف غير مسموح' : raw.size > me.maxFileMb * 1048576 ? `يتجاوز ${me.maxFileMb} م.ب` : undefined
      return { key: Math.random(), name: raw.name, progress: 0, abort: new AbortController(), raw, error }
    })
    setItems(l => (single ? list : [...l, ...list]))
    list.filter(i => !i.error).forEach(send)
    if (input.current) input.current.value = ''
  }
  return (
    <div className="uploader">
      <div className={`drop ${over ? 'over' : ''} ${compact ? 'compact' : ''}`} onDragOver={e => { e.preventDefault(); setOver(true) }} onDragLeave={() => setOver(false)} onDrop={e => { e.preventDefault(); setOver(false); add(e.dataTransfer.files) }}>
        <Upload size={18} aria-hidden /><span>اسحبوا الملفات إلى هنا أو</span><Button onClick={() => input.current?.click()}>اختيار {single ? 'ملف' : 'ملفات'}</Button>
        <input ref={input} type="file" hidden multiple={!single} accept={me.extensions.map(e => '.' + e).join(',')} onChange={e => add(e.target.files)} aria-label="اختيار ملفات" />
      </div>
      {items.map(i => (
        <div key={i.key} className="upload-row">
          <Paperclip size={16} aria-hidden /><span className="grow ellipsis" dir="auto">{i.name}</span>
          {i.error ? <><span className="field-error">{i.error}</span><Button kind="quiet" onClick={() => { const n = { ...i, error: undefined, progress: 0, abort: new AbortController() }; patch(i.key, n); send(n) }}>إعادة</Button></>
            : i.file ? <span className="muted">{size(i.file.size)}</span> : <progress value={i.progress} max={1} aria-label="تقدم الرفع" />}
          <Button kind="quiet" icon={<X size={16} />} aria-label={`إزالة ${i.name}`} onClick={() => { i.abort.abort(); setItems(l => l.filter(x => x.key !== i.key)) }} />
        </div>
      ))}
    </div>
  )
}

type Viewable = { id: string; fileName: string; extension: string; size: number }

function ImageView({ id, name }: { id: string; name: string }) {
  const [zoom, setZoom] = useState(0)
  return (
    <div className="viewer">
      <div className="viewer-bar">
        <Button kind="quiet" icon={<ZoomOut size={18} />} aria-label="تصغير" onClick={() => setZoom(z => Math.max(0.2, (z || 1) / 1.25))} />
        <Button kind="quiet" icon={<ZoomIn size={18} />} aria-label="تكبير" onClick={() => setZoom(z => Math.min(8, (z || 1) * 1.25))} />
        <Button kind="quiet" icon={<Maximize size={18} />} onClick={() => setZoom(0)}>ملاءمة</Button>
      </div>
      <div className="viewer-stage"><img src={fileUrl(id, true)} alt={name} style={zoom ? { width: `${zoom * 100}%`, maxWidth: 'none', maxHeight: 'none' } : undefined} /></div>
    </div>
  )
}

export function FileViewer({ file }: { file: Viewable }) {
  return (
    <Suspense fallback={<Loading />}>
      {file.extension === 'pdf' ? <PdfView key={file.id} id={file.id} /> : isGeo(file.extension) ? <GeoFileMap key={file.id} file={file} /> : <ImageView key={file.id} id={file.id} name={file.fileName} />}
    </Suspense>
  )
}

export function FileRow({ file, meta, onPreview }: { file: Viewable; meta?: React.ReactNode; onPreview?: () => void }) {
  const [open, setOpen] = useState(false)
  return (
    <div className="file-row">
      <FileIcon ext={file.extension} />
      <div className="grow"><span className="file-name" dir="auto">{file.fileName}</span><small className="muted">{size(file.size)}{meta && <> · {meta}</>}</small></div>
      {canPreview(file.extension) && <Button kind="quiet" icon={<Eye size={17} />} aria-label={`معاينة ${file.fileName}`} title="معاينة" onClick={onPreview ?? (() => setOpen(true))} />}
      <a className="btn btn-quiet btn-icon" href={fileUrl(file.id)} download={file.fileName} aria-label={`تنزيل ${file.fileName}`} title="تنزيل"><Download size={17} /></a>
      {open && <Dialog title={<span dir="auto">{file.fileName}</span>} size="xl" onClose={() => setOpen(false)}><FileViewer file={file} /></Dialog>}
    </div>
  )
}
