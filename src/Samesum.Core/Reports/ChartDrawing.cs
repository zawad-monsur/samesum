using System.Drawing;
using System.Globalization;
using System.Runtime.CompilerServices;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Reporting.Rdl;
using SkiaSharp;

namespace Samesum.Core.Reports;

/// <summary>
/// Draws charts on the laid-out pages the way Crystal does, as shapes and text instead of the engine's flat picture.
/// <see cref="ChartText"/> puts each chart's figures on the page as hidden marks, because only the engine knows which rows
/// belong to it. They are read and taken off here. The proportions were measured in PDFs printed by Crystal itself.
/// </summary>
internal sealed class ChartDrawing
{
    private const char Mark = '\uE000', Next = '\uE001';
    private sealed record Known(ChartObject Chart, ChartLook Look, double Width, double Height);
    private sealed record Found(Known Known, double X, double Y, List<(string Label, double[] Values)> Rows);

    private readonly List<Known> known = [];

    /// <summary>A Gantt chart of one amount. It has no start and end dates to draw a bar between, so Crystal prints it without any.</summary>
    public static bool BareGantt(ChartObject chart) => SkippedCharts.Of(chart) is { Style: 13, Plotted: null };

    public static bool Draws(ChartObject chart) => chart.Kind is ChartKind.Pie or ChartKind.Doughnut || BareGantt(chart)
        || chart is { Kind: ChartKind.Column, DepthEffect: false } && SkippedCharts.Of(chart).Plotted is { } plotted && (chart.Stacking == ChartStacking.None || plotted.Fields.Count == 1);

    /// <summary>The start of the text that marks where a chart stands.</summary>
    public string Register(ChartObject chart, double width, double height)
    {
        known.Add(new Known(chart, SkippedCharts.Of(chart), width, height));
        return $"{Mark}{known.Count - 1}";
    }

    /// <summary>An expression for the text that carries one row of a chart: a label and its values.</summary>
    public static string Row(string label, IEnumerable<string> values) =>
        $"=\"{Mark}{Next}\" & {label}" + string.Concat(values.Select(v => $" & \"{Next}\" & Format({v}, \"0.##########\")"));

    public void Draw(Pages pages)
    {
        if (known.Count == 0) return;
        var all = pages.Cast<Page>().ToList();
        for (int p = 0; p < all.Count; p++)
        {
            Found? open = null;
            var here = new List<Found>();
            foreach (var mark in all[p].Cast<PageItem>().OfType<PageText>().Where(t => t.Text is { Length: > 1 } s && s[0] == Mark).ToList())
            {
                Remove(all[p], mark);
                string[] parts = mark.Text[1..].Split(Next);
                if (parts[0].Length > 0) here.Add(open = new Found(known[int.Parse(parts[0], CultureInfo.InvariantCulture)], mark.X, mark.Y, []));
                else open?.Rows.Add((parts[1], [.. parts.Skip(2).Select(Number)]));
            }
            foreach (var chart in here)
            {
                // A chart that did not fit under its marks was moved to the next page.
                var (page, picture) = all.Skip(p).Take(2).Select(on => (on, on.Cast<PageItem>().OfType<PageImage>().FirstOrDefault(i =>
                    Math.Abs(i.X - chart.X) < 2 && Math.Abs(i.W - chart.Known.Width) < 3 && (on != all[p] || Math.Abs(i.Y - chart.Y) < 2)))).FirstOrDefault(f => f.Item2 is not null);
                if (picture is null) continue;
                Remove(page, picture);
                // The engine adds how far down the page it has come to the place of everything put on it.
                (page.XOffset, page.YOffset) = (0, 0);
                new Artist(page, chart.Known, picture.X, picture.Y, chart.Rows).Draw();
            }
        }
    }

    private static double Number(string text) => double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RemoveObject")]
    private static extern void Remove(Page page, PageItem item);

