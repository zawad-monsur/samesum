using System.Data;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.RptEngine;
using Samesum.Core.Compare;
using Samesum.Core.Data;
using Samesum.Core.Reports;

namespace Samesum.Tests;

/// <summary>What stands around a chart is printed as text, with the figures Crystal prints.</summary>
public class ChartTests
{
    private static readonly string[] Votes = ["Good", "Fair", "Poor"];

    private static ReportDefinition Report(ChartObject chart) => new()
    {
        Page = new PageLayout { WidthTwips = 12240, HeightTwips = 15840, LeftMarginTwips = 720, RightMarginTwips = 720, TopMarginTwips = 720, BottomMarginTwips = 720 },
        DataSources = [new DataSource { Name = "Poll", Kind = DataSourceKind.OleDb, Tables = [new TableDefinition { Name = "Poll", Alias = "Poll",
            Columns = [new ColumnDefinition { Name = "Question", DataType = "String" }, .. Votes.Select(v => new ColumnDefinition { Name = v, DataType = "Number" })] }] }],
        Fields = [new DatabaseField { Name = "Question", TableName = "Poll", ColumnName = "Question", DataType = "String" },
            .. Votes.Select(v => new DatabaseField { Name = v, TableName = "Poll", ColumnName = v, DataType = "Number" })],
        Sections = [new Section { Type = SectionType.ReportFooter, HeightTwips = 5000, Objects = [chart,
            new TextObject { Name = "Under", Text = "Under", Bounds = new(0, 4600, 2000, 240) }] }],
    };

    private static ChartObject Chart(ChartKind kind, ChartDataPoints points = ChartDataPoints.None) => new()
    {
        DataPoints = points,
        Name = "Graph1", Title = "All votes", Kind = kind, ShowLegend = true, Bounds = new(0, 200, 8000, 4000), Palette = ["#3A6598", "#EFA252", "#009470"],
        CategoryFields = ["Question"], CategoryTables = ["Poll"], SeriesField = "Good", SeriesTable = "Poll", SeriesFunction = AggregateFunction.Sum,
    };

    private static ReportData Rows(params (string Question, int Good, int Fair, int Poor)[] rows)
    {
        var table = new DataTable("Poll");
        table.Columns.Add("Question", typeof(string));
        foreach (string v in Votes) table.Columns.Add(v, typeof(decimal));
        foreach (var r in rows) table.Rows.Add(r.Question, r.Good, r.Fair, r.Poor);
        return new ReportData { Tables = { ["Poll"] = table } };
    }

    private static async Task<Document> Print(ReportDefinition report, ReportData data) =>
        DocumentReader.Read("printed.pdf", (await ReportRenderer.RenderAsync(report, data, ExportFormat.Pdf)).Bytes);

    private static List<string> Lines(Document printed) => [.. printed.Lines.Select(l => l.Text)];

    [Fact]
    public async Task A_pie_prints_each_slice_and_its_share_as_text()
    {
        var lines = Lines(await Print(Report(Chart(ChartKind.Pie)), Rows(("Price", 5, 0, 0), ("Taste", 10, 0, 0), ("Taste", 5, 0, 0))));
        Assert.Contains("All votes", lines);
        Assert.Contains("Price 25.0%", lines);
        Assert.Contains("Taste 75.0%", lines);
        Assert.Contains("Total: 100.0%", lines);
    }

    [Theory]
    [InlineData(false, "Sum of Poll.Good 20.00%", "Sum of Poll.Poor 50.00%")]
    [InlineData(true, "Good 10.00%", "Poor 70.00%")]
    public async Task A_pie_of_several_fields_adds_them_up_or_shows_the_first_record(bool eachRecord, string good, string poor)
    {
        var chart = Chart(ChartKind.Pie);
        SkippedCharts.Remember(chart, new ChartLook(new PlottedValues([.. Votes.Select(v => ("Poll", v))], null, eachRecord), "0.00%"));
        var lines = Lines(await Print(Report(chart), Rows(("Price", 1, 2, 7), ("Taste", 3, 4, 3))));
        Assert.Contains(good, lines);
        Assert.Contains(poor, lines);
        Assert.Contains("Total: 100.00%", lines);
    }

    [Fact]
    public async Task The_text_stays_on_the_chart_and_pushes_nothing_down()
    {
        var printed = await Print(Report(Chart(ChartKind.Pie)), Rows(("Price", 5, 0, 0)));
        double At(string text) => printed.Lines.First(l => l.Text.StartsWith(text)).Top;
        Assert.InRange(At("Under") - At("All votes"), 180, 230);
        Assert.InRange(At("Total:") - At("All votes"), 0, 200);
        Assert.Single(printed.Pages);
    }

    [Fact]
    public void Two_rows_that_say_the_same_keep_a_bar_each()
    {
        var chart = Chart(ChartKind.Column);
        SkippedCharts.Remember(chart, new ChartLook(new PlottedValues([("Poll", "Good")], ("Poll", "Question"), true), null));
        var report = Report(chart);
        var rows = PrintPrep.InOrder(report, "Poll", Rows(("Price", 5, 0, 0), ("Price", 5, 0, 0)).Tables["Poll"]);
        Assert.Equal([0, 1], rows.Rows.Cast<DataRow>().Select(r => (int)r[ChartText.RowColumn]));
    }

