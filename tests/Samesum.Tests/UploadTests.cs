using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Samesum.App;

namespace Samesum.Tests;

public class UploadTests
{
    /// <summary>What the “Choose the project folder” button sends, through a real server.</summary>
    [Fact]
    public async Task A_folder_with_thousands_of_files_arrives_whole()
    {
        const int pages = 5000;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        Systems.Map(app.MapGroup("/api/systems"));
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var paths = Enumerable.Range(0, pages).Select(i => $"Pages/Page{i}.aspx.cs").Append("Reports/Stock.rpt").ToList();
        using var form = new MultipartFormDataContent { { new StringContent("Shop"), "name" }, { new StringContent(JsonSerializer.Serialize(paths)), "paths" } };
        // The last page is the one that uses the report, so losing the end would show.
        for (int i = 0; i < paths.Count; i++)
            form.Add(new StringContent(i == pages - 1 ? "report.Load(Server.MapPath(\"~/Reports/Stock.rpt\"));" : "// nothing"), "files", Path.GetFileName(paths[i]));

        var response = await client.PostAsync("/api/systems/files", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var job = await response.Content.ReadFromJsonAsync<JsonElement>();
        string id = job.GetProperty("id").GetString()!;
        for (int i = 0; i < 300 && job.GetProperty("state").GetString() != "idle"; i++)
        {
            await Task.Delay(100);
            job = await client.GetFromJsonAsync<JsonElement>($"/api/systems/{id}");
        }

        Assert.Equal("idle", job.GetProperty("state").GetString());
        var report = Assert.Single(job.GetProperty("found").GetProperty("reports").EnumerateArray());
        Assert.Equal("Reports/Stock.rpt", report.GetProperty("path").GetString());
        Assert.Equal($"Pages/Page{pages - 1}.aspx.cs", Assert.Single(report.GetProperty("usedBy").EnumerateArray()).GetProperty("file").GetString());
    }
}
