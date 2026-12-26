import { useEffect, useRef, useState } from 'react'
import { api, message, type Checked, type Design, type Edits, type Live, type Rendered, type Report, type System } from './api'
import { Data } from './Data'
import { Layout } from './Layout'
import { LiveView } from '@switch'
import { Look, plainLayout } from './Look'
import { Pdf } from './Pdf'
import { Result, Verdict } from './Result'
import { Start } from './Start'
import { SystemView } from './SystemView'

const none: Edits = { objects: [], added: [], formulas: {} }
const tabs = { preview: 'Preview', edit: 'Edit', data: 'Rows', check: 'Check' }
type Tab = keyof typeof tabs

export function App() {
  const [report, setReport] = useState<Report>()
  const [comparing, setComparing] = useState(false)
  const [system, setSystem] = useState<System>()
  const [live, setLive] = useState<Live | null>()
  useEffect(() => { api.live().then((l) => setLive(l.running ? l : null), () => setLive(null)) }, [])
  if (live === undefined) return <Bar />
  // The system stays open underneath, with what was chosen and filtered in it.
  if (report || system) return (
    <>
      {report && <Workspace key={report.id} first={report} close={() => setReport(undefined)} back={system?.name} />}
      {system && <div hidden={!!report}><SystemView key={system.id} first={system} opened={setReport} close={() => { void api.closeSystem(system.id); setSystem(undefined) }} /></div>}
    </>
  )
  if (live) return <LiveView first={live} />
  if (comparing) return <><Bar><button type="button" className="quiet" onClick={() => setComparing(false)}>Back</button></Bar><main className="page"><h1>Compare two outputs</h1><CheckForm run={(old, now, clock) => api.compare(old, now!, clock)} two /></main></>
  return <Start opened={setReport} scanned={setSystem} compare={() => setComparing(true)} />
}

export function Bar({ children }: { children?: React.ReactNode }) {
  return <header className="bar no-print"><span className="brand" translate="no">samesum</span>{children}</header>
}

function Workspace({ first, close, back }: { first: Report; close: () => void; back?: string }) {
  const [report, setReport] = useState(first)
  const [design, setDesign] = useState<Design>({ style: 'same', accent: '#1F5F5B', edits: none, layout: plainLayout })
  const [past, setPast] = useState<Edits[]>([])
  const [tab, setTab] = useState<Tab>('preview')
  const [rendered, setRendered] = useState<Rendered>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const edited = design.edits !== none

  useEffect(() => {
    const stop = new AbortController()
    setBusy(true)
    // Dragging the colour picker sends a change for every shade it passes.
    const wait = setTimeout(() => {
      api.render(report.id, design, stop.signal).then((r) => { setRendered(r); setError(''); setBusy(false) }, (e) => { if (!stop.signal.aborted) { setRendered(undefined); setError(message(e)); setBusy(false) } })
    }, 250)
    return () => { clearTimeout(wait); stop.abort() }
  }, [report, design])

  useEffect(() => {
    if (!edited) return
    const warn = (e: BeforeUnloadEvent) => e.preventDefault()
    addEventListener('beforeunload', warn)
    return () => removeEventListener('beforeunload', warn)
  }, [edited])

  const change = (edits: Edits) => { setPast([...past, design.edits]); setDesign({ ...design, edits }) }
  const undo = () => { setDesign({ ...design, edits: past.at(-1)! }); setPast(past.slice(0, -1)) }
  const failure = error && <p className="error" role="alert">{error}</p>

  return (
    <>
      <Bar>
        <span className="file" title={report.name}>{report.name}</span>
        <button type="button" className="quiet" onClick={() => { if (!edited || confirm('Close this report? Your edits are not saved.')) close() }}>{back ? `Back to ${back}` : 'Close'}</button>
      </Bar>
      <div className="tools no-print">
        <nav aria-label="Report">{(Object.keys(tabs) as Tab[]).map((t) => <button key={t} type="button" aria-current={tab === t ? 'page' : undefined} onClick={() => setTab(t)}>{tabs[t]}</button>)}</nav>
        <div className="segments" role="radiogroup" aria-label="Design">
          <label><input type="radio" name="style" checked={design.style === 'same'} onChange={() => setDesign({ ...design, style: 'same' })} />Same design</label>
          <label><input type="radio" name="style" checked={design.style === 'beautified'} onChange={() => setDesign({ ...design, style: 'beautified' })} />Beautified</label>
        </div>
        {past.length > 0 && <button type="button" className="quiet" onClick={undo}>Undo</button>}
        <Export report={report} design={design} />
        {design.style === 'beautified' && (
          <Look design={design} change={(look) => setDesign({ ...design, ...look })} />
        )}
      </div>
      <main className={tab === 'edit' ? 'page wide' : 'page'}>
        {tab === 'preview' && (
          <>
            {failure}
            {rendered?.check && <Verdict result={rendered.check}><span className="hint">against the unchanged design, on the same rows</span></Verdict>}
            {report.hasSampleData && <p className="note">These rows are made up. <button type="button" className="link" onClick={() => setTab('data')}>Use real rows</button></p>}
            {rendered && rendered.warnings.length > 0 && (
              <details className="note" open><summary>Look at these by eye</summary><ul>{[...new Set(rendered.warnings)].map((c) => <li key={c}>{c}</li>)}</ul></details>
            )}
            <div className="preview" aria-busy={busy}>{rendered ? <Pdf data={rendered.pdf} label="Preview" /> : !error && <div className="sheet skeleton" />}</div>
          </>
        )}
        {tab === 'edit' && <>{failure}{rendered?.check && <Verdict result={rendered.check}><span className="hint">against the unchanged design</span></Verdict>}<Layout report={report} layout={rendered?.layout ?? report.layout} style={design.style} edits={design.edits} change={change} /></>}
        {tab === 'data' && <Data report={report} loaded={(r) => { setReport(r); setTab('preview') }} />}
        <div hidden={tab !== 'check'}>
          <h2>Check against the old report</h2>
          <p className="lead">Export the old report from Crystal on the same rows, as PDF, Excel or CSV.</p>
          {report.hasSampleData && <p className="note">This report is still printing made-up rows, so real output will not match it. <button type="button" className="link" onClick={() => setTab('data')}>Use real rows</button></p>}
          <CheckForm run={(old, _, clock) => api.check(report.id, design, old, clock)} newName={`${report.name}, ${design.style === 'same' ? 'same design' : 'beautified'}`} stale={[report, design]} />
        </div>
      </main>
    </>
  )
}

