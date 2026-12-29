using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Objects;
using SkiaSharp;

namespace Samesum.Core.Reports;

/// <summary>The look Beautify gives a report. Only the accent varies; the rest follows from it.</summary>
public sealed record Theme(string Accent)
{
    public static Theme Default { get; } = new("#1F5F5B");

    public string OnAccent => Luminance(Accent) > 0.4 ? "#16201F" : "#FFFFFF";
    /// <summary>The accent as text on white, darkened until it can be read.</summary>
    public string AccentText
    {
        get
        {
            string c = Accent;
            for (int i = 0; i < 12 && Luminance(c) > 0.18; i++) c = Mix(c, "#000000", 0.15);
            return c;
        }
    }
    public string Ink => "#1E2624";
    public string Rule => Mix(Accent, "#FFFFFF", 0.72);
    public string Stripe => Mix(Accent, "#FFFFFF", 0.94);
    public string Band => Mix(Accent, "#FFFFFF", 0.87);

    public static bool IsColor(string? value) => value is not null && Regex.IsMatch(value, "^#[0-9A-Fa-f]{6}$");

    private static (int R, int G, int B) Rgb(string c) =>
        (int.Parse(c.AsSpan(1, 2), NumberStyles.HexNumber), int.Parse(c.AsSpan(3, 2), NumberStyles.HexNumber), int.Parse(c.AsSpan(5, 2), NumberStyles.HexNumber));

    private static string Mix(string a, string b, double toB)
    {
        var (x, y) = (Rgb(a), Rgb(b));
        int M(int p, int q) => (int)Math.Round(p + (q - p) * toB);
        return $"#{M(x.R, y.R):X2}{M(x.G, y.G):X2}{M(x.B, y.B):X2}";
    }

    internal static bool IsDark(string color) => Luminance(color) < 0.4;

    /// <summary>Ink that can be read on a ground.</summary>
    internal static string On(string ground) => IsDark(ground) ? "#FFFFFF" : "#1E2624";

    private static double Luminance(string c)
    {
        static double L(int v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        var (r, g, b) = Rgb(c);
        return 0.2126 * L(r) + 0.7152 * L(g) + 0.0722 * L(b);
    }

    /// <summary>The colour as the arguments of Crystal's Color(r, g, b).</summary>
    internal static string CrystalColor(string c)
    {
        var (r, g, b) = Rgb(c);
        return $"Color({r}, {g}, {b})";
    }
}

/// <summary>
/// Redesigns a report without touching what it prints. It changes fonts, colours, the places and
/// widths of columns, rules, row height and the way the page is turned, and checks its own work against the report's fingerprint.
/// </summary>
public static partial class Beautifier
{
    // Narrower than Arial at the same size, so a value that fitted before still fits.
    // Named Calibri even where its metric twin Carlito stands in for it: the converter knows the
    // measurements of Calibri only, and without them drops the padding and turns sideways text upright.
    private static readonly string? Installed =
        new[] { "Calibri", "Carlito" }.FirstOrDefault(f => SKFontManager.Default.FontFamilies.Contains(f, StringComparer.OrdinalIgnoreCase));
    private static readonly string? NarrowFace = Installed is null ? null : "Calibri";

    private static readonly HashSet<string> WideFaces = new(StringComparer.OrdinalIgnoreCase)
        { "Arial", "Helvetica", "Tahoma", "Verdana", "Microsoft Sans Serif", "MS Sans Serif", "Segoe UI", "Times New Roman", "Liberation Sans" };

    internal static string? Face(string? name) => NarrowFace is not null && name is not null && WideFaces.Contains(name) ? NarrowFace : name;

    /// <param name="rows">What will be printed, so that rows are made tall enough for values that wrap.</param>
    /// <returns>The restyled report, and what could not be laid out as asked.</returns>
    public static (ReportDefinition Report, IReadOnlyList<string> Notes) Apply(ReportDefinition report, Theme theme, Arrangement? look = null, IReadOnlyDictionary<string, DataTable>? rows = null)
    {
        look ??= new Arrangement();
        var before = ReportModel.Fingerprint(report);
        if (look.Landscape) TurnSideways(report);
        string? note = look.FitColumns ? FitColumns(report) : null;
        var styled = Restyle(report, theme, look, isSubreport: false, rows);
        if (!before.SequenceEqual(ReportModel.Fingerprint(styled)))
            throw new InvalidOperationException("Beautify changed what the report prints, so its result was discarded.");
        return (styled, note is null ? [] : [note]);
    }

