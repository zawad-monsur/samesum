using System.Data;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.RptEngine;
using OpenMcdf;
using Samesum.Core.Compare;
using Samesum.Core.Data;
using Samesum.Core.Reports;

namespace Samesum.Tests;

/// <summary>What printing real reports with SAP's own engine showed samesum to do differently.</summary>
public class LikeCrystalTests
{
    private static readonly string[] Columns = ["Id", "Branch"];

    private static ReportDefinition Report(params Section[] sections) => new()
    {
        Page = new PageLayout { WidthTwips = 12240, HeightTwips = 15840, LeftMarginTwips = 720, RightMarginTwips = 720, TopMarginTwips = 720, BottomMarginTwips = 720 },
        DataSources = [new DataSource { Name = "Staff", Kind = DataSourceKind.OleDb, Tables = [new TableDefinition { Name = "Staff", Alias = "Staff",
            Columns = [.. Columns.Select(c => new ColumnDefinition { Name = c, DataType = "String" })] }] }],
        Fields = [.. Columns.Select(c => new DatabaseField { Name = c, TableName = "Staff", ColumnName = c, DataType = "String" })],
        Sections = [.. sections],
    };

    private static FieldObject Field(string column, int left, int top = 0) => new() { Name = column + left, TableName = "Staff", FieldName = column, Bounds = new(left, top, 2000, 240) };

    private static TextObject Text(string text, int left, int top = 0) => new() { Name = text, Text = text, Bounds = new(left, top, 2000, 240) };

    private static ReportData Rows(params (string Id, string Branch)[] rows)
    {
        var table = new DataTable("Staff");
        foreach (string c in Columns) table.Columns.Add(c, typeof(string));
        foreach (var (id, branch) in rows) table.Rows.Add(id, branch);
        return new ReportData { Tables = { ["Staff"] = table } };
    }

    private static async Task<(Document Printed, IReadOnlyList<string> Warnings)> Print(ReportDefinition report, ReportData data)
    {
        var printed = await ReportRenderer.RenderAsync(report, data, ExportFormat.Pdf);
        return (DocumentReader.Read("x.pdf", printed.Bytes), printed.Warnings);
    }

    [Fact]
    public async Task A_column_past_the_edge_of_the_paper_still_prints_and_is_reported()
    {
        ReportDefinition Wide() => Report(new Section { Type = SectionType.Details, HeightTwips = 300, Objects = [Field("Id", 0), Field("Branch", 13000)] });
        var (printed, warnings) = await Print(Wide(), Rows(("7001", "Dhaka")));
        Assert.Contains(printed.Lines, l => l.Text.Contains("7001") && l.Text.Contains("Dhaka"));
        Assert.Contains(warnings, w => w.Contains("“Branch”") && w.Contains("right edge"));
        Assert.Contains(ReportModel.Cautions(Wide()), w => w.Contains("right edge"));
        Assert.DoesNotContain(ReportModel.Cautions(SampleReport.Create()), w => w.Contains("right edge"));
    }

    [Theory]
    [InlineData(GroupSortOrder.Ascending, "Alpha")]
    [InlineData(GroupSortOrder.Descending, "Zulu")]
    [InlineData(GroupSortOrder.OriginalOrder, "Mike")]
    public async Task A_field_in_the_report_header_shows_the_first_row_as_sorted(GroupSortOrder order, string first)
    {
        var report = Report(
            new Section { Type = SectionType.ReportHeader, HeightTwips = 300, Objects = [Text("First:", 0), Field("Branch", 2200)] },
            new Section { Type = SectionType.GroupHeader, GroupLevel = 0, HeightTwips = 300, Objects = [Field("Branch", 0)] },
            new Section { Type = SectionType.Details, HeightTwips = 300, Objects = [Field("Id", 0)] });
        report.Groups.Add(new GroupDefinition { Level = 0, TableName = "Staff", FieldName = "Branch", SortOrder = order });
        var (printed, _) = await Print(report, Rows(("1", "Mike"), ("2", "Zulu"), ("3", "Alpha"), ("4", "Mike")));
        Assert.Contains(printed.Lines, l => l.Text == "First: " + first);
        Assert.Equal(["1", "4"], printed.Lines.Select(l => l.Text).Where(t => t is "1" or "4"));
    }

    [Fact]
    public async Task Blank_rows_take_their_height_so_a_form_repeats_on_the_next_page()
    {
        var report = Report(
            new Section { Type = SectionType.PageHeader, HeightTwips = 10000, Objects = [Text("Slip for", 0), Field("Id", 2200)] },
            new Section { Type = SectionType.Details, HeightTwips = 1000 });
        var (printed, _) = await Print(report, Rows([.. Enumerable.Range(1, 6).Select(i => ($"70{i}", "x"))]));
        var slips = printed.Lines.Where(l => l.Text.StartsWith("Slip for")).Select(l => l.Text).ToList();
        Assert.Equal(["Slip for 701", "Slip for 705"], slips);
    }

