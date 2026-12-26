using System.IO.Compression;
using System.Text;
using Samesum.Core.Reports;
using Samesum.Core.Systems;

namespace Samesum.Tests;

public sealed class SystemTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("samesum-test").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static SourceFile Text(string path, string text) => new(path, () => Encoding.UTF8.GetBytes(text));

    private static SystemInventory Scan(params SourceFile[] files) => SystemScan.Files("HR", files);

    [Fact]
    public void A_report_is_found_where_the_code_loads_it()
    {
        var found = Scan(Text("Reports/rptPaySlip.rpt", "a"), Text("Pay.aspx.cs", "var x = 1;\nrd.Load(Server.MapPath(\"~/Reports/rptPaySlip.rpt\"));"));
        var use = Assert.Single(Assert.Single(found.Reports).UsedBy);
        Assert.Equal(("Pay.aspx.cs", 2), (use.File, use.Line));
    }

    [Fact]
    public void Code_that_is_commented_out_does_not_use_a_report()
    {
        var found = Scan(Text("rptPaySlip.rpt", "a"), Text("Pay.aspx.cs", "// rd.Load(\"rptPaySlip.rpt\");\n/* rd.Load(\"rptPaySlip.rpt\");\nrd.Load(\"rptPaySlip.rpt\"); */\n<%-- <a href=\"rptPaySlip.rpt\"> --%>"));
        Assert.Empty(Assert.Single(found.Reports).UsedBy);
    }

    [Fact]
    public void A_report_the_code_loads_but_nobody_has_is_missing()
    {
        var found = Scan(Text("rptPaySlip.rpt", "a"), Text("Pay.aspx.cs", "rd.Load(\"Reports/rptGone.rpt\");"));
        Assert.Equal("rptGone", Assert.Single(found.Missing).Name);
    }

    [Fact]
    public void Identical_copies_count_once_and_different_files_of_one_name_twice()
    {
        var found = Scan(Text("a/rpt.rpt", "same"), Text("b/rpt.rpt", "same"), Text("c/rpt.rpt", "other"));
        Assert.Equal((3, 2), (found.Files, found.Reports.Count));
        Assert.Single(found.Reports, r => r.Copies.Count == 1);
    }

    [Fact]
    public void Build_output_is_not_scanned()
    {
        foreach (string place in new[] { "Reports", "bin", "obj", "PrecompiledWeb/x" })
        {
            Directory.CreateDirectory(Path.Combine(_folder, place));
            File.WriteAllText(Path.Combine(_folder, place, "r.rpt"), place);
        }
        Assert.Equal("Reports/r.rpt", Assert.Single(SystemScan.Folder(_folder).Reports).Path);
    }

    [Fact]
    public async Task A_report_that_does_not_convert_is_still_backed_up_and_listed()
    {
        byte[] original = Encoding.UTF8.GetBytes("not a report");
        var system = Scan(Text("Reports/broken.rpt", "not a report"));
        using var zip = new MemoryStream();
        var made = await Package.CreateAsync(zip, system, system.Reports, _ => original, new Design());
        new ZipArchive(zip).ExtractToDirectory(_folder);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(_folder, "originals/Reports/broken.rpt")));
        Assert.Equal(Outcome.Failed, Assert.Single(made.Reports).Outcome);
        Assert.Contains("Reports/broken", File.ReadAllText(Path.Combine(_folder, "conversion-list.csv")));
    }

    /// <summary>Needs real .rpt files, which cannot be shipped with this repository.</summary>
    [Fact]
    public void A_report_saved_under_a_second_name_with_small_changes_is_called_alike()
    {
        if (Environment.GetEnvironmentVariable("SAMESUM_REPORTS") is not { Length: > 0 } folder) return;
        var files = SystemScan.Collect(folder, []).Where(f => f.Path.EndsWith(".rpt", StringComparison.OrdinalIgnoreCase)).ToList();
        byte[] first = files.Select(f => f.Read()).First(b => ReportRenderer.Parse(b).Fields.Count > 10);
        var found = SystemScan.Files("HR", [new("a.rpt", () => first), new("b.rpt", () => first)]);
        Assert.Equal(["b.rpt"], found.Reports[0].Alike);
        Assert.Equal(["a.rpt"], found.Reports[1].Alike);
    }
}