    private static ReportDefinition Restyle(ReportDefinition report, Theme theme, Arrangement look, bool isSubreport, IReadOnlyDictionary<string, DataTable>? rows = null)
    {
        var columns = report.Sections.Where(s => s.Type == SectionType.Details && !(s.Suppress && s.SuppressFormula is null))
            .SelectMany(s => s.Objects).OfType<FieldObject>().Where(f => f.Bounds.Width > 0).ToList();
        var headings = FindHeadings(report);
        var framed = isSubreport ? null : FramedTitle(report);
        var title = isSubreport ? null : framed?.Title ?? FindTitle(report, headings);
        var centred = FindCentred(report, headings, isSubreport ? null : Printable(report)).Where(c => c.Object != framed?.Title).ToList();

        var sections = new List<Section>();
        var replaced = new Dictionary<Section, Section>(ReferenceEqualityComparer.Instance);
        foreach (var section in report.Sections)
        {
            var row = headings.FirstOrDefault(h => h.Section == section);
            var sizes = section.Objects.OfType<TextObject>().Select(t => (Text: t, t.Format.FontSize)).ToList();
            foreach (var o in section.Objects) RestyleObject(report, section, o, theme, look, row?.Holds(o) == true, o == title, isSubreport);
            LevelSizes(section, t => sizes.First(s => ReferenceEquals(s.Text, t)).FontSize);
            Centre(centred.Where(c => section.Objects.Contains(c.Object)).ToList());

            if (framed is { } f && f.Section == section) Unframe(section, f.Frame, f.Title, Printable(report));
            var styled = section.Type switch
            {
                _ when row is not null => HeadingRow(report, section, row, columns, theme, isSubreport ? null : Printable(report)),
                SectionType.Details => RoomForText(report, DetailRow(section, theme, look, isSubreport && columns.Count > 0 ? columns.Max(c => c.Bounds.Left + c.Bounds.Width) : Printable(report)), rows),
                SectionType.PageHeader or SectionType.GroupHeader or SectionType.ReportHeader when RuledHeading(section, theme) is { } shaded => shaded,
                SectionType.GroupHeader => IsSingleLine(section) ? Taller(section, look.Rows == RowSpacing.Compact ? 1.2 : 1.5, theme.Band) : section,
                SectionType.GroupFooter => TotalRow(report, section, theme),
                SectionType.ReportFooter => IsSingleLine(section) ? TotalRow(report, section, theme) : section,
                _ => section,
            };
            replaced[section] = styled;
            sections.Add(styled);
        }

        // A box drawn down into a later section points at that section, which is now another object.
        foreach (var shape in sections.SelectMany(s => s.Objects).OfType<ShapeObject>())
            if (shape.EndSection is { } end && replaced.TryGetValue(end, out var now)) shape.EndSection = now;

        return report.WithSections(sections);
    }

    /// <param name="Frame">The box around the headings, if there is one.</param>
    /// <param name="Others">Words in that box that are in no single row over the columns, as in a heading of two levels.</param>
    private sealed record Row(Section Section, List<ReportObject> Objects, BoxObject? Frame, List<ReportObject> Others)
    {
        public bool Holds(ReportObject o) => Objects.Contains(o) || Others.Contains(o);
    }

    /// <summary>The rows of column headings: rows above the details whose objects stand over their columns.</summary>
    private static List<Row> FindHeadings(ReportDefinition report)
    {
        var rows = new List<Row>();
        // One details section at a time: an invoice has one kind of row for items and another for services.
        var tables = report.Sections.Where(s => s.Type == SectionType.Details).Select(s => s.Objects.OfType<FieldObject>().Where(f => f.Bounds.Width > 0).ToList())
            .Where(c => c.Count >= 2).ToList();
        foreach (var section in report.Sections.Where(s => s.Type is SectionType.PageHeader or SectionType.GroupHeader or SectionType.ReportHeader))
        {
            var words = section.Objects.Where(o => o is TextObject || o is FieldObject f && !ReportModel.IsNumeric(report, f)).ToList();
            var best = words.GroupBy(o => (int)Math.Round(o.Bounds.Top / 80.0))
                .Select(g => g.ToList())
                .Select(g => words.Where(o => Math.Abs(o.Bounds.Top - g[0].Bounds.Top) <= 40).ToList() is var level && tables.Any(columns => Heads(level, columns)) ? level : g)
                .Where(g => tables.Any(columns => Heads(g, columns)) && !Labels(g))
                .MaxBy(g => g[0].Bounds.Top) ?? Framed(section, words);
            // Anything printed under it means it is not a heading but a line of the letterhead.
            if (best is not null && !words.Any(o => o.Bounds.Top > best.Max(b => b.Bounds.Top + b.Bounds.Height)))
            {
                int top = best.Min(o => o.Bounds.Top), bottom = best.Max(o => o.Bounds.Top + o.Bounds.Height);
                var frame = section.Objects.OfType<BoxObject>().Where(b => b.EndSection is null && b.Bounds.Top <= top + 40 && b.Bounds.Top + b.Bounds.Height >= bottom - 40 && b.Bounds.Height <= 1400
                    && best.All(o => Middle(o) > b.Bounds.Left && Middle(o) < b.Bounds.Left + b.Bounds.Width)).MinBy(b => b.Bounds.Height);
                var others = frame is null ? [] : section.Objects.Where(o => o is TextObject or FieldObject && o.SuppressOverride != true && !best.Contains(o)
                    && o.Bounds.Top + o.Bounds.Height / 2 > frame.Bounds.Top && o.Bounds.Top + o.Bounds.Height / 2 < frame.Bounds.Top + frame.Bounds.Height
                    && Middle(o) > frame.Bounds.Left && Middle(o) < frame.Bounds.Left + frame.Bounds.Width).ToList();
                rows.Add(new Row(section, best, frame, others));
            }
        }
        return rows;

        // Levels that each cover half of the columns: in one box, the lowest words over every column are its headings.
        List<ReportObject>? Framed(Section section, List<ReportObject> words)
        {
            foreach (var box in section.Objects.OfType<BoxObject>().Where(b => b.EndSection is null && b.Bounds.Height is > 400 and <= 1400))
            {
                var inside = words.Where(o => o.Bounds.Top >= box.Bounds.Top - 40 && o.Bounds.Top + o.Bounds.Height <= box.Bounds.Top + box.Bounds.Height + 40 && Overlap(o, box) >= o.Bounds.Width - 60).ToList();
                foreach (var columns in tables)
                    if (columns.Select(c => inside.Where(o => Overlap(o, c) > 0).MaxBy(o => o.Bounds.Top)).OfType<ReportObject>().Distinct().ToList() is { Count: > 1 } lowest && Heads(lowest, columns) && !Labels(inside)) return lowest;
            }
            return null;
        }
        static int Middle(ReportObject o) => o.Bounds.Left + o.Bounds.Width / 2;
        // “Division:” and “Section:” name what stands beside them, not what stands below.
        static bool Labels(List<ReportObject> row) => row.OfType<TextObject>().Count(t => t.Text.TrimEnd().EndsWith(':')) is > 0 and var n && n * 4 >= row.Count;
    }

