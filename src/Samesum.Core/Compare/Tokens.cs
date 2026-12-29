using System.Globalization;
using System.Text.RegularExpressions;

namespace Samesum.Core.Compare;

public enum TokenKind { Text, Number }

/// <summary>A word or number on a line, with where it stands. Positions are PDF points from the top left; a sheet's are its columns.</summary>
public sealed record Token(string Raw, double Left, double Right)
{
    public TokenKind Kind { get; init; }
    public decimal Value { get; init; }
    public int Decimals { get; init; }
    public string Symbol { get; init; } = "";
    /// <summary>A number, or a date or time: on an attendance report the times are the figures.</summary>
    public bool IsFigure => Kind == TokenKind.Number || NumberReader.IsDateOrTime(Raw);

    /// <summary>What two tokens must share to be the same figure or word, whatever its formatting.</summary>
    public string Key => Kind == TokenKind.Number ? "#" + Value.ToString("0.############################", CultureInfo.InvariantCulture) + Symbol : Raw;
}

public sealed record Line(int Page, double Top, double Height, IReadOnlyList<Token> Tokens)
{
    public string Key { get; } = string.Join(' ', Tokens.Select(t => t.Key));
    /// <summary>Whether it belongs to a header or footer printed alike on the page before or after.</summary>
    public bool Repeats { get; init; }
    /// <summary>What the words stand on. Unlike the top it does not depend on which letters are in the line.</summary>
    public double Baseline { get; init; } = Top + Height;
    public Line With(IReadOnlyList<Token> tokens) => new(Page, Top, Height, tokens) { Baseline = Baseline, Repeats = Repeats };
    public bool HasNumbers => Tokens.Any(t => t.Kind == TokenKind.Number);
    public bool HasFigures => Tokens.Any(t => t.IsFigure);
    public string Text => string.Join(' ', Tokens.Select(t => t.Raw));
}

public sealed record Document(string Name, IReadOnlyList<Line> Lines, IReadOnlyList<(double Width, double Height)> Pages, char DecimalSeparator)
{
    public int NumberCount => Lines.Sum(l => l.Tokens.Count(t => t.Kind == TokenKind.Number));
    /// <summary>When it was printed, as far as the file tells.</summary>
    public DateTimeOffset? PrintedAt { get; init; }
}

public static partial class NumberReader
{
    // Optional sign or bracket, optional symbol, digits with separators, optional symbol, % or trailing minus.
    [GeneratedRegex(@"^(?<open>\()?(?<sign>[-+−])?(?<pre>[$€£¥₹৳])?(?<sign2>[-−])?(?<digits>\d[\d.,'’\u00A0\u202F]*|[.,]\d+)(?<post>[$€£¥₹৳%])?(?<trail>[-−])?(?<close>\))?$")]
    private static partial Regex Shape();

    [GeneratedRegex(@"^\(?\d{1,4}([-/.:](\d{1,4}|[A-Za-z]{3,9})){1,2}([AaPp][Mm])?[,)]?$")]
    private static partial Regex DateOrTime();

    public static bool IsDateOrTime(string raw) => DateOrTime().IsMatch(raw);

    /// <summary>
    /// The decimal separator a document uses, judged from numbers that can be read only one way.
    /// "1,234" alone says nothing: it is a thousand in one country and about one in another.
    /// </summary>
    public static char? DetectSeparator(IEnumerable<string> words)
    {
        int point = 0, comma = 0;
        foreach (var word in words)
        {
            var m = Shape().Match(word);
            if (!m.Success) continue;
            string d = m.Groups["digits"].Value;
            int lastPoint = d.LastIndexOf('.'), lastComma = d.LastIndexOf(',');
            int last = Math.Max(lastPoint, lastComma);
            // “01678148138,” ends a phrase; it says nothing about decimals.
            if (last < 0 || last == d.Length - 1 || d.Count(c => c == d[last]) > 1) continue;
            bool both = lastPoint >= 0 && lastComma >= 0;
            if (!both && d.Length - last - 1 == 3 && last is > 0 and <= 3) continue;
            if (d[last] == '.') point++; else comma++;
        }
        return point == comma ? null : point > comma ? '.' : ',';
    }

    public static Token Read(string raw, double left, double right, char separator)
    {
        var text = new Token(raw, left, right);
        var m = Shape().Match(raw);
        if (!m.Success || m.Groups["open"].Success != m.Groups["close"].Success) return text;

        string digits = m.Groups["digits"].Value;
        char group = separator == '.' ? ',' : '.';
        // A code such as 00123 is a name written in digits: 123 is not the same one.
        if (digits.Length > 1 && digits[0] == '0' && digits.All(char.IsAsciiDigit)) return text;
        // Two or more points or commas in uneven steps make a date or a version, not a number.
        string whole = digits.Split(separator)[0];
        if (digits.Count(c => c == separator) > 1 || !Grouped(whole, group) || digits.Split(separator).Skip(1).Any(p => !p.All(char.IsAsciiDigit)))
            return text;

        string plain = new(digits.Where(c => char.IsAsciiDigit(c) || c == separator).ToArray());
        if (!decimal.TryParse(plain.Replace(separator, '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)) return text;

        bool negative = m.Groups["open"].Success || m.Groups["sign"].Value is "-" or "−" || m.Groups["sign2"].Success || m.Groups["trail"].Success;
        int at = plain.IndexOf(separator);
        return text with
        {
            Kind = TokenKind.Number,
            Value = negative ? -value : value,
            Decimals = at < 0 ? 0 : plain.Length - at - 1,
            Symbol = m.Groups["pre"].Value + m.Groups["post"].Value,
        };
    }

    private static bool Grouped(string whole, char group)
    {
        var parts = whole.Split(group, '\'', '’', '\u00A0', '\u202F');
        // Indian and Bangladeshi grouping puts two digits between separators after the last three.
        return parts.Length == 1 || parts[0].Length is >= 1 and <= 3 && parts[^1].Length == 3
            && parts.Skip(1).SkipLast(1).All(p => p.Length is 2 or 3) && parts.All(p => p.All(char.IsAsciiDigit));
    }
}
