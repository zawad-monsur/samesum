import { useEffect, useMemo, useState } from 'react'
import { api, message, type Design, type FoundReport, type Inventory, type Outcome, type Report, type RowsFrom, type System } from './api'
import { Bar } from './App'
import { Look, plainLayout, StyleChoice } from './Look'

type Filter = 'all' | 'ready' | 'check' | 'unreadable' | 'unused' | 'alike'
type Status = FoundReport['readiness'] | Outcome
const tests: Record<Filter, (r: FoundReport, status: Status) => boolean> = {
  all: () => true,
  ready: (_, s) => s === 'ready' || s === 'converted',
  check: (_, s) => s === 'check',
  unreadable: (_, s) => s === 'unreadable' || s === 'failed',
  unused: (r) => r.usedBy.length === 0,
  alike: (r) => r.alike.length > 0,
}
export const rowsFrom: Record<RowsFrom, string> = { page: 'The page', database: 'The database', command: 'The database, own SQL', nowhere: 'No table' }
const many = (n: number, one: string, more = one + 's') => `${n} ${n === 1 ? one : more}`

export function SystemView({ first, opened, close }: { first: System; opened: (r: Report) => void; close: () => void }) {
  const [system, setSystem] = useState(first)
  const [error, setError] = useState('')
  const working = system.state !== 'idle'

  useEffect(() => {
    if (!working) return
    let gone = false
    const timer = setInterval(() => { api.system(first.id).then((s) => { if (!gone) { setSystem(s); setError('') } }, (e) => { if (!gone) setError(message(e)) }) }, 500)
    return () => { gone = true; clearInterval(timer) }
  }, [working, first.id])

  return (
    <>
      <Bar><span className="file" title={system.name}>{system.name}</span><button type="button" className="quiet" onClick={close}>Close</button></Bar>
      <main className="page">
        {(error || system.error) && <p className="error" role="alert">{error || system.error}</p>}
        {system.found ? <Found system={system} found={system.found} started={setSystem} opened={opened} />
          : working && <Progress title={`Reading ${system.name}`} detail={system.total ? `${system.done} of ${many(system.total, 'report')}` : 'Looking for reports'} done={system.done} total={system.total} />}
      </main>
    </>
  )
}

function Progress({ title, detail, done, total }: { title: string; detail: string; done: number; total: number }) {
  return <section className="progress" aria-live="polite"><h2>{title}</h2><progress max={total || 1} value={total ? done : undefined} aria-label={title} /><p className="figure">{detail}</p></section>
}

