import * as pdfjs from 'pdfjs-dist'
import workerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import { useEffect, useRef, useState } from 'react'
import type { Kind, Mark } from './api'

pdfjs.GlobalWorkerOptions.workerSrc = workerUrl

export interface Highlight { mark: Mark; kind: Kind; index: number }
interface Props { data: string; label: string; highlights?: Highlight[]; active?: number; onPick?: (index: number) => void }

export function Pdf({ data, label, highlights = [], active, onPick }: Props) {
  const [doc, setDoc] = useState<pdfjs.PDFDocumentProxy>()
  const [failed, setFailed] = useState(false)
  const box = useRef<HTMLDivElement>(null)

  useEffect(() => {
    const task = pdfjs.getDocument({ data: Uint8Array.from(atob(data), (c) => c.charCodeAt(0)) })
    let current = true
    // The pages shown stay until the new ones are ready, so an edit does not make the page blink.
    task.promise.then((d) => { if (current) { setDoc(d); setFailed(false) } }, () => { if (current) setFailed(true) })
    return () => { current = false; void task.destroy() }
  }, [data])

  useEffect(() => {
    if (active === undefined) return
    const smooth = !matchMedia('(prefers-reduced-motion: reduce)').matches
    const mark = box.current?.querySelector<HTMLElement>(`[data-mark="${active}"]`)
    if (mark && box.current) box.current.scrollTo({ top: mark.offsetTop + mark.offsetParent!.parentElement!.offsetTop - box.current.clientHeight / 2, behavior: smooth ? 'smooth' : 'auto' })
  }, [active, doc])

  return (
    <div className="pdf" ref={box} role="region" aria-label={label} tabIndex={0}>
      {failed && <p className="error" role="alert">This PDF could not be shown.</p>}
      {!doc && !failed && <div className="sheet skeleton" />}
      {doc && Array.from({ length: doc.numPages }, (_, i) => (
        <Page key={i} doc={doc} number={i + 1} highlights={highlights.filter((h) => h.mark.page === i + 1)} active={active} onPick={onPick} />
      ))}
    </div>
  )
}

function Page({ doc, number, highlights, active, onPick }: { doc: pdfjs.PDFDocumentProxy; number: number; highlights: Highlight[]; active?: number; onPick?: (i: number) => void }) {
  const canvas = useRef<HTMLCanvasElement>(null)
  const holder = useRef<HTMLDivElement>(null)
  const [size, setSize] = useState({ width: 612, height: 792 })
  const [near, setNear] = useState(false)

  useEffect(() => {
    const watch = new IntersectionObserver(([entry]) => { if (entry?.isIntersecting) setNear(true) }, { rootMargin: '800px' })
    watch.observe(holder.current!)
    return () => watch.disconnect()
  }, [])

  useEffect(() => {
    let task: pdfjs.RenderTask | undefined
    let current = true
    void doc.getPage(number).then(async (page) => {
      const plain = page.getViewport({ scale: 1 })
      if (!current) return
      setSize({ width: plain.width, height: plain.height })
      if (!near) return
      const viewport = page.getViewport({ scale: Math.min(2.5, (holder.current!.clientWidth / plain.width) * devicePixelRatio) })
      const off = document.createElement('canvas')
      off.width = viewport.width
      off.height = viewport.height
      task = page.render({ canvas: off, viewport })
      await task.promise
      if (!current || !canvas.current) return
      canvas.current.width = off.width
      canvas.current.height = off.height
      canvas.current.getContext('2d')!.drawImage(off, 0, 0)
    }).catch(() => undefined) // Cancelled, or the document was replaced.
    return () => { current = false; task?.cancel() }
  }, [doc, number, near])

  const percent = (value: number, of: number) => `${(value / of) * 100}%`
  return (
    <div className="sheet" ref={holder} style={{ aspectRatio: `${size.width} / ${size.height}` }}>
      <canvas ref={canvas} role="img" aria-label={`Page ${number} of ${doc.numPages}`} />
      {highlights.map(({ mark, kind, index }) => (
        <button key={index} type="button" data-mark={index} className={`mark ${kind}`} aria-pressed={active === index} aria-label={`Difference ${index + 1}`} onClick={() => onPick?.(index)}
          style={{ left: percent(mark.left - 2, size.width), top: percent(mark.top - 2, size.height), width: percent(mark.width + 4, size.width), height: percent(mark.height + 4, size.height) }} />
      ))}
    </div>
  )
}
