using System.Data;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.Runtime;

namespace Samesum.Core.Reports;

/// <summary>What the engine needs changed in a report to print it as Crystal does. Each of these was found by printing real reports with both.</summary>
internal static class PrintPrep
{
    /// <summary>Changes <paramref name="report"/> and gives back what a person should know about it.</summary>
    public static List<string> Apply(ReportDefinition report)
    {
        var notes = new List<string>();
        foreach (var part in RenderPrep.AllSubreports(report).Prepend(report))
        {
            LeaveOutHiddenText(part);
            SplitFrames(part);
            KeepBlankRows(part);
            KeepBlankBands(part);
            GoOnBelow(part);
            StackExactly(part);
            HeaderOnItsOwnPage(part);
            StartOnNewPage(part);
        }
        if (Widen(report) is { } note) notes.Add(note);
        return notes;
    }

    /// <summary>The columns past the right edge of the paper, or null. They would be lost without a word.</summary>
    public static string? PastTheEdge(ReportDefinition report)
    {
        int edge = report.Page.WidthTwips - report.Page.LeftMarginTwips;
        var over = report.Sections.Where(s => !s.Suppress).SelectMany(s => s.Objects)
            .Where(o => o.SuppressOverride != true && o is not ShapeObject && o.Bounds.Width > 0 && o.Bounds.Left + o.Bounds.Width > edge)
            .Select(o => o switch { TextObject t => t.Text.Trim(), FieldObject f => f.FieldName, _ => o.Name }).Where(n => n.Length > 0).Distinct().ToList();
        return over.Count == 0 ? null
            : $"{string.Join(", ", over.Take(6).Select(n => $"“{n}”"))}{(over.Count > 6 ? $" and {over.Count - 6} more" : "")} would stand past the right edge of the paper, so the page is made wider. Crystal can cut that part off. Choose “fit to page” when you print.";
    }

    private static string? Widen(ReportDefinition report)
    {
        if (PastTheEdge(report) is not { } note) return null;
        var page = report.Page;
        int right = report.Sections.Where(s => !s.Suppress).SelectMany(s => s.Objects).Where(o => o.SuppressOverride != true).Max(o => o.Bounds.Left + o.Bounds.Width);
        int width = right + page.LeftMarginTwips + page.RightMarginTwips;
        report.Page = new PageLayout
        {
            WidthTwips = width, HeightTwips = page.HeightTwips, Orientation = width > page.HeightTwips ? PageOrientation.Landscape : page.Orientation,
            TopMarginTwips = page.TopMarginTwips, BottomMarginTwips = page.BottomMarginTwips, LeftMarginTwips = page.LeftMarginTwips, RightMarginTwips = page.RightMarginTwips,
        };
        return note;
    }

    // The converter prints a hidden text when it is made of several pieces. Crystal does not.
    private static void LeaveOutHiddenText(ReportDefinition report)
    {
        foreach (var section in report.Sections)
            section.Objects.RemoveAll(o => o is TextObject && o.SuppressOverride == true && string.IsNullOrWhiteSpace(o.SuppressFormula));
    }

    /// <summary>
    /// A frame from the report header into the page header is drawn whole in the first of them, which
    /// stretches it and pushes the rest down. Its sides are drawn in each section instead.
    /// </summary>
    private static void SplitFrames(ReportDefinition report)
    {
        var sections = report.Sections.Where(s => s.Type == SectionType.ReportHeader && !s.Suppress)
            .Concat(report.Sections.Where(s => s.Type == SectionType.PageHeader && !s.Suppress)).ToList();
        foreach (var from in sections.Where(s => s.Type == SectionType.ReportHeader).ToList())
            foreach (var shape in from.Objects.OfType<ShapeObject>().Where(s => s.EndSection is { Type: SectionType.PageHeader } && s.SuppressOverride != true && string.IsNullOrWhiteSpace(s.SuppressFormula)).ToList())
            {
                int first = sections.IndexOf(from), last = sections.IndexOf(shape.EndSection!);
                if (last < 0 || shape is BoxObject && shape.Format.BackColor is not null) continue;
                from.Objects.Remove(shape);
                int left = shape.Bounds.Left, width = shape is BoxObject ? shape.Bounds.Width : 0;
                for (int i = first; i <= last; i++)
                {
                    int top = i == first ? shape.Bounds.Top : 0, bottom = i == last ? shape.EndBottomTwips : sections[i].HeightTwips;
                    Line(sections[i], new ObjectBounds(left, top, 0, bottom - top), upright: true);
                    if (shape is not BoxObject) continue;
                    Line(sections[i], new ObjectBounds(left + width, top, 0, bottom - top), upright: true);
                    if (i == first) Line(sections[i], new ObjectBounds(left, top, width, 0), upright: false);
                    if (i == last) Line(sections[i], new ObjectBounds(left, bottom, width, 0), upright: false);
                }

                void Line(Section section, ObjectBounds at, bool upright) => section.Objects.Insert(0, new LineObject
                {
                    Name = "", Bounds = at,
                    Format = new ObjectFormat
                    {
                        BorderColor = shape.Format.BorderColor, BorderWidthTwips = shape.Format.BorderWidthTwips,
                        BorderLeft = upright ? (byte)1 : (byte)0, BorderTop = upright ? (byte)0 : (byte)1,
                    },
                });
            }
    }