    [Fact]
    public async Task A_frame_from_the_report_header_into_the_page_header_does_not_push_it_down()
    {
        ReportDefinition Form(bool framed)
        {
            var header = new Section { Type = SectionType.PageHeader, HeightTwips = 6000, Objects = [Text("Below", 0, 100)] };
            var top = new Section { Type = SectionType.ReportHeader, HeightTwips = 1000, Objects = [Text("Above", 0, 100), Field("Id", 5000, 100)] };
            if (framed) top.Objects.Add(new BoxObject { Name = "Frame", Bounds = new(0, 50, 9000, 5950), EndSection = header, EndBottomTwips = 5000, Format = new ObjectFormat { BorderLeft = 1, BorderRight = 1, BorderTop = 1, BorderBottom = 1, BorderWidthTwips = 20 } });
            return Report(header, top, new Section { Type = SectionType.Details, HeightTwips = 300 });
        }
        var data = Rows(("7001", "x"));
        double plain = Bottom(await ReportRenderer.RenderAsync(Form(false), data, ExportFormat.Pdf)), framed = Bottom(await ReportRenderer.RenderAsync(Form(true), data, ExportFormat.Pdf));
        Assert.Equal(plain, framed, 1.0);

        static double Bottom(RenderedReport printed)
        {
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(printed.Bytes);
            return pdf.GetPage(1).GetWords().Single(w => w.Text == "Below").BoundingBox.Bottom;
        }
    }

    [Fact]
    public async Task Hidden_text_is_not_printed()
    {
        // In two pieces, at the end of a form whose rows are blank: only then did it print.
        var hidden = Text("Head office: 1 High Street", 0);
        hidden.Runs = [new TextRun("Head office: ", "Arial", 8, true, false, false), new TextRun("1 High Street", "Arial", 8, false, false, false)];
        hidden.SuppressOverride = true;
        var (printed, _) = await Print(Report(
            new Section { Type = SectionType.PageHeader, HeightTwips = 1000, Objects = [Text("Slip for", 0), Field("Id", 2200)] },
            new Section { Type = SectionType.Details, HeightTwips = 300 },
            new Section { Type = SectionType.ReportFooter, HeightTwips = 600, Objects = [hidden] }), Rows(("7001", "x")));
        Assert.DoesNotContain(printed.Lines, l => l.Text.Contains("office"));
    }

    [Fact]
    public async Task A_subreport_that_grows_does_not_print_over_the_next_one()
    {
        Section Part(string name) => new()
        {
            Type = SectionType.Details, HeightTwips = 1195,
            Objects = [new SubreportObject { Name = name, SubreportName = name, Bounds = new(0, 320, 9000, 720), Report = Report(new Section { Type = SectionType.Details, HeightTwips = 1120, Objects = [Text(name, 0), Field("Id", 2200)] }) }],
        };
        // The main report reads nothing itself and starts with a blank section: only then did it happen.
        var report = Report(new Section { Type = SectionType.ReportHeader, HeightTwips = 220 }, new Section { Type = SectionType.PageHeader, HeightTwips = 172 },
            new Section { Type = SectionType.Details, HeightTwips = 220 }, Part("One"), Part("Two"));
        report.DataSources.Clear();
        report.Fields.Clear();
        var data = new ReportData();
        foreach (string name in new[] { "One", "Two" }) data.Subreports[name] = Rows([.. Enumerable.Range(1, 4).Select(i => ($"7{i:00}", "x"))]).Tables;
        var (printed, _) = await Print(report, data);
        var order = printed.Lines.Select(l => l.Text).ToList();
        Assert.Equal([.. Enumerable.Range(1, 4).Select(i => $"One 7{i:00}"), .. Enumerable.Range(1, 4).Select(i => $"Two 7{i:00}")], order);
    }

