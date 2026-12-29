using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Samesum.Core.Reports;

namespace Samesum.Core.Data;

/// <summary>
/// Text columns that a formula turns into a number or a date. Many databases keep amounts as text,
/// and then a word in the column prints as a blank where the amount should be.
/// </summary>
internal static partial class TextValues
{
    private const string HidingRule = "Hide when";

    public enum Holds { Number, Date }

    public sealed record Conversion(string Table, string Column, string Formula, Holds Holds, bool Guarded);

    public static IReadOnlyList<Conversion> In(ReportDefinition report)
    {
        var found = new List<Conversion>();
        var rules = report.Sections.Select(s => s.SuppressFormula).Concat(report.Sections.SelectMany(s => s.Objects).Select(o => o.SuppressFormula));
        foreach (var formula in report.Fields.OfType<FormulaField>().Select(f => (f.Name, Text: f.FormulaText))
            .Concat(rules.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct().Select(r => (Name: HidingRule, Text: r!))))
        {
            string text = Comments().Replace(formula.Text, m => m.Value[0] is '"' or '\'' && m.Value.Length > 1 && m.Value[^1] == m.Value[0] ? m.Value : "");
            // A formula that asks first whether it is a number knows what to do when it is not.
            bool guarded = Asks().IsMatch(text);
            foreach (Match m in Converts().Matches(text))
            {
                var holds = m.Groups["date"].Success ? Holds.Date : Holds.Number;
                foreach (Match c in Column().Matches(m.Groups["what"].Value))
                    if (report.Fields.OfType<DatabaseField>().FirstOrDefault(d => ReportModel.Same($"{d.TableName}.{d.ColumnName}", c.Groups[1].Value)) is { } field
                        && TableNeeds.ClrType(field.DataType) == typeof(string)
                        && !found.Any(f => ReportModel.Same(f.Table, field.TableName) && ReportModel.Same(f.Column, field.ColumnName) && f.Formula == formula.Name))
                        found.Add(new Conversion(field.TableName, field.ColumnName, formula.Name, holds, guarded));
            }
        }
        return found;
    }

    /// <summary>Says which rows would print a blank instead of an amount. Crystal stops with an error on those.</summary>
    public static IEnumerable<string> Warnings(ReportDefinition report, IReadOnlyDictionary<string, DataTable> tables)
    {
        foreach (var c in In(report).Where(c => !c.Guarded))
        {
            if (tables.FirstOrDefault(t => ReportModel.Same(t.Key, c.Table)).Value is not { } table || !table.Columns.Contains(c.Column)) continue;
            var wrong = table.Rows.Cast<DataRow>().Select(r => r[c.Column]).OfType<string>().Where(v => !Fits(v, c.Holds)).ToList();
            if (wrong.Count == 0) continue;
            string kind = c.Holds == Holds.Number ? "number" : "date";
            yield return $"{(c.Formula == HidingRule ? "A rule that hides part of the page" : $"Formula “{c.Formula}”")} reads the text in “{c.Column}” as a {kind}, but {wrong.Count} of {table.Rows.Count} rows hold something else, such as “{wrong[0]}”. {(c.Formula == HidingRule ? "Something may be hidden or shown wrongly there." : "It can print blank there.")}";
        }
    }

    private static bool Fits(string value, Holds holds) => holds == Holds.Number
        ? decimal.TryParse(value.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out _)
        : DateTime.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    [GeneratedRegex(@"\b(?:(?<number>ToNumber|CDbl|CCur|CInt|CLng|Val)|(?<date>CDate|CDateTime|DateValue|DateTimeValue))\s*\((?<what>(?>[^()]+|\((?<deep>)|\)(?<-deep>))*(?(deep)(?!)))\)", RegexOptions.IgnoreCase)]
    private static partial Regex Converts();

    [GeneratedRegex(@"\b(?:IsNumeric|NumericText|IsDate|IsDateTime)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex Asks();

    [GeneratedRegex(@"\{([^@?#{}][^{}]*)\}")]
    private static partial Regex Column();

    // Strings are matched too, so that “//” inside one does not start a comment.
    [GeneratedRegex("\"[^\"\r\n]*\"|'[^'\r\n]*'|//[^\r\n]*|'[^\r\n]*")]
    private static partial Regex Comments();
}
