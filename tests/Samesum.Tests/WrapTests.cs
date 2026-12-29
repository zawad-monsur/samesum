using Samesum.Core.Compare;

namespace Samesum.Tests;

/// <summary>Another font breaks paragraphs elsewhere. That is no difference; a figure on another record is.</summary>
public class WrapTests
{
    /// <summary>A page with each word placed: letters are 5 wide, a space is 3, and “|” starts the next column.</summary>
    private static Document Page(params string[] lines) => Placed(lines.Select((text, i) => (100.0 + i * 12, text)).ToArray());

    private static Document Placed(params (double Top, string Text)[] lines) => new("x.pdf", lines.Select(placed =>
    {
        var (top, text) = placed;
        var words = new List<Token>();
        foreach (var (column, c) in text.Split('|').Select((t, c) => (t, c)))
        {
            double x = 50 + c * 150;
            foreach (string word in column.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                words.Add(NumberReader.Read(word, x, x + word.Length * 5, '.'));
                x += word.Length * 5 + 3;
            }
        }
        return new Line(1, top, 9, words);
    }).ToList(), [(600, 800)], '.');

    private static Verdict Check(string[] old, string[] now) => Comparer.Compare(Page(old), Page(now)).Verdict;

    private static readonly string[] Letter =
    [
        "Your appointment shall be effective from the date of joining but not later",
        "than 30 days of issuance of this letter. A failure to do so can be extended",
        "up to 60 days in total only after notification.",
    ];

    [Fact]
    public void A_paragraph_that_wraps_at_other_words_is_the_same()
    {
        Assert.Equal(Verdict.Same, Check(Letter,
        [
            "Your appointment shall be effective from the date of joining but not later than 30",
            "days of issuance of this letter. A failure to do so can be extended up to 60 days",
            "in total only after notification.",
        ]));
    }

    [Theory]
    [InlineData("30", "31")]
    [InlineData("60", "600")]
    [InlineData("60 ", "")]
    public void A_figure_changed_inside_a_paragraph_that_wraps_elsewhere_is_found(string from, string to)
    {
        string[] now =
        [
            "Your appointment shall be effective from the date of joining but not later than 30",
            "days of issuance of this letter. A failure to do so can be extended up to 60 days",
            "in total only after notification.",
        ];
        Assert.Equal(Verdict.Different, Check(Letter, now.Select(l => l.Replace(from, to)).ToArray()));
    }

    [Fact]
    public void Two_figures_swapped_inside_a_paragraph_are_found() => Assert.Equal(Verdict.Different, Check(Letter,
    [
        "Your appointment shall be effective from the date of joining but not later than 60",
        "days of issuance of this letter. A failure to do so can be extended up to 30 days",
        "in total only after notification.",
    ]));

    /// <summary>Read straight through, the words are the same and in the same order. Only the customer is another.</summary>
    [Theory]
    [InlineData("Harbour Foods Ltd|100", "Northgate Supplies Company Limited", "Harbour Foods Ltd", "100 Northgate Supplies Company Limited")]
    [InlineData("Harbour Foods Ltd 100", "Northgate Supplies Company Limited", "Harbour Foods Ltd", "100 Northgate Supplies Company Limited")]
    public void A_figure_that_moves_to_the_next_record_is_found(string a, string b, string c, string d) =>
        Assert.Equal(Verdict.Different, Check(["Customer|Amount", a, b, "Total|350"], ["Customer|Amount", c, d, "Total|350"]));

    [Theory]
    [InlineData("Harbour Foods Ltd", "Northgate Supplies|250", "Harbour Foods Ltd Northgate Supplies", "250")]
    [InlineData("Orchid 5% Retail", "Amber 7", "Orchid 5 % Retail", "Amber 7")]
    public void What_is_only_set_differently_is_left_for_a_person_to_look_at(string a, string b, string c, string d) => Assert.Equal(Verdict.Review, Check([a, b], [c, d]));

    [Fact]
    public void A_serial_number_that_touches_the_next_column_is_still_a_figure()
    {
        var result = Comparer.Compare(Page("9 EMP Amber Sons", "10EMP Orchid Retail", "11EMP Summit Hardware"), Page("9 EMP Amber Sons", "10 EMP Orchid Retail", "11 EMP Summit Hardware"));
        Assert.Equal((Verdict.Same, 3), (result.Verdict, result.NumbersMatched));
    }

