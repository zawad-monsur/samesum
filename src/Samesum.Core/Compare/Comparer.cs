using System.Globalization;
using System.Text.RegularExpressions;

namespace Samesum.Core.Compare;

public enum DifferenceKind
{
    /// <summary>A figure has another value. The one that matters most.</summary>
    Number,
    /// <summary>The values agree at the coarser of the two precisions.</summary>
    Rounding,
    /// <summary>A line in the old report that the new one does not have.</summary>
    Missing,
    /// <summary>A line in the new report that the old one does not have.</summary>
    Extra,
    Text,
    /// <summary>The same line, printed elsewhere in the order.</summary>
    Moved,
}

public sealed record Mark(int Page, double Left, double Top, double Width, double Height);

public sealed record Difference(DifferenceKind Kind, string Old, string New, string Line, Mark? OldMark, Mark? NewMark)
{
    public decimal? By { get; init; }
}

public sealed record ColumnTotal(string Label, int OldCount, int NewCount, decimal OldTotal, decimal NewTotal)
{
    public decimal Gap => NewTotal - OldTotal;
}

public enum Verdict { Same, Review, Different, CannotTell }

public sealed record Comparison(Verdict Verdict, string Summary, IReadOnlyList<Difference> Differences, IReadOnlyList<ColumnTotal> Totals,
    IReadOnlyList<string> Ignored, int NumbersOld, int NumbersNew, int NumbersMatched, int FormatOnly, int LinesOld, int LinesNew)
{
    /// <summary>How many pages each file has, 0 for a sheet.</summary>
    public int PagesOld { get; init; }
    public int PagesNew { get; init; }
    public bool OtherPageCount => PagesOld > 0 && PagesNew > 0 && PagesOld != PagesNew;
}

public sealed record CompareOptions
{
    /// <summary>The time of printing changes with every run, so it can be left out. Other times are compared.</summary>
    public bool IgnoreClock { get; init; }
}

/// <summary>
/// Compares two outputs by what they say rather than how they look. Lines are matched first, so a
/// figure is always compared with the one for the same customer or item, never with an equal figure
/// that happens to stand elsewhere.
/// </summary>
public static partial class Comparer
{
    public static Comparison Compare(Document old, Document now, CompareOptions? options = null)
    {
        options ??= new CompareOptions();
        // Going cell by cell explains some layouts, but takes repeated headers apart, and breaking
        // paragraphs alike explains a letter but not a form. No way passes a figure that is not there,
        // so the one that leaves least open is the best reading.
        Comparison? best = null;
        // Pages that say almost the same, one for each record, can be taken for one another. With as many pages on both
        // sides each is first compared with its own.
        bool alike = old.Pages.Count > 1 && old.Pages.Count == now.Pages.Count;
        foreach (var (byPage, byPlace, rewrap) in from byPage in alike ? new[] { true, false } : [false] from rewrap in new[] { false, true } from byPlace in new[] { false, true } select (byPage, byPlace, rewrap))
        {
            // A sheet has rows, not paragraphs.
            if (rewrap && (old.Pages.Count == 0 || now.Pages.Count == 0)) continue;
            var reading = Compare(old, now, options, byPage, byPlace, rewrap);
            if (reading.Verdict == Verdict.Same) return reading;
            if (best is null || (reading.Verdict, reading.Differences.Count).CompareTo((best.Verdict, best.Differences.Count)) < 0) best = reading;
        }
        return best!;
    }

    // A tick box is a sign a few points high, and that says little about how far off its line it may stand.
    private const double SmallMark = 5;