    private sealed class Artist(Page page, Known known, double left, double top, List<(string Label, double[] Values)> rows)
    {
        private readonly ChartObject chart = known.Chart;
        private readonly double width = known.Width, height = known.Height;
        // Beautified: flat, in the design's colours and font, and with nothing around it that carries no information.
        private readonly Theme? modern = known.Look.Theme;
        private Color Ink => modern is null ? Color.Black : ColorTranslator.FromHtml(modern.Ink);
        private Color Hair => modern is null ? Color.Black : Color.FromArgb(150, 158, 156);
        private static readonly string[] Calm = ["#D9933D", "#4F7CAC", "#B4523F", "#7E6BA8", "#8C9A45", "#46A3A0", "#A85C82", "#6B7785"];

        public void Draw()
        {
            string title = chart.Title.Trim();
            if (title.Length > 0)
            {
                var (l, t, r, b) = chart.TitleArea ?? (0, 0.027, 1, 0.1);
                double size = Size(chart.TitleFont, 14), room = width * 0.98;
                var lines = Wrapped(title, chart.TitleFont, size, room, chart.TitleFont.Bold);
                double middle = top + (t + b) / 2 * height - (lines.Count - 1) * size * 0.575;
                for (int i = 0; i < lines.Count; i++)
                    Write(lines[i], left + (l + r) / 2 * width, middle + size * (0.325 + i * 1.15), chart.TitleFont, size, TextAlignEnum.Center, bold: chart.TitleFont.Bold, colour: modern is null ? null : ColorTranslator.FromHtml(modern.AccentText));
            }
            if (known.Look.Caption.Length > 0)
                Write(known.Look.Caption, left + width * 0.971, top + height * 0.965, chart.LegendFont, Size(chart.LegendFont, 8) * 1.1, TextAlignEnum.Right, bold: true, italic: true, colour: Color.FromArgb(128, 128, 128));
            if (chart.Kind is ChartKind.Pie or ChartKind.Doughnut) Pie();
            else if (BareGantt(chart)) Gantt();
            else Bars();
        }

        private void Pie()
        {
            var slices = rows.Select((r, i) => (r.Label, Value: Math.Max(0, r.Values.FirstOrDefault()), Colour: Palette(i))).ToList();
            double total = slices.Sum(s => s.Value);
            string shares = known.Look.Percent ?? "0.0%";
            string Share(double v) => (total == 0 ? 0 : v / total).ToString(shares, CultureInfo.InvariantCulture);

            var frame = chart.PlotFrame ?? (0.018, 0.11, 0.77, 0.97);
            double from = left + frame.Left * width, to = left + frame.Right * width;
            if (chart.ShowLegend)
                to = Math.Min(to, Legend([.. slices.Select(s => (s.Label, Share(s.Value), s.Colour)), ("Total:", Share(total), Color.Empty)]) - 0.014 * width);

            // Beautified keeps the angle, so that each label stays on its side of the pie.
            var (tilt, start, thick) = chart.PieView ?? (0, 90, 0);
            bool names = chart.DataPoints is ChartDataPoints.Label or ChartDataPoints.LabelAndValue, amounts = chart.DataPoints is ChartDataPoints.Value or ChartDataPoints.LabelAndValue;
            // With nothing but names beside it, Crystal lets the pie grow a little.
            double rx = (tilt <= 0 ? 0.42 : names && !amounts ? 0.456 : 0.4347) * Math.Min((frame.Bottom - frame.Top) * height, to - from), ry = rx * (1 - Math.Clamp(tilt, 0, 75) / 90.0);
            double depth = tilt > 0 ? rx * thick * 0.00033 : 0;
            double cx = (from + to) / 2, cy = top + (frame.Top + frame.Bottom) / 2 * height - depth * 0.72;
            // The labels keep the rows they have beside a tilted pie, and a flat one takes the height of that.
            double highestEdge = cy - ry * 1.06, lowestEdge = cy + ry * 1.085 + depth, reach = 1.3 * rx;
            if (modern is not null) (rx, ry, cy, depth) = (ry + depth / 2, ry + depth / 2, cy + depth / 2, 0);
            if (total == 0) return;

            PointF At(double degrees, double part, double down = 0) =>
                new((float)(cx + rx * part * Math.Cos(degrees * Math.PI / 180)), (float)(cy - ry * part * Math.Sin(degrees * Math.PI / 180) + down));
            static IEnumerable<double> Steps(double a, double b)
            {
                int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(b - a) / 2));
                return Enumerable.Range(0, n + 1).Select(i => a + (b - a) * i / n);
            }
            // The stretches of an arc, given clockwise, that face up (the back) or down (the front).
            static IEnumerable<(double A, double B)> Facing(double a, double b, bool front)
            {
                for (int turn = -2; turn <= 2; turn++)
                {
                    double high = turn * 360 + (front ? 0 : 180), low = high - 180;
                    if (Math.Min(a, high) - Math.Max(b, low) > 0.01) yield return (Math.Min(a, high), Math.Max(b, low));
                }
            }