    /// <summary>Labels and values can stand on lines of their own, and then a swap leaves every word in place.</summary>
    [Theory]
    [InlineData("Total 2 Increments|RAISE_TWO")]
    [InlineData("Total 2 Increments")]
    public void Two_neighbouring_labels_with_their_figures_swapped_are_found(string first)
    {
        string[] old = ["Employee Summary", first, "Total 3 Increments", "Assessment Incomplete 9"];
        string[] now = ["Employee Summary", first.Replace('2', '3'), "Total 2 Increments", "Assessment Incomplete 9"];
        Assert.NotEqual(Verdict.Same, Check(old, now));
    }

    /// <summary>In another font one cell of a row can fall on a line of its own, a hair lower. It is still the same cell.</summary>
    [Fact]
    public void A_cell_a_hair_lower_is_still_in_its_row_but_not_in_another_column()
    {
        var old = Placed((100, "Good 4|35|1413"), (130, "Below 69|1474|Average 50"));
        Assert.Equal(Verdict.Same, Comparer.Compare(old, Placed((100, "Good 4|35|1413"), (130, "Below 69||Average 50"), (133, "|1474"))).Verdict);
        Assert.Equal(Verdict.Different, Comparer.Compare(old, Placed((100, "Good 4|35|1413"), (130, "Below 1474||Average 50"), (133, "|69"))).Verdict);
    }

    [Fact]
    public void Labels_swapped_between_rows_whose_values_stand_apart_are_found()
    {
        var old = Placed((100, "Total 1 Raise|ONE"), (130, "Total 2 Raises|TWO"), (160, "Total 3 Raises|THREE"));
        Assert.Equal(Verdict.Same, Comparer.Compare(old, Placed((100, "Total 1 Raise|ONE"), (127, "|TWO"), (130, "Total 2 Raises"), (157, "|THREE"), (160, "Total 3 Raises"))).Verdict);
        Assert.NotEqual(Verdict.Same, Comparer.Compare(old, Placed((100, "Total 1 Raise|ONE"), (127, "|TWO"), (130, "Total 3 Raises"), (157, "|THREE"), (160, "Total 2 Raises"))).Verdict);
    }

    /// <summary>Leaving out the time of printing must not leave out the times people came to work.</summary>
    [Theory]
    [InlineData("Harbour 12:41 17:30", "Harbour 12:41 17:30", Verdict.Same)]
    [InlineData("Harbour 12:41 17:30", "Harbour 12:41 17:35", Verdict.Different)]
    [InlineData("Harbour 12:41 17:30", "Harbour 12:41", Verdict.Different)]
    [InlineData("Harbour 9:41 am", "Harbour 9:41 pm", Verdict.Different)]
    [InlineData("Harbour 5/3/2026", "Harbour 5/4/2026", Verdict.Different)]
    [InlineData("Harbour 5-Mar-26", "Harbour 6-Mar-26", Verdict.Different)]
    [InlineData("Print Time: 9:41 am", "Print Time: 2:07 pm", Verdict.Same)]
    public void Only_the_time_of_printing_is_left_out(string old, string now, Verdict expected) =>
        Assert.Equal(expected, Comparer.Compare(Page("Amber 7 Sons", old), Page("Amber 7 Sons", now), new CompareOptions { IgnoreClock = true }).Verdict);

