# Working on samesum: start here

What a new contributor or coding session needs to carry on. The [README](README.md) says what samesum does for its users. This file says how it is built, how it is tested and what is still open. State as of 28 December 2026.

If the file `HANDOFF.private.md` is beside this one, read it too. Git ignores it.

## Set up

.NET 10 SDK (`global.json`) and Node 22 or later.

```
cd web && npm ci && npm run build && cd ..
dotnet build Samesum.slnx
dotnet test Samesum.slnx
dotnet run --project src/Samesum.App -- serve
```

The last line serves http://localhost:5210. Without `-- serve`, the app opens in its own window. The web build has to come first: it goes to `src/Samesum.App/wwwroot`, which git ignores.

## Where things are

| Place | What it does |
|---|---|
| `src/Samesum.Core/Reports` | Reads a `.rpt`, applies edits and restyling, prints it, writes `.rdl` |
| `Reports/Beautifier*.cs` | The Beautified design. Checks its own work, so no field is lost. `Beautifier.Centre.cs` keeps headers centred |
| `Reports/MicrosoftRdl.cs` | Rewrites the converter's `.rdl` for Power BI Report Builder and SSRS |
| `Reports/Typefaces.cs` | Fonts for measuring. Always go through it: a font that is not installed measures as zero |
| `src/Samesum.Core/Compare` | Reads PDF, Excel and CSV, and compares the figures and wording |
| `Compare/Rewrap.cs` | Paragraphs that wrap elsewhere and words that touch. It must never excuse a figure |
| `src/Samesum.Core/Data` | Rows from files or SQL Server, made-up rows, the tables a report needs |
| `Data/TextValues.cs` | Amounts and dates kept as text: made-up values for them, and a warning when one prints blank |
| `src/Samesum.Core/Systems` | Scans a project folder, converts many reports, writes the zip |
| `src/Samesum.App` | Command line, local web server and window |
| `web/src` | The React screens |
| `docs` | The website, for GitHub Pages: plain HTML with one `site.css`. The bar and the footer are repeated in each page |
| `tests/Samesum.Tests` | The tests |

`Majorsilence.Crystal.RptEngine` parses the `.rpt` files and prints the reports.

The live switch is a separate paid add-on. If a `switch/` folder with its code is present, the build includes it. Without it, the free edition builds. Git ignores `switch/`: never add that code to this repository.

## Rules worth knowing

- A changed or missing figure is the worst bug here. When something may be wrong, warn; do not stay silent.
- A scanned system is only ever read. The originals go into the zip untouched.
- The README and the website claim only what was tested, and say what was not.
- After any change to the comparison, damage figures, dates and times in real converted reports on purpose and check that none passes.
- Made-up rows prove that a report converts, not that it matches Crystal.
- Do not commit `.rpt` files, printed reports or rows from a real company.

## Testing on real reports

Set `SAMESUM_REPORTS` to a folder of `.rpt` files to run the conversion tests on them too. For the fonts, run the tests once on a computer without Calibri or Carlito: that is how a real bug got through.

GitHub Actions runs the tests on Linux and Windows, publishes the Windows program, starts it and checks the 269 figures of the sample. A tag that starts with `v` makes a release with `samesum-windows.zip` and its SHA-256 code. The website links to the newest one by that name, so keep the name, and do not mark the release as a pre-release: GitHub leaves those out of `latest`.

## State

- 223 tests pass on Windows and Linux.
- A company HR system was scanned and converted on its own computer: 60 reports in two copies, all converted. That turned up faults in the scan and the comparison, now fixed with tests.
- 199 real report files convert. 162 were also tried in a community port of Microsoft's report engine, and all open. The README has the results and what is unproven.

## Compared with Crystal itself

On 29 December 2026, all 61 real report files were printed by SAP's own engine and by samesum from the same made-up rows. The README has the result. The faults this turned up are fixed, with tests in `LikeCrystalTests.cs`, except the ones below. The fixes are in `PrintPrep.cs`, which says why each is needed. The test for starting a tall subreport on a new page also passes without its fix; only the real reports showed that one.

Still open:

- The parser drops a chart that has no category. `SkippedCharts.cs` puts those back, using the parser's own hidden methods through reflection, so check it whenever the Majorsilence.Crystal package is updated. If it stops working, the charts are counted as lost and samesum says so.
- `ChartDrawing.cs` draws pies, doughnuts and plain bars on the finished PDF pages. `ChartText.cs` puts their figures on the page as hidden marks, which are read and removed. The sizes and shades were measured in Crystal's own PDFs of six reports, so another kind of layout may still look different: compare the pictures, not only the verdict. The check also reads text that stands off the page.
- When bars get a scale and raised edges is a guess from those few reports. The box round a legend is read from the chart's own stream, in `SkippedCharts.cs`.
- A Gantt chart (kind 13 in the file) is drawn from its dates, measured on one Crystal report only.
- Swapped clause numbers in a letter with hundreds of wording differences get "needs a look", with nothing that points to them.
- `crystal.pdf` files are only as good as the rows given to Crystal: a picture column has to be passed as bytes, or a report prints short.

Reports were also printed from the rows of their own queries, on a test database. That turned up chart labels in the wrong place, rows of double height in Beautified, and rows that wrap being paired wrongly. After a change to the comparison, damage the figures in Crystal's own prints too, not only in samesum's: only that showed two swapped row numbers passing as the same.

## What is next

1. Compare a few reports printed by a live system with samesum, from the same rows.
2. Draw lines, areas and stacked bars like Crystal too.
3. Open an exported `.rdl` in Power BI Report Builder and on an SSRS server.
4. Run the 199 public files again, since the comparison changed on 28 December 2026. Then look into the 43 reports whose figures in Microsoft's engine could not be confirmed automatically, and the 3 that print `#Error`. One subtracts two dates, which Crystal counts in days. The other two were given made-up text where they expect a date.
5. Make a first release (tag `v0.1.0`), then turn on GitHub Pages for `main` and `/docs`, in that order: before the release, the download link leads nowhere.

Known gaps are under Limits in the README.
