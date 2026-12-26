# Working on samesum: start here

What a new contributor or coding session needs to carry on. The [README](README.md) says what samesum does for its users. This file says how it is built, how it is tested and what is still open. State as of 26 December 2026.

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
| `Reports/Beautifier*.cs` | The Beautified design. Checks its own work, so no field is lost |
| `Reports/MicrosoftRdl.cs` | Rewrites the converter's `.rdl` for Power BI Report Builder and SSRS |
| `Reports/Typefaces.cs` | Fonts for measuring. Always go through it: a font that is not installed measures as zero |
| `src/Samesum.Core/Compare` | Reads PDF, Excel and CSV, and compares the figures and wording |
| `src/Samesum.Core/Data` | Rows from files or SQL Server, made-up rows, the tables a report needs |
| `src/Samesum.Core/Systems` | Scans a project folder, converts many reports, writes the zip |
| `src/Samesum.App` | Command line, local web server and window |
| `web/src` | The React screens |
| `docs` | The website, for GitHub Pages |
| `tests/Samesum.Tests` | The tests |

`Majorsilence.Crystal.RptEngine` parses the `.rpt` files and prints the reports.

The live switch is a separate paid add-on. If a `switch/` folder with its code is present, the build includes it. Without it, the free edition builds. Git ignores `switch/`: never add that code to this repository.

## Rules worth knowing

- A changed or missing figure is the worst bug here. When something may be wrong, warn; do not stay silent.
- A scanned system is only ever read. The originals go into the zip untouched.
- The README and the website claim only what was tested, and say what was not.
- Made-up rows prove that a report converts, not that it matches Crystal.
- Do not commit `.rpt` files, printed reports or rows from a real company.

## Testing on real reports

Set `SAMESUM_REPORTS` to a folder of `.rpt` files to run the conversion tests on them too. For the fonts, run the tests once on a computer without Calibri or Carlito: that is how a real bug got through.

GitHub Actions runs the tests on Linux and Windows, publishes the Windows program, starts it and checks the 269 figures of the sample. A tag that starts with `v` makes a release.

## State

- 90 tests pass, on Linux and Windows.
- 199 real report files convert. 162 were also tried in a community port of Microsoft's report engine, and all open. The README has the results and what is unproven.

## What is next

1. Scan and convert a real system, on the computer that holds it.
2. Compare one report with real Crystal output: its PDF and the same rows. This has never been done and matters most.
3. Open an exported `.rdl` in Power BI Report Builder and on an SSRS server.
4. Look into the 43 reports whose figures in Microsoft's engine could not be confirmed automatically, and the 3 that print `#Error`. One subtracts two dates, which Crystal counts in days. The other two were given made-up text where they expect a date.
5. Make a first release, and turn on GitHub Pages for `main` and `/docs`.

Known gaps are under Limits in the README.
