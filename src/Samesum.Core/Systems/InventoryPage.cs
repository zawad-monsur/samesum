using System.Net;
using System.Text;

namespace Samesum.Core.Systems;

/// <summary>The inventory as one HTML file that opens anywhere and prints, to hand to whoever owns the system.</summary>
public static class InventoryPage
{
    public static string Headline(SystemInventory s)
    {
        int copies = s.Files - s.Reports.Count;
        return $"{s.Files} Crystal report {(s.Files == 1 ? "file" : "files")}{(copies > 0 ? $", {s.Reports.Count} different reports and {copies} {(copies == 1 ? "copy" : "copies")}" : "")}";
    }

    public static string Html(SystemInventory s)
    {
        int Count(Readiness r) => s.Reports.Count(x => x.Readiness == r);
        int unused = s.Reports.Count(r => r.UsedBy.Count == 0);
        var html = new StringBuilder();
        html.Append($$$"""
            <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Crystal reports in {{{E(s.Name)}}}</title><style>
            :root{--paper:#fcfdf8;--band:#e1f2e3;--ink:#14201a;--soft:#4b5c53;--rule:#bcd3c1;--good:#0b5f3f;--look:#7a5200;--bad:#b8230c}
            *{box-sizing:border-box}body{margin:0;background:var(--paper);color:var(--ink);font:16px/1.5 "Atkinson Hyperlegible Next",Verdana,sans-serif}
            main{max-width:1180px;margin:0 auto;padding:40px 24px}h1{font-size:34px;line-height:1.15;letter-spacing:-.02em;margin:0 0 8px}h2{font-size:22px;margin:40px 0 8px}p{max-width:75ch;margin:0 0 8px}
            .soft{color:var(--soft)}dl{display:flex;flex-wrap:wrap;margin:24px 0 0;border-block:2px solid var(--ink)}dl div{flex:1 1 150px;padding:12px 16px 12px 0}dt{font-size:14px;color:var(--soft)}dd{margin:0;font-size:31px;font-weight:600;font-variant-numeric:tabular-nums}
            .scroll{overflow-x:auto;background:#fff;border:2px solid var(--ink)}tbody tr:nth-child(odd){background:var(--band)}table{width:100%;border-collapse:collapse;font-size:14px}th{text-align:left;background:var(--ink);color:#fff}th,td{padding:8px 12px;border-bottom:1px solid var(--rule);vertical-align:top}
            td.n,th.n{text-align:right;font-variant-numeric:tabular-nums}td b{display:block}small{color:var(--soft);overflow-wrap:anywhere}.Ready{color:var(--good)}.Check{color:var(--look)}.Unreadable{color:var(--bad)}.s{font-weight:600;white-space:nowrap}
            @media print{body{background:#fff;font-size:10pt}main{padding:0;max-width:none}tr{break-inside:avoid}.scroll{overflow:visible;border:0}}
            </style></head><body><main>
            <h1>Crystal reports in {{{E(s.Name)}}}</h1>
            <p class="soft">{{{E(Headline(s))}}}. {{{(s.Kinds.Count > 0 ? E(string.Join(" and ", s.Kinds)) + ". " : "")}}}{{{(s.CrystalVersions.Count > 0 ? "Uses Crystal Reports runtime " + E(string.Join(", ", s.CrystalVersions)) + ". " : "")}}}{{{s.CodeFiles}}} code files read.</p>
            <dl><div><dt>Different reports</dt><dd>{{{s.Reports.Count}}}</dd></div><div><dt>Ready to convert</dt><dd>{{{Count(Readiness.Ready)}}}</dd></div><div><dt>Convert, then check</dt><dd>{{{Count(Readiness.Check)}}}</dd></div>
            <div><dt>Could not be read</dt><dd>{{{Count(Readiness.Unreadable)}}}</dd></div><div><dt>Not found in code</dt><dd>{{{unused}}}</dd></div><div><dt>In code, file missing</dt><dd>{{{s.Missing.Count}}}</dd></div></dl>
            <h2>Reports</h2><div class="scroll"><table><thead><tr><th>Report<th>Status<th>Size<th>Rows come from<th>Used by<th class="n">Tables<th class="n">Columns<th class="n">Formulas<th>Also has</tr></thead><tbody>
            """);
        foreach (var r in s.Reports)
        {
            html.Append($"<tr><td><b>{E(r.Name)}</b><small>{E(r.Path)}{(r.Copies.Count > 0 ? $"<br>and {r.Copies.Count} more {(r.Copies.Count == 1 ? "copy" : "copies")}" : "")}{(r.Alike.Count > 0 ? $"<br>nearly the same as {E(string.Join(", ", r.Alike.Take(3)))}{(r.Alike.Count > 3 ? $" and {r.Alike.Count - 3} more" : "")}" : "")}</small>")
                .Append($"<td><span class=\"s {r.Readiness}\">{Label(r.Readiness)}</span>{(r.Notes.Count > 0 ? $"<br><small>{E(string.Join(" ", r.Notes))}</small>" : "")}")
                .Append($"<td>{(r.Readiness == Readiness.Unreadable ? "" : r.Size)}<td>{Source(r.RowsFrom)}")
                .Append("<td>").Append(r.UsedBy.Count == 0 ? "<small>Not found in code</small>" : string.Join("<br>", r.UsedBy.Take(5).Select(u => $"<small>{E(u.File)}:{u.Line}</small>")) + (r.UsedBy.Count > 5 ? $"<br><small>and {r.UsedBy.Count - 5} more</small>" : ""))
                .Append($"<td class=\"n\">{r.Tables.Count}<td class=\"n\">{r.Columns}<td class=\"n\">{r.Formulas}<td>{E(Extras(r))}</tr>");
        }
        html.Append("</tbody></table></div>");
        html.Append("<p class=\"soft\">Size counts the columns, formulas, groups, subreports, cross-tabs and charts in a report. Use it to put the work in order, not as an estimate of hours.</p>");
        if (s.Missing.Count > 0)
            html.Append("<h2>Called by the code, but the file is missing</h2><div class=\"scroll\"><table><tbody>")
                .Append(string.Concat(s.Missing.Select(m => $"<tr><td><b>{E(m.Name)}.rpt</b><td>{string.Join("<br>", m.UsedBy.Take(5).Select(u => $"<small>{E(u.File)}:{u.Line}</small>"))}</tr>"))).Append("</tbody></table></div>");
        if (s.WrongFolders.Count > 0)
            html.Append("<h2>Looked for in the wrong folder</h2><p>These reports exist, but this code asks for them in a folder that does not hold them, so the page fails there.</p><div class=\"scroll\"><table><thead><tr><th>The code<th>Asks for<th>The file is at</tr></thead><tbody>")
                .Append(string.Concat(s.WrongFolders.Select(w => $"<tr><td><small>{E(w.UsedBy.File)}:{w.UsedBy.Line}</small><td>{E(w.Asked)}<td>{string.Join("<br>", w.FoundAt.Select(E))}</tr>"))).Append("</tbody></table></div>");
        if (s.CrystalCode.Count > 0)
            html.Append($"<h2>Code that works with Crystal directly</h2><p>These {s.CrystalCode.Count} files open or show reports through Crystal, so they have to change when Crystal goes.</p><p><small>{string.Join("<br>", s.CrystalCode.Select(E))}</small></p>");
        if (unused > 0)
            html.Append("<h2>About “not found in code”</h2><p>No code names these reports. They can still be in use: a name can come from the database or be put together while the system runs.")
                .Append(s.BuiltNames.Count > 0 ? $" This system does that in {s.BuiltNames.Count} {(s.BuiltNames.Count == 1 ? "place" : "places")}: {E(string.Join(", ", s.BuiltNames.Take(8).Select(b => $"{b.File}:{b.Line}")))}." : "").Append("</p>");
        if (s.Skipped.Count > 0) html.Append($"<h2>Could not be opened</h2><p>These were left out of the count.</p><p><small>{string.Join("<br>", s.Skipped.Select(E))}</small></p>");
        return html.Append("</main></body></html>").ToString();

        static string E(string text) => WebUtility.HtmlEncode(text);
    }

    private static string Source(RowsFrom from) => from switch
    {
        RowsFrom.Page => "The page, which hands them over",
        RowsFrom.Database => "The database, by itself",
        RowsFrom.Command => "The database, with SQL typed into the report",
        _ => "No table",
    };

    private static string Label(Readiness r) => r switch { Readiness.Ready => "Ready", Readiness.Check => "Convert, then check", _ => "Could not be read" };

    private static string Extras(FoundReport r) => string.Join(", ", new[]
    {
        (r.Subreports, "subreport"), (r.CrossTabs, "cross-tab"), (r.Charts, "chart"), (r.Groups, "group"), (r.Parameters, "parameter"),
    }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}{(x.Item1 == 1 ? "" : "s")}"));
}
