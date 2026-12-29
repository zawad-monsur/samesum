using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;

namespace Samesum.Core.Reports;

/// <summary>
/// The engine draws a chart as one picture and leaves out a pie's values. This prints what stands around a
/// chart as text on the page, where it can be read, searched and compared: the title, and a pie's legend
/// with the share, and the value if the chart shows it, of every slice.
/// </summary>
internal static partial class ChartText
{
    /// <summary>A number for each row, in the rows given to the engine, so that a chart can keep two rows that say the same apart.</summary>
    public const string RowColumn = "samesum_row";

    /// <summary>What a person should check about a chart.</summary>
    public static string Caution(ChartObject chart, string where)
    {
        string name = $"Chart “{(chart.Title.Trim() is { Length: > 0 } title ? title : chart.Name)}”{where}";
        return ChartDrawing.BareGantt(chart) ? $"{name} is a Gantt chart without start and end dates. Crystal prints no bars in it, and neither does samesum. In a file for Power BI or SSRS it shows columns."
            : SkippedCharts.Of(chart).Style > LastKnownStyle ? $"{name} is of a kind that cannot be drawn, such as a Gantt chart. It prints as {chart.Kind.ToString().ToLowerInvariant()}s instead, so compare it with the old report."
            : !ChartDrawing.Draws(chart) ? $"{name} is redrawn as a picture, so the check cannot read the figures on it. Check it by eye."
            : chart.Kind is ChartKind.Column && chart.DataPoints is not (ChartDataPoints.Value or ChartDataPoints.LabelAndValue) ? $"{name} is drawn again from the rows. Its bars carry no figures, so the check cannot read them. Check it by eye."
            : $"{name} is drawn again from the rows, with its figures as text. Check how it looks.";
    }

    // Bars, lines, areas, pies and doughnuts. The later kinds are drawn as bars.
    private const int LastKnownStyle = 5;

    public static bool NumbersRows(ReportDefinition part, string? table = null) =>
        part.Sections.SelectMany(s => s.Objects).OfType<ChartObject>().Any(c => SkippedCharts.Of(c).Plotted?.PerRow is { } row && (table is null || ReportModel.Same(row.Table, table)));

    /// <param name="numbered">Whether the rows carry <see cref="RowColumn"/>. An exported report reads its own database, which has none.</param>
    /// <param name="drawing">Given when the pages are laid out by samesum, which can then draw the charts itself.</param>
    public static string Print(string rdl, ReportDefinition part, bool numbered, ChartDrawing? drawing = null)
    {
        var charts = part.Sections.SelectMany(s => s.Objects).OfType<ChartObject>().ToList();
        if (charts.Count == 0) return rdl;
        var page = XDocument.Parse(rdl, LoadOptions.PreserveWhitespace);
        if (numbered && NumbersRows(part) && page.Descendants().FirstOrDefault(e => e.Name.LocalName == "DataSet" && (string?)e.Attribute("Name") == "DataSet1")?.Elements().FirstOrDefault(e => e.Name.LocalName == "Fields") is { } fields)
            fields.Add(new XElement(fields.Name.Namespace + "Field", new XAttribute("Name", RowColumn), new XElement(fields.Name.Namespace + "DataField", RowColumn)));
        foreach (var drawn in page.Descendants().Where(e => e.Name.LocalName == "Chart").ToList())
        {
            var chart = charts.FirstOrDefault(c => NotInName().Replace(c.Name, "_") == (string?)drawn.Attribute("Name"));
            if (chart is null) continue;
            charts.Remove(chart);
            var writer = new Writer(drawn, chart, part, numbered);
            if (drawing is not null && ChartDrawing.Draws(chart)) writer.Marks(drawing);
            else writer.Write();
        }
        return page.Declaration is { } declaration ? declaration + Environment.NewLine + page.ToString(SaveOptions.DisableFormatting) : page.ToString(SaveOptions.DisableFormatting);
    }

    internal static string Caption(PlottedValues plotted, (string Table, string Column) field) => plotted.EachRecord ? field.Column : $"Sum of {field.Table}.{field.Column}";

    [GeneratedRegex(@"\W")]
    private static partial Regex NotInName();

