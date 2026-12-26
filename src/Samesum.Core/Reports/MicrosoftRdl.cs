using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Samesum.Core.Reports;

/// <summary>
/// Rewrites a converted report for Microsoft's engine: SSRS, Report Builder and Power BI paginated
/// reports. The converter writes for Majorsilence Reporting, which adds elements of its own, and
/// one unknown element makes Microsoft refuse the whole file.
/// </summary>
public static partial class MicrosoftRdl
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/reporting/2005/01/reportdefinition";
    private static readonly XNamespace Designer = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner";
    private static readonly HashSet<string> Foreign = ["Custom", "CornerRadius", "SubreportStartsPage"];

    public static string Guide(IEnumerable<string> notes, bool subreports)
    {
        var look = notes.Distinct().ToList();
        return $"""
            This report is written for Microsoft's report engine: SSRS and Power BI paginated reports.

            1. Open the .rdl in Power BI Report Builder (or Report Builder for SSRS).
            2. Under Data Sources, put your server and database in place of YOUR-SERVER and YOUR-DATABASE.
            3. Under Datasets, check the query. samesum writes one from the tables and links in the old report.
               A stored procedure or SQL typed into the old report has to be put in by hand. The old selection
               formula, where it could be converted, is a filter on the dataset. Compare the two.
               Keep the column names as they are: the report looks for [Table.Column].
            4. Preview it on real rows beside the old report, then save and publish it.
            {(subreports ? "5. This report has subreports. Publish every .rdl here to the same folder or workspace.\n" : "")}
            Look at these:
            {(look.Count == 0 ? "- Nothing was found that Microsoft's engine cannot do." : string.Join("\n", look.Select(n => "- " + n)))}
            - Text can wrap or sit a little differently, because Microsoft measures it in its own way.

            """.ReplaceLineEndings("\r\n");
    }

    /// <param name="notes">Is given what Microsoft's engine cannot do as the old report did it.</param>
    public static string From(string rdl, List<string> notes)
    {
        var report = XDocument.Parse(rdl);
        var root = report.Root!;
        root.Element(Ns + "Name")?.Remove();

        // Text Crystal keeps on one line wraps here, and a box that cannot grow would hide what wrapped.
        foreach (var box in root.Descendants(Ns + "Textbox").Where(b => b.Element(Ns + "Custom")?.Element(Ns + "NoWrap") is not null).ToList())
            box.SetElementValue(Ns + "CanGrow", "true");
        root.Descendants().Where(e => e.Name.Namespace == Ns && Foreign.Contains(e.Name.LocalName)).ToList().ForEach(e => e.Remove());

        foreach (var padding in root.Descendants().Where(e => e.Name.LocalName.StartsWith("Padding") && e.Value.StartsWith('-'))) padding.Value = "0pt";
        foreach (var set in root.Descendants(Ns + "DataSet")) WriteOut(set, root);
        MovePageNumbers(root, notes);
        Translate(root, notes);
        // A cross-tab has to say what stands in its corner, if only nothing.
        foreach (var matrix in root.Descendants(Ns + "Matrix").Where(m => m.Element(Ns + "Corner") is null).ToList())
            matrix.Element(Ns + "ColumnGroupings")!.AddBeforeSelf(new XElement(Ns + "Corner", new XElement(Ns + "ReportItems", new XElement(Ns + "Textbox", new XAttribute("Name", (string?)matrix.Attribute("Name") + "_corner"), new XElement(Ns + "Value")))));
        foreach (var condition in root.Descendants(Ns + "PageBreakCondition").ToList())
        {
            condition.Remove();
            notes.Add("A new page starts only under a condition in the old report. Here it starts for every group.");
        }
        foreach (var mode in root.Descendants(Ns + "WritingMode").Where(m => m.Value == "tb-lr")) mode.Value = "tb-rl";
        foreach (var name in root.Descendants().Attributes("Name").Where(n => n.Value.StartsWith('_') && n.Parent!.Name != Ns + "Field")) name.Value = "Item" + name.Value;
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in root.Descendants(Ns + "ReportItems").Elements().Attributes("Name"))
            for (string wanted = name.Value; !taken.Add(name.Value);) name.Value = $"{wanted}_{taken.Count}";
        root.Descendants().Where(e => e.Name == Ns + "Rectangle" || e.Name == Ns + "TableGroup").Elements(Ns + "KeepTogether").ToList().ForEach(e => e.Remove());
        foreach (var items in root.Descendants(Ns + "ReportItems")) LiftLayers(items);
        foreach (var type in root.Descendants(Ns + "TypeName")) type.Name = Designer + "TypeName";

        foreach (var source in root.Descendants(Ns + "ConnectionProperties"))
        {
            source.SetElementValue(Ns + "DataProvider", "SQL");
            source.SetElementValue(Ns + "ConnectString", "Data Source=YOUR-SERVER;Initial Catalog=YOUR-DATABASE");
        }
        foreach (var set in root.Descendants(Ns + "DataSet")) NameColumns(set);
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root;
    }

    /// <summary>
    /// A calculated field may not count rows, look at the previous one or know its page, though the
    /// text box that shows it may: so such a field's formula is written out where the field was used.
    /// </summary>
    private static void WriteOut(XElement set, XElement root)
    {
        var fields = set.Descendants(Ns + "Field").Where(f => f.Element(Ns + "Value") is not null).ToList();
        // One of them can be built on another, so go round until none is left.
        for (int round = 0; round < 20; round++)
        {
            var barred = fields.Where(f => NotInFields().IsMatch(f.Element(Ns + "Value")!.Value)).ToList();
            if (barred.Count == 0) return;
            foreach (var field in barred)
            {
                string use = $"Fields!{(string?)field.Attribute("Name")}.Value", formula = field.Element(Ns + "Value")!.Value.TrimStart('=');
                fields.Remove(field);
                field.Remove();
                foreach (var text in root.DescendantNodes().OfType<XText>().Where(t => t.Value.Contains(use, StringComparison.OrdinalIgnoreCase)).ToList())
                    text.Value = text.Value.Replace(use, $"({formula})", StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // Page numbers print only in the page header and footer here. Crystal's page header often becomes
    // the head of a table, so a page number from there goes to the foot of the page.
    private static void MovePageNumbers(XElement root, List<string> notes)
    {
        var body = root.Element(Ns + "Body")!;
        foreach (var hidden in body.Descendants(Ns + "Hidden").Where(h => PageGlobal().IsMatch(h.Value)))
        {
            hidden.Value = "false";
            notes.Add("Something is printed only on some pages. Microsoft's engine cannot decide that by the page number, so it is always printed.");
        }
        var used = body.Descendants(Ns + "Textbox").Where(b => b.Descendants().Any(e => !e.HasElements && PageGlobal().IsMatch(e.Value))).ToList();
        if (used.Count == 0) return;
        foreach (var box in used)
            foreach (var part in box.Descendants().Where(e => !e.HasElements && PageGlobal().IsMatch(e.Value)))
                part.Value = "";
        if (root.Elements(Ns + "PageFooter").Concat(root.Elements(Ns + "PageHeader")).Any(p => PageGlobal().IsMatch(p.Value))) return;

        var footer = root.Element(Ns + "PageFooter");
        if (footer is null)
            body.AddAfterSelf(footer = new XElement(Ns + "PageFooter", new XElement(Ns + "Height", "0pt"), new XElement(Ns + "PrintOnFirstPage", true), new XElement(Ns + "PrintOnLastPage", true)));
        var items = footer.Element(Ns + "ReportItems");
        if (items is null) footer.Add(items = new XElement(Ns + "ReportItems"));
        double foot = Points(footer.Element(Ns + "Height")!.Value);
        items.Add(new XElement(Ns + "Textbox", new XAttribute("Name", "SamesumPageNumber"), new XElement(Ns + "Top", Pt(foot)), new XElement(Ns + "Left", "0pt"),
            new XElement(Ns + "Width", root.Element(Ns + "Width")!.Value), new XElement(Ns + "Height", "14pt"),
            new XElement(Ns + "Style", new XElement(Ns + "FontSize", "8pt"), new XElement(Ns + "TextAlign", "Right")),
            new XElement(Ns + "Value", "=\"Page \" & Globals!PageNumber & \" of \" & Globals!TotalPages")));
        footer.Element(Ns + "Height")!.Value = Pt(foot + 14);
    }

    private static double Points(string size) => size.EndsWith("pt") && double.TryParse(size[..^2], System.Globalization.CultureInfo.InvariantCulture, out double pt) ? pt : 0;
    private static string Pt(double size) => FormattableString.Invariant($"{size:0.##}pt");

    // ---- formulas ----

    // What the converter writes for Majorsilence's functions and Visual Basic does not have, with the
    // number of arguments from which on it means that one.
    private static readonly Dictionary<string, (int From, string Name)> Ours = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CStr"] = (2, "Code.AsText"), ["Fix"] = (2, "Code.CutOff"), ["RoundUp"] = (1, "Code.RaiseTo"), ["Next"] = (1, ""),
        // Visual Basic works out both sides of an IIf, so a length below zero in the side not used would fail the whole formula.
        ["Left"] = (2, "Code.StartOf"), ["Right"] = (2, "Code.EndOf"), ["Mid"] = (3, "Code.PartOf"), ["Round"] = (1, "Code.RoundTo"),
        ["Len"] = (1, "Code.LengthOf"), ["TimeValue"] = (3, "Code.TimeOf"), ["ToWords"] = (1, "Code.InWords"), ["Remainder"] = (2, "Code.RemainderOf"),
    };

    // Every other function the converter can write. Anything else is a library of the company's own that
    // Crystal called, and one unknown name makes Microsoft refuse the report.
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "Abs", "Asc", "AscW", "Atan", "Avg", "CBool", "CDate", "CDbl", "CDec", "CInt", "CLng", "CStr", "Chr", "ChrW", "Choose", "Cos", "Count", "CountDistinct",
        "CountRows", "DateAdd", "DateDiff", "DatePart", "DateSerial", "DateValue", "Day", "Exp", "First", "Fix", "Format", "FormatCurrency", "FormatDateTime",
        "FormatNumber", "FormatPercent", "Hour", "IIf", "InStr", "InStrRev", "Int", "IsDate", "IsNothing", "IsNumeric", "Join", "LCase", "LTrim", "Last", "Left",
        "Len", "Log", "Max", "Mid", "Min", "Minute", "Month", "MonthName", "Now", "Previous", "RTrim", "Replace", "Right", "Rnd", "Round", "RowNumber",
        "RunningValue", "Second", "Sgn", "Sin", "Space", "Split", "Sqr", "StDev", "StDevP", "Str", "StrComp", "StrConv", "StrDup", "StrReverse", "Sum", "Switch",
        "Tan", "TimeOfDay", "TimeSerial", "TimeValue", "Today", "Trim", "UCase", "Val", "Var", "VarP", "Weekday", "WeekdayName", "Year",
        "And", "Or", "Not", "Xor", "Mod", "Like", "Is", "AndAlso", "OrElse",
    };

    private const string Functions = """
        Public Function AsText(v As Object, f As Object, Optional thousands As Object = ",", Optional point As Object = ".") As String
            If v Is Nothing Then Return ""
            Dim plain As System.Globalization.CultureInfo = System.Globalization.CultureInfo.InvariantCulture
            If TypeOf f Is String Then Return CType(v, System.IFormattable).ToString(CStr(f), plain)
            Dim places As Integer = CInt(f)
            Dim figure As Decimal = System.Math.Round(CDec(v), places, System.MidpointRounding.AwayFromZero)
            Dim text As String = figure.ToString("N" & places.ToString(plain), plain)
            Return text.Replace(",", ChrW(1)).Replace(".", CStr(point)).Replace(ChrW(1), CStr(thousands))
        End Function
        Public Function Figure(v As Object) As Object
            If v Is Nothing OrElse TypeOf v Is System.DBNull Then Return Nothing
            Return CDbl(v)
        End Function
        Public Function LengthOf(v As Object) As Integer
            Return Microsoft.VisualBasic.Len(CStr(v))
        End Function
        Public Function RemainderOf(v As Object, by As Object) As Object
            If CDbl(by) = 0 Then Return Nothing
            Return CDbl(v) Mod CDbl(by)
        End Function
        Public Function TimeOf(h As Object, m As Object, s As Object) As Object
            If h Is Nothing OrElse m Is Nothing OrElse s Is Nothing Then Return Nothing
            Return TimeSerial(CInt(h), CInt(m), CInt(s))
        End Function
        Public Function InWords(v As Object, Optional places As Object = 2) As String
            If v Is Nothing Then Return ""
            Dim figure As Decimal = System.Math.Round(CDec(v), CInt(places), System.MidpointRounding.AwayFromZero)
            Dim whole As Decimal = System.Math.Truncate(System.Math.Abs(figure))
            Dim rest As Decimal = whole
            Dim words As String = ""
            Dim names() As String = {"", " thousand", " million", " billion", " trillion", " quadrillion"}
            For i As Integer = 0 To 5
                Dim part As Integer = CInt(rest Mod 1000)
                If part > 0 Then words = Hundreds(part) & names(i) & CStr(IIf(words = "", "", " ")) & words
                rest = System.Math.Truncate(rest / 1000)
            Next
            If words = "" Then words = "zero"
            If figure < 0 Then words = "negative " & words
            If CInt(places) = 0 Then Return words
            Dim by As Decimal = CDec(System.Math.Pow(10, CInt(places)))
            Return words & " and " & CLng((System.Math.Abs(figure) - whole) * by).ToString(StrDup(CInt(places), "0")) & " / " & by.ToString("0")
        End Function
        Private Function Hundreds(n As Integer) As String
            Dim small() As String = {"", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"}
            Dim tens() As String = {"", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"}
            Dim text As String = ""
            If n >= 100 Then text = small(n \ 100) & " hundred"
            n = n Mod 100
            If n = 0 Then Return text
            If text <> "" Then text = text & " "
            If n < 20 Then Return text & small(n)
            text = text & tens(n \ 10)
            If n Mod 10 > 0 Then text = text & "-" & small(n Mod 10)
            Return text
        End Function
        Public Function CutOff(v As Object, places As Object) As Object
            If v Is Nothing Then Return Nothing
            Dim by As Decimal = CDec(System.Math.Pow(10, CInt(places)))
            Return CDbl(System.Math.Truncate(CDec(v) * by) / by)
        End Function
        Public Function RoundTo(v As Object, Optional places As Object = 0, Optional away As Object = 0) As Object
            If v Is Nothing Then Return Nothing
            If CInt(away) = 1 Then Return System.Math.Round(CDec(v), CInt(places), System.MidpointRounding.AwayFromZero)
            Return System.Math.Round(CDec(v), CInt(places))
        End Function
        Public Function StartOf(v As Object, length As Object) As String
            Return Microsoft.VisualBasic.Left(CStr(v), System.Math.Max(0, CInt(length)))
        End Function
        Public Function EndOf(v As Object, length As Object) As String
            Return Microsoft.VisualBasic.Right(CStr(v), System.Math.Max(0, CInt(length)))
        End Function
        Public Function PartOf(v As Object, start As Object, length As Object) As String
            Return Microsoft.VisualBasic.Mid(CStr(v), System.Math.Max(1, CInt(start)), System.Math.Max(0, CInt(length)))
        End Function
        Public Function RaiseTo(v As Object, Optional places As Object = 0) As Object
            If v Is Nothing Then Return Nothing
            Dim by As Decimal = CDec(System.Math.Pow(10, CInt(places)))
            Return CDbl(System.Math.Sign(CDec(v)) * System.Math.Ceiling(System.Math.Abs(CDec(v)) * by) / by)
        End Function
        """;

    private static void Translate(XElement root, List<string> notes)
    {
        var names = root.Descendants(Ns + "Field").Select(f => (string)f.Attribute("Name")!).Distinct().ToLookup(n => n, StringComparer.OrdinalIgnoreCase);
        bool needsFunctions = false;
        foreach (var text in root.DescendantNodes().OfType<XText>().Where(t => t.Value.TrimStart().StartsWith('=')).ToList())
        {
            // Crystal does not mind the case of a field's name.
            string formula = FieldName().Replace(InFooter(text) ? LastRecord(text.Value) : text.Value, m => names[m.Groups[1].Value] is var same && same.Any() && !same.Contains(m.Groups[1].Value) ? "Fields!" + same.First() : m.Value);
            // Crystal ends a line with a carriage return alone, which Microsoft prints as nothing.
            formula = LoneReturn().Replace(formula, "vbCrLf");
            formula = AsFigures(Rename(formula, notes));
            if (text.Parent!.Name == Ns + "BackgroundColor") formula = formula.Replace("\"Transparent\"", "Nothing");
            if (formula != text.Value) text.Value = formula;
            needsFunctions |= formula.Contains("Code.", StringComparison.Ordinal);
        }
        if (needsFunctions) root.Element(Ns + "Body")!.AddAfterSelf(new XElement(Ns + "Code", Functions));
    }

    // A total over whole numbers and decimals mixed is an error to Microsoft's engine.
    private static string AsFigures(string formula)
    {
        foreach (Match m in Total().Matches(formula).Reverse())
        {
            int close = FirstArgument(formula, m.Index + m.Length - 1);
            formula = formula.Insert(close, ")").Insert(m.Index + m.Length, "Code.Figure(");
        }
        return formula;
    }

    [GeneratedRegex(@"\b(?:Sum|Avg)\(", RegexOptions.IgnoreCase)]
    private static partial Regex Total();

    private static bool InFooter(XText text) => text.Ancestors().Any(a => a.Name == Ns + "Footer") && !text.Ancestors().Any(a => a.Name == Ns + "Matrix" || a.Name.LocalName is "GroupExpression" or "SortExpression");

    /// <summary>A field in a group's footer is that of the group's last record in Crystal. Here it would be the first's.</summary>
    private static string LastRecord(string formula) =>
        AggregateOrField().Replace(formula, m => m.Groups["field"].Success ? $"Last({m.Value})" : m.Value);

    [GeneratedRegex(@"""[^""]*""|\b(?:Sum|Avg|Count|CountDistinct|CountRows|First|Last|Min|Max|Previous|RunningValue|StDev|Var)\s*\((?>[^()""]+|""[^""]*""|(?<open>\()|(?<-open>\)))*(?(open)(?!))\)|(?<field>Fields!\w+\.Value)", RegexOptions.IgnoreCase)]
    private static partial Regex AggregateOrField();

    /// <summary>Gives every call that Visual Basic would not understand its replacement, leaving text in quotes alone.</summary>
    private static string Rename(string formula, List<string> notes)
    {
        var result = new StringBuilder();
        for (int i = 0; i < formula.Length;)
        {
            if (formula[i] == '"')
            {
                int end = formula.IndexOf('"', i + 1);
                end = end < 0 ? formula.Length : end + 1;
                result.Append(formula, i, end - i);
                i = end;
                continue;
            }
            int start = i;
            while (i < formula.Length && (char.IsLetterOrDigit(formula[i]) || formula[i] is '_' or '.' or '!')) i++;
            if (i == start) { result.Append(formula[i++]); continue; }
            string word = formula[start..i];
            if (i < formula.Length && formula[i] == '(' && Ours.TryGetValue(word, out var ours) && Call(formula, i) is var (count, close) && count >= ours.From)
            {
                if (ours.Name.Length > 0) { result.Append(ours.Name); continue; }
                notes.Add($"A formula looks at the next record ({word}), which Microsoft's engine cannot do. It is treated as empty there, so check what depends on it.");
                result.Append("Nothing");
                i = close + 1;
                continue;
            }
            if (i < formula.Length && formula[i] == '(' && !word.Contains('.') && !char.IsDigit(word[0]) && !Known.Contains(word))
            {
                notes.Add($"A formula calls “{word}”, which is not part of Crystal or of Microsoft's engine. It prints nothing there.");
                result.Append("Nothing");
                i = Call(formula, i).Close + 1;
                continue;
            }
            result.Append(word);
        }
        return result.ToString();
    }

    private static int FirstArgument(string formula, int open)
    {
        int depth = 0;
        bool quoted = false;
        for (int i = open; i < formula.Length; i++)
        {
            char c = formula[i];
            if (c == '"') quoted = !quoted;
            else if (quoted) continue;
            else if (c == '(') depth++;
            else if (depth == 1 && c is (',' or ')')) return i;
            else if (c == ')') depth--;
        }
        return formula.Length;
    }

    private static (int Arguments, int Close) Call(string formula, int open)
    {
        int depth = 0, commas = 0;
        bool quoted = false;
        for (int i = open; i < formula.Length; i++)
        {
            char c = formula[i];
            if (c == '"') quoted = !quoted;
            else if (quoted) continue;
            else if (c == '(') depth++;
            else if (c == ',' && depth == 1) commas++;
            else if (c == ')' && --depth == 0) return (formula[(open + 1)..i].Trim().Length == 0 ? 0 : commas + 1, i);
        }
        return (0, formula.Length - 1);
    }

    [GeneratedRegex(@"Chr\(13\)(?![)\s]*[+&][(\s]*Chr\(10\))", RegexOptions.IgnoreCase)]
    private static partial Regex LoneReturn();

    [GeneratedRegex(@"Fields!(\w+)")]
    private static partial Regex FieldName();

    // ---- places ----

    // A box behind everything has a layer below zero, which Microsoft does not allow: raise them all alike.
    private static void LiftLayers(XElement items)
    {
        int Layer(XElement e) => (int?)e.Element(Ns + "ZIndex") ?? 0;
        int lowest = items.Elements().Select(Layer).DefaultIfEmpty().Min();
        if (lowest >= 0) return;
        foreach (var item in items.Elements().ToList())
        {
            int layer = Layer(item) - lowest;
            if (item.Element(Ns + "ZIndex") is { } set) set.Value = layer.ToString(System.Globalization.CultureInfo.InvariantCulture);
            else item.Add(new XElement(Ns + "ZIndex", layer));
        }
    }

    // The fields read “Table.Column”, which the query has to call its columns too.
    private static void NameColumns(XElement set)
    {
        var text = set.Element(Ns + "Query")?.Element(Ns + "CommandText");
        if (text is null) return;
        int from = text.Value.IndexOf(" FROM ", StringComparison.Ordinal);
        if (from < 0) return;
        text.Value = Column().Replace(text.Value[..from], m => $"{m.Value} AS [{m.Groups["table"].Value}.{m.Groups["column"].Value}]") + text.Value[from..];
    }

    [GeneratedRegex(@"\[(?<table>(?:[^\]]|\]\])+)\]\.\[(?<column>(?:[^\]]|\]\])+)\]")]
    private static partial Regex Column();

    [GeneratedRegex(@"Globals!(PageNumber|TotalPages)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PageGlobal();

    [GeneratedRegex(@"Globals!(PageNumber|TotalPages)\b|\b(RowNumber|CountRows|CountDistinct|Count|Sum|Avg|First|Last|Previous|RunningValue|StDev|Var)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex NotInFields();
}
