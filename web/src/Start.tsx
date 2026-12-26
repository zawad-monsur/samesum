import { useState } from 'react'
import { api, message, type Report, type System } from './api'
import { Bar } from './App'

export function Start({ opened, scanned, compare }: { opened: (r: Report) => void; scanned: (s: System) => void; compare: () => void }) {
  const [busy, setBusy] = useState<'system' | 'report'>()
  const [error, setError] = useState('')
  const [path, setPath] = useState('')

  async function run(what: 'system' | 'report', work: () => Promise<void>) {
    setBusy(what)
    setError('')
    try { await work() } catch (e) { setError(message(e)); setBusy(undefined) }
  }
  const scan = (load: () => Promise<System>) => run('system', async () => scanned(await load()))
  const open = (load: () => Promise<Report>) => run('report', async () => opened(await load()))

  return (
    <>
      <Bar />
      <main className="page start">
        <header>
          <h1>Move off Crystal Reports without losing a figure.</h1>
          <p className="lead">Your files are read on this computer and never changed.</p>
        </header>
        <div className="offer">

          <section aria-labelledby="whole">
            <h2 id="whole">A whole system</h2>
            <p>Finds every Crystal report, where the code uses it and where its rows come from.</p>
            <label className="pick primary" aria-disabled={!!busy}>
              {/* Chrome, Edge, Firefox and Safari all have this, but not yet the types. */}
              <input type="file" disabled={!!busy} {...{ webkitdirectory: '' }} onChange={(e) => { const files = [...(e.target.files ?? [])]; e.target.value = ''; if (files.length) void scan(async () => api.scanFiles(files)) }} />
              {busy === 'system' && <i className="spin" />}Choose the project folder
            </label>
            <form className="path" onSubmit={(e) => { e.preventDefault(); if (path.trim()) void scan(() => api.scanFolder(path)) }}>
              <label>or paste its path<input value={path} onChange={(e) => setPath(e.target.value)} placeholder="C:\Projects\HRIS…" spellCheck={false} autoComplete="off" /></label>
              <button className="quiet" disabled={!!busy}>Scan</button>
            </form>
          </section>

          <section aria-labelledby="one">
            <h2 id="one">One report</h2>
            <div className="row">
              <label className="pick quiet" aria-disabled={!!busy}>
                <input type="file" accept=".rpt" disabled={!!busy} onChange={(e) => { const f = e.target.files?.[0]; e.target.value = ''; if (f) void open(() => api.open(f)) }} />
                {busy === 'report' && <i className="spin" />}Open a .rpt file
              </label>
              <button type="button" className="quiet" disabled={!!busy} onClick={() => void open(api.sample)}>Try the sample</button>
              <button type="button" className="quiet" onClick={compare}>Compare two outputs</button>
            </div>
          </section>
          {error && <p className="error" role="alert">{error}</p>}
        </div>
        <BeforeAfter />
      </main>
    </>
  )
}

/** The sample report in both designs, one over the other, with an edge to pull across. */
function BeforeAfter() {
  const [at, setAt] = useState(46)
  return (
    <figure className="wipe" style={{ '--at': `${at}%` } as React.CSSProperties}>
      <div>
        <img src="/after.webp" width="900" height="900" alt="The sample sales report, beautified" />
        <img src="/before.webp" width="900" height="900" alt="The same report in its original design" className="old" />
        <span className="edge" aria-hidden="true" />
        <input type="range" min="0" max="100" value={at} aria-label="Show more of the original or the new design" onChange={(e) => setAt(+e.target.value)} />
      </div>
      <figcaption><span>Same design</span><strong>269 figures, all the same</strong><span>Beautified</span></figcaption>
    </figure>
  )
}