    private static Comparison Compare(Document old, Document now, CompareOptions options, bool byPage, bool byPlace, bool rewrap)
    {
        var ignored = new List<string>();
        var a = Prepare(old, options, ignored);
        var b = Prepare(now, options, ignored);
        if (rewrap)
        {
            (a, b) = Rewrap.Words(a, b);
            b = Rewrap.Paragraphs(a, b);
        }

        bool paged = old.Pages.Count > 0 && now.Pages.Count > 0;
        var pairs = byPage ? Enumerable.Range(1, old.Pages.Count).SelectMany(p => Align(a.Where(l => l.Page == p).ToList(), b.Where(l => l.Page == p).ToList())).ToList() : Align(a, b);
        for (int i = 0; i < pairs.Count; i++)
        {
            if (pairs[i] is not ({ } x, { } y) || x.Key == y.Key) continue;
            Line left = Rewrap.Apart(x, y), right = Rewrap.Apart(y, x);
            if (!ReferenceEquals(left, x)) a[a.FindIndex(l => ReferenceEquals(l, x))] = left;
            if (!ReferenceEquals(right, y)) b[b.FindIndex(l => ReferenceEquals(l, y))] = right;
            pairs[i] = (left, right);
        }
        var differences = new List<Difference>();
        int matched = 0, formatOnly = 0;
        var leftOld = new List<Line>();
        var leftNew = new List<Line>();
        foreach (var (x, y) in pairs)
        {
            if (x is null) leftNew.Add(y!);
            else if (y is null) leftOld.Add(x);
        }
        // Totals and counts are taken from every line, whatever is settled by position below.
        List<Line> allOld = [.. a], allNew = [.. b];
        int excusedOld = 0, excusedNew = 0;
        var regrouped = new List<(Line Old, Line New)>();
        var unequal = new List<(Token? Old, Token? New, Line X, Line Y)>();
        foreach (var (x, y) in pairs)
            if (x is not null && y is not null) CompareLine(x, y);
        if (byPlace)
        {
            // Whole rows first, or a word that wrapped under one is taken for the same word under its neighbour.
            Regroup(leftOld, leftNew);
            SettleByPlace();
        }
        foreach (var (s, t, x, y) in unequal) Report(s, t, x, y);

        // A whole line that turns up elsewhere has moved.
        var elsewhere = leftNew.GroupBy(l => l.Key).ToDictionary(g => g.Key, g => new Queue<Line>(g));
        foreach (var line in leftOld.ToList())
        {
            if (!elsewhere.TryGetValue(line.Key, out var q) || q.Count == 0) continue;
            var other = q.Dequeue();
            leftOld.Remove(line);
            leftNew.Remove(other);
            matched += Numbers(line);
            // A page header lands between other rows when pages break elsewhere.
            if ((line.Repeats || other.Repeats) && !(line.HasFigures && line.Page == other.Page)) ignored.Add("Page header at another page break: " + line.Text);
            else differences.Add(new Difference(DifferenceKind.Moved, line.Text, other.Text, line.Text, MarkOf(line), MarkOf(other)));
        }

        // A row on another page whose long word broke at another letter. Every other word has to be there, and every figure.
        foreach (var line in leftOld.ToList())
        {
            if (!line.HasFigures || leftNew.FirstOrDefault(l => CutShort(line, l)) is not { } other) continue;
            leftOld.Remove(line);
            leftNew.Remove(other);
            matched += Numbers(line);
            foreach (var (s, t) in line.Tokens.Zip(other.Tokens)) if (s.Key != t.Key) Report(s, t, line, other);
        }

        Regroup(leftOld, leftNew);

        // A header printed once more on a side with more pages is not a difference. It is excused
        // once for each page the other side does not have and no more, so a row of data that only
        // looks like a header cannot go missing unseen.
        int morePages = old.Pages.Count - now.Pages.Count;
        excusedOld = Excuse(leftOld, a, allOld, allNew, Math.Max(0, morePages));
        excusedNew = Excuse(leftNew, b, allNew, allOld, Math.Max(0, -morePages));

        // Headings repeat with every page, and the two reports can break pages in different places.
        var oldKeys = allOld.Select(l => l.Key).ToHashSet();
        var newKeys = allNew.Select(l => l.Key).ToHashSet();
        foreach (var l in leftOld)
            if (!l.HasFigures && newKeys.Contains(l.Key)) ignored.Add("Repeated heading: " + l.Text);
            else differences.Add(new Difference(DifferenceKind.Missing, l.Text, "", l.Text, MarkOf(l), null));
        foreach (var l in leftNew)
            if (!l.HasFigures && oldKeys.Contains(l.Key)) ignored.Add("Repeated heading: " + l.Text);
            else differences.Add(new Difference(DifferenceKind.Extra, "", l.Text, l.Text, null, MarkOf(l)));

        differences.Sort((p, q) => p.Kind != q.Kind ? p.Kind.CompareTo(q.Kind) : Place(p).CompareTo(Place(q)));
        int numbersOld = allOld.Sum(Numbers) - excusedOld, numbersNew = allNew.Sum(Numbers) - excusedNew;
        var totals = ColumnTotals.Of(allOld, allNew);
        var (verdict, summary) = Judge(differences, totals, numbersOld, numbersNew, matched, Dates(allOld), Dates(allNew));
        if (paged && old.Pages.Count != now.Pages.Count) summary += $" The new file has {Count(now.Pages.Count, "page")}, the old one {old.Pages.Count}.";
        return new Comparison(verdict, summary, differences, totals, ignored.Distinct().ToList(), numbersOld, numbersNew, matched, formatOnly, allOld.Count, allNew.Count) { PagesOld = old.Pages.Count, PagesNew = now.Pages.Count };

        // Cells of one record that stand at slightly different heights fall into lines differently
        // when the font changes, so lines get paired that do not belong together. What is left over
        // is settled cell by cell: the same figure at the same place on the same page is the same.
        void SettleByPlace()
        {
            var olds = unequal.Where(u => u.Old is not null).Select(u => (Token: u.Old!, Line: u.X)).Concat(leftOld.SelectMany(l => l.Tokens.Select(t => (Token: t, Line: l)))).ToList();
            // Rows can be taller in one report, so a place is measured from the nearest line that matches.
            var fixes = pairs.Where(p => p.Item1 is not null && p.Item2 is not null && p.Item1.Key == p.Item2.Key).Select(p => (Old: p.Item1!, New: p.Item2!)).ToLookup(p => p.Old.Page);
            var news = unequal.Where(u => u.New is not null).Select(u => (Token: u.New!, Line: u.Y)).Concat(leftNew.SelectMany(l => l.Tokens.Select(t => (Token: t, Line: l))))
                .GroupBy(n => (n.Line.Page, n.Token.Key)).ToDictionary(g => g.Key, g => g.ToList());
            // A sheet has no places on a page, only rows.
            if (old.Pages.Count == 0 || now.Pages.Count == 0) return;
            var settled = new HashSet<Token>(ReferenceEqualityComparer.Instance);
            foreach (var (token, line) in olds)
            {
                var (page, baseline) = Expected(line);
                if (!news.TryGetValue((page, token.Key), out var same)) continue;
                int at = -1;
                double nearest = double.MaxValue;
                for (int i = 0; i < same.Count; i++)
                {
                    var (other, beside) = same[i];
                    double down = Math.Abs(baseline - beside.Baseline);
                    bool overlaps = token.Left < other.Right && other.Left < token.Right;
                    if (overlaps && down < Math.Max(token.IsFigure ? 0 : SmallMark, Math.Min(line.Height, beside.Height) * 0.6) && down < nearest) (at, nearest) = (i, down);
                }
                if (at < 0) continue;
                settled.Add(token);
                settled.Add(same[at].Token);
                same.RemoveAt(at);
                if (token.Kind == TokenKind.Number) matched++;
            }
            // Text wrapped at another word: it follows the same word as before, only on another line.
            // A figure may slide along its line, still right after its label, but not change lines.
            var words = news.Values.SelectMany(n => n).Where(n => !settled.Contains(n.Token)).ToList();
            foreach (var (token, line) in olds.Where(o => !settled.Contains(o.Token)).ToList())
            {
                if (Before(token, line, allOld) is not { } before || token.IsFigure && before.IsFigure) continue;
                double reach = line.Height * 2.5, near = line.Height * (token.IsFigure ? 0.9 : 2.5);
                var (page, baseline) = Expected(line);
                int at = words.FindIndex(n => n.Token.Key == token.Key && n.Line.Page == page && Math.Abs(n.Line.Baseline - baseline) is var off && off < reach && Before(n.Token, n.Line, allNew)?.Key == before.Key
                    && (off < near || OnlyOne(token, line, before, allOld, line.Page) && OnlyOne(n.Token, n.Line, Before(n.Token, n.Line, allNew)!, allNew, page) && After(token, line, allOld)?.Key == After(n.Token, n.Line, allNew)?.Key));
                if (at < 0) continue;
                settled.Add(token);
                settled.Add(words[at].Token);
                words.RemoveAt(at);
                if (token.Kind == TokenKind.Number) matched++;
            }
            if (settled.Count == 0) return;
            unequal = unequal.Select(u => (Old: Open(u.Old), New: Open(u.New), u.X, u.Y)).Where(u => u.Old is not null || u.New is not null).ToList();
            Keep(leftOld, a);
            Keep(leftNew, b);

            (int Page, double Baseline) Expected(Line line) => fixes[line.Page].Any() && fixes[line.Page].MinBy(p => Math.Abs(p.Old.Baseline - line.Baseline)) is var near
                ? (near.New.Page, line.Baseline + near.New.Baseline - near.Old.Baseline)
                : (line.Page, line.Baseline);
            // A figure inside running text, such as “hearing 120 kg box”, may go to the next line with the words around it.
            // Those have to be words, and to stand around no figure on the page that says anything else: “Fee 100 Tk” above “Fee 200 Tk” could be swapped.
            static bool OnlyOne(Token t, Line line, Token before, List<Line> all, int page)
            {
                if (before.IsFigure || before.Raw.Length < 2 || After(t, line, all) is not { IsFigure: false, Raw.Length: > 1 } after) return false;
                // And the line has to be full where it breaks. “Foods Ltd” with room for the figure under it is a record of its own.
                if (Holds(before) is not { } above || Holds(after) is not { } below) return false;
                double edge = Math.Max(End(line, t), Math.Max(End(above, before), End(below, after)));
                if (!ReferenceEquals(above, line) && Fits(before, t, edge, line.Height * 0.4) || !ReferenceEquals(below, line) && Fits(t, after, edge, line.Height * 0.4)) return false;
                return all.Where(l => l.Page == page).SelectMany(l => l.Tokens.Select(o => (Token: o, Line: l)))
                    .Count(o => o.Token.IsFigure && After(o.Token, o.Line, all)?.Key == after.Key && Before(o.Token, o.Line, all)?.Key == before.Key && o.Token.Key != t.Key) == 0;

                Line? Holds(Token word) => line.Tokens.Any(x => ReferenceEquals(x, word)) ? line : all.FirstOrDefault(l => l.Tokens.Any(x => ReferenceEquals(x, word)));
            }
            static bool Fits(Token last, Token next, double edge, double space) => last.Right + space + (next.Right - next.Left) * 1.05 < edge;
            static double End(Line line, Token from)
            {
                double right = from.Right;
                foreach (var next in line.Tokens.SkipWhile(x => !ReferenceEquals(x, from)).Skip(1)) { if (next.Left - right > line.Height * 0.8) break; right = next.Right; }
                return right;
            }
            // The word after a word: beside it, or the first of the text just below.
            static Token? After(Token t, Line line, List<Line> all)
            {
                double gap = line.Height * 0.8;
                int i = line.Tokens.ToList().FindIndex(x => ReferenceEquals(x, t));
                if (i + 1 < line.Tokens.Count && line.Tokens[i + 1].Left - t.Right < gap) return line.Tokens[i + 1];
                double left = t.Left;
                for (int k = i - 1; k >= 0 && left - line.Tokens[k].Right < gap; k--) left = line.Tokens[k].Left;
                foreach (var below in all.Skip(all.FindIndex(l => ReferenceEquals(l, line)) + 1).Take(4).TakeWhile(l => l.Page == line.Page))
                {
                    double drop = below.Baseline - line.Baseline;
                    if (drop > line.Height * 2.2) return null;
                    if (drop >= line.Height * 0.5 && below.Tokens.FirstOrDefault(x => Math.Abs(x.Left - left) < 2) is { } first) return first;
                }
                return null;
            }
            // The word a word follows: beside it, or at the end of the text just above.
            static Token? Before(Token t, Line line, List<Line> all)
            {
                double gap = line.Height * 0.8;
                int i = line.Tokens.ToList().FindIndex(x => ReferenceEquals(x, t));
                if (i > 0 && t.Left - line.Tokens[i - 1].Right < gap) return line.Tokens[i - 1];
                double right = t.Right;
                foreach (var next in line.Tokens.Skip(i + 1)) { if (next.Left - right > gap) break; right = next.Right; }
                for (int k = all.FindIndex(l => ReferenceEquals(l, line)) - 1, back = 0; k >= 0 && back < 4 && all[k].Page == line.Page; k--, back++)
                {
                    var above = all[k];
                    double rise = line.Baseline - above.Baseline;
                    if (rise > line.Height * 2.2) return null;
                    int last = above.Tokens.ToList().FindLastIndex(x => x.Left < right && x.Right > t.Left);
                    if (last < 0 || rise < line.Height * 0.5) continue;
                    while (last + 1 < above.Tokens.Count && above.Tokens[last + 1].Left - above.Tokens[last].Right < gap) last++;
                    return above.Tokens[last];
                }
                return null;
            }
            Token? Open(Token? t) => t is null || settled.Contains(t) ? null : t;
            void Keep(List<Line> left, List<Line> own)
            {
                foreach (var line in left.ToList())
                {
                    var rest = line.Tokens.Where(t => !settled.Contains(t)).ToList();
                    if (rest.Count == line.Tokens.Count) continue;
                    int i = left.IndexOf(line), at = own.IndexOf(line);
                    if (rest.Count == 0) { left.RemoveAt(i); own.RemoveAt(at); continue; }
                    left[i] = own[at] = line.With(rest);
                }
            }
        }

        int Excuse(List<Line> left, List<Line> own, List<Line> all, List<Line> others, int times)
        {
            int excused = 0;
            // Part of a line will do: two columns of a page header can read as one line there and two here.
            var known = others.Select(l => $" {l.Key} ").Distinct().ToList();
            foreach (var line in left.Where(l => l.Repeats && known.Any(k => k.Contains($" {l.Key} "))).GroupBy(l => l.Key).SelectMany(g => g.Take(times)).ToList())
            {
                left.Remove(line);
                // Part of it may have been settled already, and then the whole line stays in the totals.
                if (all.RemoveAll(l => ReferenceEquals(l, line)) == 0) excused += Numbers(line);
                own.RemoveAll(l => ReferenceEquals(l, line));
                ignored.Add("Repeated on each page: " + line.Text);
            }
            return excused;
        }

        void CompareLine(Line x, Line y)
        {
            var tokens = Lcs(x.Tokens, y.Tokens).ToList();
            // Two columns at almost the same height read as one line in one report and as two in
            // the other. The part that split off has to be the very next line or two, word for word.
            Rejoin(tokens.Where(p => p.Item2 is null).Select(p => p.Item1!).ToList(), tokens.All(p => p.Item1 is not null), leftNew, b, y);
            Rejoin(tokens.Where(p => p.Item1 is null).Select(p => p.Item2!).ToList(), tokens.All(p => p.Item2 is not null), leftOld, a, x);

            void Rejoin(List<Token> cut, bool onlyCut, List<Line> spare, List<Line> all, Line beside)
            {
                if (cut.Count == 0 || !onlyCut) return;
                int at = all.IndexOf(beside);
                string key = string.Join(' ', cut.Select(t => t.Key));
                var part = spare.Where(l => l.Key == key && l.Page == beside.Page && Math.Abs(all.IndexOf(l) - at) <= 2).MinBy(l => Math.Abs(l.Baseline - beside.Baseline));
                if (part is null || paged && !Together([beside, part]) || paged && !InPlace(cut, part.Tokens)) return;
                spare.Remove(part);
                matched += Numbers(part);
                tokens.RemoveAll(p => p.Item1 is null || p.Item2 is null);
            }

            foreach (var (s, t) in tokens)
            {
                if (s is null || t is null || s.Key != t.Key) unequal.Add((s, t, x, y));
                else if (s.Kind == TokenKind.Number) { matched++; if (s.Raw != t.Raw) formatOnly++; }
            }
        }

        void Report(Token? s, Token? t, Line x, Line y)
        {
            bool numbers = s?.Kind == TokenKind.Number && t?.Kind == TokenKind.Number;
            if (numbers && s!.Value == t!.Value && (s.Symbol.Length == 0 || t.Symbol.Length == 0)) { matched++; formatOnly++; return; }
            var kind = numbers && s!.Symbol == t!.Symbol && Rounds(s, t) ? DifferenceKind.Rounding
                : s?.IsFigure == true || t?.IsFigure == true || s is not null && t is not null && (Rewrap.LosesFigure(s.Raw, t.Raw) || HalfOfDay(s.Raw) && HalfOfDay(t.Raw)) ? DifferenceKind.Number
                : DifferenceKind.Text;
            differences.Add(new Difference(kind, s?.Raw ?? "", t?.Raw ?? "", x.Text, s is null ? MarkOf(x) : MarkOf(x, s), t is null ? MarkOf(y) : MarkOf(y, t))
            {
                By = numbers ? t!.Value - s!.Value : null,
            });
        }

        // It has to stand between the same records as before, or it has moved like any other line.
        bool Elsewhere(Line x, Line y)
        {
            double near = Math.Max(x.Height, y.Height) * 0.9;
            return pairs.Where(p => p.Item1 is { HasFigures: true, Repeats: false } && p.Item2 is not null && p.Item1.Key == p.Item2.Key).Select(p => (Old: p.Item1!, New: p.Item2!)).Concat(regrouped).Any(p =>
            {
                double before = Down(p.Old) - Down(x), after = Down(p.New) - Down(y);
                return before * after < 0 && Math.Abs(before) > near && Math.Abs(after) > near;
            });
            static double Down(Line l) => l.Page * 100_000.0 + l.Baseline;
        }
        static List<Token> Figures(List<Line> lines) => [.. lines.SelectMany(l => l.Tokens).Where(t => t.IsFigure)];

        // The same words set over a different number of lines: a label now beside its value, say.
        // Only neighbouring leftovers are joined, so a figure cannot be excused by one far away.
        void Regroup(List<Line> olds, List<Line> news)
        {
            // The same words add up to the same sum in any order, so most pairs need no closer look.
            var sums = new Dictionary<Line, long>(ReferenceEqualityComparer.Instance);
            foreach (var line in olds.Concat(news)) sums[line] = line.Tokens.Sum(t => (long)t.Key.GetHashCode());
            long Sum(List<Line> lines, int from, int count) { long sum = 0; for (int k = from; k < from + count; k++) sum += sums[lines[k]]; return sum; }

            for (int i = 0; i < olds.Count; i++)
            {
                bool done = false;
                for (int take = 1; take <= 3 && i + take <= olds.Count && !done; take++)
                {
                    long wanted = Sum(olds, i, take);
                    for (int j = 0; j < news.Count && !done; j++)
                        for (int with = 1; with <= 3 && j + with <= news.Count && !done; with++)
                        {
                            if (take == 1 && with == 1 || Sum(news, j, with) != wanted) continue;
                            var p = olds.GetRange(i, take);
                            var q = news.GetRange(j, with);
                            if (!Adjacent(p, a) && !AroundCells(p, a) || !Adjacent(q, b) && !AroundCells(q, b) || !SameWords(p, q) && !(paged && SameCells(p, a, q, b)) || paged && !((Together(p) || Wraps(p, a)) && (Together(q) || Wraps(q, b)))) continue;
                            matched += p.Sum(Numbers);
                            var (first, second) = (p.Find(l => l.HasFigures), q.Find(l => l.HasFigures));
                            if (paged && first is not null && second is not null)
                            {
                                if (Elsewhere(first, second) || !InPlace(Figures(p), Figures(q)))
                                    differences.Add(new Difference(DifferenceKind.Moved, string.Join(' ', p.Select(l => l.Text)), string.Join(' ', q.Select(l => l.Text)), string.Join(' ', p.Select(l => l.Text)), MarkOf(first), MarkOf(second)));
                                else regrouped.Add((first, second));
                            }
                            olds.RemoveRange(i, take);
                            news.RemoveRange(j, with);
                            i--;
                            done = true;
                        }
                }
            }
        }
    }

