using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Objects;
using SkiaSharp;

namespace Samesum.Core.Reports;

public enum TableStyle { Striped, Grid, Lines }

public enum RowSpacing { Roomy, Compact }

/// <summary>How Beautify lays a report out. A layout it cannot reach safely is left as it was, with a note saying so.</summary>
public sealed record Arrangement(TableStyle Table = TableStyle.Striped, RowSpacing Rows = RowSpacing.Roomy, bool FitColumns = true, bool Landscape = false);

public static partial class Beautifier
{
    private static int Printable(ReportDefinition report) => report.Page.WidthTwips - report.Page.LeftMarginTwips - report.Page.RightMarginTwips;

    private static bool Prints(ReportObject o) => o is TextObject or FieldObject && o.SuppressOverride != true && o.Bounds.Width > 0;

    /// <summary>Turns the page, keeping what stood at its right edge there and what crossed it from edge to edge.</summary>
    private static void TurnSideways(ReportDefinition report)
    {
        var page = report.Page;
        if (page.WidthTwips >= page.HeightTwips) return;
        int old = Printable(report);
        report.Page = new PageLayout
        {
            WidthTwips = page.HeightTwips, HeightTwips = page.WidthTwips, Orientation = PageOrientation.Landscape,
            TopMarginTwips = page.TopMarginTwips, BottomMarginTwips = page.BottomMarginTwips, LeftMarginTwips = page.LeftMarginTwips, RightMarginTwips = page.RightMarginTwips,
        };
        int wider = Printable(report) - old;
        var headings = FindHeadings(report).SelectMany(h => h.Objects).ToHashSet<ReportObject>(ReferenceEqualityComparer.Instance);
        foreach (var o in report.Sections.Where(s => s.Type is SectionType.PageHeader or SectionType.ReportHeader or SectionType.PageFooter)
            .SelectMany(s => s.Objects).Where(o => !headings.Contains(o)))
        {
            if (o.Bounds.Width >= old * 0.9) o.Bounds = o.Bounds with { Width = o.Bounds.Width + wider };
            else if (o.Bounds.Left >= old / 2) o.Bounds = o.Bounds with { Left = o.Bounds.Left + wider };
        }
    }

