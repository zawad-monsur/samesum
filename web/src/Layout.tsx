import { useEffect, useRef, useState } from 'react'
import type { Align, Edits, Layout as Placed, NewText, ObjectEdit, Report, ReportObject, Style } from './api'

const STEP = 20
const names: Record<string, string> = {
  ReportHeader: 'Report header', PageHeader: 'Page header', GroupHeader: 'Group header', Details: 'Details', GroupFooter: 'Group footer', ReportFooter: 'Report footer', PageFooter: 'Page footer',
}
type Item = Omit<ReportObject, 'align'> & { align: string; hidden: boolean; changed: boolean; added?: number }

// Text this light stands on a coloured band in print, which the builder does not draw.
const isLight = (color: string) => [1, 3, 5].every((i) => parseInt(color.slice(i, i + 2), 16) > 190)
const applies = (e: ObjectEdit, style: Style) => !e.only || e.only === style

function items(layout: Placed, edits: Edits, style: Style): Item[] {
  const byId = new Map<string, ObjectEdit>()
  for (const e of edits.objects) if (applies(e, style)) byId.set(e.id, { ...byId.get(e.id), ...e })
  return [
    ...layout.objects.map((o): Item => {
      const edit = byId.get(o.id)
      return { ...o, hidden: false, ...edit, changed: !!edit } as Item
    }),
    ...edits.added.map((a, i): Item => ({ ...a, id: `added${i}`, name: 'Added text', kind: 'Text', italic: false, color: null, align: 'left', hiddenWhen: null, hidden: false, changed: true, added: i })),
  ]
}

