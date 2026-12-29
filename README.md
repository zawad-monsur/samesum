# samesum

[![Tests](https://github.com/zawad-monsur/samesum/actions/workflows/ci.yml/badge.svg)](https://github.com/zawad-monsur/samesum/actions/workflows/ci.yml)

samesum converts Crystal Reports `.rpt` files and checks that the new report prints the same figures as the old one.

It runs on your own computer. It needs no SAP software, and your reports, rows and connection strings are not sent anywhere.

**[Download for Windows](https://zawad-monsur.github.io/samesum/download.html)** · [Guide](https://zawad-monsur.github.io/samesum/guide.html) · [Website](https://zawad-monsur.github.io/samesum/)

![The sample report, beautified, with its figures checked](docs/img/preview.webp)

**This is an early version.** It has been tested on real report files with made-up rows, and compared with SAP's own Crystal engine on 61 of them. Read [what has and has not been tested](#what-has-and-has-not-been-tested) before you rely on it.

## What it does

- **Scan a system.** Lists every `.rpt` in a project folder, the code that loads it, whether its rows come from the page or the database, and the reports your code asks for that are missing or in another folder. It also shows how much there is in each report, and which ones are nearly the same as another.
- **Convert.** One report or all of them, to `.rdl` for the open-source [Majorsilence Reporting](https://github.com/majorsilence/Reporting) engine, and to a second `.rdl` for Power BI Report Builder and SSRS. You get a zip with the new reports, a preview of each, and an untouched copy of every original. Your folder is only read.
- **Keep the design or beautify it.** Beautified spreads the columns over the page, lines up headings and totals, and makes a striped, grid or lined table in your colour. The result is compared with the unchanged design every time.
- **Edit.** Move, restyle, hide or reword things, and change formulas. If an edit changes a figure, it says so.
- **Check.** Compares the old report's PDF, Excel or CSV with the new one, even when the layout and page breaks differ. It lists changed, missing and extra figures, marks them on the page, and prints a sign-off sheet.

## Run it

**On Windows**, [download the zip](https://github.com/zawad-monsur/samesum/releases/latest/download/samesum-windows.zip), unzip it and open `samesum.exe`. There is nothing to install. Windows may warn you, because the program is not signed: [what to do](https://zawad-monsur.github.io/samesum/download.html).

**From the source**, you need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Node 22 or later.

```
cd web && npm ci && npm run build && cd ..
dotnet run --project src/Samesum.App
```

It opens in its own window. For your normal browser, add `-- serve` and open http://localhost:5210. **Try the sample** works without files of your own.

To build a Windows folder that runs without installing .NET:

```
dotnet publish src/Samesum.App -c Release -r win-x64 --self-contained -o samesum-win
```

## Prove one report

1. Run the old report in Crystal and export it as PDF.
2. Open the `.rpt` in samesum. Under **Rows**, load the same rows from CSV, Excel or SQL Server. Write dates as 2026-12-31.
3. Under **Check**, choose the old PDF.

Until you load rows, the report prints made-up ones. Those prove nothing about the old report.

## Command line

```
samesum scan ./HRIS reports.html
samesum package ./HRIS converted.zip --beautify
samesum convert ./reports ./converted --beautify --accent "#1F5F5B" --table grid --compact
samesum compare old.pdf new.pdf --ignore-clock
```

Give `compare` two folders to check many reports at once. Files are matched by name.

`compare` exits with 0 when the two match, 1 when they differ or need a look, and 2 when it could not run.

## What has and has not been tested

| Tested | Result |
|---|---|
| 44 sample reports from an ERP product | All converted. Beautified changed no figures. 3 print no figures, so there was nothing to check in those. |
| 155 report files from two public HR systems | All converted. When beautified, 29 were flagged for a person to check, 9 of them over figures. A separate count of every number in those 9 found none lost: lines had been regrouped, or columns already overlapped in the original. |
| The Power BI and SSRS files, in Microsoft's report engine | Tried with a [community port](https://www.nuget.org/packages/ReportViewerCore.NETCore) of that engine. All 162 files tried open: the 44 above and 118 from the HR systems. No amounts changed in the 44. In the 118, an automated count confirmed 75. The other 43 still need a person to compare them, and 3 of those print `#Error` in a column. |
| 60 reports of a company HR system: 46 in its live copy, with 2,556 code files, and 14 more in an older copy | All converted. Beautified lost no figures. In those that print figures, 19,937 comparisons were made with a figure, date or time changed or dropped, or two swapped. None passed as the same. In one, swapped clause numbers in a letter that already had 768 wording differences added nothing to the list. |
| The 61 files of that system, printed by SAP's own Crystal engine from the same made-up rows | In its own design, 41 match in every figure and word, and 7 without figures match in every word. In 10 all figures match, and some wording is cut, wrapped or placed differently. 1 differs, because samesum prints columns that Crystal cut off at the edge of the paper. 2 are empty. All print the same number of pages as Crystal. |
| The same 61 files, with values from a test database in about half of the columns | 44 match in every figure and word, and 3 without figures match in every word. In 10 all figures match. 1 is a Gantt chart without figures, where some wording differs. The other 3 are the ones above. |
| 31 of those reports, with the rows their own query gives on a test database | 25 match in every figure and word, and 2 without figures match in every word. In 3 all figures match. 1 is the Gantt chart. All print the same number of pages as Crystal. The queries were run by hand, for at most 300 rows in nearly all of them, and many needed their fixed ID filter opened. 13 more reports have a query that gave no rows or did not run there. |
| One price changed by a cent | The check found the price, its line, the subtotal and the grand total. |

The first three were run before the check was improved on 28 December 2026, and have not been repeated since.

All of these used made-up rows. "Changed no figures" means compared with samesum's own unchanged conversion, not with Crystal, except in the row that says so.

**Not tested yet:**

- Against a report printed by a live system. The comparisons with Crystal above were printed for the test, from made-up rows or a test database.
- In Power BI Report Builder, the Power BI service or an SSRS server themselves.
- By a person on Windows. An automated check builds it there, runs the tests, starts it and prints the sample.

If you can share an `.rpt` and its Crystal PDF, with private data removed, please [open an issue](../../issues).

## Limits

- Arrays, `For` loops and some shared variables can print blank. The ones it detects are listed when the report opens.
- Charts and cross-tabs convert less faithfully than plain tables. Check them by eye.
- Columns are only spread out when each record is one line and every column fits at its present width or wider. Otherwise they stay put and samesum says why.
- Row heights in an exported `.rdl` are measured from the rows you loaded, so load real rows before exporting.
- The Power BI and SSRS file needs finishing by hand: the connection, and any stored procedure or typed SQL. Its `READ-ME.txt` lists the steps and what Microsoft's engine cannot do. Page numbers print only in the header or footer there.
- Stored procedures and SQL typed into a report cannot be read from the file.
- SQL Server is the only database it can query. For a system on Oracle the queries in the zip are written for Oracle, to run yourself and load as CSV or Excel.
- An amount kept as text prints blank where a row holds something else, such as “n/a”. samesum warns when that happens.
- Some parts of a report cannot be read from the file. If a chart is lost, or columns are read but nothing shows them, the scan says so.
- Pies, doughnuts and plain bar charts are drawn again from the rows to look like Crystal's, with their figures as text that the check can read. Beautified draws them flat, in its own colours. Lines, areas, stacked bars and charts in the Excel, Power BI and SSRS files are drawn by the report engine and look different. In a PDF such a chart is a picture, and the check cannot read the figures on it.
- A Gantt chart is drawn from its start and end dates, and was compared with only one Crystal report. Other kinds that samesum cannot draw print as columns, with a warning.
- Columns that stand past the right edge of the paper make the page wider, and samesum says so. Crystal can cut them off.
- If the new report has another number of pages than the old one, the check says so.
- "Not found in code" does not prove a report is unused. Its name may come from the database.
- The check reads text. It cannot see text that is covered, cut off or part of a picture.

## Free and paid

Everything above is free, for any use, under the [AGPL-3.0](LICENSE). As an added permission under section 7 of that licence, you may combine samesum with, and pass it on together with, the Microsoft SQL Server client libraries it uses. The licences of everything it includes are in [THIRD-PARTY.md](THIRD-PARTY.md).

**samesum Switch** is a separate paid add-on for moving a live WebForms site over one report at a time. Each report prints from Crystal until you switch it to the new version, and you can switch it back without deploying anything. If the new version cannot print, the page falls back to Crystal. Before you switch, it can compare the new report with Crystal's own PDF on the same rows each time the old one prints, and keep a list to sign. Its code is not in this repository. It has been tested with a small test program and a real SQL Server, but not yet inside a live WebForms site, so the first customers will be pilots. To ask about it, [open an issue](../../issues).

## Help, and helping

The [guide](https://zawad-monsur.github.io/samesum/guide.html) goes through every screen. If something goes wrong, [open an issue](../../issues/new/choose). To work on samesum, start with [CONTRIBUTING.md](CONTRIBUTING.md). Report security problems [in private](SECURITY.md).

## Tests

```
dotnet test
```

Set `SAMESUM_REPORTS` to a folder of your own `.rpt` files to run the conversion tests on them too.

## Built on

[Majorsilence.Crystal](https://github.com/majorsilence/majorsilence.crystal) reads, converts and prints the `.rpt` files. samesum would not exist without it. If you want a .NET library rather than an app, use it directly. PdfPig, ExcelDataReader, PDF.js, SkiaSharp and React do much of the rest.

samesum is not connected with SAP. Crystal Reports is a trademark of SAP.