    // Cells of one record can fall a hair apart in another font. A figure a whole row away is another record's.
    private static bool Together(List<Line> lines) => !lines.Any(l => l.HasFigures)
        || lines.Zip(lines.Skip(1)).All(p => p.First.Page == p.Second.Page && Math.Abs(p.First.Baseline - p.Second.Baseline) <= Math.Max(p.First.Height, p.Second.Height));

    // Words that wrapped under their row carry no figure with them. They have to stand nearer to it than to the row below.
    private static bool Wraps(List<Line> lines, List<Line> all)
    {
        if (lines.Skip(1).Any(l => l.HasFigures) || lines.Any(l => l.Page != lines[0].Page)) return false;
        if (lines.Count == 1) return true;
        double most = lines.Zip(lines.Skip(1)).Max(p => p.Second.Baseline - p.First.Baseline);
        if (most > lines.Max(l => l.Height) * 2.2) return false;
        int next = all.FindIndex(l => ReferenceEquals(l, lines[^1])) + 1;
        return next >= all.Count || all[next].Page != lines[0].Page || all[next].Baseline - lines[^1].Baseline > most * 1.2;
    }

    // Cells of the row that stand a hair lower are read as a line between it and its wrapped words.
    private static bool AroundCells(List<Line> lines, List<Line> all)
    {
        var at = lines.Select(l => all.FindIndex(o => ReferenceEquals(o, l))).ToList();
        return at[0] >= 0 && at.Zip(at.Skip(1)).All(p => p.First < p.Second) && at[^1] - at[0] <= lines.Count + 1 && Wraps(lines, all);
    }

