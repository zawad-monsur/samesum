using Samesum.Core.Compare;
using Samesum.Core.Reports;
using Samesum.Core.Systems;

namespace Samesum.App;

/// <summary>The command line, for doing a folder of reports or checking one in a build.</summary>
internal static class Commands
{
    public static int Help()
    {
        Console.WriteLine("""
            samesum                                        open the app in its own window
            samesum serve [--port 5210]                    run it for a browser on this computer instead
            samesum scan <system-folder> [report.html]     find every Crystal report in a system and the code that uses it
            samesum package <system-folder> <out.zip>      convert the whole system, with a backup of every original
                    [the same options as convert]
            samesum run <unpacked-package> [--port 5211]   print the new reports for a live system (samesum Switch, sold separately)
            samesum convert <file-or-folder> <out-folder>  convert every .rpt, with a list of what to check
                    [--beautify] [--accent #1F5F5B] [--table striped|grid|lines] [--compact] [--landscape] [--keep-columns]
            samesum compare <old> <new> [--ignore-clock]   compare two PDF, Excel or CSV files, or two folders of them by name

            compare exits with 0 when figures and wording match, 1 when something differs or needs a look, 2 on an error.
            """);
        return 0;
    }

    public static int Unknown(string word)
    {
        Console.Error.WriteLine($"samesum has no command “{word}”.");
        Help();
        return 2;
    }