    private sealed class Writer(XElement drawn, ChartObject chart, ReportDefinition part, bool numbered)
    {
        private readonly XNamespace ns = drawn.Name.Namespace;
        private readonly string name = (string)drawn.Attribute("Name")!;
        private readonly ChartLook look = SkippedCharts.Of(chart);
        private readonly double left = Points(drawn, "Left"), top = Points(drawn, "Top"), width = Points(drawn, "Width"), height = Points(drawn, "Height");
        private readonly List<XElement> added = [];

        private bool Round => chart.Kind is ChartKind.Pie or ChartKind.Doughnut;
        private string ShareFormat => look.Percent ?? "0.0%";
        private bool ShowsValue => chart.DataPoints is ChartDataPoints.Value or ChartDataPoints.LabelAndValue && look.Percent is null;

        public void Write()
        {
            if (look.Plotted is { } plotted) Plot(plotted);
            // The converter leaves a doughnut the whole chart, title and all.
            if (chart.Kind == ChartKind.Doughnut && chart.PlotFrame is { } f && drawn.Element(ns + "PlotArea") is { } hole && hole.Element(ns + "Bounds") is null)
                hole.Add(E("Bounds", string.Create(CultureInfo.InvariantCulture, $"{f.Left * 100:0.##}% {f.Top * 100 + 3:0.##}% {f.Right * 100:0.##}% {f.Bottom * 100:0.##}%")));
            Title();
            Footnote();
            if (chart.ShowLegend && Round)
            {
                if (look.Plotted is { } fixedSlices) FixedLegend(fixedSlices);
                else GroupedLegend();
            }
            else if (chart.ShowLegend && look.Plotted is { Fields.Count: > 1 } bars) BarLegend(bars);
            if (added.Count == 0) return;
            // Drawing a chart moves the engine's place on the page down, and with it whatever comes next. So the text
            // comes first, in one box over the chart, and is painted above the picture.
            foreach (var item in added)
            {
                Shift(item, "Left", left);
                Shift(item, "Top", top);
            }
            foreach (var item in added.SelectMany(a => a.DescendantsAndSelf(ns + "Textbox"))) item.Add(E("ZIndex", 2));
            drawn.AddBeforeSelf(E("Rectangle", new XAttribute("Name", name + "_Text"), new XElement(drawn.Element(ns + "Visibility") ?? E("Style")),
                E("Top", Pt(top)), E("Left", Pt(left)), E("Width", Pt(width)), E("Height", Pt(height)), E("ReportItems", added)));
        }

        // Everything the chart shows, as text for ChartDrawing to read on the finished page.
        public void Marks(ChartDrawing drawing)
        {
            if (look.Plotted is { } plotted) Plot(plotted);
            string? value = drawn.Descendants(ns + "DataValue").Elements(ns + "Value").FirstOrDefault()?.Value.TrimStart('=');
            var groups = drawn.Descendants(ns + "DynamicSeries").Concat(drawn.Descendants(ns + "DynamicCategories")).FirstOrDefault();
            var marks = new List<XElement> { Hidden("_Mark", drawing.Register(chart, width, height), 0) };
            if (groups?.Element(ns + "Grouping") is { } grouping)
            {
                string label = groups.Element(ns + "Label")!.Value.TrimStart('=');
                if (look.Plotted is null && LabelFormat is { } format) label = $"Format({label}, \"{format}\")";
                var own = new XElement(grouping);
                own.SetAttributeValue("Name", name + "_Marked");
                var values = look.Plotted is { } several ? several.Fields.Select((_, i) => Amount(several, i)) : [value!];
                marks.Add(E("Table", new XAttribute("Name", name + "_Marks"), E("DataSetName", drawn.Element(ns + "DataSetName")?.Value), E("Top", "1pt"), E("Left", "0pt"), E("Width", Pt(width)), E("Height", Tiny),
                    E("TableColumns", E("TableColumn", E("Width", Pt(width)))),
                    E("TableGroups", E("TableGroup", own, groups.Element(ns + "Sorting") is { } sorting ? new XElement(sorting) : null,
                        E("Header", E("TableRows", E("TableRow", E("TableCells", E("TableCell", E("ReportItems", Hidden("_Row", ChartDrawing.Row(label, values), null)))), E("Height", Tiny))))))));
            }
            else if (look.Plotted is { } one)
            {
                if (Round) marks.AddRange(one.Fields.Select((f, i) => Hidden($"_Row{i}", ChartDrawing.Row(Text(Caption(one, f))[1..], [Amount(one, i)]), 1)));
                else marks.Add(Hidden("_Row", ChartDrawing.Row("\"\"", one.Fields.Select((_, i) => Amount(one, i))), 1));
            }
            drawn.Element(ns + "Title")?.Remove();
            drawn.Element(ns + "Legend")?.Remove();
            drawn.AddBeforeSelf(E("Rectangle", new XAttribute("Name", name + "_Text"), new XElement(drawn.Element(ns + "Visibility") ?? E("Style")),
                E("Top", Pt(top)), E("Left", Pt(left)), E("Width", Pt(width)), E("Height", Pt(height)), E("ReportItems", marks)));
        }