    /// <summary>A row whose cells break at other words on each side. Each cell put together again has to read the same, in the same order.</summary>
    private static bool SameCells(List<Line> p, List<Line> a, List<Line> q, List<Line> b)
    {
        return Wraps(p, a) && Wraps(q, b) && Whole(p) is { } x && Whole(q) is { } y && x.SequenceEqual(y);

        static List<string>? Whole(List<Line> lines)
        {
            var cells = new List<(double Left, double Right, List<string> Words)>();
            foreach (var t in lines[0].Tokens)
                if (cells.Count > 0 && t.Left - cells[^1].Right < lines[0].Height * 0.8) { cells[^1].Words.Add(t.Key); cells[^1] = cells[^1] with { Right = t.Right }; }
                else cells.Add((t.Left, t.Right, [t.Key]));
            foreach (var line in lines.Skip(1))
            {
                int cell = -1;
                for (int i = 0; i < line.Tokens.Count; i++)
                {
                    var t = line.Tokens[i];
                    if (i == 0 || t.Left - line.Tokens[i - 1].Right >= line.Height * 0.8) cell = cells.FindIndex(c => t.Left < c.Right && c.Left < t.Right);
                    if (cell < 0) return null;
                    cells[cell].Words.Add(t.Key);
                }
            }
            return [.. cells.SelectMany(c => c.Words)];
        }
    }

