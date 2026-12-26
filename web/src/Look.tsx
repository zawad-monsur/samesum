import type { Arrangement, Design } from './api'

export const plainLayout: Arrangement = { table: 'striped', rows: 'roomy', fitColumns: true, landscape: false }

export function Look({ design, change }: { design: Design; change: (look: Partial<Design>) => void }) {
  const arrange = (layout: Partial<Arrangement>) => change({ layout: { ...design.layout, ...layout } })
  return (
    <fieldset className="look"><legend className="sr">Look</legend>
      <label>Colour<input type="color" value={design.accent} onChange={(e) => change({ accent: e.target.value })} /></label>
      <label>Table<select value={design.layout.table} onChange={(e) => arrange({ table: e.target.value as Arrangement['table'] })}><option value="striped">Striped</option><option value="grid">Grid</option><option value="lines">Lines</option></select></label>
      <label>Rows<select value={design.layout.rows} onChange={(e) => arrange({ rows: e.target.value as Arrangement['rows'] })}><option value="roomy">Roomy</option><option value="compact">Compact</option></select></label>
      <label className="check"><input type="checkbox" checked={design.layout.fitColumns} onChange={(e) => arrange({ fitColumns: e.target.checked })} />Fit columns to page</label>
      <label className="check"><input type="checkbox" checked={design.layout.landscape} onChange={(e) => arrange({ landscape: e.target.checked })} />Turn page sideways</label>
    </fieldset>
  )
}

export function StyleChoice({ design, change, name }: { design: Design; change: (look: Partial<Design>) => void; name: string }) {
  return (
    <div className="segments" role="radiogroup" aria-label="Design">
      <label><input type="radio" name={name} checked={design.style === 'same'} onChange={() => change({ style: 'same' })} />Same design</label>
      <label><input type="radio" name={name} checked={design.style === 'beautified'} onChange={() => change({ style: 'beautified' })} />Beautified</label>
    </div>
  )
}