/** Shows the report as the chosen design lays it out, with edits not printed yet on top. */
export function Layout({ report, layout, style, edits, change }: { report: Report; layout: Placed; style: Style; edits: Edits; change: (next: Edits) => void }) {
  const [selected, setSelected] = useState<string>()
  const [drag, setDrag] = useState<{ id: string; x: number; y: number; left: number; top: number; dx: number; dy: number }>()
  const canvas = useRef<HTMLDivElement>(null)
  const inner = layout.page.width - layout.page.left - layout.page.right
  const all = items(layout, edits, style)
  const chosen = all.find((o) => o.id === selected)

  function update(item: Item, values: Partial<ObjectEdit>) {
    if (item.added !== undefined) {
      const { text, left, top, width, height, fontSize, bold } = { ...item, ...values }
      const added = edits.added.map((a, i): NewText => (i === item.added ? { sectionId: a.sectionId, text, left, top, width, height, fontSize, bold } : a))
      return change({ ...edits, added })
    }
    const only = 'left' in values || 'top' in values || 'width' in values || 'height' in values ? style : undefined
    const current = edits.objects.find((e) => e.id === item.id && e.only === only)
    change({ ...edits, objects: [...edits.objects.filter((e) => e !== current), { ...current, ...values, id: item.id, only }] })
  }
  function reset(item: Item) {
    if (item.added === undefined) return change({ ...edits, objects: edits.objects.filter((e) => e.id !== item.id || !applies(e, style)) })
    setSelected(undefined)
    change({ ...edits, added: edits.added.filter((_, i) => i !== item.added) })
  }
  function add() {
    const sectionId = chosen?.sectionId ?? layout.sections.find((s) => !s.hidden && s.height > 0)?.id ?? 's0'
    change({ ...edits, added: [...edits.added, { sectionId, text: 'New text', left: 0, top: 0, width: 2400, height: 240, fontSize: 10, bold: false }] })
    setSelected(`added${edits.added.length}`)
  }

  const twips = () => inner / canvas.current!.clientWidth
  const snap = (value: number) => Math.max(0, Math.round(value / STEP) * STEP)

  function keys(e: React.KeyboardEvent, item: Item) {
    const by = e.shiftKey ? 5 * STEP : STEP
    const move = { ArrowLeft: [-by, 0], ArrowRight: [by, 0], ArrowUp: [0, -by], ArrowDown: [0, by] }[e.key]
    if (!move) return
    e.preventDefault()
    update(item, { left: Math.max(0, item.left + move[0]!), top: Math.max(0, item.top + move[1]!) })
  }

  return (
    <div className="builder">
      <div className="canvas-scroll">
        <div className="canvas" ref={canvas} style={{ ['--twip' as string]: `calc(100cqw / ${inner})` }}>
          {layout.sections.map((s) => {
            const own = all.filter((o) => o.sectionId === s.id)
            const height = Math.max(s.height, ...own.map((o) => o.top + o.height))
            if (height === 0) return null
            return (
              <section key={s.id} aria-label={names[s.type] ?? s.type}>
                <h4>{names[s.type] ?? s.type}{s.type.startsWith('Group') && ` ${s.level + 1}`}{s.hidden && ', hidden'}</h4>
                <div className="band" style={{ height: `calc(${height} * var(--twip))` }} onPointerDown={(e) => { if (e.target === e.currentTarget) setSelected(undefined) }}>
                  {own.map((o) => {
                    const moving = drag?.id === o.id ? drag : undefined
                    return (
                      <button key={o.id} type="button" className={`object ${o.kind.toLowerCase()}`} aria-pressed={selected === o.id} data-hidden={o.hidden || undefined} data-changed={o.changed || undefined}
                        title={o.name} aria-label={`${o.name}, ${o.text || o.kind}`}
                        style={{
                          left: `calc(${o.left} * var(--twip))`, top: `calc(${o.top} * var(--twip))`, width: `calc(${o.width} * var(--twip))`, height: `calc(${o.height} * var(--twip))`,
                          fontSize: `calc(${o.fontSize * 20} * var(--twip))`, fontWeight: o.bold ? 700 : 400, fontStyle: o.italic ? 'italic' : undefined, color: o.color ?? undefined, background: o.color && isLight(o.color) ? 'var(--soft)' : undefined, textAlign: o.align === 'default' ? 'left' : (o.align as Align),
                          transform: moving && `translate(${moving.dx}px, ${moving.dy}px)`,
                        }}
                        onFocus={() => setSelected(o.id)} onClick={() => setSelected(o.id)} onKeyDown={(e) => keys(e, o)}
                        onPointerDown={(e) => {
                          // On a touch screen a drag scrolls, unless the object was picked first.
                          if (e.pointerType !== 'mouse' && selected !== o.id) return
                          e.currentTarget.setPointerCapture(e.pointerId)
                          setDrag({ id: o.id, x: e.clientX, y: e.clientY, left: o.left, top: o.top, dx: 0, dy: 0 })
                        }}
                        onPointerMove={(e) => moving && setDrag({ ...moving, dx: e.clientX - moving.x, dy: e.clientY - moving.y })}
                        onPointerCancel={() => setDrag(undefined)}
                        onPointerUp={() => {
                          if (!moving) return
                          setDrag(undefined)
                          if (Math.abs(moving.dx) + Math.abs(moving.dy) < 3) return
                          update(o, { left: snap(moving.left + moving.dx * twips()), top: snap(moving.top + moving.dy * twips()) })
                        }}>
                        {o.text}
                      </button>
                    )
                  })}
                </div>
              </section>
            )
          })}
        </div>
      </div>
      <aside className="inspector">
        <button type="button" className="quiet" onClick={add}>Add text</button>
        {chosen ? <Inspector key={chosen.id} item={chosen} update={(v) => update(chosen, v)} reset={() => reset(chosen)} /> : <p className="hint">Pick something on the page to change it. Drag it, or move it with the arrow keys.</p>}
        <Formulas report={report} edits={edits} change={change} />
      </aside>
    </div>
  )
}