            double Hole = modern is null ? 0.7 : 0.62;
            bool ring = chart.Kind == ChartKind.Doughnut;
            var arcs = new List<(double A, double B, Color Colour, string Label, double Value)>();
            double angle = start;
            foreach (var s in slices.Where(s => s.Value > 0))
            {
                double end = angle - 360 * s.Value / total;
                arcs.Add((angle, end, s.Colour, s.Label, s.Value));
                angle = end;
            }
            if (depth > 0)
                foreach (var arc in arcs)
                {
                    foreach (var (a, b) in Facing(arc.A, arc.B, front: true))
                        Fill([.. Steps(a, b).Select(d => At(d, 1)), .. Steps(b, a).Select(d => At(d, 1, depth))], Dark(arc.Colour, 0.775));
                    if (ring)
                        foreach (var (a, b) in Facing(arc.A, arc.B, front: false))
                            Fill([.. Steps(a, b).Select(d => At(d, Hole)), .. Steps(b, a).Select(d => At(d, Hole, Math.Min(depth, ry * Hole)))], Dark(arc.Colour, 0.627));
                }
            foreach (var arc in arcs)
                Fill(ring ? [.. Steps(arc.A, arc.B).Select(d => At(d, 1)), .. Steps(arc.B, arc.A).Select(d => At(d, Hole))]
                    : arcs.Count == 1 ? [.. Steps(arc.A, arc.B).Select(d => At(d, 1))] : [.. Steps(arc.A, arc.B).Select(d => At(d, 1)), At(0, 0)], arc.Colour);
            if (modern is not null && arcs.Count > 1)
                foreach (var arc in arcs)
                    Line(At(arc.A, ring ? Hole : 0).X, At(arc.A, ring ? Hole : 0).Y, At(arc.A, 1).X, At(arc.A, 1).Y, 1.2, Color.White);

            var font = chart.CategoryLabelFont;
            double size = Size(font, 8);
            string Amount(double v) => known.Look.Percent is null ? v.ToString(chart.DataPointFormat ?? "#,##0", CultureInfo.InvariantCulture) : Share(v);
            if (ring && amounts && known.Look.Percent is null)
                Write(Amount(total), cx, cy + size * 0.38, font, size * 1.15, TextAlignEnum.Center, bold: true);
            if (!names && !amounts) return;

