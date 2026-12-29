namespace Samesum.Core.Compare;

/// <summary>
/// Undoes two effects of another font that change no word: a paragraph that breaks its lines at
/// other words, and two neighbouring fields that come to touch and read as one word.
/// </summary>
/// <remarks>
/// Neither may ever excuse a figure that changed or moved to another record. A paragraph is only
/// followed when both sides have the same words in the same order, are set as running text, and break
/// where the next word had no room left. A word is only split between a figure and a letter.
/// </remarks>
internal static class Rewrap
{
    private const int LongestParagraph = 60;

    /// <summary>
    /// A long code without a space, cut where its column ends: “00012304” with “5” under it on one side and “000123045” on
    /// the other, or cut at another letter. Both sides get the whole word, but only when both have exactly the same one.
    /// </summary>
    public static (List<Line>, List<Line>) Words(List<Line> old, List<Line> now)
    {
        List<Cut> a = Cuts(old), b = Cuts(now);
        if (a.Count + b.Count == 0) return (old, now);
        return (Whole(old, a, b, now), Whole(now, b, a, old));

        static List<Line> Whole(List<Line> lines, List<Cut> own, List<Cut> others, List<Line> other)
        {
            var split = others.Select(c => (c.Word.Raw, c.Rest.Raw)).ToHashSet();
            var known = other.SelectMany(l => l.Tokens).Select(t => t.Raw).Concat(others.Select(c => c.Word.Raw + c.Rest.Raw)).ToHashSet();
            var grown = new Dictionary<Token, Token>(ReferenceEqualityComparer.Instance);
            var gone = new HashSet<Token>(ReferenceEqualityComparer.Instance);
            foreach (var (word, rest) in own)
                if (!split.Contains((word.Raw, rest.Raw)) && known.Contains(word.Raw + rest.Raw) && !gone.Contains(word) && !grown.ContainsKey(rest) && gone.Add(rest))
                    grown[word] = word with { Raw = word.Raw + rest.Raw };
            if (gone.Count == 0) return lines;
            return lines.Select(l => l.Tokens.Any(t => gone.Contains(t) || grown.ContainsKey(t)) ? l.With(l.Tokens.Where(t => !gone.Contains(t)).Select(t => grown.GetValueOrDefault(t, t)).ToList()) : l).Where(l => l.Tokens.Count > 0).ToList();
        }
    }

    private sealed record Cut(Token Word, Token Rest);

    private const int LongWord = 6;

    // A word with the piece right under its first letter. Never two amounts: 123456 above 7 is not 1234567.
    private static List<Cut> Cuts(List<Line> lines)
    {
        var cuts = new List<Cut>();
        for (int i = 0; i < lines.Count; i++)
            foreach (var word in lines[i].Tokens.Where(t => t.Kind == TokenKind.Text && t.Raw.Length >= LongWord && t.Raw.Any(char.IsDigit) && !NumberReader.IsDateOrTime(t.Raw)))
                for (int k = i + 1; k < lines.Count && k <= i + 4 && lines[k].Page == lines[i].Page && lines[k].Baseline - lines[i].Baseline <= lines[i].Height * 1.8; k++)
                    if (lines[k].Baseline - lines[i].Baseline > lines[i].Height * 0.5 && lines[k].Tokens.FirstOrDefault(t => Math.Abs(t.Left - word.Left) < 1) is { } rest
                        && NumberReader.Read(word.Raw + rest.Raw, 0, 0, '.').Kind == TokenKind.Text) { cuts.Add(new Cut(word, rest)); break; }
        return cuts;
    }

    /// <summary>The lines of <paramref name="now"/>, with its paragraphs broken where <paramref name="old"/> breaks them.</summary>
    public static List<Line> Paragraphs(List<Line> old, List<Line> now)
    {
        var pages = old.GroupBy(l => l.Page).ToDictionary(g => g.Key, g => g.ToList());
        return now.GroupBy(l => l.Page).SelectMany(g => pages.TryGetValue(g.Key, out var page) ? Page(page, g.ToList()) : g.ToList()).ToList();
    }