    // Each heading over a column of its own, and most columns with a heading.
    private static bool Heads(List<ReportObject> row, List<FieldObject> columns)
    {
        var over = row.Select(o => columns.Where(c => Overlap(o, c) > 0).MaxBy(c => Overlap(o, c))).ToList();
        return over.All(c => c is not null) && over.Distinct().Count() is var headed && headed >= 2 && headed >= columns.Count * 0.6 && headed >= row.Count * 0.8;
    }

    private static int Overlap(ReportObject a, ReportObject b) =>
        Math.Min(a.Bounds.Left + a.Bounds.Width, b.Bounds.Left + b.Bounds.Width) - Math.Max(a.Bounds.Left, b.Bounds.Left);

    private static ReportObject? FindTitle(ReportDefinition report, List<Row> headings) =>
        report.Sections.Where(s => s.Type is SectionType.ReportHeader or SectionType.PageHeader)
            .SelectMany(s => s.Objects)
            .Where(o => o is TextObject or FieldObject && !headings.Any(h => h.Holds(o)) && o.Format.FontSize >= 12)
            .MaxBy(o => o.Format.FontSize);

    private static void RestyleObject(ReportDefinition report, Section section, ReportObject o, Theme theme, Arrangement look, bool heading, bool title, bool inSubreport)
    {
        switch (o)
        {
            case LineObject:
                if (IsNeutral(o.Format.BorderColor)) o.Format = o.Format with { BorderColor = theme.Rule, BorderWidthTwips = Math.Min(o.Format.BorderWidthTwips, 15) };
                return;
            case BoxObject box:
                // A shaded box is a band behind something; an unshaded one is a frame.
                o.Format = o.Format with
                {
                    BorderColor = IsNeutral(o.Format.BorderColor) ? theme.Rule : o.Format.BorderColor,
                    BackColor = o.Format.BackColor is { } fill && !IsWhite(fill) && IsNeutral(fill) ? theme.Band : o.Format.BackColor,
                    DropShadow = false,
                };
                box.CornerEllipseWidthTwips = box.CornerEllipseHeightTwips = 0;
                return;
            case SubreportObject { Report: { } sub } holder:
                holder.Report = Restyle(sub, theme, look, isSubreport: true);
                return;
            case not (TextObject or FieldObject):
                return;
        }

        var was = o.Format;
        bool narrow = NarrowFace is not null && o.Format.FontName is { } face && WideFaces.Contains(face);
        // Bold is wider, so it is added only where the narrower face has made room for it.
        bool total = section.Type is SectionType.GroupFooter or SectionType.ReportFooter && o is FieldObject f && ReportModel.IsNumeric(report, f);
        bool bold = o.Format.Bold || narrow && (heading || title || total || section.Type == SectionType.GroupHeader);
        // A subreport's headings sit inside another table, so they are quieter than its own.
        string headingInk = inSubreport ? theme.AccentText : theme.OnAccent;
        // A white or grey ground would cover the band or stripe behind it. A dark bar takes the design's colour, a grey one its tint.
        string? ground = o.Format.BackColor is not { } back || IsWhite(back) || heading ? null : !IsNeutral(back) ? back : Theme.IsDark(back) ? theme.Accent : theme.Band;
        string? ink = IsNeutral(o.Format.ForeColor)
            ? heading ? headingInk : title || section.Type == SectionType.GroupHeader ? theme.AccentText : theme.Ink
            : heading ? headingInk : o.Format.ForeColor;
        // White letters without a ground of their own stand on something painted behind them.
        string? behind = ground ?? (o.Format.ForeColor is { } light && IsWhite(light) && !heading ? Painted(section, o, theme) : null);
        if (behind is not null && IsNeutral(o.Format.ForeColor)) ink = Theme.On(behind);

        o.Format = o.Format with
        {
            FontName = Face(o.Format.FontName),
            Bold = bold,
            ForeColor = ink,
            Underline = !heading && o.Format.Underline,
            BorderBottom = heading ? (byte)0 : o.Format.BorderBottom,
            BorderTop = heading ? (byte)0 : o.Format.BorderTop,
            BorderColor = IsNeutral(o.Format.BorderColor) ? theme.Rule : o.Format.BorderColor,
            BackColor = ground,
            MainRun = o.Format.MainRun is { } run ? Restyled(run) : null,
        };
        if (o is TextObject text)
        {
            var runs = text.Runs;
            text.Runs = runs.Select(Restyled).ToList();
            if (!Fits(text) && section.Type is SectionType.PageHeader or SectionType.ReportHeader or SectionType.GroupHeader && text.Format.HAlign == HorizontalAlignment.Center) MakeRoom(section, text, 240);
            // One line of the new face needs a hair more than the author's did.
            else if (!Fits(text) && text.Bounds.Height < 300) MakeRoom(section, text, 40);
            if (!Fits(text)) FitOrKeep(text, was, runs, ink);
            else if (text.Format.HAlign == HorizontalAlignment.Center && text.Bounds.Height < 900) KeepMiddle(text, was);
        }

        TextRun Restyled(TextRun r) => r with { FontName = Face(r.FontName), Bold = r.Bold || bold && !o.Format.IsTextObject, Underline = !heading && r.Underline };
    }