        private const string Tiny = "0.1pt";

        private XElement Hidden(string suffix, string value, double? at) => E("Textbox", new XAttribute("Name", name + suffix),
            at is { } y ? new object[] { E("Top", Pt(y)), E("Left", "0pt"), E("Width", Pt(width)), E("Height", Tiny) } : null, E("Value", value), E("CanGrow", "false"), E("Style", E("FontSize", "1pt")));

        private void Shift(XElement item, string what, double by) => item.Element(ns + what)!.Value = Pt(Math.Max(0, Points(item, what) - by));

        private static double Points(XElement of, string what) =>
            of.Elements().FirstOrDefault(e => e.Name.LocalName == what)?.Value is { } v && v.EndsWith("pt") ? double.Parse(v[..^2], CultureInfo.InvariantCulture) : 0;

        private static string Pt(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "pt";
        private static string Field(string column) => $"Fields!{NotInName().Replace(column, "_")}.Value";
        private string Amount(PlottedValues values, int i) => $"{(Round && values.EachRecord ? "First" : "Sum")}({Field(values.Fields[i].Column)})";
        private static string Text(string s) => "=\"" + s.Replace("\"", "\"\"") + "\"";
        private XElement E(string tag, params object?[] content) => new(ns + tag, content);

        // One slice or bar for each field. Without a row field the fields are totals of the whole report or group.
        private void Plot(PlottedValues values)
        {
            foreach (string old in new[] { "SeriesGroupings", "CategoryGroupings", "ChartData" })
                drawn.Element(ns + old)?.Remove();
            drawn.Element(ns + "Subtype")?.Remove();
            if (!Round) drawn.Element(ns + "Type")!.AddAfterSelf(E("Subtype", values.Fields.Count == 1 ? "Stacked" : "Plain"));
            if (values.PerRow is { } row)
                {
                XElement[] Rows(string id) => [E("Grouping", new XAttribute("Name", name + id), E("GroupExpressions", E("GroupExpression", numbered ? $"=Fields!{RowColumn}.Value"
                        : "=" + string.Join(" & \"|\" & ", values.Fields.Select(f => Field(f.Column)).Prepend(Field(row.Column)))))), E("Label", "=" + Field(row.Column))];
                drawn.Add(E("CategoryGroupings", E("CategoryGrouping", E("DynamicCategories", Rows("_Rows")))));
                // A single value has a colour for each row.
                if (values.Fields.Count == 1) drawn.Add(E("SeriesGroupings", E("SeriesGrouping", E("DynamicSeries", Rows("_Colours")))));
            }
            if (values.Fields.Count > 1)
                drawn.Add(E("SeriesGroupings", E("SeriesGrouping", E("StaticSeries", values.Fields.Select(f => E("StaticMember", E("Label", Text(f.Column))))))));
            drawn.Add(E("ChartData", values.Fields.Select((_, i) => E("ChartSeries", E("DataPoints", E("DataPoint",
                E("DataValues", E("DataValue", E("Value", "=" + Amount(values, i)))),
                Round || chart.DataPoints != ChartDataPoints.Value ? null : E("DataLabel", E("Style", E("Format", chart.DataPointFormat ?? "#,##0.00")), E("Visible", "true"), E("Position", "Top"))))))));
        }

        private void Title()
        {
            string title = chart.Title.Trim();
            if (title.Length == 0) return;
            drawn.Element(ns + "Title")?.Remove();
            var (l, t, r, b) = chart.TitleArea is { } a ? (a.Left, a.Top, a.Right, a.Bottom) : (0, 0.02, 1, 0.12);
            added.Add(Box("_Title", Text(title), left + l * width, top + t * height, (r - l) * width, (b - t) * height, chart.TitleFont, "Center", chart.TitleFont.Bold));
        }

        private void Footnote()
        {
            if (look.Caption.Length == 0) return;
            var small = chart.LegendFont;
            added.Add(Box("_Caption", Text(look.Caption), left, top + height - Line * 1.6, width * 0.97, Line, small, "Right"));
        }

        private XElement Box(string suffix, string value, double l, double t, double w, double h, ChartFont font, string align, bool bold = false, string? fill = null, string? format = null) =>
            E("Textbox", new XAttribute("Name", name + suffix), E("Top", Pt(t)), E("Left", Pt(l)), E("Width", Pt(w)), E("Height", Pt(h)),
                E("Value", value), E("CanGrow", "true"), Look(font, align, bold, fill, format));

        private XElement Look(ChartFont font, string align, bool bold, string? fill, string? format) => E("Style",
            E("FontFamily", string.IsNullOrEmpty(font.Name) ? "Arial" : font.Name), E("FontSize", Pt((font.SizePt is > 0 and var s ? (double)s : 8) * (ReferenceEquals(font, chart.LegendFont) ? shrink : 1))),
            bold ? E("FontWeight", "Bold") : null, fill is null ? null : E("BackgroundColor", fill), format is null ? null : E("Format", format), E("TextAlign", align));

        private double shrink = 1;
        private double Size => (chart.LegendFont.SizePt is > 0 and var s ? (double)s : 8) * shrink;
        private double Line => Math.Ceiling(Size * 1.3);
        private double ShareWidth => Size * 0.6 * (ShareFormat.Length + 2) + 4;

        private string Colour(int i) => chart.Palette.Count > 0 ? chart.Palette[i % chart.Palette.Count] : "Gray";

        // From the pie's right edge to the legend's.
        private double Room
        {
            get
            {
                double right = (chart.LegendArea?.Right ?? 0.99) * width;
                if (chart.PlotFrame is not { } f) return right - (chart.LegendArea?.Left ?? 0.76) * width;
                double pie = (f.Left + f.Right) / 2 * width + 0.425 * Math.Min((f.Right - f.Left) * width, (f.Bottom - f.Top) * height);
                return right - pie - Line;
            }
        }

        private (double Left, double Top, double Width) Place(int lines)
        {
            var (l, t, r, b) = chart.LegendArea is { } a ? (a.Left, a.Top, a.Right, a.Bottom) : (0.76, 0.4, 0.99, 0.6);
            return (left + l * width, Math.Max(top, top + (t + b) / 2 * height - lines * Line / 2), (r - l) * width);
        }

        private void FixedLegend(PlottedValues values)
        {
            drawn.Element(ns + "Legend")?.Remove();
            // Crystal too makes the letters smaller when the names are longer than the room beside the pie.
            double need = values.Fields.Max(f => Caption(values, f).Length) * Size * 0.56 + ShareWidth + Line;
            double room = Room;
            shrink = Math.Clamp(room / need, 0.6, 1);
            var (l, t, w) = Place(values.Fields.Count + 1);
            double wanted = Math.Min(need * shrink, room);
            if (wanted > w) (l, w) = (l + w - wanted, wanted);
            string total = "(" + string.Join("+", values.Fields.Select((_, i) => Amount(values, i))) + ")";
            double share = ShareWidth, label = Math.Max(10, w - share - Line);
            for (int i = 0; i < values.Fields.Count; i++)
            {
                double y = t + i * Line;
                string sum = Amount(values, i);
                added.Add(Box($"_Key{i}", "", l, y + Line * 0.15, Size * 0.8, Size * 0.8, chart.LegendFont, "Left", fill: Colour(i)));
                added.Add(Box($"_Name{i}", Text(Caption(values, values.Fields[i])), l + Line, y, label, Line, chart.LegendFont, "Left"));
                added.Add(Box($"_Share{i}", $"=IIf({total}=0, 0.0, 1.0*{sum}/{total})", l + Line + label, y, share, Line, chart.LegendFont, "Right", format: ShareFormat));
            }
            double last = t + values.Fields.Count * Line;
            added.Add(Box("_Total", "Total:", l + Line, last, label, Line, chart.LegendFont, "Left"));
            added.Add(Box("_TotalShare", $"=IIf({total}=0, 0.0, 1.0)", l + Line + label, last, share, Line, chart.LegendFont, "Right", format: ShareFormat));
        }

         private void BarLegend(PlottedValues values)
        {
            if (chart.LegendPosition != ChartLegendPosition.Bottom) return;
            drawn.Element(ns + "Legend")?.Remove();
            double each = width / values.Fields.Count, y = top + (chart.LegendArea is { } a ? a.Top : 0.9) * height;
            for (int i = 0; i < values.Fields.Count; i++)
            {
                added.Add(Box($"_Key{i}", "", left + i * each, y + Line * 0.15, Size * 0.8, Size * 0.8, chart.LegendFont, "Left", fill: Colour(i)));
                added.Add(Box($"_Name{i}", Text(Caption(values, values.Fields[i])), left + i * each + Line, y, each - Line, Line, chart.LegendFont, "Left"));
            }
        }

        // The slices are known only when the report prints, so the legend is a table with a line for each.
        private void GroupedLegend()
        {
            var series = drawn.Element(ns + "SeriesGroupings")?.Descendants(ns + "DynamicSeries").FirstOrDefault();
            string? value = drawn.Descendants(ns + "DataValue").Elements(ns + "Value").FirstOrDefault()?.Value.TrimStart('=');
            if (series is null || value is null || series.Element(ns + "Grouping") is not { } grouping) return;
            drawn.Element(ns + "Legend")?.Remove();
            var (l, t, w) = Place(4);
            string table = name + "_Legend", label = series.Element(ns + "Label")!.Value;
            double share = ShareWidth, amount = ShowsValue ? Size * 5 : 0;
            l -= amount;
            w += amount;
            double text = Math.Max(20, w - share - amount - Line);
            string all = value.EndsWith(')') ? value[..^1] + $", \"{table}\")" : value;
            string colours = "=Choose(((RunningValue(" + label.TrimStart('=') + $", CountDistinct, \"{table}\") - 1) Mod {Math.Max(1, chart.Palette.Count)}) + 1, " + string.Join(", ", chart.Palette.DefaultIfEmpty("Gray").Select(c => $"\"{c}\"")) + ")";
            var group = new XElement(grouping);
            group.SetAttributeValue("Name", table + "_Slices");

            XElement Cell(string id, string v, string align, string? format = null, string? fill = null) =>
                E("TableCell", E("ReportItems", E("Textbox", new XAttribute("Name", $"{table}_{id}"), E("Value", v), E("CanGrow", "true"), Look(chart.LegendFont, align, false, fill, format))));
            XElement Row(params XElement?[] cells) => E("TableRows", E("TableRow", E("TableCells", cells.Where(c => c is not null)), E("Height", Pt(Line))));

            added.Add(E("Table", new XAttribute("Name", table), E("DataSetName", drawn.Element(ns + "DataSetName")?.Value),
                E("Top", Pt(t)), E("Left", Pt(l)), E("Width", Pt(Line + text + amount + share)), E("Height", Pt(Line * 2)),
                E("TableColumns", new[] { Line, text, amount, share }.Where(c => c > 0).Select(c => E("TableColumn", E("Width", Pt(c))))),
                E("TableGroups", E("TableGroup", group, series.Element(ns + "Sorting") is { } sorting ? new XElement(sorting) : null,
                    E("Header", Row(Cell("Key", "", "Left", fill: colours), Cell("Name", label, "Left", LabelFormat),
                        ShowsValue ? Cell("Value", "=" + value, "Right", chart.DataPointFormat ?? "#,##0") : null, Cell("Share", $"=IIf({all}=0, 0.0, 1.0*{value}/{all})", "Right", ShareFormat))))),
                E("Footer", Row(Cell("NoKey", "", "Left"), Cell("Total", "Total:", "Left"),
                    ShowsValue ? (chart.Kind == ChartKind.Doughnut ? Cell("TotalValue", "=" + value, "Right", chart.DataPointFormat ?? "#,##0") : Cell("TotalValue", "", "Right")) : null, Cell("TotalShare", $"=IIf({value}=0, 0.0, 1.0)", "Right", ShareFormat)))));
        }

        // Crystal prints a number that has no format of its own with two decimals.
        private string? LabelFormat => part.Fields.OfType<DatabaseField>().Any(f => ReportModel.Same(f.ColumnName, chart.CategoryFields.FirstOrDefault() ?? "") && f.DataType.ToString() is "Number" or "Currency") ? "#,##0.00" : null;
    }
}
