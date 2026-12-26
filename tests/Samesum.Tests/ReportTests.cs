using System.Data;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.RptEngine;
using Samesum.Core.Compare;
using Samesum.Core.Data;
using Samesum.Core.Reports;

namespace Samesum.Tests;

public class ReportTests
{
    private static readonly Design Plain = new();
    private static readonly Design Beautiful = new(Style.Beautified);

    private static async Task<Document> Read(ReportProject project, Design design) =>
        DocumentReader.Read("x.pdf", (await project.RenderAsync(design, ExportFormat.Pdf)).Bytes);

    private static ReportData Changed(Action<DataTable> change)
    {
        var data = SampleReport.Data();
        change(data.Tables["Orders"]);
        return data;
    }

    [Fact]
    public async Task The_totals_printed_are_the_totals_of_the_rows()
    {
        var project = ReportProject.Sample();
        decimal net = project.Data.Tables["Orders"].Rows.Cast<DataRow>()
            .Sum(r => (int)r["Qty"] * (decimal)r["UnitPrice"] * (1 - (int)r["Discount"] / 100m));
        var lines = (await Read(project, Plain)).Lines;
        var grand = Assert.Single(lines, l => l.Text.StartsWith("Grand total"));
        Assert.Equal(Math.Round(net, 2, MidpointRounding.AwayFromZero), grand.Tokens[^1].Value);
        Assert.Equal(4, lines.Count(l => l.Text.StartsWith("Subtotal")));
        Assert.Contains(lines, l => l.Text.Contains("(")); // the credit note
    }

    [Theory]
    [InlineData("#1F5F5B")]
    [InlineData("#FFD400")]
    [InlineData("#000000")]
    public async Task Beautify_prints_the_same_figures(string accent)
    {
        var (_, _, check) = await ReportProject.Sample().CheckAsync(Beautiful with { Accent = accent }, null, new CompareOptions { IgnoreClock = true });
        Assert.True(check.Verdict == Verdict.Same, check.Summary + string.Join("\n", check.Differences));
        Assert.True(check.NumbersMatched > 200);
        Assert.Superset(new HashSet<string> { "Order", "Qty", "Unit price", "Net amount" }, check.Totals.Select(t => t.Label).ToHashSet());
    }

    [Fact]
    public void Beautify_changes_the_look()
    {
        var styled = ReportProject.Sample().Build(Beautiful).Report;
        var header = styled.Sections.First(s => s.Type == SectionType.PageHeader);
        Assert.Contains(header.Objects.OfType<BoxObject>(), b => b.Format.BackColor == Theme.Default.Accent);
        var qty = header.Objects.Single(o => o.Name == "QtyHeading");
        Assert.Equal(HorizontalAlignment.Right, qty.Format.HAlign);
        Assert.False(qty.Format.Underline);
        Assert.NotNull(styled.Sections.First(s => s.Type == SectionType.Details).BackColorFormula);
    }

    [Theory]
    [InlineData("one price", true)]
    [InlineData("a dropped order", true)]
    [InlineData("two customers", false)]
    public async Task A_wrong_row_in_the_old_report_is_found_in_the_new_design(string what, bool different)
    {
        var project = ReportProject.Sample();
        var other = ReportProject.Sample();
        other.Use(Changed(t =>
        {
            if (what == "one price") t.Rows[30]["UnitPrice"] = (decimal)t.Rows[30]["UnitPrice"] + 0.01m;
            if (what == "a dropped order") t.Rows.RemoveAt(30);
            if (what == "two customers") t.Rows[30]["Customer"] = "Someone Else";
        }));
        byte[] old = (await other.RenderAsync(Plain, ExportFormat.Pdf)).Bytes;
        var (_, _, check) = await project.CheckAsync(Beautiful, ("old.pdf", old), new CompareOptions { IgnoreClock = true });
        Assert.Equal(different ? Verdict.Different : Verdict.Review, check.Verdict);
        // The order, its region's subtotal and the grand total, and nothing else.
        if (what == "one price") Assert.Equal(4, check.Differences.Count);
    }

