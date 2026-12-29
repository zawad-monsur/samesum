using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Samesum.Core.Reports;

namespace Samesum.Core.Data;

/// <summary>Made-up rows, the same every time, so that a report can be seen before its database is connected.</summary>
public static partial class SampleData
{
    private static readonly string[] People = ["Harbour Foods Ltd", "Northgate Supplies", "Amber & Sons", "Lakeside Trading", "Orchid Retail", "Summit Hardware", "Bluebird Stores"];
    private static readonly string[] Things = ["Steel bolt M8", "Copper wire 2 mm", "Packing tape", "LED panel 40 W", "Hydraulic hose", "Safety gloves", "Paint, white 5 L", "Bearing 6204"];
    private static readonly string[] Places = ["12 Mill Road", "48 Station Street", "7 Harbour View", "210 Park Avenue"];

    public static ReportData For(ReportDefinition report, int rows = 24)
    {
        var data = new ReportData { Tables = Tables(report, rows) };
        foreach (var sub in TableNeeds.Subreports(report)) data.Subreports[sub.SubreportName] = Tables(sub.Report!, 4);
        foreach (var p in report.Fields.OfType<ParameterField>()) data.Parameters[p.Name] = Parameter(p);
        return data;
    }

    private static object? Parameter(ParameterField p) => TableNeeds.ClrType(p.DataType) switch
    {
        var t when t == typeof(DateTime) => new DateTime(2026, 1, 31),
        var t when t == typeof(bool) => true,
        var t when t == typeof(string) => p.DefaultValue ?? "1",
        _ => 1,
    };

    private static Dictionary<string, DataTable> Tables(ReportDefinition report, int rows)
    {
        var needs = TableNeeds.Of(report).Where(n => n.Subreport is null).ToList();
        var linked = report.TableLinks.SelectMany(l => new[] { l.SourceTable + "." + l.SourceColumn, l.TargetTable + "." + l.TargetColumn })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Tables that nothing links are multiplied together, so only the one the details read gets many rows.
        string main = needs.Count > 1 ? MostReadByDetails(report, needs) : needs.FirstOrDefault()?.Name ?? "";
        var groups = report.Groups.Select(g => g.FieldName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var written = TextValues.In(report).DistinctBy(c => (c.Table + "." + c.Column).ToLowerInvariant()).ToDictionary(c => c.Table + "." + c.Column, c => c.Holds, StringComparer.OrdinalIgnoreCase);

        return needs.ToDictionary(n => n.Name, n =>
        {
            int count = n.Name == main ? rows : 1;
            var table = new DataTable(n.Name);
            foreach (var c in n.Columns) table.Columns.Add(c.Name, TableNeeds.ClrType(c.Type));
            for (int i = 0; i < count; i++)
                table.Rows.Add([.. n.Columns.Select((c, k) => linked.Contains(n.Name + "." + c.Name)
                    ? Key(table.Columns[k].DataType)
                    : written.TryGetValue(n.Name + "." + c.Name, out var holds) ? Written(holds, c.Name, groups.Contains(c.Name) ? i * 3 / rows : i, k)
                    : Value(c.Name, table.Columns[k].DataType, groups.Contains(c.Name) ? i * 3 / rows : i, k))]);
            return table;
        }, StringComparer.OrdinalIgnoreCase);
    }

    private static string MostReadByDetails(ReportDefinition report, List<NeededTable> needs)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var text = new System.Text.StringBuilder();
        void Read(string formulaOrTable)
        {
            text.Append(formulaOrTable).Append('\n');
            foreach (Match m in FormulaName().Matches(formulaOrTable))
                if (seen.Add(m.Groups[1].Value) && report.Fields.OfType<FormulaField>().FirstOrDefault(f => ReportModel.Same(f.Name, m.Groups[1].Value)) is { } f)
                    Read(f.FormulaText);
        }
        foreach (var o in report.Sections.Where(s => s.Type == SectionType.Details).SelectMany(s => s.Objects))
        {
            if (o is FieldObject f) Read($"{{{f.TableName}.{f.FieldName}}} {{{f.FieldName}}}");
            if (o is TextObject t) Read(t.Text);
        }
        string all = text.ToString();
        return needs.MaxBy(n => Regex.Count(all, Regex.Escape("{" + n.Name + "."), RegexOptions.IgnoreCase))!.Name;
    }

    private static object Key(Type t) => t == typeof(string) ? "1" : t == typeof(DateTime) ? new DateTime(2026, 1, 1) : Convert.ChangeType(1, t);

    // An amount or a date kept as text: a word there would print as a blank and hide the figure.
    private static string Written(TextValues.Holds holds, string column, int i, int k) => holds == TextValues.Holds.Date
        ? ((DateTime)Value(column, typeof(DateTime), i, k)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : ((decimal)Value(column, typeof(decimal), i, k)).ToString(CultureInfo.InvariantCulture);

    private static object Value(string column, Type type, int i, int k)
    {
        string n = column.ToLowerInvariant();
        if (type == typeof(DateTime)) return new DateTime(2026, 1, 5).AddDays(i * 3 + k % 4).AddMinutes(IsTime(n) ? Minutes(i, k) : 0);
        if (type == typeof(bool)) return (i + k) % 3 != 0;
        if (type != typeof(string))
        {
            int whole = n.Contains("qty") || n.Contains("quant") ? 1 + i * 7 % 24
                : n.Contains("line") || n.Contains("num") || n.Contains("entry") || n.EndsWith("id") ? 1001 + i
                : n.Contains("disc") || n.Contains("perc") || n.Contains("vat") ? i % 4 * 5
                : 40 + (i * 137 + k * 61) % 1900;
            if (type == typeof(int) || type == typeof(long)) return Convert.ChangeType(whole, type);
            decimal cents = n.Contains("qty") || n.Contains("quant") || n.Contains("disc") || n.Contains("perc") ? 0 : (i * 35 + k * 15) % 100 / 100m;
            return Convert.ChangeType(whole + cents, type);
        }
        if (IsTime(n)) return DateTime.MinValue.AddMinutes(Minutes(i, k)).ToString("HH:mm", CultureInfo.InvariantCulture);
        if (n.Contains("curr")) return "USD";
        if (n.Contains("month")) return CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(1 + i % 12);
        if (n.Contains("year")) return "2026";
        if (n.Contains("code") || n.EndsWith("no") || n.EndsWith("num")) return $"{char.ToUpperInvariant(column[0])}{1001 + i}";
        if (n.Contains("street") || n.Contains("addr")) return Places[(i + k) % Places.Length];
        if (n.Contains("desc") || n.Contains("scription") || n.Contains("item") || n.Contains("product")) return Things[i % Things.Length];
        if (n.Contains("mail")) return "accounts@example.com";
        if (n.Contains("phone") || n.Contains("tel")) return "555 0100";
        if (n.Contains("msr") || n.Contains("uom") || n.Contains("unit")) return "pcs";
        if (n.Contains("name") || n.Contains("customer")) return People[i % People.Length];
        return column.Length > 14 ? column[..14] : column;
    }

    private static bool IsTime(string column) => column.EndsWith("time", StringComparison.Ordinal);
    private static int Minutes(int i, int k) => 8 * 60 + (i * 7 + k * 53) % 600;

    [GeneratedRegex(@"\{@([^}]+)\}")]
    private static partial Regex FormulaName();
}
