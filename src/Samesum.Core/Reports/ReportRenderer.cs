using System.Data;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Parser;
using Majorsilence.Crystal.RptEngine;
using Majorsilence.Crystal.Runtime;
using Majorsilence.Reporting.Rdl;
using Samesum.Core.Data;

namespace Samesum.Core.Reports;

public sealed class ReportException(string message) : Exception(message);

public sealed record RenderedReport(byte[] Bytes, string Extension, string MediaType, IReadOnlyList<string> Warnings);

/// <summary>The rows a report prints: one set of tables for it and one for each subreport.</summary>
public sealed class ReportData
{
    public Dictionary<string, DataTable> Tables { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Dictionary<string, DataTable>> Subreports { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, object?> Parameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public static ReportData Of(IEnumerable<(NeededTable Need, DataTable Rows)> tables, Dictionary<string, object?> parameters)
    {
        var data = new ReportData { Parameters = parameters };
        foreach (var (need, rows) in tables)
        {
            if (need.Subreport is null) { data.Tables[need.Name] = rows; continue; }
            if (!data.Subreports.TryGetValue(need.Subreport, out var own)) data.Subreports[need.Subreport] = own = new(StringComparer.OrdinalIgnoreCase);
            own[need.Name] = rows;
        }
        return data;
    }
}

public static class ReportRenderer
{
    // The engine lays reports out through process-wide state, so renders take turns.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    static ReportRenderer() => ReportEngine.Init();

    public static ReportDefinition Parse(byte[] rpt)
    {
        ParseResult result;
        try
        {
            using var stream = new MemoryStream(rpt, writable: false);
            result = RptParser.Parse(stream);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new ReportException($"This file could not be read as a Crystal report: {e.Message}");
        }

        return result is { Success: true, Report: { } report }
            ? ChartCount.Remember(OwnTables(SkippedCharts.PutBack(report, rpt)), rpt)
            : throw new ReportException("This file could not be read as a Crystal report: " + string.Join("; ", result.Errors));
    }

    // The parser can file a column under a table that only another part of the report reads. The rows
    // would then lack it, and it would print blank.
    internal static ReportDefinition OwnTables(ReportDefinition report)
    {
        foreach (var part in RenderPrep.AllSubreports(report).Prepend(report))
        {
            var tables = part.DataSources.SelectMany(d => d.Tables).ToList();
            foreach (var field in part.Fields.OfType<Majorsilence.Crystal.Model.Fields.DatabaseField>().Where(f => !tables.Any(t => ReportModel.Same(t.Alias, f.TableName) || ReportModel.Same(t.Name, f.TableName))))
            {
                var holds = tables.Where(t => t.Columns.Any(c => ReportModel.Same(c.Name, field.ColumnName))).ToList();
                if (holds.Count == 1) field.TableName = holds[0].Alias.Length > 0 ? holds[0].Alias : holds[0].Name;
            }
        }
        return report;
    }

    /// <summary>Renders <paramref name="report"/>, which is changed by it: pass a fresh one each time.</summary>
    public static async Task<RenderedReport> RenderAsync(ReportDefinition report, ReportData data, ExportFormat format,
        CancellationToken cancel = default)
    {
        await Gate.WaitAsync(cancel);
        string folder = Directory.CreateTempSubdirectory("samesum-").FullName;
        try
        {
            var warnings = new List<string>();
            warnings.AddRange(PrintPrep.Apply(report));
            if (ChartCount.Warning(report) is { } charts) warnings.Add(charts);
            WarnIfNothingMatches(report, data, warnings);
            warnings.AddRange(TextValues.Warnings(report, data.Tables));
            foreach (var sub in TableNeeds.Subreports(report))
                if (data.Subreports.TryGetValue(sub.SubreportName, out var own)) warnings.AddRange(TextValues.Warnings(sub.Report!, own));
            var drawing = format == ExportFormat.Pdf ? new ChartDrawing() : null;
            using var engineReport = await LoadAsync(report, Overrides(report, data), folder, warnings, drawing);
            using var output = new MemoryStreamGen();
            if (drawing is not null)
            {
                var pages = await engineReport.BuildPages();
                drawing.Draw(pages);
                await engineReport.RunRenderPdf(output, pages);
            }
            else await engineReport.RunRender(output, format switch
            {
                ExportFormat.Csv => OutputPresentationType.CSV,
                ExportFormat.Excel => OutputPresentationType.Excel2007,
                ExportFormat.ExcelDataOnly => OutputPresentationType.Excel2007DataOnly,
                _ => throw new ArgumentOutOfRangeException(nameof(format)),
            });
            var (extension, mediaType) = ExportFormatInfo.For(format);
            return new RenderedReport(((MemoryStream)output.GetStream()).ToArray(), extension, mediaType, warnings.Distinct().ToList());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
            Gate.Release();
        }
    }

    /// <summary>The converted report as a zip of RDL files: the main one and one for each subreport.</summary>
    /// <param name="microsoft">For SSRS, Report Builder and Power BI, instead of the engine samesum prints with.</param>
    public static byte[] ToRdlZip(ReportDefinition report, string name, bool microsoft = false)
    {
        var changed = PrintPrep.Apply(report);
        var (main, subreports) = RenderPrep.ConvertWithSubreports(report);
        var notes = new List<string>(changed);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var parts = RenderPrep.SubreportDefinitionsByCompanion(report);
            Add(name, ChartText.Print(main, report, numbered: false));
            foreach (var (stem, rdl) in subreports) Add(stem, parts.TryGetValue(stem, out var part) ? ChartText.Print(rdl, part, numbered: false) : rdl);
            if (microsoft)
            {
                using var guide = new StreamWriter(zip.CreateEntry("READ-ME.txt").Open());
                guide.Write(MicrosoftRdl.Guide(notes, subreports.Count > 0));
            }

            void Add(string stem, string rdl)
            {
                if (microsoft) rdl = MicrosoftRdl.From(rdl, notes);
                using var writer = new StreamWriter(zip.CreateEntry(stem + ".rdl").Open());
                // The converter writes a UTF-16 declaration, as for a string; the file is UTF-8.
                writer.Write(rdl.Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"", StringComparison.OrdinalIgnoreCase));
            }
        }
        return buffer.ToArray();
    }