    /// <summary>
    /// Spreads the table over the width of the page, with even gaps and each heading and total on
    /// its own column. No column is ever made narrower: a value cut off at the edge of its column
    /// is still whole in the file, so the check of the figures could not see it.
    /// </summary>
    /// <returns>Why the columns stay where they are, or null when they were moved.</returns>
    private static string? FitColumns(ReportDefinition report)
    {
        const string stay = "The columns keep their places: ";
        var tables = report.Sections.Where(s => s.Type == SectionType.Details && !(s.Suppress && s.SuppressFormula is null) && s.Objects.Any(Prints)).ToList();
        if (tables.Count == 0 || report.DetailColumns is not null) return null;
        if (tables.Count > 1) return stay + "this report has more than one kind of row.";
        var details = tables[0];
        var columns = details.Objects.Where(Prints).OrderBy(o => o.Bounds.Left).ToList();
        if (columns.Count < 2) return null;
        if (!IsSingleLine(details)) return stay + "each record takes more than one line.";

        int page = Printable(report), n = columns.Count;
        var headings = FindHeadings(report);
        if (headings.Any(h => h.Others.Count > 0)) return stay + "its headings have more than one level.";
        bool ruled = Ruled(report);
        var headingOf = new Dictionary<ReportObject, int>(ReferenceEqualityComparer.Instance);
        foreach (var o in headings.SelectMany(h => h.Objects))
            headingOf[o] = columns.IndexOf(columns.MaxBy(c => Overlap(o, c))!);
        if (headings.Any(h => h.Objects.GroupBy(o => headingOf[o]).Any(g => g.Count() > 1))) return stay + "two headings share one column.";

        var widths = columns.Select(c => c.Bounds.Width).ToArray();
        var wanted = columns.Select((c, i) => headingOf.Where(h => h.Value == i && h.Key is TextObject).Select(h => Measure(((TextObject)h.Key).Text, h.Key.Format))
            .Append(c is FieldObject f && ReportModel.TypeOf(report, f.TableName, f.FieldName) == "DateTime" && string.IsNullOrEmpty(f.Format.FormatString) ? Measure("00/00/0000 00:00:00", f.Format) : 0)
            .Append(widths[i]).Max()).ToArray();
        // The roomiest spacing the page has space for, before giving up on moving anything.
        var (gap, inset, fits) = (160, 80, false);
        foreach (var (w, g, edge) in new[] { (wanted, 160, 80), (wanted, 80, 60), (widths, 160, 80), (widths, 80, 60), (widths, 60, 40) })
        {
            (widths, gap, inset) = (w, g, edge);
            if (fits = Needs(w) <= page) break;
        }
        if (!fits) return stay + "they do not fit side by side on this page" + (page < report.Page.HeightTwips - report.Page.LeftMarginTwips - report.Page.RightMarginTwips ? ". Turning it sideways may make room." : ".");
        int Needs(int[] w) => w.Sum() + gap * (n - 1) + 2 * inset;

        // Room left over goes to the columns of words, up to half as wide again; then to the gaps.
        int spare = page - Needs(widths);
        var words = Enumerable.Range(0, n).Where(i => columns[i] is not FieldObject f || ReportModel.TypeOf(report, f.TableName, f.FieldName) == "String").ToList();
        int wordWidth = words.Sum(i => widths[i]);
        if (wordWidth > 0)
        {
            double share = Math.Min(0.5, (double)spare / wordWidth);
            foreach (int i in words) { int more = (int)(widths[i] * share); widths[i] += more; spare -= more; }
        }
        var lefts = new int[n];
        for (int i = 0, x = inset; i < n; i++) { lefts[i] = x; x += widths[i] + gap + spare / (n - 1); }
        int Right(int i) => lefts[i] + widths[i];

        var old = columns.Select(c => c.Bounds).ToArray();
        var moved = new List<(ReportObject Object, ObjectBounds To, HorizontalAlignment? Align)>();
        for (int i = 0; i < n; i++) moved.Add((columns[i], columns[i].Bounds with { Left = lefts[i], Width = widths[i] }, null));
        foreach (var (o, i) in headingOf)
        {
            bool number = columns[i] is FieldObject f && ReportModel.IsNumeric(report, f);
            var align = columns[i].Format.HAlign == HorizontalAlignment.Default ? number ? HorizontalAlignment.Right : HorizontalAlignment.Left : columns[i].Format.HAlign;
            // In a ruled cell a centred heading stays centred.
            moved.Add((o, o.Bounds with { Left = lefts[i], Width = widths[i] }, ruled && o.Format.HAlign == HorizontalAlignment.Center ? null : align));
        }
        foreach (var o in details.Objects.OfType<ShapeObject>()) moved.Add((o, Between(o), null));
        foreach (var h in headings)
        {
            int top = h.Objects.Min(o => o.Bounds.Top) - 100;
            moved.AddRange(h.Section.Objects.OfType<ShapeObject>().Where(o => o.Bounds.Top + o.Bounds.Height >= top).Select(o => (o as ReportObject, Between(o), (HorizontalAlignment?)null)));
        }

        foreach (var section in report.Sections.Where(s => s.Type is SectionType.GroupHeader or SectionType.GroupFooter or SectionType.ReportFooter && !headings.Any(h => h.Section == s)))
        {
            var shown = section.Objects.Where(Prints).ToList();
            int[] Column(ReportObject o) => Enumerable.Range(0, n).Where(i => Math.Abs(old[i].Left + old[i].Width - o.Bounds.Left - o.Bounds.Width) <= 60).Take(1).ToArray();
            bool totals = shown.Any(o => o is FieldObject f && ReportModel.IsNumeric(report, f) && Column(o).Length > 0);
            if (!totals)
            {
                // Words of its own, such as a group's name: only brought in line with the first column.
                if (shown.Count == 1 && shown[0].Bounds.Left < inset && shown[0].Bounds.Left + shown[0].Bounds.Width + inset <= page)
                    moved.Add((shown[0], shown[0].Bounds with { Left = inset }, null));
                continue;
            }
            var placed = shown.Select(o =>
            {
                var b = o.Bounds;
                if (Column(o) is [var i] && (o.Format.HAlign == HorizontalAlignment.Right || o is FieldObject f && ReportModel.IsNumeric(report, f)))
                    return (Object: o, To: b with { Left = Right(i) - b.Width });
                int at = Math.Max(0, Array.FindLastIndex(old, c => c.Left <= b.Left + 60));
                return (Object: o, To: b with { Left = lefts[at] + Math.Max(0, b.Left - old[at].Left) });
            }).OrderByDescending(p => p.To.Left).ToList();
            // A label that now runs into the total beside it steps back.
            for (int p = 1; p < placed.Count; p++)
                foreach (var next in placed.Take(p))
                    if (SameRow(placed[p].To, next.To) && placed[p].To.Left < next.To.Left && placed[p].To.Left + placed[p].To.Width > next.To.Left)
                        placed[p] = placed[p] with { To = placed[p].To with { Left = Math.Min(placed[p].To.Left, next.To.Left - 60 - placed[p].To.Width) } };
            moved.AddRange(placed.Select(p => (p.Object, p.To, (HorizontalAlignment?)null)));
            moved.AddRange(section.Objects.OfType<ShapeObject>().Select(o => (o as ReportObject, Between(o), (HorizontalAlignment?)null)));
        }

        // Nothing is moved until all of it is known to be sound.
        var target = new Dictionary<ReportObject, ObjectBounds>(ReferenceEqualityComparer.Instance);
        foreach (var m in moved) target[m.Object] = m.To;
        foreach (var section in report.Sections)
        {
            var shown = section.Objects.Where(Prints).ToList();
            if (!shown.Any(target.ContainsKey)) continue;
            foreach (var o in shown)
            {
                var to = target.GetValueOrDefault(o, o.Bounds);
                if (target.ContainsKey(o) && (to.Left < 0 || to.Left + to.Width > page + 15)) return stay + "a total would have run off the page.";
                foreach (var other in shown.TakeWhile(x => x != o))
                {
                    var there = target.GetValueOrDefault(other, other.Bounds);
                    if (SameRow(to, there) && Across(to, there) > 0 && Across(to, there) > Across(o.Bounds, other.Bounds)) return stay + "a total would have covered its neighbour.";
                }
            }
        }
        foreach (var (o, to, align) in moved)
        {
            o.Bounds = to;
            if (align is { } a) o.Format = o.Format with { HAlign = a };
        }
        return null;

        // A ruled line stands between two columns, or outside them all, and stays between the same two.
        ObjectBounds Between(ShapeObject o)
        {
            int left = Edge(o.Bounds.Left), right = o.Bounds.Width < 30 ? left + o.Bounds.Width : Edge(o.Bounds.Left + o.Bounds.Width);
            return o.Bounds with { Left = left, Width = right - left };
        }
        int Edge(int x)
        {
            int before = old.Count(c => c.Left + c.Width / 2 < x);
            return before == 0 ? 0 : before == n ? page : (Right(before - 1) + lefts[before]) / 2;
        }
    }

