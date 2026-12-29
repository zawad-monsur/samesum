using System.Text;
using Samesum.Core.Data;
using Samesum.Core.Reports;
using Samesum.Core.Systems;

namespace Samesum.Tests;

/// <summary>What a scan says about where reports are and who fills them.</summary>
public class ScanTests
{
    private static SourceFile Text(string path, string text) => new(path, () => Encoding.UTF8.GetBytes(text));
    private static SystemInventory Scan(params SourceFile[] files) => SystemScan.Files("HR", files);

    [Theory]
    [InlineData("s[\"R\"] = \"../HR/Pay/rptSlip.rpt\";", true)]
    [InlineData("s[\"R\"] = \"~/HR/Pay/rptSlip.rpt\";", true)]
    [InlineData("s[\"R\"] = \"..\\\\Pay\\\\rptSlip.rpt\";", true)]
    [InlineData("s[\"R\"] = \"rptSlip.rpt\";", true)]
    [InlineData("s[\"R\"] = folder + \"/rptSlip.rpt\";", true)]
    [InlineData("s[\"R\"] = \"C:\\\\Live\\\\Else\\\\rptSlip.rpt\";", true)]
    [InlineData("s[\"R\"] = \"../HR/rptSlip.rpt\";", false)]
    [InlineData("s[\"R\"] = \"~/Pay2/rptSlip.rpt\";", false)]
    [InlineData("rd.Load(Server.MapPath(\"rptSlip.rpt\"));", false)]
    public void A_report_asked_for_in_a_folder_that_does_not_hold_it_is_not_in_use_there(string code, bool found)
    {
        var scan = Scan(Text("HR/Pay/rptSlip.rpt", "a"), Text("HR/Slip.aspx.cs", code));
        Assert.Equal(found ? 1 : 0, Assert.Single(scan.Reports).UsedBy.Count);
        Assert.Equal(found ? 0 : 1, scan.WrongFolders.Count);
        Assert.Empty(scan.Missing);
        if (!found) Assert.Equal(["HR/Pay/rptSlip.rpt"], scan.WrongFolders[0].FoundAt);
    }

    [Fact]
    public void Two_reports_of_one_name_are_each_used_by_the_page_beside_them()
    {
        var scan = Scan(Text("A/rpt.rpt", "one"), Text("B/rpt.rpt", "two"), Text("A/P.aspx.cs", "rd.Load(Server.MapPath(\"rpt.rpt\"));"), Text("B/Q.aspx.cs", "rd.Load(Server.MapPath(\"rpt.rpt\"));"));
        Assert.Equal(["A/P.aspx.cs", "B/Q.aspx.cs"], scan.Reports.Select(r => Assert.Single(r.UsedBy).File));
    }

    [Theory]
    [InlineData("BKP_HR/card.rpt", "HR/card.rpt", "HR/card.rpt")]
    [InlineData("HR/Old/card.rpt", "HR/card.rpt", "HR/card.rpt")]
    [InlineData("Backoffice/card.rpt", "HR/card.rpt", "Backoffice/card.rpt")]
    public void A_backup_does_not_stand_for_the_file_in_use(string first, string second, string main)
    {
        var report = Assert.Single(Scan(Text(first, "same"), Text(second, "same")).Reports);
        Assert.Equal(main, report.Path);
        Assert.Equal(main == first ? second : first, Assert.Single(report.Copies));
    }

    [Fact]
    public void Of_two_copies_the_one_the_code_opens_comes_first()
    {
        var report = Assert.Single(Scan(Text("A/card.rpt", "same"), Text("Z/card.rpt", "same"), Text("Z/P.aspx.cs", "rd.Load(Server.MapPath(\"card.rpt\"));")).Reports);
        Assert.Equal("Z/card.rpt", report.Path);
    }

    [Theory]
    [InlineData("OracleConnection c;", true)]
    [InlineData("SqlConnection c;", false)]
    [InlineData("// OracleConnection c;", false)]
    public void The_database_the_code_talks_to_is_told_apart(string code, bool oracle) => Assert.Equal(oracle, Scan(Text("Data.cs", code)).Oracle);