    // And one that stands in another column is another figure, though it may have the same value.
    private static bool InPlace(IReadOnlyList<Token> x, IReadOnlyList<Token> y) => x.Zip(y).All(p => p.First.Left < p.Second.Right && p.Second.Left < p.First.Right);

    private static bool CutShort(Line x, Line y) => x.Tokens.Count == y.Tokens.Count && x.Tokens.Zip(y.Tokens).All(p => p.First.Key == p.Second.Key
        || !p.First.Raw.Any(char.IsDigit) && !p.Second.Raw.Any(char.IsDigit) && Math.Min(p.First.Raw.Length, p.Second.Raw.Length) >= 3
            && (p.First.Raw.StartsWith(p.Second.Raw, StringComparison.Ordinal) || p.Second.Raw.StartsWith(p.First.Raw, StringComparison.Ordinal)));

    private static bool Adjacent(List<Line> lines, List<Line> all)
    {
        int at = all.IndexOf(lines[0]);
        if (at < 0) return false;
        return lines.Select((l, i) => at + i < all.Count && ReferenceEquals(all[at + i], l)).All(x => x);
    }

    // Words may change places when a label moves beside its value. Figures may not: “2 .. 17, 3 .. 5” with
    // its figures the other way round has the same words too. And as many lines as before were not regrouped.
    private static bool SameWords(List<Line> p, List<Line> q) =>
        Keys(p, all: p.Count == q.Count).SequenceEqual(Keys(q, all: p.Count == q.Count)) && p.SelectMany(l => l.Tokens).Select(t => t.Key).Order(StringComparer.Ordinal)
            .SequenceEqual(q.SelectMany(l => l.Tokens).Select(t => t.Key).Order(StringComparer.Ordinal));

    private static IEnumerable<string> Keys(List<Line> lines, bool all) =>
        lines.SelectMany(l => l.Tokens).Where(t => all || t.IsFigure).Select(t => t.Key);

    /// <summary>Words of the old report that are nowhere in the new one, as opposed to standing elsewhere.</summary>
    public static IReadOnlyList<string> LostWords(IReadOnlyList<Difference> differences)
    {
        var now = differences.SelectMany(d => d.New.Split(' ')).GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count());
        return differences.SelectMany(d => d.Old.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(w => { if (now.GetValueOrDefault(w) == 0) return true; now[w]--; return false; }).ToList();
    }

    private static int Dates(List<Line> lines) => lines.Sum(l => l.Tokens.Count(t => t.Kind != TokenKind.Number && t.IsFigure));

