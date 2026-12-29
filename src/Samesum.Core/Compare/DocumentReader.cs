using System.Data;
using System.Globalization;
using System.Text;
using ExcelDataReader;
using Samesum.Core.Reports;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Samesum.Core.Compare;

/// <summary>Reads a report's output, PDF or spreadsheet, as lines of words and numbers.</summary>
public static class DocumentReader
{
    static DocumentReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private sealed record RawLine(int Page, double Top, double Height, double Baseline, List<(string Text, double Left, double Right)> Words);

    /// <summary>Letters drawn one after another: a field's value, as a rule. Its words stay together.</summary>
    private sealed record Run(double Baseline, double Top, double Bottom, List<(string Text, double Left, double Right)> Words);

    /// <param name="mayBeEmpty">For a page samesum printed itself just now: no text on it is a finding, not a scan.</param>
    public static Document Read(string name, byte[] bytes, char? decimalSeparator = null, bool mayBeEmpty = false)
    {
        try
        {
            bool isPdf = bytes.AsSpan().StartsWith("%PDF"u8);
            var (lines, pages) = isPdf ? Pdf(bytes, mayBeEmpty) : Sheet(name, bytes);
            char separator = decimalSeparator ?? NumberReader.DetectSeparator(lines.SelectMany(l => l.Words.Select(w => w.Text))) ?? '.';
            return new Document(name, lines.Select(l => new Line(l.Page, l.Top, l.Height,
                l.Words.Select(w => NumberReader.Read(w.Text, w.Left, w.Right, separator)).ToList()) { Baseline = l.Baseline }).ToList(), pages, separator)
                { PrintedAt = isPdf ? PrintedAt(bytes) ?? (mayBeEmpty ? DateTimeOffset.Now : null) : null };
        }
        catch (Exception e) when (e is not (ReportException or OutOfMemoryException))
        {
            throw new ReportException($"“{name}” could not be read. It must be a PDF, Excel or CSV file: {e.Message}");
        }
    }

    private static DateTimeOffset? PrintedAt(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return pdf.Information.GetCreatedDateTimeOffset();
    }

    private static (List<RawLine>, List<(double, double)>) Pdf(byte[] bytes, bool mayBeEmpty)
    {
        using var pdf = PdfDocument.Open(bytes);
        var lines = new List<RawLine>();
        var pages = new List<(double, double)>();
        foreach (var page in pdf.GetPages())
        {
            pages.Add((page.Width, page.Height));
            foreach (var line in Lines([.. Runs(page.Letters.Where(l => l.TextOrientation is not (TextOrientation.Rotate90 or TextOrientation.Rotate270)).ToList()), .. Sideways(page.Letters)]))
            {
                double top = page.Height - line.Max(r => r.Top);
                lines.Add(new RawLine(page.Number, top, page.Height - line.Min(r => r.Bottom) - top, page.Height - line[0].Baseline, line.OrderBy(r => r.Words[0].Left).SelectMany(r => r.Words).ToList()));
            }
        }
        if (lines.Count == 0 && !mayBeEmpty) throw new ReportException("This PDF has no text in it. It is probably a scan, and there is nothing to compare.");
        return (lines, pages);
    }

    /// <summary>Text turned on its side: letters up or down the page that make one word, placed as one.</summary>
    private static IEnumerable<Run> Sideways(IReadOnlyList<Letter> letters)
    {
        var word = new List<Letter>();
        foreach (var letter in letters.Where(l => l.TextOrientation is TextOrientation.Rotate90 or TextOrientation.Rotate270))
        {
            double size = Math.Max(letter.PointSize, 1);
            bool follows = word.Count > 0 && Math.Abs(letter.StartBaseLine.X - word[^1].StartBaseLine.X) < 1 && Math.Abs(letter.StartBaseLine.Y - word[^1].EndBaseLine.Y) < size * 0.2;
            if ((!follows || string.IsNullOrWhiteSpace(letter.Value)) && word.Count > 0) { yield return Word(); word.Clear(); }
            if (!string.IsNullOrWhiteSpace(letter.Value)) word.Add(letter);
        }
        if (word.Count > 0) yield return Word();

        Run Word()
        {
            double x = word[0].StartBaseLine.X, size = Math.Max(word[0].PointSize, 1);
            double a = word[0].StartBaseLine.Y, b = word[^1].EndBaseLine.Y, middle = (a + b) / 2;
            (double left, double right) = word[0].TextOrientation == TextOrientation.Rotate90 ? (x, x + size) : (x - size, x);
            if (a < b) (left, right) = (x - size, x);
            return new Run(middle, Math.Max(a, b), Math.Min(a, b), [(string.Concat(word.Select(l => l.Value)), left, right)]);
        }
    }