    /// <summary>
    /// Whether all lines of a text fit in its box. The new face is narrower but its lines are taller,
    /// and a line that does not fit is not printed at all.
    /// </summary>
    private static bool Fits(TextObject text)
    {
        // Sideways text runs along the box's height. Text with fields in it is measured by nobody before it prints.
        if (text.Format.CanGrow || Installed is null || text.Text.Length == 0 || text.Format.FontName != NarrowFace) return true;
        bool sideways = text.Format.TextRotation is 90 or 270;
        double width = (sideways ? text.Bounds.Height : text.Bounds.Width) / 20.0 - 5, height = (sideways ? text.Bounds.Width : text.Bounds.Height) / 20.0;
        double size = text.Runs.Select(r => r.FontSize).Append(text.Format.FontSize).Max() ?? 10;
        // A field in the text has no length yet. The face is narrower, so its value takes no more lines than it did.
        if (FieldInText().IsMatch(text.Text)) return size * 1.23 <= height + 1;
        using var face = Typefaces.Find(Installed, text.Format.Bold);
        using var font = new SKFont(face, (float)size);
        var (lines, breaksWord) = Wrapped(text.Text, font, width);
        if (breaksWord) return false;
        // What the engine asks for several lines of this face, padding included, found by trying it.
        return lines == 1 ? size * 1.23 <= height + 1 : size * (1.18 * lines + 0.77) <= height;
    }

    /// <summary>The colour of the bar or box a text stands on, as Beautified paints it.</summary>
    private static string? Painted(Section section, ReportObject o, Theme theme)
    {
        int x = o.Bounds.Left + o.Bounds.Width / 2, y = o.Bounds.Top + o.Bounds.Height / 2;
        string? fill = section.Objects.TakeWhile(b => b != o).Concat(section.Objects.SkipWhile(b => b != o).Skip(1)).LastOrDefault(b => b.Format.BackColor is { } c && !IsWhite(c) && b.Bounds.Left <= x && b.Bounds.Top <= y
            && b.Bounds.Left + b.Bounds.Width >= x && b.Bounds.Top + b.Bounds.Height >= y)?.Format.BackColor;
        return fill is null || !IsNeutral(fill) ? fill : Theme.IsDark(fill) ? theme.Accent : theme.Band;
    }

    /// <summary>Lets a heading of several lines use the empty room under it, before its letters are made smaller.</summary>
    private static void MakeRoom(Section section, TextObject text, int most)
    {
        var at = text.Bounds;
        int next = section.Objects.Where(o => o != text && o is not BoxObject && o.SuppressOverride != true && Overlap(o, text) > 0 && o.Bounds.Top >= at.Top + at.Height - 20).Select(o => o.Bounds.Top)
            .Concat(section.Objects.OfType<BoxObject>().Where(b => b.EndSection is null && b.Bounds.Top + b.Bounds.Height > at.Top + at.Height - 20).Select(b => b.Bounds.Top + b.Bounds.Height))
            .Append(section.HeightTwips).Min();
        for (int more = 20; more <= most && at.Top + at.Height + more <= next - 10; more += 20)
        {
            text.Bounds = at with { Height = at.Height + more };
            if (Fits(text)) return;
        }
        if (most < 100) text.Bounds = at;
    }

    /// <summary>A heading that took two lines and now takes one moves down half a line, so that it stays in the middle of its cell.</summary>
    private static void KeepMiddle(TextObject text, ObjectFormat was)
    {
        if (text.Text.Trim().Length == 0 || text.Format.TextRotation != 0) return;
        // A box with room for one line only never showed two.
        if (text.Bounds.Height < (was.FontSize ?? 10) * 1.15 * 20 * 1.8) return;
        int less = Lines(was) - Lines(text.Format), down = (int)(less * (text.Format.FontSize ?? 10) * 1.15 * 20 / 2);
        if (less > 0 && down < text.Bounds.Height / 2) text.Bounds = text.Bounds with { Top = text.Bounds.Top + down, Height = text.Bounds.Height - down };

        int Lines(ObjectFormat format)
        {
            using var face = Typefaces.Find(format.FontName == NarrowFace ? Installed : format.FontName, format.Bold);
            using var font = new SKFont(face, (float)(format.FontSize ?? 10));
            return Wrapped(text.Text, font, text.Bounds.Width / 20.0 - 2).Lines;
        }
    }