    private static (Verdict, string) Judge(List<Difference> d, IReadOnlyList<ColumnTotal> totals, int old, int now, int matched, int datesOld, int datesNew)
    {
        if (old + datesOld == 0 && now + datesNew == 0)
            return (Verdict.CannotTell, $"Neither file has a figure in it, so there is nothing to prove. {(d.Count == 0 ? "All wording matches." : Count(d.Count, "wording or order difference") + " to look at.")}");
        if (old + datesOld == 0 || now + datesNew == 0)
            return (Verdict.Different, $"The {(now + datesNew == 0 ? "new" : "old")} file has no figures at all, and the other has {old + datesOld + now + datesNew}.");
        int numbers = d.Count(x => x.Kind == DifferenceKind.Number);
        int lost = d.Count(x => x.Kind is DifferenceKind.Missing or DifferenceKind.Extra && HasDigit(x.Line));
        int rounding = d.Count(x => x.Kind == DifferenceKind.Rounding);
        if (numbers + lost > 0)
            return (Verdict.Different, $"{Count(numbers, "figure")} changed and {Count(lost, "line")} with figures {(lost == 1 ? "is" : "are")} missing or extra.");
        // Not reached by any known input: a guard, so that an unexplained count never reads as a pass.
        if (matched + rounding != old || matched + rounding != now)
            return (Verdict.CannotTell, $"Only {matched} of {old} old and {now} new figures could be matched. Check this report by hand.");
        string all = old == 0 ? $"{datesOld} dates and times" : $"{matched + rounding} figures";
        if (d.Count > 0)
            return (Verdict.Review, $"All {all} match{(rounding > 0 ? $", {rounding} of them only after rounding" : "")}{(d.Any(x => x.Kind == DifferenceKind.Moved && HasDigit(x.Line)) ? ", but some stand in another place" : "")}. {Count(d.Count - rounding, "wording or order difference")} to look at.{(LostWords(d).Count == 0 ? " No word is missing." : "")}");
        return (Verdict.Same, $"All {all} and all wording match.");

        static bool HasDigit(string s) => s.Any(char.IsDigit);
    }

    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    /// <summary>
    /// Takes out page numbers, and marks the lines that may be a header or footer repeated on each
    /// page. They are only marked: rows of data can be alike and stand at the same height too.
    /// </summary>
    private static List<Line> Prepare(Document doc, CompareOptions options, List<string> ignored)
    {
        var pages = new List<List<Line>>();
        foreach (var page in doc.Lines.GroupBy(l => l.Page))
        {
            var lines = page.ToList();
            var cleaned = new List<Line>();
            foreach (var original in lines)
            {
                var line = doc.Pages.Count > 0 ? WithoutPageNumber(original, lines, doc.Pages[original.Page - 1].Height, ignored) : WithoutWholePageNumber(original, ignored);
                if (options.IgnoreClock) line = WithoutClock(line, doc.PrintedAt, ignored);
                if (line.Tokens.Count > 0) cleaned.Add(line);
            }
            pages.Add(cleaned);
        }

        // A header runs unbroken from the top of the page and a footer from the bottom. A row
        // between other rows is data, however much it looks like one on the next page.
        var repeats = new HashSet<Line>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i + 1 < pages.Count; i++)
        {
            var (a, b) = (pages[i], pages[i + 1]);
            for (int k = 0; k < Math.Min(a.Count, b.Count) && Alike(a[k], b[k]); k++) repeats.UnionWith([a[k], b[k]]);
            for (int k = 1; k <= Math.Min(a.Count, b.Count) && Alike(a[^k], b[^k]); k++) repeats.UnionWith([a[^k], b[^k]]);
        }
        return pages.SelectMany(p => p).Select(l => repeats.Contains(l) ? l with { Repeats = true } : l).ToList();