    public static async Task<int> ScanAsync(string[] args)
    {
        if (args.Length is 0 or > 2 || args[0].StartsWith("--")) { Help(); return 2; }
        try
        {
            var found = SystemScan.Folder(args[0]);
            Console.WriteLine(InventoryPage.Headline(found));
            foreach (var r in found.Reports) Console.WriteLine($"{r.Readiness,-10} {(r.UsedBy.Count > 0 ? $"used {r.UsedBy.Count}x" : "not used"),-9} {r.Path}");
            foreach (var m in found.Missing) Console.WriteLine($"{"Missing",-10} used {m.UsedBy.Count}x   {m.Name}.rpt");
            foreach (var w in found.WrongFolders) Console.WriteLine($"{"Misplaced",-10} {w.UsedBy.File}:{w.UsedBy.Line} asks for {w.Asked}, which is at {string.Join(" and ", w.FoundAt)}");
            if (args.Length == 2)
            {
                await File.WriteAllTextAsync(args[1], InventoryPage.Html(found));
                Console.WriteLine($"\nReport written to {args[1]}");
            }
            return 0;
        }
        catch (Exception e) when (e is ReportException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    public static async Task<int> PackageAsync(string[] args)
    {
        if (Options(args) is not var (paths, design)) return 2;
        try
        {
            var skipped = new List<string>();
            var files = SystemScan.Collect(paths[0], skipped).ToDictionary(f => f.Path);
            var found = SystemScan.Files(new DirectoryInfo(paths[0]).Name, [.. files.Values], skipped: skipped);
            Console.WriteLine(InventoryPage.Headline(found));
            await using var zip = File.Create(paths[1]);
            var made = await Package.CreateAsync(zip, found, found.Reports, p => files[p].Read(), design, r => Console.WriteLine($"{r.Outcome,-10} {r.Path}"));
            Console.WriteLine($"\n{made.Reports.Count(r => r.Outcome != Outcome.Failed)} of {made.Reports.Count} converted into {paths[1]}. Nothing in {paths[0]} was changed.");
            return made.Reports.Any(r => r.Outcome == Outcome.Failed) ? 1 : 0;
        }
        catch (Exception e) when (e is ReportException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    public static async Task<int> RunAsync(string[] args)
    {
#if SWITCH
        if (args.Length == 0 || args[0].StartsWith("--")) { Help(); return 2; }
        try
        {
            var package = Samesum.Switch.RunningPackage.Open(args[0]);
            package.WriteGuide();
            return await Server.RunAsync(args[1..], usualPort: 5211, extend: app => Samesum.Switch.PrintService.Map(app, package, Environment.GetEnvironmentVariable("SAMESUM_CONNECTION")));
        }
        catch (Exception e) when (e is ReportException or IOException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
#else
        await Console.Error.WriteLineAsync("Switching a live system between old and new reports is part of samesum Switch, which is sold separately. Everything else is in this copy.");
        return 2;
#endif
    }

    public static async Task<int> ConvertAsync(string[] args)
    {
        if (Options(args) is not var (paths, design)) return 2;
        string from = paths[0], to = paths[1];
        var files = Directory.Exists(from) ? Directory.GetFiles(from, "*.rpt", SearchOption.AllDirectories).Order().ToList() : File.Exists(from) ? [from] : [];
        if (files.Count == 0) { Console.Error.WriteLine($"No .rpt files at {from}"); return 2; }

        var results = new List<ConvertedReport>();
        foreach (string file in files)
        {
            string name = Directory.Exists(from) ? Path.GetRelativePath(from, file) : Path.GetFileName(file);
            var (result, rdl, microsoft, preview) = await Converter.ConvertAsync(name, await File.ReadAllBytesAsync(file), design);
            if (rdl is not null)
            {
                string target = Path.Combine(to, result.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target + ".rdl.zip", rdl);
                await File.WriteAllBytesAsync(target + ".power-bi.zip", microsoft!);
                await File.WriteAllBytesAsync(target + ".preview.pdf", preview!);
            }
            Console.WriteLine($"{result.Outcome,-10} {result.Path}");
            results.Add(result);
        }
        Directory.CreateDirectory(to);
        await File.WriteAllBytesAsync(Path.Combine(to, "conversion-list.csv"), Converter.List(results));
        int failed = results.Count(r => r.Outcome == Outcome.Failed);
        Console.WriteLine($"\n{files.Count - failed} of {files.Count} converted. Previews use made-up data. See {Path.Combine(to, "conversion-list.csv")}");
        return failed == 0 ? 0 : 1;
    }

    public static int Compare(string[] args)
    {
        var paths = args.Where(a => !a.StartsWith("--")).ToList();
        if (paths.Count != 2 || args.Any(a => a.StartsWith("--") && a != "--ignore-clock")) { Help(); return 2; }
        try
        {
            if (Directory.Exists(paths[0]) && Directory.Exists(paths[1])) return CompareFolders(paths[0], paths[1], args.Contains("--ignore-clock"));
            var r = Comparer.Compare(DocumentReader.Read(paths[0], File.ReadAllBytes(paths[0])), DocumentReader.Read(paths[1], File.ReadAllBytes(paths[1])),
                new CompareOptions { IgnoreClock = args.Contains("--ignore-clock") });
            Console.WriteLine($"{r.Verdict}: {r.Summary}");
            foreach (var d in r.Differences) Console.WriteLine($"  {d.Kind,-9} {d.Old} -> {d.New}   [{d.Line}]");
            foreach (var t in r.Totals) Console.WriteLine($"  total     {t.Label}: {t.OldTotal} -> {t.NewTotal}{(t.Gap == 0 ? "" : $"   off by {t.Gap}")}");
            return r.Verdict == Verdict.Same ? 0 : 1;
        }
        catch (Exception e) when (e is ReportException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private static int CompareFolders(string old, string now, bool ignoreClock)
    {
        var (olds, news) = (Outputs(old), Outputs(now));
        int same = 0;
        foreach (var (name, file) in olds)
        {
            string result;
            if (!news.TryGetValue(name, out string? other)) result = "Missing    the new folder has no file of this name";
            else
                try
                {
                    var r = Comparer.Compare(DocumentReader.Read(file, File.ReadAllBytes(file)), DocumentReader.Read(other, File.ReadAllBytes(other)), new CompareOptions { IgnoreClock = ignoreClock });
                    if (r.Verdict == Verdict.Same) same++;
                    result = $"{r.Verdict,-10} {r.Summary}";
                }
                // One damaged file should not hide the verdict on the rest.
                catch (ReportException e) { result = $"Unreadable {e.Message}"; }
            Console.WriteLine($"{name}\n  {result}");
        }
        foreach (string extra in news.Keys.Except(olds.Keys, StringComparer.OrdinalIgnoreCase)) Console.WriteLine($"{extra}\n  Extra      the old folder has no file of this name");
        Console.WriteLine($"\n{same} of {olds.Count} print the same.");
        if (olds.Count == 0) { Console.Error.WriteLine($"No PDF, Excel or CSV files in {old}"); return 2; }
        return same == olds.Count && news.Count == olds.Count ? 0 : 1;

        // By name without the ending, since the old output can be a PDF and the new one a CSV.
        static SortedDictionary<string, string> Outputs(string folder)
        {
            var found = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".pdf" or ".xlsx" or ".xls" or ".csv"))
            {
                string name = Path.ChangeExtension(Path.GetRelativePath(folder, file), null).Replace('\\', '/');
                if (!found.TryAdd(name, file)) throw new ReportException($"“{name}” is in {folder} more than once, with different endings. Keep one of them.");
            }
            return found;
        }
    }

    private static (List<string> Paths, Design Design)? Options(string[] args)
    {
        string? accent = null;
        var table = TableStyle.Striped;
        var flags = new HashSet<string>();
        var paths = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--accent" && i + 1 < args.Length) accent = args[++i];
            else if (args[i] == "--table" && i + 1 < args.Length && Enum.TryParse(args[i + 1], true, out table) && Enum.IsDefined(table)) i++;
            else if (args[i] is "--beautify" or "--compact" or "--landscape" or "--keep-columns") flags.Add(args[i]);
            else if (args[i].StartsWith("--")) { Console.Error.WriteLine($"Unknown or incomplete option {args[i]}"); return null; }
            else paths.Add(args[i]);
        }
        if (paths.Count != 2) { Help(); return null; }
        if (accent is not null && !Theme.IsColor(accent)) { Console.Error.WriteLine($"{accent} is not a colour like #1F5F5B."); return null; }
        return (paths, new Design(flags.Contains("--beautify") ? Style.Beautified : Style.Same, accent,
            Layout: new Arrangement(table, flags.Contains("--compact") ? RowSpacing.Compact : RowSpacing.Roomy, !flags.Contains("--keep-columns"), flags.Contains("--landscape"))));
    }
}
