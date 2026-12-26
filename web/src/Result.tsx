import { useState } from 'react'
import type { Checked, Comparison, Difference, Kind } from './api'
import { Pdf, type Highlight } from './Pdf'

const verdicts = { same: 'Same', review: 'Needs a look', different: 'Different', cannotTell: 'Cannot tell' }
const kinds: Record<Kind, string> = { number: 'Figure', rounding: 'Rounding', missing: 'Missing line', extra: 'Extra line', text: 'Wording', moved: 'Moved' }
const money = new Intl.NumberFormat('en', { maximumFractionDigits: 6 })
const SHOWN = 200

export function Verdict({ result, children }: { result: Comparison; children?: React.ReactNode }) {
  return (
    <div className={`verdict ${result.verdict}`} role="status">
      <strong>{verdicts[result.verdict]}</strong>
      <span>{result.summary}</span>
      {children}
    </div>
  )
}

export function Result({ checked, oldName, newName }: { checked: Checked; oldName: string; newName: string }) {
  const { result, oldPdf, newPdf } = checked
  const [active, setActive] = useState<number>()
  const side = (which: 'oldMark' | 'newMark') =>
    result.differences.flatMap((d, index): Highlight[] => (d[which] ? [{ mark: d[which], kind: d.kind, index }] : []))

  return (
    <article className="result">
      <Verdict result={result}><button type="button" className="quiet no-print" onClick={() => window.print()}>Print sign-off</button></Verdict>
      <dl className="facts">
        <div><dt>Old</dt><dd>{oldName}</dd></div>
        <div><dt>New</dt><dd>{newName}</dd></div>
        <div><dt>Figures matched</dt><dd>{result.numbersMatched} of {result.numbersOld}</dd></div>
        <div><dt>Checked</dt><dd>{new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date())}</dd></div>
      </dl>

      {result.differences.length > 0 && <Differences all={result.differences} active={active} pick={setActive} />}

      {(oldPdf || newPdf) && (
        <div className="pair no-print">
          <figure><figcaption>Old</figcaption>{oldPdf ? <Pdf data={oldPdf} label="Old report" highlights={side('oldMark')} active={active} onPick={setActive} /> : <p className="hint">Only PDFs are shown here.</p>}</figure>
          <figure><figcaption>New</figcaption>{newPdf ? <Pdf data={newPdf} label="New report" highlights={side('newMark')} active={active} onPick={setActive} /> : <p className="hint">Only PDFs are shown here.</p>}</figure>
        </div>
      )}

      {result.totals.length > 0 && (
        <section>
          <h3>Columns added up on both sides</h3>
          <div className="scroll">
            <table>
              <thead><tr><th>Column</th><th className="n">Old</th><th className="n">New</th><th className="n">Off by</th></tr></thead>
              <tbody>
                {result.totals.map((t, i) => (
                  <tr key={i} className={t.gap ? 'off' : ''}><td>{t.label}</td><td className="n">{money.format(t.oldTotal)}</td><td className="n">{money.format(t.newTotal)}</td><td className="n">{t.gap ? money.format(t.gap) : '0'}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="hint">A cross-check only. Subtotals on the page are added in too, so these are not business totals.</p>
        </section>
      )}

      {result.ignored.length > 0 && (
        <details><summary>{result.ignored.length} left out of the check</summary><ul>{result.ignored.slice(0, SHOWN).map((t, i) => <li key={i}>{t}</li>)}</ul></details>
      )}
      <p className="hint">This compares the text in the two files. It cannot see text that is covered, cut off or drawn as a picture, so look at the pages too.</p>
      <p className="sign">Checked by <span /> Date <span /></p>
    </article>
  )
}

function Differences({ all, active, pick }: { all: Difference[]; active?: number; pick: (i: number) => void }) {
  return (
    <section>
      <h3>Differences</h3>
      <div className="scroll tall">
        <table className="differences">
          <thead><tr><th>What</th><th>Old</th><th>New</th><th>On the line</th></tr></thead>
          <tbody>
            {all.slice(0, SHOWN).map((d, i) => (
              <tr key={i} aria-selected={active === i} onClick={() => pick(i)}>
                <td><button type="button" className={`kind ${d.kind}`} onClick={() => pick(i)}>{kinds[d.kind]}</button></td>
                <td className="figure">{d.old || '—'}</td><td className="figure">{d.new || '—'}</td><td className="line">{d.line}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {all.length > SHOWN && <p className="hint">The first {SHOWN} of {all.length} are listed.</p>}
    </section>
  )
}