    /// <summary>Bold headings side by side that had one size keep one, though not every one of them had to get smaller.</summary>
    private static void LevelSizes(Section section, Func<TextObject, double?> before)
    {
        var words = section.Objects.OfType<TextObject>().Where(t => t.Format is { Bold: true, TextRotation: 0, FontSize: not null } && t.Format.FontName == NarrowFace && t.Runs.Count == 0 && t.Text.Trim().Length > 0).ToList();
        foreach (var text in words)
        {
            double least = words.Where(o => before(o) == before(text) && o.Format.HAlign == text.Format.HAlign
                && Math.Min(o.Bounds.Top + o.Bounds.Height, text.Bounds.Top + text.Bounds.Height) - Math.Max(o.Bounds.Top, text.Bounds.Top) > Math.Min(o.Bounds.Height, text.Bounds.Height) / 2).Min(o => o.Format.FontSize!.Value);
            if (least >= text.Format.FontSize) continue;
            var was = text.Format;
            text.Format = was with { FontSize = least };
            if (was.HAlign == HorizontalAlignment.Center && text.Bounds.Height < 900) KeepMiddle(text, was);
        }
    }

    private static void FitOrKeep(TextObject text, ObjectFormat was, IReadOnlyList<TextRun> runs, string? ink)
    {
        var (format, restyled) = (text.Format, text.Runs);
        foreach (double scale in new[] { 0.9, 0.8, 0.72 })
        {
            double? Smaller(double? size) => size is { } s ? Math.Max(6, Math.Round(s * scale * 2) / 2) : null;
            text.Format = format with { FontSize = Smaller(format.FontSize) };
            text.Runs = restyled.Select(r => r with { FontSize = Smaller(r.FontSize) }).ToList();
            if (Fits(text)) return;
        }
        // The author's own type did fit.
        text.Format = format with { FontName = was.FontName, FontSize = was.FontSize, Bold = was.Bold, MainRun = was.MainRun, ForeColor = ink };
        text.Runs = runs.ToList();
    }

    /// <summary>A report's name in a small frame of its own, a habit of old reports.</summary>
    private static (Section Section, BoxObject? Frame, TextObject Title)? FramedTitle(ReportDefinition report)
    {
        // The frame can also be the text's own border.
        foreach (var section in report.Sections.Where(s => s.Type is SectionType.ReportHeader or SectionType.PageHeader or SectionType.GroupHeader).Take(3))
            if (section.Objects.OfType<TextObject>().Where(t => t.Bounds.Top < 600 && t.Text.Length > 5 && t.Bounds.Width < report.Page.WidthTwips / 2
                && t.Format is { BorderLeft: > 0, BorderRight: > 0, BorderTop: > 0, BorderBottom: > 0, TextRotation: 0 }).MinBy(t => t.Bounds.Top) is { } bordered) return (section, null, bordered);
        foreach (var section in report.Sections.Where(s => s.Type is SectionType.ReportHeader or SectionType.PageHeader or SectionType.GroupHeader))
            foreach (var box in section.Objects.OfType<BoxObject>().Where(b => b.EndSection is null && b.Bounds.Height < 900 && b.Bounds.Width < report.Page.WidthTwips / 2))
            {
                var inside = section.Objects.Where(o => o != box && Overlap(o, box) > 0 && o.Bounds.Top < box.Bounds.Top + box.Bounds.Height && o.Bounds.Top + o.Bounds.Height > box.Bounds.Top).ToList();
                if (inside is [TextObject { Text.Length: > 5, Format.TextRotation: 0 } title] && title.Bounds.Top < 1200) return (section, box, title);
            }
        return null;
    }

    private static void Unframe(Section section, BoxObject? frame, TextObject title, int page)
    {
        var stood = frame?.Bounds ?? title.Bounds;
        bool middle = Math.Abs(stood.Left + stood.Width / 2 - page / 2) <= page * 0.025;
        if (frame is not null) section.Objects.Remove(frame);
        title.Format = title.Format with { BorderLeft = 0, BorderRight = 0, BorderTop = 0, BorderBottom = 0 };
        // The room the frame took is the title's.
        var (bounds, format) = (title.Bounds, title.Format);
        if (frame is not null) title.Bounds = frame.Bounds;
        foreach (double size in new[] { 15.0, 14, 13, 12, 11 })
        {
            if (size <= format.FontSize) break;
            title.Format = format with { FontSize = size, HAlign = middle ? HorizontalAlignment.Center : HorizontalAlignment.Left };
            if (title.Runs.Count == 0 && Fits(title) && OneLine(title)) return;
        }
        (title.Bounds, title.Format) = (bounds, format);

        static bool OneLine(TextObject t)
        {
            using var face = Typefaces.Find(Installed, bold: true);
            using var font = new SKFont(face, (float)t.Format.FontSize!.Value);
            return font.MeasureText(t.Text) < t.Bounds.Width / 20.0 - 4;
        }
    }

