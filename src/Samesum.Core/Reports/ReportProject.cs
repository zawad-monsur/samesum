using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.RptEngine;
using Majorsilence.Crystal.Runtime;
using Samesum.Core.Compare;
using Samesum.Core.Data;

namespace Samesum.Core.Reports;

public enum Style { Same, Beautified }

/// <summary>How a report is to come out: in its own design or a new one, and with what changed by hand.</summary>
public sealed record Design(Style Style = Style.Same, string? Accent = null, ReportEdits? Edits = null, Arrangement? Layout = null);

/// <summary>A report ready to print. <see cref="Ids"/> gives each object of the file its id, wherever the design has put it.</summary>
public sealed record BuiltReport(ReportDefinition Report, IReadOnlyList<string> Notes, IReadOnlyDictionary<ReportObject, string> Ids);

/// <summary>One uploaded report with the rows to print it from.</summary>
public sealed class ReportProject
{
    private readonly Func<ReportDefinition> _load;

    private ReportProject(string name, Func<ReportDefinition> load, ReportData data) => (Name, _load, Data) = (name, load, data);

    public string Name { get; }
    public ReportData Data { get; private set; }
    /// <summary>Whether <see cref="Data"/> is made up, which the person must never be left to guess.</summary>
    public bool HasSampleData { get; private set; } = true;

    public static ReportProject FromFile(string fileName, byte[] rpt)
    {
        var report = ReportRenderer.Parse(rpt);
        return new ReportProject(Path.GetFileNameWithoutExtension(fileName), () => ReportRenderer.Parse(rpt), SampleData.For(report));
    }

    public static ReportProject Sample() => new(SampleReport.Name, SampleReport.Create, SampleReport.Data());

    /// <summary>The report as it was uploaded, parsed afresh: rendering one changes it.</summary>
    public ReportDefinition Original() => _load();

    public void Use(ReportData data) => (Data, HasSampleData) = (data, false);

    /// <summary>Changes only the parameters, so made-up rows are still made up.</summary>
    public void Use(Dictionary<string, object?> parameters) =>
        Data = new ReportData { Tables = Data.Tables, Subreports = Data.Subreports, Parameters = parameters };

    /// <summary>Values written as text, as the report's parameters want them. What is not given keeps its value.</summary>
    public Dictionary<string, object?> ReadParameters(IReadOnlyDictionary<string, string> typed)
    {
        var values = new Dictionary<string, object?>(Data.Parameters, StringComparer.OrdinalIgnoreCase);
        foreach (var p in Original().Fields.OfType<ParameterField>())
        {
            if (!typed.TryGetValue(p.Name, out string? text)) continue;
            try
            {
                var type = TableNeeds.ClrType(p.DataType);
                values[p.Name] = text.Length == 0 ? null : type == typeof(string) ? text : Convert.ChangeType(text, type, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                throw new ReportException($"“{text}” does not fit the parameter “{p.Name}”.");
            }
        }
        return values;
    }

    public BuiltReport Build(Design design)
    {
        if (design.Accent is { } accent && !Theme.IsColor(accent)) throw new ReportException($"“{accent}” is not a colour like #1F5F5B.");
        var report = _load();
        var ids = new Dictionary<ReportObject, string>(ReferenceEqualityComparer.Instance);
        foreach (var (id, _, o) in ReportEditor.Objects(report)) ids[o] = id;
        IReadOnlyList<string> notes = [];
        var applyLooks = design.Edits is { IsEmpty: false } edits ? ReportEditor.Apply(report, edits, design.Style) : null;
        if (design.Style == Style.Beautified)
        {
            var before = report;
            var theme = design.Accent is null ? Theme.Default : new Theme(design.Accent);
            (report, notes) = Beautifier.Apply(report, theme, design.Layout, Data.Tables);
            ChartCount.Carry(before, report);
            foreach (var chart in RenderPrep.AllSubreports(report).Prepend(report).SelectMany(p => p.Sections).SelectMany(s => s.Objects).OfType<ChartObject>())
                SkippedCharts.Remember(chart, SkippedCharts.Of(chart) with { Theme = theme });
        }
        applyLooks?.Invoke(report);
        return new BuiltReport(report, notes, ids);
    }

    public async Task<RenderedReport> RenderAsync(Design design, ExportFormat format, CancellationToken cancel = default)
    {
        var built = Build(design);
        var rendered = await ReportRenderer.RenderAsync(built.Report, Data, format, cancel);
        return rendered with { Warnings = [.. built.Notes, .. rendered.Warnings] };
    }

    /// <summary>
    /// Renders the design and checks its output, figure by figure, against <paramref name="old"/>,
    /// or against the report's own unchanged design when there is no old output to hand.
    /// </summary>
    public async Task<(RenderedReport New, byte[] OldBytes, Comparison Result)> CheckAsync(Design design, (string Name, byte[] Bytes)? old,
        CompareOptions options, CancellationToken cancel = default)
    {
        var now = await RenderAsync(design, ExportFormat.Pdf, cancel);
        byte[] oldBytes = old?.Bytes ?? (await RenderAsync(new Design(), ExportFormat.Pdf, cancel)).Bytes;
        var a = DocumentReader.Read(old?.Name ?? "original.pdf", oldBytes, mayBeEmpty: old is null);
        var b = DocumentReader.Read("new.pdf", now.Bytes, mayBeEmpty: true);
        var result = Comparer.Compare(a, b, options);
        // A new design may need more or fewer pages. The old design on another number of pages is something to look at.
        if (old is not null && design.Style == Style.Same && result is { Verdict: Verdict.Same, OtherPageCount: true }) result = result with { Verdict = Verdict.Review };
        return (now, oldBytes, result);
    }
}