    [Fact]
    public async Task Rows_alike_on_every_page_are_not_taken_for_a_page_header()
    {
        var project = ReportProject.Sample();
        DataTable Same(int rows)
        {
            var t = SampleReport.Data().Tables["Orders"];
            for (int i = 0; i < t.Rows.Count; i++) t.Rows[i].ItemArray = t.Rows[0].ItemArray;
            while (t.Rows.Count < rows) t.Rows.Add(t.Rows[0].ItemArray);
            return t;
        }
        project.Use(new ReportData { Tables = { ["Orders"] = Same(200) } });
        byte[] full = (await project.RenderAsync(Plain, ExportFormat.Pdf)).Bytes;
        project.Use(new ReportData { Tables = { ["Orders"] = Same(199) } });
        var (_, _, check) = await project.CheckAsync(Plain, ("old.pdf", full), new CompareOptions { IgnoreClock = true });
        Assert.Equal(Verdict.Different, check.Verdict);
        Assert.Contains(check.Differences, d => d.Kind == DifferenceKind.Missing);
    }

    [Fact]
    public async Task Edits_in_the_builder_show_and_an_edit_that_hides_a_figure_is_reported()
    {
        var project = ReportProject.Sample();
        var ids = ReportEditor.Objects(project.Original()).ToDictionary(o => o.Object.Name, o => o.Id);
        string section = ids["Title"][..ids["Title"].IndexOf('o')];
        var edits = new ReportEdits
        {
            Objects = [new ObjectEdit(ids["Title"]) { Text = "Quarterly sales", Color = "#AA0000" }, new ObjectEdit(ids["Qty1"]) { Hidden = true }],
            Added = [new NewText(section, "Internal use only", 6500, 0, 3000, 240, 10, true)],
        };
        var (now, _, check) = await project.CheckAsync(new Design(Style.Beautified, Edits: edits), null, new CompareOptions { IgnoreClock = true });
        string text = string.Join("\n", DocumentReader.Read("x.pdf", now.Bytes).Lines.Select(l => l.Text));
        Assert.Contains("Quarterly sales", text);
        Assert.Contains("Internal use only", text);
        Assert.Equal(Verdict.Different, check.Verdict);
        // Each of the 60 quantities, as a figure gone from its line or as a line that has no equal.
        Assert.Equal(60, check.Differences.Count(d => d.Line.StartsWith('5') && (d.Kind is DifferenceKind.Number or DifferenceKind.Missing)));
        Assert.Equal("#AA0000", project.Build(new Design(Style.Beautified, Edits: edits)).Report.Sections[0].Objects.Single(o => o.Name == "Title").Format.ForeColor);
    }

    [Fact]
    public async Task A_changed_formula_changes_the_totals_and_is_reported()
    {
        var design = new Design(Edits: new ReportEdits { Formulas = { ["Net"] = "{Orders.Qty} * {Orders.UnitPrice}" } });
        var (_, _, check) = await ReportProject.Sample().CheckAsync(design, null, new CompareOptions());
        Assert.Equal(Verdict.Different, check.Verdict);
        Assert.Contains(check.Totals, t => t.Gap > 0);
    }

    public static TheoryData<TableStyle, RowSpacing, bool, bool> Arrangements()
    {
        var all = new TheoryData<TableStyle, RowSpacing, bool, bool>();
        foreach (var table in Enum.GetValues<TableStyle>())
            foreach (var rows in Enum.GetValues<RowSpacing>())
                foreach (bool fit in new[] { true, false })
                    foreach (bool landscape in new[] { true, false }) all.Add(table, rows, fit, landscape);
        return all;
    }