function Export({ report, design }: { report: Report; design: Design }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const menu = useRef<HTMLDetailsElement>(null)
  async function run(format: string) {
    menu.current!.open = false
    setBusy(true)
    setError('')
    try { await api.export(report.id, format, design, report.name) } catch (e) { setError(message(e)) } finally { setBusy(false) }
  }
  return (
    <div className="export">
      <details ref={menu} onKeyDown={(e) => { if (e.key === 'Escape') { menu.current!.open = false; menu.current!.querySelector('summary')!.focus() } }} onBlur={(e) => { if (!e.currentTarget.contains(e.relatedTarget)) e.currentTarget.open = false }}>
        <summary className="primary">{busy && <i className="spin" />}Export</summary>
        <div>
          <button type="button" onClick={() => void run('rdl')}>Converted report (.rdl)</button>
          <button type="button" onClick={() => void run('microsoft')}>For Power BI and SSRS (.rdl)</button>
          <button type="button" onClick={() => void run('pdf')}>PDF</button>
          <button type="button" onClick={() => void run('xlsx')}>Excel</button>
          <button type="button" onClick={() => void run('csv')}>CSV</button>
        </div>
      </details>
      {error && <p className="error" role="alert">{error}</p>}
    </div>
  )
}

function CheckForm({ run, two, newName, stale }: { run: (old: File, now: File | undefined, ignoreClock: boolean) => Promise<Checked>; two?: boolean; newName?: string; stale?: unknown[] }) {
  const [old, setOld] = useState<File>()
  const [now, setNow] = useState<File>()
  const [clock, setClock] = useState(true)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [done, setDone] = useState<{ checked: Checked; old: string; new: string }>()
  // A verdict belongs to the design and rows it was reached on.
  useEffect(() => setDone(undefined), stale ?? [])

  async function submit(e: React.FormEvent) {
    e.preventDefault()
    if (!old || (two && !now)) return setError(two ? 'Choose both files.' : 'Choose the old report’s output.')
    setBusy(true)
    setError('')
    try { setDone({ checked: await run(old, now, clock), old: old.name, new: now?.name ?? newName ?? '' }) } catch (x) { setError(message(x)); setDone(undefined) } finally { setBusy(false) }
  }
  const types = '.pdf,.xlsx,.xls,.csv'
  return (
    <>
      <form className="check-form no-print" onSubmit={submit}>
        <label>Old output<input type="file" accept={types} onChange={(e) => setOld(e.target.files?.[0])} /></label>
        {two && <label>New output<input type="file" accept={types} onChange={(e) => setNow(e.target.files?.[0])} /></label>}
        <label className="check"><input type="checkbox" checked={clock} onChange={(e) => setClock(e.target.checked)} />Leave out the time and today’s date</label>
        {error && <p className="error" role="alert">{error}</p>}
        <button className="primary" disabled={busy}>{busy && <i className="spin" />}Compare</button>
      </form>
      {done && <Result checked={done.checked} oldName={done.old} newName={done.new} />}
    </>
  )
}
