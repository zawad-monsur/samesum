using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http.Features;
using Samesum.Core.Reports;
using Samesum.Core.Systems;

namespace Samesum.App;

/// <summary>Scanning a whole system and packaging it. Both take minutes on a large one, so they run on and are asked about.</summary>
internal static class Systems
{
    private const long LargestSystem = 1024L * 1024 * 1024;
    private const int MaxOpen = 3;
    private static readonly ConcurrentDictionary<string, Job> Jobs = new();

    private sealed class Job(string name) : IDisposable
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string Name { get; } = name;
        public DateTime Opened { get; } = DateTime.UtcNow;
        public CancellationTokenSource Stop { get; } = new();
        public Dictionary<string, Func<byte[]>> Files { get; set; } = [];
        public SystemInventory? Found { get; set; }
        /// <summary>“scanning”, “converting” or “idle”.</summary>
        public string State { get; set; } = "scanning";
        public int Done { get; set; }
        public int Total { get; set; }
        public string? Error { get; set; }
        public ConcurrentQueue<ConvertedReport> Results { get; set; } = new();
        public string? Zip { get; set; }

        public void Dispose()
        {
            Stop.Cancel();
            if (Zip is { } file) try { File.Delete(file); } catch (IOException) { /* being downloaded; the temp folder is cleared some day */ }
        }

        public void Run(Func<Task> work) => _ = Task.Run(async () =>
        {
            try { await work(); }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Error = e is ReportException ? e.Message : "This could not be finished. The details are in the console window samesum runs in.";
                if (e is not ReportException) Console.Error.WriteLine(e);
            }
            State = "idle";
        });
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/folder", (FolderRequest body) =>
        {
            string folder = body.Path.Trim().Trim('"');
            if (!Directory.Exists(folder)) throw new ReportException($"There is no folder at “{folder}”.");
            return Start(new DirectoryInfo(folder).Name, skipped => SystemScan.Collect(folder, skipped));
        });

        // Files chosen in the browser. They go no further than this process.
        api.MapPost("/files", async (HttpContext http) =>
        {
            http.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = LargestSystem;
            IFormCollection form;
            // Every file counts as a value, and a real system has far more than the usual 1,024.
            try { form = await http.Request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = LargestSystem, ValueLengthLimit = 64 * 1024 * 1024, ValueCountLimit = int.MaxValue }, http.RequestAborted); }
            catch (BadHttpRequestException e) when (e.StatusCode == 413) { throw new ReportException("The reports and code in that folder come to more than 1 GB. Paste its path instead: then nothing has to be copied."); }
            string[] paths = Server.Json<string[]>(form["paths"]) ?? [];
            if (paths.Length != form.Files.Count) throw new ReportException("Not every file arrived. Choose the folder again.");
            var files = new List<SourceFile>();
            foreach (var (path, file) in paths.Zip(form.Files))
            {
                byte[] bytes = await Server.Bytes(file);
                files.Add(new SourceFile(Tidy(path), () => bytes));
            }
            return Start(form["name"].FirstOrDefault() is { Length: > 0 } name ? name : "System", _ => files);
        }).DisableAntiforgery();

        api.MapGet("/{id}", (string id) => Tell(Find(id)));

        api.MapPost("/{id}/convert", (string id, ConvertRequest body) =>
        {
            var job = Find(id);
            var found = job.Found ?? throw new ReportException("The scan is not finished yet.");
            var wanted = body.Reports.ToHashSet();
            var chosen = found.Reports.Where(r => wanted.Contains(r.Path)).ToList();
            if (chosen.Count == 0) throw new ReportException("Choose at least one report.");
            lock (job)
            {
                if (job.State != "idle") throw new ReportException("This system is still being worked on.");
                (job.State, job.Done, job.Total, job.Error, job.Results) = ("converting", 0, chosen.Count, null, new());
            }
            job.Run(async () =>
            {
                string file = Path.Combine(Path.GetTempPath(), $"samesum-{job.Id}-{Guid.NewGuid():N}.zip");
                await using (var zip = new FileStream(file, FileMode.CreateNew))
                    await Package.CreateAsync(zip, found, chosen, p => job.Files[p](), body.Design, r => { job.Results.Enqueue(r); job.Done++; }, job.Stop.Token);
                string? before = job.Zip;
                job.Zip = file;
                if (before is not null) File.Delete(before);
            });
            return Tell(job);
        });

        api.MapPost("/{id}/open", (string id, OpenRequest body) =>
        {
            var job = Find(id);
            return Server.Add(ReportProject.FromFile(body.Path, (job.Files.GetValueOrDefault(body.Path) ?? throw new ReportException("That report is not in this system."))()));
        });

        api.MapGet("/{id}/inventory.html", (string id) => Results.File(System.Text.Encoding.UTF8.GetBytes(InventoryPage.Html(Find(id).Found ?? throw new ReportException("The scan is not finished yet."))),
            "text/html; charset=utf-8", $"{Safe(Find(id).Name)} reports.html"));
        api.MapGet("/{id}/package.zip", (string id) => Results.File(Find(id).Zip ?? throw new ReportException("Nothing has been converted yet."), "application/zip", $"{Safe(Find(id).Name)} converted.zip"));
        api.MapDelete("/{id}", (string id) => { if (Jobs.TryRemove(id, out var job)) job.Dispose(); return Results.NoContent(); });
    }

    private sealed record FolderRequest(string Path);
    private sealed record OpenRequest(string Path);
    private sealed record ConvertRequest(List<string> Reports, Design Design);

    private static IResult Start(string name, Func<List<string>, IReadOnlyList<SourceFile>> collect)
    {
        var job = new Job(name);
        Jobs[job.Id] = job;
        foreach (var old in Jobs.Values.OrderByDescending(j => j.Opened).Skip(MaxOpen))
            if (Jobs.TryRemove(old.Id, out var gone)) gone.Dispose();
        job.Run(() =>
        {
            var skipped = new List<string>();
            var files = collect(skipped);
            job.Files = files.Where(f => f.Path.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)).DistinctBy(f => f.Path).ToDictionary(f => f.Path, f => f.Read);
            job.Found = SystemScan.Files(name, files, (done, total) => (job.Done, job.Total) = (done, total), job.Stop.Token, skipped);
            return Task.CompletedTask;
        });
        return Tell(job);
    }

    private static Job Find(string id) => Jobs.GetValueOrDefault(id) ?? throw new ReportException("This system is no longer open. Scan it again.");

    private static IResult Tell(Job job) => Results.Ok(new { job.Id, job.Name, job.State, job.Done, job.Total, job.Error, found = job.Found, results = job.Results.ToArray(), ready = job.Zip is not null });

    // The path becomes a file name in a zip someone unpacks.
    private static string Tidy(string path) => string.Join('/', path.Split('/', '\\').Where(p => p is not ("" or "." or "..")));
    private static string Safe(string name) => string.Concat(name.Split(Path.GetInvalidFileNameChars()));
}