    /// <summary>
    /// A detail row with nothing on it still takes its height in Crystal. That is what starts a new
    /// page, with its own header, in a form that keeps everything in the page header.
    /// </summary>
    private static void KeepBlankRows(ReportDefinition report)
    {
        if (report.Sections.All(s => s.Objects.Count == 0)) return;
        var blank = report.Sections.Where(s => s is { Type: SectionType.Details, Suppress: false, SuppressBlank: false, HeightTwips: > 0 } && s.Objects.Count == 0).ToList();
        foreach (var section in blank)
            section.Objects.Add(Blank(section.HeightTwips));
        // A frame that ends in such a row would be closed again under each of them.
        foreach (var section in report.Sections.Where(s => s.Type != SectionType.Details))
            foreach (var shape in section.Objects.OfType<ShapeObject>().Where(s => s.EndSection is { } end && blank.Contains(end)))
            {
                shape.EndSection = null;
                shape.Bounds = shape.Bounds with { Height = Math.Max(0, section.HeightTwips - shape.Bounds.Top - 10) };
            }
    }

    /// <summary>An empty page header or report footer takes its height in Crystal too, and that can be what starts one more page.</summary>
    private static void KeepBlankBands(ReportDefinition report)
    {
        if (report.Sections.All(s => s.Objects.Count == 0)) return;
        foreach (var section in report.Sections.Where(s => s is { Type: SectionType.PageHeader or SectionType.ReportFooter, Suppress: false, SuppressBlank: false, HeightTwips: > 0 } && s.Objects.Count == 0 && string.IsNullOrWhiteSpace(s.SuppressFormula)))
        {
            section.Objects.Add(Blank(section.HeightTwips));
            // The converter passes over a report footer unless something is drawn in it: a hair of a line, white.
            if (section.Type == SectionType.ReportFooter)
                section.Objects.Add(new LineObject { Name = "", Bounds = new ObjectBounds(0, 0, 10, 0), Format = new ObjectFormat { BorderColor = "#FFFFFF", BorderWidthTwips = 1, BorderTop = 1 } });
        }
    }

    /// <summary>
    /// A row taller than the page has room for goes on over the end in Crystal, even when all that is left of it is blank.
    /// The rest is a row of its own here, which finds no room and starts the next page.
    /// </summary>
    private static void GoOnBelow(ReportDefinition report)
    {
        var details = report.Sections.Where(s => s.Type == SectionType.Details && !s.Suppress).ToList();
        if (details is not [{ Objects.Count: > 0 } only] || report.Groups.Count > 0 || !string.IsNullOrWhiteSpace(only.SuppressFormula)) return;
        int over = only.HeightTwips - Room(report), used = only.Objects.Max(o => o.Bounds.Top + o.Bounds.Height);
        if (over <= 0 || used > only.HeightTwips - over || only.Objects.Any(o => o is SubreportObject or ShapeObject)) return;
        var rest = new Section { Type = SectionType.Details, HeightTwips = over, KeepTogether = true };
        rest.Objects.Add(Blank(over));
        only.HeightTwips -= over;
        report.Sections.Insert(report.Sections.IndexOf(only) + 1, rest);
    }

    /// <summary>A report header that leaves no room for the page header under it has the first page to itself.</summary>
    private static void HeaderOnItsOwnPage(ReportDefinition report)
    {
        int header = report.Sections.Where(s => s.Type == SectionType.ReportHeader && !s.Suppress).Sum(s => s.HeightTwips);
        int last = report.Sections.FindLastIndex(s => s.Type == SectionType.ReportHeader && !s.Suppress);
        if (last >= 0 && header <= Room(report) + Header(report) && header > Room(report)) typeof(Section).GetProperty(nameof(Section.NewPageAfter))!.SetValue(report.Sections[last], true);
    }

    private static int Header(ReportDefinition report) => report.Sections.Where(s => s.Type == SectionType.PageHeader && !s.Suppress).Sum(s => s.HeightTwips);

    // Between the page header and the page footer.
    private static int Room(ReportDefinition report) => report.Page.HeightTwips - report.Page.TopMarginTwips - report.Page.BottomMarginTwips - Header(report)
        - report.Sections.Where(s => s.Type == SectionType.PageFooter && !s.Suppress).Sum(s => s.HeightTwips);

    private static TextObject Blank(int height) => new() { Name = "SamesumBlankRow", Text = " ", Bounds = new ObjectBounds(0, 0, 100, height), Format = new ObjectFormat { FontName = "Arial", FontSize = 1 } };

