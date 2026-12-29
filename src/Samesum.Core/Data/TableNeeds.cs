using System.Data;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Samesum.Core.Reports;

namespace Samesum.Core.Data;

public sealed record NeededColumn(string Name, string Type);

/// <summary>A table the report reads. <see cref="Subreport"/> is null for the main report's own.</summary>
public sealed record NeededTable(string? Subreport, string Name, IReadOnlyList<NeededColumn> Columns)
{
    /// <summary>A starting query. A table that was a typed command has no stored text to offer.</summary>
    public string SuggestedSql => SqlFor(oracle: false);

    public string SqlFor(bool oracle)
    {
        return $"SELECT {string.Join(", ", Columns.Select(c => Quote(c.Name)))}\nFROM {string.Join(".", Name.Split('.').Select(Quote))}";

        string Quote(string name) => oracle ? "\"" + name.Replace("\"", "\"\"") + "\"" : "[" + name.Replace("]", "]]") + "]";
    }
}

public static partial class TableNeeds
{
    public static IReadOnlyList<NeededTable> Of(ReportDefinition report) =>
        [.. Own(report, null), .. Subreports(report).SelectMany(s => Own(s.Report!, s.SubreportName))];

    internal static IEnumerable<SubreportObject> Subreports(ReportDefinition report) =>
        report.Sections.SelectMany(s => s.Objects).OfType<SubreportObject>().Where(s => s.Report is not null).DistinctBy(s => s.SubreportName);

    private static IEnumerable<NeededTable> Own(ReportDefinition report, string? subreport)
    {
        // The columns tables are linked on are needed even where nothing prints them: without
        // them no row finds its match and the report comes out empty.
        var links = report.TableLinks.SelectMany(l => new[] { (Table: l.SourceTable, Column: l.SourceColumn), (Table: l.TargetTable, Column: l.TargetColumn) })
            .Select(l => (l.Table, l.Column, Type: StoredType(report, l.Table, l.Column)));
        return report.Fields.OfType<DatabaseField>().Select(f => (Table: f.TableName, Column: f.ColumnName, Type: f.DataType))
            .Concat(links)
            .Where(c => c.Table.Length > 0 && c.Column.Length > 0)
            .GroupBy(c => c.Table, StringComparer.OrdinalIgnoreCase)
            .Select(g => new NeededTable(subreport, g.Key,
                g.DistinctBy(c => c.Column, StringComparer.OrdinalIgnoreCase).Select(c => new NeededColumn(c.Column, c.Type)).ToList()));
    }

    // The join compares keys by value, so a type the file does not record is read as text on both sides.
    private static string StoredType(ReportDefinition report, string table, string column) =>
        report.DataSources.SelectMany(d => d.Tables).Where(t => ReportModel.Same(t.Alias, table) || ReportModel.Same(t.Name, table))
            .SelectMany(t => t.Columns).FirstOrDefault(c => ReportModel.Same(c.Name, column))?.DataType is { Length: > 0 } type ? type : "String";

    public static Type ClrType(string type) => type switch
    {
        "DateTime" => typeof(DateTime),
        "Boolean" => typeof(bool),
        "Int16" or "Int32" or "Byte" or "UInt16" => typeof(int),
        "Int64" or "UInt32" => typeof(long),
        "Float64" or "Single" or "Double" => typeof(double),
        _ when ReportModel.NumericType(type) => typeof(decimal),
        _ => typeof(string),
    };