    /// <summary>
    /// A heading of several levels ruled into cells, as over a wage register: it has no single row
    /// to put a band behind, so the ruled block itself is shaded.
    /// </summary>
    private static Section? RuledHeading(Section section, Theme theme)
    {
        var uprights = section.Objects.OfType<LineObject>().Where(l => l.EndSection is null && l.Bounds.Width < 30 && l.Bounds.Height > 150).ToList();
        if (uprights.Count < 4 || section.Objects.Count(o => o is TextObject) < 4) return null;
        int left = uprights.Min(l => l.Bounds.Left), right = uprights.Max(l => l.Bounds.Left);
        int top = uprights.Min(l => l.Bounds.Top), bottom = Math.Min(section.HeightTwips, uprights.Max(l => l.Bounds.Top + l.Bounds.Height));
        // Lines this long rule a form into cells, not the headings of a table.
        if (section.Objects.OfType<BoxObject>().Any(b => b.Format.BackColor is not null) || bottom - top is < 150 or > 1600 || uprights.Select(l => l.Bounds.Left).Distinct().Count() < 4) return null;
        if (section.Objects.OfType<BoxObject>().Where(b => b.EndSection is null && b.Bounds.Left <= left + 30 && b.Bounds.Left + b.Bounds.Width >= right - 30 && b.Bounds.Top <= top + 60
            && b.Bounds.Top + b.Bounds.Height >= bottom - 60 && b.Bounds.Height <= 1600).MinBy(b => b.Bounds.Height) is { } around)
            (left, right, top, bottom) = (around.Bounds.Left, around.Bounds.Left + around.Bounds.Width, around.Bounds.Top, Math.Min(section.HeightTwips, around.Bounds.Top + around.Bounds.Height));
        foreach (var o in section.Objects.Where(o => o is TextObject && o.Bounds.Top >= top - 20 && o.Bounds.Top < bottom && IsNeutral(o.Format.ForeColor) || o.Format.ForeColor == theme.Ink && o is TextObject))
            if (o.Bounds.Top >= top - 20) o.Format = o.Format with { ForeColor = theme.AccentText };
        return section.With([new BoxObject
        {
            Name = "SamesumHeading",
            Bounds = new ObjectBounds(left, top, right - left, bottom - top),
            Format = new ObjectFormat { BackColor = theme.Band, BorderColor = theme.Band },
        }, .. section.Objects]);
    }

    private static Section HeadingRow(ReportDefinition report, Section section, Row row, List<FieldObject> columns, Theme theme, int? printable)
    {
        foreach (var o in row.Objects)
        {
            var under = columns.Where(c => Overlap(o, c) > 0).MaxBy(c => Overlap(o, c))!;
            bool number = ReportModel.IsNumeric(report, under);
            if (!number || row.Others.Count > 0 || o.Format.HAlign == HorizontalAlignment.Center && Ruled(report) || under.Format.HAlign is not (HorizontalAlignment.Right or HorizontalAlignment.Default) || o.Format.HAlign == HorizontalAlignment.Right) continue;
            int right = under.Bounds.Left + under.Bounds.Width, left = right - o.Bounds.Width;
            bool clear = row.Objects.All(x => x == o || x.Bounds.Left >= right + 60 || x.Bounds.Left + x.Bounds.Width <= left - 60
                // A neighbour on the left it already touches is no nearer if the heading does not move that way.
                || x.Bounds.Left < o.Bounds.Left && left >= o.Bounds.Left);
            if (!clear || left < 0) continue;
            o.Format = o.Format with { HAlign = HorizontalAlignment.Right };
            o.Bounds = o.Bounds with { Left = left };
        }

        int top = row.Objects.Min(o => o.Bounds.Top), bottom = row.Objects.Max(o => o.Bounds.Top + o.Bounds.Height);
        // Stripes run from margin to margin, so the band over them does too.
        int start = 0, end = Math.Max(row.Objects.Max(o => o.Bounds.Left + o.Bounds.Width),
            printable ?? columns.Max(c => c.Bounds.Left + c.Bounds.Width));
        // A table the author ruled into columns ends at its own outer lines, or at the box around each row.
        var details = report.Sections.Where(s => s.Type == SectionType.Details).SelectMany(s => s.Objects).ToList();
        var uprights = details.OfType<LineObject>().Where(l => l.Bounds.Width < 30 && l.Bounds.Height > 100).Select(l => l.Bounds.Left)
            .Concat(details.OfType<BoxObject>().Where(b => b.Bounds.Height > 100).SelectMany(b => new[] { b.Bounds.Left, b.Bounds.Left + b.Bounds.Width })).ToList();
        if (uprights.Count >= 3 && uprights.Min() <= row.Objects.Min(o => o.Bounds.Left) + 60 && uprights.Max() >= row.Objects.Max(o => o.Bounds.Left + o.Bounds.Width) - 60)
            (start, end) = (uprights.Min(), uprights.Max());

        string fill = printable is null ? theme.Band : theme.Accent;
        var objects = section.Objects.ToList();
        var ground = row.Frame ?? objects.OfType<BoxObject>().FirstOrDefault(b => b.EndSection is null && b.Bounds.Top <= top + 40
            && b.Bounds.Top + b.Bounds.Height >= bottom - 40 && b.Bounds.Height < 3 * (bottom - top));
        if (ground is not null)
        {
            ground.Bounds = ground.Bounds with { Left = start, Width = end - start };
            ground.Format = ground.Format with { BackColor = fill, BorderTop = 0, BorderBottom = 0, BorderLeft = 0, BorderRight = 0, BorderColor = fill };
            return section;
        }

        // Lines ruled just under the headings do the job the band now does.
        objects.RemoveAll(o => o is LineObject { EndSection: null } && o.Bounds.Top >= top - 60 && o.Bounds.Top <= bottom + 80);
        int pad = printable is null ? 30 : 70;
        int shift = Math.Max(0, pad - top);
        if (shift > 0)
            foreach (var o in objects) o.Bounds = o.Bounds with { Top = o.Bounds.Top + shift };
        int height = bottom - top + 2 * pad;
        objects.Insert(0, new BoxObject
        {
            Name = "SamesumHeading",
            Bounds = new ObjectBounds(start, top + shift - pad, end - start, height),
            Format = new ObjectFormat { BackColor = fill, BorderColor = fill },
        });
        return section.With(objects, Math.Max(section.HeightTwips + shift, bottom + shift + pad));
    }