    /// <summary>
    /// Without rows of its own a report is laid out as bands, each pushed down by those that end above it.
    /// The engine rounds to 1/100 mm first, and a band that only touches the next can then count as reaching
    /// into it. The next is not pushed down, and a subreport that grows prints under it. Steps of 72 twips,
    /// 1.27 mm, need no rounding.
    /// </summary>
    private static void StackExactly(ReportDefinition report)
    {
        const int Exact = 72;
        if (report.Fields.Any(f => f is DatabaseField) || !report.Sections.Any(s => s.Objects.Any(o => o is SubreportObject))) return;
        foreach (var section in report.Sections.Where(s => s.Type != SectionType.PageFooter))
            section.HeightTwips = (section.HeightTwips + Exact - 1) / Exact * Exact;
    }

    /// <summary>
    /// Crystal keeps a section whole and starts it on a new page when the rest of this one is too short.
    /// The engine lets a tall subreport run over the end, and can print the next one on top of it. Where the
    /// fixed heights alone show that two cannot share a page, the second starts a new one.
    /// </summary>
    private static void StartOnNewPage(ReportDefinition report)
    {
        int room = report.Page.HeightTwips - report.Page.TopMarginTwips - report.Page.BottomMarginTwips
            - report.Sections.Where(s => s.Type is SectionType.PageHeader or SectionType.PageFooter && !s.Suppress).Sum(s => s.HeightTwips);
        int used = report.Sections.Where(s => s.Type == SectionType.ReportHeader && !s.Suppress).Sum(s => s.HeightTwips);
        for (int i = 0; i < report.Sections.Count; i++)
        {
            var section = report.Sections[i];
            if (section.Type != SectionType.Details || section.Suppress) continue;
            int least = section.Objects.OfType<SubreportObject>().Where(o => o.SuppressOverride != true).Select(o => o.Bounds.Top + Least(o.Report)).Append(section.HeightTwips).Max();
            bool holdsOne = section.Objects.Any(o => o is SubreportObject);
            if (holdsOne && section.KeepTogether && string.IsNullOrWhiteSpace(section.SuppressFormula) && used > section.HeightTwips && used + least > room)
            {
                report.Sections[i] = section.With(newPageBefore: true);
                used = 0;
            }
            used += least;
        }

        static int Least(ReportDefinition? sub) => sub?.Sections.Where(s => !s.Suppress && string.IsNullOrWhiteSpace(s.SuppressFormula)
            && s.Type is SectionType.ReportHeader or SectionType.ReportFooter).Sum(s => s.HeightTwips) ?? 0;
    }

    /// <summary>
    /// The rows in the order the report prints them. The engine sorts inside the table only, so a field
    /// in a header would otherwise show whichever row happened to come first.
    /// </summary>
    public static DataTable InOrder(ReportDefinition report, string name, DataTable rows)
    {
        var result = Sorted(report, name, rows);
        if (ChartText.NumbersRows(report, name) && !result.Columns.Contains(ChartText.RowColumn))
        {
            result.Columns.Add(ChartText.RowColumn, typeof(int));
            for (int i = 0; i < result.Rows.Count; i++) result.Rows[i][ChartText.RowColumn] = i;
        }
        return result;
    }

    private static DataTable Sorted(ReportDefinition report, string name, DataTable rows)
    {
        var keys = new List<(string Column, bool Down)>();
        bool whole = true;
        foreach (var g in report.Groups.OrderBy(g => g.Level))
        {
            bool up = g.SortOrder == GroupSortOrder.Ascending, down = g.SortOrder == GroupSortOrder.Descending;
            if (!(up || down) || g.Condition != GroupCondition.EachValue || g.TopN is not null || !string.IsNullOrWhiteSpace(g.SortOrderFormula) || !Has(g.TableName, g.FieldName)) { whole = false; break; }
            keys.Add((g.FieldName, down));
        }
        if (whole)
            foreach (var s in report.SortFields)
            {
                if (!Has(s.TableName, s.FieldName)) break;
                keys.Add((s.FieldName, s.Direction == SortDirection.Descending));
            }
        if (keys.Count == 0 || rows.Rows.Count < 2) return rows.Copy();

        IOrderedEnumerable<DataRow> sorted = rows.Rows.Cast<DataRow>().OrderBy(_ => 0);
        foreach (var (column, down) in keys) sorted = down ? sorted.ThenByDescending(r => r[column], Values) : sorted.ThenBy(r => r[column], Values);
        var result = rows.Clone();
        foreach (var row in sorted) result.ImportRow(row);
        return result;

        bool Has(string table, string column) => ReportModel.Same(table, name) && rows.Columns.Contains(column);
    }

    private static readonly Comparer<object> Values = Comparer<object>.Create((a, b) => (a is DBNull, b is DBNull) switch
    {
        (true, true) => 0,
        (true, false) => -1,
        (false, true) => 1,
        _ => a is string x && b is string y ? string.Compare(x, y, StringComparison.OrdinalIgnoreCase) : System.Collections.Comparer.DefaultInvariant.Compare(a, b),
    });
}