    private static bool SameRow(ObjectBounds a, ObjectBounds b) => Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top) > 40;

    private static int Across(ObjectBounds a, ObjectBounds b) => Math.Min(a.Left + a.Width, b.Left + b.Width) - Math.Max(a.Left, b.Left);

    /// <summary>The width of a text in twips, set bold because a heading will be, with a little to spare.</summary>
    private static int Measure(string text, ObjectFormat format)
    {
        using var face = Typefaces.Find(format.FontName, bold: true);
        using var font = new SKFont(face, (float)(format.FontSize ?? 10));
        return (int)Math.Ceiling(font.MeasureText(text) * 20 * 1.05) + 40;
    }

    /// <summary>Lines between the columns and under each row. Null where columns overlap, as a line would then cross a value.</summary>
    private static List<LineObject>? GridLines(Section section, int page, Theme theme)
    {
        var columns = section.Objects.Where(Prints).OrderBy(o => o.Bounds.Left).ToList();
        var at = new List<int> { Math.Max(0, Math.Min(0, columns[0].Bounds.Left - 60)) };
        foreach (var (a, b) in columns.Zip(columns.Skip(1)))
        {
            int end = a.Bounds.Left + a.Bounds.Width;
            if (b.Bounds.Left < end) return null;
            at.Add((end + b.Bounds.Left) / 2);
        }
        at.Add(Math.Max(page, columns.Max(c => c.Bounds.Left + c.Bounds.Width)));
        return at.Select((x, i) => Ruled($"SamesumColumn{i}", new ObjectBounds(x, 0, 0, section.HeightTwips), theme, vertical: true)).ToList();
    }

    private static LineObject Ruled(string name, ObjectBounds at, Theme theme, bool vertical = false) => new()
    {
        Name = name, Bounds = at, ExtendToBottomOfSection = vertical,
        Format = new ObjectFormat { BorderColor = theme.Rule, BorderWidthTwips = 10, BorderTop = vertical ? (byte)0 : (byte)1, BorderLeft = vertical ? (byte)1 : (byte)0 },
    };
}
