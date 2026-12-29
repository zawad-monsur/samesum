using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Objects;
using SkiaSharp;

namespace Samesum.Core.Reports;

public static partial class Beautifier
{
    private sealed record Middle(ReportObject Object, int Left, int Right);

    /// <summary>
    /// Headings that stand in the middle of the page or of a ruled block. Old reports often centre one by hand, with a
    /// left-aligned box pushed along until it looks right. In a narrower face it then hangs to the left. These are
    /// found before the face changes, while the middle can still be measured.
    /// </summary>
    /// <param name="page">The printable width, or null in a subreport, which does not know how wide it is.</param>
    private static List<Middle> FindCentred(ReportDefinition report, List<Row> headings, int? page)
    {
        var found = new List<Middle>();
        for (int s = 0; s < report.Sections.Count; s++)
        {
            var section = report.Sections[s];
            var shown = section.Objects.Where(o => o is not ShapeObject && o.SuppressOverride != true && o.Bounds.Width > 0).ToList();
            foreach (var o in shown.Where(o => o is TextObject { Runs.Count: <= 1 } or FieldObject { Format.HAlign: HorizontalAlignment.Center }))
            {
                // Beside anything else, under a ground of its own or inside a row of headings, its place means something.
                // A bar painted by an empty text of the same colour is the block it stands in.
                var bar = o.Format.BackColor is null ? null : shown.FirstOrDefault(x => x != o && x is TextObject { Text: var none } && none.Trim().Length == 0 && x.Format.BackColor == o.Format.BackColor
                    && x.Bounds.Left <= o.Bounds.Left && x.Bounds.Left + x.Bounds.Width >= o.Bounds.Left + o.Bounds.Width && x.Bounds.Top <= o.Bounds.Top && x.Bounds.Top + x.Bounds.Height >= o.Bounds.Top + o.Bounds.Height);
                if (o.Format.BackColor is not null && bar is null) continue;
                if (o.Format is not { TextRotation: 0, BorderLeft: 0, BorderRight: 0, BorderTop: 0, BorderBottom: 0 } || headings.Any(h => h.Holds(o))) continue;
                if (Span(o) is not var (from, to) || to <= from) continue;
                var (left, right) = bar is null ? Block(s, o, from, to) : (bar.Bounds.Left, bar.Bounds.Left + bar.Bounds.Width);
                bool ruled = left is not null && right is not null;
                if (!ruled && (left is not null || right is not null || page is null)) continue;
                int start = left ?? 0, end = right ?? page!.Value, width = end - start;
                if (width < 3000 || to - from > width * 0.75 || from < start || to > end) continue;
                if (shown.Any(x => x != o && x != bar && Math.Min(x.Bounds.Top + x.Bounds.Height, o.Bounds.Top + o.Bounds.Height) - Math.Max(x.Bounds.Top, o.Bounds.Top) > 40
                    && x.Bounds.Left < end && x.Bounds.Left + x.Bounds.Width > start)) continue;
                // A line drawn under the words was made to fit them where they are.
                if (section.Objects.OfType<LineObject>().Any(l => l.Bounds.Height < 30 && l.Bounds.Width < width * 0.75 && l.Bounds.Width > 0 && Overlap(l, o) > 0
                    && l.Bounds.Top - o.Bounds.Top - o.Bounds.Height is > -120 and < 80)) continue;
                if (Math.Abs((from + to) / 2.0 - (start + end) / 2.0) <= width * (ruled ? 0.06 : 0.025)) found.Add(new Middle(o, start, end));
            }
        }
        return found;

        // From the first letter to the last, or the whole box where the text is centred in it.
        static (int, int)? Span(ReportObject o)
        {
            if (o.Format.HAlign == HorizontalAlignment.Center) return (o.Bounds.Left, o.Bounds.Left + o.Bounds.Width) is var (l, r) && o is TextObject c && Letters(c) is { } own ? ((l + r - own) / 2, (l + r + own) / 2) : (l, r);
            if (o is not TextObject t || t.Format.HAlign is not (HorizontalAlignment.Left or HorizontalAlignment.Default) || Letters(t) is not { } wide || wide > t.Bounds.Width + 40) return null;
            return (t.Bounds.Left, t.Bounds.Left + wide);
        }

        static int? Letters(TextObject t)
        {
            // Spaces in front are another way to centre by hand.
            if (t.Text.Trim().Length < 2 || t.Text.Contains('\n') || t.Text.Contains('{') || t.Text.Length > 0 && char.IsWhiteSpace(t.Text[0])) return null;
            using var face = Typefaces.Find(t.Format.FontName, t.Format.Bold);
            using var font = new SKFont(face, (float)(t.Runs.Select(r => r.FontSize).Append(t.Format.FontSize).Max() ?? 10));
            return (int)(font.MeasureText(t.Text) * 20);
        }

        // The upright lines and box sides next to it on both sides, also those of a box that starts or ends in another section.
        (int? Left, int? Right) Block(int at, ReportObject o, int from, int to)
        {
            int y = o.Bounds.Top + o.Bounds.Height / 2;
            var edges = new List<int>();
            for (int i = 0; i <= at; i++)
                foreach (var shape in report.Sections[i].Objects.OfType<ShapeObject>())
                {
                    int last = shape.EndSection is { } end ? report.Sections.IndexOf(end) : i;
                    if (last < at || i == at && shape.Bounds.Top > y || last == at && (shape.EndSection is null ? shape.Bounds.Top + shape.Bounds.Height : shape.EndBottomTwips) < y) continue;
                    if (shape is BoxObject) edges.AddRange([shape.Bounds.Left, shape.Bounds.Left + shape.Bounds.Width]);
                    else if (shape.Bounds.Width < 30) edges.Add(shape.Bounds.Left);
                }
            return (edges.Where(e => e <= from).Select(e => (int?)e).Max(), edges.Where(e => e >= to).Select(e => (int?)e).Min());
        }
    }

    private static void Centre(List<Middle> found)
    {
        const int pad = 30;
        foreach (var (o, left, right) in found)
        {
            o.Bounds = o.Bounds with { Left = left + pad, Width = right - left - 2 * pad };
            o.Format = o.Format with { HAlign = HorizontalAlignment.Center };
        }
    }
}