    private static List<Line> Page(List<Line> a, List<Line> b)
    {
        var result = new List<Line>();
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            if (a[i].Key == b[j].Key) { result.Add(b[j]); i++; j++; continue; }
            if (Same(a, i, b, j) is var (m, n) && IsProse(a.GetRange(i, m)) && IsProse(b.GetRange(j, n)))
            {
                result.AddRange(Broken(a.GetRange(i, m), b.GetRange(j, n)));
                (i, j) = (i + m, j + n);
                continue;
            }
            var (skipA, skipB) = Next(a, i, b, j);
            result.AddRange(b.GetRange(j, skipB));
            (i, j) = (i + skipA, j + skipB);
        }
        result.AddRange(b.Skip(j));
        return result;
    }

    /// <summary>How many lines on each side hold exactly the same words in the same order, from here on.</summary>
    private static (int, int)? Same(List<Line> a, int i, List<Line> b, int j)
    {
        int m = 1, n = 1, checkedUpTo = 0;
        List<Token> x = [.. a[i].Tokens], y = [.. b[j].Tokens];
        while (true)
        {
            int shared = Math.Min(x.Count, y.Count);
            for (; checkedUpTo < shared; checkedUpTo++) if (x[checkedUpTo].Key != y[checkedUpTo].Key) return null;
            if (x.Count == y.Count) return (m, n);
            if (m + n > LongestParagraph) return null;
            if (x.Count < y.Count) { if (i + m >= a.Count) return null; x.AddRange(a[i + m++].Tokens); }
            else { if (j + n >= b.Count) return null; y.AddRange(b[j + n++].Tokens); }
        }
    }

    /// <summary>The nearest place further on where the two sides agree again.</summary>
    private static (int, int) Next(List<Line> a, int i, List<Line> b, int j)
    {
        for (int far = 1; far < LongestParagraph; far++)
            for (int x = 0; x <= far; x++)
            {
                int y = far - x;
                if (i + x < a.Count && j + y < b.Count && (a[i + x].Key == b[j + y].Key || a[i + x].Tokens[0].Key == b[j + y].Tokens[0].Key && Same(a, i + x, b, j + y) is (> 1, _) or (_, > 1))) return (x, y);
            }
        return (a.Count - i, b.Count - j);
    }

    private static bool IsProse(List<Line> lines)
    {
        var words = lines.SelectMany(l => l.Tokens).ToList();
        if (words.Count(t => t.Kind == TokenKind.Text) < 3 * words.Count(t => t.Kind == TokenKind.Number)) return false;
        double edge = lines.Max(l => l.Tokens.Max(t => t.Right));
        for (int k = 0; k < lines.Count; k++)
        {
            var (line, tokens) = (lines[k], lines[k].Tokens);
            // An empty field leaves a wide gap between two words: “Allowance Tk.      in each month”.
            // A number or letter in front of the first line stands apart: “1.  a)  Your salary”.
            for (int t = k == 0 ? Math.Min(3, tokens.Count) : 1; t < tokens.Count; t++)
                if (tokens[t].Left - tokens[t - 1].Right > line.Height * (tokens[t].IsFigure || tokens[t - 1].IsFigure ? 1.5 : 6)) return false;
            if (k + 1 == lines.Count) continue;
            // Running text only turns to a new line when the next word does not fit on this one.
            var next = lines[k + 1].Tokens[0];
            if (tokens[^1].Right + line.Height * 0.2 + next.Right - next.Left < edge - line.Height * 0.5) return false;
        }
        return true;
    }

    private static IEnumerable<Line> Broken(List<Line> like, List<Line> lines)
    {
        var words = lines.SelectMany(l => l.Tokens.Select(t => (Token: t, Line: l))).ToList();
        int at = 0;
        foreach (var line in like)
        {
            var own = words.GetRange(at, line.Tokens.Count);
            at += own.Count;
            yield return own[0].Line.With(own.Select(w => w.Token).ToList());
        }
    }

    /// <summary>
    /// <paramref name="line"/> with every word split that the other line has as separate ones, such as
    /// “12EMP” for a serial number 12 and a code EMP. Never between two digits: “12” and “3” are not 123.
    /// </summary>
    public static Line Apart(Line line, Line other)
    {
        List<Token>? tokens = null;
        for (int i = 0; i < line.Tokens.Count; i++)
        {
            var word = line.Tokens[i];
            var parts = word.Kind == TokenKind.Text && !other.Tokens.Any(t => t.Key == word.Key) ? Parts(word, other.Tokens) : null;
            if (parts is null) { tokens?.Add(word); continue; }
            (tokens ??= [.. line.Tokens.Take(i)]).AddRange(parts);
        }
        return tokens is null ? line : line.With(tokens);
    }

    /// <summary>Whether one word is the other with a figure stuck to it: “10EMP” against “EMP” has lost the 10.</summary>
    public static bool LosesFigure(string a, string b)
    {
        var (longer, shorter) = a.Length > b.Length ? (a, b) : (b, a);
        if (longer.Length == shorter.Length || shorter.Length == 0) return false;
        return longer.EndsWith(shorter, StringComparison.Ordinal) && Joins('0', shorter[0]) && IsFigure(longer[..^shorter.Length])
            || longer.StartsWith(shorter, StringComparison.Ordinal) && Joins(shorter[^1], '0') && IsFigure(longer[shorter.Length..]);

        static bool IsFigure(string text) => NumberReader.Read(text, 0, 0, '.').Kind == TokenKind.Number;
    }

    private static List<Token>? Parts(Token word, IReadOnlyList<Token> others)
    {
        for (int from = 0; from < others.Count; from++)
        {
            int length = 0, to = from;
            while (to < others.Count && length < word.Raw.Length && string.CompareOrdinal(word.Raw, length, others[to].Raw, 0, others[to].Raw.Length) == 0
                && (to == from || Joins(others[to - 1].Raw[^1], others[to].Raw[0]))) length += others[to++].Raw.Length;
            if (length != word.Raw.Length || to - from < 2) continue;
            var parts = new List<Token>();
            double each = (word.Right - word.Left) / word.Raw.Length, left = word.Left;
            foreach (var part in others.Skip(from).Take(to - from))
            {
                parts.Add(part with { Left = left, Right = left + each * part.Raw.Length });
                left = parts[^1].Right;
            }
            return parts;
        }
        return null;
    }

    private static bool Joins(char before, char after) => char.IsLetter(before) || char.IsLetter(after);
}