    /// <summary>Whether upright lines rule the table into columns, so that a heading stands in a cell of its own.</summary>
    private static bool Ruled(ReportDefinition report) => report.Sections.Where(s => s.Type is SectionType.Details or SectionType.PageHeader or SectionType.ReportHeader)
        .Any(s => s.Objects.OfType<LineObject>().Count(l => l.Bounds.Width < 30 && l.Bounds.Height > 100) >= (s.Type == SectionType.Details ? 1 : 2));

    /// <summary>
    /// Text boxes are often drawn narrower than the ruled cell they stand in, and then wrap for no
    /// reason. Text gets the whole of its cell.
    /// </summary>
    private static void FillCells(Section section)
    {
        const int pad = 30;
        var words = section.Objects.Where(o => o is TextObject or FieldObject).ToList();
        var boxes = section.Objects.OfType<BoxObject>().Where(b => b.EndSection is null && b.Bounds.Height > section.HeightTwips * 0.8).ToList();
        var edges = boxes.SelectMany(b => new[] { b.Bounds.Left, b.Bounds.Left + b.Bounds.Width })
            .Concat(section.Objects.OfType<LineObject>().Where(l => l.EndSection is null && l.Bounds.Width < 30 && l.Bounds.Height > section.HeightTwips * 0.8).Select(l => l.Bounds.Left))
            .Distinct().Order().ToList();
        if (edges.Count < 3 || words.Count == 0 || section.HeightTwips > 900 || words.Max(o => o.Bounds.Top) - words.Min(o => o.Bounds.Top) > 60) return;
        var alone = new List<(ReportObject Object, int Left, int Right)>();
        foreach (var o in words)
        {
            var (from, to) = (o.Bounds.Left, o.Bounds.Left + o.Bounds.Width);
            int cell = edges.FindIndex(e => e > (from + to) / 2);
            if (cell <= 0 || from < edges[cell - 1] - 30 || to > edges[cell] + 30 || o.Format.TextRotation != 0) return;
            alone.Add((o, edges[cell - 1], edges[cell]));
        }
        foreach (var (o, left, right) in alone)
        {
            var (from, to) = (o.Bounds.Left, o.Bounds.Left + o.Bounds.Width);
            // Only text wraps, and only where nothing shares the cell. It widens away from the side it is aligned to.
            if (o.Format.CanGrow && alone.Count(a => a.Left == left) == 1)
            {
                if (o.Format.HAlign is not (HorizontalAlignment.Left or HorizontalAlignment.Default or HorizontalAlignment.Justify)) from = Math.Min(from, left + pad);
                if (o.Format.HAlign is not HorizontalAlignment.Right) to = Math.Max(to, right - pad);
            }
            o.Bounds = o.Bounds with { Left = from, Width = to - from };
        }
    }

    /// <summary>
    /// A row grows with a value that wraps, but the lines and boxes in it do not, so the text prints
    /// across them. The row is made as tall as its longest value needs, lines and all.
    /// </summary>
    private static Section RoomForText(ReportDefinition report, Section section, IReadOnlyDictionary<string, DataTable>? rows)
    {
        var growing = section.Objects.OfType<FieldObject>().Where(f => f.Format.CanGrow).ToList();
        // A line over the words is not in their way, however many lines they take.
        if (rows is null || growing.Count == 0 || !section.Objects.Any(o => o is ShapeObject { EndSection: null } && o.Bounds.Top + o.Bounds.Height > growing.Min(f => f.Bounds.Top))) return section;
        int missing = 0;
        foreach (var field in growing)
        {
            if (field.Format.TextRotation != 0
                || !rows.TryGetValue(field.TableName, out var table) || !table.Columns.Contains(field.FieldName) || table.Columns[field.FieldName]!.DataType != typeof(string)) continue;
            double size = field.Format.FontSize ?? 10;
            using var face = Typefaces.Find(field.Format.FontName == NarrowFace ? Installed : field.Format.FontName, field.Format.Bold);
            using var font = new SKFont(face, (float)size);
            // The converter breaks lines over the whole width, in whole pixels, which can cost a point or two.
            double width = field.Bounds.Width / 20.0 - 2;
            int lines = table.Rows.Cast<DataRow>().Select(r => r[field.FieldName] as string).OfType<string>().Distinct().Select(v => Wrapped(v, font, width).Lines).DefaultIfEmpty(1).Max();
            // Past this one value would stretch every row of the table out of shape.
            lines = Math.Min(lines, 6);
            if (field.Format.MaxLines > 0) lines = Math.Min(lines, field.Format.MaxLines);
            if (lines > 1) missing = Math.Max(missing, field.Bounds.Top + (int)(lines * size * 1.15 * 20) + 40 - section.HeightTwips);
        }
        if (missing <= 0) return section;
        foreach (var shape in section.Objects.OfType<ShapeObject>().Where(s => s.EndSection is null))
        {
            if (shape.Bounds.Height > section.HeightTwips * 0.6) shape.Bounds = shape.Bounds with { Height = shape.Bounds.Height + missing };
            else if (shape.Bounds.Top > section.HeightTwips * 0.6) shape.Bounds = shape.Bounds with { Top = shape.Bounds.Top + missing };
        }
        return section.With(height: section.HeightTwips + missing);
    }