    /// <summary>
    /// The rows of <paramref name="source"/> in the columns and types the report expects. A value
    /// that does not fit is an error, not a blank: a blank would print as a wrong total.
    /// </summary>
    public static DataTable Fit(NeededTable need, DataTable source)
    {
        var missing = need.Columns.Where(c => !source.Columns.Contains(c.Name)).Select(c => c.Name).ToList();
        if (missing.Count > 0)
            throw new ReportException($"The data for “{need.Name}” has no column named {string.Join(", ", missing.Select(m => $"“{m}”"))}. It has: {string.Join(", ", source.Columns.Cast<DataColumn>().Select(c => c.ColumnName))}.");

        var table = new DataTable(need.Name);
        var dates = need.Columns.Where(c => ClrType(c.Type) == typeof(DateTime)).ToDictionary(c => c.Name, c => DateReader(need, source, c.Name));
        // Excel often keeps rows below the last one that were once used. They hold nothing.
        int count = source.Rows.Count;
        while (count > 0 && source.Rows[count - 1].ItemArray.All(v => v is null or DBNull || v is string s && string.IsNullOrWhiteSpace(s))) count--;
        foreach (var c in need.Columns) table.Columns.Add(c.Name, ClrType(c.Type));
        for (int i = 0; i < count; i++)
        {
            var row = table.NewRow();
            foreach (var c in need.Columns)
            {
                object value = source.Rows[i][c.Name];
                try { row[c.Name] = value is string { Length: > 0 } date && dates.TryGetValue(c.Name, out var read) ? read(date.Trim()) : Convert(value, table.Columns[c.Name]!.DataType); }
                catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException or ArgumentException)
                {
                    throw new ReportException($"“{need.Name}”, row {i + 1}: “{value}” in column “{c.Name}” is not a {Friendly(table.Columns[c.Name]!.DataType)}.");
                }
            }
            table.Rows.Add(row);
        }
        return table;
    }

    /// <summary>
    /// Reads a column of dates written as text. 03/04 is a day in April or one in March, and
    /// nothing in the date says which, so the whole column decides; if it does not, that is an error.
    /// </summary>
    private static Func<string, DateTime> DateReader(NeededTable need, DataTable source, string column)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var pairs = source.Rows.Cast<DataRow>().Select(r => r[column]).OfType<string>().Select(v => NumericDate().Match(v.Trim())).Where(m => m.Success)
            .Select(m => (First: int.Parse(m.Groups[1].Value), Second: int.Parse(m.Groups[2].Value))).ToList();
        bool dayFirst = pairs.Any(p => p.First > 12), monthFirst = pairs.Any(p => p.Second > 12);
        if (dayFirst && monthFirst) throw new ReportException($"“{need.Name}”: some dates in “{column}” put the day first and others the month. Write them as 2026-12-31.");
        if (!dayFirst && !monthFirst && pairs.Any(p => p.First != p.Second))
            throw new ReportException($"“{need.Name}”: the dates in “{column}” could be day first or month first. Write them as 2026-12-31.");
        return text => NumericDate().Match(text) is { Success: true } m
            ? DateTime.Parse($"{m.Groups[3].Value}-{m.Groups[dayFirst ? 2 : 1].Value.PadLeft(2, '0')}-{m.Groups[dayFirst ? 1 : 2].Value.PadLeft(2, '0')}{m.Groups[4].Value}", inv)
            : DateTime.Parse(text, inv);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(\d{1,2})[/.\-](\d{1,2})[/.\-](\d{4})(\s.*)?$")]
    private static partial System.Text.RegularExpressions.Regex NumericDate();

    private static object Convert(object value, Type type)
    {
        if (value is DBNull || value is string { Length: 0 } && type != typeof(string)) return DBNull.Value;
        if (type.IsInstanceOfType(value)) return value;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (value is string s)
        {
            s = s.Trim();
            if (type == typeof(bool)) return s switch { "1" => true, "0" => false, _ => bool.Parse(s) };
            // Thousands separators are refused: "1,5" would otherwise be read as 15.
            if (type == typeof(decimal)) return decimal.Parse(s, System.Globalization.NumberStyles.Float, inv);
            if (type == typeof(double)) return double.Parse(s, System.Globalization.NumberStyles.Float, inv);
        }
        // An integer column given 2.5 must fail rather than round.
        if (type == typeof(int) || type == typeof(long))
        {
            decimal whole = value is string t ? decimal.Parse(t, System.Globalization.NumberStyles.Float, inv) : System.Convert.ToDecimal(value, inv);
            if (whole != decimal.Truncate(whole)) throw new FormatException();
            return System.Convert.ChangeType(whole, type, inv);
        }
        return System.Convert.ChangeType(value, type, inv);
    }

    private static string Friendly(Type t) => t == typeof(DateTime) ? "date" : t == typeof(bool) ? "yes/no value" : "number";
}