            int deep = names && amounts ? 2 : 1;
            double pitch = size * (deep == 1 ? 1.11 : 2.4), extra = (deep - 1) * size * 1.1;
            double highest = highestEdge - extra, lowest = lowestEdge + (amounts && deep == 1 ? size * 0.9 : extra);
            // Each side stacks its labels from the outermost row. With figures, where both sides have some, the left starts a line lower at the top and the right a line higher at the bottom.
            var middles = arcs.Select(a => At((a.A + a.B) / 2, 1)).ToList();
            double line = amounts ? deep == 1 ? pitch : pitch * 0.55 : 0;
            bool Both(bool above) => middles.Any(m => m.Y < cy == above && m.X > cx) && middles.Any(m => m.Y < cy == above && m.X <= cx);
            double topLeft = Both(true) ? line : 0, bottomRight = Both(false) ? line : 0;
            foreach (var side in arcs.Select(a => (Arc: a, Middle: (a.A + a.B) / 2)).GroupBy(a => Math.Cos(a.Middle * Math.PI / 180) > 1e-6))
            {
                var ordered = side.Select(s => (s.Arc, Edge: At(s.Middle, 1))).OrderBy(s => s.Edge.Y).ToList();
                double step = ordered.Count > 1 ? Math.Min(pitch, (lowest - highest - (side.Key ? bottomRight : topLeft)) / (ordered.Count - 1)) : pitch;
                int upper = ordered.Count(s => s.Edge.Y < cy);
                double end = cx + (side.Key ? reach : -reach);
                for (int i = 0; i < ordered.Count; i++)
                {
                    var (arc, edge) = ordered[i];
                    double y = i < upper ? highest + (side.Key ? 0 : topLeft) + i * step : lowest - (side.Key ? bottomRight : 0) - (ordered.Count - 1 - i) * step;
                    string[] says = [.. new[] { names ? arc.Label : null, amounts ? Amount(arc.Value) : null }.OfType<string>()];
                    double wide = says.Max(s => Measure(s, font, size, false));
                    double turn = side.Key ? Math.Min(end, Math.Max(edge.X, left + width - wide - 2)) : Math.Max(end, Math.Min(edge.X, left + wide + 2));
                    Line(edge.X, edge.Y, edge.X, y, 0.25);
                    Line(edge.X, y, turn, y, 0.25);
                    for (int s = 0; s < says.Length; s++)
                        Write(says[s], turn + (side.Key ? 1 : -1), y + size * (deep == 1 ? 0.33 : -0.23 + s * 1.11), font, size, side.Key ? TextAlignEnum.Left : TextAlignEnum.Right);
                }
            }
        }

        // Gives back its left edge.
        private double Legend(List<(string Name, string Share, Color Colour)> lines)
        {
            var area = chart.LegendArea ?? (0.76, 0.4, 0.99, 0.6);
            var font = chart.LegendFont;
            double size = Size(font, 8), right = left + area.Right * width;
            (double Pad, double Name, double Share, double All) Room(double s)
            {
                double pad = 0.0115 * width + 0.2 * s, name = lines.Max(l => Measure(l.Name, font, s, false)), share = lines.Max(l => Measure(l.Share, font, s, false));
                return (pad, name, share, pad + 1.54 * s + name + 0.85 * s + share + pad + 0.3 * s);
            }
            double High(double s) => s * (1.4 + 1.18 * (lines.Count - 2) + 1.37 + 0.46);
            while (size > 4 && (Room(size).All > 0.4 * width || High(size) > 0.95 * height)) size -= 0.1;
            var (pad, _, _, all) = Room(size);
            double high = High(size), x = right - all, y = Math.Max(top, top + (area.Top + area.Bottom) / 2 * height - high / 2);
            if (known.Look.Boxed && modern is null)
            {
                Line(x, y, right, y, 0.25);
                Line(right, y, right, y + high, 0.25);
                Line(x, y + high, right, y + high, 0.25);
                Line(x, y, x, y + high, 0.25);
            }
            for (int i = 0; i < lines.Count; i++)
            {
                double line = y + size * (1.4 + 1.18 * i + (i == lines.Count - 1 ? 0.19 : 0));
                if (!lines[i].Colour.IsEmpty) Box(x + pad, line - size * 0.8, size * 0.92, size * 0.92, lines[i].Colour);
                Write(lines[i].Name, x + pad + 1.54 * size, line, font, size, TextAlignEnum.Left);
                Write(lines[i].Share, right - pad - 0.3 * size, line, font, size, TextAlignEnum.Right);
            }
            return x;
        }

        // Names down the side, an empty frame and a legend, as Crystal prints it.
        private void Gantt()
        {
            var font = chart.CategoryLabelFont;
            double letters = Size(font, 7), big = letters * 1.088;
            while (letters > 3 && letters * 1.15 * rows.Count > height * 0.77) letters -= 0.1;
            var frame = chart.PlotFrame ?? (0.1, 0.134, 0.84, 0.907);
            string side = chart.CategoryFields.FirstOrDefault() ?? "", under = chart.Title.Split('/')[0].Trim();
            double t = top + frame.Top * height, b = top + frame.Bottom * height, widest = rows.Select(x => Measure(x.Label, font, letters, false)).DefaultIfEmpty(0).Max();
            double l = left + 0.0596 * width + Math.Min(widest, 0.35 * width), r = left + frame.Right * width;
            if (chart.ShowLegend) r = Math.Min(r, Names() - 0.036 * width);
            var (deep, up) = modern is null ? (0.0217 * width, 0.024 * height) : (0.0, 0.0);
            if (deep > 0)
            {
                Line(l + deep, t - up, r + deep, t - up, 0.5);
                Line(r + deep, t - up, r + deep, b - up, 0.5);
                Line(l + deep, b - up, r + deep, b - up, 0.5);
                Line(l + deep, t - up, l + deep, b - up, 0.5);
                foreach (var (x, y) in new[] { (l, t), (l, b), (r, b) }) Line(x, y, x + deep, y - up, 0.5);
            }
            Line(l, t, l, b, 0.5);
            Line(l, b, r, b, 0.5);
            double each = (b - t) / Math.Max(1, rows.Count);
            for (int i = 0; i < rows.Count; i++) Write(rows[i].Label, l - 0.0092 * width, t + (i + 0.5) * each + letters * 0.35, font, letters, TextAlignEnum.Right);
            Write(under, (l + r) / 2, b + big * 1.38, font, big, TextAlignEnum.Center, bold: true);
            Write(side, left + 0.034 * width, (t + b) / 2, font, big, TextAlignEnum.Center, bold: true, upwards: true);
        }

        // A legend of names only. Gives back its left edge.
        private double Names()
        {
            var area = chart.LegendArea ?? (0.76, 0.4, 0.99, 0.6);
            var font = chart.LegendFont;
            double size = Size(font, 7), pad = 0.0181 * width;
            while (size > 3 && size * (1.21 * rows.Count + 1.2) > height * 0.97) size -= 0.1;
            double Wide() => pad + 1.49 * size + rows.Select(x => Measure(x.Label, font, size, false)).DefaultIfEmpty(0).Max() + pad + 0.6 * size;
            while (size > 3 && Wide() > width * 0.4) size -= 0.1;
            double high = size * (1.21 * rows.Count + 1.2), right = left + area.Right * width, x = right - Wide(), y = Math.Clamp(top + (area.Top + area.Bottom) / 2 * height - high / 2, top, top + height - high);
            if (known.Look.Boxed && modern is null)
            {
                Line(x, y, right, y, 0.25);
                Line(right, y, right, y + high, 0.25);
                Line(x, y + high, right, y + high, 0.25);
                Line(x, y, x, y + high, 0.25);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                double line = y + size * (1.56 + 1.21 * i);
                Box(x + pad, line - size * 0.8, size * 0.88, size * 0.88, Palette(i));
                Write(rows[i].Label, x + pad + 1.49 * size, line, font, size, TextAlignEnum.Left);
            }
            return x;
        }

        private void Bars()
        {
            var plotted = known.Look.Plotted!;
            int series = plotted.Fields.Count, groups = Math.Max(1, rows.Count);
            bool single = series == 1, figures = chart.DataPoints is ChartDataPoints.Value or ChartDataPoints.LabelAndValue;
            var frame = chart.PlotFrame ?? (0.067, 0.044, 0.973, 0.8);
            double l = left + frame.Left * width, r = left + frame.Right * width, t = top + frame.Top * height, b = top + frame.Bottom * height;
            double most = Math.Max(0, rows.SelectMany(x => x.Values).DefaultIfEmpty(0).Max()), least = Math.Min(0, rows.SelectMany(x => x.Values).DefaultIfEmpty(0).Min());
            double step = Step((most - least) / 5), high = Math.Max(step, Math.Ceiling(most / step) * step), low = Math.Floor(least / step) * step;
            double Y(double v) => b - (v - low) / (high - low) * (b - t);

            // Crystal leaves the scale out where every bar has its figure on it.
            if (!figures)
            {
                double size = Size(chart.ValueLabelFont, 8);
                for (double v = low; v <= high + step / 2; v += step)
                {
                    if (chart.ValueAxisGridLines) Line(l, Y(v), r, Y(v), 0.25);
                    Write(v.ToString("#,0.####", CultureInfo.InvariantCulture).Replace(",", ""), l - 5, Y(v) + size * 0.35, chart.ValueLabelFont, size, TextAlignEnum.Right);
                }
            }
            if (modern is null)
            {
                Line(l, t, r, t, 0.25);
                Line(r, t, r, b, 0.25);
                Line(l, t, l, b, 0.5);
            }
            Line(l, Y(0), r, Y(0), 0.5);

            double each = (r - l) / groups, pitch = single ? each * 0.56 : each * 0.87 / series, bar = single ? pitch : pitch * 0.93;
            var under = chart.CategoryLabelFont;
            double letters = Size(under, 8);
            for (int g = 0; g < rows.Count; g++)
            {
                double middle = l + (g + 0.5) * each;
                for (int s = 0; s < series && s < rows[g].Values.Length; s++)
                {
                    double value = rows[g].Values[s], x = middle + (s - (series - 1) / 2.0) * pitch - bar / 2, y = Math.Min(Y(value), Y(0)), tall = Math.Abs(Y(value) - Y(0));
                    var colour = Palette(single ? g : s);
                    if (single && tall > 0 && modern is null) Raised(x, y, bar, tall, colour);
                    else Box(x, y, bar, tall, colour);
                    if (!figures) continue;
                    double size = Size(chart.ValueLabelFont, 8);
                    string text = value.ToString(chart.DataPointFormat ?? "#,##0.00", CultureInfo.InvariantCulture);
                    size *= Math.Min(1, Math.Max(0.5, (single ? each : pitch) / Math.Max(1, Measure(text, chart.ValueLabelFont, size, false))));
                    Write(text, x + bar / 2, value < 0 ? y + tall + size * 1.1 : y - size * 0.37, chart.ValueLabelFont, size, TextAlignEnum.Center);
                }
                var name = Wrapped(rows[g].Label, under, letters, each * 0.96, false);
                for (int i = 0; i < name.Count; i++) Write(name[i], middle, b + letters * (1.35 + i * 1.15), under, letters, TextAlignEnum.Center);
            }
            if (!chart.ShowLegend || single) return;

            var font = chart.LegendFont;
            string[] says = [.. plotted.Fields.Select(f => ChartText.Caption(plotted, f))];
            double legend = Size(font, 8), widest = says.Max(s => Measure(s, font, legend, false)) + legend * 0.23;
            if (chart.LegendPosition == ChartLegendPosition.Bottom)
            {
                if (widest * series > width) (legend, widest) = (legend * width / (widest * series), width / series);
                var area = chart.LegendArea ?? (0, 0.87, 1, 0.99);
                double centre = left + (area.Left + area.Right) / 2 * width, line = top + area.Top * height + legend * 1.41;
                for (int s = 0; s < series; s++)
                {
                    double x = centre + (s - (series - 1) / 2.0) * widest;
                    Write(says[s], x, line, font, legend, TextAlignEnum.Center);
                    Box(x - legend * 0.46, line + legend * 0.53, legend * 0.92, legend * 0.92, Palette(s));
                }
                return;
            }
            double from = left + (chart.LegendArea?.Left ?? 0.85) * width, first = top + ((chart.LegendArea?.Top ?? 0.4) + (chart.LegendArea?.Bottom ?? 0.6)) / 2 * height - series * legend * 0.59;
            for (int s = 0; s < series; s++)
            {
                double line = first + legend * (0.8 + s * 1.18);
                Box(from, line - legend * 0.8, legend * 0.92, legend * 0.92, Palette(s));
                Write(says[s], from + legend * 1.54, line, font, legend, TextAlignEnum.Left);
            }
        }

        private static double Step(double rough)
        {
            if (rough <= 0) return 1;
            double ten = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            return (rough / ten) switch { <= 1 => ten, <= 2 => 2 * ten, <= 5 => 5 * ten, _ => 10 * ten };
        }

        // A bar with a lit edge at the top and left and a shaded one at the right and bottom.
        private void Raised(double x, double y, double w, double h, Color colour)
        {
            float edge = (float)Math.Min(w * 0.069, h / 2), l = (float)x, t = (float)y, r = (float)(x + w), b = (float)(y + h);
            Box(x, y, w, h, Color.FromArgb((colour.R + 255) / 2, (colour.G + 255) / 2, (colour.B + 255) / 2));
            Fill([new(r, t), new(r, b), new(l, b), new(l + edge, b - edge), new(r - edge, b - edge), new(r - edge, t + edge)], Dark(colour, 0.59));
            Box(x + edge, y + edge, w - 2 * edge, h - 2 * edge, colour);
        }

        private Color Palette(int i) => modern is not null ? ColorTranslator.FromHtml(i == 0 ? modern.Accent : Calm[(i - 1) % Calm.Length]) : chart.Palette.Count > 0 ? ColorTranslator.FromHtml(chart.Palette[i % chart.Palette.Count]) : Color.Gray;
        private static Color Dark(Color c, double by) => Color.FromArgb((int)(c.R * by), (int)(c.G * by), (int)(c.B * by));
        private static double Size(ChartFont font, double otherwise) => font.SizePt is > 0 and var s ? (double)s : otherwise;
        private string Family(ChartFont font) => modern is not null ? Beautifier.Face(font.Name ?? "Arial") ?? "Arial" : string.IsNullOrEmpty(font.Name) ? "Arial" : font.Name;

        private double Measure(string text, ChartFont font, double size, bool bold)
        {
            using var face = Typefaces.Find(Family(font), bold);
            using var letters = new SKFont(face, 100);
            return letters.MeasureText(text) * size / 100;
        }

        private List<string> Wrapped(string text, ChartFont font, double size, double room, bool bold)
        {
            var lines = new List<string>();
            foreach (string word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                if (lines.Count > 0 && Measure($"{lines[^1]} {word}", font, size, bold) <= room) lines[^1] += " " + word;
                else lines.Add(word);
            return lines;
        }

        private void Fill(PointF[] points, Color colour) => Add(new PagePolygon { Points = points }, new StyleInfo { BackgroundColor = colour },
            points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y));

        private void Box(double x, double y, double w, double h, Color colour) => Add(new PageRectangle(), new StyleInfo { BackgroundColor = colour }, x, y, w, h);

        private void Line(double x, double y, double x2, double y2, double thick, Color? colour = null)
        {
            var ink = colour ?? Hair;
            var style = new StyleInfo { BColorTop = ink, BColorLeft = ink, BStyleTop = BorderStyleEnum.Solid, BStyleLeft = BorderStyleEnum.Solid, BWidthTop = (float)thick, BWidthLeft = (float)thick };
            var line = new PageLine { X2 = (float)x2, Y2 = (float)y2, SI = style, X = (float)x, Y = (float)y };
            page.AddObject(line);
        }

        // The point is where the letters stand: their start, middle or end.
        private void Write(string text, double x, double baseline, ChartFont font, double size, TextAlignEnum align, bool bold = false, bool italic = false, Color? colour = null, bool upwards = false)
        {
            const double Wide = 600;
            var style = new StyleInfo { FontSize = (float)size, FontWeight = bold ? FontWeightEnum.Bold : FontWeightEnum.Normal, FontStyle = italic ? FontStyleEnum.Italic : FontStyleEnum.Normal,
                TextAlign = align, VerticalAlign = VerticalAlignEnum.Top, Color = colour ?? Ink, FontFamily = Family(font) };
            if (upwards)
            {
                // Here the point is the middle of the text.
                double tall = Measure(text, font, size, bold) + 4;
                style.WritingMode = WritingModeEnum.tb_lr;
                Add(new PageText(text) { NoClip = true }, style, x - size * 0.575, baseline - tall / 2, size * 1.15, tall);
                return;
            }
            Add(new PageText(text) { NoClip = true }, style, align switch { TextAlignEnum.Right => x - Wide, TextAlignEnum.Center => x - Wide / 2, _ => x }, baseline - size * 0.905, Wide, size * 1.15);
        }

        private void Add(PageItem item, StyleInfo style, double x, double y, double w, double h)
        {
            (item.SI, item.X, item.Y, item.W, item.H) = (style, (float)x, (float)y, (float)w, (float)h);
            page.AddObject(item);
        }
    }
}
