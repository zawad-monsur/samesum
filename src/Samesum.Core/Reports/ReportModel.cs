using System.Text.RegularExpressions;
using System.Xml.Linq;
using Majorsilence.Crystal.Converter;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.Runtime;

namespace Samesum.Core.Reports;

/// <summary>What the rest of the app needs to know about a parsed report that its model does not say directly.</summary>
public static partial class ReportModel
{
    public static bool IsNumeric(ReportDefinition report, FieldObject field)
    {
        if (field.SummaryFunction is AggregateFunction.Maximum or AggregateFunction.Minimum or null)
            return NumericType(TypeOf(report, field.TableName, field.FieldName));
        return true;
    }

    public static string TypeOf(ReportDefinition report, string table, string name)
    {
        string bare = name.TrimStart('@', '?', '#').Trim();
        char marker = name.Length > 0 ? name[0] : ' ';
        return report.Fields.FirstOrDefault(f => f switch
        {
            FormulaField => marker == '@' && Same(f.Name, bare),
            ParameterField => marker == '?' && Same(f.Name, bare),
            RunningTotalField => marker == '#' && Same(f.Name, bare),
            DatabaseField d => marker is not ('@' or '?' or '#') && Same(d.ColumnName, bare) && (table.Length == 0 || Same(d.TableName, table)),
            _ => false,
        }) switch
        {
            FormulaField f => f.ResultType ?? "",
            ParameterField p => p.DataType,
            RunningTotalField r => r.DataType,
            DatabaseField d => d.DataType,
            _ => "",
        };
    }

    public static bool NumericType(string type) =>
        type.StartsWith("Int", StringComparison.OrdinalIgnoreCase) || type.StartsWith("UInt", StringComparison.OrdinalIgnoreCase)
        || type is "Currency" or "Float64" or "Single" or "Double" or "Decimal" or "Number" or "Byte";

    /// <summary>
    /// Everything that decides which values print: formulas, filters, groups, sorts, links, what
    /// each object shows and when it is hidden. Two reports with equal fingerprints print the
    /// same values from the same rows, however different they look.
    /// </summary>
    public static IReadOnlyList<string> Fingerprint(ReportDefinition report)
    {
        var lines = new List<string>();
        foreach (var part in RenderPrep.AllSubreports(report).Prepend(report))
        {
            lines.Add($"select|{part.RecordSelectionFormula}|{part.GroupSelectionFormula}");
            lines.AddRange(part.Fields.OfType<FormulaField>().Select(f => $"formula|{f.Name}|{f.Syntax}|{f.FormulaText}"));
            lines.AddRange(part.Fields.OfType<RunningTotalField>().Select(f =>
                $"running|{f.Name}|{f.SummarizedTableName}.{f.SummarizedFieldName}|{f.Function}|{f.EvaluateOn}|{f.EvaluateCondition}|{f.EvaluateGroup}|{f.ResetOn}|{f.ResetCondition}|{f.ResetGroup}"));
            lines.AddRange(part.Groups.Select(g =>
                $"group|{g.Level}|{g.TableName}.{g.FieldName}|{g.SortOrder}|{g.SortOrderFormula}|{g.Condition}|{g.TopN?.Count}|{g.TopN?.FieldName}"));
            lines.AddRange(part.SortFields.Select(s => $"sort|{s.TableName}.{s.FieldName}|{s.Direction}"));
            lines.AddRange(part.TableLinks.Select(l =>
                $"link|{l.SourceTable}.{l.SourceColumn}|{l.Operator}|{l.TargetTable}.{l.TargetColumn}|{l.JoinType}"));
            foreach (var section in part.Sections)
            {
                lines.Add($"section|{section.Type}|{section.GroupLevel}|{section.Suppress}|{section.SuppressFormula}");
                lines.AddRange(section.Objects.Where(o => o is not ShapeObject).Select(o =>
                    $"shows|{o.Name}|{Shows(o)}|{o.SuppressOverride}|{o.SuppressFormula}|{o.Format.FormatString}|{o.Format.SuppressIfBlank}|{o.Format.SuppressIfDuplicated}"));
            }
        }
        return lines;
    }

    private static string Shows(ReportObject o) => o switch
    {
        TextObject t => t.Text,
        FieldObject f => $"{f.SummaryFunction}({f.TableName}.{f.FieldName})",
        SubreportObject s => $"{s.SubreportName}|{string.Join(",", s.Links.Select(l => l.Key + "=" + l.Value))}",
        CrossTabObject c => $"{string.Join(",", c.RowGroupFields)}|{string.Join(",", c.ColumnGroupFields)}|{string.Join(",", c.Cells)}",
        ChartObject c => $"{c.Kind}|{string.Join(",", c.CategoryFields)}|{c.SeriesFunction}({c.SeriesField}){SkippedCharts.Columns(c)}",
        _ => o.GetType().Name,
    };