function Found({ system, found, started, opened }: { system: System; found: Inventory; started: (s: System) => void; opened: (r: Report) => void }) {
  const [filter, setFilter] = useState<Filter>('all')
  const [search, setSearch] = useState('')
  const [chosen, setChosen] = useState(() => new Set(found.reports.filter((r) => r.readiness !== 'unreadable').map((r) => r.path)))
  const [shown, setShown] = useState<string>()
  const [design, setDesign] = useState<Design>({ style: 'same', accent: '#1F5F5B', edits: { objects: [], added: [], formulas: {} }, layout: plainLayout })
  const [error, setError] = useState('')
  const results = useMemo(() => new Map(system.results.map((r) => [r.path, r])), [system.results])
  const statusOf = (r: FoundReport): Status => results.get(r.path.replace(/\.rpt$/i, ''))?.outcome ?? r.readiness
  const after = system.results.length > 0
  const filters: Record<Filter, string> = {
    all: 'Reports', ready: after ? 'Converted cleanly' : 'Ready to convert', check: after ? 'Converted, check them' : 'Convert, then check',
    unreadable: after ? 'Did not convert' : 'Could not be read', unused: 'Not found in code', alike: 'Nearly the same as another',
  }
  const text = search.trim().toLowerCase()
  const list = found.reports.filter((r) => tests[filter](r, statusOf(r)) && (!text || r.path.toLowerCase().includes(text) || r.usedBy.some((u) => u.file.toLowerCase().includes(text))))
  const all = list.length > 0 && list.every((r) => chosen.has(r.path))
  const copies = found.files - found.reports.length
  const ownData = found.reports.filter((r) => r.rowsFrom === 'database' || r.rowsFrom === 'command').length

  const pick = (paths: string[], on: boolean) => { const next = new Set(chosen); for (const p of paths) if (on) next.add(p); else next.delete(p); setChosen(next) }
  async function act(work: () => Promise<void>) { setError(''); try { await work() } catch (e) { setError(message(e)) } }

  if (found.reports.length === 0) return <section className="progress"><h2>No Crystal reports here</h2><p>{many(found.codeFiles, 'code file')} read, but no .rpt file. Reports are sometimes kept in a folder of their own beside the project. Close this and choose that one.</p></section>

  return (
    <>
      <header className="found">
        <h1>{many(found.reports.length, 'Crystal report')} in {found.name}</h1>
        <p className="lead">
          {[found.kinds.join(' and '), found.crystalVersions.length > 0 && `Crystal runtime ${found.crystalVersions.join(', ')}`, `${many(found.codeFiles, 'code file')} read`, copies > 0 && `${many(copies, 'identical copy', 'identical copies')} left out`].filter(Boolean).join(' · ')}
        </p>
        <a className="quiet button" href={`/api/systems/${system.id}/inventory.html`} download>Download this list</a>
      </header>

      <div className="tally" role="group" aria-label="Show">
        {(Object.keys(filters) as Filter[]).map((f) => {
          const n = found.reports.filter((r) => tests[f](r, statusOf(r))).length
          return <button key={f} type="button" aria-pressed={filter === f} disabled={n === 0} onClick={() => setFilter(f)}><strong>{n}</strong>{filters[f]}</button>
        })}
      </div>

      <section className="convert" aria-labelledby="convert">
        {system.state === 'converting' ? <Progress title="Converting" detail={`${system.done} of ${many(system.total, 'report')}`} done={system.done} total={system.total} /> : (
          <>
            <h2 id="convert">Convert {many(chosen.size, 'report')}</h2>
            <div className="row">
              <StyleChoice name="system-style" design={design} change={(d) => setDesign({ ...design, ...d })} />
              <button type="button" className="primary" disabled={chosen.size === 0} onClick={() => void act(async () => started(await api.convertSystem(system.id, [...chosen], design)))}>Convert</button>
            </div>
            {design.style === 'beautified' && <Look design={design} change={(d) => setDesign({ ...design, ...d })} />}
            {!system.ready && <p className="hint">You get a zip with the new reports, a preview of each and an untouched copy of every original. Your own folder stays as it is.</p>}
          </>
        )}
        {error && <p className="error" role="alert">{error}</p>}
        {system.ready && system.state === 'idle' && <Done system={system} ownData={ownData} />}
      </section>

      <div className="finder">
        <label className="sr" htmlFor="search">Search reports</label>
        <input id="search" type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search by report or page…" />
        <span className="hint" aria-live="polite">{list.length === found.reports.length ? '' : `${list.length} shown`}</span>
      </div>
      <div className="scroll">
        <table className="reports">
          <thead><tr>
            <th className="tick"><label><span className="sr">Choose all shown</span><input type="checkbox" checked={all} onChange={(e) => pick(list.filter((r) => r.readiness !== 'unreadable').map((r) => r.path), e.target.checked)} /></label></th>
            <th>Report</th><th>Status</th><th>Size</th><th>Rows come from</th><th className="n">Used in</th><th><span className="sr">Open</span></th>
          </tr></thead>
          <tbody>
            {list.map((r) => {
              const result = results.get(r.path.replace(/\.rpt$/i, ''))
              const status = statusOf(r)
              return [
                <tr key={r.path} data-open={shown === r.path || undefined}>
                  <td className="tick"><label><span className="sr">Convert {r.name}</span><input type="checkbox" checked={chosen.has(r.path)} disabled={r.readiness === 'unreadable'} onChange={(e) => pick([r.path], e.target.checked)} /></label></td>
                  <td><button type="button" className="name" aria-expanded={shown === r.path} onClick={() => setShown(shown === r.path ? undefined : r.path)}><strong translate="no">{r.name}</strong><span className="hint" translate="no">{r.path.split('/').slice(0, -1).join('/') || '/'}</span></button></td>
                  <td><span className={`state ${status}`}>{{ ready: 'Ready', check: result ? 'Converted, check it' : 'Convert, then check', unreadable: 'Could not be read', converted: 'Converted', failed: 'Did not convert' }[status]}</span></td>
                  <td>{r.readiness === 'unreadable' ? '' : { small: 'Small', medium: 'Medium', large: 'Large' }[r.size]}</td>
                  <td>{rowsFrom[r.rowsFrom]}</td>
                  <td className="n">{r.usedBy.length || <span className="hint">none</span>}</td>
                  <td><button type="button" className="link" disabled={r.readiness === 'unreadable'} onClick={() => void act(async () => opened(await api.openFrom(system.id, r.path)))}>Open</button></td>
                </tr>,
                shown === r.path && <tr key={r.path + '+'} className="detail"><td /><td colSpan={6}><Detail report={r} notes={result?.notes ?? r.notes} figures={result?.figures} /></td></tr>,
              ]
            })}
          </tbody>
        </table>
        {list.length === 0 && <p className="empty">No report matches. <button type="button" className="link" onClick={() => { setSearch(''); setFilter('all') }}>Show all</button></p>}
      </div>

      <div className="aside">
        {found.missing.length > 0 && <details className="note"><summary>{many(found.missing.length, 'report')} the code asks for, but the file is missing</summary><ul>{found.missing.map((m) => <li key={m.name}><strong translate="no">{m.name}.rpt</strong> in {m.usedBy.map((u) => `${u.file}:${u.line}`).join(', ')}</li>)}</ul></details>}
        {found.wrongFolders.length > 0 && <details className="note"><summary>{many(found.wrongFolders.length, 'place')} in the code {found.wrongFolders.length === 1 ? 'looks' : 'look'} for a report in the wrong folder</summary><ul>{found.wrongFolders.map((w) => <li key={w.usedBy.file + w.usedBy.line} translate="no">{w.usedBy.file}:{w.usedBy.line} asks for <strong>{w.asked}</strong>. It is at {w.foundAt.join(', ')}</li>)}</ul></details>}
        {found.reports.some((r) => r.usedBy.length === 0) && <details className="note"><summary>“Not found in code” does not prove a report is unused</summary><p>A name can come from the database or be put together while the system runs.{found.builtNames.length > 0 && ` This system does that in ${found.builtNames.map((b) => `${b.file}:${b.line}`).join(', ')}.`}</p></details>}
        {found.crystalCode.length > 0 && <details className="note"><summary>{many(found.crystalCode.length, 'code file')} that work with Crystal directly</summary><ul>{found.crystalCode.map((f) => <li key={f} translate="no">{f}</li>)}</ul></details>}
        {found.skipped.length > 0 && <details className="note" open><summary>{many(found.skipped.length, 'place')} could not be opened and are not in the count</summary><ul>{found.skipped.map((f) => <li key={f} translate="no">{f}</li>)}</ul></details>}
      </div>
    </>
  )
}

