import { ChevronLeft, ChevronRight, Maximize, ZoomIn, ZoomOut } from 'lucide-react'
import * as pdfjs from 'pdfjs-dist'
import workerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import { useEffect, useRef, useState } from 'react'
import { fileUrl } from './api'
import { Button, Empty, Loading } from './ui'

pdfjs.GlobalWorkerOptions.workerSrc = workerUrl

export default function PdfView({ id }: { id: string }) {
  const [doc, setDoc] = useState<pdfjs.PDFDocumentProxy | null>(null)
  const [error, setError] = useState('')
  const [page, setPage] = useState(1)
  const [zoom, setZoom] = useState(1)
  const [width, setWidth] = useState(0)
  const stage = useRef<HTMLDivElement>(null)
  const canvas = useRef<HTMLCanvasElement>(null)

  useEffect(() => {
    const t = pdfjs.getDocument({ url: fileUrl(id, true), cMapUrl: '/pdfjs/cmaps/', cMapPacked: true, standardFontDataUrl: '/pdfjs/standard_fonts/', wasmUrl: '/pdfjs/wasm/', iccUrl: '/pdfjs/iccs/' })
    t.promise.then(setDoc, e => setError(e?.name === 'PasswordException' ? 'الملف محمي بكلمة مرور؛ نزّلوه لفتحه' : 'تعذرت معاينة الملف؛ قد يكون تالفاً. يمكن تنزيل النسخة الأصلية.'))
    return () => { t.destroy() }
  }, [id])

  useEffect(() => {
    if (!stage.current) return
    const o = new ResizeObserver(([e]) => setWidth(Math.round(e.contentRect.width)))
    o.observe(stage.current)
    return () => o.disconnect()
  }, [doc])

  useEffect(() => {
    if (!doc || !width || !canvas.current) return
    let task: pdfjs.RenderTask | undefined, stop = false
    doc.getPage(page).then(p => {
      if (stop) return
      const base = p.getViewport({ scale: 1 })
      const scale = ((width - 24) / base.width) * zoom, dpr = Math.min(window.devicePixelRatio || 1, 2)
      const v = p.getViewport({ scale: scale * dpr })
      const c = canvas.current!
      c.width = v.width; c.height = v.height
      c.style.width = `${v.width / dpr}px`; c.style.height = `${v.height / dpr}px`
      task = p.render({ canvas: c, viewport: v })
      task.promise.catch(() => {})
    })
    return () => { stop = true; task?.cancel() }
  }, [doc, page, zoom, width])

  if (error) return <Empty title={error} />
  if (!doc) return <Loading />
  const go = (n: number) => { setPage(Math.min(doc.numPages, Math.max(1, n))); stage.current?.scrollTo(0, 0) }
  return (
    <div className="viewer">
      <div className="viewer-bar">
        <Button kind="quiet" icon={<ChevronRight size={18} />} disabled={page <= 1} onClick={() => go(page - 1)} aria-label="الصفحة السابقة" />
        <span className="viewer-page"><input type="number" min={1} max={doc.numPages} value={page} onChange={e => go(+e.target.value || 1)} aria-label="رقم الصفحة" /> / {doc.numPages}</span>
        <Button kind="quiet" icon={<ChevronLeft size={18} />} disabled={page >= doc.numPages} onClick={() => go(page + 1)} aria-label="الصفحة التالية" />
        <i className="sep" />
        <Button kind="quiet" icon={<ZoomOut size={18} />} onClick={() => setZoom(z => Math.max(0.4, z / 1.2))} aria-label="تصغير" />
        <span className="zoom">{Math.round(zoom * 100)}%</span>
        <Button kind="quiet" icon={<ZoomIn size={18} />} onClick={() => setZoom(z => Math.min(5, z * 1.2))} aria-label="تكبير" />
        <Button kind="quiet" icon={<Maximize size={18} />} onClick={() => setZoom(1)}>ملاءمة</Button>
      </div>
      <div className="viewer-stage" ref={stage}><canvas ref={canvas} /></div>
    </div>
  )
}