    // By baseline, not by box: a word without descenders has a shorter box.
    private static IEnumerable<List<Run>> Lines(IEnumerable<Run> runs)
    {
        List<Run>? line = null;
        foreach (var run in runs.OrderByDescending(r => r.Baseline))
        {
            if (line is not null && line[0].Baseline - run.Baseline > 2.5) { yield return line; line = null; }
            (line ??= []).Add(run);
        }
        if (line is not null) yield return line;
    }

    /// <summary>
    /// Words in the order they are drawn, not by position: where one field runs on under the next,
    /// reading by position shuffles the letters of both together.
    /// </summary>
    private static List<Run> Runs(IReadOnlyList<Letter> letters)
    {
        var runs = new List<Run>();
        Run? run = null;
        var word = new StringBuilder();
        double wordLeft = 0, wordStart = 0, end = 0;
        string last = "";
        int sequence = -1;
        foreach (var letter in letters)
        {
            double y = letter.StartBaseLine.Y, x = letter.StartBaseLine.X, size = Math.Max(letter.PointSize, 1);
            double gap = x - end;
            // Boldface is sometimes made by drawing a letter twice, a hair apart.
            if (run is not null && word.Length > 0 && Math.Abs(y - run.Baseline) < 0.5 && Math.Abs(x - wordStart) < size * 0.08 && letter.Value == last) continue;
            bool follows = run is not null && Math.Abs(y - run.Baseline) < 1 && gap > -size * 0.3 && gap < size * 1.5;
            if (!follows)
            {
                EndWord();
                run = null;
            }
            // Two fields can stand almost touching. A new drawing command with any gap at all is a new word.
            else if (gap > size * 0.2 || letter.TextSequence != sequence && Math.Abs(gap) > size * 0.02 && !Continues(word, letter.Value)) EndWord();
            sequence = letter.TextSequence;

            if (string.IsNullOrWhiteSpace(letter.Value)) { EndWord(); end = Math.Max(end, letter.EndBaseLine.X); if (!follows) end = letter.EndBaseLine.X; continue; }
            if (run is null) runs.Add(run = new Run(y, letter.BoundingBox.Top, letter.BoundingBox.Bottom, []));
            if (letter.BoundingBox.Top > run.Top || letter.BoundingBox.Bottom < run.Bottom)
            {
                var grown = run with { Top = Math.Max(run.Top, letter.BoundingBox.Top), Bottom = Math.Min(run.Bottom, letter.BoundingBox.Bottom) };
                runs[^1] = run = grown;
            }
            if (word.Length == 0) wordLeft = x;
            word.Append(letter.Value);
            (wordStart, last) = (x, letter.Value);
            end = letter.EndBaseLine.X;
        }
        EndWord();
        runs.RemoveAll(r => r.Words.Count == 0);
        return runs;

        // Crystal sets “711” and “.65” a hair apart. A point or comma never starts a word there, and it is one figure.
        static bool Continues(StringBuilder word, string next) => word.Length > 0 && next is ("." or ",") && char.IsLetterOrDigit(word[^1])
            || word.Length > 1 && word[^1] is ('.' or ',') && char.IsDigit(word[^2]) && next.Length == 1 && char.IsDigit(next[0]);

        void EndWord()
        {
            string text = word.ToString();
            // “- 15/03” prints with or without a visible gap depending on the font.
            if (text.Length > 3 && text[0] == '-' && text[1..].IndexOfAny(['/', ':']) > 0)
            {
                double dash = wordLeft + (end - wordLeft) / text.Length;
                run!.Words.AddRange([("-", wordLeft, dash), (text[1..], dash, end)]);
            }
            else if (text.Length > 0) run!.Words.Add((text, wordLeft, end));
            word.Clear();
        }
    }

    private static (List<RawLine>, List<(double, double)>) Sheet(string name, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
            ? ExcelReaderFactory.CreateCsvReader(stream)
            : ExcelReaderFactory.CreateReader(stream);
        var lines = new List<RawLine>();
        int sheet = 0;
        do
        {
            sheet++;
            for (int row = 0; reader.Read(); row++)
            {
                var words = new List<(string, double, double)>();
                for (int c = 0; c < reader.FieldCount; c++)
                {
                    string text = reader.GetValue(c) switch
                    {
                        null => "",
                        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        double d => ((decimal)d).ToString(CultureInfo.InvariantCulture),
                        var v => Convert.ToString(v, CultureInfo.InvariantCulture)!,
                    };
                    words.AddRange(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => (w, c * 100.0, c * 100.0 + 90)));
                }
                if (words.Count > 0) lines.Add(new RawLine(sheet, row, 1, row + 1, words));
            }
        } while (reader.NextResult());
        if (lines.Count == 0) throw new ReportException($"“{name}” has no rows to compare.");
        return (lines, []);
    }
}