function Done({ system, ownData }: { system: System; ownData: number }) {
  const count = (o: string) => system.results.filter((r) => r.outcome === o).length
  const [check, failed] = [count('check'), count('failed')]
  return (
    <div className="done" role="status">
      <h3>{many(system.results.length - failed, 'report')} converted{failed > 0 && `, ${failed} did not`}</h3>
      <p>{check > 0 ? `${check} of them need a look; the list below says why.` : 'None of them raised a warning.'} Previews are printed from made-up rows, so check each report against real output before you switch it on.</p>
      {ownData > 0 && <p>{many(ownData, 'report')} read the database by themselves. Their queries are in the zip for you to correct.</p>}
      <a className="primary button" href={`/api/systems/${system.id}/package.zip`} download>Download the zip</a>
    </div>
  )
}

function Detail({ report: r, notes, figures }: { report: FoundReport; notes: string[]; figures?: string }) {
  const has = ([[r.columns, 'column'], [r.formulas, 'formula'], [r.parameters, 'parameter'], [r.groups, 'group'], [r.subreports, 'subreport'], [r.crossTabs, 'cross-tab'], [r.charts, 'chart']] as const).filter(([n]) => n > 0)
  return (
    <div className="about">
      {notes.length > 0 && <ul className="why">{notes.map((n) => <li key={n}>{n}</li>)}</ul>}
      <dl className="facts">
        <div><dt>In it</dt><dd>{has.map(([n, w]) => many(n, w)).join(', ') || 'Text only'}</dd></div>
        {r.tables.length > 0 && <div><dt>Tables</dt><dd translate="no">{r.tables.join(', ')}</dd></div>}
        {figures && <div><dt>Figures matched</dt><dd>{figures}</dd></div>}
      </dl>
      {r.usedBy.length > 0 && <ul className="uses">{r.usedBy.slice(0, 12).map((u) => <li key={u.file + u.line}><span translate="no">{u.file}:{u.line}</span><code translate="no">{u.code}</code></li>)}{r.usedBy.length > 12 && <li>and {r.usedBy.length - 12} more</li>}</ul>}
      {r.alike.length > 0 && <p className="hint">Nearly the same as {r.alike.join(', ')}. One of them may be enough.</p>}
      {r.copies.length > 0 && <p className="hint">Same file also at {r.copies.join(', ')}</p>}
    </div>
  )
}