function Inspector({ item, update, reset }: { item: Item; update: (v: Partial<ObjectEdit>) => void; reset: () => void }) {
  const words = item.kind === 'Text' || item.kind === 'Field'
  const inches = (label: string, key: 'left' | 'top' | 'width' | 'height') => (
    <Field label={label} value={(item[key] / 1440).toFixed(2)} numeric commit={(v) => { const n = Number(v); if (v.trim() && Number.isFinite(n) && n >= 0) update({ [key]: Math.round(n * 1440) }) }} />
  )
  return (
    <div className="fields">
      <h3>{item.name}</h3>
      {item.kind === 'Text' && <Field label="Text" value={item.text} commit={(text) => update({ text })} />}
      {item.kind === 'Field' && <p className="hint">Shows <code>{item.text}</code></p>}
      {item.hiddenWhen && <p className="hint">Hidden when <code>{item.hiddenWhen}</code></p>}
      <fieldset className="four"><legend>Place and size, inches</legend>{inches('Left', 'left')}{inches('Top', 'top')}{inches('Width', 'width')}{inches('Height', 'height')}</fieldset>
      {words && (
        <>
          <div className="four">
            <Field label="Size, pt" value={String(item.fontSize)} numeric commit={(v) => { const n = Number(v); if (n >= 4 && n <= 96) update({ fontSize: n }) }} />
            {item.added === undefined && <label>Colour<input type="color" value={item.color ?? '#000000'} onChange={(e) => update({ color: e.target.value })} /></label>}
            {item.added === undefined && (
              <label>Align
                <select value={item.align === 'default' ? '' : item.align} onChange={(e) => update({ align: e.target.value as Align })}>
                  <option value="" disabled>As in file</option><option value="left">Left</option><option value="center">Centre</option><option value="right">Right</option>
                </select>
              </label>
            )}
          </div>
          <label className="check"><input type="checkbox" checked={item.bold} onChange={(e) => update({ bold: e.target.checked })} />Bold</label>
          {item.added === undefined && <label className="check"><input type="checkbox" checked={item.italic} onChange={(e) => update({ italic: e.target.checked })} />Italic</label>}
        </>
      )}
      {item.added === undefined && <label className="check"><input type="checkbox" checked={item.hidden} onChange={(e) => update({ hidden: e.target.checked })} />Hide it</label>}
      {item.changed && <button type="button" className="quiet" onClick={reset}>{item.added === undefined ? 'Put back as it was' : 'Remove this text'}</button>}
    </div>
  )
}

function Formulas({ report, edits, change }: { report: Report; edits: Edits; change: (e: Edits) => void }) {
  if (report.formulas.length === 0) return null
  return (
    <details>
      <summary>{report.formulas.length} formula{report.formulas.length > 1 && 's'}</summary>
      {report.formulas.map((f) => {
        const { [f.name]: edited, ...others } = edits.formulas
        return (
          <div key={f.name} className="fields">
            <Field label={`@${f.name}`} value={edited ?? f.text} long commit={(text) => change({ ...edits, formulas: text === f.text ? others : { ...others, [f.name]: text } })} />
            {edited !== undefined && <button type="button" className="quiet" onClick={() => change({ ...edits, formulas: others })}>Put back as it was</button>}
          </div>
        )
      })}
    </details>
  )
}

/** Typing is not applied until it is finished, because each change prints the report again. */
function Field({ label, value, commit, numeric, long }: { label: string; value: string; commit: (v: string) => void; numeric?: boolean; long?: boolean }) {
  const [text, setText] = useState(value)
  useEffect(() => setText(value), [value])
  const done = () => { if (text !== value) { commit(text); if (numeric) setText(value) } }
  return (
    <label>{label}
      {long
        ? <textarea rows={Math.min(12, text.split('\n').length + 1)} spellCheck={false} value={text} onChange={(e) => setText(e.target.value)} onBlur={done} onKeyDown={(e) => { if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) done() }} />
        : <input value={text} inputMode={numeric ? 'decimal' : undefined} onChange={(e) => setText(e.target.value)} onBlur={done} onKeyDown={(e) => { if (e.key === 'Enter') done() }} />}
    </label>
  )
}
