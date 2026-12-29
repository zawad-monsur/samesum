using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Samesum.Core.Data;
using Samesum.Core.Reports;

namespace Samesum.Core.Systems;

/// <summary>A file of the system under study. Its path is relative to the system's folder, with forward slashes.</summary>
public sealed record SourceFile(string Path, Func<byte[]> Read);

public enum Readiness { Ready, Check, Unreadable }

/// <summary>How much there is in a report to move and to check, for putting the work in order. It is no promise of hours.</summary>
public enum Size { Small, Medium, Large }

/// <summary>Who fetches a report's rows. It decides what has to happen in the system once Crystal no longer does.</summary>
public enum RowsFrom
{
    /// <summary>It reads no table.</summary>
    Nowhere,
    /// <summary>The page fills a DataSet and hands it over.</summary>
    Page,
    /// <summary>The report opens its own connection and reads tables, views or procedures.</summary>
    Database,
    /// <summary>The same, with a SQL command typed into the report.</summary>
    Command,
}

/// <summary>A place in the code that names a report.</summary>
public sealed record Usage(string File, int Line, string Code);

/// <summary>Code that looks for a report in a folder that does not hold it. The page fails there, although the report exists.</summary>
public sealed record WrongFolder(string Name, string Asked, IReadOnlyList<string> FoundAt, Usage UsedBy);

public sealed record FoundReport(string Path, string Name, Readiness Readiness, IReadOnlyList<string> Notes)
{
    /// <summary>Other files with the same content.</summary>
    public IReadOnlyList<string> Copies { get; init; } = [];
    public IReadOnlyList<Usage> UsedBy { get; init; } = [];
    public RowsFrom RowsFrom { get; init; }
    public IReadOnlyList<string> Tables { get; init; } = [];
    public int Columns { get; init; }
    public int Parameters { get; init; }
    public int Formulas { get; init; }
    public int Groups { get; init; }
    public int Subreports { get; init; }
    public int CrossTabs { get; init; }
    public int Charts { get; init; }
    public bool Landscape { get; init; }
    public Size Size { get; init; }
    /// <summary>Reports that read and print almost the same things: one of them may be enough.</summary>
    public IReadOnlyList<string> Alike { get; init; } = [];
}

/// <summary>A report the code asks for that is not among the files.</summary>
public sealed record MissingReport(string Name, IReadOnlyList<Usage> UsedBy);

public sealed record SystemInventory(string Name, IReadOnlyList<FoundReport> Reports, IReadOnlyList<MissingReport> Missing)
{
    public IReadOnlyList<WrongFolder> WrongFolders { get; init; } = [];
    /// <summary>Whether the code talks to Oracle rather than to SQL Server, which writes its queries differently.</summary>
    public bool Oracle { get; init; }
    /// <summary>Every .rpt file, copies included.</summary>
    public int Files { get; init; }
    public int CodeFiles { get; init; }
    public IReadOnlyList<string> Kinds { get; init; } = [];
    public IReadOnlyList<string> CrystalVersions { get; init; } = [];
    /// <summary>Code that opens or shows reports through Crystal, which has to change when Crystal goes.</summary>
    public IReadOnlyList<string> CrystalCode { get; init; } = [];
    /// <summary>Code that puts a report's name together while running. An unused report may be one of those.</summary>
    public IReadOnlyList<Usage> BuiltNames { get; init; } = [];
    /// <summary>Folders and files that could not be opened, so nobody takes the count for complete.</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];
}

