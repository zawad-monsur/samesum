using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Samesum.Core.Data;
using Samesum.Core.Reports;

namespace Samesum.Core.Systems;

/// <param name="Path">The .rpt's place in the system it came from.</param>
/// <param name="Sha256">The original's fingerprint, to prove it is still the file that was backed up.</param>
/// <param name="UseNew">Off until a person turns it on: the system goes on printing the old report.</param>
public sealed record PackagedReport(string Name, string Path, string Sha256, RowsFrom RowsFrom, Outcome Outcome, IReadOnlyList<string> Notes, bool UseNew = false);

public sealed record PackageManifest(string System, DateTime Created, Design Design, IReadOnlyList<PackagedReport> Reports);

/// <summary>
/// Writes a converted system to a zip: the untouched originals, the converted reports, a preview of
/// each and the queries they need. The system itself is only ever read.
/// </summary>
public static class Package
{
    public const string ManifestFile = "samesum-package.json";
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    /// <summary>Writes each report as it is converted, so a large system never stands in memory whole.</summary>
    public static async Task<PackageManifest> CreateAsync(Stream into, SystemInventory system, IReadOnlyList<FoundReport> chosen, Func<string, byte[]> read, Design design,
        Action<ConvertedReport>? done = null, CancellationToken cancel = default)
    {
        using var zip = new ZipArchive(into, ZipArchiveMode.Create, leaveOpen: true);
        var results = new List<ConvertedReport>();
        var packaged = new List<PackagedReport>();
        foreach (var report in chosen)
        {
            cancel.ThrowIfCancellationRequested();
            byte[] original = read(report.Path);
            // The backup comes first: it is there even for a report that does not convert.
            Write($"originals/{report.Path}", original);
            var (result, rdl, microsoft, preview) = await Converter.ConvertAsync(report.Path, original, design, cancel);
            if (rdl is not null)
            {
                await Unpack(rdl, $"converted/{result.Path}");
                await Unpack(microsoft!, $"power-bi/{result.Path}");
                Write($"previews/{result.Path}.pdf", preview!);
                if (report.RowsFrom is RowsFrom.Database or RowsFrom.Command)
                    foreach (var need in TableNeeds.Of(ReportRenderer.Parse(original)))
                        Write(QueryFile(report.Path, need), Encoding.UTF8.GetBytes(Query(report.RowsFrom, need, system.Oracle)));
            }
            results.Add(result);
            packaged.Add(new PackagedReport(report.Name, report.Path, Hash(original), report.RowsFrom, result.Outcome, result.Notes));
            done?.Invoke(result);
        }
        var manifest = new PackageManifest(system.Name, DateTime.UtcNow, design, packaged);
        Write("conversion-list.csv", Converter.List(results));
        Write("inventory.html", Encoding.UTF8.GetBytes(InventoryPage.Html(system)));
        Write("START-HERE.txt", Resource("START-HERE.txt"));
        Write(ManifestFile, JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
        return manifest;

        async Task Unpack(byte[] from, string folder)
        {
            using var inner = new ZipArchive(new MemoryStream(from));
            foreach (var entry in inner.Entries)
            {
                using var source = entry.Open();
                using var to = zip.CreateEntry($"{folder}/{entry.Name}").Open();
                await source.CopyToAsync(to, cancel);
            }
        }

        void Write(string name, byte[] bytes)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(bytes);
        }
    }

    private static string Query(RowsFrom from, NeededTable need, bool oracle) =>
        $"-- Rows for “{need.Name}”{(need.Subreport is null ? "" : $" in the subreport “{need.Subreport}”")}.\n"
        + (from == RowsFrom.Command
            ? "-- The old report had its own SQL typed in, which cannot be read from the file. Copy it from Crystal\n-- (Database Expert, Edit Command) over the query below.\n"
            : oracle ? "-- If the old report called a stored procedure, take the query out of it and put it here.\n"
            : "-- If the old report called a stored procedure, call it here instead: EXEC the_procedure @Month, @Year\n")
        + (oracle ? "-- Written for Oracle. samesum can only query SQL Server, so run this yourself and load the rows as CSV or Excel.\n-- A report parameter called Month is :Month here.\n"
            : "-- A report parameter called Month is @Month here.\n") + need.SqlFor(oracle) + "\n";

    public static string QueryFile(string path, NeededTable need) =>
        $"queries/{Path.ChangeExtension(path, null)}/{string.Join("_", $"{(need.Subreport is null ? "" : need.Subreport + ".")}{need.Name}".Split('/', '\\', ':', '*', '?', '"', '<', '>', '|'))}.sql";

    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static byte[] Resource(string name)
    {
        using var stream = typeof(Package).Assembly.GetManifestResourceStream(name)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
