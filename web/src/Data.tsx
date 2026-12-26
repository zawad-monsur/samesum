import { useState } from 'react'
import { api, message, type Report } from './api'

export function Data({ report, loaded }: { report: Report; loaded: (r: Report) => void }) {
  const [from, setFrom] = useState<'files' | 'sql'>('files')
  const [files, setFiles] = useState<Record<string, File>>({})
  const [connection, setConnection] = useState('')
  const [queries, setQueries] = useState(() => Object.fromEntries(report.tables.map((t) => [t.key, t.sql])))
  const [parameters, setParameters] = useState(() => Object.fromEntries(report.parameters.map((p) => [p.name, p.value])))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function submit(e: React.FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError('')
    try {
      loaded(from === 'files' ? await api.files(report.id, files, parameters) : await api.sql(report.id, connection.trim(), queries, parameters))
    } catch (x) { setError(message(x)) } finally { setBusy(false) }
  }

  return (
    <form className="data" onSubmit={submit}>
      <h2>Rows for this report</h2>
      <p className="lead">{report.hasSampleData ? 'It is printing made-up rows. To prove the figures, give it the same rows the old report was run on.' : 'It is printing the rows you loaded.'}</p>

      {report.parameters.length > 0 && (
        <fieldset><legend>Parameters</legend>
          {report.parameters.map((p) => <label key={p.name}>{p.prompt || p.name}<input value={parameters[p.name] ?? ''} placeholder={p.type.startsWith('Date') ? '2026-12-31' : undefined} onChange={(e) => setParameters({ ...parameters, [p.name]: e.target.value })} /></label>)}
        </fieldset>
      )}

      <div className="segments" role="radiogroup" aria-label="Where the rows come from">
        <label><input type="radio" name="from" checked={from === 'files'} onChange={() => setFrom('files')} />CSV or Excel</label>
        <label><input type="radio" name="from" checked={from === 'sql'} onChange={() => setFrom('sql')} />SQL Server</label>
      </div>
      {from === 'sql' && (
        <label>Connection string
          <input type="password" autoComplete="off" spellCheck={false} value={connection} onChange={(e) => setConnection(e.target.value)} placeholder="Server=…;Database=…;Integrated Security=true" />
          <span className="hint">Kept in memory for this request only. Use a read-only login: queries are rolled back, but that does not undo everything a query can do.</span>
        </label>
      )}

      {report.tables.map((t) => (
        <fieldset key={t.key}><legend>{t.name}{t.subreport && ` (subreport ${t.subreport})`}</legend>
          {from === 'files'
            ? <label>File<input type="file" accept=".csv,.xlsx,.xls" onChange={(e) => { const f = e.target.files?.[0]; if (f) setFiles({ ...files, [t.key]: f }) }} /></label>
            : <label>Query<textarea rows={4} spellCheck={false} value={queries[t.key]} onChange={(e) => setQueries({ ...queries, [t.key]: e.target.value })} /></label>}
          <p className="hint">Needs {t.columns.map((c) => c.name).join(', ')}.</p>
        </fieldset>
      ))}
      {error && <p className="error" role="alert">{error}</p>}
      <button className="primary" disabled={busy}>{busy && <i className="spin" />}{from === 'files' && report.parameters.length > 0 && Object.keys(files).length === 0 ? 'Use these parameters' : 'Load rows'}</button>
    </form>
  )
}
