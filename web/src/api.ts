export type Style = 'same' | 'beautified'
export type Align = 'left' | 'center' | 'right'
export interface ObjectEdit {
  id: string; /** The design a move belongs to. */ only?: Style; text?: string; hidden?: boolean; left?: number; top?: number; width?: number; height?: number
  fontSize?: number; bold?: boolean; italic?: boolean; color?: string; align?: Align
}
export interface NewText { sectionId: string; text: string; left: number; top: number; width: number; height: number; fontSize: number; bold: boolean }
export interface Edits { objects: ObjectEdit[]; added: NewText[]; formulas: Record<string, string> }
export interface Arrangement { table: 'striped' | 'grid' | 'lines'; rows: 'roomy' | 'compact'; fitColumns: boolean; landscape: boolean }
export interface Design { style: Style; accent: string; edits: Edits; layout: Arrangement }

export interface ReportObject {
  id: string; sectionId: string; name: string; kind: string; text: string; left: number; top: number; width: number; height: number
  fontSize: number; bold: boolean; italic: boolean; color: string | null; align: string; hiddenWhen: string | null
}
export interface Section { id: string; type: string; level: number; height: number; hidden: boolean }
export interface Table { key: string; name: string; subreport: string | null; columns: { name: string; type: string }[]; sql: string }
export interface Layout { page: { width: number; left: number; right: number }; sections: Section[]; objects: ReportObject[] }
export interface Report {
  id: string; name: string; hasSampleData: boolean; layout: Layout; formulas: { name: string; text: string }[]
  parameters: { name: string; type: string; prompt: string | null; value: string }[]; tables: Table[]
}

export interface Mark { page: number; left: number; top: number; width: number; height: number }
export type Kind = 'number' | 'rounding' | 'missing' | 'extra' | 'text' | 'moved'
export interface Difference { kind: Kind; old: string; new: string; line: string; oldMark: Mark | null; newMark: Mark | null; by: number | null }
export interface Comparison {
  verdict: 'same' | 'review' | 'different' | 'cannotTell'; summary: string; differences: Difference[]
  totals: { label: string; oldCount: number; newCount: number; oldTotal: number; newTotal: number; gap: number }[]
  ignored: string[]; numbersOld: number; numbersNew: number; numbersMatched: number; formatOnly: number
}
export interface Rendered { pdf: string; warnings: string[]; check: Comparison | null; layout: Layout }
export interface Checked { result: Comparison; oldPdf: string | null; newPdf: string | null }

export type RowsFrom = 'nowhere' | 'page' | 'database' | 'command'
export type Outcome = 'converted' | 'check' | 'failed'
export interface Usage { file: string; line: number; code: string }
export interface FoundReport {
  path: string; name: string; readiness: 'ready' | 'check' | 'unreadable'; notes: string[]; copies: string[]; alike: string[]; size: 'small' | 'medium' | 'large'; usedBy: Usage[]; rowsFrom: RowsFrom; tables: string[]
  columns: number; parameters: number; formulas: number; groups: number; subreports: number; crossTabs: number; charts: number; landscape: boolean
}
export interface Inventory {
  name: string; reports: FoundReport[]; missing: { name: string; usedBy: Usage[] }[]; wrongFolders: { name: string; asked: string; foundAt: string[]; usedBy: Usage }[]; files: number; codeFiles: number; kinds: string[]; crystalVersions: string[]
  crystalCode: string[]; builtNames: Usage[]; skipped: string[]
}
export interface System {
  id: string; name: string; state: 'scanning' | 'converting' | 'idle'; done: number; total: number; error: string | null; found: Inventory | null
  results: { path: string; outcome: Outcome; figures: string; notes: string[] }[]; ready: boolean
}
export interface LiveReport { name: string; path: string; rowsFrom: RowsFrom; outcome: Outcome; notes: string[]; useNew: boolean; activity: { printed: number; failed: number; last: string; lastError: string | null } | null; proof: { same: number; different: number; last: string; lastWasSame: boolean; figures: number } | null }
export interface Live { running: boolean; system: string; created: string; connected: boolean; reports: LiveReport[] }