/// <summary>Finds every Crystal report in a system's source folder, and the code that prints it. Nothing is built or changed.</summary>
public static partial class SystemScan
{
    private static readonly HashSet<string> Code = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".vb", ".aspx", ".ascx", ".ashx", ".asmx", ".master", ".asp", ".js", ".sql", ".config", ".csproj", ".vbproj" };

    // Build output holds second copies of the same reports. "Bin" of a WebForms site does too.
    private static readonly HashSet<string> NotSource = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", "node_modules", "packages", ".git", ".svn", ".vs", "PrecompiledWeb" };

    private const int LargestCodeFile = 8 * 1024 * 1024;

    public static bool Wanted(string path) =>
        (path.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase) || Code.Contains(Path.GetExtension(path)))
        && !path.Split('/', '\\').SkipLast(1).Any(NotSource.Contains);

    public static SystemInventory Folder(string folder, Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        var skipped = new List<string>();
        return Files(new DirectoryInfo(folder).Name, Collect(folder, skipped, cancel), progress, cancel, skipped);
    }

    /// <summary>The reports and code under a folder, read only when asked for.</summary>
    public static IReadOnlyList<SourceFile> Collect(string folder, List<string> skipped, CancellationToken cancel = default)
    {
        if (!Directory.Exists(folder)) throw new ReportException($"There is no folder at “{folder}”.");
        var root = new DirectoryInfo(folder);
        var files = new List<SourceFile>();
        var waiting = new Stack<DirectoryInfo>([root]);
        while (waiting.TryPop(out var at))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in at.EnumerateFileSystemInfos())
                {
                    // A link can lead out of the folder, or back into it for ever.
                    if (entry.LinkTarget is not null) continue;
                    string path = Path.GetRelativePath(root.FullName, entry.FullName).Replace('\\', '/');
                    if (entry is DirectoryInfo inner) { if (!NotSource.Contains(inner.Name)) waiting.Push(inner); }
                    else if (Wanted(path)) files.Add(new SourceFile(path, () => File.ReadAllBytes(entry.FullName)));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped.Add(Path.GetRelativePath(root.FullName, at.FullName)); }
        }
        return files;
    }

    /// <summary>Whether every page that prints the report at <paramref name="path"/> fills it with rows.</summary>
    public static bool PagesSendRows(IReadOnlyList<SourceFile> files, string path, bool hasSubreports)
    {
        var reports = files.Select(f => f.Path).Where(IsReport).ToList();
        var code = new CodeReading(reports.Select(r => Path.GetFileNameWithoutExtension(r)).ToHashSet(StringComparer.OrdinalIgnoreCase));
        foreach (var file in files.Where(f => !IsReport(f.Path))) code.Read(file.Path, Decode(file.Read()));
        code.Resolve(reports);
        return code.PageSendsRows(code.UsesOf([path]), hasSubreports);
    }

    private static bool IsReport(string path) => path.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase);

    public static SystemInventory Files(string name, IReadOnlyList<SourceFile> files, Action<int, int>? progress = null, CancellationToken cancel = default, List<string>? skipped = null)
    {
        skipped ??= [];
        var reports = files.Where(f => f.Path.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var stems = reports.Select(r => Path.GetFileNameWithoutExtension(r.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var code = new CodeReading(stems);
        foreach (var (file, read) in ReadAhead(files.Except(reports)))
        {
            cancel.ThrowIfCancellationRequested();
            if (read is { Length: <= LargestCodeFile } bytes) code.Read(file.Path, Decode(bytes));
        }

        code.Resolve(reports.Select(r => r.Path).ToList());
        var unique = new List<(SourceFile File, byte[] Bytes, List<string> Copies)>();
        var byContent = new Dictionary<string, List<string>>();
        // Of identical files, the one the code opens stands for the rest, and a backup only when there is nothing else.
        foreach (var (file, read) in ReadAhead(reports.OrderByDescending(r => code.UsesOf([r.Path]).Count(u => !Backup(u.File))).ThenBy(r => Backup(r.Path)).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)))
        {
            if (read is not { } bytes) continue;
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            // Alike in content but not in name, the code can call for either.
            string key = hash + Path.GetFileName(file.Path).ToLowerInvariant();
            if (byContent.TryGetValue(key, out var copies)) { copies.Add(file.Path); continue; }
            byContent[key] = copies = [];
            unique.Add((file, bytes, copies));
        }
        unique.Sort((x, y) => StringComparer.OrdinalIgnoreCase.Compare(x.File.Path, y.File.Path));

        var found = new List<FoundReport>();
        var contents = new List<HashSet<string>>();
        foreach (var (file, bytes, copies) in unique)
        {
            cancel.ThrowIfCancellationRequested();
            var (described, content) = Describe(file.Path, bytes);
            contents.Add(content);
            var uses = code.UsesOf([file.Path, .. copies]);
            if (described.RowsFrom is RowsFrom.Database or RowsFrom.Command && code.PageSendsRows(uses, described.Subreports > 0)) described = described with { RowsFrom = RowsFrom.Page };
            found.Add(described with { Copies = copies, UsedBy = uses });
            progress?.Invoke(found.Count, unique.Count);
        }

        for (int i = 0; i < found.Count; i++)
            found[i] = found[i] with { Alike = Enumerable.Range(0, found.Count).Where(j => j != i && NearlySame(contents[i], contents[j])).Select(j => found[j].Path).ToList() };

        return new SystemInventory(name, found, code.Missing())
        {
            Files = reports.Count,
            CodeFiles = code.Files,
            Kinds = code.Kinds(),
            CrystalVersions = code.Versions.Order(StringComparer.Ordinal).ToList(),
            CrystalCode = code.CrystalCode,
            BuiltNames = code.BuiltNames,
            Skipped = skipped,
            WrongFolders = code.WrongFolders,
            Oracle = code.Oracle,
        };

        // A virus scanner looks at each file as it is opened, so thousands of them, one by one, take minutes.
        IEnumerable<(SourceFile File, byte[]? Bytes)> ReadAhead(IEnumerable<SourceFile> all)
        {
            foreach (var some in all.Chunk(64))
            {
                var read = new byte[]?[some.Length];
                Parallel.For(0, some.Length, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancel }, i =>
                {
                    try { read[i] = some[i].Read(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* told below, in order */ }
                });
                for (int i = 0; i < some.Length; i++)
                {
                    if (read[i] is null) skipped.Add(some[i].Path);
                    yield return (some[i], read[i]);
                }
            }
        }
    }

    private static bool Backup(string path) => path.Split('/').SkipLast(1).Any(p => BackupFolder().IsMatch(p));

    [GeneratedRegex(@"(?<![a-z])(bkp|bak|backup|old|archive|copy)(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex BackupFolder();

    // Two short lists can match by chance, so a report has to have some substance to be called alike.
    private static bool NearlySame(HashSet<string> a, HashSet<string> b)
    {
        if (Math.Min(a.Count, b.Count) < 8 || Math.Min(a.Count, b.Count) < 0.85 * Math.Max(a.Count, b.Count)) return false;
        int shared = a.Count(b.Contains);
        return shared >= 0.85 * (a.Count + b.Count - shared);
    }

    private static HashSet<string> Content(ReportDefinition report) =>
    [
        .. TableNeeds.Of(report).SelectMany(n => n.Columns.Select(c => $"column {n.Subreport}|{n.Name}.{c.Name}".ToLowerInvariant())),
        .. report.Fields.OfType<FormulaField>().Where(f => f.FormulaText.Trim().Length > 0).Select(f => "formula " + Spaces().Replace(f.FormulaText, "").ToLowerInvariant()),
        .. report.Sections.SelectMany(s => s.Objects).OfType<TextObject>().Where(t => t.Text.Trim().Length > 0).Select(t => "text " + Spaces().Replace(t.Text, "").ToLowerInvariant()),
    ];

    private static Size SizeOf(int columns, int formulas, int groups, int subreports, int crossTabs, int charts)
    {
        int weight = columns / 10 + formulas / 4 + groups + 3 * subreports + 3 * crossTabs + 2 * charts;
        return weight <= 4 ? Size.Small : weight <= 12 ? Size.Medium : Size.Large;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static (FoundReport Report, HashSet<string> Content) Describe(string path, byte[] bytes)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        try
        {
            var report = ReportRenderer.Parse(bytes);
            var needs = TableNeeds.Of(report);
            var objects = report.Sections.SelectMany(s => s.Objects).ToList();
            var cautions = ReportModel.Cautions(ReportRenderer.Parse(bytes));
            var readiness = cautions.Count == 0 ? Readiness.Ready : Readiness.Check;
            // Said without the password or the server's name: this list gets passed around.
            if (Sources(report).Any(s => StoredPassword().IsMatch($"{s.ServerName};{s.DatabaseName}")))
                cautions = [.. cautions, "A database password is stored inside this .rpt file. Anyone with the file can read it, so change that password."];
            var made = new FoundReport(path, name, readiness, cautions)
            {
                RowsFrom = SourceOf(report, needs),
                Tables = needs.Where(n => n.Subreport is null).Select(n => n.Name).ToList(),
                Columns = needs.Sum(n => n.Columns.Count),
                Parameters = report.Fields.OfType<ParameterField>().Count(),
                Formulas = report.Fields.OfType<FormulaField>().Count(f => f.FormulaText.Trim().Length > 0),
                Groups = report.Sections.Count(s => s.Type == SectionType.GroupHeader),
                Subreports = objects.OfType<SubreportObject>().Count(),
                CrossTabs = objects.OfType<CrossTabObject>().Count(),
                Charts = objects.OfType<ChartObject>().Count(),
                Landscape = report.Page.WidthTwips > report.Page.HeightTwips,
            };
            return (made with { Size = SizeOf(made.Columns, made.Formulas, made.Groups, made.Subreports, made.CrossTabs, made.Charts) }, Content(report));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return (new FoundReport(path, name, Readiness.Unreadable, [e is ReportException ? e.Message : "This report could not be converted: " + e.Message]), []);
        }
    }

    private static IEnumerable<DataSource> Sources(ReportDefinition report) =>
        report.DataSources.Concat(report.Sections.SelectMany(s => s.Objects).OfType<SubreportObject>().SelectMany(s => s.Report?.DataSources ?? []));

    // Strings are matched too, so that a “/*” inside one does not open a comment. Lines keep their numbers.
    private static string WithoutComments(string text) =>
        StringOrComment().Replace(text, m => m.Value[0] == '"' || m.Value.StartsWith("//") ? m.Value : new string('\n', m.Value.Count(c => c == '\n')));

    [GeneratedRegex("""
        "(?:\\.|[^"\\\r\n])*"|//[^\r\n]*|/\*[\s\S]*?\*/|<%--[\s\S]*?--%>|<!--[\s\S]*?-->
        """)]
    private static partial Regex StringOrComment();

    [GeneratedRegex(@"\b(password|pwd)\s*=\s*[^;\s]", RegexOptions.IgnoreCase)]
    private static partial Regex StoredPassword();

    private static RowsFrom SourceOf(ReportDefinition report, IReadOnlyList<NeededTable> needs)
    {
        if (needs.Count == 0) return RowsFrom.Nowhere;
        var sources = Sources(report).ToList();
        // One table of its own is enough for the report to need a connection.
        var own = sources.Where(s => s.Kind is not DataSourceKind.Dataset).ToList();
        if (sources.Count > 0 && own.Count == 0) return RowsFrom.Page;
        return own.Any(s => !string.IsNullOrWhiteSpace(s.SqlQuery) || s.Tables.Any(t => t.Name.Equals("Command", StringComparison.OrdinalIgnoreCase))) ? RowsFrom.Command : RowsFrom.Database;
    }

    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>What the code says about reports, one file at a time.</summary>
    private sealed class CodeReading(HashSet<string> stems)
    {
        /// <param name="Folder">The folder the code gives, without what leads up to it. Empty for the code file's own; null when it cannot be told.</param>
        private sealed record Mention(string Stem, string? Folder, string Asked, Usage Usage)
        {
            public IReadOnlyList<string> Reports { get; set; } = [];
        }

        private sealed record Page(string Stem, bool Prints, bool LoadsAnyReport, bool SendsRows, bool SendsToSubreports, HashSet<string> Words);

        private readonly List<Mention> _mentions = [];
        private readonly Dictionary<string, Page> _pages = [];
        private readonly HashSet<string> _kinds = [];
        private int _oracle, _sqlServer;

        public int Files { get; private set; }
        public HashSet<string> Versions { get; } = [];
        public List<string> CrystalCode { get; } = [];
        public List<Usage> BuiltNames { get; } = [];
        public List<WrongFolder> WrongFolders { get; } = [];
        public bool Oracle => _oracle > _sqlServer;

        public void Read(string path, string text)
        {
            Files++;
            string extension = Path.GetExtension(path).ToLowerInvariant();
            foreach (Match m in Version().Matches(text)) Versions.Add(m.Groups[1].Value);
            if (extension is ".aspx" or ".ascx" or ".master") _kinds.Add("ASP.NET WebForms");
            if (extension is ".csproj" or ".vbproj") { if (text.Contains("System.Windows.Forms")) _kinds.Add("Windows Forms"); return; }
            if (extension == ".config") return;

            // The class Visual Studio writes for a .rpt names that report, but nobody's code calls it by that.
            if (text.Contains("CrystalDecisions") && Wrapper().IsMatch(text)) return;
            if (extension != ".sql" && CrystalApi().IsMatch(text)) CrystalCode.Add(path);

            int number = 0;
            var live = new StringBuilder();
            bool builds = false;
            foreach (string raw in WithoutComments(text).Split('\n'))
            {
                number++;
                string line = raw.Trim();
                // Minified script and embedded data say nothing about reports.
                if (line.Length is 0 or > 2000 || line.StartsWith("//") || line.StartsWith('\'')) continue;
                live.Append(line).Append('\n');
                bool mentions = false;
                foreach (Match m in FileName().Matches(line))
                {
                    mentions = true;
                    string stem = m.Groups[1].Value.Trim();
                    var (folder, asked) = FolderOf(path, line, m);
                    _mentions.Add(new Mention(stem, folder, asked + stem + ".rpt", new Usage(path, number, Short(line))));
                }
                if (!mentions && line.Contains(".rpt\"", StringComparison.OrdinalIgnoreCase)) BuiltNames.Add(new Usage(path, number, Short(line)));
                foreach (Match m in Constructed().Matches(line))
                    foreach (string stem in stems.Where(s => ClassName(s).Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                    {
                        builds = true;
                            _mentions.Add(new Mention(stem, null, stem, new Usage(path, number, Short(line))));
                    }
            }

            string code = live.ToString();
            if (OracleApi().IsMatch(code)) _oracle++;
            if (SqlServerApi().IsMatch(code)) _sqlServer++;
            if (extension is not (".cs" or ".vb" or ".aspx" or ".ascx" or ".ashx")) return;
            bool loads = CrystalApi().IsMatch(code) && Loads().IsMatch(code);
            _pages[path] = new Page(Stem(path), Prints: loads || builds || ReportInMarkup().IsMatch(code), LoadsAnyReport: loads && LoadsVariable().IsMatch(code), SendsRows().IsMatch(code),
                SubreportRows().IsMatch(code), ReferredPage().Matches(code).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The folder a page asks for. “../” and “~/” lead to a place that depends on where the page
        /// runs, so only what comes after them is compared with where the reports are.
        /// </summary>
        private static (string? Folder, string Asked) FolderOf(string path, string line, Match name)
        {
            int start = line.LastIndexOfAny(['"', '\''], name.Index - 1 < 0 ? 0 : name.Index - 1) + 1;
            string asked = Slashes().Replace(line[start..name.Index], "/");
            string folder = LeadingUp().Replace(asked, "");
            // A drive, a server, an address or a name filled in while running says nothing about this folder.
            if (asked.StartsWith("//") || folder.Contains(':') || folder.Contains('{')) return (null, asked);
            if (folder.Length > 0) return (folder.Trim('/'), asked);
            bool beside = asked.Length == 0 && PageFile().IsMatch(path) && MapsPath().IsMatch(line[..start]);
            return (beside ? "" : null, asked);
        }

        /// <summary>Finds which file each place in the code means, once all the reports are known.</summary>
        public void Resolve(IReadOnlyList<string> reports)
        {
            var byStem = reports.ToLookup(r => Path.GetFileNameWithoutExtension(r), StringComparer.OrdinalIgnoreCase);
            foreach (var mention in _mentions)
            {
                var named = byStem[mention.Stem].ToList();
                if (named.Count == 0 || mention.Folder is null) { mention.Reports = named; continue; }
                string own = FolderName(mention.Usage.File);
                mention.Reports = named.Where(r => mention.Folder.Length == 0
                    ? FolderName(r).Equals(own, StringComparison.OrdinalIgnoreCase)
                    : $"/{FolderName(r)}".EndsWith("/" + mention.Folder, StringComparison.OrdinalIgnoreCase)).ToList();
                if (mention.Reports.Count == 0) WrongFolders.Add(new WrongFolder(mention.Stem, mention.Asked, named, mention.Usage));
            }

            static string FolderName(string path) => path.LastIndexOf('/') is >= 0 and var at ? path[..at] : "";
        }

        public IReadOnlyList<Usage> UsesOf(IReadOnlyCollection<string> paths) =>
            _mentions.Where(m => m.Reports.Any(paths.Contains)).Select(m => m.Usage).Distinct().ToList();

        /// <summary>
        /// Whether every page that prints a report fills it with rows, whatever connection the .rpt
        /// still has in it. The page may do that itself or leave it to the viewer it sends people to.
        /// </summary>
        public bool PageSendsRows(IReadOnlyList<Usage> uses, bool hasSubreports)
        {
            return uses.Count > 0 && uses.Select(u => u.File).Distinct().All(file =>
            {
                if (!_pages.TryGetValue(file, out var page)) return false;
                if (page.Prints) return Fills(page);
                var viewers = _pages.Values.Where(p => p.LoadsAnyReport).ToList();
                var named = viewers.Where(v => page.Words.Contains(v.Stem)).ToList();
                if (named.Count > 0) viewers = named;
                return viewers.Count > 0 && viewers.All(Fills);
            });

            // Rows given to the report itself do not reach its subreports.
            bool Fills(Page p) => p.SendsRows && (!hasSubreports || p.SendsToSubreports);
        }

        public IReadOnlyList<MissingReport> Missing() =>
            _mentions.Where(m => !stems.Contains(m.Stem)).GroupBy(m => m.Stem, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new MissingReport(g.Key, g.Select(m => m.Usage).ToList())).ToList();

        public IReadOnlyList<string> Kinds() => _kinds.Order(StringComparer.Ordinal).ToList();

        private static string Stem(string path) { string name = Path.GetFileName(path); return name.IndexOf('.') is > 0 and var at ? name[..at] : name; }
        private static string ClassName(string stem) => NotIdentifier().Replace(stem, "_");
        private static string Short(string line) => line.Length > 160 ? line[..160] + "…" : line;
    }

    [GeneratedRegex(@"[\\/]+")]
    private static partial Regex Slashes();

    [GeneratedRegex(@"^(?:~|\.{1,2})?/(?:\.{1,2}/)*")]
    private static partial Regex LeadingUp();

    [GeneratedRegex(@"\.(?:aspx|ascx|ashx)(?:\.(?:cs|vb))?$", RegexOptions.IgnoreCase)]
    private static partial Regex PageFile();

    [GeneratedRegex(@"\bMapPath\s*\(\s*@?[""']$", RegexOptions.IgnoreCase)]
    private static partial Regex MapsPath();

    [GeneratedRegex(@"\.Load\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex Loads();

    [GeneratedRegex(@"<\s*(?:\w+:)?Report\b[^>\r\n]*\bFileName\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex ReportInMarkup();

    // Given a variable, or a value of the session, it prints whatever report it is told to.
    [GeneratedRegex(@"\.Load\s*\((?![^\r\n]*\.rpt)", RegexOptions.IgnoreCase)]
    private static partial Regex LoadsVariable();

    [GeneratedRegex(@"\.SetDataSource\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex SendsRows();

    [GeneratedRegex(@"\bSubreports\s*[\[(][^\r\n]*\.SetDataSource\b|\bOpenSubreport\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex SubreportRows();

    [GeneratedRegex(@"\b(\w+)\.(?:aspx|ascx|ashx)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ReferredPage();

    [GeneratedRegex(@"\bOracle(?:Connection|Command|DataAdapter)\b|\bOracleClient\b|\bOracle\.(?:ManagedDataAccess|DataAccess)\b")]
    private static partial Regex OracleApi();

    [GeneratedRegex(@"\bSql(?:Connection|Command|DataAdapter)\b|\bSqlClient\b")]
    private static partial Regex SqlServerApi();

    // The last part of a path in quotes: "~\\Reports\\rptPaySlip.rpt" is rptPaySlip.
    [GeneratedRegex(@"(?<=[""'\\/])([^""'\\/<>|:*?]+)\.rpt(?=[""'])", RegexOptions.IgnoreCase)]
    private static partial Regex FileName();

    [GeneratedRegex(@"\bnew\s+(?:\w+\.)*(\w+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Constructed();

    [GeneratedRegex(@"class\s+\w+\s*:\s*(?:CrystalDecisions\.CrystalReports\.Engine\.)?ReportClass\b|Inherits\s+(?:CrystalDecisions\.CrystalReports\.Engine\.)?ReportClass\b")]
    private static partial Regex Wrapper();

    [GeneratedRegex(@"\bReportDocument\b|\bCrystalReportViewer\b|\bCrystalReportSource\b")]
    private static partial Regex CrystalApi();

    [GeneratedRegex(@"CrystalDecisions\.[\w.]+\s*,\s*Version=(\d+\.\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Version();

    [GeneratedRegex(@"\W")]
    private static partial Regex NotIdentifier();
}
