using System.Data;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;
using Samesum.Core.Reports;

namespace Samesum.Tests;

/// <summary>Headers of old reports as Beautified lays them out: still in the middle, in one piece and readable.</summary>
public class HeaderTests
{
    private const int Printable = 10800;

    private static ReportDefinition Report(params Section[] sections) => new()
    {
        Page = new PageLayout { WidthTwips = 12240, HeightTwips = 15840, LeftMarginTwips = 720, RightMarginTwips = 720, TopMarginTwips = 720, BottomMarginTwips = 720 },
        DataSources = [new DataSource { Name = "Staff", Kind = DataSourceKind.OleDb, Tables = [new TableDefinition { Name = "Staff", Alias = "Staff",
            Columns = [.. new[] { "Id", "Name", "From", "To" }.Select(c => new ColumnDefinition { Name = c, DataType = "String" })] }] }],
        Fields = [.. new[] { "Id", "Name", "From", "To" }.Select(c => new DatabaseField { Name = c, TableName = "Staff", ColumnName = c, DataType = "String" })],
        Sections = [.. sections],
    };

    private static TextObject Text(string text, int left, int top, int width, int height = 240, HorizontalAlignment align = HorizontalAlignment.Left, string? ink = null, string? ground = null, double size = 10) =>
        new() { Name = "T" + left + "x" + top, Text = text, Bounds = new(left, top, width, height), Format = new ObjectFormat { FontName = "Arial", FontSize = size, Bold = true, HAlign = align, ForeColor = ink, BackColor = ground } };

    private static FieldObject Field(string column, int left, int width) =>
        new() { Name = column, TableName = "Staff", FieldName = column, Bounds = new(left, 0, width, 240), Format = new ObjectFormat { FontName = "Arial", FontSize = 10 } };

    private static LineObject Upright(int left, int height) => new() { Name = "L" + left, Bounds = new(left, 0, 0, height), Format = new ObjectFormat { BorderLeft = 1 } };

    private static BoxObject Frame(int width, int height) => new() { Name = "Frame", Bounds = new(0, 0, width, height), Format = new ObjectFormat { BorderLeft = 1, BorderTop = 1, BorderRight = 1, BorderBottom = 1 } };

    private static Section Rows(params ReportObject[] objects) => new() { Type = SectionType.Details, HeightTwips = 300, Objects = [.. objects] };

    private static List<ReportObject> Beautified(params Section[] sections) => [.. Beautifier.Apply(Report(sections), Theme.Default).Report.Sections.SelectMany(s => s.Objects)];

    private static TextObject Named(List<ReportObject> all, string text) => all.OfType<TextObject>().Single(t => t.Text == text);

    [Fact]
    public void A_title_centred_by_hand_stays_in_the_middle()
    {
        // “Leave application” in bold Arial 16 is about 2800 wide, so from 4000 on it stands in the middle of 10800.
        var title = Named(Beautified(new Section { Type = SectionType.ReportHeader, HeightTwips = 900, Objects = [Text("Leave application", 4000, 100, 5000, 400, size: 16)] }), "Leave application");
        Assert.Equal(HorizontalAlignment.Center, title.Format.HAlign);
        Assert.InRange(title.Bounds.Left + title.Bounds.Width / 2, Printable / 2 - 20, Printable / 2 + 20);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(1500)]
    [InlineData(6500)]
    public void Words_that_do_not_stand_in_the_middle_keep_their_place(int left)
    {
        var words = Named(Beautified(new Section { Type = SectionType.ReportHeader, HeightTwips = 900, Objects = [Text("Leave application", left, 100, 4000, 400, size: 16)] }), "Leave application");
        Assert.Equal((left, HorizontalAlignment.Left), (words.Bounds.Left, words.Format.HAlign));
    }

    [Fact]
    public void A_label_in_the_middle_with_its_value_beside_it_keeps_its_place()
    {
        var label = Named(Beautified(new Section { Type = SectionType.ReportHeader, HeightTwips = 900, Objects = [Text("Leave application", 4000, 100, 2900, 400, size: 16), Text("No. 7", 8000, 100, 1500, 400)] }), "Leave application");
        Assert.Equal(4000, label.Bounds.Left);
    }

    [Fact]
    public void A_title_on_a_painted_bar_is_centred_on_it_and_can_be_read()
    {
        var all = Beautified(new Section { Type = SectionType.ReportHeader, HeightTwips = 1200, Objects =
            [Text("", 600, 200, 9000, 600, ink: "#FFFFFF", ground: "#808080", size: 16), Text("Leave application", 3700, 320, 5000, 360, ink: "#FFFFFF", ground: "#808080", size: 16)] });
        var title = Named(all, "Leave application");
        Assert.InRange(title.Bounds.Left + title.Bounds.Width / 2, 5080, 5120);
        Assert.Equal((Theme.Default.Accent, "#FFFFFF"), (title.Format.BackColor, title.Format.ForeColor));
    }

    [Fact]
    public void White_words_on_a_bar_of_another_object_stay_white()
    {
        var all = Beautified(new Section { Type = SectionType.ReportHeader, HeightTwips = 1200, Objects =
            [Text("", 600, 200, 9000, 600, ground: "#808080", size: 16), Text("Employee information", 2000, 320, 6000, 360, HorizontalAlignment.Center, "#FFFFFF", size: 16)] });
        Assert.Equal("#FFFFFF", Named(all, "Employee information").Format.ForeColor);
    }