        static bool Alike(Line x, Line y) => Math.Abs(x.Top - y.Top) < 1 && x.Key == y.Key;
    }

    private static bool OnlyPlainNumber(Line l) => l.Tokens.Count == 1 && l.Tokens[0].Kind == TokenKind.Number;

    /// <summary>A sheet has no pages, but an exported report can still bring its page numbers along.</summary>
    private static Line WithoutWholePageNumber(Line line, List<string> ignored)
    {
        if (!line.Text.Contains(" of ", StringComparison.OrdinalIgnoreCase) || PageNumber().Match(line.Text).Length != line.Text.Length) return line;
        ignored.Add("Page number: " + line.Text);
        return line.With([]);
    }

    private static Line WithoutPageNumber(Line line, List<Line> page, double height, List<string> ignored)
    {
        var m = PageNumber().Match(line.Text);
        // “2 of 5” without the word is a page number only at the top or foot of the page.
        if (!m.Success && (line.Top < height * 0.2 || line.Top > height * 0.85)) m = BarePageNumber().Match(line.Text);
        // “Page” and its number can stand a hair apart, and then they are read as two lines.
        bool Beside(Line other) => !ReferenceEquals(other, line) && Math.Abs(other.Baseline - line.Baseline) < 5;
        if (!m.Success && page.Any(l => Beside(l) && PageLabel().IsMatch(l.Text))) m = BarePageNumber().Match(line.Text);
        if (PageLabel().IsMatch(line.Text) && page.Any(l => Beside(l) && BarePageNumber().IsMatch(l.Text)))
        {
            ignored.Add("Page number: " + line.Text);
            return line.With([]);
        }
        if (m.Success)
        {
            int first = line.Text[..m.Index].Count(c => c == ' '), count = m.Value.Count(c => c == ' ') + 1;
            ignored.Add("Page number: " + m.Value);
            return line.With(line.Tokens.Where((_, i) => i < first || i >= first + count).ToList());
        }
        // A number alone at the foot that says which page this is.
        if (OnlyPlainNumber(line) && ReferenceEquals(line, page[^1]) && line.Tokens[0].Value == line.Page)
        {
            ignored.Add("Page number: " + line.Text);
            return line.With([]);
        }
        return line;
    }

    /// <summary>Takes out the time of printing and no other: the times in the rows of an attendance report are its figures.</summary>
    private static Line WithoutClock(Line line, DateTimeOffset? printed, List<string> ignored)
    {
        var rest = line.Tokens.ToList();
        for (int i = rest.Count - 1; i >= 0; i--)
        {
            if (!Clock().IsMatch(rest[i].Raw)) continue;
            string half = i + 1 < rest.Count && HalfOfDay(rest[i + 1].Raw) ? rest[i + 1].Raw : "";
            bool labelled = rest.Take(i).TakeLast(4).Any(t => PrintLabel().IsMatch(t.Raw));
            if (labelled || printed is { } at && Alone(rest, i, at) && TimeOnly.TryParse(rest[i].Raw + " " + half, CultureInfo.InvariantCulture, out var time) && (Near(time, at.DateTime) || Near(time, at.LocalDateTime)))
                rest.RemoveRange(i, half.Length > 0 ? 2 : 1);
        }
        if (rest.Count == line.Tokens.Count) return line;
        ignored.Add("Print time: " + string.Join(' ', line.Tokens.Except(rest).Select(t => t.Raw)));
        return line.With(rest);

        // Someone can clock out in the minute of printing. That time stands in a row, among other figures.
        static bool Alone(List<Token> line, int clock, DateTimeOffset at) =>
            line.Where((t, k) => k != clock && t.IsFigure).All(t => !Clock().IsMatch(t.Raw) && t.Kind == TokenKind.Text && t.Raw.Contains(at.Day.ToString(CultureInfo.InvariantCulture)))
            && line.Count(t => t.IsFigure) <= 2;

        // Printing takes a while, and a minute can pass before the file is saved.
        static bool Near(TimeOnly time, DateTime at) => Math.Abs((at.TimeOfDay - time.ToTimeSpan()).TotalMinutes) is <= 3 or >= 1437;
    }

    private static bool HalfOfDay(string word) => word.Trim('.').ToLowerInvariant() is "am" or "pm" or "a.m" or "p.m";

    private static bool Rounds(Token x, Token y)
    {
        int places = Math.Min(x.Decimals, y.Decimals);
        return x.Decimals != y.Decimals && Math.Round(Clean(x), places, MidpointRounding.AwayFromZero) == Math.Round(Clean(y), places, MidpointRounding.AwayFromZero);

        // 12.725 saved as 12.724999999999999 is a computer's way of storing it, and would round the other way.
        static decimal Clean(Token t) => t.Decimals > 9 ? Math.Round(t.Value, 9) : t.Value;
    }

    private static int Numbers(Line l) => l.Tokens.Count(t => t.Kind == TokenKind.Number);
    private static double Place(Difference d) => (d.OldMark ?? d.NewMark) is { } m ? m.Page * 100_000.0 + m.Top : 0;
    private static Mark MarkOf(Line l, Token? t = null) => new(l.Page, t?.Left ?? l.Tokens.Min(x => x.Left), l.Top,
        t is null ? l.Tokens.Max(x => x.Right) - l.Tokens.Min(x => x.Left) : t.Right - t.Left, l.Height);

    // ---- matching lines ----

    private static List<(Line? Old, Line? New)> Align(List<Line> a, List<Line> b)
    {
        var result = new List<(Line?, Line?)>();
        int i = 0, j = 0;
        foreach (var (x, y) in CommonRuns(a.Select(l => l.Key).ToArray(), b.Select(l => l.Key).ToArray()).Append((a.Count, b.Count)))
        {
            AlignGap(a.GetRange(i, x - i), b.GetRange(j, y - j), result);
            if (x < a.Count && y < b.Count) result.Add((a[x], b[y]));
            i = x + 1; j = y + 1;
        }
        return result;
    }

    /// <summary>Equal lines in order: those that occur once on each side anchor the match, as in a patience diff.</summary>
    private static List<(int, int)> CommonRuns(string[] a, string[] b)
    {
        var found = new List<(int, int)>();
        var work = new Stack<(int A0, int A1, int B0, int B1)>();
        work.Push((0, a.Length, 0, b.Length));
        while (work.Count > 0)
        {
            var (a0, a1, b0, b1) = work.Pop();
            while (a0 < a1 && b0 < b1 && a[a0] == b[b0]) found.Add((a0++, b0++));
            while (a0 < a1 && b0 < b1 && a[a1 - 1] == b[b1 - 1]) found.Add((--a1, --b1));
            if (a0 >= a1 || b0 >= b1) continue;

            var inA = Once(a, a0, a1);
            var inB = Once(b, b0, b1);
            var anchors = Rising(inA.Where(p => inB.ContainsKey(p.Key)).Select(p => (A: p.Value, B: inB[p.Key])).OrderBy(p => p.A).ToList());
            if (anchors.Count == 0) continue;
            int pa = a0, pb = b0;
            foreach (var (x, y) in anchors)
            {
                found.Add((x, y));
                work.Push((pa, x, pb, y));
                pa = x + 1; pb = y + 1;
            }
            work.Push((pa, a1, pb, b1));
        }
        found.Sort();
        return found;

        static Dictionary<string, int> Once(string[] s, int from, int to) =>
            Enumerable.Range(from, to - from).GroupBy(i => s[i]).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
    }

    private static List<(int A, int B)> Rising(List<(int A, int B)> pairs)
    {
        var tails = new List<int>();
        var back = new int[pairs.Count];
        for (int i = 0; i < pairs.Count; i++)
        {
            int lo = 0, hi = tails.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (pairs[tails[mid]].B < pairs[i].B) lo = mid + 1; else hi = mid; }
            back[i] = lo > 0 ? tails[lo - 1] : -1;
            if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
        }
        var result = new List<(int, int)>();
        for (int i = tails.Count > 0 ? tails[^1] : -1; i >= 0; i = back[i]) result.Add(pairs[i]);
        result.Reverse();
        return result;
    }

    /// <summary>Between equal lines, pairs the ones most alike without crossing any pair.</summary>
    private static void AlignGap(List<Line> a, List<Line> b, List<(Line?, Line?)> into)
    {
        // Beyond this the table would not fit in memory. The halves keep the order, and a line
        // split from its partner is still reported, as missing and extra.
        while ((long)a.Count * b.Count > 4_000_000)
        {
            int half = Math.Min(1000, Math.Min(a.Count, b.Count));
            AlignGap(a.GetRange(0, half), b.GetRange(0, half), into);
            a = a.GetRange(half, a.Count - half);
            b = b.GetRange(half, b.Count - half);
        }

        // Most pairs share no word at all, or differ too much in length, and need no closer look.
        var (inA, inB) = (a.Select(Outline).ToArray(), b.Select(Outline).ToArray());
        double Likeness(int i, int j) =>
            !(inA[i].Figures && inB[j].Figures) && ((inA[i].Words & inB[j].Words) == 0 || 4 * Math.Min(inA[i].Weight, inB[j].Weight) < inA[i].Weight + inB[j].Weight) ? 0 : Alike(a[i], b[j]);
        var score = new double[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
            {
                double alike = Likeness(i, j);
                score[i, j] = Math.Max(Math.Max(score[i + 1, j], score[i, j + 1]), alike >= 0.5 ? alike + score[i + 1, j + 1] : 0);
            }
        int x = 0, y = 0;
        while (x < a.Count && y < b.Count)
        {
            double alike = Likeness(x, y);
            if (alike >= 0.5 && score[x, y] == alike + score[x + 1, y + 1]) into.Add((a[x++], b[y++]));
            else if (score[x, y] == score[x + 1, y]) into.Add((a[x++], null));
            else into.Add((null, b[y++]));
        }
        while (x < a.Count) into.Add((a[x++], null));
        while (y < b.Count) into.Add((null, b[y++]));
    }

    private static (ulong Words, int Weight, bool Figures) Outline(Line line) =>
        (line.Tokens.Aggregate(0UL, (bits, t) => bits | 1UL << (t.Key.GetHashCode() & 63)), line.Tokens.Sum(t => t.Kind == TokenKind.Text ? 2 : 1), line.Tokens.All(t => t.Kind == TokenKind.Number));

    /// <summary>How alike two lines are, 0 to 1. Words count double: they say whose figures these are.</summary>
    private static double Alike(Line x, Line y)
    {
        double all = 0, shared = 0;
        var pool = new Dictionary<string, int>();
        foreach (var t in x.Tokens) { pool[t.Key] = pool.GetValueOrDefault(t.Key) + 1; all += Weight(t); }
        foreach (var t in y.Tokens)
        {
            all += Weight(t);
            if (pool.GetValueOrDefault(t.Key) > 0) { pool[t.Key]--; shared += 2 * Weight(t); }
        }
        double score = all == 0 ? 0 : shared / all;
        // Two lines of figures alone, of the same length, are the same line with new values.
        return score < 0.5 && x.Tokens.Count == y.Tokens.Count && x.Tokens.Zip(y.Tokens).All(p => p.First.Kind == TokenKind.Number && p.Second.Kind == TokenKind.Number) ? 0.5 : score;

        // A tick box or a dash says nothing about whose line it is.
        static double Weight(Token t) => t.Kind != TokenKind.Text ? 1 : t.Raw.Length == 1 && !char.IsLetterOrDigit(t.Raw[0]) ? 0.5 : 2;
    }

    /// <summary>Pairs a line's words in order; unequal ones between equal ones are paired by kind.</summary>
    private static IEnumerable<(Token?, Token?)> Lcs(IReadOnlyList<Token> a, IReadOnlyList<Token> b)
    {
        var len = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
                len[i, j] = a[i].Key == b[j].Key ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);

        var gapA = new List<Token>();
        var gapB = new List<Token>();
        int x = 0, y = 0;
        while (x < a.Count || y < b.Count)
        {
            if (x < a.Count && y < b.Count && a[x].Key == b[y].Key)
            {
                foreach (var p in Gap()) yield return p;
                yield return (a[x++], b[y++]);
            }
            else if (y >= b.Count || x < a.Count && len[x + 1, y] >= len[x, y + 1]) gapA.Add(a[x++]);
            else gapB.Add(b[y++]);
        }
        foreach (var p in Gap()) yield return p;

        List<(Token?, Token?)> Gap()
        {
            var pairs = new List<(Token?, Token?)>();
            foreach (var kind in new[] { TokenKind.Number, TokenKind.Text })
            {
                var p = gapA.Where(t => t.Kind == kind).ToList();
                var q = gapB.Where(t => t.Kind == kind).ToList();
                for (int i = 0; i < Math.Max(p.Count, q.Count); i++) pairs.Add((p.ElementAtOrDefault(i), q.ElementAtOrDefault(i)));
            }
            gapA.Clear();
            gapB.Clear();
            return pairs;
        }
    }

    [GeneratedRegex(@"(?<=^| )page[ .]*:? ?:? ?\d+(?: ?(?:of|/) ?\d+)?(?= |$)", RegexOptions.IgnoreCase)]
    private static partial Regex PageNumber();

    [GeneratedRegex(@"(?<=^| )(?:: )?\d+ (?:of|/) \d+(?= |$)", RegexOptions.IgnoreCase)]
    private static partial Regex BarePageNumber();

    [GeneratedRegex(@"^page[ .:]*$", RegexOptions.IgnoreCase)]
    private static partial Regex PageLabel();

    [GeneratedRegex(@"^\d{1,2}:\d{2}(:\d{2})?([AaPp][Mm])?$")]
    private static partial Regex Clock();

    [GeneratedRegex(@"^(re)?(print|printed|printing|generated|run)[:.]?$", RegexOptions.IgnoreCase)]
    private static partial Regex PrintLabel();
}