    [Fact]
    public async Task Two_subreports_too_tall_for_one_page_start_on_their_own()
    {
        Section Part(string name, int foot) => new()
        {
            Type = SectionType.Details, HeightTwips = 880, KeepTogether = true,
            Objects = [new SubreportObject { Name = name, SubreportName = name, Bounds = new(0, 120, 9000, 720), Report = Report(
                new Section { Type = SectionType.Details, HeightTwips = 300, Objects = [Text(name, 0)] }, new Section { Type = SectionType.ReportFooter, HeightTwips = foot, Objects = [Text("end", 0)] }) }],
        };
        async Task<int> PageOfTwo(int foot)
        {
            var report = Report(Part("One", 4000), Part("Two", foot));
            report.DataSources.Clear();
            report.Fields.Clear();
            var data = new ReportData();
            foreach (string name in new[] { "One", "Two" }) data.Subreports[name] = Rows(("1", "x")).Tables;
            using var pdf = UglyToad.PdfPig.PdfDocument.Open((await ReportRenderer.RenderAsync(report, data, ExportFormat.Pdf)).Bytes);
            return pdf.GetPages().First(p => p.GetWords().Any(w => w.Text == "Two")).Number;
        }
        Assert.Equal(1, await PageOfTwo(2000));
        Assert.Equal(2, await PageOfTwo(11000));
    }

    [Fact]
    public void A_chart_in_the_file_that_was_not_read_is_reported()
    {
        var file = new MemoryStream();
        using (var root = RootStorage.Create(file, OpenMcdf.Version.V3, StorageModeFlags.LeaveOpen))
        {
            root.CreateStream("Contents");
            root.CreateStream("CHART 130l");
            var sub = root.CreateStorage("Subdocument 1");
            sub.CreateStream("CHART 354l");
        }
        var report = ChartCount.Remember(Report(new Section { Type = SectionType.Details, HeightTwips = 300, Objects = [Field("Id", 0)] }), file.ToArray());
        Assert.Contains(ReportModel.Cautions(report), c => c.StartsWith("2 charts") && c.Contains("missing"));
        Assert.DoesNotContain(ReportModel.Cautions(SampleReport.Create()), c => c.Contains("cannot be read"));
    }

    [Fact]
    public void A_column_filed_under_a_table_the_report_does_not_read_goes_back_to_its_own()
    {
        var report = Report(new Section { Type = SectionType.Details, HeightTwips = 300, Objects = [Field("Id", 0)] });
        report.Fields.OfType<DatabaseField>().First(f => f.ColumnName == "Branch").TableName = "Elsewhere";
        var need = Assert.Single(TableNeeds.Of(ReportRenderer.OwnTables(report)));
        Assert.Equal(Columns, need.Columns.Select(c => c.Name));
    }

    private static int Pages(byte[] pdf) => DocumentReader.Read("x.pdf", pdf, mayBeEmpty: true).Pages.Count;

    private static async Task<int> PageCount(ReportDefinition report, ReportData data) => Pages((await ReportRenderer.RenderAsync(report, data, ExportFormat.Pdf)).Bytes);

    /// <summary>The page has room for 14400: nine rows of 1500 with nothing else, eight under an empty page header of 2000.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(2000, 2)]
    public async Task An_empty_page_header_takes_its_height(int header, int pages) => Assert.Equal(pages, await PageCount(Report(
        new Section { Type = SectionType.PageHeader, HeightTwips = header },
        new Section { Type = SectionType.Details, HeightTwips = 1500, Objects = [Field("Id", 0)] }), Rows([.. Enumerable.Range(1, 9).Select(i => ($"70{i}", "x"))])));

    [Theory]
    [InlineData(300, 1)]
    [InlineData(3000, 2)]
    public async Task An_empty_report_footer_that_does_not_fit_starts_a_page(int footer, int pages) => Assert.Equal(pages, await PageCount(Report(
        new Section { Type = SectionType.Details, HeightTwips = 1500, Objects = [Field("Id", 0)] },
        new Section { Type = SectionType.ReportFooter, HeightTwips = footer }), Rows([.. Enumerable.Range(1, 8).Select(i => ($"70{i}", "x"))])));

    [Fact]
    public async Task A_row_taller_than_the_page_goes_on_over_the_end() => Assert.Equal(4, await PageCount(Report(
        new Section { Type = SectionType.Details, HeightTwips = 16000, Objects = [Field("Id", 0)] }), Rows(("701", "x"), ("702", "x"))));

    [Fact]
    public async Task A_report_header_that_leaves_no_room_for_the_page_header_has_a_page_to_itself()
    {
        var (printed, _) = await Print(Report(
            new Section { Type = SectionType.ReportHeader, HeightTwips = 13500, Objects = [Text("Cover", 0)] },
            new Section { Type = SectionType.PageHeader, HeightTwips = 2000, Objects = [Text("Heading", 0)] },
            new Section { Type = SectionType.Details, HeightTwips = 300, Objects = [Field("Id", 0)] }), Rows(("701", "x")));
        Assert.Equal(2, printed.Lines.Single(l => l.Text == "701").Page);
    }
}
