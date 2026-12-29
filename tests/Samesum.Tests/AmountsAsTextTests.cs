using System.Data;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Majorsilence.Crystal.RptEngine;
using Samesum.Core.Compare;
using Samesum.Core.Data;
using Samesum.Core.Reports;

namespace Samesum.Tests;

/// <summary>Amounts and dates kept as text, and parts of a report that could not be read.</summary>
public class AmountsAsTextTests
{
    private static ReportDefinition Letter(string formula, bool shown = true) => new()
    {
        Page = new PageLayout { WidthTwips = 12240, HeightTwips = 15840, LeftMarginTwips = 720, RightMarginTwips = 720, TopMarginTwips = 720, BottomMarginTwips = 720 },
        DataSources = [new DataSource { Name = "Pay", Kind = DataSourceKind.OleDb, Tables = [new TableDefinition { Name = "Pay", Alias = "Pay", Columns = [new ColumnDefinition { Name = "BASIC", DataType = "String" }] }] }],
        Fields = [new DatabaseField { Name = "BASIC", TableName = "Pay", ColumnName = "BASIC", DataType = "String" }, new FormulaField { Name = "Amount", FormulaText = formula, ResultType = "Currency" }],
        Sections =
        [
            new Section { Type = SectionType.Details, HeightTwips = 300, Objects = shown
                ? [new TextObject { Name = "Label", Text = "Basic pay", Bounds = new(0, 0, 2000, 240) }, new FieldObject { Name = "Amount1", FieldName = "@Amount", Bounds = new(2500, 0, 2000, 240) }]
                : [new TextObject { Name = "Label", Text = "Basic pay", Bounds = new(0, 0, 2000, 240) }] },
        ],
    };

    private static DataTable Rows(ReportDefinition report) => SampleData.For(report).Tables["Pay"];

    [Theory]
    [InlineData("ToNumber({Pay.BASIC})")]
    [InlineData("TONUMBER ( trim({pay.basic}) ) + 1")]
    [InlineData("CDbl({Pay.BASIC}) * 2")]
    public async Task A_made_up_amount_kept_as_text_prints(string formula)
    {
        var report = Letter(formula);
        Assert.All(Rows(report).Rows.Cast<DataRow>(), r => Assert.True(decimal.TryParse((string)r["BASIC"], System.Globalization.CultureInfo.InvariantCulture, out _)));
        var printed = await ReportRenderer.RenderAsync(report, SampleData.For(report), ExportFormat.Pdf);
        Assert.Equal(24, DocumentReader.Read("x.pdf", printed.Bytes).NumberCount);
        Assert.Empty(printed.Warnings);
    }

    [Fact]
    public void A_made_up_date_kept_as_text_is_a_date() =>
        Assert.All(Rows(Letter("CDate({Pay.BASIC})")).Rows.Cast<DataRow>(), r => Assert.True(DateTime.TryParse((string)r["BASIC"], out _)));

    [Theory]
    [InlineData("{Pay.BASIC}")]
    [InlineData("// ToNumber({Pay.BASIC})\n{Pay.BASIC}")]
    [InlineData("ToNumber(\"5\") & {Pay.BASIC}")]
    public void Text_that_stays_text_stays_a_word(string formula) => Assert.Equal("BASIC", Rows(Letter(formula)).Rows[0]["BASIC"]);

    [Theory]
    [InlineData("ToNumber({Pay.BASIC})", "n/a", true)]
    [InlineData("ToNumber({Pay.BASIC})", "", true)]
    [InlineData("ToNumber({Pay.BASIC})", "1,250.50", false)]
    [InlineData("if IsNumeric({Pay.BASIC}) then ToNumber({Pay.BASIC}) else 0", "n/a", false)]
    public async Task A_real_row_that_would_print_blank_is_reported(string formula, string value, bool warned)
    {
        var report = Letter(formula);
        var data = SampleData.For(report);
        data.Tables["Pay"].Rows[2]["BASIC"] = value;
        var printed = await ReportRenderer.RenderAsync(report, data, ExportFormat.Pdf);
        Assert.Equal(warned, printed.Warnings.Any(w => w.Contains("“BASIC”") && w.Contains("1 of 24")));
    }

    [Fact]
    public async Task A_rule_that_hides_a_section_reads_text_as_a_number_too()
    {
        var report = Letter("1");
        report.Sections[0] = new Section { Type = SectionType.Details, HeightTwips = 300, SuppressFormula = "ToNumber({Pay.BASIC}) > 5", Objects = report.Sections[0].Objects };
        var data = SampleData.For(report);
        Assert.All(data.Tables["Pay"].Rows.Cast<DataRow>(), r => Assert.True(decimal.TryParse((string)r["BASIC"], out _)));
        data.Tables["Pay"].Rows[0]["BASIC"] = "n/a";
        Assert.Contains((await ReportRenderer.RenderAsync(report, data, ExportFormat.Pdf)).Warnings, w => w.StartsWith("A rule that hides") && w.Contains("1 of 24"));
    }

    [Fact]
    public void A_column_that_nothing_shows_means_something_was_not_read()
    {
        Assert.DoesNotContain(ReportModel.Cautions(Letter("ToNumber({Pay.BASIC})")), c => c.Contains("Nothing on the page"));
        var lost = Letter("1", shown: false);
        Assert.Contains(ReportModel.Cautions(lost), c => c.Contains("“BASIC”") && c.Contains("may be missing"));
        Assert.DoesNotContain(ReportModel.Cautions(SampleReport.Create()), c => c.Contains("Nothing on the page"));
    }

    [Fact]
    public async Task An_empty_report_says_so_and_is_not_called_a_scan()
    {
        var empty = Letter("1");
        empty.Fields.Clear();
        empty.Sections[0].Objects.Clear();
        Assert.Equal([ReportModel.Empty], ReportModel.Cautions(empty));
        empty = Letter("1");
        empty.Sections[0].Objects.Clear();
        byte[] pdf = (await ReportRenderer.RenderAsync(empty, SampleData.For(empty), ExportFormat.Pdf)).Bytes;
        Assert.Empty(DocumentReader.Read("new.pdf", pdf, mayBeEmpty: true).Lines);
        Assert.Throws<ReportException>(() => DocumentReader.Read("theirs.pdf", pdf));
    }
}