    [Fact]
    public void A_time_of_printing_without_a_label_is_known_from_the_file()
    {
        var at = new DateTimeOffset(2026, 3, 5, 14, 7, 30, TimeSpan.FromHours(6));
        var old = Page("Amber 7 Sons", "2:07:12 PM", "Late 09:15") with { PrintedAt = at };
        var options = new CompareOptions { IgnoreClock = true };
        Assert.Equal(Verdict.Same, Comparer.Compare(old, Page("Amber 7 Sons", "4:30:59 PM", "Late 09:15") with { PrintedAt = at.AddMinutes(144) }, options).Verdict);
        Assert.Equal(Verdict.Different, Comparer.Compare(old, Page("Amber 7 Sons", "4:30:59 PM", "Late 09:20") with { PrintedAt = at.AddMinutes(144) }, options).Verdict);
        // Someone clocked out as the report was printed.
        old = Page("Amber 7 Sons", "8 Harbour 13:20 14:06") with { PrintedAt = at };
        Assert.Equal(Verdict.Different, Comparer.Compare(old, Page("Amber 7 Sons", "8 Harbour 13:20 14:07") with { PrintedAt = at }, options).Verdict);
        Assert.Equal(Verdict.Different, Comparer.Compare(old, Page("Amber 7 Sons", "8 Harbour 13:20") with { PrintedAt = at }, options).Verdict);
    }

    [Fact]
    public void A_line_of_times_that_went_missing_is_not_taken_for_a_repeated_heading() =>
        Assert.Equal(Verdict.Different, Check(["Amber 7 Sons", "09:15 OT", "09:15 OT"], ["Amber 7 Sons", "09:15 OT"]));

    [Fact]
    public void A_row_on_another_page_with_a_word_cut_elsewhere_is_for_a_look_only()
    {
        string[] old = ["Amber 7 Sons", "12 ATT_LA 8", "Orchid Retail", "Summit Hardware"];
        Assert.Equal(Verdict.Review, Check(old, ["Amber 7 Sons", "Orchid Retail", "Summit Hardware", "12 ATT_LATE 8"]));
        Assert.Equal(Verdict.Different, Check(old, ["Amber 7 Sons", "Orchid Retail", "Summit Hardware", "12 ATT_LATE 9"]));
    }

    /// <summary>Pages that end alike look like a footer. Values that changed places in it still have to be told.</summary>
    [Fact]
    public void Lone_figures_that_change_places_on_a_page_are_told()
    {
        static Document Two(params string[] last)
        {
            var page = Page(["Agreed", "284", "Neutral", "345", "Strongly", "406"]);
            return page with { Lines = [.. page.Lines, .. Page(last).Lines.Select(l => l with { Page = 2 })], Pages = [(600, 800), (600, 800)] };
        }
        var old = Two("Agreed", "284", "Neutral", "345", "Strongly", "406");
        Assert.Equal(Verdict.Same, Comparer.Compare(old, old).Verdict);
        var swapped = Comparer.Compare(old, Two("Agreed", "284", "Neutral", "406", "Strongly", "345"));
        Assert.NotEqual(Verdict.Same, swapped.Verdict);
        Assert.Contains(swapped.Differences, d => d.Line.Any(char.IsDigit));
    }

    [Theory]
    [InlineData("10EMP Orchid Retail", "EMP Orchid Retail")]
    [InlineData("Orchid EMP10 Retail", "Orchid EMP Retail")]
    [InlineData("EMP Orchid Retail", "10EMP Orchid Retail")]
    public void A_figure_lost_from_a_word_it_touched_is_not_called_wording(string old, string now) =>
        Assert.Equal(Verdict.Different, Check(["Amber 7 Sons", old], ["Amber 7 Sons", now]));

    [Theory]
    [InlineData("10EMP Orchid Retail", "11 EMP Orchid Retail")]
    [InlineData("Orchid 123 Retail", "Orchid 12 3 Retail")]
    [InlineData("Orchid 1200 Retail", "Orchid 1 200 Retail")]
    public void Splitting_a_word_never_hides_another_figure(string old, string now) =>
        Assert.Equal(Verdict.Different, Check(["Amber 7 Sons", old], ["Amber 7 Sons", now]));

    private static readonly string[] Codes = ["Item|Remarks", "Bolt|Steel in box of 120", "|pieces only", "Hose|Rubber"];

    /// <summary>A figure in the middle of a sentence goes to the next line with the words around it.</summary>
    [Fact]
    public void A_figure_that_wraps_with_its_sentence_is_the_same() => Assert.Equal(Verdict.Same, Check(Codes, ["Item|Remarks", "Bolt|Steel in box of", "|120 pieces only", "Hose|Rubber"]));