    private static (int Lines, bool BreaksWord) Wrapped(string text, SKFont font, double width)
    {
        int lines = 0;
        bool breaks = false;
        foreach (string paragraph in text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
        {
            lines++;
            double used = 0;
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                double w = font.MeasureText(word), space = used > 0 ? font.MeasureText(" ") : 0;
                if (used > 0 && used + space + w > width) { lines++; (used, space) = (0, 0); }
                if (w > width) { breaks = true; lines += (int)(w / width); w %= width; }
                used += space + w;
            }
        }
        return (lines, breaks);
    }

    private static Section DetailRow(Section section, Theme theme, Arrangement look, int page)
    {
        FillCells(section);
        if (!IsSingleLine(section))
            return section.BackColorFormula is { } painted && StripeFormula().IsMatch(painted) ? section.With(backColorFormula: Grey().Replace(painted, Theme.CrystalColor(theme.Stripe))) : section;
        double lines = look.Rows == RowSpacing.Compact ? 1.15 : 1.45;
        bool own = !string.IsNullOrWhiteSpace(section.BackColorFormula);
        // The author's own stripe keeps its rule and changes only its grey. Any other colour
        // formula means something, and stays as it is.
        string? restriped = own && StripeFormula().IsMatch(section.BackColorFormula!)
            ? Grey().Replace(section.BackColorFormula!, Theme.CrystalColor(theme.Stripe))
            : null;
        var row = Taller(section, lines, null, restriped);
        // Lines the author ruled are the table's own style.
        if (section.Objects.Any(o => o is LineObject)) return row;

        var words = row.Objects.Where(Prints).OrderBy(o => o.Bounds.Left).ToList();
        if (words.Count == 0) return row;
        // A stripe is painted behind each object by itself, so where two overlap the second one's
        // would cover the end of the first one's text. Those rows get a rule instead.
        bool overlap = words.Zip(words.Skip(1)).Any(p => Overlap(p.First, p.Second) > 0);
        if (look.Table == TableStyle.Striped && !overlap)
            return own ? row : row.With(backColorFormula: $"if RecordNumber mod 2 = 0 then {Theme.CrystalColor(theme.Stripe)} else crNoColor");
        // Another table style was asked for, so the author's stripes make way. A colour that means something does not.
        if (own && restriped is null || section.BackColor is not null) return row;
        if (own && look.Table != TableStyle.Striped) row = row.With(backColorFormula: "crNoColor");
        var ruled = Ruled("SamesumRule", new ObjectBounds(0, row.HeightTwips - 10, page, 0), theme);
        return row.With([.. row.Objects, ruled, .. look.Table == TableStyle.Grid ? GridLines(row, page, theme) ?? [] : []]);
    }

    private static Section TotalRow(ReportDefinition report, Section section, Theme theme)
    {
        var totals = section.Objects.OfType<FieldObject>().Where(f => ReportModel.IsNumeric(report, f)).ToList();
        if (totals.Count == 0 || !IsSingleLine(section)) return section;
        return Taller(section, 1.5, section.Type == SectionType.ReportFooter ? theme.Band : null);
    }

    private static bool IsSingleLine(Section section)
    {
        var words = section.Objects.Where(o => o is TextObject or FieldObject).ToList();
        return words.Count > 0 && section.HeightTwips < 700
            && !section.Objects.Any(o => o is SubreportObject or ImageObject or ChartObject or CrossTabObject or BoxObject)
            && words.Max(o => o.Bounds.Top) - words.Min(o => o.Bounds.Top) < 120;
    }

    private static Section Taller(Section section, double lines, string? backColor, string? backColorFormula = null)
    {
        double size = section.Objects.Max(o => o.Format.FontSize) ?? 10;
        int height = Math.Max(section.HeightTwips, (int)(size * 20 * lines));
        int shift = (height - section.HeightTwips) / 2;
        foreach (var o in section.Objects.Where(o => shift > 0))
            o.Bounds = o.Bounds with { Top = o.Bounds.Top + (o is LineObject ? height - section.HeightTwips : shift) };
        return section.With(height: height, backColor: backColor, backColorFormula: backColorFormula);
    }

    // Black, white or a grey: a colour nobody chose to mean anything.
    private static bool IsNeutral(string? c) =>
        !Theme.IsColor(c) || (c![1..3].Equals(c[3..5], StringComparison.OrdinalIgnoreCase) && c[3..5].Equals(c[5..7], StringComparison.OrdinalIgnoreCase));

    private static bool IsWhite(string c) => c.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\{[^{}]+\}")]
    private static partial Regex FieldInText();

    [GeneratedRegex(@"\bmod\s*\(?\s*2\b|\bremainder\s*\([^,]+,\s*2\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex StripeFormula();

    [GeneratedRegex(@"\bcr(Silver|Gray)\b|\bcolor\s*\(\s*(\d+)\s*,\s*\2\s*,\s*\2\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex Grey();
}
