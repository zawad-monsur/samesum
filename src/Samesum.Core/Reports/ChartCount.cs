using System.Runtime.CompilerServices;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.Runtime;
using OpenMcdf;

namespace Samesum.Core.Reports;

/// <summary>
/// How many charts the file holds. Each is kept in a part of its own, named CHART and a number, so
/// one that the parser passed over without a word can still be missed.
/// </summary>
internal static class ChartCount
{
    private static readonly ConditionalWeakTable<ReportDefinition, object> Lost = [];

    public static ReportDefinition Remember(ReportDefinition report, byte[] rpt)
    {
        int read = RenderPrep.AllSubreports(report).Prepend(report).SelectMany(r => r.Sections).SelectMany(s => s.Objects).Count(o => o is ChartObject);
        int held = 0;
        using (var root = RootStorage.Open(new MemoryStream(rpt, writable: false))) Count(root);
        if (held > read) Lost.AddOrUpdate(report, held - read);
        return report;

        void Count(Storage storage)
        {
            foreach (var entry in storage.EnumerateEntries().ToList())
                if (entry.Type == EntryType.Storage) Count(storage.OpenStorage(entry.Name));
                else if (entry.Name.StartsWith("CHART ", StringComparison.Ordinal)) held++;
        }
    }

    /// <summary>A restyled report is a new object made from the old one, and has lost the same charts.</summary>
    public static void Carry(ReportDefinition from, ReportDefinition to)
    {
        if (!ReferenceEquals(from, to) && Lost.TryGetValue(from, out var lost)) Lost.AddOrUpdate(to, lost);
    }

    public static string? Warning(ReportDefinition report) => !Lost.TryGetValue(report, out var lost) ? null
        : lost is 1 ? "A chart in this report cannot be read, and it is missing from the new one. Compare it with the old report by eye."
        : $"{lost} charts in this report cannot be read, and they are missing from the new one. Compare it with the old report by eye.";
}