    [Theory, MemberData(nameof(Arrangements))]
    public async Task Every_layout_prints_the_same_figures(TableStyle table, RowSpacing rows, bool fit, bool landscape)
    {
        var (_, _, check) = await ReportProject.Sample().CheckAsync(Beautiful with { Layout = new Arrangement(table, rows, fit, landscape) }, null, new CompareOptions { IgnoreClock = true });
        Assert.True(check.Verdict == Verdict.Same, check.Summary + string.Join("\n", check.Differences));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fitted_columns_fill_the_page_line_up_and_are_never_narrower(bool landscape)
    {
        var before = SampleReport.Create();
        var (after, notes) = Beautifier.Apply(SampleReport.Create(), Theme.Default, new Arrangement(Landscape: landscape));
        Assert.Empty(notes);
        ReportObject Find(ReportDefinition r, string name) => r.Sections.SelectMany(s => s.Objects).Single(o => o.Name == name);
        int page = after.Page.WidthTwips - after.Page.LeftMarginTwips - after.Page.RightMarginTwips;
        int end = 0;
        foreach (string name in new[] { "OrderNo", "OrderDate", "Customer", "Product", "Qty", "UnitPrice", "Net" })
        {
            var (cell, heading) = (Find(after, name + "1").Bounds, Find(after, name + "Heading").Bounds);
            Assert.True(cell.Width >= Find(before, name + "1").Bounds.Width, name);
            Assert.True(cell.Left > end, name);
            Assert.Equal((cell.Left, cell.Width), (heading.Left, heading.Width));
            end = cell.Left + cell.Width;
        }
        Assert.InRange(end, page - 120, page);
        foreach (string total in new[] { "Subtotal", "GrandTotal" }) Assert.Equal(end, Find(after, total).Bounds.Left + Find(after, total).Bounds.Width);
    }

    [Fact]
    public void Columns_that_do_not_fit_stay_put_and_the_person_is_told()
    {
        var report = SampleReport.Create();
        var customer = report.Sections.SelectMany(s => s.Objects).Single(o => o.Name == "Customer1");
        customer.Bounds = customer.Bounds with { Width = 9000 };
        var (after, notes) = Beautifier.Apply(report, Theme.Default);
        Assert.Contains("do not fit", Assert.Single(notes));
        Assert.Equal(2500, after.Sections.SelectMany(s => s.Objects).Single(o => o.Name == "Customer1").Bounds.Left);
    }

    [Fact]
    public void A_move_belongs_to_the_design_it_was_made_in()
    {
        var project = ReportProject.Sample();
        string id = ReportEditor.Objects(project.Original()).Single(o => o.Object.Name == "Qty1").Id;
        var edits = new ReportEdits { Objects = [new ObjectEdit(id) { Only = Style.Beautified, Left = 7000 }] };
        int Left(Style style) => project.Build(new Design(style, Edits: edits)).Report.Sections.SelectMany(s => s.Objects).Single(o => o.Name == "Qty1").Bounds.Left;
        Assert.Equal(7000, Left(Style.Beautified));
        Assert.Equal(7200, Left(Style.Same));
    }

    [Theory]
    [InlineData("03/04/2026,25/04/2026", "2026-04-03")]
    [InlineData("03/04/2026,04/25/2026", "2026-03-04")]
    [InlineData("2026-04-03", "2026-04-03")]
    [InlineData("03/04/2026", null)]
    [InlineData("25/04/2026,04/25/2026", null)]
    public void A_date_is_never_guessed(string dates, string? first)
    {
        var need = new NeededTable(null, "T", [new("D", "DateTime")]);
        var source = DataSources.FromFile("a.csv", System.Text.Encoding.UTF8.GetBytes("D\n" + dates.Replace(",", "\n") + "\n"));
        if (first is null) Assert.Throws<ReportException>(() => TableNeeds.Fit(need, source));
        else Assert.Equal(DateTime.Parse(first), TableNeeds.Fit(need, source).Rows[0]["D"]);
    }

    [Fact]
    public void Empty_rows_at_the_end_of_a_file_do_not_print()
    {
        var need = new NeededTable(null, "T", [new("Q", "Int32"), new("N", "String")]);
        Assert.Equal(2, TableNeeds.Fit(need, DataSources.FromFile("a.csv", "Q,N\n1,a\n2,b\n,\n,\n"u8.ToArray())).Rows.Count);
    }

    [Fact]
    public void Tables_ask_for_the_columns_they_are_linked_on()
    {
        var report = SampleReport.Create();
        report.TableLinks.Add(new TableLink { SourceTable = "Orders", SourceColumn = "CustomerId", TargetTable = "Customers", TargetColumn = "Id" });
        var needs = TableNeeds.Of(report);
        Assert.Contains(needs.Single(n => n.Name == "Orders").Columns, c => c.Name == "CustomerId");
        Assert.Contains(needs.Single(n => n.Name == "Customers").Columns, c => c.Name == "Id");
    }

    [Fact]
    public async Task Tables_that_never_match_are_reported_and_not_just_printed_empty()
    {
        var report = SampleReport.Create();
        report.TableLinks.Add(new TableLink { SourceTable = "Orders", SourceColumn = "OrderNo", TargetTable = "Notes", TargetColumn = "OrderNo" });
        report.Fields.Add(new DatabaseField { Name = "OrderNo", TableName = "Notes", ColumnName = "OrderNo", DataType = "Int32" });
        var data = SampleReport.Data();
        var notes = new DataTable("Notes");
        notes.Columns.Add("OrderNo", typeof(int));
        notes.Rows.Add(-1);
        data.Tables["Notes"] = notes;
        var rendered = await ReportRenderer.RenderAsync(report, data, ExportFormat.Pdf);
        Assert.Contains(rendered.Warnings, w => w.Contains("none of them match"));
    }

    [Fact]
    public void Values_that_do_not_fit_are_refused_with_their_row()
    {
        var need = new NeededTable(null, "Orders", [new("Qty", "Int32"), new("Price", "Currency")]);
        DataTable Rows(string qty, string price) { var t = new DataTable(); t.Columns.Add("qty"); t.Columns.Add("price"); t.Rows.Add("1", "2.50"); t.Rows.Add(qty, price); return t; }
        Assert.Equal(2, TableNeeds.Fit(need, Rows("3", "4.75")).Rows.Count);
        Assert.Contains("row 2", Assert.Throws<ReportException>(() => TableNeeds.Fit(need, Rows("2.5", "1"))).Message);
        Assert.Contains("“1,5”", Assert.Throws<ReportException>(() => TableNeeds.Fit(need, Rows("1", "1,5"))).Message);
        Assert.Contains("“Price”", Assert.Throws<ReportException>(() => TableNeeds.Fit(need, DataSources.FromFile("a.csv", "Qty\n1\n"u8.ToArray()))).Message);
    }

    [Fact]
    public void A_file_that_is_no_report_is_refused() =>
        Assert.Throws<ReportException>(() => ReportProject.FromFile("a.rpt", "not a report"u8.ToArray()));

    [Fact]
    public void The_rdl_is_well_formed_and_holds_no_connection()
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(ReportRenderer.ToRdlZip(ReportProject.Sample().Build(Beautiful).Report, "sales")));
        using var stream = Assert.Single(zip.Entries).Open();
        var xml = System.Xml.Linq.XDocument.Load(stream);
        Assert.All(xml.Descendants().Where(e => e.Name.LocalName == "ConnectString"), e => Assert.Equal("", e.Value));
    }

    /// <summary>Microsoft refuses a whole report over one element or function it does not know.</summary>
    [Theory]
    [InlineData(Style.Same)]
    [InlineData(Style.Beautified)]
    public void The_power_bi_export_leaves_out_what_only_the_other_engine_knows(Style style)
    {
        var project = ReportProject.Sample();
        var edits = new ReportEdits { Formulas = { ["Net"] = "Round({Orders.Qty} * {Orders.UnitPrice}, 2) + Truncate(1.29, 1)" } };
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(ReportRenderer.ToRdlZip(project.Build(new Design(style, Edits: edits)).Report, "sales", microsoft: true)));
        using var stream = zip.GetEntry("sales.rdl")!.Open();
        var xml = System.Xml.Linq.XDocument.Load(stream);
        Assert.DoesNotContain(xml.Descendants(), e => e.Name.LocalName is "Custom" or "CornerRadius" or "SubreportStartsPage");
        Assert.DoesNotContain(xml.Root!.Elements(), e => e.Name.LocalName == "Name");
        Assert.All(xml.Descendants().Where(e => e.Name.LocalName == "ZIndex"), e => Assert.True((int)e >= 0));
        string formulas = string.Join("\n", xml.Descendants().Where(e => !e.HasElements && e.Value.StartsWith('=')).Select(e => e.Value));
        Assert.Contains("Code.CutOff(1.29, 1)", formulas);
        Assert.DoesNotMatch(@"(?<!Code\.)\bFix\([^()]*,", formulas);
        Assert.Contains("Public Function CutOff", Assert.Single(xml.Descendants(), e => e.Name.LocalName == "Code").Value);
        Assert.Contains("AS [Orders.Qty]", xml.Descendants().Single(e => e.Name.LocalName == "CommandText").Value);
        var names = xml.Descendants().Where(e => e.Parent?.Name.LocalName == "ReportItems").Select(e => (string?)e.Attribute("Name")).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.NotNull(zip.GetEntry("READ-ME.txt"));
    }

    /// <summary>Lines and boxes in a row do not grow with it, so the row has to be tall enough from the start.</summary>
    [Fact]
    public void A_row_with_lines_in_it_has_room_for_the_longest_value()
    {
        var short_ = Row("Bolt");
        var long_ = Row("A hexagonal steel bolt with a coarse thread, washer and self-locking nut, zinc plated");
        Assert.True(long_.HeightTwips > short_.HeightTwips);
        Assert.All(long_.Objects.OfType<LineObject>().Where(l => l.Bounds.Width < 30), l => Assert.True(l.Bounds.Height > short_.HeightTwips));

        static Section Row(string product)
        {
            var project = ReportProject.Sample();
            var data = Changed(rows => { foreach (DataRow r in rows.Rows) r["Product"] = "Bolt"; rows.Rows[3]["Product"] = product; });
            project.Use(data);
            var report = project.Original();
            foreach (var o in report.Sections.SelectMany(s => s.Objects).OfType<FieldObject>().Where(f => f.FieldName == "Product")) o.Format = o.Format with { CanGrow = true };
            return Beautifier.Apply(report, Theme.Default, new Arrangement(TableStyle.Grid), data.Tables).Report.Sections.First(s => s.Type == SectionType.Details);
        }
    }

    /// <summary>
    /// On a page, cells are also matched by where they stand. That must not let a wrong figure by,
    /// in either design, whichever cell it is in.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task No_damaged_figure_on_a_page_passes(int seed)
    {
        var random = new Random(seed);
        var right = await Read(ReportProject.Sample(), Plain);
        for (int trial = 0; trial < 12; trial++)
        {
            string what = "";
            var wrong = ReportProject.Sample();
            wrong.Use(Changed(rows =>
            {
                int at = random.Next(rows.Rows.Count), other = random.Next(rows.Rows.Count);
                string column = random.Next(2) == 0 ? "Qty" : "UnitPrice";
                if (random.Next(2) == 0 && !Equals(rows.Rows[at][column], rows.Rows[other][column]))
                {
                    what = $"{column} of rows {at} and {other} swapped";
                    (rows.Rows[at][column], rows.Rows[other][column]) = (rows.Rows[other][column], rows.Rows[at][column]);
                    return;
                }
                what = $"{column} of row {at} one higher";
                rows.Rows[at][column] = column == "Qty" ? (int)rows.Rows[at][column] + 1 : (decimal)rows.Rows[at][column] + 1;
            }));
            var design = trial % 2 == 0 ? Plain : Beautiful;
            var result = Comparer.Compare(right, await Read(wrong, design), new CompareOptions { IgnoreClock = true });
            Assert.True(result.Verdict == Verdict.Different, $"{what}, {design.Style}: {result.Summary}");
        }
    }

    /// <summary>
    /// Real reports of your own: set SAMESUM_REPORTS to a folder of .rpt files. None are in the
    /// repository, because the ones found in public are not ours to pass on.
    /// </summary>
    [Fact]
    public async Task Real_reports_keep_their_figures_when_beautified()
    {
        if (Environment.GetEnvironmentVariable("SAMESUM_REPORTS") is not { Length: > 0 } folder) return;
        var failures = new List<string>();
        foreach (string file in Directory.GetFiles(folder, "*.rpt"))
        {
            var (_, _, check) = await ReportProject.FromFile(file, File.ReadAllBytes(file)).CheckAsync(Beautiful with { Layout = new Arrangement(TableStyle.Grid, RowSpacing.Compact) }, null, new CompareOptions { IgnoreClock = true });
            if (check.Verdict is Verdict.Different || check.Verdict is Verdict.CannotTell && check.NumbersOld > 0) failures.Add($"{Path.GetFileName(file)}: {check.Summary}");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
