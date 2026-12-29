using System.Text;
using Samesum.Core.Compare;
using Samesum.Core.Reports;

namespace Samesum.Core.Systems;

public enum Outcome { Converted, Check, Failed }

/// <param name="Path">Where the report is in the system, without its extension.</param>
public sealed record ConvertedReport(string Path, Outcome Outcome, string Figures, IReadOnlyList<string> Notes);

/// <summary>Converts one report of many, and says what a person still has to look at.</summary>
public static class Converter
{
    public static async Task<(ConvertedReport Result, byte[]? RdlZip, byte[]? MicrosoftZip, byte[]? Preview)> ConvertAsync(string path, byte[] rpt, Design design, CancellationToken cancel = default)
    {
        string name = Path.ChangeExtension(path, null).Replace('\\', '/');
        try
        {
            var project = ReportProject.FromFile(path, rpt);
            var check = await project.CheckAsync(design, null, new CompareOptions { IgnoreClock = true }, cancel);
            var found = check.Result;
            var notes = new List<string>();
            var cautions = ReportModel.Cautions(project.Original());
            // With the design unchanged there is nothing to compare, only the question of whether anything printed.
            if (found.Verdict == Verdict.CannotTell)
            {
                if (!cautions.Contains(ReportModel.Empty)) notes.Add(found.NumbersNew == 0 ? "No figures printed with the made-up data, so check it with real rows." : found.Summary);
            }
            else if (found.Verdict == Verdict.Different || found.Verdict == Verdict.Review && Comparer.LostWords(found.Differences).Count > 0) notes.Add(found.Summary);
            notes.AddRange(cautions);
            notes.AddRange(check.New.Warnings.Where(w => w.StartsWith("Every table") || w.StartsWith("Formula “") || w.StartsWith("A rule that hides")));
            byte[] rdl = ReportRenderer.ToRdlZip(project.Build(design).Report, Path.GetFileName(name));
            byte[] microsoft = ReportRenderer.ToRdlZip(project.Build(design).Report, Path.GetFileName(name), microsoft: true);
            return (new ConvertedReport(name, notes.Count == 0 ? Outcome.Converted : Outcome.Check, $"{found.NumbersMatched} of {found.NumbersOld}", notes), rdl, microsoft, check.New.Bytes);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            return (new ConvertedReport(name, Outcome.Failed, "", [e.Message]), null, null, null);
        }
    }

    /// <summary>The conversion list as a CSV file that Excel opens in the right encoding.</summary>
    public static byte[] List(IEnumerable<ConvertedReport> reports)
    {
        var list = new StringBuilder("Report,Result,Figures checked,To look at\n");
        foreach (var r in reports)
            list.Append(string.Join(',', new[] { r.Path, r.Outcome == Outcome.Check ? "Converted - check" : r.Outcome.ToString(), r.Figures, string.Join(" | ", r.Notes) }.Select(Csv))).Append('\n');
        return [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(list.ToString())];
    }

    // A leading =, +, - or @ would run as a formula when the list is opened in Excel.
    private static string Csv(string s) => "\"" + (s.Length > 0 && "=+-@".Contains(s[0]) ? "'" + s : s).Replace("\"", "\"\"") + "\"";
}