    [Fact]
    public void A_query_is_written_the_way_its_database_wants()
    {
        var need = new NeededTable(null, "HR.PAY", [new("BASIC", "Currency")]);
        Assert.Equal("SELECT [BASIC]\nFROM [HR].[PAY]", need.SqlFor(oracle: false));
        Assert.Equal("SELECT \"BASIC\"\nFROM \"HR\".\"PAY\"", need.SqlFor(oracle: true));
    }

    private const string Viewer = "ReportDocument rd = new ReportDocument();\nrd.Load(Server.MapPath(Session[\"R\"].ToString()));\n";
    private const string Sends = "rd.SetDataSource(rows.Tables[0]);\n";
    private const string Asks = "Session[\"R\"] = \"~/r.rpt\";\nResponse.Redirect(\"View.aspx\");";

    /// <summary>The connection still saved in a .rpt says nothing once the page hands it rows.</summary>
    [Theory]
    [InlineData(Asks, Viewer + Sends, true)]
    [InlineData(Asks, Viewer, false)]
    [InlineData(Asks, Viewer + "// " + Sends, false)]
    [InlineData("ReportDocument rd;\nrd.Load(Server.MapPath(\"~/r.rpt\"));\n" + Sends, Viewer, true)]
    [InlineData("ReportDocument rd;\nrd.Load(Server.MapPath(\"~/r.rpt\"));", Viewer + Sends, false)]
    [InlineData("<CR:CrystalReportSource runat=\"server\"><Report FileName=\"~/r.rpt\" />", Viewer + Sends, false)]
    public void Who_fetches_the_rows_is_read_from_the_code(string page, string viewer, bool sends) =>
        Assert.Equal(sends, SystemScan.PagesSendRows([Text("r.rpt", ""), Text("Pay.aspx.cs", page), Text("View.aspx.cs", viewer)], "r.rpt", hasSubreports: false));

    [Fact]
    public void Rows_for_the_report_alone_leave_its_subreports_to_the_database()
    {
        SourceFile[] files = [Text("r.rpt", ""), Text("Pay.aspx.cs", Asks), Text("View.aspx.cs", Viewer + Sends)];
        Assert.False(SystemScan.PagesSendRows(files, "r.rpt", hasSubreports: true));
        files[2] = Text("View.aspx.cs", Viewer + Sends + "rd.Subreports[0].SetDataSource(rows.Tables[1]);");
        Assert.True(SystemScan.PagesSendRows(files, "r.rpt", hasSubreports: true));
    }

    [Fact]
    public void One_page_that_leaves_it_to_the_report_is_enough_to_need_the_database() =>
        Assert.False(SystemScan.PagesSendRows([Text("r.rpt", ""), Text("Pay.aspx.cs", Asks), Text("View.aspx.cs", Viewer + Sends),
            Text("Other.aspx.cs", "ReportDocument rd;\nrd.Load(Server.MapPath(\"~/r.rpt\"));")], "r.rpt", hasSubreports: false));

    [Fact]
    public void A_file_that_cannot_be_opened_is_named_and_the_rest_is_still_read()
    {
        var files = Enumerable.Range(0, 200).Select(i => Text($"P{i}.aspx.cs", $"s = \"Gone{i}.rpt\";")).ToList();
        files[70] = new SourceFile("P70.aspx.cs", () => throw new UnauthorizedAccessException());
        var scan = SystemScan.Files("HR", files);
        Assert.Equal(["P70.aspx.cs"], scan.Skipped);
        Assert.Equal((199, 199), (scan.CodeFiles, scan.Missing.Count));
    }

    [Fact]
    public void The_page_to_hand_on_names_the_wrong_folder()
    {
        string html = InventoryPage.Html(Scan(Text("HR/Pay/rptSlip.rpt", "a"), Text("P.aspx.cs", "s = \"../Else/rptSlip.rpt\";")));
        Assert.Contains("Looked for in the wrong folder", html);
        Assert.Contains("../Else/rptSlip.rpt", html);
    }
}
