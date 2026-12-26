using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.RptEngine;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Samesum.Core.Compare;
using Samesum.Core.Data;
using Samesum.Core.Reports;
using Samesum.Core.Systems;

namespace Samesum.App;

internal static class Server
{
    private const int MaxOpenReports = 30;
    private const long MaxUpload = 60 * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, (ReportProject Project, DateTime Opened)> Open = new();

    public static async Task<int> RunAsync(string[] args, bool window = false, int usualPort = 5210, Action<WebApplication>? extend = null)
    {
        // wwwroot is found beside the program, so it runs from any folder.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
        // Client reports and connection strings pass through here, so only this machine can reach it.
        // A window of its own can take any free port. An address someone types or a page calls has to stay the same.
        int port = window ? 0 : builder.Configuration.GetValue("port", usualPort);
        builder.WebHost.ConfigureKestrel(k => { if (port == 0) k.Listen(System.Net.IPAddress.Loopback, 0); else k.ListenLocalhost(port); k.Limits.MaxRequestBodySize = MaxUpload; });
        builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = MaxUpload);
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            o.SerializerOptions.PropertyNameCaseInsensitive = true;
        });
        builder.Services.AddProblemDetails();

        var app = builder.Build();
        app.UseExceptionHandler(error => error.Run(async http =>
        {
            var e = http.Features.Get<IExceptionHandlerFeature>()?.Error;
            var (status, detail) = e switch
            {
                ReportException => (422, e.Message),
                BadHttpRequestException bad => (bad.StatusCode, bad.StatusCode == 413 ? "That file is larger than 60 MB." : "The request could not be read."),
                _ => (500, "This report could not be processed. The details are in the console window samesum runs in."),
            };
            await Results.Problem(detail, statusCode: status).ExecuteAsync(http);
        }));

        // A web page open in the same browser must not be able to drive this one: neither by
        // posting to it (the Origin check) nor by pointing its own name at 127.0.0.1 (the Host check).
        app.Use(async (http, next) =>
        {
            bool local = http.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]";
            string? origin = http.Request.Headers.Origin;
            bool own = string.IsNullOrEmpty(origin) || origin == $"{http.Request.Scheme}://{http.Request.Host}";
            if (!local || !own) { http.Response.StatusCode = 403; return; }
            http.Response.Headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; font-src 'self' data:; worker-src 'self' blob:; frame-ancestors 'none'";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await next();
        });
        app.UseDefaultFiles();
        app.UseStaticFiles();
        Map(app.MapGroup("/api"));
        Systems.Map(app.MapGroup("/api/systems"));
        if (extend is null) app.MapGet("/api/live", () => Results.Ok(new { running = false }));
        else extend(app);

        await app.StartAsync();
        string address = app.Urls.First().Replace("[::1]", "localhost");
        if (window && Window.Open(address) is { } closed) { await closed; await app.StopAsync(); return 0; }
        Console.WriteLine($"samesum is open at {address}. Press Ctrl+C to stop it.");
        await app.WaitForShutdownAsync();
        return 0;
    }

    private static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/reports", async (IFormFile file) => Add(ReportProject.FromFile(file.FileName, await Bytes(file)))).DisableAntiforgery();
        api.MapPost("/reports/sample", () => Add(ReportProject.Sample()));

        api.MapPost("/reports/{id}/data/files", async (string id, HttpRequest request, CancellationToken cancel) =>
        {
            var project = Find(id);
            var form = await request.ReadFormAsync(cancel);
            var needs = TableNeeds.Of(project.Original());
            var typed = project.ReadParameters(Json<Dictionary<string, string>>(form["parameters"]) ?? []);
            // Only a parameter was changed.
            if (form.Files.Count == 0 && project.Data.Parameters.Count > 0) { project.Use(typed); return Describe(id, project); }
            var tables = new List<(NeededTable, DataTable)>();
            // Each file is posted under the key of the table it holds.
            foreach (var need in needs)
            {
                var file = form.Files[Key(need)] ?? throw new ReportException($"Choose a file for “{need.Name}”.");
                tables.Add((need, TableNeeds.Fit(need, DataSources.FromFile(file.FileName, await Bytes(file)))));
            }
            project.Use(ReportData.Of(tables, typed));
            return Describe(id, project);
        }).DisableAntiforgery();

        api.MapPost("/reports/{id}/data/sql", async (string id, SqlRequest body, CancellationToken cancel) =>
        {
            var project = Find(id);
            var parameters = project.ReadParameters(body.Parameters ?? []);
            var tables = new List<(NeededTable, DataTable)>();
            foreach (var need in TableNeeds.Of(project.Original()))
            {
                string sql = body.Queries.GetValueOrDefault(Key(need)) is { Length: > 0 } q ? q : throw new ReportException($"Write a query for “{need.Name}”.");
                tables.Add((need, TableNeeds.Fit(need, await DataSources.FromSqlServerAsync(body.ConnectionString, sql, parameters, cancel))));
            }
            project.Use(ReportData.Of(tables, parameters));
            return Describe(id, project);
        });

        api.MapPost("/reports/{id}/render", async (string id, Design design, CancellationToken cancel) =>
        {
            var project = Find(id);
            var built = project.Build(design);
            var cautions = ReportModel.Cautions(built.Report);
            var layout = Layout(built);
            // Anything but the plain conversion is checked against it, so a restyle or an edit
            // that changes a figure is seen at once.
            if (design is { Style: Style.Same, Edits: null or { IsEmpty: true } })
            {
                var plain = await project.RenderAsync(design, ExportFormat.Pdf, cancel);
                return Results.Ok(new { pdf = plain.Bytes, warnings = cautions.Concat(plain.Warnings), check = (Comparison?)null, layout });
            }
            var (now, _, check) = await project.CheckAsync(design, null, new CompareOptions { IgnoreClock = true }, cancel);
            return Results.Ok(new { pdf = now.Bytes, warnings = cautions.Concat(now.Warnings), check = (Comparison?)check, layout });
        });

        api.MapPost("/reports/{id}/check", async (string id, HttpRequest request, CancellationToken cancel) =>
        {
            var project = Find(id);
            var form = await request.ReadFormAsync(cancel);
            var old = form.Files["old"] ?? throw new ReportException("Choose the old report's output first.");
            byte[] bytes = await Bytes(old);
            var (now, oldBytes, result) = await project.CheckAsync(Json<Design>(form["design"]) ?? new Design(), (old.FileName, bytes),
                new CompareOptions { IgnoreClock = form["ignoreClock"] == "true" }, cancel);
            return Results.Ok(new { result, oldPdf = PdfOrNull(oldBytes), newPdf = PdfOrNull(now.Bytes) });
        }).DisableAntiforgery();

        api.MapPost("/compare", async (IFormFile old, IFormFile @new, [Microsoft.AspNetCore.Mvc.FromForm] bool? ignoreClock) =>
        {
            byte[] a = await Bytes(old), b = await Bytes(@new);
            var result = Comparer.Compare(DocumentReader.Read(old.FileName, a), DocumentReader.Read(@new.FileName, b), new CompareOptions { IgnoreClock = ignoreClock == true });
            return Results.Ok(new { result, oldPdf = PdfOrNull(a), newPdf = PdfOrNull(b) });
        }).DisableAntiforgery();

        api.MapPost("/reports/{id}/export/{format}", async (string id, string format, Design design, CancellationToken cancel) =>
        {
            var project = Find(id);
            string name = string.Concat(project.Name.Split(Path.GetInvalidFileNameChars()));
            if (format == "microsoft") return Results.File(ReportRenderer.ToRdlZip(project.Build(design).Report, name, microsoft: true), "application/zip", name + ".power-bi.zip");
            if (format == "rdl") return Results.File(ReportRenderer.ToRdlZip(project.Build(design).Report, name), "application/zip", name + ".rdl.zip");
            var output = await project.RenderAsync(design, format switch
            {
                "pdf" => ExportFormat.Pdf,
                "xlsx" => ExportFormat.Excel,
                "csv" => ExportFormat.Csv,
                _ => throw new ReportException($"There is no “{format}” export."),
            }, cancel);
            return Results.File(output.Bytes, output.MediaType, $"{name}.{output.Extension}");
        });
    }

    private sealed record SqlRequest(string ConnectionString, Dictionary<string, string> Queries, Dictionary<string, string>? Parameters);

    internal static IResult Add(ReportProject project)
    {
        string id = Guid.NewGuid().ToString("N");
        Open[id] = (project, DateTime.UtcNow);
        foreach (var stale in Open.OrderByDescending(o => o.Value.Opened).Skip(MaxOpenReports)) Open.TryRemove(stale.Key, out _);
        return Describe(id, project);
    }

    private static ReportProject Find(string id) => Open.TryGetValue(id, out var open)
        ? open.Project
        : throw new ReportException("This report is no longer open. Open the file again.");

    private static IResult Describe(string id, ReportProject project)
    {
        var built = project.Build(new Design());
        var report = built.Report;
        return Results.Ok(new
        {
            id,
            project.Name,
            project.HasSampleData,
            layout = Layout(built),
            formulas = report.Fields.OfType<FormulaField>().Where(f => f.FormulaText.Trim().Length > 0).Select(f => new { f.Name, text = f.FormulaText }),
            parameters = report.Fields.OfType<ParameterField>().Select(p => new { p.Name, type = p.DataType, prompt = p.PromptText, value = Text(project.Data.Parameters.GetValueOrDefault(p.Name)) }),
            tables = TableNeeds.Of(report).Select(n => new { key = Key(n), n.Name, n.Subreport, columns = n.Columns, sql = n.SuggestedSql }),
        });

        static string Text(object? v) => v switch { null => "", DateTime d => d.ToString("yyyy-MM-dd"), _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)! };
    }

    /// <summary>Where everything stands in a design, for the builder.</summary>
    private static object Layout(BuiltReport built) => new
    {
        page = new { width = built.Report.Page.WidthTwips, left = built.Report.Page.LeftMarginTwips, right = built.Report.Page.RightMarginTwips },
        sections = built.Report.Sections.Select((s, i) => new { id = $"s{i}", type = s.Type.ToString(), level = s.GroupLevel, height = s.HeightTwips, hidden = s.Suppress && s.SuppressFormula is null }),
        objects = built.Report.Sections.SelectMany(s => s.Objects).Where(built.Ids.ContainsKey).Select(o => (Id: built.Ids[o], Object: o)).Select(o => new
        {
            o.Id,
            sectionId = o.Id[..o.Id.IndexOf('o')],
            o.Object.Name,
            kind = o.Object.GetType().Name.Replace("Object", ""),
            text = o.Object switch
            {
                TextObject t => t.Text,
                FieldObject f => (f.SummaryFunction is { } fn ? $"{fn} of " : "") + (f.TableName.Length > 0 ? f.TableName + "." : "") + f.FieldName,
                SubreportObject s => "Subreport: " + s.SubreportName,
                _ => "",
            },
            o.Object.Bounds.Left, o.Object.Bounds.Top, o.Object.Bounds.Width, o.Object.Bounds.Height,
            o.Object.Format.FontSize, o.Object.Format.Bold, o.Object.Format.Italic,
            color = o.Object.Format.ForeColor,
            align = o.Object.Format.HAlign.ToString().ToLowerInvariant(),
            hiddenWhen = o.Object.SuppressFormula,
        }),
    };

    private static string Key(NeededTable n) => n.Subreport is null ? n.Name : $"{n.Subreport}|{n.Name}";

    private static byte[]? PdfOrNull(byte[] bytes) => bytes.AsSpan().StartsWith("%PDF"u8) ? bytes : null;

    internal static T? Json<T>(string? text)
    {
        if (string.IsNullOrEmpty(text)) return default;
        try { return JsonSerializer.Deserialize<T>(text, JsonForm); }
        catch (JsonException) { throw new ReportException("The request could not be read."); }
    }

    private static readonly JsonSerializerOptions JsonForm = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    internal static async Task<byte[]> Bytes(IFormFile file)
    {
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer);
        return buffer.ToArray();
    }
}