    [Fact]
    public void A_column_that_only_a_recovered_chart_shows_is_not_called_missing()
    {
        var chart = Chart(ChartKind.Pie);
        var report = Report(chart);
        Assert.Contains(ReportModel.Cautions(report), c => c.Contains("“Fair”"));
        SkippedCharts.Remember(chart, new ChartLook(new PlottedValues([.. Votes.Select(v => ("Poll", v))], null, false), null));
        Assert.DoesNotContain(ReportModel.Cautions(report), c => c.Contains("“Fair”"));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(11)]
    public void A_kind_that_cannot_be_drawn_is_named(int kind)
    {
        var chart = Chart(ChartKind.Column);
        SkippedCharts.Remember(chart, new ChartLook(null, null, "", kind));
        Assert.Contains(ReportModel.Cautions(Report(chart)), c => c.Contains("cannot be drawn"));
    }

    /// <summary>Crystal draws a Gantt chart that has no dates without bars: names, axis titles and a legend.</summary>
    [Fact]
    public async Task A_Gantt_chart_without_dates_prints_its_names_and_no_bars()
    {
        var chart = Chart(ChartKind.Column);
        SkippedCharts.Remember(chart, new ChartLook(null, null, "", 13));
        Assert.Contains(ReportModel.Cautions(Report(chart)), c => c.Contains("no bars"));
        var words = (await Print(Report(chart), Rows(("Price", 5, 0, 0), ("Taste", 15, 0, 0)))).Lines.SelectMany(l => l.Text.Split(' ')).ToList();
        Assert.Equal(2, words.Count(w => w == "Price"));
        Assert.Equal(2, words.Count(w => w == "Taste"));
        Assert.DoesNotContain(words, w => w is "5" or "15");
    }

    private static ChartObject Doughnut() => Chart(ChartKind.Doughnut, ChartDataPoints.LabelAndValue);

    private static ChartObject Bars(params string[] fields)
    {
        var chart = Chart(ChartKind.Column, fields.Length == 1 ? ChartDataPoints.Value : ChartDataPoints.None);
        SkippedCharts.Remember(chart, new ChartLook(new PlottedValues([.. fields.Select(f => ("Poll", f))], ("Poll", "Question"), true), null));
        return chart;
    }

    [Fact]
    public async Task Each_slice_has_its_value_beside_it_and_a_doughnut_its_total_in_the_middle()
    {
        var words = (await Print(Report(Doughnut()), Rows(("Price", 5, 0, 0), ("Taste", 15, 0, 0)))).Lines.SelectMany(l => l.Text.Split(' ')).ToList();
        Assert.Equal(1, words.Count(w => w == "5"));
        Assert.Equal(1, words.Count(w => w == "15"));
        Assert.Equal(1, words.Count(w => w == "20"));
        Assert.Equal(2, words.Count(w => w == "Taste"));
    }

    [Fact]
    public async Task Bars_print_their_values_or_a_scale()
    {
        var rows = Rows(("Price", 12, 30, 7), ("Taste", 18, 4, 9));
        var words = (await Print(Report(Bars("Good")), rows)).Lines.SelectMany(l => l.Text.Split(' ')).ToList();
        Assert.Contains("12.00", words);
        Assert.Contains("18.00", words);
        Assert.Contains("Price", words);
        words = [.. (await Print(Report(Bars(Votes)), rows)).Lines.SelectMany(l => l.Text.Split(' '))];
        Assert.Contains("30", words);
        Assert.All(Votes, v => Assert.Contains(v, words));
    }

    [Theory]
    [InlineData(ChartKind.Doughnut, false)]
    [InlineData(ChartKind.Doughnut, true)]
    [InlineData(ChartKind.Column, false)]
    [InlineData(ChartKind.Column, true)]
    public async Task A_chart_stands_where_the_report_puts_it_and_leaves_no_marks(ChartKind kind, bool beautified)
    {
        var chart = kind == ChartKind.Column ? Bars("Good") : Doughnut();
        if (beautified) SkippedCharts.Remember(chart, SkippedCharts.Of(chart) with { Theme = Theme.Default });
        var printed = await Print(Report(chart), Rows(("Price", 5, 0, 0), ("Taste", 15, 0, 0)));
        // The page margin is 36 points; the chart is 10 points under it and 200 high.
        Assert.All(printed.Lines, l => Assert.InRange(l.Top, 36, 290));
        Assert.DoesNotContain(printed.Lines, l => l.Text.Any(c => c is '\uE000' or '\uE001'));
        Assert.Contains(printed.Lines, l => l.Text.Contains("All votes"));
        Assert.Contains(printed.Lines, l => l.Text.Contains("15"));
    }

    [Fact]
    public async Task A_beautified_pie_keeps_its_labels_in_the_same_order()
    {
        async Task<Document> Pie(Theme? theme)
        {
            var chart = Doughnut();
            chart.PieView = (30, 200, 60);
            SkippedCharts.Remember(chart, new ChartLook(null, null, Theme: theme));
            return await Print(Report(chart), Rows(("Price", 5, 0, 0), ("Taste", 10, 0, 0), ("Service", 15, 0, 0)));
        }
        Assert.Equal(Verdict.Same, Comparer.Compare(await Pie(null), await Pie(Theme.Default)).Verdict);
    }
}
