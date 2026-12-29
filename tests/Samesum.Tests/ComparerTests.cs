using System.Globalization;
using System.Text;
using Samesum.Core.Compare;

namespace Samesum.Tests;

public class ComparerTests
{
    private static Comparison Compare(string old, string now) => Comparer.Compare(Csv(old), Csv(now));
    private static Document Csv(string text) => DocumentReader.Read("x.csv", Encoding.UTF8.GetBytes(text));

    private const string Sales = "Customer,Qty,Amount\nHarbour,4,100.50\nNorthgate,2,250.00\nAmber,9,75.25\nTotal,15,425.75\n";

    [Fact]
    public void The_same_report_passes() => Assert.Equal(Verdict.Same, Compare(Sales, Sales).Verdict);

    [Theory]
    [InlineData("250.00", "250.01")]
    [InlineData("250.00", "-250.00")]
    [InlineData("250.00", "2500.00")]
    [InlineData("Northgate,2,250.00\n", "")]
    [InlineData("Northgate,2,250.00\n", "Northgate,2,250.00\nNorthgate,2,250.00\n")]
    [InlineData("Northgate,2,250.00", "Northgate,2,")]
    [InlineData("Amber,9,75.25", "Amber,75.25,9")]
    public void Any_change_to_a_figure_fails(string from, string to)
    {
        var result = Compare(Sales, Sales.Replace(from, to));
        Assert.True(result.Verdict == Verdict.Different, $"{result.Verdict}: {result.Summary}");
    }

    [Fact]
    public void Two_customers_amounts_swapped_fails_though_every_figure_and_total_is_still_there()
    {
        var result = Compare(Sales, "Customer,Qty,Amount\nHarbour,4,250.00\nNorthgate,2,100.50\nAmber,9,75.25\nTotal,15,425.75\n");
        Assert.Equal(Verdict.Different, result.Verdict);
        Assert.Equal(2, result.Differences.Count(d => d.Kind == DifferenceKind.Number));
        Assert.All(result.Totals, t => Assert.Equal(0, t.Gap));
    }

    [Theory]
    [InlineData("1234.50", "\"1,234.50\"")]
    [InlineData("1234.50", "$1234.50")]
    [InlineData("-1234.50", "(1234.50)")]
    [InlineData("-1234.50", "1234.50-")]
    [InlineData("1234.50", "1234.5")]
    [InlineData("1234567.50", "\"12,34,567.50\"")]
    public void Another_way_of_writing_the_same_figure_passes(string old, string now)
    {
        var result = Compare($"Harbour,{old}\nAmber,99.10\n", $"Harbour,{now}\nAmber,99.10\n");
        Assert.Equal(Verdict.Same, result.Verdict);
        Assert.Equal(1, result.FormatOnly);
    }

    [Fact]
    public void Decimal_commas_and_points_are_told_apart_by_the_rest_of_the_file()
    {
        Assert.Equal(Verdict.Same, Compare("A,\"1.234,50\"\nB,\"1.234\"\nC,\"7,25\"\n", "A,\"1,234.50\"\nB,\"1,234\"\nC,7.25\n").Verdict);
        // 1.234 beside 7.25 is a little over one, not a thousand: a thousandfold error must show.
        Assert.Equal(Verdict.Different, Compare("B,\"1,234\"\nC,7.25\n", "B,1.234\nC,7.25\n").Verdict);
    }

    [Fact]
    public void A_code_with_leading_zeros_is_not_a_number() =>
        Assert.NotEqual(Verdict.Same, Compare("Item 00123,5\n", "Item 123,5\n").Verdict);

    [Fact]
    public void Rounding_is_reported_and_not_passed_over()
    {
        var result = Compare("Harbour,10.126\nAmber,5.00\n", "Harbour,10.13\nAmber,5.00\n");
        Assert.Equal(Verdict.Review, result.Verdict);
        Assert.Equal(DifferenceKind.Rounding, Assert.Single(result.Differences).Kind);
    }

    [Fact]
    public void A_figure_saved_with_a_computers_storage_error_still_rounds_the_right_way()
    {
        var result = Compare("Harbour,4726.724999999999\n", "Harbour,\"4,726.73\"\n");
        Assert.Equal(DifferenceKind.Rounding, Assert.Single(result.Differences).Kind);
        Assert.Equal(DifferenceKind.Number, Assert.Single(Compare("Harbour,4726.724999999999\n", "Harbour,\"4,726.72\"\n").Differences).Kind);
    }

