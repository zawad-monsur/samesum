using System.Data;
using Majorsilence.Crystal.Model;
using Majorsilence.Crystal.Model.Fields;
using Majorsilence.Crystal.Model.Objects;

namespace Samesum.Core.Reports;

/// <summary>
/// An invented sales report, with groups, a formula, subtotals and a parameter, for trying the app
/// without a .rpt file. It is written here because no .rpt with these is free to redistribute.
/// </summary>
public static class SampleReport
{
    public const string Name = "Sales by region (sample)";

    public static ReportDefinition Create()
    {
        (string Name, string Type, int Left, int Width, string Heading)[] columns =
        [
            ("OrderNo", "Int32", 0, 1100, "Order"), ("OrderDate", "DateTime", 1200, 1200, "Date"), ("Customer", "String", 2500, 2500, "Customer"),
            ("Product", "String", 5100, 2100, "Product"), ("Qty", "Int32", 7200, 700, "Qty"), ("UnitPrice", "Currency", 8000, 1250, "Unit price"),
        ];

        List<ReportField> fields = [.. columns.Select(c => new DatabaseField { Name = c.Name, TableName = "Orders", ColumnName = c.Name, DataType = c.Type, Currency = c.Type == "Currency", DateOnly = c.Type == "DateTime" }),
            new DatabaseField { Name = "Region", TableName = "Orders", ColumnName = "Region", DataType = "String" },
            new DatabaseField { Name = "Discount", TableName = "Orders", ColumnName = "Discount", DataType = "Int32" },
            new FormulaField { Name = "Net", FormulaText = "{Orders.Qty} * {Orders.UnitPrice} * (1 - {Orders.Discount} / 100)", ResultType = "Currency" },
            new ParameterField { Name = "Prepared for", DataType = "String", PromptText = "Who is this report for?" }];

        const string money = "#,##0.00;(#,##0.00)";
        FieldObject Total(string name, int top) => new()
        {
            Name = name, FieldName = "@Net", SummaryFunction = AggregateFunction.Sum, Bounds = new(9350, top, 1450, 240), Format = Look(10, bold: true) with { FormatString = money, HAlign = HorizontalAlignment.Right },
        };
        TextObject Text(string name, string text, int left, int top, int width, ObjectFormat look) => new() { Name = name, Text = text, Bounds = new(left, top, width, look.FontSize > 12 ? 420 : 240), Format = look };

        return new ReportDefinition
        {
            ReportTitle = "Sales by region",
            Page = new PageLayout { WidthTwips = 12240, HeightTwips = 15840, LeftMarginTwips = 720, RightMarginTwips = 720, TopMarginTwips = 720, BottomMarginTwips = 720 },
            DataSources = [new DataSource { Name = "Sales", Kind = DataSourceKind.OleDb, Tables = [new TableDefinition { Name = "Orders", Alias = "Orders",
                Columns = [.. fields.OfType<DatabaseField>().Select(f => new ColumnDefinition { Name = f.ColumnName, DataType = f.DataType })] }] }],
            Fields = fields,
            Groups = [new GroupDefinition { Level = 0, FieldName = "Region", TableName = "Orders" }],
            Sections =
            [
                new Section { Type = SectionType.PageHeader, HeightTwips = 1500, Objects = [
                    Text("Title", "Sales by region", 0, 0, 6000, Look(20)),
                    Text("PreparedFor", "Prepared for {?Prepared for}", 0, 520, 6000, Look(10)),
                    .. columns.Select(c => Text(c.Name + "Heading", c.Heading, c.Left, 1150, c.Width, Look(10) with { Underline = true })),
                    Text("NetHeading", "Net amount", 9350, 1150, 1450, Look(10) with { Underline = true })] },
                new Section { Type = SectionType.GroupHeader, GroupLevel = 0, HeightTwips = 320, Objects = [
                    new FieldObject { Name = "RegionName", FieldName = "Region", TableName = "Orders", Bounds = new(0, 40, 4000, 240), Format = Look(11, bold: true) }] },
                new Section { Type = SectionType.Details, HeightTwips = 250, Objects = [
                    .. columns.Select(c => new FieldObject { Name = c.Name + "1", FieldName = c.Name, TableName = "Orders", Bounds = new(c.Left, 0, c.Width, 240),
                        Format = Look(10) with { FormatString = c.Type switch { "Currency" => money, "DateTime" => "dd/MM/yyyy", _ => null },
                            HAlign = c.Name is "Qty" or "UnitPrice" ? HorizontalAlignment.Right : HorizontalAlignment.Left } }),
                    new FieldObject { Name = "Net1", FieldName = "@Net", Bounds = new(9350, 0, 1450, 240), Format = Look(10) with { FormatString = money, HAlign = HorizontalAlignment.Right } }] },
                new Section { Type = SectionType.GroupFooter, GroupLevel = 0, HeightTwips = 420, Objects = [
                    Text("SubtotalLabel", "Subtotal", 8000, 60, 1250, Look(10, bold: true) with { HAlign = HorizontalAlignment.Right }), Total("Subtotal", 60)] },
                new Section { Type = SectionType.ReportFooter, HeightTwips = 420, Objects = [
                    Text("GrandTotalLabel", "Grand total", 7600, 80, 1650, Look(10, bold: true) with { HAlign = HorizontalAlignment.Right }), Total("GrandTotal", 80)] },
                new Section { Type = SectionType.PageFooter, HeightTwips = 300, Objects = [
                    new FieldObject { Name = "PageNofM", FieldName = "Page N of M", Bounds = new(8800, 40, 2000, 220), Format = Look(9) with { HAlign = HorizontalAlignment.Right } }] },
            ],
        };
    }

    public static ReportData Data()
    {
        string[] regions = ["Central", "East", "North", "South"];
        string[] customers = ["Harbour Foods Ltd", "Northgate Supplies", "Amber & Sons", "Lakeside Trading", "Orchid Retail", "Summit Hardware"];
        string[] products = ["Steel bolt M8", "Packing tape", "LED panel 40 W", "Safety gloves", "Bearing 6204"];
        var orders = new DataTable("Orders");
        foreach (var (name, type) in new (string, Type)[] { ("OrderNo", typeof(int)), ("OrderDate", typeof(DateTime)), ("Customer", typeof(string)), ("Product", typeof(string)),
            ("Qty", typeof(int)), ("UnitPrice", typeof(decimal)), ("Region", typeof(string)), ("Discount", typeof(int)) })
            orders.Columns.Add(name, type);
        for (int i = 0; i < 60; i++)
            // One credit note, because negative figures are where report formats differ most.
            orders.Rows.Add(5001 + i, new DateTime(2026, 1, 3).AddDays(i), customers[i * 5 % 6], products[i * 3 % 5],
                i == 17 ? -4 : 3 + i * 7 % 40, 12.5m + i * 37 % 480 + i % 4 * 0.2m, regions[i % 4], i % 3 * 5);
        return new ReportData { Tables = { ["Orders"] = orders }, Parameters = { ["Prepared for"] = "Management" } };
    }

    private static ObjectFormat Look(double size, bool bold = false) => new() { FontName = "Arial", FontSize = size, Bold = bold };
}