    public const string Empty = "This report is empty: there is nothing on it to print.";

    /// <summary>What a person should look at before trusting the conversion.</summary>
    public static IReadOnlyList<string> Cautions(ReportDefinition report)
    {
        var cautions = new List<string>();
        if (report.Sections.All(s => s.Objects.Count == 0)) cautions.Add(Empty);
        if (PrintPrep.PastTheEdge(report) is { } wide) cautions.Add(wide);
        if (ChartCount.Warning(report) is { } charts) cautions.Add(charts);
        var (main, subs) = RenderPrep.ConvertWithSubreports(report);
        string everything = string.Join("\n", subs.Values.Append(main));
        // What each formula became. The converter also handles running counts and totals that the
        // translation of one formula alone cannot, so its result decides, not the translation.
        var converted = subs.Values.Append(main).Select(XDocument.Parse).SelectMany(d => d.Descendants())
            .Where(e => e.Name.LocalName == "Field" && e.Elements().Any(v => v.Name.LocalName == "Value"))
            .ToLookup(e => (string?)e.Attribute("Name") ?? "", e => e.Elements().First(v => v.Name.LocalName == "Value").Value.Trim());
        foreach (var (part, where) in RenderPrep.AllSubreports(report).Select(s => (s, " (in a subreport)")).Prepend((report, "")))
        {
            string used = string.Join("\n", Fingerprint(part));
            // Crystal saves the columns a report uses. One that nothing shows was used by something that could not be read.
            var idle = part.Fields.OfType<DatabaseField>().Where(d => !Regex.IsMatch(used, $@"{Regex.Escape($"{d.TableName}.{d.ColumnName}")}(?!\w)", RegexOptions.IgnoreCase)
                && !everything.Contains($"Fields!{NotInName().Replace(d.ColumnName, "_")}.", StringComparison.OrdinalIgnoreCase)).Select(d => d.ColumnName).ToList();
            if (idle.Count > 0)
                cautions.Add($"Nothing on the page{where} shows {string.Join(", ", idle.Take(6).Select(c => $"“{c}”"))}{(idle.Count > 6 ? $" and {idle.Count - 6} more columns" : "")}, although the report reads {(idle.Count == 1 ? "it" : "them")}. A chart or another part may be missing. Compare it with the old report by eye.");
            foreach (var formula in part.Fields.OfType<FormulaField>())
            {
                if (Comments().Replace(formula.FormulaText, "").Trim().Length == 0) continue;
                if (!used.Contains("@" + formula.Name, StringComparison.OrdinalIgnoreCase)) continue;
                var became = converted[NotInName().Replace(formula.Name, "_")].DefaultIfEmpty(FormulaTranspiler.ToRdlExpression(formula).Trim());
                if (became.Any(v => v is "" or "=" or "=\"\""))
                    cautions.Add($"Formula “{formula.Name}”{where} may print blank: it uses something the converter cannot translate fully.");
            }
            foreach (var o in part.Sections.SelectMany(s => s.Objects))
            {
                if (o is ChartObject chart) cautions.Add(ChartText.Caution(chart, where));
                if (o is CrossTabObject) cautions.Add($"Cross-tab “{o.Name}”{where}: totals can move position and wide ones can be cut off. Check it by eye.");
            }
        }
        return cautions.Distinct().ToList();
    }

    [GeneratedRegex(@"\W")]
    private static partial Regex NotInName();

    [GeneratedRegex(@"//[^\r\n]*")]
    private static partial Regex Comments();

    public static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A copy of a section with other objects or another look; the model has no setters for these.</summary>
    internal static Section With(this Section s, List<ReportObject>? objects = null, int? height = null,
        string? backColor = null, string? backColorFormula = null, bool? newPageBefore = null) => new()
    {
        Type = s.Type, GroupLevel = s.GroupLevel, HeightTwips = height ?? s.HeightTwips, Suppress = s.Suppress,
        NewPageBefore = newPageBefore ?? s.NewPageBefore, NewPageAfter = s.NewPageAfter, ResetPageNumber = s.ResetPageNumber,
        PrintAtBottomOfPage = s.PrintAtBottomOfPage, Underlay = s.Underlay, KeepTogether = s.KeepTogether,
        AreaKeepTogether = s.AreaKeepTogether, SuppressBlank = s.SuppressBlank, RepeatGroupHeader = s.RepeatGroupHeader,
        SuppressFormula = s.SuppressFormula, NewPageBeforeFormula = s.NewPageBeforeFormula,
        NewPageAfterFormula = s.NewPageAfterFormula, NewPageAfterRecords = s.NewPageAfterRecords,
        NewPageAfterRecordsFormula = s.NewPageAfterRecordsFormula,
        BackColor = backColor ?? s.BackColor, BackColorFormula = backColorFormula ?? s.BackColorFormula,
        Objects = objects ?? s.Objects,
    };
}