/// <summary>
/// Adds up each column of figures on both sides, independently of how lines were matched: a second
/// opinion on the result, and the check an accountant would do by hand. Subtotals are included.
/// </summary>
internal static class ColumnTotals
{
    private sealed class Column(double right)
    {
        public double Right = right;
        public string Label = "";
        public int Count;
        public decimal Total;
    }

    public static IReadOnlyList<ColumnTotal> Of(List<Line> old, List<Line> now)
    {
        var a = Columns(old);
        var b = Columns(now);
        var totals = new List<ColumnTotal>();
        // By label where both sides have it, in order; the rest by position when as many are left.
        foreach (var x in a.ToList())
        {
            var y = b.FirstOrDefault(c => c.Label == x.Label && c.Label.Length > 0);
            if (y is null) continue;
            totals.Add(Total(x.Label, x, y));
            a.Remove(x);
            b.Remove(y);
        }
        if (a.Count == b.Count)
            totals.AddRange(a.Zip(b).Select((p, i) => Total(p.First.Label.Length > 0 ? p.First.Label : p.Second.Label.Length > 0 ? p.Second.Label : $"Column {i + 1}", p.First, p.Second)));
        return totals;

        static ColumnTotal Total(string label, Column x, Column y) => new(label, x.Count, y.Count, x.Total, y.Total);
    }

    private static List<Column> Columns(List<Line> lines)
    {
        var columns = new List<Column>();
        Line? heading = null;
        foreach (var line in lines)
        {
            if (!line.HasNumbers) { if (line.Tokens.Count >= 2) heading = line; continue; }
            foreach (var t in line.Tokens.Where(t => t.Kind == TokenKind.Number))
            {
                // Columns of figures line up on the right.
                var column = columns.FirstOrDefault(c => Math.Abs(c.Right - t.Right) < 3);
                if (column is null) columns.Add(column = new Column(t.Right));
                column.Count++;
                column.Total += t.Value;
                if (column.Label.Length == 0 && heading is not null) column.Label = LabelOver(heading, t);
            }
        }
        return columns.Where(c => c.Count >= 3).OrderBy(c => c.Right).ToList();
    }

    private static string LabelOver(Line heading, Token t)
    {
        // Words a space apart are one heading: “Unit price” beside “Net amount” is two, not four.
        var phrases = new List<(string Text, double Left, double Right)>();
        foreach (var h in heading.Tokens)
        {
            if (phrases.Count > 0 && h.Left > phrases[^1].Left && h.Left - phrases[^1].Right < heading.Height * 0.6)
                phrases[^1] = ($"{phrases[^1].Text} {h.Raw}", phrases[^1].Left, h.Right);
            else phrases.Add((h.Raw, h.Left, h.Right));
        }
        // The last heading that starts before the figure ends. The nearest one will not do: a short
        // figure at the right of its column stands closer to the heading of the next.
        return (phrases.LastOrDefault(p => p.Left < t.Right) is { Text: not null } p ? p : phrases[0]).Text;
    }
}