async function send(path: string, body?: FormData | object, signal?: AbortSignal, method = 'POST'): Promise<Response> {
  const form = body instanceof FormData
  let response: Response
  try {
    response = await fetch('/api' + path, {
      method, signal,
      headers: form || !body ? undefined : { 'Content-Type': 'application/json' },
      body: form ? body : body && JSON.stringify(body),
    })
  } catch (e) {
    if (signal?.aborted) throw e
    throw new Error('samesum is not running any more. Start it again, then reload this page.')
  }
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    throw new Error(problem?.detail ?? `The request failed (${response.status}).`)
  }
  return response
}
const post = async <T>(path: string, body?: FormData | object, signal?: AbortSignal) => (await send(path, body, signal)).json() as Promise<T>

const get = async <T>(path: string) => (await send(path, undefined, undefined, 'GET')).json() as Promise<T>

function save(blob: Blob, name: string) {
  const link = document.createElement('a')
  link.href = URL.createObjectURL(blob)
  link.download = name
  link.click()
  setTimeout(() => URL.revokeObjectURL(link.href), 10_000)
}

function form(values: Record<string, string | Blob>) {
  const data = new FormData()
  for (const [name, value] of Object.entries(values)) data.set(name, value)
  return data
}

// The server leaves the same ones out; sending them would only take time.
const wanted = /\.(rpt|cs|vb|aspx|ascx|ashx|asmx|master|asp|js|sql|config|csproj|vbproj)$/i
const notSource = /(^|\/)(bin|obj|node_modules|packages|\.git|\.svn|\.vs|precompiledweb)\//i

export const api = {
  scanFolder: (path: string) => post<System>('/systems/folder', { path }),
  scanFiles(chosen: File[]) {
    const files = chosen.filter((f) => wanted.test(f.name) && !notSource.test(f.webkitRelativePath))
    if (!files.some((f) => /\.rpt$/i.test(f.name))) throw new Error('There is no .rpt file in that folder. Choose the folder that holds the whole project.')
    const root = files[0]!.webkitRelativePath.split('/')[0]!
    const data = new FormData()
    data.set('name', root)
    data.set('paths', JSON.stringify(files.map((f) => f.webkitRelativePath.slice(root.length + 1))))
    for (const f of files) data.append('files', f)
    return post<System>('/systems/files', data)
  },
  system: (id: string) => get<System>(`/systems/${id}`),
  closeSystem: (id: string) => send(`/systems/${id}`, undefined, undefined, 'DELETE').catch(() => undefined),
  convertSystem: (id: string, reports: string[], design: Design) => post<System>(`/systems/${id}/convert`, { reports, design }),
  openFrom: (id: string, path: string) => post<Report>(`/systems/${id}/open`, { path }),
  live: () => get<Live>('/live'),
  difference: (path: string) => get<Checked>(`/live/difference?path=${encodeURIComponent(path)}`),
  switchTo: (path: string, useNew: boolean) => post<Live>('/live', { path, useNew }),
  open: (file: File) => post<Report>('/reports', form({ file })),
  sample: () => post<Report>('/reports/sample'),
  render: (id: string, design: Design, signal: AbortSignal) => post<Rendered>(`/reports/${id}/render`, design, signal),
  check: (id: string, design: Design, old: File, ignoreClock: boolean) =>
    post<Checked>(`/reports/${id}/check`, form({ old, design: JSON.stringify(design), ignoreClock: String(ignoreClock) })),
  compare: (old: File, now: File, ignoreClock: boolean) => post<Checked>('/compare', form({ old, new: now, ignoreClock: String(ignoreClock) })),
  files: (id: string, files: Record<string, File>, parameters: Record<string, string>) =>
    post<Report>(`/reports/${id}/data/files`, form({ ...files, parameters: JSON.stringify(parameters) })),
  sql: (id: string, connectionString: string, queries: Record<string, string>, parameters: Record<string, string>) =>
    post<Report>(`/reports/${id}/data/sql`, { connectionString, queries, parameters }),
  async export(id: string, format: string, design: Design, name: string) {
    save(await (await send(`/reports/${id}/export/${format}`, design)).blob(), `${name}.${{ rdl: 'rdl.zip', microsoft: 'power-bi.zip' }[format] ?? format}`)
  },
}

export const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')
