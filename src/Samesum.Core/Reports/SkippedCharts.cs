using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.Parser;
using Majorsilence.Crystal.Parser.Chunks;
using Majorsilence.Crystal.Parser.OleStorage;

namespace Samesum.Core.Reports;

/// <summary>What a chart plots when it is several fields side by side, which the model has no room for.</summary>
/// <param name="Fields">One bar or slice each, in the file's order.</param>
/// <param name="PerRow">The field naming each row, when every row has its own bars; otherwise the fields are added up.</param>
/// <param name="EachRecord">Set to "for each record", of which a pie shows only the first.</param>
internal sealed record PlottedValues(IReadOnlyList<(string Table, string Column)> Fields, (string Table, string Column)? PerRow, bool EachRecord);

/// <summary>What the model leaves out about a chart.</summary>
/// <param name="Plotted">Set when the chart plots several fields side by side.</param>
/// <param name="Percent">The number format of a pie's shares, where the file sets one.</param>
/// <param name="Caption">The footnote under it.</param>
/// <param name="Style">The number of its kind in the file.</param>
/// <param name="Theme">Set when the report is beautified.</param>
/// <param name="Boxed">Whether a line is drawn round the legend.</param>
internal sealed record ChartLook(PlottedValues? Plotted, string? Percent, string Caption = "", int Style = 0, Theme? Theme = null, bool Boxed = false);

/// <summary>
/// The parser gives up on a chart that has no "on change of" field. Such a chart is read here with
/// the parser's own code, by giving it a stand-in for that field, and put back in its section.
/// </summary>
internal static class SkippedCharts
{
    private const int ChartStart = 180, ChartEnd = 181, Values = 294, Value = 127, FieldName = 126, OnChangeOf = 229, Definition = 289;
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly ConditionalWeakTable<ChartObject, ChartLook> Looks = [];

    private delegate byte[] Decrypt(ReadOnlySpan<byte> contents);
    private delegate byte[] Inflate(ReadOnlySpan<byte> contents, byte[] stream);
    private delegate void ApplyTemplates(OleReader file, string storage, IEnumerable<ChartObject> charts, List<string> warnings);

    // Not public. A version of the parser without them leaves the charts missing and counted, as before.
    private static readonly Decrypt? Contents = Find("ContentDecryptor", "Decrypt")?.CreateDelegate<Decrypt>();
    private static readonly ApplyTemplates? Templates = Find("ChartTemplateReader", "Apply")?.CreateDelegate<ApplyTemplates>();
    private static readonly Inflate? Template = Find("ContentDecryptor", "DecryptHeaderless")?.CreateDelegate<Inflate>();
    private static readonly MethodInfo? ReadChart = Find("RptParser", "ParseChartObject");
    private static readonly MethodInfo? Placement = Find("RptParser", "ApplyPlacement");
    private static readonly Func<TslvRecord, IEnumerable<string>>? Strings = Find("RptParser", "ScanStrings")?.CreateDelegate<Func<TslvRecord, IEnumerable<string>>>();

    private static MethodInfo? Find(string type, string method) =>
        typeof(RptParser).Assembly.GetTypes().FirstOrDefault(t => t.Name == type)?.GetMethod(method, Hidden);

    /// <summary>The columns a recovered chart draws, which the chart itself has no place for.</summary>
    internal static string Columns(ChartObject chart) => Of(chart).Plotted is { } plotted
        ? string.Concat((plotted.PerRow is { } label ? plotted.Fields.Append(label) : plotted.Fields).Select(f => $"|{f.Item1}.{f.Item2}")) : "";

    internal static void Remember(ChartObject chart, ChartLook look) => Looks.AddOrUpdate(chart, look);

    public static ChartLook Of(ChartObject chart) => Looks.TryGetValue(chart, out var look) ? look : new(null, null);