    [Fact]
    public void A_page_number_in_a_sheet_is_not_a_line_of_the_report()
    {
        Assert.Equal(Verdict.Same, Compare(Sales + "Page 1 of 3\n", Sales).Verdict);
        Assert.NotEqual(Verdict.Same, Compare(Sales + "Page 1 of 3,12.00\n", Sales).Verdict);
    }

    [Fact]
    public void Another_currency_on_the_same_figure_does_not_pass() =>
        Assert.Equal(Verdict.Review, Compare(Sales, Sales.Replace("250.00", "250.00 EUR")).Verdict);

    [Fact]
    public void A_line_in_another_place_is_reported_as_moved()
    {
        var result = Compare(Sales, "Customer,Qty,Amount\nAmber,9,75.25\nHarbour,4,100.50\nNorthgate,2,250.00\nTotal,15,425.75\n");
        Assert.Equal(Verdict.Review, result.Verdict);
        Assert.Equal(DifferenceKind.Moved, Assert.Single(result.Differences).Kind);
    }

    [Fact]
    public void Files_without_figures_prove_nothing() => Assert.Equal(Verdict.CannotTell, Compare("a,b\n", "a,b\n").Verdict);

    [Fact]
    public void A_file_that_lost_every_figure_is_different()
    {
        Assert.Equal(Verdict.Different, Compare("a,b\nAmber,12\n", "a,b\nAmber,\n").Verdict);
        Assert.Equal(Verdict.Different, Compare("a,b\nAmber,\n", "a,b\nAmber,12\n").Verdict);
    }

    [Fact]
    public void Dates_and_times_alone_are_enough_to_compare()
    {
        const string slip = "Name,Out,In\nAmber,14:11,15:04\n";
        Assert.Equal(Verdict.Same, Compare(slip, slip).Verdict);
        Assert.Equal(Verdict.Different, Compare(slip, slip.Replace("15:04", "16:04")).Verdict);
    }

    /// <summary>The claim the product rests on, tried a thousand times: damage a report anywhere and it does not pass.</summary>
    [Fact]
    public void No_random_damage_passes()
    {
        var random = new Random(20261226);
        string[] names = ["Harbour", "Northgate", "Amber", "Lakeside", "Orchid"];
        for (int trial = 0; trial < 1000; trial++)
        {
            // Few names and small figures, so that many rows are alike and easily confused.
            var rows = Enumerable.Range(0, random.Next(2, 40)).Select(_ => new[] { names[random.Next(5)], random.Next(1, 6).ToString(), (random.Next(100, 900) / 100m).ToString("0.00", CultureInfo.InvariantCulture) }).ToList();
            var damaged = rows.Select(r => r.ToArray()).ToList();
            int at = random.Next(rows.Count), other = random.Next(rows.Count), column = random.Next(1, 3);
            string what;
            switch (random.Next(5))
            {
                case 0: what = "changed"; damaged[at][column] = (decimal.Parse(damaged[at][column], CultureInfo.InvariantCulture) + (column == 1 ? 1 : 0.01m)).ToString(CultureInfo.InvariantCulture); break;
                case 1: what = "dropped"; damaged.RemoveAt(at); break;
                case 2: what = "doubled"; damaged.Insert(at, damaged[at]); break;
                case 3: what = "negated"; damaged[at][column] = "-" + damaged[at][column]; break;
                default:
                    what = "swapped";
                    if (rows[at][0] == rows[other][0] || rows[at][2] == rows[other][2]) continue;
                    (damaged[at][2], damaged[other][2]) = (damaged[other][2], damaged[at][2]);
                    // Two rows that trade amounts and have the same quantity are the same rows in another order.
                    if (rows.Select(r => string.Join(',', r)).Order().SequenceEqual(damaged.Select(r => string.Join(',', r)).Order())) continue;
                    break;
            }
            var result = Compare(Text(rows), Text(damaged));
            Assert.True(result.Verdict == Verdict.Different, $"Trial {trial}, {what} row {at}: {result.Verdict} {result.Summary}\n{Text(rows)}\n{Text(damaged)}");
        }

        static string Text(List<string[]> rows) => string.Concat(rows.Select(r => string.Join(',', r) + "\n"));
    }

    [Fact]
    public void Five_thousand_lines_compare_in_seconds()
    {
        string Rows(int skip) => string.Concat(Enumerable.Range(0, 5000).Where(i => i != skip).Select(i => $"Customer {i % 97},{i % 13},{i * 7 % 1009}.25\n"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(DifferenceKind.Missing, Assert.Single(Compare(Rows(-1), Rows(2500)).Differences).Kind);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), clock.Elapsed.ToString());
    }
}