    [Fact]
    public void White_words_with_nothing_behind_them_do_not_vanish() =>
        Assert.NotEqual("#FFFFFF", Named(Beautified(new Section { Type = SectionType.ReportHeader, HeightTwips = 900, Objects = [Text("Employee information", 100, 100, 6000, 400, ink: "#FFFFFF")] }), "Employee information").Format.ForeColor);

    [Fact]
    public void A_centred_heading_stays_centred_in_a_ruled_table()
    {
        var all = Beautified(
            new Section { Type = SectionType.PageHeader, HeightTwips = 400, Objects = [Text("No", 0, 60, 1000), Text("Employee", 1100, 60, 4000, align: HorizontalAlignment.Center), Upright(1050, 400), Upright(5200, 400)] },
            Rows(Field("Id", 0, 1000), Field("Name", 1100, 4000), Upright(1050, 300)));
        Assert.Equal(HorizontalAlignment.Center, Named(all, "Employee").Format.HAlign);
    }

    [Fact]
    public void A_heading_of_two_levels_is_shaded_whole_and_all_of_it_can_be_read()
    {
        const HorizontalAlignment middle = HorizontalAlignment.Center;
        var all = Beautified(
            new Section { Type = SectionType.PageHeader, HeightTwips = 900, Objects =
                [Frame(9000, 700), Text("Id", 0, 240, 900, align: middle), Text("Name", 1000, 240, 3000, align: middle), Text("Duration", 4200, 60, 3000, align: middle), Text("From", 4200, 380, 1400, align: middle), Text("To", 5800, 380, 1400, align: middle)] },
            Rows(Field("Id", 0, 900), Field("Name", 1000, 3000), Field("From", 4200, 1400), Field("To", 5800, 1400)));
        var ground = all.OfType<BoxObject>().Single(b => b.Format.BackColor is not null);
        Assert.True(ground.Bounds.Top <= 0 && ground.Bounds.Height >= 700);
        Assert.All(new[] { "Id", "Name", "Duration", "From", "To" }, w => Assert.Equal(Theme.Default.OnAccent, Named(all, w).Format.ForeColor));
    }

    [Fact]
    public void A_line_of_labels_over_a_table_is_not_its_heading()
    {
        var all = Beautified(
            new Section { Type = SectionType.ReportHeader, HeightTwips = 400, Objects = [Text("Division :", 0, 60, 900), Text("Sales", 1000, 60, 2000), Text("Section :", 4200, 60, 1300), Text("North", 5800, 60, 1400)] },
            Rows(Field("Id", 0, 900), Field("Name", 1000, 3000), Field("From", 4200, 1400), Field("To", 5800, 1400)));
        Assert.DoesNotContain(all, o => o is BoxObject { Format.BackColor: not null });
    }

    [Fact]
    public void The_long_lines_of_a_form_are_not_taken_for_a_heading()
    {
        var all = Beautified(new Section { Type = SectionType.PageHeader, HeightTwips = 6000, Objects =
            [.. new[] { 0, 3000, 6000, 9000 }.Select(x => Upright(x, 5000)), .. new[] { "Name", "Post", "Unit", "Place" }.Select((w, i) => Text(w, 200, 200 + i * 900, 2000))] });
        Assert.DoesNotContain(all, o => o is BoxObject { Format.BackColor: not null });
    }

    [Fact]
    public void Headings_side_by_side_keep_one_size()
    {
        // Two lines of the new face are taller than this box, and the row under it leaves no more room.
        var all = Beautified(new Section { Type = SectionType.PageHeader, HeightTwips = 560, Objects =
            [Text("Performance level reached", 0, 20, 1300, 500, HorizontalAlignment.Center), Text("Bonus", 1400, 20, 1300, 500, HorizontalAlignment.Center), Text("Rating", 2800, 20, 1300, 500, HorizontalAlignment.Center)] });
        Assert.Single(all.OfType<TextObject>().Select(t => t.Format.FontSize).Distinct());
    }

    [Theory]
    [InlineData(14, 300)]
    [InlineData(500, 700)]
    public void Only_a_line_that_a_long_value_would_cross_makes_every_row_taller(int top, int least)
    {
        var name = Field("Name", 1000, 1500);
        name.Bounds = new(1000, 60, 1500, 240);
        name.Format = name.Format with { CanGrow = true };
        var data = new DataTable("Staff");
        foreach (string c in new[] { "Id", "Name", "From", "To" }) data.Columns.Add(c);
        data.Rows.Add("7", "A name that takes several lines in so narrow a column", "", "");
        var row = Rows(Field("Id", 0, 900), name, new LineObject { Name = "Rule", Bounds = new(0, top, 9000, 0), Format = new ObjectFormat { BorderTop = 1 } });
        row.HeightTwips = Math.Max(300, top + 20);
        int height = Beautifier.Apply(Report(row), Theme.Default, null, new Dictionary<string, DataTable> { ["Staff"] = data }).Report.Sections.Single().HeightTwips;
        Assert.True(top < 60 ? height < 500 : height >= least, $"{height}");
    }
}