    public static ReportDefinition PutBack(ReportDefinition report, byte[] rpt)
    {
        if (Contents is null || Templates is null || ReadChart is null || Placement is null || Strings is null) return report;
        using var stream = new MemoryStream(rpt, writable: false);
        using var file = OleReader.Open(stream);
        PutBack(report, file, "");
        return report;
    }

    private static void PutBack(ReportDefinition part, OleReader file, string storage)
    {
        if (file.HasStreamAt(storage + "Contents"))
        {
            var records = TslvReader.ReadAll(Contents!(file.ReadStreamAt(storage + "Contents")));
            // Without this match there is no telling which section a chart stands in.
            if (records.Count(r => TslvRecord.IsSectionStart(r.Tag)) == part.Sections.Count)
                PutBack(part, records, file, storage);
        }
        foreach (var sub in part.Sections.SelectMany(s => s.Objects).OfType<SubreportObject>().ToList())
            if (sub.Report is { } own) PutBack(own, file, $"{storage}Subdocument {sub.SubdocumentIndex}/");
    }

    private static void PutBack(ReportDefinition part, List<TslvRecord> records, OleReader file, string storage)
    {
        int section = -1;
        var boxes = Boxes(file, storage);
        for (int i = 0; i < records.Count; i++)
        {
            if (TslvRecord.IsSectionStart(records[i].Tag)) section++;
            if (records[i].Tag != ChartStart || section < 0) continue;
            int end = records.FindIndex(i, r => r.Tag == ChartEnd);
            if (end < 0) return;
            var inside = records.GetRange(i, end - i + 1);
            int number = records.Take(i).Count(r => r.Tag == ChartStart);
            var definition = inside.FirstOrDefault(r => r.Tag == Definition);
            string? percent = definition is null ? null : PercentFormat(definition);
            string caption = definition is null ? "" : Footnote(definition);
            int style = definition is { Data.Length: > 0 } ? definition.Data[0] : 0;
            if (part.Sections[section].Objects.OfType<ChartObject>().FirstOrDefault(c => c.ChartIndex == number) is { } known)
            {
                Looks.AddOrUpdate(known, new ChartLook(null, percent, caption, style, Boxed: boxes.ElementAtOrDefault(number)));
                continue;
            }
            var fields = inside.Where(r => r.Tag == Value).Select(FieldOf).ToList();
            if (inside.Any(r => r.Tag == OnChangeOf) || fields.Count == 0 || fields.Any(f => f is null)) continue;
            var values = fields.Select(f => f!.Value).ToList();
            var perRow = inside.Where(r => r.Tag == Values).SelectMany(r => Strings!(r)).Select(Split).FirstOrDefault(f => f is not null);

            var stand = perRow ?? values[0];
            inside.Insert(1, new TslvRecord { Tag = OnChangeOf, Data = [.. Named($"{stand.Table}.{stand.Column}"), 0, 0, 0, 0, 0, 0, .. Named("@Detail Value Grid #1 Order")] });
            if (ReadChart!.Invoke(null, [inside, 0, 0, null]) is not ChartObject chart) continue;
            if (part.Sections.SelectMany(s => s.Objects).OfType<ChartObject>().Any(c => c.Name == chart.Name)) continue;
            chart.Bounds = (ObjectBounds)Placement!.Invoke(null, [records, i, chart.Bounds])!;
            Number(chart, number);
            Templates!(file, storage, [chart], []);
            Looks.AddOrUpdate(chart, new ChartLook(new PlottedValues(values, perRow, inside.Any(r => r.Tag == Values && r.Data.Length > 9 && r.Data[9] == 1)), percent, caption, style, Boxed: boxes.ElementAtOrDefault(number)));
            part.Sections[section].Objects.Add(chart);
        }
    }