    private static void WarnIfNothingMatches(ReportDefinition report, ReportData data, List<string> warnings)
    {
        if (data.Tables.Count < 2 || data.Tables.Values.Any(t => t.Rows.Count == 0)) return;
        var joined = TableJoiner.Join(report, data.Tables.ToDictionary(t => t.Key, t => t.Value.Copy()), []);
        if (joined.Rows.Count == 0)
            warnings.Add("Every table has rows, but none of them match on the columns this report links: "
                + string.Join(", ", report.TableLinks.Select(l => $"{l.SourceTable}.{l.SourceColumn} = {l.TargetTable}.{l.TargetColumn}")) + ". The report prints empty.");
    }

    private static RuntimeOverrides Overrides(ReportDefinition report, ReportData data) => new()
    {
        // Copies: a render adds columns to the tables it is given.
        TableData = data.Tables.ToDictionary(t => t.Key, t => PrintPrep.InOrder(report, t.Key, t.Value)),
        SubreportTableData = data.Subreports.ToDictionary(s => s.Key, s => s.Value.ToDictionary(t => t.Key, t =>
            TableNeeds.Subreports(report).FirstOrDefault(o => ReportModel.Same(o.SubreportName, s.Key))?.Report is { } own ? PrintPrep.InOrder(own, t.Key, t.Value) : t.Value.Copy())),
        Parameters = data.Parameters.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value),
    };

    // As the engine's own LoadAsync does it, with the text around the charts put in before the page is laid out.
    private static async Task<Report> LoadAsync(ReportDefinition report, RuntimeOverrides overrides, string folder, List<string> warnings, ChartDrawing? drawing)
    {
        var prepared = await PrepareAsync(null, report, overrides, folder, warnings);
        foreach (var (stem, sub) in RenderPrep.SubreportDefinitionsByCompanion(report))
            if (Path.Combine(folder, stem + ".rdl") is var file && File.Exists(file)) File.WriteAllText(file, BreakOnlyBetween(ChartText.Print(File.ReadAllText(file), sub, numbered: true, drawing)));
        var engineReport = await new RDLParser(ChartText.Print(prepared.Rdl, report, numbered: true, drawing)) { Folder = folder, SkipDatabaseSchemaValidation = true }.Parse();
        await prepared.PushDataAsync(engineReport);
        await engineReport.RunGetData(prepared.Parameters!);
        return engineReport;
    }

    // A new page after each group has nothing to start after the last one. In a subreport the engine starts it all the same,
    // finds the subreport running on to a second page, and moves the whole of it to a page of its own.
    private static string BreakOnlyBetween(string rdl)
    {
        if (!rdl.Contains("<PageBreakAtEnd>true</PageBreakAtEnd>")) return rdl;
        var page = XDocument.Parse(rdl, LoadOptions.PreserveWhitespace);
        foreach (var table in page.Descendants().Where(e => e.Name.LocalName == "Table"))
        {
            var ns = table.Name.Namespace;
            if (!Prints(table.Element(ns + "Footer")) && table.Element(ns + "TableGroups")?.Element(ns + "TableGroup")?.Element(ns + "Grouping")?.Element(ns + "PageBreakAtEnd") is { Value: "true" } after)
                after.ReplaceWith(new XElement(ns + "PageBreak", new XElement(ns + "BreakLocation", "Between")));
        }
        return page.Declaration is { } declaration ? declaration + Environment.NewLine + page.ToString(SaveOptions.DisableFormatting) : page.ToString(SaveOptions.DisableFormatting);

        // The converter writes the table once more for when there are no rows, hidden when there are.
        static bool Prints(XElement? footer) => footer is not null && footer.Descendants().Where(e => e.Name.LocalName == "TableRow")
            .Any(r => r.Elements().FirstOrDefault(e => e.Name.LocalName == "Visibility")?.Value.Trim() is not { } hidden || hidden != "true" && !hidden.StartsWith("=CountRows(", StringComparison.Ordinal));
    }

    // The public API takes only a .rpt stream, and a restyled or edited report exists only as a
    // model. This is the method the public API itself calls once it has parsed the stream.
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "PrepareAsync")]
    private static extern Task<PreparedReport> PrepareAsync(ReportEngine? engine, ReportDefinition report, RuntimeOverrides overrides,
        string tempDir, List<string> warnings);
}
