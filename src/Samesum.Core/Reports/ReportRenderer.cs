using System.Data;
using System.IO.Compression;
using System.Runtime.CompilerServices;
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
            ? report
            : throw new ReportException("This file could not be read as a Crystal report: " + string.Join("; ", result.Errors));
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
            WarnIfNothingMatches(report, data, warnings);
            using var engineReport = await LoadAsync(null, report, Overrides(data), folder, warnings);
            using var output = new MemoryStreamGen();
            await engineReport.RunRender(output, format switch
            {
                ExportFormat.Pdf => OutputPresentationType.PDF,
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
        var (main, subreports) = RenderPrep.ConvertWithSubreports(report);
        var notes = new List<string>();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(name, main);
            foreach (var (stem, rdl) in subreports) Add(stem, rdl);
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

    private static RuntimeOverrides Overrides(ReportData data) => new()
    {
        // Copies: a render adds columns to the tables it is given.
        TableData = data.Tables.ToDictionary(t => t.Key, t => t.Value.Copy()),
        SubreportTableData = data.Subreports.ToDictionary(s => s.Key, s => s.Value.ToDictionary(t => t.Key, t => t.Value.Copy())),
        Parameters = data.Parameters.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value),
    };

    // The public API takes only a .rpt stream, and a restyled or edited report exists only as a
    // model. This is the method the public API itself calls once it has parsed the stream.
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "LoadAsync")]
    private static extern Task<Report> LoadAsync(ReportEngine? engine, ReportDefinition report, RuntimeOverrides overrides,
        string tempDir, List<string> warnings);
}