    [Theory]
    [InlineData("121 pieces only")]
    [InlineData("pieces only")]
    public void A_changed_or_lost_figure_in_a_sentence_that_wraps_is_found(string rest) => Assert.Equal(Verdict.Different, Check(Codes, ["Item|Remarks", "Bolt|Steel in box of", "|" + rest, "Hose|Rubber"]));

    /// <summary>The same words around two figures: which one is whose cannot be told once they change lines.</summary>
    [Fact]
    public void Two_sentences_that_swap_figures_are_found() => Assert.Equal(Verdict.Different, Check(
        ["Bolt|Steel in box of 120", "|pieces only", "Hose|Steel in box of 450", "|pieces only"],
        ["Bolt|Steel in box of", "|450 pieces only", "Hose|Steel in box of", "|120 pieces only"]));

    private static Document Pages(params string[][] pages) => new("x.pdf",
        [.. pages.SelectMany((lines, p) => Page(lines).Lines.Select(l => new Line(p + 1, l.Baseline, l.Height, l.Tokens)))], [.. pages.Select(_ => (600.0, 800.0))], (char)46);

    [Fact]
    public void Another_number_of_pages_is_said()
    {
        string[] first = ["Customer|Amount", "Harbour|100"], second = ["Customer|Amount", "Orchid|250"];
        var result = Comparer.Compare(Pages(first, second), Pages([.. first, second[1]]));
        Assert.Equal((2, 1, true), (result.PagesOld, result.PagesNew, result.OtherPageCount));
        Assert.Contains("The new file has 1 page, the old one 2.", result.Summary);
        Assert.False(Comparer.Compare(Pages(first, second), Pages(first, second)).OtherPageCount);
    }

    [Fact]
    public void A_figure_that_moves_to_another_page_is_found_among_pages_alike()
    {
        string[] Slip(string amount) => ["Slip|Amount", "Net pay|" + amount, "Signed|Accounts"];
        Assert.Equal(Verdict.Same, Comparer.Compare(Pages(Slip("100"), Slip("250"), Slip("390")), Pages(Slip("100"), Slip("250"), Slip("390"))).Verdict);
        Assert.Equal(Verdict.Different, Comparer.Compare(Pages(Slip("100"), Slip("250"), Slip("390")), Pages(Slip("250"), Slip("100"), Slip("390"))).Verdict);
    }

    private static Document Stretched(params (double Top, string Text)[] lines) => Placed(lines);

    /// <summary>A cell that breaks at another word in a row that also went to another place: the words are read cell by cell.</summary>
    [Theory]
    [InlineData("7|Sales Operation|250", "|Hub", Verdict.Same)]
    [InlineData("7|Sales Operation|205", "|Hub", Verdict.Different)]
    [InlineData("7|Sales Hub|250", "|Operation", Verdict.Different)]
    public void A_cell_that_breaks_at_another_word_is_put_together_again(string row, string rest, Verdict verdict)
    {
        var old = Stretched((100, "6|North|100"), (130, "7|Sales|250"), (143, "|Operation Hub"), (170, "8|South|300"), (200, "9|West|400"));
        var now = Stretched((100, "6|North|100"), (130, "8|South|300"), (160, "9|West|400"), (190, row), (203, rest));
        Assert.Equal(verdict == Verdict.Same, Comparer.Compare(old, now).Verdict != Verdict.Different);
    }

    /// <summary>Two records alike but for their number, each with a cell that breaks elsewhere: the numbers changed places.</summary>
    [Fact]
    public void Numbers_that_change_places_between_rows_that_wrap_are_seen()
    {
        var old = Stretched((100, "1|Sales|250"), (113, "|Operation Hub"), (140, "2|Sales|250"), (153, "|Operation Hub"), (180, "9|West|400"));
        Document Now(string first, string second) => Stretched((100, first + "|Sales Operation|250"), (113, "|Hub"), (140, second + "|Sales Operation|250"), (153, "|Hub"), (180, "9|West|400"));
        Assert.Equal(Verdict.Same, Comparer.Compare(old, Now("1", "2")).Verdict);
        Assert.NotEqual(Verdict.Same, Comparer.Compare(old, Now("2", "1")).Verdict);
    }
}