    // Each chart's look is a stream of its own, numbered in the order of the charts: a header, then records of a kind, a length
    // and the data. Of 20 pies printed by Crystal, the 18 with a box round the legend have 0 here and the 2 without have 9999.
    private static List<bool> Boxes(OleReader file, string storage)
    {
        const int Fill = 0x2329, LegendBox = 0x07DB, Edge = 35, Off = 9999;
        if (Template is null) return [];
        byte[] contents = file.ReadStreamAt(storage + "Contents");
        return [.. file.EnumerateEntries(recursive: storage.Length > 0).Where(e => !e.IsStorage && e.Path.StartsWith(storage, StringComparison.Ordinal))
            .Select(e => e.Path[storage.Length..]).Where(n => n.StartsWith("CHART ", StringComparison.Ordinal) && n.EndsWith('l') && int.TryParse(n.AsSpan(6, n.Length - 7), out _))
            .OrderBy(n => int.Parse(n.AsSpan(6, n.Length - 7), System.Globalization.CultureInfo.InvariantCulture)).Select(Boxed)];

        bool Boxed(string name)
        {
            byte[] look;
            try { look = Template!(contents, file.ReadStreamAt(storage + name)); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
            for (int at = 0x100; at + 4 <= look.Length;)
            {
                int kind = BitConverter.ToUInt16(look, at), length = BitConverter.ToUInt16(look, at + 2);
                if (at + 4 + length > look.Length) break;
                if (kind == Fill && length >= 10 && BitConverter.ToUInt16(look, at + 4) == Edge && BitConverter.ToUInt16(look, at + 6) == LegendBox) return BitConverter.ToUInt16(look, at + 12) != Off;
                at += 4 + length;
            }
            return false;
        }
    }

    // The parser knows the formats 0 to 4 of a chart's values. 5 to 8 are percentages with none to three decimals:
    // 7 and 8 were seen printed, and the other two follow from them. The format stands 27 bytes before the last two
    // font names, which come after a run of zeros.
    private static string? PercentFormat(TslvRecord definition)
    {
        for (int at = definition.Data.Length - 12; at >= 28; at--)
        {
            if (definition.ReadMutf8String(at, out int used) is not { Length: > 2 } || used <= 0 || at + used + 6 > definition.Data.Length) continue;
            if (definition.ReadMutf8String(at + used, out int next) is not { Length: > 2 } || next <= 0) continue;
            if (definition.Data.AsSpan(at - 16, 16).ContainsAnyExcept((byte)0)) continue;
            return definition.Data[at - 27] switch { 5 => "0%", 6 => "0.0%", 7 => "0.00%", 8 => "0.000%", _ => null };
        }
        return null;
    }

    // The definition starts with the kind, then the title, the subtitle and the footnote. An empty one is there too.
    private static string Footnote(TslvRecord definition)
    {
        for (int start = 2; start <= 3; start++)
        {
            int at = start;
            string? text = null;
            for (int i = 0; i < 3; i++)
            {
                text = at + 4 < definition.Data.Length ? definition.ReadMutf8String(at, out int used) : null;
                if (at + 4 >= definition.Data.Length) break;
                definition.ReadMutf8String(at, out used);
                if (used <= 0) { text = null; break; }
                at += used;
            }
            if (text is not null) return text.Trim();
        }
        return "";
    }

    private static (string Table, string Column)? FieldOf(TslvRecord value) =>
        value.ParseChildren().Where(c => c.Tag == FieldName).SelectMany(c => Strings!(c)).Select(Split).FirstOrDefault(f => f is not null);

    private static (string Table, string Column)? Split(string name) =>
        name.LastIndexOf('.') is > 0 and var dot && dot < name.Length - 1 ? (name[..dot], name[(dot + 1)..]) : null;

    // A string as the file keeps one: its length with the closing zero, then the letters.
    private static byte[] Named(string text)
    {
        byte[] letters = [.. Encoding.ASCII.GetBytes(text), 0];
        return [0, 0, (byte)(letters.Length >> 8), (byte)letters.Length, .. letters];
    }

    // Which of the file's chart looks is this one's. The model sets it only once.
    private static void Number(ChartObject chart, int index) =>
        typeof(ChartObject).GetProperty(nameof(ChartObject.ChartIndex))!.SetValue(chart, index);
}
